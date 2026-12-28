// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using DealOrForce.Simulation;

internal static class WaterfrontLifetimeTests
{
    [TestSuite("--waterfront-lifetime-only", Order = 2708, IncludeInDefaultRun = false,
        Description = "Interleave coasts, rivers, dry maps and clones, then release the last cached raster")]
    public static void Run()
    {
        CheckWorlds();
        CheckReleased(cached: false);
        CheckReleased(cached: true);
    }

    private static ProvinceTopology Map(bool sea)
    {
        const int width = 8, height = 4;
        var states = new ushort[width * height];
        var pixels = new byte[states.Length * 3];
        for (int i = 0; i < states.Length; i++)
        {
            if (sea && i % width == 0) continue;
            states[i] = 1;
            pixels[3 * i + 2] = 1;
        }
        return ProvinceTopology.FromColorRaster(states, (ushort[])states.Clone(), width, height,
            new RgbDataMap(width, height, pixels), new Dictionary<int, int> { [1] = 1 });
    }

    private static void CheckWorlds()
    {
        var sea = Map(true);
        var dry = Map(false);
        var river = dry.CloneForOverrides();
        river.RiverIntensityByProvince[1] = 1;
        if (!ReferenceEquals(dry.CellToProvince, river.CellToProvince))
            throw new Exception("Expected two maps sharing a raster");
        // Adjacent calls can hit the fast path. Switching back goes through the weak table.
        Parallel.For(0, 2, new ParallelOptions { MaxDegreeOfParallelism = 2 }, worker =>
        {
            var maps = new[] { sea, dry, river };
            var expected = new[] { WaterAccess.Sea, WaterAccess.None, WaterAccess.Inland };
            for (int i = 0; i < 128; i++)
            {
                int slot = (i / 2 + worker) % maps.Length;
                if (Waterfront.OfProvince(maps[slot], 1) != expected[slot])
                    throw new Exception("Waterfront result crossed world boundaries");
            }
        });
        Console.WriteLine("PASS waterfront independent peers and cloned geography");
    }

    private static void CheckReleased(bool cached)
    {
        var closed = VisitLastMap(cached);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        if (closed.Map.IsAlive || closed.Raster.IsAlive)
            throw new Exception("Waterfront retained the last map, cached=" + cached);
        Console.WriteLine("PASS waterfront releases the last map and raster, cached=" + cached);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Map, WeakReference Raster) VisitLastMap(bool cached)
    {
        var map = Map(true);
        if (cached)
        {
            _ = Waterfront.OfProvince(map, 1);
            _ = Waterfront.OfProvince(Map(false), 1);
        }
        if (Waterfront.OfProvince(map, 1) != WaterAccess.Sea)
            throw new Exception("Missing coast on the last map");
        return (new(map), new(map.CellToProvince));
    }
}
