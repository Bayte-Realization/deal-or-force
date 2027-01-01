// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static partial class OpeningGridIdentityTests
{
    private const int Government = 8709;
    private const int Front = 10371;

    [TestSuite("--salvador-1986-only", IncludeInDefaultRun = false,
        Description = "Keep both sides in El Salvador, reopen each Compact version and check the 1986 crosswalk.")]
    public static void Salvador()
    {
        using var files = new SaveFixtureDirectory("salvador");
        using var scope = new ScenarioCatalogScope();
        using var policy = ModOverlayPolicy.PushScope(Array.Empty<ModLayerSpec>(), out _);
        var entries = ScenarioLibrary.Discover(Array.Empty<string>(), null).ToDictionary(e => e.Id);
        var grid = new Grid(MapCatalog.CompactId, "world_compact_1986", 10370);
        var entry = entries["1986"];
        Verify(grid, entry, entries["1854"], files);
        Correspondence(grid);
        SalvadorOpening(grid, entry);
        SwitchYear(grid, entries["1619"], entries["2024"]);
        FactionOverride(grid, entry, files);
        Overrides(grid, entry, files);
        files.Passed();
    }

    private static void Correspondence(Grid grid)
    {
        var current = ProvinceCrosswalk.Resolve(MapCatalog.StandardId, grid.Edition, null, null, true, false, out var prepared);
        Check(prepared, "prepared 1986 table matches its four input files");
        var raw = ProvinceCrosswalk.Resolve(MapCatalog.StandardId, grid.Edition, null, null, false, false, out _);
        Check(current.SourceOf.SequenceEqual(raw.SourceOf) && current.TargetOf.SequenceEqual(raw.TargetOf), "crosswalk vs raster");
        var prior = ProvinceCrosswalk.Between(MapCatalog.StandardId, grid.Family);
        Check(current.SourceOf.Take(prior.SourceOf.Length).SequenceEqual(prior.SourceOf), "old source IDs");
        for (var p = 1; p <= prior.FromCount; p++)
            Check(current.ToTarget(p) == (p is 29478 or 29525 ? Front : prior.ToTarget(p)), "Standard #" + p);
        Check(current.FromSource(Front) == 29525, "largest overlap at Perquin");
        var source = MapProvinceGrid.Load(grid.Edition);
        Check(source.StateOf[Government] == source.StateOf[Front], "source region");
        Check(source.Cells.Count(p => p == Front) == 174 && source.Cells.Count(p => p == Government) == 266, "district sizes");
    }

    private static void SalvadorOpening(Grid grid, ScenarioEntry entry)
    {
        Select(grid.Family);
        var old = Create(entry, grid.Family);
        OpeningMap.Select(entry);
        var world = Create(entry, grid.Edition);
        var map = world.ProvinceMap;
        // The two provinces share a source region. StatePartition divides it when FML is founded.
        Check(map.ProvinceCount == Front && map.ProvinceToState[Government] != map.ProvinceToState[Front], "two governments");
        Check(world.NationByTag("SLV").Population + world.NationByTag("FML").Population ==
            old.NationByTag("SLV").Population, "opening population conserved");
        Check(map.LandNeighbors[Government].Contains(Front), "shared land border");
        for (var p = 1; p <= grid.LegacyCount; p++)
        {
            if (p == Government) continue;
            Check(map.ProvinceToNation[p] == old.ProvinceMap.ProvinceToNation[p], "unchanged owner #" + p);
            Check(world.ProvinceController[p] == old.ProvinceController[p], "unchanged controller #" + p);
        }
        CheckSide(world, "SLV", Government);
        CheckSide(world, "FML", Front);
        Check(world.HasOwnedLand(world.NationByTag("NIC")) && world.HasOwnedLand(world.NationByTag("CNT")), "Nicaragua and contras");
        world.HumanSeats.Clear();
        foreach (var n in world.Nations) { n.IsPlayer = false; n.IsHuman = false; }
        foreach (var days in new[] { 1, 6 })
        {
            var issue = ScenarioWorldCheck.Run(world, days);
            Check(issue == null, "1986 " + issue);
            CheckSide(world, "SLV", Government);
            CheckSide(world, "FML", Front);
        }
        Console.WriteLine("PASS both Salvadoran sides have deployed troops and seats on days 0, 1 and 7");
    }

    private static void CheckSide(Campaign c, string tag, int province)
    {
        var n = c.NationByTag(tag);
        var label = tag + " day " + c.ElapsedDays;
        Check(n is not null && !c.Fallen.Contains(n.Id), label + " active");
        Check(c.ProvinceMap.ProvinceToNation[province] == n.MapIndex && c.ProvinceController[province] == n.MapIndex, label + " territory");
        Check(CapitalCore.EffectiveProvinceId(c, n) == province, label + " seat");
        var units = c.Armies.Where(a => a.NationId == n.Id).ToArray();
        Check(units.Length > 0 && units.All(a => a.ProvinceId > 0), label + " units deployed");
    }

    private static void SwitchYear(Grid grid, ScenarioEntry early, ScenarioEntry modern)
    {
        Select(grid.Edition);
        OpeningMap.Select(early);
        Check(MapCatalog.ActiveMapId == OpeningMap.Compact1619, "Compact 1986 to 1619");
        Check(ScenarioMapVersion.Key(grid.Family, [grid.Edition]) == grid.Edition, "unique authored edition");
        Check(ScenarioMapVersion.Key(grid.Family, [grid.Edition, OpeningMap.Compact1619]) == grid.Family, "ambiguous editions");
        OpeningMap.Select(modern);
        var world = Create(modern, OpeningMap.Compact2024);
        Check(world.ProvinceMap.ProvinceCount == grid.LegacyCount - 2 && world.HasOwnedLand(world.NationByTag("SDF")), "2024 and SDF");
        Check(world.NationByTag("FML") == null, "1986 faction does not leak into 2024");
    }

    private static void FactionOverride(Grid grid, ScenarioEntry entry, SaveFixtureDirectory files)
    {
        var root = Path.Combine(files.Folder, "factions");
        Directory.CreateDirectory(Path.Combine(root, "history", "factions", "1619"));
        Check(OpeningMap.ForNewGame(grid.Family, entry, [root]) == grid.Edition, "unrelated history");
        Directory.CreateDirectory(Path.Combine(root, "history", "factions", entry.Id));
        Check(OpeningMap.ForNewGame(grid.Edition, entry, [root]) == grid.Family, "authored factions");
    }
}
