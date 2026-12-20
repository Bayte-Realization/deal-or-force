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

    internal readonly record struct Result(int[] Pixel, short[] Passage, int[] Offset,
        int[] Adjacent, int[] Basin, int[] Sizes);

#if DOF_KERNEL_TELEMETRY
    internal static int Builds { get; private set; }
#endif

    internal static bool TryBuild(ushort[] raster, int width, int height, int top, int bottom,
        HashSet<int> closed, Dictionary<int, byte> opened, int[] first, out Result graph)
    {
        graph = default;
        const KernelId kernel = KernelId.SeaGraphBuild;
        if (!NativeKernelsLoader.EnableSeaGraph) return false;
        if (!NativeKernelsLoader.TrySeaGraph(out var createPtr, out var releasePtr))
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
        nint handle;
        fixed (ushort* pixels = raster)
        fixed (Edit* changes = edits)
            handle = build(pixels, (uint)width, (uint)height, (uint)top,
                (uint)bottom, changes, (uint)written, &view);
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
                new ReadOnlySpan<int>(view.Sizes, view.Basins).ToArray());
            new ReadOnlySpan<int>(view.First, first.Length).CopyTo(first);
        }
        finally
        {
            free(handle);
        }
#if DOF_KERNEL_TELEMETRY
        Builds++;
#endif
        KernelTelemetry.RecordSuccess(kernel, start, raster.Length);
        return true;
    }
}
