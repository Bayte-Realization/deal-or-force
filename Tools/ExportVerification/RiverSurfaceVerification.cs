// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-river-surface-only. Exercise the exported binding even when the
    // normal startup would be a cache hit, then force the missing-export path.
    private void VerifyRiverSurface()
    {
        var savedChoice = NativeRiverSurface.Override;
        var enabled = NativeRiverSurface.Enabled(false);
        var packedEnabled = NativeRiverSurface.Enabled(true);
        var unavailable = NativeKernelsLoader.SimulateUnavailableForTests;
        var required = System.Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1" ||
            System.Environment.GetEnvironmentVariable("DOF_EXPECT_NATIVE_KERNELS") == "1";
        const int width = 2050, height = 514;
        RiverFeature[] courses =
        [
            new("northern seam", 1, [[new(-179, 80), new(179, 5)]]),
            new("mouth", 5, [[new(178, -71), new(179.99f, -89.9f)]]),
            new("tributary", 2, [[new(12, -6), new(12, 31)]]),
            new("equal", 2, [[new(12, 31), new(12, -6)]])
        ];
        try
        {
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            var available = NativeRiverSurface.Available;
            Check(!required || available, "river surface export is present when required");
            var first = NativeRiverSurface.Runs;
            NativeRiverSurface.Override = false;
            var reference = HydrologySurfaceData.BuildCentreline(width, height, courses);
            var expected = HydrologySurfaceData.PackRiverCentreline(reference, width, height).Value;
            Check(NativeRiverSurface.Runs == first && expected.HeaderRows > 0,
                "managed river painter supplies a sparse reference sheet");
            bool Exact()
            {
                var full = HydrologySurfaceData.BuildCentreline(width, height, courses);
                var sheet = HydrologySurfaceData.BuildMobileRiverAtlas(width, height, courses);
                return reference.AsSpan().SequenceEqual(full) && sheet is { } actual &&
                    expected.Height == actual.Height && expected.Width == actual.Width &&
                    expected.HeaderRows == actual.HeaderRows && expected.Pixels.AsSpan().SequenceEqual(actual.Pixels);
            }
            NativeRiverSurface.Override = true;
            Check(Exact() && NativeRiverSurface.Runs - first == (available ? 2 : 0),
                "river pixels, ties, directory and partial tiles match in both layouts");
            var beforeFallback = NativeRiverSurface.Runs;
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Check(!NativeRiverSurface.Available && Exact() && NativeRiverSurface.Runs == beforeFallback,
                "missing river library after use falls back to both managed paths");
            GD.Print($"RIVER_SURFACE native={available} default={enabled} packed={packedEnabled} required={required} successful_calls={beforeFallback - first} fallback=checked");
        }
        finally
        {
            NativeKernelsLoader.SimulateUnavailableForTests = unavailable;
            NativeRiverSurface.Override = savedChoice;
        }
    }
}
