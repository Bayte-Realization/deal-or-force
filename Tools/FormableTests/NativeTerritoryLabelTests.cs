// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DealOrForce;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class NativeTerritoryLabelTests
{
    [TestSuite("--territory-labels-only", IncludeInDefaultRun = false,
        Description = "Check map lettering for islands, seams, sparse tags and all shipped ownership grids.")]
    public static void Check() => Run(true);

    [TestSuite("--territory-fixtures-only", IncludeInDefaultRun = false,
        Description = "Check label geometry, dictionary order, ABI rejection and managed fallback.")]
    public static void Fixtures() => Run(false);

    private static void Run(bool shipped)
    {
        var old = NativeTerritoryLabels.Enabled;
        var missing = NativeKernelsLoader.SimulateUnavailableForTests;
        var current = MapCatalog.ActiveMapId;
        try
        {
            var available = NativeTerritoryLabels.Available;
            Console.WriteLine($"LABELS native={available} default={old} {NativeKernelsLoader.Diagnostic}");
            Require(available || Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") != "1", "required export");
            NativeTerritoryLabels.Enabled = true;
            Compare(new ushort[24], 6, 4, 1, available);
            // A one-cell island at the date line can sample the mainland
            // diagonally. Skipping it changes the insertion order of labels.
            ushort[] island = { 0, 0, 0, 1, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0 };
            Compare(island, 4, 4, 1, available);
            Require(TerritoryLabelLayout.BuildTerritoryLabelAnchors(island, 4, 4)[1].Cells == 1,
                "isolated first pixel survives a failed larger chord");
            const int w = 50;
            const int h = 16;
            var seam = new ushort[w * h];
            for (var y = 2; y < 14; y++)
            for (var x = 0; x < w; x++)
            {
                if (x < 7 || x >= 43) seam[y * w + x] = ushort.MaxValue;
                if (x is >= 9 and < 19 or >= 27 and < 37) seam[y * w + x] = 4;
            }
            Compare(seam, w, h, 2, available);
            var labels = TerritoryLabelLayout.BuildTerritoryLabelAnchors(seam, w, h, 2);
            Require(labels.Count == 2 && labels[4].CenterX < 40 && labels[ushort.MaxValue].Cells == 672,
                "equal islands keep their first label and both edges form one territory");
            var fallback = new NativeTerritoryLabels.Anchor[1];
            fallback[0].Nation = 123;
            Require(NativeTerritoryLabels.Build(seam, w, h, 2, fallback) < 0 && fallback[0].Nation == 123,
                "partial result not returned on capacity error");
            Require(NativeTerritoryLabels.Build(seam, w, h - 1, 2, fallback) < 0 &&
                    NativeTerritoryLabels.Build(seam, w, h, 0, fallback) < 0, "invalid dimensions rejected");
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Compare(seam, w, h, 4, false);
            NativeKernelsLoader.SimulateUnavailableForTests = missing;
            var rng = new Random(20261226);
            for (var i = 0; i < 80; i++)
            {
                var width = rng.Next(1, 175);
                var height = rng.Next(1, 100);
                var cells = new ushort[width * height];
                for (var j = 0; j < 17; j++)
                {
                    var left = rng.Next(width);
                    var top = rng.Next(height);
                    var dx = rng.Next(1, width + 1);
                    var dy = rng.Next(1, height + 1);
                    var value = (ushort)rng.Next(0, 7);
                    for (var y = top; y < height && y < top + dy; y++)
                    for (var x = left; x < left + dx; x++) cells[y * width + x % width] = value;
                }
                Compare(cells, width, height, 1 << (i % 3), available);
            }
            Console.WriteLine("PASS labels: 80 randomized ownership grids, seams, ties, capacity and missing module");
            if (!shipped) return;
            MapCatalog.RefreshCatalog();
            foreach (var id in new[] { MapCatalog.CompactId, MapCatalog.StandardId, MapCatalog.TacticalId })
                Measure(id, available);
        }
        finally
        {
            NativeTerritoryLabels.Enabled = old;
            NativeKernelsLoader.SimulateUnavailableForTests = missing;
            if (shipped)
            {
                MapCatalog.SetActiveMap(current);
                MapRasterCatalog.ResetCatalog();
                TerrainCatalog.ResetCatalog();
            }
        }
    }

    private static void Compare(ushort[] cells, int width, int height, int scale, bool native)
    {
        var copy = (ushort[])cells.Clone();
        var expected = TerritoryLabelLayout.ManagedTerritoryLabelAnchors(cells, width, height, scale);
        var runs = NativeTerritoryLabels.Runs;
        var actual = TerritoryLabelLayout.BuildTerritoryLabelAnchors(cells, width, height, scale);
        Require(NativeTerritoryLabels.Runs == runs + (native ? 1 : 0), "expected engine for label placement");
        Require(copy.AsSpan().SequenceEqual(cells), "ownership pixels preserved");
        if (!expected.Keys.SequenceEqual(actual.Keys))
        {
            var index = expected.Keys.Zip(actual.Keys).TakeWhile(pair => pair.First == pair.Second).Count();
            throw new InvalidOperationException($"Tag order at {width}x{height}, scale {scale}, row {index}, " +
                $"expected {expected.Count} [{string.Join(',', expected.Keys.Skip(index).Take(5))}], " +
                $"got {actual.Count} [{string.Join(',', actual.Keys.Skip(index).Take(5))}]");
        }
        foreach (var (nation, target) in expected)
            if (target != actual[nation])
                throw new InvalidOperationException($"Mismatch at {width}x{height} scale {scale} tag {nation}: {target} / {actual[nation]}");
    }

    private static void Require(bool good, string note)
    {
        if (!good) throw new InvalidOperationException("FAIL labels " + note);
    }

    private static void Measure(string map, bool native)
    {
        Require(MapCatalog.SetActiveMap(map), "select " + map);
        MapRasterCatalog.ResetCatalog();
        TerrainCatalog.ResetCatalog();
        foreach (var (source, scale, name) in new[]
        {
            (WorldMapSource.Control, 4, map),
            (WorldMapSource.Control, 1, map),
            (WorldMapSource.States, 4, map + "_regions")
        })
        {
            var width = WorldMapSource.Width / scale;
            var height = WorldMapSource.Height / scale;
            var cells = scale == 1 ? source : new ushort[width * height];
            if (scale > 1)
                for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                    cells[y * width + x] = source[(y * WorldMapSource.Width + x) * scale];
            NativeTerritoryLabels.Enabled = true;
            Compare(cells, width, height, scale, native);
            if (!native) continue;
            foreach (var toggle in new[] { false, true, true, false, true, false, false, true })
            {
                NativeTerritoryLabels.Enabled = toggle;
                var calls = NativeTerritoryLabels.Runs;
                var start = Stopwatch.GetTimestamp();
                var before = GC.GetAllocatedBytesForCurrentThread();
                var result = TerritoryLabelLayout.BuildTerritoryLabelAnchors(cells, width, height, scale);
                var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                var used = GC.GetAllocatedBytesForCurrentThread() - before;
                Require(NativeTerritoryLabels.Runs == calls + (toggle ? 1 : 0), "native call count");
                Console.WriteLine(FormattableString.Invariant(
                    $"LABEL_SAMPLE map={name} scale={scale} native={toggle} ms={elapsed:F3} allocated={used} anchors={result.Count}"));
            }
        }
    }
}
