using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Tools;

/// <summary>Rebuild the selected map on both paths, including the managed
/// harbour and passage tables. Run in a separate SimBench process on each pack.</summary>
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
        var pairs = Math.Clamp(ctx.IntArg("--pairs", 4), 1, 30);
        var cold = ctx.Campaign.Defines.SeaLaneIceLatitude;
        var width = Math.Clamp(ctx.Campaign.Defines.SeaLanePassageWidth, 0, 8);
        var ms = new[] { new double[pairs], new double[pairs] };
        var allocated = new long[2];
        try
        {
            if (!NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapSeaGraph))
                throw new InvalidOperationException("Sea graph capability missing; fallback is not a native test.");
            foreach (var config in new[] { (cold, width), (90f, 0), (68f, 5) })
            {
                NativeKernelsLoader.EnableSeaGraph = false;
                build(map, config.Item1, config.Item2);
                var reference = Capture();
                var count = NativeSeaGraph.Builds;
                NativeKernelsLoader.EnableSeaGraph = true;
                build(map, config.Item1, config.Item2);
                if (NativeSeaGraph.Builds != count + 1) throw new InvalidOperationException("Native build fell back.");
                Compare(reference, Capture());
                Console.WriteLine($"SEA_EQUAL map={ctx.Campaign.MapId} ice={config.Item1} width={config.Item2} " +
                    $"nodes={reference[1].Length} links={reference[8].Length} basins={reference[6].Length} arrays={Fields.Length}");
            }
            for (int i = 0; i < pairs; i++)
            for (int j = 0; j < 2; j++)
            {
                int path = (i + j) & 1;
                NativeKernelsLoader.EnableSeaGraph = path == 1;
                int count = NativeSeaGraph.Builds;
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                var start = Stopwatch.GetTimestamp();
                build(map, cold, width);
                ms[path][i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                allocated[path] += GC.GetAllocatedBytesForCurrentThread() - bytes;
                if (NativeSeaGraph.Builds != count + path) throw new InvalidOperationException("Incorrect dispatch.");
                Console.WriteLine($"SEA_TIME pair={i} native={path} ms={ms[path][i]:F3}");
            }
            for (int i = 0; i < 2; i++)
            {
                Array.Sort(ms[i]);
                double median = (ms[i][(pairs - 1) / 2] + ms[i][pairs / 2]) * .5;
                Console.WriteLine($"SEA_MEDIAN native={i} pairs={pairs} ms={median:F3} managed_bytes={allocated[i]/pairs}");
            }
            return 0;
        }
        finally { NativeKernelsLoader.EnableSeaGraph = previous; }
    }
}
