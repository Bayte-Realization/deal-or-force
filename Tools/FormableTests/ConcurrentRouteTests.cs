// SPDX-License-Identifier: GPL-3.0-only
using DealOrForce.Simulation;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

internal static class ConcurrentRouteTests
{
    [TestSuite("--concurrent-routes-only", IncludeInDefaultRun = false,
        Description = "Overlap paths through a single topology, including in-place and reentrant searches.")]
    public static void Run()
    {
        var map = Corridor();
        foreach (var nested in new[] { false, true })
        foreach (var fill in new[] { false, true })
            Overlap(map, nested, fill);
        var domestic = new ushort[] { 0, 7, 7, 7, 7, 8 };
        var targets = new HashSet<int> { 4 };
        Parallel.For(0, 20000, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            var route = (i % 3) switch
            {
                0 => map.FindRoute(1, 4, 7, domestic),
                1 => map.FindRouteToAny(1, targets, 7, domestic),
                _ => map.FindOperationalRoute(1, 4, 7, 7, domestic)
            };
            Expect(route.SequenceEqual(new[] { 2, 3, 4 }), "parallel route");
        });
        using var malformed = ProvinceRouteSearch.Start(new(1, 6));
        malformed.Visit(new(3, 3));
        malformed.Visit(new(3, 4));
        var to = new List<int>();
        malformed.Finish(4, to);
        Expect(to.Count == 0, "a cyclic trail cannot append even a partial route");
        Console.WriteLine("ROUTE_OK overlap=4 parallel=20000 cycle=1");
    }

    private static void Overlap(ProvinceTopology map, bool nested, bool fill)
    {
        var controls = new ushort[] { 0, 1, 2, 3, 4, 5 };
        var allow = new Interrupt(() =>
        {
            void Inner() => Expect(map.FindOperationalRoute(3, 2, 3, 2, controls).SequenceEqual(new[] { 2 }), "inner");
            if (nested) Inner();
            else
            {
                var job = Task.Factory.StartNew(Inner, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                Expect(job.Wait(5000), "worker completed while the parent was paused");
            }
        });
        var result = new List<int> { 99 };
        if (fill) map.FillOperationalRoute(1, 4, allow, controls, result);
        else result = map.FindOperationalRoute(1, 4, allow, controls).ToList();
        Expect(allow.Interrupted && result.SequenceEqual(new[] { 2, 3, 4 }), "the outer route keeps its own predecessors");
    }

    private sealed class Interrupt(Action pause) : HashSet<ushort>(new ushort[] { 1, 2, 3, 4 }), IReadOnlySet<ushort>
    {
        private int _checks;
        internal bool Interrupted => _checks >= 2;

        bool IReadOnlySet<ushort>.Contains(ushort p)
        {
            if (p == 4 && ++_checks == 2) pause();
            return Contains(p);
        }
    }

    private static ProvinceTopology Corridor()
    {
        var ids = Enumerable.Range(1, 5).Select(id => (ushort)id).ToArray();
        var rgb = new byte[15];
        for (byte id = 1; id <= 5; id++) rgb[id * 3 - 1] = id;
        return ProvinceTopology.FromColorRaster(ids, ids, 5, 1,
            new RgbDataMap(5, 1, rgb), Enumerable.Range(1, 5).ToDictionary(id => id));
    }

    private static void Expect(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }
}
