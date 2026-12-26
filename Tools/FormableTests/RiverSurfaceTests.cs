// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class RiverSurfaceTests
{
    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("FAIL river surface: " + detail);
        Console.WriteLine("PASS river surface: " + detail);
    }

    [TestSuite("--river-surface-only", IncludeInDefaultRun = false,
        Description = "Cold desktop RGBA and phone river atlas parity, seam, partial tiles and fallback.")]
    public static void Run()
    {
        var savedChoice = NativeRiverSurface.Override;
        var enabled = NativeRiverSurface.Enabled(false);
        var packedEnabled = NativeRiverSurface.Enabled(true);
        var missing = NativeKernelsLoader.SimulateUnavailableForTests;
        try
        {
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            var available = NativeRiverSurface.Available;
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1" ||
                Environment.GetEnvironmentVariable("DOF_EXPECT_NATIVE_KERNELS") == "1")
                Check(available, "required dof_river_surface_v1 export " + NativeKernelsLoader.Diagnostic);

            var courses = Fixture();
            const int w = 2050, h = 1026;
            NativeRiverSurface.Override = false;
            var full = HydrologySurfaceData.BuildCentreline(w, h, courses);
            var expected = HydrologySurfaceData.PackRiverCentreline(full, w, h).Value;
            Check(Same(expected, HydrologySurfaceData.BuildMobileRiverAtlas(w, h, courses)),
                "managed preset keeps every header, partial tile and padding byte");
            var desktop = HydrologySurfaceData.BuildCentreline(w, h, courses, 9);
            Check(!desktop.AsSpan().SequenceEqual(full), "rank 9 has an independent desktop course");
            CheckDefaultPolicy(courses, full, expected, available);
            NativeRiverSurface.Override = true;
            var first = NativeRiverSurface.Runs;
            var direct = HydrologySurfaceData.BuildCentreline(w, h, courses);
            Check(direct.AsSpan().SequenceEqual(full) && NativeRiverSurface.Runs == first + (available ? 1 : 0),
                "shifted seam, poles, same-distance ties and degenerate segments match");
            Check(desktop.AsSpan().SequenceEqual(HydrologySurfaceData.BuildCentreline(w, h, courses, 9)),
                "desktop rank 9 matches the entire reference field");
            var packed = HydrologySurfaceData.BuildMobileRiverAtlas(w, h, courses);
            Check(Same(expected, packed) && NativeRiverSurface.Runs == first + (available ? 3 : 0),
                "phone path packs exactly the same sparse atlas");
            if (available)
                Check(NativeRiverSurface.LastNativeScratchBytes is > 0 and <= 3 * 1024 * 1024 &&
                      NativeRiverSurface.LastStagingBytes is > 0 and <= 10 * 1024 * 1024,
                    "phone scratch and temporary sheet are bounded");

            first = NativeRiverSurface.Runs;
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Check(!NativeRiverSurface.Available && full.AsSpan().SequenceEqual(
                HydrologySurfaceData.BuildCentreline(w, h, courses)) &&
                Same(expected, HydrologySurfaceData.BuildMobileRiverAtlas(w, h, courses)) &&
                NativeRiverSurface.Runs == first, "missing or obsolete DLL follows managed code after a successful call");
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            Check(full.AsSpan().SequenceEqual(HydrologySurfaceData.BuildCentreline(w, h, courses.AsReadOnly())) &&
                NativeRiverSurface.Runs == first, "custom providers keep their single-pass enumeration");
            CheckNarrowMaps(courses, available);
            CheckDeclines([new RiverFeature("outside map", 1, [[new(-30, 94), new(-29, 0)]])],
                "nonstandard mod coordinates");
            CheckDeclines([], "empty course list");
            CheckDeclines([new RiverFeature("all hidden", 9, [[new(0, 0), new(1, 0)]])], "no visible strokes");
            CheckDeclines([new RiverFeature("large", 1, [[new(-10, -5), new(-9, 0)]])],
                "custom axis above the native limit", 8193, 1);
            var crowded = Enumerable.Range(0, 129).Select(i =>
            {
                var y = 90f - 180f * i / 128;
                return new HydroPoint[] { new(-180, y), new(0, y), new(180, y) };
            }).ToArray();
            first = NativeRiverSurface.Runs;
            RiverFeature[] network = [new("dense network", 2, crowded)];
            Check(HydrologySurfaceData.BuildMobileRiverAtlas(w, h, network) is null && NativeRiverSurface.Runs == first,
                "dense output declines packing instead of dropping samples");
            Console.WriteLine($"RIVER_SURFACE available={available} default={enabled} packed={packedEnabled} successful_calls={NativeRiverSurface.Runs}");
        }
        finally
        {
            NativeRiverSurface.Override = savedChoice;
            NativeKernelsLoader.SimulateUnavailableForTests = missing;
        }
    }

    private static bool Same(CachedRiverAtlas expected, CachedRiverAtlas? actual) =>
        actual is { } found && expected.Width == found.Width && expected.Height == found.Height &&
        expected.HeaderRows == found.HeaderRows && expected.Pixels.AsSpan().SequenceEqual(found.Pixels);

    private static void CheckDefaultPolicy(List<RiverFeature> courses, byte[] full, CachedRiverAtlas sheet, bool available)
    {
        NativeRiverSurface.Override = null;
        var first = NativeRiverSurface.Runs;
        var windows = OperatingSystem.IsWindows() &&
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64;
        Check(NativeRiverSurface.Enabled(false) == windows && !NativeRiverSurface.Enabled(true),
            "only the Windows x64 full layout opts in by default");
        var direct = HydrologySurfaceData.BuildCentreline(2050, 1026, courses);
        Check(full.AsSpan().SequenceEqual(direct) && NativeRiverSurface.Runs == first + (available && windows ? 1 : 0),
            "automatic full path uses the measured target and stays byte exact");
        first = NativeRiverSurface.Runs;
        Check(Same(sheet, HydrologySurfaceData.BuildMobileRiverAtlas(2050, 1026, courses)) &&
            NativeRiverSurface.Runs == first, "automatic mobile path keeps the lower first-launch peak");
    }

    private static void CheckNarrowMaps(List<RiverFeature> courses, bool available)
    {
        var first = NativeRiverSurface.Runs;
        var shapes = new[] { (1, 1), (2, 33), (3, 7), (4, 65), (7, 32), (31, 1), (35, 38) };
        foreach (var (w, h) in shapes)
        {
            NativeRiverSurface.Override = false;
            var expected = HydrologySurfaceData.BuildCentreline(w, h, courses);
            NativeRiverSurface.Override = true;
            var actual = HydrologySurfaceData.BuildCentreline(w, h, courses);
            Check(actual.AsSpan().SequenceEqual(expected), $"all pixels on a {w}x{h} custom map");
        }
        Check(NativeRiverSurface.Runs == first + (available ? shapes.Length : 0),
            "narrow maps exercise repeated wraps, incomplete groups and partial bands");
    }

    private static void CheckDeclines(RiverFeature[] courses, string reason, int width = 71, int height = 37)
    {
        var first = NativeRiverSurface.Runs;
        NativeRiverSurface.Override = false;
        var expected = HydrologySurfaceData.BuildCentreline(width, height, courses);
        NativeRiverSurface.Override = true;
        var actual = HydrologySurfaceData.BuildCentreline(width, height, courses);
        Check(actual.AsSpan().SequenceEqual(expected) && NativeRiverSurface.Runs == first, reason + " falls back intact");
    }

    private static List<RiverFeature> Fixture()
    {
        var points = new Random(7331);
        var courses = new List<RiverFeature>
        {
            new("polar", 1, [[new(180, 90), new(179.9f, -90)]]),
            new("seam", 3, [[new(179, -89), new(-178, -10), new(178, 70)]]),
            new("first", 6, [[new(-90, 0), new(-80, 0)]]),
            new("greater", 2, [[new(-80, 0), new(-90, 0)]]),
            new("equal", 2, [[new(-90, 0), new(-80, 0)]]),
            new("point", 2, [[new(0, 0), new(0, 0)]]),
            new("extra", 9, [[new(30, 27), new(31, 27)]])
        };
        for (var i = 0; i < 250; i++)
        {
            var x = points.NextSingle() * 350 - 175;
            var y = points.NextSingle() * 172 - 86;
            courses.Add(new RiverFeature("", i % 7, [[new(x,y),new(x + .17f,y + .22f), new(x + .21f,y - .17f)]]));
        }
        return courses;
    }
}
