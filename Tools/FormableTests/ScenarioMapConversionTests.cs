using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;

/// <summary>
/// A scenario made on one map format opened on another. Until 2 December a world file opened only on the
/// map it was made on; the other two refused it as "requires a complete political layer for the current map".
/// The real maps are laid over each other here, and a real world is carried from the standard map to the
/// compact one and played on it.
/// </summary>
static partial class ScenarioMapConversionTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("FAIL scenario map conversion: " + label);
        Console.WriteLine("PASS scenario map conversion: " + label);
    }

    [TestSuite("--scenario-map-conversion-only", IncludeInDefaultRun = true,
        Description = "Province crosswalks between map formats, and a real scenario world carried from one map to another and played there.")]
    public static void Run()
    {
        SmallGrids();
        var cache = Path.Combine(Path.GetTempPath(), "dof-crosswalk-" + Guid.NewGuid().ToString("N"));
        var before = MapCatalog.ActiveMapId;
        ProvinceCrosswalk.CacheDirectory = cache;
        try
        {
            RealMaps(cache);
            var world = RealWorldCarriedAndPlayed(cache);
            DraftVersions(world, cache);
            CountryTablesOnEveryMap(cache);
        }
        finally
        {
            ProvinceCrosswalk.CacheDirectory = null;
            MapCatalog.SetActiveMap(before);
            if (Directory.Exists(cache)) Directory.Delete(cache, true);
        }
    }

    private static void SmallGrids()
    {
        // 4x2 cells. Source: provinces 1 (left half) and 2 (right half). Target: 1 covers three cells of the
        // left, 2 one cell of the left and the right half, 3 nothing (an island of its own region).
        ushort[] from = { 1, 1, 2, 2, 1, 1, 2, 2 };
        ushort[] to = { 1, 1, 2, 2, 1, 2, 2, 2 };
        var walk = ProvinceCrosswalk.Build("a", from, 2, "b", to, 3, new ushort[] { 0, 7, 8 }, new ushort[] { 0, 7, 8, 8 });
        Check(walk.FromSource(1) == 1 && walk.FromSource(2) == 2, "each target province takes the source province covering most of it");
        Check(walk.ToTarget(1) == 1 && walk.ToTarget(2) == 2, "and each source province the target province covering most of it");
        Check(walk.FromSource(3) == 2, "a province no cell reaches takes a province of its own region");
        var tie = ProvinceCrosswalk.Build("a", new ushort[] { 2, 1 }, 2, "b", new ushort[] { 1, 1 }, 1);
        Check(tie.FromSource(1) == 1, "a tie goes to the lower id, so the answer depends on the grids alone");
        CheckRailDestination(tie);
        var same = ProvinceCrosswalk.Identity("a", 5);
        Check(same.IsIdentity && same.ToTarget(5) == 5 && same.FromSource(3) == 3, "a map laid over itself is itself");
        var refused = false;
        try { ProvinceCrosswalk.Build("a", new ushort[4], 1, "b", new ushort[5], 1); }
        catch (InvalidDataException) { refused = true; }
        Check(refused, "rasters of different sizes are refused");
    }

    private static void CheckRailDestination(ProvinceCrosswalk walk)
    {
        const string json = """
            {"ProvinceCount":2,"ProvinceOwner":[0,1,1],"ProvinceState":[0,1,1],
             "ProvinceController":[0,1,1],"ProvinceOccupation":[0,0,0],
             "Armies":[{"OrderProvinceId":2,"RedeployTarget":2,"Route":[2]},{"RedeployTarget":-1}],
             "ModState":{"RedeployTarget":2}}
            """;
        var converted = JsonNode.Parse(ScenarioMapConversion.Convert(json, walk, out _))!;
        var armies = converted["Armies"]!.AsArray();
        Check(armies[0]!["OrderProvinceId"]!.GetValue<int>() == 1 &&
              armies[0]!["RedeployTarget"]!.GetValue<int>() == 1,
            "the order and rail destination move to the same province");
        Check(armies[1]!["RedeployTarget"]!.GetValue<int>() == -1 &&
              converted["ModState"]!["RedeployTarget"]!.GetValue<int>() == 2,
            "no destination and private mod data remain unchanged");
    }

    private static void RealMaps(string cache)
    {
        MapCatalog.SetActiveMap(MapCatalog.StandardId);
        var clock = Stopwatch.StartNew();
        var standard = MapProvinceGrid.Load(MapCatalog.StandardId);
        var compact = MapProvinceGrid.Load(MapCatalog.CompactId);
        var tactical = MapProvinceGrid.Load(MapCatalog.TacticalId);
        var loadMs = clock.ElapsedMilliseconds;
        Check(standard.ProvinceCount == 34_140 && tactical.ProvinceCount == 18_493 && compact.ProvinceCount == 10_370 &&
              standard.Cells.Length == compact.Cells.Length && compact.Cells.Length == tactical.Cells.Length,
            $"the three maps read without the engine, cell for cell the same raster ({loadMs} ms for three)");

        foreach (var (from, to) in new[] { (standard, compact), (standard, tactical), (compact, standard), (tactical, compact) })
        {
            clock.Restart();
            var walk = ProvinceCrosswalk.Build(from.MapId, from.Cells, from.ProvinceCount, to.MapId, to.Cells, to.ProvinceCount, from.StateOf, to.StateOf);
            var buildMs = clock.ElapsedMilliseconds;
            var reached = Enumerable.Range(1, to.ProvinceCount).Count(t => walk.FromSource(t) > 0);
            var sameRegion = Enumerable.Range(1, to.ProvinceCount).Count(t =>
                walk.FromSource(t) > 0 && from.StateOf[walk.FromSource(t)] == to.StateOf[t]);
            Check(reached == to.ProvinceCount,
                $"{from.MapId} -> {to.MapId}: every one of {to.ProvinceCount:N0} provinces has a partner ({buildMs} ms)");
            Check(sameRegion >= to.ProvinceCount * 0.995,
                $"{from.MapId} -> {to.MapId}: the partner lies in the same region for {sameRegion * 100.0 / to.ProvinceCount:F2}%");
        }

        // The compact map's own 2024 owners (definition.csv's nation_id) against the standard map's carried over.
        var nationsOf = (string id) => File.ReadLines(MapProvinceGrid.FilesOf(id).Definition).Skip(1)
            .Select(l => l.Split(';')).Where(p => p.Length > 5 && int.TryParse(p[0], out _))
            .ToDictionary(p => int.Parse(p[0]), p => int.Parse(p[5]));
        var stdNation = nationsOf(MapCatalog.StandardId);
        var compactNation = nationsOf(MapCatalog.CompactId);
        var toCompact = ProvinceCrosswalk.Build(standard.MapId, standard.Cells, standard.ProvinceCount, compact.MapId, compact.Cells, compact.ProvinceCount, standard.StateOf, compact.StateOf);
        var agree = compactNation.Count(pair => stdNation.GetValueOrDefault(toCompact.FromSource(pair.Key)) == pair.Value);
        Check(agree >= compactNation.Count * 0.99,
            $"the standard map's 2024 owners carried to the compact map agree with its own for {agree * 100.0 / compactNation.Count:F2}% of provinces");

        CheckCache(standard, toCompact, cache);
    }

    private static ProvinceTopology Topology(string mapId)
    {
        MapCatalog.SetActiveMap(mapId);
        Check(MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
            WorldMapSource.Width, WorldMapSource.Height, out var map, out var why) && map is not null, $"the real {mapId} map builds ({why})");
        return map;
    }

    private static string RealWorldCarriedAndPlayed(string cache)
    {
        var standardMap = Topology(MapCatalog.StandardId);
        var world = Campaign.CreateBootstrap(20261202);
        world.AttachProvinceTopology(standardMap);
        world.IsPaused = false;
        world.Defines.HoursPerTick = 24;
        for (var day = 0; day < 20; day++) world.TickDay();
        Check(string.IsNullOrEmpty(world.SimulationFault), "a real standard world runs twenty days: " + world.SimulationFault);
        var json = SaveSystem.ExportScenarioJson(world, "carried");
        var (count, mapId) = ScenarioMapConversion.ReadMap(json);
        Check(count == 34_140 && mapId == MapCatalog.StandardId, $"the world file says which map it was made on ({mapId}, {count})");

        var russia = world.NationByTag("RUS");
        var moscow = russia.CapitalProvinceId;

        var walk = ProvinceCrosswalk.Between(MapCatalog.StandardId, MapCatalog.CompactId,
            MapProvinceGrid.FromTopology(MapCatalog.StandardId, standardMap), cache);
        var carried = ScenarioMapConversion.Convert(json, walk, out var report);
        Console.WriteLine($"  carried: places={report.PlacesMoved} cleared=[{string.Join(",", report.Cleared)}] unknown=[{string.Join(",", report.Unknown)}]");
        Check(report.Unknown.Count == 0, "nothing in the world names a province in a way the conversion does not know: " + string.Join(", ", report.Unknown));
        var node = JsonNode.Parse(carried)!;
        Check(node["ProvinceCount"]!.GetValue<int>() == 10_370 && node["MapId"]!.GetValue<string>() == MapCatalog.CompactId &&
              node["ProvinceOwner"]!.AsArray().Count == 10_371, "the carried world is a compact world");

        var compactMap = Topology(MapCatalog.CompactId);
        var played = SaveSystem.ImportScenarioJson(carried, "carried", compactMap.ProvinceCount);
        played.AttachProvinceTopology(compactMap);
        Check(played.Nations.Count == world.Nations.Count && played.States.Count == world.States.Count,
            $"every country and region came along ({played.Nations.Count}, {played.States.Count})");
        var playedRussia = played.NationByTag("RUS");
        var russianBefore = Enumerable.Range(1, world.ProvinceMap.ProvinceCount).Count(p => world.ProvinceMap.ProvinceToNation[p] == russia.MapIndex);
        var russianAfter = Enumerable.Range(1, compactMap.ProvinceCount).Count(p => played.ProvinceMap.ProvinceToNation[p] == playedRussia.MapIndex);
        Check(moscow > 0 && russianAfter > 0 && played.ProvinceMap.ProvinceToNation[walk.ToTarget(moscow)] == playedRussia.MapIndex,
            $"a country keeps its land on the other map (Russia {russianBefore:N0} -> {russianAfter:N0} provinces)");
        Check(played.Armies.All(a => a.ProvinceId <= compactMap.ProvinceCount) &&
              played.Nations.All(n => n.CapitalProvinceId <= compactMap.ProvinceCount),
            "armies and capitals stand on provinces of the compact map");
        played.IsPaused = false;
        played.Defines.HoursPerTick = 24;
        for (var day = 0; day < 10; day++) played.TickDay();
        Check(string.IsNullOrEmpty(played.SimulationFault), "and the carried world plays ten days on the compact map: " + played.SimulationFault);

        var back = ScenarioMapConversion.Convert(carried, ProvinceCrosswalk.Between(MapCatalog.CompactId, MapCatalog.StandardId,
            MapProvinceGrid.FromTopology(MapCatalog.CompactId, compactMap), cache), out _);
        var backNode = JsonNode.Parse(back)!;
        var originalOwners = JsonNode.Parse(json)!["ProvinceOwner"]!.AsArray();
        var returnedOwners = backNode["ProvinceOwner"]!.AsArray();
        var same = Enumerable.Range(1, 34_140).Count(p => originalOwners[p]!.GetValue<int>() == returnedOwners[p]!.GetValue<int>());
        Check(same >= 34_140 * 0.98, $"carried there and back, {same * 100.0 / 34_140:F2}% of standard provinces have their owner again");
        return json;
    }

    // A country drawn on the compact map gets its province table on every shipped map.
    private static void CountryTablesOnEveryMap(string cache)
    {
        MapCatalog.SetActiveMap(MapCatalog.CompactId);
        var compact = MapProvinceGrid.Load(MapCatalog.CompactId);
        var standard = MapProvinceGrid.Load(MapCatalog.StandardId);
        // Every compact province of one region, as the editor would list them.
        var region = compact.StateOf.Skip(1).First(s => s != 0 && !LakeRegions.IsLakeRegion(s) &&
            compact.StateOf.Count(x => x == s) >= 3);
        var mine = Enumerable.Range(1, compact.ProvinceCount).Where(p => compact.StateOf[p] == region).ToList();
        var document = new CountryEditorDocument { Tag = "RHEIN", Colour = "#3A5F8F", MapId = MapCatalog.CompactId };
        document.Names["english"] = ("Rhine Confederation", "Rhenish");
        foreach (var p in mine) document.Ownership.Add((p, "RHEIN"));
        var files = document.Files();
        string Table(string map) => files.GetValueOrDefault($"history/provinces/{map}/90_editor_rhein.csv") ?? "";
        int[] Rows(string map) => Table(map).Split('\n').Select(l => l.Split(';')).Where(c => c.Length >= 2 && int.TryParse(c[0], out _))
            .Select(c => int.Parse(c[0])).ToArray();
        var onStandard = Rows(MapCatalog.StandardId);
        Check(Rows(MapCatalog.CompactId).Length == mine.Count && MapCatalog.WorldIds.All(map => Rows(map).Length > 0) &&
              Table(MapCatalog.StandardId).Contains("Carried from the table drawn on world_compact", StringComparison.Ordinal),
            $"country tables per map: {string.Join(", ", MapCatalog.WorldIds.Select(map => $"{map} {Rows(map).Length}"))}");
        Check(onStandard.All(p => standard.StateOf[p] == region),
            "and on the standard map it holds provinces of the same region only");
        var root = Path.Combine(cache, "country");
        document.Write(root);
        document.Ownership.Clear();
        document.Write(root);
        Check(!File.Exists(Path.Combine(root, "history", "provinces", MapCatalog.StandardId, "90_editor_rhein.csv")) &&
              File.Exists(Path.Combine(root, "history", "provinces", MapCatalog.StandardId, "90_editor_rhein.csv.bak")),
            "taking the regions back leaves no stale table on another map (kept as .bak)");
        var single = new CountryEditorDocument { Tag = "RHEIN", Colour = "#3A5F8F", MapId = MapCatalog.CompactId, AllMaps = false };
        single.Ownership.Add((mine[0], "RHEIN"));
        Check(single.Files().Keys.Count(k => k.StartsWith("history/provinces/", StringComparison.Ordinal)) == 1,
            "and with AllMaps off it writes this map's table alone");
    }

    // The editor's side: a draft carried to another map, saved as that map's world, opened again on each map.
    private static void DraftVersions(string standardWorld, string cache)
    {
        MapCatalog.SetActiveMap(MapCatalog.StandardId);
        var root = Path.Combine(cache, "mod");

        // Looking at the other formats and coming back loses nothing, and a carry goes on from the original.
        var looked = new ScenarioMapDraft(standardWorld, 34_140, "maps_look");
        var lookCompact = looked.CarryTo(MapCatalog.CompactId);
        var lookTactical = lookCompact.CarryTo(MapCatalog.TacticalId);
        var lookBack = lookTactical.CarryTo(MapCatalog.StandardId);
        Check(lookTactical.CarriedFrom == MapCatalog.StandardId,
            "a draft looked at and not changed is carried on from the world it came from, not from the look");
        Check(lookBack.CarryReport is null && Enumerable.Range(1, 34_140).All(p => lookBack.OwnerAt(p) == looked.OwnerAt(p) && lookBack.StateAt(p) == looked.StateAt(p)),
            "and back on its own map it is that world again, province for province");
        var touched = lookCompact.CarryTo(MapCatalog.TacticalId);
        var someone = touched.Countries.First(c => c.Tag == "DEU");
        var otherProvince = Enumerable.Range(1, touched.ProvinceCount).First(p => touched.OwnerAt(p) != 0 && touched.OwnerAt(p) != someone.MapIndex);
        touched.Paint(otherProvince, someone.MapIndex, touched.Regions.First(r => r.Owner == someone.MapIndex).MapIndex);
        touched.EndStroke();
        var touchedBack = touched.CarryTo(MapCatalog.StandardId);
        Check(touchedBack.CarryReport is not null && touchedBack.CarriedFrom == MapCatalog.TacticalId,
            "a draft changed on the other map is carried back with the change");

        var draft = new ScenarioMapDraft(standardWorld, 34_140, "maps_probe");
        Check(draft.MapId == MapCatalog.StandardId && draft.HomeMapId == MapCatalog.StandardId, "a draft knows the map it is drawn on");
        draft.Save(root, "Maps probe");
        var folder = Path.Combine(root, "scenarios", "maps_probe");
        Check(File.Exists(Path.Combine(folder, "world.json")) && !File.ReadAllText(Path.Combine(folder, "scenario.json")).Contains("\"worlds\""),
            "its first save is world.json, for the map it was drawn on");

        var compactGrid = MapProvinceGrid.Load(MapCatalog.CompactId);
        var onCompact = draft.CarryTo(MapCatalog.CompactId, compactGrid);
        Check(onCompact.MapId == MapCatalog.CompactId && onCompact.ProvinceCount == 10_370 && onCompact.CarryReport is not null &&
              onCompact.CarriedFrom == MapCatalog.StandardId && onCompact.Dirty && !onCompact.CanUndo,
            "carried to the compact map, the draft is a compact draft, unsaved there, with its own undo history");
        var owner = onCompact.Countries.First(c => c.Tag == "FRA");
        var region = onCompact.Regions.First(r => r.Owner == owner.MapIndex);
        var painted = Enumerable.Range(1, onCompact.ProvinceCount).First(p => onCompact.OwnerAt(p) != 0 && onCompact.OwnerAt(p) != owner.MapIndex);
        onCompact.Paint(painted, owner.MapIndex, region.MapIndex);
        onCompact.EndStroke();
        onCompact.Save(root);
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "scenario.json")))!;
        Check(File.Exists(Path.Combine(folder, "world.world_compact.json")) &&
              manifest["world"]!.GetValue<string>() == "world.json" &&
              manifest["worlds"]?["world_compact"]?.GetValue<string>() == "world.world_compact.json",
            "saved there, it is the scenario's compact world beside world.json, and the manifest names it");
        Check(ScenarioMapConversion.ReadMapOfFile(Path.Combine(folder, "world.world_compact.json")) == (10_370, MapCatalog.CompactId) &&
              ScenarioMapConversion.ReadMapOfFile(Path.Combine(folder, "world.json")) == (34_140, MapCatalog.StandardId),
            "each world file says its map, read from its head");

        var backHome = onCompact.CarryTo(MapCatalog.StandardId);
        Check(backHome.MapId == MapCatalog.StandardId && backHome.CarryReport is null && !backHome.Dirty,
            "switching back opens the standard world as saved, not a copy carried back");
        var again = backHome.CarryTo(MapCatalog.CompactId, compactGrid);
        Check(again.CarryReport is null && again.OwnerAt(painted) == owner.MapIndex,
            "and the compact world comes back with the province painted on it");

        var entry = ScenarioLibrary.Discover(new[] { root }, null).First(e => e.Id == "maps_probe");
        MapCatalog.SetActiveMap(MapCatalog.CompactId);
        Check(ScenarioLibrary.WorldFileFor(entry, MapCatalog.CompactId).EndsWith("world.world_compact.json", StringComparison.Ordinal),
            "the library opens the compact world on the compact map");
        var playedCompact = ScenarioLibrary.Create(entry, 7);
        Check(ScenarioLibrary.LastConversion is null && playedCompact.Nations.Count > 0, "as saved, with nothing carried");
        MapCatalog.SetActiveMap(MapCatalog.TacticalId);
        ScenarioLibrary.Create(entry, 7);
        Check(ScenarioLibrary.LastConversion is { FromMapId: MapCatalog.StandardId, ToCount: 18_493 },
            "a map it has no world for gets world.json carried over when the scenario starts");
        var opened = ScenarioMapDraft.OpenForEditing(entry, 18_493, root, "maps_probe_copy");
        Check(opened.MapId == MapCatalog.TacticalId && opened.CarriedFrom == MapCatalog.StandardId && opened.Dirty && opened.Id == "maps_probe",
            "and the editor opens it on the running map, carried, to be saved as that map's world");
    }
}
