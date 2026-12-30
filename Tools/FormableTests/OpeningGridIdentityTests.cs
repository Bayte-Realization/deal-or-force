// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static partial class OpeningGridIdentityTests
{
    private sealed record Grid(string Family, string Edition, int LegacyCount);

    [TestSuite("--opening-grid-identity-only", IncludeInDefaultRun = false,
        Description = "Keep the exact map of a saved or network world across 1619, 1854 and modded starts.")]
    public static void Run()
    {
        using var sandbox = new SaveFixtureDirectory("opening-grid");
        using var scope = new ScenarioCatalogScope();
        using var policy = ModOverlayPolicy.PushScope(Array.Empty<ModLayerSpec>(), out _);
        var entries = ScenarioLibrary.Discover(Array.Empty<string>(), null);
        var early = entries.Single(x => x.Id == "1619");
        var later = entries.Single(x => x.Id == "1854");
        var compact = new Grid(MapCatalog.CompactId, "world_compact_1619", 10370);
        Verify(compact, early, later, sandbox);
        Verify(new Grid(MapCatalog.TacticalId, "world_tactical_1619", 18493), early, later, sandbox);
        Overrides(compact, early, sandbox);
        sandbox.Passed();
    }

    private static void Verify(Grid grid, ScenarioEntry early, ScenarioEntry later, SaveFixtureDirectory files)
    {
        Select(grid.Family);
        Check(MapCatalog.ActiveEntry.CompiledProvinceCount == grid.LegacyCount, "legacy stamp " + grid.Family);
        Check(MapCatalog.ResolveSaveMapId(null, grid.LegacyCount) == grid.Family, "unnamed legacy save");
        Check(!MapCatalog.AvailableMaps.Any(p => p.Id == grid.Edition), "edition hidden from picker");
        Check(MapCatalog.ShippedGrids.Contains(grid.Edition), "edition included for shipping");
        Check(MapCatalog.TryGet(grid.Edition, out var pack) && pack.IsPlayable, "explicit edition available");
        Check(pack.CompiledProvinceCount > grid.LegacyCount, "independent edition stamp");
        Check(MapCatalog.MapIdForProvinceCount(grid.Edition, grid.LegacyCount) == grid.Edition, "retain conflicting ID");

        // Direct creation models the previous writer. Only a new picker start requests an edition.
        var legacy = Create(early, grid.Family);
        RoundTrip(files, legacy, pack);
        Mismatch(files, legacy, pack);
        AuthorWorld(files, early, legacy);
        Select(grid.Family);
        OpeningMap.Select(early);
        var revised = Create(early, grid.Edition);
        Check(MapCatalog.TryGet(grid.Family, out var family), "base pack");
        RoundTrip(files, revised, family);
        Mismatch(files, revised, family);
        AuthoredEdition(files, grid, revised);
        Select(grid.Edition);
        OpeningMap.Select(later);
        Check(Create(later, grid.Family).ProvinceMap.ProvinceCount == grid.LegacyCount, "1854 restores family grid");
        Console.WriteLine($"PASS opening grids {grid.Family} {grid.LegacyCount} / {pack.CompiledProvinceCount} and 1854");
    }

    private static Campaign Create(ScenarioEntry entry, string id)
    {
        Check(MapCatalog.ActiveMapId == id, "opening " + entry.Id + " on " + id);
        var loader = new ModLoader();
        var c = loader.CreateWithUnitHistory(entry, () => ScenarioLibrary.Create(entry, 42));
        loader.ApplyCampaignData(c);
        Check(ScenarioWorldCheck.AttachMap(c, out var error), error);
        Check(c.ScenarioId == entry.Id && c.MapId == id, "campaign identity " + id);
        Check(c.ProvinceMap.ProvinceCount == MapCatalog.ActiveEntry.CompiledProvinceCount, "attached count " + id);
        return c;
    }

    private static void RoundTrip(SaveFixtureDirectory files, Campaign source, MapPackEntry other)
    {
        var folder = files.Folder;
        var id = source.MapId;
        var count = source.ProvinceMap.ProvinceCount;
        source.Defines.SaveTextFormat = false;
        SaveSystem.Save(folder, id, source, "");
        var wire = SaveSystem.ExportNetworkSnapshot(source, "");
        Check(wire.Length > 0 && File.Exists(Path.Combine(folder, id + ".dofsave")), "saved " + id);
        Select(other.Id);
        var card = SaveSystem.List(folder).Single(x => x.Slot == id);
        Check(card.MapId == id && card.ProvinceCount == count, "card " + id);
        var disk = SaveSystem.Load(folder, id, "", MapCatalog.ActiveEntry.CompiledProvinceCount);
        Restore(disk, card, source.ScenarioId, "slot");
        Check(disk.Metadata.MapId == id, "loaded metadata " + id);
        Select(other.Id);
        Restore(SaveSystem.ImportNetworkSnapshot(wire, ""), card, source.ScenarioId, "snapshot");
    }

    private static void Restore(SaveLoadResult result, SaveMetadata card, string year, string route)
    {
        Check(result.Success, route + " " + result.Warning);
        var c = result.Campaign;
        Check(c.ScenarioId == year && c.MapId == card.MapId && MapCatalog.ActiveMapId == card.MapId,
            route + " switched to " + card.MapId);
        Check(ScenarioWorldCheck.AttachMap(c, out var error), route + " " + error);
        Check(c.ProvinceMap.ProvinceCount == card.ProvinceCount, route + " attached " + card.MapId);
    }

    private static void Mismatch(SaveFixtureDirectory files, Campaign source, MapPackEntry wrong)
    {
        var slot = "wrong_" + wrong.Id;
        var original = source.MapId;
        source.MapId = wrong.Id;
        SaveSystem.Save(files.Folder, slot, source, "");
        var wire = SaveSystem.ExportNetworkSnapshot(source, "");
        source.MapId = original;
        var path = Path.Combine(files.Folder, slot + ".dofsave");
        var before = Digest(path);
        var message = Loc.Format("save.load.count", source.ProvinceMap.ProvinceCount, wrong.CompiledProvinceCount);
        Select(wrong.Id);
        Reject(SaveSystem.Load(files.Folder, slot, ""), message, wrong);
        Reject(SaveSystem.ImportNetworkSnapshot(wire, ""), message, wrong);
        Check(before.SequenceEqual(Digest(path)), "rejected file unchanged");
        Select(original);
        var beforeSwitch = MapCatalog.ActiveEntry;
        Reject(SaveSystem.ImportNetworkSnapshot(wire, ""), message, beforeSwitch);
        if (OpeningMap.IsEdition(original)) CollidingPack(files, wrong, wire);
    }

    private static void CollidingPack(SaveFixtureDirectory files, MapPackEntry family, byte[] wire)
    {
        var edition = MapCatalog.ActiveEntry;
        var message = Loc.Format("save.load.count", edition.CompiledProvinceCount, family.CompiledProvinceCount);
        var root = Path.Combine(files.Folder, "other_" + family.Id);
        CopyPack(edition, root, "unrelated");
        try
        {
            MapCatalog.SetModRoots([root]);
            Select(family.Id);
            Check(MapCatalog.IsAvailable("unrelated"), "same-sized alternative available");
            Reject(SaveSystem.ImportNetworkSnapshot(wire, ""), message, family);

            // The very same count is legal if this family ID is actually supplied by a mod.
            CopyPack(edition, root, family.Id);
            MapCatalog.RefreshCatalog();
            Check(MapCatalog.ActiveEntry.IsMod, "family now belongs to the mod");
            var mod = SaveSystem.ImportNetworkSnapshot(wire, "");
            Check(mod.Success && mod.Campaign.MapId == family.Id, "honour the mod's own stamp");
        }
        finally { MapCatalog.SetModRoots(Array.Empty<string>()); }
    }

    private static byte[] Digest(string path)
    {
        using var file = File.OpenRead(path);
        return SHA256.HashData(file);
    }

    private static void Reject(SaveLoadResult result, string message, MapPackEntry active)
    {
        Check(!result.Success && result.Warning.Contains(message, StringComparison.Ordinal), "expected " + message);
        Check(MapCatalog.ActiveMapId == active.Id, "wrong count leaves current map intact");
    }

    private static void AuthoredEdition(SaveFixtureDirectory files, Grid grid, Campaign world)
    {
        var id = "test_" + grid.Edition;
        var count = world.ProvinceMap.ProvinceCount;
        var draft = new ScenarioMapDraft(SaveSystem.ExportScenarioJson(world, id), count, id);
        draft.Save(files.Folder, world.ScenarioId + " round trip");
        var root = Path.Combine(files.Folder, "scenarios");
        var entry = ScenarioLibrary.Discover(Array.Empty<string>(), root).Single(e => e.Id == id);
        Select(grid.Family);
        var copy = ScenarioMapDraft.OpenForEditing(entry, grid.LegacyCount, files.Folder, "unused");
        Check(copy.MapId == grid.Edition && copy.CarryReport == null && copy.ProvinceCount == count, "editor keeps districts");
        Check(MapCatalog.ActiveMapId == grid.Family, "editor keeps running map");
        OpeningMap.Select(entry);
        var loaded = ScenarioLibrary.Create(entry, 42, grid.LegacyCount);
        Check(loaded.MapId == grid.Edition && ScenarioLibrary.LastConversion == null, "copy keeps exact grid");
        Check(ScenarioWorldCheck.AttachMap(loaded, out var error), "reattach copy " + error);
        Check(loaded.ProvinceMap.ProvinceToNation.SequenceEqual(world.ProvinceMap.ProvinceToNation), "ownership of every district");
    }

    private static void AuthorWorld(SaveFixtureDirectory files, ScenarioEntry entry, Campaign legacy)
    {
        var path = Path.Combine(files.Folder, legacy.MapId + "_author.json");
        File.WriteAllText(path, SaveSystem.ExportScenarioJson(legacy, entry.Id));
        var authored = entry with { WorldFile = path };
        Select(OpeningMap.Edition(legacy.MapId, entry.Id));
        OpeningMap.Select(authored);
        var world = ScenarioLibrary.Create(authored, 42);
        Check(world.MapId == legacy.MapId && ScenarioLibrary.LastConversion == null, "authored world stays on its grid");
        Check(ScenarioWorldCheck.AttachMap(world, out var error), "reattach author copy " + error);
        Check(world.ProvinceMap.ProvinceToNation.SequenceEqual(legacy.ProvinceMap.ProvinceToNation), "unchanged borders");
        Check(world.Armies.Count == legacy.Armies.Count, "no lost armies");
        for (int i = 0; i < legacy.Armies.Count; i++)
        {
            var a = legacy.Armies[i];
            var b = world.Armies[i];
            int province = a is { ProvinceId: -1, StateMapIndex: -1 } ? 0 : a.ProvinceId;
            Check((a.Id, a.NationId, a.Personnel, province, a.StateMapIndex) ==
                  (b.Id, b.NationId, b.Personnel, b.ProvinceId, b.StateMapIndex), "army " + a.Id);
        }
    }

    private static void Overrides(Grid grid, ScenarioEntry entry, SaveFixtureDirectory files)
    {
        var folder = files.Folder;
        Check(OpeningMap.ForNewGame(grid.Family, entry, [folder]) == grid.Edition, "unrelated package");
        var history = Path.Combine(folder, "borders");
        Directory.CreateDirectory(Path.Combine(history, "history", "provinces", entry.Id, grid.Family));
        Check(OpeningMap.ForNewGame(grid.Edition, entry, [history]) == grid.Family, "packaged borders");
        Directory.CreateDirectory(Path.Combine(folder, "map_data"));
        Check(OpeningMap.ForNewGame(grid.Family, entry, [folder]) == grid.Family, "map data overlay");
        var layer = new ModLayerSpec("override", false, ["history/provinces/" + entry.Id], []);
        using (ModOverlayPolicy.PushScope([layer], out var errors))
            Check(errors.Count == 0 && OpeningMap.ForNewGame(grid.Edition, entry, null) == grid.Family, "replace_paths");
        AlternateScenario(grid, entry, folder);
        AlternatePacks(grid, entry, files);
        Check(OpeningMap.ForNewGame(grid.Family, entry, null) == grid.Edition, "stock " + entry.Id + " after mods");
        Console.WriteLine("PASS opening grids retained mod and author choices");
    }

    private static void AlternateScenario(Grid grid, ScenarioEntry entry, string folder)
    {
        var root = Path.Combine(folder, "scenarios");
        var dir = Directory.CreateDirectory(Path.Combine(root, entry.Id));
        File.Copy(entry.ManifestFile, Path.Combine(dir.FullName, "scenario.json"));
        try
        {
            var local = ScenarioLibrary.Discover(Array.Empty<string>(), root).Single(s => s.Id == entry.Id);
            Check(local.ManifestFile != entry.ManifestFile, "local bookmark wins");
            Check(OpeningMap.ForNewGame(grid.Edition, local, null) == grid.Family, "author with the same ID");
        }
        finally { ScenarioHistory.RegisterScenario(entry.Id, Path.GetDirectoryName(entry.ManifestFile)); }
    }

    private static void AlternatePacks(Grid grid, ScenarioEntry entry, SaveFixtureDirectory files)
    {
        var root = Path.Combine(files.Folder, "package");
        Select(grid.Family);
        foreach (var id in new[] { grid.Family, entry.Id, grid.Edition }) CopyPack(MapCatalog.ActiveEntry, root, id);
        try
        {
            MapCatalog.SetModRoots([root]);
            Check(MapCatalog.ActiveEntry.IsMod, "overridden family");
            OpeningMap.Select(entry, [root]);
            Check(MapCatalog.ActiveMapId == grid.Family, "do not replace mod grid");
            Select(entry.Id);
            OpeningMap.Select(entry, [root]);
            Check(MapCatalog.ActiveMapId == entry.Id, "mod map with scenario ID");
            Check(MapCatalog.TryGet(grid.Edition, out var saved) && saved.IsShippedWorld, "edition ID protected");
        }
        finally { MapCatalog.SetModRoots(Array.Empty<string>()); }
    }

    private static void CopyPack(MapPackEntry source, string root, string id)
    {
        var target = Directory.CreateDirectory(Path.Combine(root, "maps", id)).FullName;
        foreach (var file in new[] { "definition.csv", "provinces.png", "compiled.json", "ownership.csv" })
            File.Copy(Path.Combine(source.Directory, file), Path.Combine(target, file));
        File.WriteAllText(Path.Combine(target, "map.json"), "{}");
    }

    private static void Select(string id) => Check(MapCatalog.SetActiveMap(id), "activate " + id);

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException("Opening grid: " + reason);
    }
}
