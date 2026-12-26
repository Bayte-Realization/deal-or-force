// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

/// <summary>One shipped map per process. Run again with --ba for the opposite cold order.</summary>
internal static class ProvinceIndexBench
{
    private sealed record Sample(double Elapsed, double Cpu, long ManagedBytes, int NativeScratch);

    [TestSuite("--province-index-bench-only", IncludeInDefaultRun = false,
        Description = "A/B full raster load, direct province index and warm cache. Options: --map world_standard|world_compact|world_tactical and --ba.")]
    public static void Run(string[] args)
    {
        if (!NativeProvinceIndex.Available)
            throw new InvalidOperationException("The benchmark requires dof_province_index_v1. " + NativeKernelsLoader.Diagnostic);
        var mapArg = Array.IndexOf(args, "--map");
        var id = mapArg < 0 ? MapCatalog.StandardId : args.ElementAtOrDefault(mapArg + 1);
        if (id is not (MapCatalog.StandardId or MapCatalog.TacticalId or MapCatalog.CompactId))
            throw new ArgumentException("Choose a shipped map via --map.");
        var reverse = args.Contains("--ba");
        var previous = MapCatalog.ActiveMapId;
        var enabled = NativeProvinceIndex.Enabled;
        var cache = Path.Combine(Path.GetTempPath(), "dof-index-bench-" + Guid.NewGuid().ToString("N"));
        try
        {
            MapCatalog.RefreshCatalog();
            if (!MapCatalog.SetActiveMap(id)) throw new InvalidOperationException("Missing map " + id);
            MapRasterCatalog.ResetCatalog();
            TerrainCatalog.ResetCatalog();
            var world = Campaign.CreateBootstrap(42);
            var states = WorldMapSource.States;
            var control = WorldMapSource.Control;
            var width = WorldMapSource.Width;
            var height = WorldMapSource.Height;
            using var process = Process.GetCurrentProcess();
            Console.WriteLine($"PROVINCE_INDEX map={id} width={width} height={height} " +
                $"order={(reverse ? "BAAB" : "ABBA")} pid={Environment.ProcessId} {NativeKernelsLoader.Diagnostic}");

            ProvinceTopology Full()
            {
                if (!MapRasterCatalog.TryBuildProvinceTopology(states, control, width, height, out var map, out var message))
                    throw new InvalidDataException(message);
                return map;
            }

            // Force comparable collection boundaries outside the timed interval.
            // Process CPU includes worker threads. The Rust vector capacities are
            // reported separately, never counted as GC bytes or retained memory.
            Sample Measure(string phase, int run, bool useNative, Func<ProvinceTopology> action)
            {
                NativeProvinceIndex.Enabled = useNative;
                var before = NativeProvinceIndex.Runs;
                GC.Collect(2, GCCollectionMode.Forced, true, false);
                var cpu = process.TotalProcessorTime;
                var startBytes = GC.GetTotalAllocatedBytes(true);
                var start = Stopwatch.GetTimestamp();
                var map = action();
                var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                var allocated = GC.GetTotalAllocatedBytes(true) - startBytes;
                var cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
                var calls = NativeProvinceIndex.Runs - before;
                if (calls != (useNative && phase != "cache" ? 1 : 0))
                    throw new InvalidOperationException($"Unexpected native count {calls} for {phase} native={useNative}.");
                if (map.ProvinceCount != MapCatalog.ActiveEntry.CompiledProvinceCount)
                    throw new InvalidDataException("A benchmark loaded an unexpected province count.");
                process.Refresh();
                var scratch = calls != 0 ? NativeProvinceIndex.LastNativeScratchBytes : 0;
                Console.WriteLine(FormattableString.Invariant(
                    $"PROVINCE_SAMPLE map={id} phase={phase} run={run} path={(useNative ? "B" : "A")} calls={calls} wall_ms={elapsed:F3} cpu_ms={cpuMs:F3} managed_bytes={allocated} native_scratch={scratch} process_peak={process.PeakWorkingSet64}"));
                GC.KeepAlive(map);
                return new(elapsed, cpuMs, allocated, scratch);
            }

            void Compare(string phase, int blocks, Func<ProvinceTopology> read)
            {
                Measure(phase, -2, reverse, read);
                Measure(phase, -1, !reverse, read);
                var managed = new List<Sample>();
                var native = new List<Sample>();
                for (int step = 0; step < 4 * blocks; step++)
                {
                    var takeNative = reverse != (step % 4 is 1 or 2);
                    var samples = takeNative ? native : managed;
                    samples.Add(Measure(phase, step + 1, takeNative, read));
                }
                static double Median(IEnumerable<double> values)
                {
                    var sorted = values.Order().ToArray();
                    return (sorted[sorted.Length / 2] + sorted[(sorted.Length - 1) / 2]) * .5;
                }
                void Report(string path, List<Sample> samples) =>
                    Console.WriteLine(FormattableString.Invariant(
                        $"PROVINCE_MEDIAN map={id} phase={phase} path={path} n={samples.Count} wall_ms={Median(samples.Select(s => s.Elapsed)):F3} cpu_ms={Median(samples.Select(s => s.Cpu)):F3} managed_bytes={Median(samples.Select(s => (double)s.ManagedBytes)):F0} native_scratch={samples.Max(s => s.NativeScratch)}"));
                Report("A", managed);
                Report("B", native);
            }

            Measure("first", 0, reverse, Full);
            // LoadDefinitions and LoadRgb are the actual loader, outside the
            // index-only interval. The full phase below includes both of them.
            void MeasureIndex()
            {
                var palette = MapRasterCatalog.LoadDefinitions(MapRasterCatalog.DefinitionPath);
                var raster = DataMapPng.LoadRgb(MapRasterCatalog.ProvincePath);
                Compare("index", 3, () => ProvinceTopology.FromColorRaster(states, control, width, height, raster, palette));
            }
            MeasureIndex();
            Compare("full", 2, Full);
            var stamp = MapRasterCatalog.RegionFingerprint(states);
            if (!MapBootCache.TryWrite(cache, stamp, new MapBootCacheData { Provinces = Full() }, out var error,
                    includeTerrainSurfaceSlots: false)) throw new InvalidOperationException(error);
            Compare("cache", 1, () =>
            {
                if (!MapBootCache.TryRead(cache, stamp, width, height, out var hit, out var reason))
                    throw new InvalidOperationException(reason);
                return hit.Provinces;
            });
            GC.KeepAlive(world);
        }
        finally
        {
            NativeProvinceIndex.Enabled = enabled;
            if (Directory.Exists(cache)) Directory.Delete(cache, true);
            if (previous != MapCatalog.ActiveMapId)
            {
                MapCatalog.SetActiveMap(previous);
                MapRasterCatalog.ResetCatalog();
                TerrainCatalog.ResetCatalog();
            }
        }
    }
}
