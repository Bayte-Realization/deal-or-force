// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;

// Optional release probe. The supplied files are opened read-only. Replaying a
// save and testing the bounded plate slot both happen in a fresh temp directory.
internal static class MobileMapReplayTests
{
    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidDataException("mobile replay: " + detail);
        Console.WriteLine("PASS mobile replay: " + detail);
    }

    [TestSuite("--mobile-map-replay-only", IncludeInDefaultRun = false,
        Description = "Compare full and streamed terrain, saves, and plate inputs. Supply --cache <map_boot_v2.bin> [--plate <political_rasters_v1.bin>] [--ba].")]
    public static void Replay(string[] args)
    {
        var index = Array.IndexOf(args, "--cache");
        if (index < 0 || index + 1 == args.Length) throw new ArgumentException("Supply --cache <map_boot_v2.bin>.");
        var file = Path.GetFullPath(args[index + 1]);
        using var header = new BinaryReader(File.OpenRead(file));
        if (header.ReadUInt32() != MapBootCache.Magic || header.ReadInt32() != MapBootCache.FormatVersion)
            throw new InvalidDataException("Expected a current map boot cache.");
        var fingerprint = header.ReadUInt64();
        var width = header.ReadInt32();
        var height = header.ReadInt32();
        var count = header.ReadInt32();
        var previous = MapCatalog.ActiveMapId;
        var reverse = args.Contains("--ba");
        var root = Path.Combine(Path.GetTempPath(), "dof-mobile-replay-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var id = MapCatalog.MapIdForProvinceCount("", count);
            Check(MapCatalog.SetActiveMap(id) && count == MapCatalog.ActiveEntry.CompiledProvinceCount, id + " selected");
            MapRasterCatalog.ResetCatalog();
            TerrainCatalog.ResetCatalog();
            var original = Campaign.CreateBootstrap(42);
            ProvinceTopology full = null, projected = null;
            byte[] expected = null;
            for (var step = -2; step < 8; step++)
            {
                var streamed = reverse != (step < 0 ? step == -1 : step % 4 is 1 or 2);
                GC.Collect(2, GCCollectionMode.Forced, true, false);
                var before = GC.GetTotalAllocatedBytes(true);
                var start = Stopwatch.GetTimestamp();
                if (!MapBootCache.TryReadFile(file, fingerprint, width, height, out var map, out var error,
                        attachCrossings: true, halfTerrain: streamed))
                    throw new InvalidDataException(error);
                var topology = map.Provinces;
                var surface = streamed ? topology.PendingHalfTerrainSlots :
                    HalfSurface(topology.TerrainSurfaceSlots, width, height);
                var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                var allocated = GC.GetTotalAllocatedBytes(true) - before;
                expected ??= surface;
                if (surface.Length != width * height / 4 || !surface.AsSpan().SequenceEqual(expected) ||
                    topology.TerrainSurfaceSlots.Length != (streamed ? 0 : width * height))
                    throw new InvalidDataException("Projected terrain bytes differ.");
                if (streamed) projected = topology;
                else full = topology;
                Console.WriteLine(FormattableString.Invariant(
                    $"TERRAIN run={step} path={(streamed ? "B" : "A")} ms={ms:F3} allocated={allocated} surface={surface.Length}"));
            }
            Check(full.CellToProvince.AsSpan().SequenceEqual(projected.CellToProvince) &&
                  full.ProvinceToState.AsSpan().SequenceEqual(projected.ProvinceToState) &&
                  full.ProvinceToNation.AsSpan().SequenceEqual(projected.ProvinceToNation) &&
                  full.TerrainByProvince.SequenceEqual(projected.TerrainByProvince),
                id + " cells, states, nations, province terrain and half-resolution surface exact");
            var plateArg = Array.IndexOf(args, "--plate");
            if (plateArg >= 0)
                Plate(root, Path.GetFullPath(args[plateArg + 1]), fingerprint, full, projected);

            original.AttachProvinceTopology(full);
            SaveSystem.Save(root, "full", original, "");
            var loaded = SaveSystem.Load(root, "full", "", count);
            Check(loaded.Success && loaded.Campaign is not null, id + " cold save " + loaded.Warning);
            var replay = loaded.Campaign;
            replay.AttachProvinceTopology(projected);
            var startStamp = CampaignFingerprint.Of(original);
            Check(startStamp == CampaignFingerprint.Of(replay) && original.Random.State == replay.Random.State,
                id + " attached save, RNG and fingerprint " + startStamp);
            original.IsPaused = replay.IsPaused = false;
            original.TickDay();
            replay.TickDay();
            var endStamp = CampaignFingerprint.Of(original);
            Check(original.ElapsedDays == 1 && replay.ElapsedDays == 1 &&
                  original.SimulationFault.Length == 0 && replay.SimulationFault.Length == 0 &&
                  endStamp == CampaignFingerprint.Of(replay) && original.Random.State == replay.Random.State,
                id + " day one, RNG and fingerprint " + endStamp);
        }
        finally
        {
            MapCatalog.SetActiveMap(previous);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static byte[] HalfSurface(byte[] source, int width, int height)
    {
        if (source.Length != width * height) throw new InvalidDataException("A full terrain cache is required.");
        var output = new byte[source.Length / 4];
        Parallel.For(0, height / 2, row =>
        {
            var a = row * 2 * width;
            for (var x = 0; x < width; x += 2)
                output[row * (width / 2) + x / 2] = MapBootCache.TerrainSlotWinner(
                    source[a + x], source[a + x + 1], source[a + width + x], source[a + width + x + 1]);
        });
        return output;
    }

    private static void Plate(string root, string file, ulong fingerprint, ProvinceTopology full, ProvinceTopology projected)
    {
        const int scale = 3;
        Check(MapBootCache.TryReadPoliticalRastersFile(file, fingerprint, full.Width, full.Height, scale,
            out var packed, out var error), "desktop raster read " + error);
        Check(MapBootCache.TryWriteMobilePlate(root, fingerprint, full, full.Width, full.Height, scale,
            packed, out error), "exact plate cache write " + error);
        WorldMapSource.ReleaseDecodedGrids();
        var allocated = GC.GetTotalAllocatedBytes(true);
        var start = Stopwatch.GetTimestamp();
        if (!MapBootCache.TryReadMobilePlate(root, fingerprint, projected, full.Width, full.Height, scale,
                out var mobile, out error))
            throw new InvalidDataException(error);
        var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        allocated = GC.GetTotalAllocatedBytes(true) - allocated;
        var bytes = new FileInfo(Path.Combine(root, MapBootCache.MobilePlateFileName)).Length;
        Check(WorldMapSource.PeekControlIfLoaded() is null && WorldMapSource.PeekStatesIfLoaded() is null &&
              packed.PlateProvinces.AsSpan().SequenceEqual(mobile.PlateProvinces) &&
              packed.PlateHolders.AsSpan().SequenceEqual(mobile.PlateHolders) &&
              packed.PlateGeography.AsSpan().SequenceEqual(mobile.PlateGeography) &&
              bytes <= MapBootCache.MobilePlateMaxBytes, "all plate layers identical and source grids remain unloaded");
        Console.WriteLine(FormattableString.Invariant($"MOBILE_PLATE bytes={bytes} ms={elapsed:F3} allocated={allocated}"));
    }
}
