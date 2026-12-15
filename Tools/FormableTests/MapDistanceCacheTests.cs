using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;

static class MapDistanceCacheTests
{
    [TestSuite("--map-distance-cache-only", Order = 2707, IncludeInDefaultRun = false,
        Description = "Map coordinates and distances stay exact after edits, cache collisions and world switches.")]
    public static void Run()
    {
        var a = Map(37, 19);
        var b = Map(19, 37);
        var clone = a.CloneForOverrides();
        foreach (var id in new[] { int.MinValue, -1, 0, 1, a.ProvinceCount, a.ProvinceCount + 1, int.MaxValue })
        {
            Check(a, id, 1);
            Check(a, 2, id);
        }

        // Same indices, different geometry. Include the date line, both poles and
        // coincident centers, then restore the cached original centers on the clone.
        var first = a.ProvinceCenterCell[1];
        var second = a.ProvinceCenterCell[2];
        foreach (var (left, right) in new[] { (0, 36), (0, 702), (333, 369), (333, 333), (first, second) })
        {
            a.ProvinceCenterCell[1] = b.ProvinceCenterCell[1] = left;
            a.ProvinceCenterCell[2] = b.ProvinceCenterCell[2] = right;
            Check(a, 1, 2);
            Check(b, 1, 2);
            Check(clone, 1, 2);
            Check(a, 2, 1);
        }
        Parallel.For(0, 4, new ParallelOptions { MaxDegreeOfParallelism = 2 }, worker =>
        {
            var map = worker % 2 == 0 ? a : b;
            for (var i = 1; i <= 100; i++)
                for (var j = 1; j <= 100; j++)
                    Check(map, i, j);
        });
        ClosedAreaQueries();
        Console.WriteLine("PASS map distance cache: exact centers and kilometres across 40000 pairs, edits and boundaries.");
    }

    static void ClosedAreaQueries()
    {
        var map = Map(8, 8);
        var owners = Enumerable.Repeat((ushort)1, map.Neighbors.Length).ToArray();
        owners[3] = 2;
        // A chain split by a controller that is absent from the first access set.
        map.Neighbors[1] = [2];
        map.Neighbors[2] = [1, 3];
        map.Neighbors[3] = [2, 4];
        map.Neighbors[4] = [3];
        var access = new HashSet<ushort> { 1 };
        var targets = new HashSet<int> { 4 };
        using (new ProvinceTopology.RouteBatch(map, owners))
        {
            if (map.FindOperationalRoute(1, 4, access, owners).Length != 0 ||
                map.FindOperationalRoute(2, 4, access, owners).Length != 0 ||
                map.FindRouteToAny(1, targets, 1, owners).Length != 0 ||
                map.FindRouteToAny(2, targets, 1, owners).Length != 0)
                throw new Exception("closed area unexpectedly connected");
            targets.Add(1);
            if (!map.FindRouteToAny(2, targets, 1, owners).SequenceEqual(new[] { 1 }) ||
                !map.FindOperationalRoute(2, 1, access, owners).SequenceEqual(new[] { 1 }) ||
                !map.FindOperationalRoute(1, 4, new HashSet<ushort> { 1, 2 }, owners).SequenceEqual(new[] { 2, 3, 4 }))
                throw new Exception("a cached failure hid a valid destination");
        }
        owners[3] = 1;
        if (!map.FindOperationalRoute(1, 4, access, owners).SequenceEqual(new[] { 2, 3, 4 }))
            throw new Exception("closed area survived a change of control");
    }

    static ProvinceTopology Map(int width, int height) => ProvinceTopology.Build(
        Enumerable.Range(1, width * height).Select(i => (ushort)i).ToArray(),
        Enumerable.Repeat((ushort)1, width * height).ToArray(), width, height, _ => false);

    static (float Latitude, float Longitude) RawCenter(ProvinceTopology map, int province)
    {
        if (province <= 0 || province >= map.ProvinceCenterCell.Length) return (0f, 0f);
        var cell = map.ProvinceCenterCell[province];
        return (90f - (cell / map.Width + 0.5f) * 180f / map.Height,
            -180f + (cell % map.Width + 0.5f) * 360f / map.Width);
    }

    static void Check(ProvinceTopology map, int a, int b)
    {
        var from = RawCenter(map, a);
        var actual = map.CenterOf(a);
        var expectedKm = SupportCore.DistanceKm(from, RawCenter(map, b));
        if (BitConverter.SingleToInt32Bits(from.Latitude) != BitConverter.SingleToInt32Bits(actual.Latitude)
            || BitConverter.SingleToInt32Bits(from.Longitude) != BitConverter.SingleToInt32Bits(actual.Longitude)
            || BitConverter.SingleToInt32Bits(expectedKm) != BitConverter.SingleToInt32Bits(SupportCore.DistanceKm(map, a, b)))
            throw new Exception($"coordinate or distance mismatch on {map.Width}x{map.Height} for {a} -> {b}");
    }
}
