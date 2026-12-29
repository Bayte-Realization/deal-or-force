// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

public static class GeographicMapTests
{
    [TestSuite("--geographic-map-only", Order = 3317, IncludeInDefaultRun = false,
        Description = "Check map identity, the new polar distribution and every region of the Geographic raster.")]
    public static void Run()
    {
        var before = MapCatalog.ActiveMapId;
        try
        {
            Require(MapCatalog.SetActiveMap(MapCatalog.GeographicId), "Geographic is available");
            var classic = MapProvinceGrid.Load(MapCatalog.StandardId);
            var revised = MapProvinceGrid.Load(MapCatalog.GeographicId);
            CheckIdentity(classic, revised);
            CheckCacheScope(MapCatalog.ActiveEntry);
            CheckGrid(classic, revised);
            CheckDistribution(classic, revised);
            CheckCorrespondence(classic, revised);
        }
        finally { MapCatalog.SetActiveMap(before); }
    }

    private static void CheckIdentity(MapProvinceGrid classic, MapProvinceGrid revised)
    {
        Require(classic.ProvinceCount == 34140 && revised.ProvinceCount == 34000, "distinct province counts");
        Require(MapCatalog.ResolveSaveMapId(null, classic.ProvinceCount) == classic.MapId, "legacy Standard saves");
        Require(MapCatalog.ResolveSaveMapId(null, revised.ProvinceCount) == revised.MapId, "Geographic saves");
        const string missing = "absent_test_world_507";
        foreach (var count in new[] { classic.ProvinceCount, revised.ProvinceCount })
            Require(MapCatalog.MapIdForProvinceCount(missing, count) == missing, $"missing map retained for {count}");
        Require(MapCatalog.MapIdForProvinceCount(MapCatalog.StandardId, 10370) == MapCatalog.CompactId,
            "legacy mislabelled Standard saves still resolve to Compact");
        var text = "{\"ProvinceCount\":34000,\"Padding\":\"" + new string('x', 262144) + "\",\"MapId\":\"" + missing + "\"}";
        Require(ScenarioMapConversion.ReadMap(text).MapId == missing, "explicit map after a long header");
        var incomplete = MapCatalog.ActiveEntry with { OwnershipPath = "" };
        Require(!incomplete.IsPlayable, "Geographic requires its own ownership layer");
        var mod = MapCatalog.ActiveEntry with { IsMod = true };
        Require(!mod.IsShippedWorld, "a mod cannot inherit shipped status by copying an ID");
    }

    private static void CheckCacheScope(MapPackEntry current)
    {
        const string root = "test-cache";
        string Folder(MapPackEntry pack) => MapCacheScope.DirectoryFor(root, pack);
        var geographic = Folder(current);
        Require(geographic == Folder(current with { Name = "Renamed" }), "labels do not invalidate geometry");
        Require(geographic != Folder(current with { DefinitionPath = current.OwnershipPath }), "distinct palette invalidates the cache");
        Require(geographic != Folder(current with { ProvincesPath = current.OwnershipPath }), "distinct raster invalidates the cache");
        Require(geographic != Folder(current with { OwnershipPath = current.DefinitionPath }), "new ownership points invalidate region repairs");
        Require(Folder(current with { Id = MapCatalog.StandardId }) == root, "unchanged Standard cache location");
        Require(Folder(current with { Id = "../mod-map" }) == Path.Combine(root, "maps", "___mod-map_34000"),
            "map names stay inside the writable cache directory");
    }

    private static int[] Nations(MapProvinceGrid map)
    {
        var nations = new int[map.ProvinceCount + 1];
        foreach (var line in File.ReadLines(MapProvinceGrid.FilesOf(map.MapId).Definition))
        {
            var fields = line.Split(';');
            if (int.TryParse(fields[0], out int id)) nations[id] = int.Parse(fields[5]);
        }
        return nations;
    }

    private static void CheckGrid(MapProvinceGrid classic, MapProvinceGrid revised)
    {
        Require(classic.Width == revised.Width && classic.Height == revised.Height, "same canvas");
        var owners = Nations(classic);
        var other = Nations(revised);
        for (int i = 0; i < classic.Cells.Length; i++)
        {
            var a = classic.Cells[i];
            var b = revised.Cells[i];
            if ((a == 0) != (b == 0)) throw new InvalidDataException($"Coast changed at cell {i}");
            if (owners[a] != other[b] || classic.StateOf[a] != revised.StateOf[b])
                throw new InvalidDataException($"Changed region or nation at cell {i}");
        }
        Console.WriteLine($"PASS geographic map all {classic.Cells.Length} cells retained their coast, state and country");
    }

    // Count only provinces fully inside a polar band. Blended coastal cells
    // and the precise choice of representative point cannot affect this test.
    private static int[] PolarCounts(MapProvinceGrid grid)
    {
        var bands = new int[grid.ProvinceCount + 1];
        int bound = grid.Height / 6;
        for (int y = 0; y < grid.Height; y++)
        {
            int band = y < bound ? 1 : y >= grid.Height - bound ? 2 : 4;
            int start = y * grid.Width;
            for (int p = start; p < start + grid.Width; p++) bands[grid.Cells[p]] |= band;
        }
        return new[] { bands.Count(b => b == 1), bands.Count(b => b == 2) };
    }

    private static void CheckDistribution(MapProvinceGrid classic, MapProvinceGrid revised)
    {
        var old = PolarCounts(classic);
        var next = PolarCounts(revised);
        for (var i = 0; i < old.Length; i++)
            Require(next[i] > 0 && next[i] < old[i] * .65, $"polar band {i} from {old[i]} to {next[i]}");

        // The same land in Kharkiv, Luhansk and Donetsk no longer takes the
        // old disputed-region multiplier just because a boundary touched it.
        static int East(MapProvinceGrid map) => map.StateOf.Count(id => id is 375 or 376 or 379);
        Require(East(revised) > 0 && East(revised) < East(classic) * .75,
            $"east from {East(classic)} to {East(revised)}");
    }

    private static void CheckCorrespondence(MapProvinceGrid from, MapProvinceGrid to)
    {
        var saved = ProvinceCrosswalk.Resolve(from.MapId, to.MapId, null, null, true, false, out var prepared);
        var fresh = ProvinceCrosswalk.Build(from.MapId, from.Cells, from.ProvinceCount,
            to.MapId, to.Cells, to.ProvinceCount, from.StateOf, to.StateOf);
        Require(prepared, "shipped correspondence selected");
        Require(fresh.SourceOf.AsSpan().SequenceEqual(saved.SourceOf), "all source IDs agree");
        Require(fresh.TargetOf.AsSpan().SequenceEqual(saved.TargetOf), "all target IDs agree");
        Require(!saved.SourceOf.AsSpan(1).Contains((ushort)0) && !saved.TargetOf.AsSpan(1).Contains((ushort)0),
            "no missing province in either direction");
        Require(saved.ToTarget(34139) != saved.ToTarget(34140), "the Berlin sectors stay distinct");
    }

    private static void Require(bool pass, string message)
    {
        if (!pass) throw new InvalidOperationException("Geographic map failed: " + message);
        Console.WriteLine("PASS geographic map " + message);
    }
}
