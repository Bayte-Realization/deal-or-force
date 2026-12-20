// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

/// <summary>One synchronous raster pass. The result owns only managed arrays.
/// Never hold a native pointer across a frame, a save or a map switch.</summary>
internal static unsafe class NativeSeaGraph
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Edit { public int Pixel, Kind; }

    [StructLayout(LayoutKind.Sequential)]
    private struct View
    {
        public int* First;
        public int* Representative;
        public short* Passage;
        public int* Offset;
        public int* Adjacent;
        public int* Basin;
        public int* Sizes;
        public int Nodes, Links, Basins;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HarbourRequest
    {
        public int* Centres;
        public bool* Water;
        public int* Pixels;
        public int* Nodes;
        public uint Slots;
        public int Minimum;
    }

    internal readonly record struct Result(int[] Pixel, short[] Passage, int[] Offset,
        int[] Adjacent, int[] Basin, int[] Sizes, int[]? HarbourPixels, int[]? HarbourNodes);

#if DOF_KERNEL_TELEMETRY
    internal static int Builds { get; private set; }
    internal static int HarbourBuilds { get; private set; }
#endif

    internal static bool TryBuild(ushort[] raster, int width, int height, int top, int bottom,
        HashSet<int> closed, Dictionary<int, byte> opened, int[] first, ProvinceTopology map,
        int openSeaPieces, out Result graph)
    {
        graph = default;
        const KernelId kernel = KernelId.SeaGraphBuild;
        if (!NativeKernelsLoader.EnableSeaGraph) return false;
        if (!NativeKernelsLoader.TrySeaGraph(out var createPtr, out var releasePtr, out var portsPtr))
        {
            KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.NoCapability);
            return false;
        }
        if (width <= 0 || height <= 0 || (long)width * height != raster.Length ||
            top < 0 || bottom < top || bottom > height || first.Length != 360 * 180 + 1 ||
            (long)closed.Count + opened.Count > 1_048_576)
        {
            KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.InvalidArgs);
            return false;
        }

        long start = KernelTelemetry.Begin();
        var edits = new Edit[closed.Count + opened.Count];
        int written = 0;
        foreach (int pixel in closed) edits[written++] = new Edit { Pixel = pixel };
        foreach (var pair in opened) edits[written++] = new Edit { Pixel = pair.Key, Kind = pair.Value };

        var build = (delegate* unmanaged[Cdecl]<ushort*, uint, uint, uint, uint, Edit*, uint, View*, nint>)createPtr;
        var free = (delegate* unmanaged[Cdecl]<nint, void>)releasePtr;
        View view = default;
        nint handle = 0;
        var slots = map.ProvinceCount + 1;
        var withPorts = portsPtr != 0 && slots is > 0 and <= 65536 &&
            map.ProvinceCenterCell.Length >= slots && map.WaterByProvince.Length >= slots;
        int[]? ports = withPorts ? new int[slots] : null;
        int[]? nodes = withPorts ? new int[slots] : null;
        fixed (ushort* pixels = raster)
        fixed (Edit* changes = edits)
        {
            if (withPorts)
            {
                var buildPorts = (delegate* unmanaged[Cdecl]<ushort*, uint, uint, uint, uint, Edit*, uint, View*, HarbourRequest*, nint>)portsPtr;
                fixed (int* centres = map.ProvinceCenterCell, pp = ports, pn = nodes)
                fixed (bool* water = map.WaterByProvince)
                {
                    var request = new HarbourRequest
                    {
                        Centres = centres, Water = water, Pixels = pp, Nodes = pn,
                        Slots = (uint)slots, Minimum = openSeaPieces
                    };
                    handle = buildPorts(pixels, (uint)width, (uint)height, (uint)top,
                        (uint)bottom, changes, (uint)written, &view, &request);
                }
            }
            // A coastline-heavy mod can exhaust the contact budget while its
            // water graph still fits. Keep that graph and let C# scan the shore.
            if (handle == 0)
            {
                withPorts = false;
                ports = nodes = null;
                handle = build(pixels, (uint)width, (uint)height, (uint)top,
                    (uint)bottom, changes, (uint)written, &view);
            }
        }
        if (handle == 0)
        {
            KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.NativeError, start);
            return false;
        }

        try
        {
            if ((uint)view.Nodes > 1_048_576 || (uint)view.Nodes > (uint)raster.Length || (uint)view.Basins > (uint)view.Nodes ||
                (uint)view.Links > 8_388_608 || view.First == null || view.Offset == null ||
                view.First[first.Length - 1] != view.Nodes || view.Offset[view.Nodes] != view.Links ||
                (view.Nodes != 0 && (view.Representative == null || view.Passage == null || view.Basin == null)) ||
                (view.Links != 0 && view.Adjacent == null) || (view.Basins != 0 && view.Sizes == null))
            {
                KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.NativeError, start);
                return false;
            }

            graph = new Result(new ReadOnlySpan<int>(view.Representative, view.Nodes).ToArray(),
                new ReadOnlySpan<short>(view.Passage, view.Nodes).ToArray(),
                new ReadOnlySpan<int>(view.Offset, view.Nodes + 1).ToArray(),
                new ReadOnlySpan<int>(view.Adjacent, view.Links).ToArray(),
                new ReadOnlySpan<int>(view.Basin, view.Nodes).ToArray(),
                new ReadOnlySpan<int>(view.Sizes, view.Basins).ToArray(), ports, nodes);
            new ReadOnlySpan<int>(view.First, first.Length).CopyTo(first);
        }
        finally
        {
            free(handle);
        }
#if DOF_KERNEL_TELEMETRY
        Builds++;
        if (withPorts) HarbourBuilds++;
#endif
        KernelTelemetry.RecordSuccess(kernel, start, raster.Length);
        return true;
    }
}
