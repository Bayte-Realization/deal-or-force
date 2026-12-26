// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private void VerifyProvinceIndex()
    {
        var enabled = NativeProvinceIndex.Enabled;
        var unavailable = NativeKernelsLoader.SimulateUnavailableForTests;
        var required = System.Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1" ||
            System.Environment.GetEnvironmentVariable("DOF_EXPECT_NATIVE_KERNELS") == "1";
        try
        {
            // Province 1 straddles the date line. Province 4 lies on the
            // opposite pole, separated by a complete row of ocean.
            ushort[] labels = [1,0,2,2,3,3,1,1, 0,0,0,0,0,0,0,0, 0,4,4,0,0,0,0,0];
            var pixels = new byte[labels.Length * 3];
            var palette = new Dictionary<int, int>();
            for (var i = 0; i < labels.Length; i++)
            {
                if (labels[i] == 0) continue;
                pixels[i * 3 + 2] = (byte)labels[i];
                palette[labels[i]] = labels[i];
            }
            var raster = new RgbDataMap(8, 3, pixels);
            ProvinceTopology Read() => ProvinceTopology.FromColorRaster(labels, labels, 8, 3, raster, palette);
            var first = NativeProvinceIndex.Runs;
            NativeProvinceIndex.Enabled = false;
            var baseline = Read();
            Check(NativeProvinceIndex.Runs == first && baseline.ProvinceCenterCell[1] == 7 &&
                baseline.LandNeighbors[4].Length == 0, "managed province index handles the date line and ocean");
            NativeProvinceIndex.Enabled = true;
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            var available = NativeProvinceIndex.Available;
            Check(!required || available, "province index export is present when required " + NativeKernelsLoader.Diagnostic);

            bool Same(ProvinceTopology result) =>
                baseline.CellToProvince.SequenceEqual(result.CellToProvince) &&
                baseline.ProvinceToState.SequenceEqual(result.ProvinceToState) &&
                baseline.ProvinceToNation.SequenceEqual(result.ProvinceToNation) &&
                baseline.ProvinceCenterCell.SequenceEqual(result.ProvinceCenterCell) &&
                baseline.EdgeCount == result.EdgeCount &&
                baseline.LandNeighbors.Zip(result.LandNeighbors).All(pair => pair.First.SequenceEqual(pair.Second));
            Check(Same(Read()) && NativeProvinceIndex.Runs == first + (available ? 1 : 0),
                "available loader builds the exact province graph");
            var beforeFallback = NativeProvinceIndex.Runs;
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Check(!NativeProvinceIndex.Available && Same(Read()) && NativeProvinceIndex.Runs == beforeFallback,
                "a missing library uses the managed fallback even after an export was cached");
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            pixels[5] = 9;
            var rejected = false;
            try { Read(); }
            catch (InvalidDataException ex) { rejected = ex.Message == "provinces.png colours ocean pixel 1."; }
            Check(rejected && NativeProvinceIndex.Runs == beforeFallback,
                "invalid mod data keeps the managed ocean pixel error");
            GD.Print($"PROVINCE_INDEX native={available} default={enabled} required={required} successful_calls={beforeFallback - first} fallback=checked");
        }
        finally
        {
            NativeKernelsLoader.SimulateUnavailableForTests = unavailable;
            NativeProvinceIndex.Enabled = enabled;
        }
    }
}
