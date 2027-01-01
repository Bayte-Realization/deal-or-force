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

    [TestSuite("--coastal-pockets-only", IncludeInDefaultRun = false,
        Description = "Check both Abkhazian coastal points after ownership and partition on a stock opening.")]
    private static void CoastalPockets(string[] args)
    {
        using var scope = new ScenarioCatalogScope();
        using var policy = ModOverlayPolicy.PushScope(Array.Empty<ModLayerSpec>(), out _);
        string Option(string prefix, string fallback) =>
            args.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..] ?? fallback;
        var start = Option("--coast-start=", "2024");
        var family = Option("--coast-map=", MapCatalog.TacticalId);
        var entry = ScenarioLibrary.Discover(Array.Empty<string>(), null).Single(x => x.Id == start);
        Select(family);
        bool legacy = args.Contains("--coast-base");
        if (!legacy) OpeningMap.Select(entry);
        if (start is "2024" or "2024_neutral")
            Check(MapCatalog.ActiveMapId == (legacy ? family : family + "_2024"), "expected coastal grid");
        var campaign = Create(entry, MapCatalog.ActiveMapId);
        var coast = CoastalDistricts(campaign);
        foreach (var province in coast) CheckCoastalOwner(campaign, province);
        if (OpeningMap.IsCoastal(campaign.MapId)) CheckUnitedCoast(campaign);
        CheckCoastalHistory(campaign, entry, CoastRoute(args));
        Console.WriteLine($"PASS coastal points {start} {campaign.MapId}: {string.Join(" ", coast)}");
    }

    private static int[] CoastalDistricts(Campaign campaign)
    {
        // The data file names these locations, not the changing province numbers.
        int west = CoastalProvince(campaign, (40.65625, 43.09375));
        int east = CoastalProvince(campaign, (40.90625, 43.03125));
        if (OpeningMap.IsCoastal(campaign.MapId))
        {
            Check(west == east, "a single province on the new coast");
            return [west];
        }
        Check(west != east, "the two source points must stay separate on earlier grids");
        return [west, east];
    }

    private static int CoastalProvince(Campaign campaign, (double Longitude, double Latitude) point)
    {
        var map = campaign.ProvinceMap;
        int x = (int)((point.Longitude + 180) * map.Width / 360);
        int y = (int)((90 - point.Latitude) * map.Height / 180);
        int p = map.CellToProvince[y * map.Width + x];
        Check(p > 0 && !map.IsWater(p), "source point is on land");
        return p;
    }

    private static string CoastalTag(Campaign campaign) =>
        campaign.ScenarioId switch
        {
            "2024" or "2024_neutral" or "1619" => "ABK",
            "1854" => "RUS",
            "1986" or "1986_neutral" => "SOV",
            _ => throw new ArgumentException("Expected a stock opening")
        };

    private static void CheckCoastalOwner(Campaign campaign, int province)
    {
        string tag = CoastalTag(campaign);
        var map = campaign.ProvinceMap;
        var owner = campaign.NationByTag(tag).MapIndex;
        var label = $"{campaign.ScenarioId} {campaign.MapId} #{province} expected {tag}";
        Check(map.ProvinceToNation[province] == owner && campaign.ProvinceController[province] == owner, label);
        if (campaign.ScenarioId is not ("2024" or "2024_neutral")) return;
        var region = map.ProvinceToState[province];
        Check(campaign.StateByMapIndex(region)?.NationMapIndex == owner, label + " regional owner");
        if (OpeningMap.IsCoastal(campaign.MapId)) return;
        var shore = map.LandNeighbors[province].Where(p => p > 0 && !map.IsWater(p)).ToArray();
        Check(shore.Length > 0 && shore.All(p => map.ProvinceToState[p] == region),
              label + " must join the adjacent region, without a detached partition");
    }

    private static void CheckCoastalHistory(Campaign campaign, ScenarioEntry entry, CoastHistory route)
    {
        if (route == CoastHistory.None) return;
        Check(campaign.ScenarioId is "2024" or "2024_neutral", "use a modern opening for the snapshot");
        using var files = new SaveFixtureDirectory("coastal-history");
        var coast = CoastalDistricts(campaign);
        var other = campaign.NationByTag("GEO");
        StatePartition.Annex(campaign, coast, other);
        var regions = coast.ToDictionary(p => p, p => campaign.ProvinceMap.ProvinceToState[p]);
        var copy = ReadCoastalHistory(files, campaign, entry, route);
        Check(copy.MapId == campaign.MapId && MapCatalog.ActiveMapId == campaign.MapId, "saved grid");
        Check(ScenarioWorldCheck.AttachMap(copy, out var error), error);
        foreach (var p in coast)
            Check(copy.ProvinceMap.ProvinceToNation[p] == other.MapIndex &&
                  copy.ProvinceController[p] == other.MapIndex && copy.ProvinceMap.ProvinceToState[p] == regions[p],
                  "a saved split must survive " + route + " at " + p);
        files.Passed();
    }

    private enum CoastHistory { None, Snapshot, Disk, Scenario }

    private static CoastHistory CoastRoute(string[] args)
    {
        if (args.Contains("--coast-snapshot")) return CoastHistory.Snapshot;
        if (args.Contains("--coast-slot")) return CoastHistory.Disk;
        if (args.Contains("--coast-world")) return CoastHistory.Scenario;
        return CoastHistory.None;
    }

    private static Campaign ReadCoastalHistory(SaveFixtureDirectory files, Campaign c, ScenarioEntry entry, CoastHistory route)
    {
        if (route == CoastHistory.Scenario)
        {
            var path = Path.Combine(files.Folder, "world.json");
            File.WriteAllText(path, SaveSystem.ExportScenarioJson(c, entry.Id));
            var authored = entry with { WorldFile = path };
            SwitchCoast(c);
            OpeningMap.Select(authored);
            return ScenarioLibrary.Create(authored, 42);
        }
        SaveLoadResult result;
        if (route == CoastHistory.Disk)
        {
            SaveSystem.Save(files.Folder, "coast", c, "");
            SwitchCoast(c);
            result = SaveSystem.Load(files.Folder, "coast", "", MapCatalog.ActiveEntry.CompiledProvinceCount);
        }
        else
        {
            var packet = SaveSystem.ExportNetworkSnapshot(c, "");
            SwitchCoast(c);
            result = SaveSystem.ImportNetworkSnapshot(packet, "");
        }
        Check(result.Success, result.Warning);
        return result.Campaign;
    }

    [TestSuite("--coastal-layers-only", IncludeInDefaultRun = false,
        Description = "A repeated map load clears stale rows but honours a fresh override, even an unchanged tag.")]
    private static void CoastalLayers(string[] args)
    {
        using var scope = new ScenarioCatalogScope();
        using var policy = ModOverlayPolicy.PushScope(Array.Empty<ModLayerSpec>(), out _);
        using var files = new SaveFixtureDirectory("coastal-layers");
        Select(MapCatalog.TacticalId);
        var mode = LayerMode(args);
        var campaign = mode == CoastLayer.Custom ? CustomOpening(files) : Campaign.CreateBootstrap(42);
        var loader = new ModLoader();
        loader.ApplyCampaignData(campaign);
        ProvinceOwnership.Merge("9456;GEO\n@40.90625,43.03125;GEO", "previous mod", null);
        loader.ApplyCampaignData(campaign);
        try
        {
            VerifyCoastalLayer(files, campaign, mode);
            files.Passed();
        }
        finally { ProvinceOwnership.ResetCatalog(); }
    }

    private static Campaign CustomOpening(SaveFixtureDirectory files)
    {
        var entry = ScenarioLibrary.Discover(Array.Empty<string>(), null).Single(x => x.Id == "2024");
        var path = Path.Combine(files.Folder, "scenario.json");
        File.WriteAllText(path, """{"id":"2024","name":"Other opening","player_country":"SRB"}""");
        return ScenarioLibrary.Create(entry with { ManifestFile = path }, 42);
    }

    private static CoastLayer LayerMode(string[] args)
    {
        if (args.Contains("--coast-custom")) return CoastLayer.Custom;
        if (args.Contains("--coast-clean")) return CoastLayer.Clean;
        if (args.Contains("--coast-exclude")) return CoastLayer.Excluded;
        return args.Contains("--coast-point") ? CoastLayer.Point : CoastLayer.Numeric;
    }

    private static void VerifyCoastalLayer(SaveFixtureDirectory files, Campaign campaign, CoastLayer mode)
    {
        var excluded = mode == CoastLayer.Excluded;
        var layers = excluded ? new[] { new ModLayerSpec("coast", false, Array.Empty<string>(),
            new[] { "history/provinces/zz_abkhazia_coastal_pockets.csv" }) } : Array.Empty<ModLayerSpec>();
        using var policy = ModOverlayPolicy.PushScope(layers, out var errors);
        Check(errors.Count == 0, "valid coast exclusion");
        if (mode is CoastLayer.Point or CoastLayer.Numeric) AddCoastalLayer(files, mode);
        Check(ScenarioWorldCheck.AttachMap(campaign, out var error), error);
        VerifyCoastalPriority(campaign, mode);
    }

    private enum CoastLayer { Numeric, Point, Excluded, Custom, Clean }

    private static void AddCoastalLayer(SaveFixtureDirectory files, CoastLayer mode)
    {
        var folder = Directory.CreateDirectory(Path.Combine(files.Folder, MapCatalog.TacticalId));
        var record = mode == CoastLayer.Numeric ? "9456;GEO" : "@40.90625,43.03125;GEO";
        File.WriteAllText(Path.Combine(folder.FullName, "override.csv"), "province;owner\n" + record);
        var messages = new System.Collections.Generic.List<string>();
        ProvinceOwnership.LoadDirectory(files.Folder, messages, MapCatalog.TacticalId);
        Check(messages.Count == 0, "valid point or ID layer");
    }

    private static void VerifyCoastalPriority(Campaign campaign, CoastLayer mode)
    {
        var coast = CoastalDistricts(campaign);
        Check(coast.SequenceEqual(new[] { 9456, 9484 }), "Tactical point fixture");
        var expected = mode switch
        {
            CoastLayer.Numeric => ("GEO", "ABK"),
            CoastLayer.Point => ("ABK", "GEO"),
            CoastLayer.Clean => ("ABK", "ABK"),
            _ => ("GEO", "GEO")
        };
        CheckLayerOwner(campaign, coast[0], campaign.NationByTag(expected.Item1));
        CheckLayerOwner(campaign, coast[1], campaign.NationByTag(expected.Item2));
        Console.WriteLine("PASS coastal layers: " + mode);
    }

    private static void CheckLayerOwner(Campaign campaign, int province, Nation expected) =>
        Check(campaign.ProvinceMap.ProvinceToNation[province] == expected.MapIndex &&
              campaign.ProvinceController[province] == expected.MapIndex, "explicit priority at " + province);

    private static void Select(string id) => Check(MapCatalog.SetActiveMap(id), "activate " + id);

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException("Opening grid: " + reason);
    }
}
