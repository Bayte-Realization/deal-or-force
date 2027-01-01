// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;

internal static partial class OpeningGridIdentityTests
{
    private sealed record CoastCase(Grid Grid, int Main, int Cells, int West, int East);

    private static CoastCase CoastOf(string family) => family switch
    {
        MapCatalog.StandardId => new(new(family, "world_standard_2024", 34140), 18735, 44, 18847, 18872),
        MapCatalog.CompactId => new(new(family, "world_compact_2024", 10370), 5090, 305, 5148, 5159),
        MapCatalog.TacticalId => new(new(family, "world_tactical_2024", 18493), 9344, 196, 9456, 9484),
        MapCatalog.GeographicId => new(new(family, "world_geographic_2024", 34000), 9270, 110, 9393, 9407),
        _ => throw new ArgumentException(family)
    };

    private static void SwitchCoast(Campaign world)
    {
        var family = OpeningMap.Family(world.MapId);
        Select(world.MapId == family ? CoastOf(family).Grid.Edition : family);
    }

    private static void CheckUnitedCoast(Campaign c)
    {
        var spec = CoastOf(OpeningMap.Family(c.MapId));
        var map = c.ProvinceMap;
        Check(map.ProvinceCount == spec.Grid.LegacyCount - 2, "two fewer provinces");
        Check(map.ProvinceToState[spec.Main] == 1711 && map.ProvinceToNation[spec.Main] == 259, "ABK region");
        CheckDistrictIds(c);
        Check(map.LandNeighbors[spec.Main].All(p => p != spec.Main && map.LandNeighbors[p].Contains(spec.Main)),
            "no self edge and reciprocal land graph");
        CheckCells(spec, map);
        if (c.MapId == OpeningMap.Standard2024) CheckBerlinTowns(map, spec);
        CheckCoastSupply(c, spec);
    }

    private static void CheckDistrictIds(Campaign c)
    {
        int[] expected = c.MapId switch
        {
            OpeningMap.Standard2024 => [18680, 18735, 18759, 18805, 18831, 18902],
            OpeningMap.Compact2024 => [5090],
            OpeningMap.Tactical2024 => [9344, 9423],
            OpeningMap.Geographic2024 => [9270, 9271, 9476],
            _ => throw new ArgumentException(c.MapId)
        };
        var map = c.ProvinceMap;
        var all = Enumerable.Range(1, map.ProvinceCount);
        Check(map.ProvincesOfState(1711).SequenceEqual(expected), "all ABK districts");
        Check(all.Where(p => map.ProvinceToNation[p] == 259).SequenceEqual(expected), "all ABK owners");
        Check(all.Where(p => c.ProvinceController[p] == 259).SequenceEqual(expected), "all ABK controllers");
    }

    private static void CheckCells(CoastCase spec, ProvinceTopology map)
    {
        var sources = WorldMapSource.States;
        var control = WorldMapSource.Control;
        var expected = ulong.Parse(File.ReadAllText(MapCatalog.ActiveEntry.RegionFingerprintPath));
        Check(MapRasterCatalog.RegionFingerprint(sources) == expected, "repaired region fingerprint");
        foreach (var (x, y) in new[] { (3530, 750), (3531, 750), (3534, 751), (3532, 750), (3534, 750) })
        {
            int cell = y * map.Width + x;
            Check(map.CellToProvince[cell] == spec.Main, $"joined shore at {x},{y}");
            Check(sources[cell] == 1711 && control[cell] == 259, "source agrees with topology");
        }
        var counts = new int[map.ProvinceCount + 1];
        foreach (var id in map.CellToProvince) counts[id]++;
        Check(counts[spec.Main] == spec.Cells && counts.Skip(1).All(n => n > 0), "uninterrupted grid");
    }

    private static void CheckBerlinTowns(ProvinceTopology map, CoastCase spec)
    {
        var towns = StatePartition.Townspeople(map);
        Check(towns[spec.West] == 378444 && towns[spec.East] == 61163, "town weights of both Berlins");
        Check(towns[spec.Main] == 81546, "original weight of the joined district");
        const string mod = """{"provinces":34138,"townspeople":{"34139":"outside","18847":17}}""";
        try
        {
            StatePartition.MergeTownspeople(mod, null);
            Check(StatePartition.Townspeople(map)[spec.West] == 17, "local grid table skips out-of-range keys");
        }
        finally { StatePartition.ResetTownspeople(); }
    }

    private static void CheckCoastSupply(Campaign c, CoastCase spec)
    {
        LogisticsSystem.Tick(c);
        var map = c.NationByTag("ABK").MapIndex;
        var held = LogisticsSystem.ControlledProvinces(c, map);
        Check(held.Count(p => p == spec.Main) == 1, "one supply entry for the united coast");
        Check(!held.Contains(spec.West) && !held.Contains(spec.East), "reused IDs are outside ABK");
        var expected = Enumerable.Range(1, c.ProvinceMap.ProvinceCount).Where(p => c.ProvinceController[p] == map);
        Check(held.OrderBy(p => p).SequenceEqual(expected), "supply and campaign control agree");
    }

    [TestSuite("--coastal-correspondence-only", IncludeInDefaultRun = false,
        Description = "Compare the prepared crosswalk with a raster walk and every old cell with the new grid.")]
    private static void CoastCorrespondence(string[] args)
    {
        using var scope = new ScenarioCatalogScope();
        var family = args.FirstOrDefault(a => a.StartsWith("--coast-map=", StringComparison.Ordinal))?.Split('=')[1];
        var spec = CoastOf(family ?? MapCatalog.StandardId);
        var grid = spec.Grid;
        Select(grid.Family);
        var before = CoastDigest(grid);
        var old = MapProvinceGrid.Load(grid.Family);
        Select(grid.Edition);
        Check(before.SequenceEqual(CoastDigest(grid)), "same PNG and definition inputs after switch");
        CompareCoastPixels(old, spec);
        CompareCoastCrosswalk(spec);
        Console.WriteLine("PASS coastal correspondence " + grid.Edition);
    }

    private static byte[] CoastDigest(Grid grid) =>
        ProvinceCrosswalk.InputDigest(MapProvinceGrid.FilesOf(MapCatalog.StandardId), MapProvinceGrid.FilesOf(grid.Edition));

    private static void CompareCoastPixels(MapProvinceGrid old, CoastCase spec)
    {
        var grid = MapProvinceGrid.Load(spec.Grid.Edition);
        Check(grid.ProvinceCount == old.ProvinceCount - 2 && grid.Cells.Length == old.Cells.Length, "same dimensions");
        var ids = Enumerable.Range(0, old.ProvinceCount + 1).ToArray();
        ids[spec.West] = ids[spec.East] = spec.Main;
        ids[^2] = spec.West;
        ids[^1] = spec.East;
        for (int i = 0; i < old.Cells.Length; i++)
            if (grid.Cells[i] != ids[old.Cells[i]]) throw new Exception($"coastal mismatch at cell {i}");
    }

    private static void CompareCoastCrosswalk(CoastCase spec)
    {
        var to = spec.Grid.Edition;
        var stored = ProvinceCrosswalk.Resolve(MapCatalog.StandardId, to, null, null, true, false, out var prepared);
        Check(prepared, "prepared crosswalk from Standard");
        var raw = ProvinceCrosswalk.Resolve(MapCatalog.StandardId, to, null, null, false, false, out _);
        Check(stored.SourceOf.SequenceEqual(raw.SourceOf) && stored.TargetOf.SequenceEqual(raw.TargetOf), "all correspondences");
        Check(stored.ToTarget(18847) == spec.Main && stored.ToTarget(18872) == spec.Main, "both coast sources");
        if (to == OpeningMap.Standard2024)
            Check(stored.ToTarget(34139) == spec.West && stored.ToTarget(34140) == spec.East, "both Berlin sources");
    }

    [TestSuite("--coastal-policy-only", IncludeInDefaultRun = false,
        Description = "Check four picker grids, both modern bookmarks, authored worlds and mod precedence.")]
    public static void CoastalPolicy()
    {
        using var scope = new ScenarioCatalogScope();
        using var policy = ModOverlayPolicy.PushScope(Array.Empty<ModLayerSpec>(), out _);
        using var files = new SaveFixtureDirectory("coastal-policy");
        var entries = ScenarioLibrary.Discover(Array.Empty<string>(), null).ToDictionary(e => e.Id);
        foreach (var family in MapCatalog.WorldIds)
        {
            var grid = CoastOf(family).Grid;
            VerifyCoastCatalog(grid, entries["2024"]);
            VerifyCoastCatalog(grid, entries["2024_neutral"]);
            OpeningMap.Select(entries["1854"]);
            Check(MapCatalog.ActiveMapId == family, "return to earlier family " + family);
        }
        VerifyCoastMods(files, entries["2024"]);
        VerifyCoastManifests(files, entries["2024"]);
        VerifyCoastModLayers(entries["2024_neutral"]);
        files.Passed();
        Console.WriteLine("PASS coastal policy");
    }

    private static void VerifyCoastCatalog(Grid grid, ScenarioEntry entry)
    {
        var id = grid.Edition;
        Select(grid.Family);
        Check(MapCatalog.ShippedGrids.Contains(id) && !MapCatalog.AvailableMaps.Any(p => p.Id == id), "hidden " + id);
        Check(OpeningMap.ForNewGame(id, null, null) == grid.Family, "no implicit tool selection");
        OpeningMap.Select(null, Array.Empty<string>());
        Check(MapCatalog.ActiveMapId == id, "ordinary new game " + id);
        OpeningMap.Select(entry);
        Check(MapCatalog.ActiveMapId == id && MapCatalog.ActiveEntry.CompiledProvinceCount == grid.LegacyCount - 2, id);
        Check(!MapCacheScope.CanShareStandard(MapBootCache.BootRasterFileName, MapCatalog.ActiveEntry), "fresh coastal regions");
        Check(MapCacheScope.CanShareStandard(MapBootCache.HydrologyFileName, MapCatalog.ActiveEntry), "shared hydrology");
        Check(MapCatalog.ResolveSaveMapId(null, grid.LegacyCount, id) == grid.Family, "legacy count " + id);
        Check(MapCatalog.ResolveSaveMapId(null, grid.LegacyCount - 2, id) != id, "never infer an edition");
        Check(ScenarioMapVersion.Resolve((grid.LegacyCount, grid.Family)).Target.Id == grid.Family, "authored family");
        Check(OpeningMap.ForNewGame(id, entry with { WorldFile = "world.json" }, []) == grid.Family, "explicit world");
        Check(OpeningMap.ForNewGame(id, entry with { ManifestFile = "scenario.json" }, []) == grid.Family, "other manifest");
    }

    private static void VerifyCoastMods(SaveFixtureDirectory files, ScenarioEntry entry)
    {
        const string family = MapCatalog.TacticalId;
        const string id = OpeningMap.Tactical2024;
        var root = Path.Combine(files.Folder, "workspace");
        ContentWorkbench.EnsureMod(root);
        Check(OpeningMap.ForNewGame(family, entry, [root]) == id, "empty workspace");
        foreach (var folder in new[] { "localization", "music", "sound" })
            Directory.CreateDirectory(Path.Combine(root, folder));
        Check(OpeningMap.ForNewGame(family, entry, [root]) == id, "presentation only");
        foreach (var folder in new[] { "maps", "map_data", "scripts", "common", "corecode", "events", "scenarios", "history" })
        {
            var mod = Directory.CreateDirectory(Path.Combine(files.Folder, "with_" + folder));
            Directory.CreateDirectory(Path.Combine(mod.FullName, folder));
            Check(OpeningMap.ForNewGame(id, entry, [root, mod.FullName]) == family, "protect " + folder);
        }
        var dir = Directory.CreateDirectory(Path.Combine(root, "history", "provinces", family));
        File.WriteAllText(Path.Combine(dir.FullName, "override.csv"), "province;owner\n9456;GEO");
        Check(OpeningMap.ForNewGame(id, null, [root]) == family, "numeric province in ordinary start");
        AlternateScenario(CoastOf(family).Grid, entry, Path.Combine(files.Folder, "author"));
    }

    private static void VerifyCoastManifests(SaveFixtureDirectory files, ScenarioEntry entry)
    {
        const string family = MapCatalog.TacticalId;
        var root = Directory.CreateDirectory(Path.Combine(files.Folder, "custom")).FullName;
        Directory.CreateDirectory(Path.Combine(root, "interface"));
        var manifest = Path.Combine(root, "manifest.json");
        File.WriteAllText(manifest, """{"id":"test","replace_paths":["game/music"]}""");
        Check(OpeningMap.ForNewGame(family, entry, [root]) == OpeningMap.Tactical2024, "music manifest");
        foreach (var json in new[]
        {
            """{"id":"test","exclude_paths":["game//history/provinces/zz_abkhazia_coastal_pockets.csv"]}""",
            """{"id":"test","replace_paths":["game/history/provinces"]}""",
            """{"id":"test","total_conversion":true}""",
            """{"id":"test","GDSCRIPT_ENTRY":"interface/map.gd"}"""
        })
        {
            File.WriteAllText(manifest, json);
            Check(OpeningMap.ForNewGame(family, entry, [root]) == family, "declared mod in picker");
            Check(OpeningMap.ForNewGame(family, null, [root]) == family, "declared mod at startup");
        }
    }

    private static void VerifyCoastModLayers(ScenarioEntry entry)
    {
        const string family = MapCatalog.CompactId;
        var excluded = new ModLayerSpec("except", false, [], ["history/provinces/zz_abkhazia_coastal_pockets.csv"]);
        var replaced = new ModLayerSpec("instead", false, ["game//history/provinces"], []);
        foreach (var layer in new[] { excluded, replaced })
        {
            using var mod = ModOverlayPolicy.PushScope([layer], out var errors);
            Check(errors.Count == 0 && OpeningMap.ForNewGame(family, entry, []) == family, "honour " + layer.ModId);
        }
        var media = new ModLayerSpec("listen", false, ["music"], []);
        using var songs = ModOverlayPolicy.PushScope([media], out var warnings);
        Check(warnings.Count == 0 && OpeningMap.ForNewGame(family, entry, []) == OpeningMap.Compact2024, "music layer");
    }

    [TestSuite("--coastal-mod-raster-only", IncludeInDefaultRun = false,
        Description = "A modded public raster with an edition's size needs the installed replacement.")]
    public static void CoastalModRaster()
    {
        using var files = new SaveFixtureDirectory("coastal-raster");
        using var scope = new ScenarioCatalogScope();
        using var policy = ModOverlayPolicy.PushScope(Array.Empty<ModLayerSpec>(), out _);
        var modern = ScenarioLibrary.Discover(Array.Empty<string>(), null).Single(x => x.Id == "2024");
        Select(OpeningMap.Compact2024);
        var edition = MapCatalog.ActiveEntry;
        var source = Create(modern, edition.Id);
        source.MapId = MapCatalog.CompactId;
        SaveSystem.Save(files.Folder, "raster", source, "");
        Select(MapCatalog.CompactId);
        var count = edition.CompiledProvinceCount;
        Check(!SaveSystem.Load(files.Folder, "raster", "", count).Success, "stock Compact rejects a conflicting count");
        try
        {
            MapRasterCatalog.ApplyDirectory(edition.Directory, null);
            var load = SaveSystem.Load(files.Folder, "raster", "", count);
            Check(load.Success && load.Campaign.MapId == MapCatalog.CompactId, "mod keeps its own raster " + load.Warning);
        }
        finally { MapRasterCatalog.ResetCatalog(); }
        files.Passed();
        Console.WriteLine("PASS coastal mod raster");
    }

    [TestSuite("--coastal-berlin-only", IncludeInDefaultRun = false,
        Description = "Load a synthetic pre-Berlin 34,138-slot save and a separately named 34,138-slot 2024 world.")]
    public static void CoastalBerlin()
    {
        using var files = new SaveFixtureDirectory("coastal-berlin");
        using var scope = new ScenarioCatalogScope();
        using var policy = ModOverlayPolicy.PushScope(Array.Empty<ModLayerSpec>(), out _);
        var modern = ScenarioLibrary.Discover(Array.Empty<string>(), null).Single(x => x.Id == "2024");
        Select(MapCatalog.StandardId);
        var old = BeforeBerlinFixture(Create(modern, MapCatalog.StandardId));
        LoadBeforeBerlin(files, old);
        EditBeforeBerlin(files, old);
        old.Remove("MapId");
        old.Remove("EmbeddedMetadata");
        LoadBeforeBerlin(files, old);
        Select(OpeningMap.Standard2024);
        var current = Create(modern, OpeningMap.Standard2024);
        Check(MapCatalog.TryGet(MapCatalog.StandardId, out var family), "Standard installed");
        RoundTrip(files, current, family);
        files.Passed();
        Console.WriteLine("PASS coastal Berlin migration and current-grid identity");
    }

    private static void EditBeforeBerlin(SaveFixtureDirectory files, JsonObject old)
    {
        const string id = "old_berlin";
        var root = Path.Combine(files.Folder, "scenarios");
        var dir = Directory.CreateDirectory(Path.Combine(root, id)).FullName;
        var path = Path.Combine(dir, "world.json");
        File.WriteAllText(path, old.ToJsonString());
        var prior = Digest(path);
        File.WriteAllText(Path.Combine(dir, "scenario.json"),
            """{"id":"old_berlin","name":"Earlier world","world":"world.json","player_country":"SRB"}""");
        var entry = ScenarioLibrary.Discover(Array.Empty<string>(), root).Single(e => e.Id == id);
        Select(OpeningMap.Standard2024);
        var draft = ScenarioMapDraft.OpenForEditing(entry, 34138, files.Folder, "unused");
        Check(draft.MapId == MapCatalog.StandardId && draft.ProvinceCount == 34140, "legacy world draft");
        Check(draft.OwnerAt(34139) == draft.OwnerAt(14419) && draft.OwnerAt(34140) == draft.OwnerAt(14273), "draft Berlin");
        Check(MapCatalog.ActiveMapId == OpeningMap.Standard2024, "editor preserves running map");
        OpeningMap.Select(entry);
        var world = ScenarioLibrary.Create(entry, 42, 34138);
        Check(world.MapId == MapCatalog.StandardId, "legacy world import");
        Check(ScenarioWorldCheck.AttachMap(world, out var error), "legacy world " + error);
        Check(world.ProvinceMap.ProvinceCount == 34140 && world.ProvinceController.Length == 34141, "legacy world size");
        Check(world.ProvinceController[34140] == world.ProvinceController[14273], "imported Berlin");
        Check(prior.SequenceEqual(Digest(path)), "no rewrite of the old world");
    }

    private static JsonObject BeforeBerlinFixture(Campaign world)
    {
        var node = JsonNode.Parse(SaveSystem.ExportScenarioJson(world, "2024"))!.AsObject();
        const int count = 34138;
        node["ProvinceCount"] = count;
        node["MapId"] = MapCatalog.StandardId;
        foreach (var field in new[] { "ProvinceOwner", "ProvinceController", "ProvinceState", "ProvinceOccupation" })
        {
            var array = node[field]!.AsArray();
            while (array.Count > count + 1) array.RemoveAt(array.Count - 1);
        }
        MoveBerlinGarrison(node["Armies"]!.AsArray(), count);
        node.Remove("ScenarioTerritories");
        return node;
    }

    private static void MoveBerlinGarrison(JsonArray armies, int count)
    {
        foreach (var army in armies)
            if (army?["ProvinceId"]?.GetValue<int>() > count) army!["ProvinceId"] = 14419;
    }

    private static void LoadBeforeBerlin(SaveFixtureDirectory files, JsonObject old)
    {
        var slot = old.ContainsKey("MapId") ? "named" : "anonymous";
        var path = Path.Combine(files.Folder, slot + ".dofsave");
        File.WriteAllText(path, old.ToJsonString());
        var prior = Digest(path);
        Select(OpeningMap.Standard2024);
        var version = ScenarioMapVersion.Resolve(ScenarioMapConversion.ReadMapOfFile(path));
        Check(version.Target.Id == MapCatalog.StandardId && !version.NeedsConversion, "pre-Berlin authored world");
        var load = SaveSystem.Load(files.Folder, slot, "", MapCatalog.ActiveEntry.CompiledProvinceCount);
        Check(load.Success && load.Campaign.MapId == MapCatalog.StandardId, slot + " " + load.Warning);
        Check(ScenarioWorldCheck.AttachMap(load.Campaign, out var error), error);
        var map = load.Campaign.ProvinceMap;
        Check(map.ProvinceCount == 34140 && map.ProvinceToNation[34139] == map.ProvinceToNation[14419], slot + " west");
        Check(load.Campaign.ProvinceController[34140] == load.Campaign.ProvinceController[14273], slot + " east");
        Check(prior.SequenceEqual(Digest(path)), "no rewrite of the old slot");
    }
}
