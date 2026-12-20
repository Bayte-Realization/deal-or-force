using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Tools;

/// <summary>Rebuild the selected map on both paths, comparing the reference, graph-only
/// and combined graph and harbour paths. Run in a separate SimBench process on each pack.</summary>
internal static class SeaGraphReport
{
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Static;
    private static readonly string[] Fields =
    [
        "CellFirst", "_nodePixel", "_nodeLatitude", "_nodeLongitude", "_nodePassage",
        "_nodeBasin", "_basinSize", "_linkStart", "_links", "_harbourPixel", "_harbourNode",
        "_coastal", "_holders"
    ];

    private static Array[] Capture() => Fields.Select(name =>
        (Array)typeof(SeaLanes).GetField(name, Flags)!.GetValue(null)!).ToArray();

    private static void Compare(Array[] expected, Array[] actual)
    {
        for (var i = 0; i < Fields.Length; i++)
        {
            if (expected[i].Length != actual[i].Length)
                throw new InvalidOperationException($"{Fields[i]} changed length");
            var size = Buffer.ByteLength(expected[i]);
            var before = new byte[size];
            var after = new byte[size];
            Buffer.BlockCopy(expected[i], 0, before, 0, size);
            Buffer.BlockCopy(actual[i], 0, after, 0, size);
            if (before.AsSpan().SequenceEqual(after)) continue;
            var first = Enumerable.Range(0, size).First(j => before[j] != after[j]);
            throw new InvalidOperationException($"{Fields[i]} differs at byte {first}");
        }
    }

    [SimBenchReport("--sea-graph-only", SimBenchPhase.PreWarm, Order = 48,
        Description = "Bitwise parity and paired cold builds of sea topology. Requires the Rust sea graph.")]
    public static int Run(SimBenchContext ctx)
    {
        var map = ctx.Campaign.ProvinceMap ?? throw new InvalidOperationException("No province map.");
        var build = typeof(SeaLanes).GetMethod("Build", Flags)!
            .CreateDelegate<Action<ProvinceTopology, float, int>>();
        var previous = NativeKernelsLoader.EnableSeaGraph;
        var previousPorts = NativeKernelsLoader.EnableHarbours;
        var hasPorts = NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapHarbours);
        if (ctx.Has("--require-harbours") && !hasPorts)
            throw new InvalidOperationException("Native harbour capability is required.");
        var paths = hasPorts ? 3 : 2;
        var pairs = Math.Clamp(ctx.IntArg("--pairs", 4), 1, 30);
        var cold = ctx.Campaign.Defines.SeaLaneIceLatitude;
        var width = Math.Clamp(ctx.Campaign.Defines.SeaLanePassageWidth, 0, 8);
        var ms = Enumerable.Range(0, paths).Select(_ => new double[pairs]).ToArray();
        var allocated = new long[paths];

        void Measure(int path, int pair, float latitude, int passageWidth)
        {
            NativeKernelsLoader.EnableSeaGraph = path != 0;
            NativeKernelsLoader.EnableHarbours = path == 2;
            int count = NativeSeaGraph.Builds, ports = NativeSeaGraph.HarbourBuilds;
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            build(map, latitude, passageWidth);
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var added = GC.GetAllocatedBytesForCurrentThread() - bytes;
            if (NativeSeaGraph.Builds != count + (path == 0 ? 0 : 1) ||
                NativeSeaGraph.HarbourBuilds != ports + (path == 2 ? 1 : 0))
                throw new InvalidOperationException($"Incorrect dispatch on path {path}.");
            if (pair < 0) return;
            ms[path][pair] = elapsed;
            allocated[path] += added;
            Console.WriteLine($"SEA_TIME pair={pair} native={path} ms={elapsed:F3}");
        }

        try
        {
            if (!NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapSeaGraph))
                throw new InvalidOperationException("Sea graph capability missing; fallback is not a native test.");
            foreach (var config in new[] { (cold, width), (90f, 0), (68f, 5) })
            {
                Measure(0, -1, config.Item1, config.Item2);
                var reference = Capture();
                for (int path = 1; path < paths; path++)
                {
                    Measure(path, -1, config.Item1, config.Item2);
                    Compare(reference, Capture());
                }
                Console.WriteLine($"SEA_EQUAL map={ctx.Campaign.MapId} ice={config.Item1} width={config.Item2} " +
                    $"nodes={reference[1].Length} links={reference[8].Length} basins={reference[6].Length} arrays={Fields.Length}");
            }
            if (hasPorts)
            {
                // Alternating land and water rows exceed the harbour scratch
                // cap but still form a perfectly valid, small water graph.
                NativeKernelsLoader.EnableSeaGraph = NativeKernelsLoader.EnableHarbours = true;
                const int w = 2048, h = 1024;
                var striped = new ushort[w * h];
                for (int y = 1; y < h; y += 2) striped.AsSpan(y * w, w).Fill(1);
                if (!NativeSeaGraph.TryBuild(striped, w, h, 0, h, new(), new(),
                        new int[360 * 180 + 1], map, 1, out var retry) ||
                    retry.Sizes.Length != h / 2 || retry.Pixel.Length != 360 * (h / 2) ||
                    retry.HarbourPixels != null || retry.HarbourNodes != null)
                    throw new InvalidOperationException("Expected graph-only recovery for dense shoreline.");
                Console.WriteLine("SEA_COAST_LIMIT graph=rust harbours=managed");
            }
            for (int i = 0; i < pairs; i++)
            for (int j = 0; j < paths; j++)
                Measure((i + j) % paths, i, cold, width);
            for (int i = 0; i < paths; i++)
            {
                Array.Sort(ms[i]);
                double median = (ms[i][(pairs - 1) / 2] + ms[i][pairs / 2]) * .5;
                Console.WriteLine($"SEA_MEDIAN native={i} pairs={pairs} ms={median:F3} managed_bytes={allocated[i]/pairs}");
            }
            return 0;
        }
        finally
        {
            NativeKernelsLoader.EnableSeaGraph = previous;
            NativeKernelsLoader.EnableHarbours = previousPorts;
        }
    }
}
