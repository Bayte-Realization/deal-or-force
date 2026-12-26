// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class ProvinceIndexTests
{
    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("FAIL province index: " + detail);
        Console.WriteLine("PASS province index: " + detail);
    }

    [TestSuite("--province-index-only", IncludeInDefaultRun = false,
        Description = "Managed and Rust province indexing on mod fixtures, all shipped maps, warm boot cache and day-zero campaigns.")]
    public static void Run() => RunChecks(true);

    [TestSuite("--province-index-fixtures-only", IncludeInDefaultRun = false,
        Description = "Province index: seam, tie, malformed input, missing module and mod topology fallbacks.")]
    public static void Fixtures() => RunChecks(false);

    private static void RunChecks(bool maps)
    {
        var enabled = NativeProvinceIndex.Enabled;
        var missing = NativeKernelsLoader.SimulateUnavailableForTests;
        var previous = MapCatalog.ActiveMapId;
        try
        {
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            var available = NativeProvinceIndex.Available;
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1" ||
                Environment.GetEnvironmentVariable("DOF_EXPECT_NATIVE_KERNELS") == "1")
                Check(available, "required export · " + NativeKernelsLoader.Diagnostic);
            Console.WriteLine($"PROVINCE_INDEX available={available} default={enabled} {NativeKernelsLoader.Diagnostic}");
            SmallMaps(available);
            if (!maps) return;
            MapCatalog.RefreshCatalog();
            foreach (var id in new[] { MapCatalog.StandardId, MapCatalog.CompactId, MapCatalog.TacticalId })
                ShippedMap(id, available);
        }
        finally
        {
            NativeProvinceIndex.Enabled = enabled;
            NativeKernelsLoader.SimulateUnavailableForTests = missing;
            if (maps && previous != MapCatalog.ActiveMapId)
            {
                MapCatalog.SetActiveMap(previous);
                MapRasterCatalog.ResetCatalog();
                TerrainCatalog.ResetCatalog();
            }
        }
    }

    private sealed class Fixture
    {
        internal readonly ushort[] States, Owners;
        internal readonly Dictionary<int, int> Palette = new();
        internal readonly RgbDataMap Raster;

        internal Fixture(int width, params ushort[] ids)
        {
            States = new ushort[ids.Length];
            Owners = new ushort[ids.Length];
            Raster = new RgbDataMap(width, ids.Length / width, new byte[ids.Length * 3]);
            for (var i = 0; i < ids.Length; i++)
            {
                var id = ids[i];
                if (id == 0) continue;
                States[i] = (ushort)(id % 1000 + 1);
                Owners[i] = (ushort)(id % 500 + 1);
                SetColor(i, id * 65793 & 0xffffff, id);
            }
        }

        internal void SetColor(int cell, int color, int id)
        {
            Raster.Pixels[cell * 3] = (byte)(color >> 16);
            Raster.Pixels[cell * 3 + 1] = (byte)(color >> 8);
            Raster.Pixels[cell * 3 + 2] = (byte)color;
            if (id != 0) Palette[color] = id;
        }

        internal ProvinceTopology Load(bool native)
        {
            NativeProvinceIndex.Enabled = native;
            return ProvinceTopology.FromColorRaster(States, Owners, Raster.Width, Raster.Height, Raster, Palette);
        }

        internal string Error(bool native)
        {
            try { Load(native); }
            catch (InvalidDataException ex) { return ex.Message; }
            throw new InvalidOperationException("Expected a map validation error");
        }
    }

    private static void SmallMaps(bool available)
    {
        var seam = new Fixture(8, 1,0,2,2,3,3,1,1, 0,0,0,0,0,0,0,0, 0,4,4,0,0,0,0,0);
        seam.SetColor(7, 0x123456, 1); // a mod can give two colors to the same province
        var before = NativeProvinceIndex.Runs;
        var baseline = seam.Load(false);
        var indexed = seam.Load(true);
        Check(Same(baseline, indexed) && indexed.ProvinceCenterCell[1] == 7 &&
            indexed.ProvinceCenterCell[2] == 2 && indexed.LandNeighbors[4].Length == 0 &&
            NativeProvinceIndex.Runs == before + (available ? 1 : 0),
            "wrapped negative centroid, first tied pixel, isolated pole and palette alias");
        NativeKernelsLoader.SimulateUnavailableForTests = true;
        before = NativeProvinceIndex.Runs;
        Check(!NativeProvinceIndex.Available && Same(baseline, seam.Load(true)) && NativeProvinceIndex.Runs == before,
            "missing optional module after a previous load");
        NativeKernelsLoader.SimulateUnavailableForTests = false;

        var odd = new Fixture(5, 1,0,2,2,1, 1,0,0,3,1);
        Check(Same(odd.Load(false), odd.Load(true)), "odd raster width, date line and ocean holes");
        var maximum = new Fixture(ushort.MaxValue, Enumerable.Range(1, ushort.MaxValue).Select(v => (ushort)v).ToArray());
        var first = maximum.Load(false);
        before = NativeProvinceIndex.Runs;
        Check(Same(first, maximum.Load(true)) && first.LandNeighbors[1].Contains(ushort.MaxValue) &&
            NativeProvinceIndex.Runs == before + (available ? 1 : 0), "all 65,535 ids and a seam edge to the last id");

        // A disconnected plan with every pair touching is valid but exceeds
        // eight directed neighbors per province in the bounded native buffer.
        var pairs = new List<ushort>();
        for (ushort a = 1; a < 12; a++)
        for (ushort b = (ushort)(a + 1); b <= 12; b++) pairs.AddRange([a,b,0]);
        var dense = new Fixture(pairs.Count, pairs.ToArray());
        before = NativeProvinceIndex.Runs;
        var packed = dense.Load(true);
        Check(packed.EdgeCount == 66 && Same(dense.Load(false), packed) && NativeProvinceIndex.Runs == before,
            "unusually dense mod geometry falls back intact");

        void Reject(string name, Action<Fixture> edit)
        {
            var broken = new Fixture(4, 1,1,0,2);
            edit(broken);
            var prior = NativeProvinceIndex.Runs;
            var managed = broken.Error(false);
            Check(managed == broken.Error(true) && NativeProvinceIndex.Runs == prior, name + " · " + managed);
        }
        Reject("ocean", map => map.SetColor(2, 0x123456, 0));
        Reject("unknown color", map => map.SetColor(1, 0xaaff00, 0));
        Reject("unpainted land", map => map.SetColor(1, 0, 0));
        Reject("national border", map => map.Owners[1]++);
        Reject("regional border", map => map.States[1]++);
        Reject("unused definition", map => map.Palette.Add(0xf0f0f0, 3));
    }

    private static bool Same(ProvinceTopology a, ProvinceTopology b) =>
        a.Width == b.Width && a.Height == b.Height && a.EdgeCount == b.EdgeCount &&
        a.CellToProvince.AsSpan().SequenceEqual(b.CellToProvince) &&
        a.ProvinceToState.AsSpan().SequenceEqual(b.ProvinceToState) &&
        a.ProvinceToNation.AsSpan().SequenceEqual(b.ProvinceToNation) &&
        a.ProvinceCenterCell.AsSpan().SequenceEqual(b.ProvinceCenterCell) &&
        a.WaterByProvince.AsSpan().SequenceEqual(b.WaterByProvince) &&
        a.LandNeighbors.Zip(b.LandNeighbors).All(pair => pair.First.SequenceEqual(pair.Second)) &&
        a.Neighbors.Zip(b.Neighbors).All(pair => pair.First.SequenceEqual(pair.Second));

    private static void ShippedMap(string id, bool available)
    {
        Check(MapCatalog.SetActiveMap(id), id + " selected");
        MapRasterCatalog.ResetCatalog();
        TerrainCatalog.ResetCatalog();
        var originalWorld = Campaign.CreateBootstrap(42);
        var states = WorldMapSource.States;
        var control = WorldMapSource.Control;
        var width = WorldMapSource.Width;
        var height = WorldMapSource.Height;

        ProvinceTopology Read(bool native)
        {
            NativeProvinceIndex.Enabled = native;
            var calls = NativeProvinceIndex.Runs;
            var allocated = GC.GetTotalAllocatedBytes(true);
            var start = Stopwatch.StartNew();
            var ok = MapRasterCatalog.TryBuildProvinceTopology(states, control, width, height, out var map, out var detail);
            start.Stop();
            var bytes = GC.GetTotalAllocatedBytes(true) - allocated;
            var used = NativeProvinceIndex.Runs != calls;
            Check(ok && used == (native && available), $"{id} loaded, native={used} · {detail}");
            Console.WriteLine($"PROVINCE_LOAD {id} native={used} ms={start.Elapsed.TotalMilliseconds:F3} " +
                $"managed_alloc={bytes} native_peak_payload={(used ? NativeProvinceIndex.LastNativeScratchBytes : 0)}");
            return map;
        }

        var baseline = Read(false);
        var indexed = Read(true);
        Check(Same(baseline, indexed) && indexed.ProvinceCount == MapCatalog.ActiveEntry.CompiledProvinceCount,
            $"{id} exact cells, owners, regions, centers, {indexed.EdgeCount} edges and crossings");
        Check(indexed.WaterByProvince.Any(w => w), id + " includes lake provinces");
        var directory = Path.Combine(Path.GetTempPath(), "dof-index-" + Guid.NewGuid().ToString("N"));
        try
        {
            var before = NativeProvinceIndex.Runs;
            var stamp = MapRasterCatalog.RegionFingerprint(states);
            var bundle = new MapBootCacheData { Provinces = indexed };
            Check(MapBootCache.TryWrite(directory, stamp, bundle, out var error, includeTerrainSurfaceSlots: false),
                id + " writes the usual cache " + error);
            Check(MapBootCache.TryRead(directory, stamp, width, height, out var warm, out var reason) &&
                Same(baseline, warm.Provinces) && NativeProvinceIndex.Runs == before,
                id + " cache hit bypasses rebuilding and returns the managed graph " + reason);
            originalWorld.AttachProvinceTopology(baseline);
            var next = Campaign.CreateBootstrap(42);
            next.AttachProvinceTopology(indexed);
            var fingerprint = CampaignFingerprint.Of(originalWorld);
            Check(fingerprint == CampaignFingerprint.Of(next) && originalWorld.Random.State == next.Random.State,
                $"{id} campaign and RNG after deployment · {fingerprint}");
            // A save made with the optional module must also resume on a client
            // using the managed path and a cached map.
            SaveSystem.Save(directory, "indexed", next, "");
            NativeProvinceIndex.Enabled = false;
            var restored = SaveSystem.Load(directory, "indexed", "", baseline.ProvinceCount);
            Check(restored.Success && restored.Campaign is not null, id + " save loads " + restored.Warning);
            var resumed = restored.Campaign;
            resumed.AttachProvinceTopology(warm.Provinces);
            Check(CampaignFingerprint.Of(resumed) == fingerprint && resumed.Random.State == originalWorld.Random.State,
                id + " loaded campaign and RNG match before resuming");
            originalWorld.IsPaused = resumed.IsPaused = false;
            originalWorld.TickDay();
            resumed.TickDay();
            Check(originalWorld.ElapsedDays == 1 && resumed.ElapsedDays == 1 &&
                originalWorld.SimulationFault.Length == 0 && resumed.SimulationFault.Length == 0 &&
                CampaignFingerprint.Of(originalWorld) == CampaignFingerprint.Of(resumed) &&
                originalWorld.Random.State == resumed.Random.State, id + " one-day continuation matches the original campaign");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
