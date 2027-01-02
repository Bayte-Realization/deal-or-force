// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

public sealed partial class NativeProvinceGraph
{
    // Both front scans consume this ordered list immediately on the same thread.
    [ThreadStatic] private static int[]? _candidateScratch;

    internal static int[] FrontBuffer(int count)
    {
        if (_candidateScratch is null || _candidateScratch.Length < count)
            _candidateScratch = new int[count];
        return _candidateScratch;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct WholeFrontView
    {
        public ushort* Controllers;
        public bool* Water;
        public bool* Destroyed;
        public byte* Sides;
        public int Provinces, SideCount;
    }

    internal static bool TryWholeFront(ProvinceTopology map, ushort[] controllers, byte[] sides,
        HashSet<int> result)
    {
        // Computing lengths and sea routes for an uncached graph costs more than a scan.
        if (!NativeKernelsLoader.EnableWideMigrationDefault || !Table.TryGetValue(map, out var graph))
            return false;
        if (!graph.CanScanFront(map, controllers.Length)) return false;
        return graph.ScanFront(map, controllers, sides, result);
    }

    private bool CanScanFront(ProvinceTopology map, int available)
    {
        if (_graph.IsInvalid || _graph.IsClosed) return false;
        if (_adjacencyRevision != map.AdjacencyRevision) return false;
        if (_provinceCount != map.ProvinceCount + 1 || available < _provinceCount) return false;
        return map.WaterByProvince?.Length >= _provinceCount && map.DestroyedByProvince?.Length >= _provinceCount;
    }

    private unsafe bool ScanFront(ProvinceTopology map, ushort[] controllers, byte[] sides, HashSet<int> result)
    {
        if (!NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapWideMigration,
                "dof_graph_whole_front_v1", out var entry)) return false;
        var buffer = FrontBuffer(_provinceCount);
        int count;
        var scan = (delegate* unmanaged[Cdecl]<nint, WholeFrontView*, int*, int, int>)entry;
        fixed (ushort* input = controllers)
        fixed (byte* roles = sides)
        fixed (bool* water = map.WaterByProvince, destroyed = map.DestroyedByProvince)
        fixed (int* output = buffer)
        {
            var view = new WholeFrontView
            {
                Controllers = input, Water = water, Destroyed = destroyed, Sides = roles,
                Provinces = _provinceCount, SideCount = sides.Length
            };
            count = scan(_graph.DangerousGetHandle(), &view, output, buffer.Length);
            GC.KeepAlive(this);
        }
        if ((uint)count >= (uint)_provinceCount) return false;
        for (int i = 0; i < count; i++) result.Add(buffer[i]);
        return true;
    }
}
