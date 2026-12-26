// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class MobileHydrologyStreamTests
{
    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("FAIL mobile hydrology: " + detail);
        Console.WriteLine("PASS mobile hydrology: " + detail);
    }

    [TestSuite("--mobile-hydrology-only", IncludeInDefaultRun = false,
        Description = "Stream the v2 lake and river cache, keeping exact pixels, fallback and invalidation.")]
    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "dof-hydro-" + Guid.NewGuid().ToString("N"));
        const ulong key = 1234567;
        const int width = 2050, height = 1026; // partial tiles on both edges and >1 header row
        try
        {
            var profile = HydrologySurfaceData.MobileCache;
            bool Read(out HydrologyBootCacheData data, string fallback = null) =>
                MapBootCache.TryReadHydrology(root, key, width, height, out data, out _, fallback, profile);
            Check(!Read(out _), "a cold launch requests the normal build");
            var lake = new byte[width * height];
            var river = new byte[lake.Length * 4];
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var cell = y * width + x;
                lake[cell] = (byte)((x * 3 + y * 17) & 255);
                var tile = (y / 32) * ((width + 31) / 32) + x / 32;
                // Nonzero R/G/A alone must not make a tile wet.
                river[cell * 4] = (byte)(x & 255);
                river[cell * 4 + 1] = (byte)(y & 255);
                if (tile % 7 == 0 && x % 32 == 31 && y % 32 == 31 || cell == lake.Length - 1)
                    river[cell * 4 + 2] = 196;
                river[cell * 4 + 3] = 225;
            }
            var input = new HydrologyBootCacheData { LakeSdfR8 = lake, RiverCentreRgba8 = river, HydrologySource = "own map / реки" };
            Check(MapBootCache.TryWriteHydrology(root, key, width, height, input, out var error), "cold cache written " + error);
            var file = MapBootCache.ResolveReadableHydrologyCachePath(root);
            var bytes = File.ReadAllBytes(file);
            Check(Read(out var compact) && compact.HalfResolutionLake && compact.RiverAtlas.HasValue &&
                compact.HydrologySource == input.HydrologySource, "v2 cache streams without a format change");
            Check(compact.LakeSdfR8.SequenceEqual(ReferenceLake(lake, width, height)), "every rounded 2x2 lake value matches");
            Check(ReferenceEquals(compact.RiverAtlas.Value.Pixels, compact.RiverCentreRgba8), "one atlas allocation reaches the renderer");
            VerifyAtlas(compact.RiverAtlas.Value, river, width, height);
            Check(!MapBootCache.TryWriteHydrology(root, key, width, height, compact, out _) &&
                File.ReadAllBytes(file).SequenceEqual(bytes), "a projection cannot replace the original cache");
            Check(MapBootCache.TryReadHydrology(root, key, width, height, out var dense, out _) &&
                !dense.HalfResolutionLake && !dense.RiverAtlas.HasValue &&
                dense.LakeSdfR8.SequenceEqual(lake) && dense.RiverCentreRgba8.SequenceEqual(river),
                "desktop still receives the full original arrays");
            Check(!MapBootCache.TryReadHydrology(root, key + 1, width, height, out _, out _, null, profile) &&
                !MapBootCache.TryReadHydrology(root, key, width - 2, height, out _, out _, null, profile),
                "stale fingerprints and different dimensions are rejected");
            var fallback = Path.Combine(root, "shipped.bin");
            File.Copy(file, fallback);
            bytes[^1] ^= 0x7f;
            File.WriteAllBytes(file, bytes);
            Check(!Read(out _) && Read(out var shipped, fallback) &&
                shipped.HalfResolutionLake && shipped.RiverCentreRgba8.SequenceEqual(compact.RiverCentreRgba8),
                "damaged writable file falls back to the checked shipped file");
            File.WriteAllBytes(file, bytes.AsSpan(0, 40).ToArray());
            Check(!Read(out _), "truncated cache returns a miss");
            ModOverlayPolicy.Configure([new ModLayerSpec("hydro_override", true, Array.Empty<string>(), Array.Empty<string>())]);
            try { Check(!Read(out _, fallback), "overlays bypass both caches"); }
            finally { ModOverlayPolicy.Reset(); }

            Array.Fill(river, (byte)255);
            Check(MapBootCache.TryWriteHydrology(root, key, width, height, input, out _) &&
                Read(out var full) && !full.HalfResolutionLake && !full.RiverAtlas.HasValue &&
                full.LakeSdfR8.SequenceEqual(lake) && full.RiverCentreRgba8.SequenceEqual(river),
                "dense rivers retry the original full reader without losing pixels");
            Array.Clear(river);
            Check(MapBootCache.TryWriteHydrology(root, key, width, height, input, out _) &&
                Read(out var dry) && dry.RiverAtlas is { HeaderRows: 2, Height: 2 } &&
                dry.RiverCentreRgba8.All(value => value == 0), "an all-dry source keeps its empty tile directory");
            var noRivers = new HydrologyBootCacheData { LakeSdfR8 = lake };
            Check(MapBootCache.TryWriteHydrology(root, key, width, height, noRivers, out _) &&
                Read(out var onlyLake) && onlyLake.HalfResolutionLake && !onlyLake.RiverAtlas.HasValue &&
                onlyLake.RiverCentreRgba8.Length == 0 && onlyLake.LakeSdfR8.SequenceEqual(compact.LakeSdfR8),
                "a lake-only cache has no invented river samples");
            VerifyColdBuilder(root, key, width, height, lake);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static void VerifyColdBuilder(string root, ulong key, int width, int height, byte[] lake)
    {
        HydroPoint[] meridian = [new(0, -89), new(0, 0), new(0, 89)];
        RiverFeature[] courses =
        [
            new("minor", 6, [meridian]),
            new("major", 1, [meridian]),
            new("boundary", 3, [[new(-1, -3), new(1, 3)]]),
            new("seam", 3, [[new(178, 70), new(-178, 43), new(179.99f, -89.99f)]]),
            new("points", 2, [[new(-31, 45), new(-31, 45)]]),
            new("hidden", 7, [[new(-20, -20), new(20, 20)]])
        ];
        var full = HydrologySurfaceData.BuildCentreline(width, height, courses);
        var expected = HydrologySurfaceData.PackRiverCentreline(full, width, height).Value;
        var mobile = HydrologySurfaceData.BuildMobileRiverAtlas(width, height, courses).Value;
        Check(expected.Width == mobile.Width && expected.Height == mobile.Height &&
            expected.HeaderRows == mobile.HeaderRows && expected.Pixels.AsSpan().SequenceEqual(mobile.Pixels),
            "cold bands keep the seam, ties, ranks, zero-length segments and partial tiles exact");
        var streamed = new HydrologyBootCacheData
        {
            LakeSdfR8 = lake, FillRiverRow = HydrologySurfaceData.RiverRowWriter(mobile, width, height)
        };
        Check(MapBootCache.TryWriteHydrology(root, key, width, height, streamed, out var error) &&
            MapBootCache.TryReadHydrology(root, key, width, height, out var restored, out _) &&
            full.AsSpan().SequenceEqual(restored.RiverCentreRgba8),
            "cold bands write a complete full-resolution v2 cache " + error);
        var interrupted = new HydrologyBootCacheData
        {
            LakeSdfR8 = lake, FillRiverRow = (_, _) => throw new IOException("interrupted row")
        };
        Check(!MapBootCache.TryWriteHydrology(root, key, width, height, interrupted, out _) &&
            MapBootCache.TryReadHydrology(root, key, width, height, out var warm, out _, null, HydrologySurfaceData.MobileCache) &&
            warm.RiverAtlas.HasValue && warm.RiverAtlas.Value.Pixels.AsSpan().SequenceEqual(expected.Pixels),
            "a failed row never replaces the previous cache and a warm restart gets the same atlas");
        var many = Enumerable.Range(0, 8500).Select(i => new HydroPoint(0, i % 2 == 0 ? -90 : 90)).ToArray();
        Check(HydrologySurfaceData.BuildMobileRiverAtlas(width, height, [new RiverFeature("dense", 1, [many])]) is null &&
              HydrologySurfaceData.BuildMobileRiverAtlas(48, 24, courses) is null,
            "unbounded stroke lists and undersized maps request the existing renderer");
    }

    private static byte[] ReferenceLake(byte[] source, int width, int height)
    {
        var output = new byte[(width / 2) * (height / 2)];
        Parallel.For(0, height / 2, y =>
        {
            for (var x = 0; x < width / 2; x++)
            {
                var cell = (2 * y) * width + x * 2;
                output[y * (width / 2) + x] = (byte)((source[cell] + source[cell + 1] +
                    source[cell + width] + source[cell + width + 1] + 2) >> 2);
            }
        });
        return output;
    }

    private static void VerifyAtlas(CachedRiverAtlas atlas, byte[] source, int width, int height)
    {
        var expected = HydrologySurfaceData.PackRiverCentreline(source, width, height);
        Check(expected is { } full && full.Width == atlas.Width && full.Height == atlas.Height &&
            full.HeaderRows == atlas.HeaderRows && full.Pixels.AsSpan().SequenceEqual(atlas.Pixels),
            "atlas dimensions, header, wet tiles and padding match the full reader");
        var columns = (width + 31) / 32;
        var maximum = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var tile = (y / 32 * columns + x / 32) * 4;
            var ordinal = atlas.Pixels[tile] | atlas.Pixels[tile + 1] << 8;
            var sourceOffset = (y * width + x) * 4;
            if (ordinal == 0)
            {
                if (source[sourceOffset + 2] != 0) throw new Exception("wet tile omitted");
                continue;
            }
            maximum = Math.Max(maximum, ordinal);
            int tx = (ordinal - 1) % (atlas.Width / 32) * 32 + x % 32;
            int ty = (ordinal - 1) / (atlas.Width / 32) * 32 + y % 32 + atlas.HeaderRows;
            if (!source.AsSpan(sourceOffset, 4).SequenceEqual(atlas.Pixels.AsSpan((ty * atlas.Width + tx) * 4, 4)))
                throw new Exception($"changed river sample at {x},{y}");
        }
        Check(maximum > 255 && atlas.HeaderRows == 2, "independent sample check reaches 16-bit indices and partial edge tiles");
    }

    [TestSuite("--mobile-river-build-bench-only", IncludeInDefaultRun = false,
        Description = "Build stock river courses and compare with a known cache. Supply --cache <hydrology_v2.bin> [--bands] [--rank-9].")]
    public static void ColdBench(string[] args)
    {
        var index = Array.IndexOf(args, "--cache");
        if (index < 0 || index + 1 == args.Length) throw new ArgumentException("Supply --cache <hydrology_v2.bin>.");
        var file = Path.GetFullPath(args[index + 1]);
        var bands = args.Contains("--bands");
        var rank = args.Contains("--rank-9") ? 9 : 6;
        var rivers = StockCourses();
        // Keep the baseline RGBA field out of the measured process high-water
        // mark until both painting and writing have finished.
        using var header = new BinaryReader(File.OpenRead(file));
        if (header.ReadUInt32() != MapBootCache.HydrologyMagic || header.ReadInt32() != MapBootCache.HydrologyFormatVersion)
            throw new InvalidDataException("Expected a current hydrology cache.");
        var fp = header.ReadUInt64();
        var width = header.ReadInt32();
        var height = header.ReadInt32();
        if (width != WorldMapSource.Width || height != WorldMapSource.Height)
            throw new InvalidDataException("Expected the full world surface.");
        header.ReadInt32();
        header.ReadUInt64();
        using var reader = new BinaryReader(new DeflateStream(header.BaseStream, CompressionMode.Decompress));
        var source = reader.ReadString();
        if (reader.ReadInt32() != width * height) throw new InvalidDataException("Wrong lake dimensions.");
        var lake = reader.ReadBytes(width * height);
        var root = Path.Combine(Path.GetTempPath(), "dof-cold-water-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var process = Process.GetCurrentProcess();
            for (var run = -1; run < 3; run++)
            {
                GC.Collect(2, GCCollectionMode.Forced, true, false);
                Measure(run, process);
            }
            Check(MapBootCache.TryReadHydrologyFile(file, fp, width, height, out var reference, out var error),
                "known cache read " + error);
            Check(MapBootCache.TryReadHydrology(root, fp, width, height, out var cold, out _) &&
                reference.HydrologySource == cold.HydrologySource &&
                reference.LakeSdfR8.AsSpan().SequenceEqual(cold.LakeSdfR8) &&
                reference.RiverCentreRgba8.AsSpan().SequenceEqual(cold.RiverCentreRgba8),
                "all lake and full river bytes match the existing exported-game file");
            var expected = HydrologySurfaceData.PackRiverCentreline(reference.RiverCentreRgba8, width, height).Value;
            Check(MapBootCache.TryReadHydrology(root, fp, width, height, out var warm, out _, null, HydrologySurfaceData.MobileCache) &&
                warm.RiverAtlas.HasValue && warm.RiverAtlas.Value.Pixels.AsSpan().SequenceEqual(expected.Pixels),
                "mobile warm atlas matches the exported-game file");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }

        void Measure(int run, Process process)
        {
            var first = NativeRiverSurface.Runs;
            var before = GC.GetTotalAllocatedBytes(true);
            var start = Stopwatch.GetTimestamp();
            // Desktop uses raw RGBA directly. Split out the additional packing
            // below, needed only to cross-check the mobile reader and report a
            // common fingerprint for both layouts.
            var raw = bands ? null : HydrologySurfaceData.BuildCentreline(width, height, rivers, rank);
            var projected = bands ? HydrologySurfaceData.BuildMobileRiverAtlas(width, height, rivers, rank) : null;
            var surfaceMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var surfaceAlloc = GC.GetTotalAllocatedBytes(true) - before;
            var atlas = (bands ? projected : HydrologySurfaceData.PackRiverCentreline(raw, width, height))
                ?? throw new InvalidDataException("Expected a sparse stock atlas.");
            var paintMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var allocated = GC.GetTotalAllocatedBytes(true) - before;
            var native = NativeRiverSurface.Runs != first;
            if (args.Contains("--require-river-native") && !native)
                throw new InvalidOperationException("Required river surface kernel did not run.");
            var data = new HydrologyBootCacheData
            {
                HydrologySource = source, LakeSdfR8 = lake, RiverCentreRgba8 = raw ?? Array.Empty<byte>(),
                FillRiverRow = bands ? HydrologySurfaceData.RiverRowWriter(atlas, width, height) : null
            };
            if (!MapBootCache.TryWriteHydrology(root, fp, width, height, data, out var error))
                throw new InvalidDataException(error);
            var totalMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var total = GC.GetTotalAllocatedBytes(true) - before;
            process.Refresh();
            Console.WriteLine(FormattableString.Invariant(
                $"COLD run={run} path={(bands ? "B" : "A")} rank={rank} surface_ms={surfaceMs:F3} surface_alloc={surfaceAlloc} paint_ms={paintMs:F3} total_ms={totalMs:F3} allocated={allocated} total={total} peak={process.PeakWorkingSet64} atlas={MapBootCache.ComputeXxHash3(atlas.Pixels)} native={native} scratch={NativeRiverSurface.LastNativeScratchBytes} stage={NativeRiverSurface.LastStagingBytes} segment_bytes={NativeRiverSurface.LastSegmentBytes}"));
        }
    }

    private static RiverFeature[] StockCourses()
    {
        // PictureWaters also handles engine images. This fixture reads only
        // its stock vector input without taking a renderer dependency.
        using var stream = File.OpenRead(GameDataLoader.FindDataFile("gfx", "water", "river_courses.bin.gz"));
        using var reader = new BinaryReader(new GZipStream(stream, CompressionMode.Decompress));
        if (reader.ReadUInt32() != 0x52464F44) throw new InvalidDataException("Wrong course header.");
        var count = reader.ReadInt32();
        if (count is < 1 or > 100_000) throw new InvalidDataException("Wrong course count.");
        var rivers = new RiverFeature[count];
        for (var i = 0; i < count; i++)
        {
            var rank = reader.ReadByte();
            var length = reader.ReadInt32();
            if (length is < 2 or > 1_000_000) throw new InvalidDataException("Wrong course length.");
            var points = new HydroPoint[length];
            for (var p = 0; p < length; p++) points[p] = new HydroPoint(reader.ReadSingle(), reader.ReadSingle());
            rivers[i] = new RiverFeature("", rank, [points]);
        }
        return rivers;
    }

    [TestSuite("--mobile-hydrology-bench-only", IncludeInDefaultRun = false,
        Description = "Read an existing hydrology_v2.bin on both paths. Supply --cache <file> and optionally --ba.")]
    public static void Bench(string[] args)
    {
        var slot = Array.IndexOf(args, "--cache");
        if (slot < 0 || slot + 1 >= args.Length) throw new ArgumentException("Supply --cache <hydrology_v2.bin>.");
        var file = Path.GetFullPath(args[slot + 1]);
        using var header = new BinaryReader(File.OpenRead(file));
        if (header.ReadUInt32() != MapBootCache.HydrologyMagic || header.ReadInt32() != MapBootCache.HydrologyFormatVersion)
            throw new InvalidDataException("Expected a current hydrology cache.");
        var fingerprint = header.ReadUInt64();
        var width = header.ReadInt32();
        var height = header.ReadInt32();
        var reverse = args.Contains("--ba");
        using var process = Process.GetCurrentProcess();
        byte[] expectedLake = null, expectedAtlas = null;
        for (var step = -2; step < 8; step++)
        {
            var streamed = reverse != (step < 0 ? step == -1 : step % 4 is 1 or 2);
            GC.Collect(2, GCCollectionMode.Forced, true, false);
            var before = GC.GetTotalAllocatedBytes(true);
            var start = Stopwatch.GetTimestamp();
            if (!MapBootCache.TryReadHydrology(null, fingerprint, width, height, out var layers, out var error, file,
                    streamed ? HydrologySurfaceData.MobileCache : null))
                throw new InvalidOperationException(error);
            var lakePixels = streamed ? layers.LakeSdfR8 : ReferenceLake(layers.LakeSdfR8, width, height);
            var atlas = (streamed ? layers.RiverAtlas :
                HydrologySurfaceData.PackRiverCentreline(layers.RiverCentreRgba8, width, height)) ??
                throw new InvalidOperationException("Benchmark requires a sparse river cache.");
            var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var allocated = GC.GetTotalAllocatedBytes(true) - before;
            process.Refresh();
            expectedLake ??= lakePixels;
            expectedAtlas ??= atlas.Pixels;
            if (layers.HalfResolutionLake != streamed || !expectedLake.AsSpan().SequenceEqual(lakePixels) ||
                !expectedAtlas.AsSpan().SequenceEqual(atlas.Pixels))
                throw new InvalidDataException("Streamed and full-resolution cache outputs differ.");
            Console.WriteLine(FormattableString.Invariant(
                $"HYDRO run={step} path={(streamed ? "B" : "A")} ms={ms:F3} allocated={allocated} peak={process.PeakWorkingSet64} lake={lakePixels.Length} river={atlas.Pixels.Length} atlas={atlas.Width}x{atlas.Height}"));
        }
    }
}
