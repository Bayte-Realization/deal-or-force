// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace DealOrForce.Simulation.Kernels;

/// <summary>
/// One optional call after PNG decoding, palette parsing and map overrides.
/// No native storage survives the call. A declined input goes back through
/// the managed loader so modders see the same pixel-specific diagnostics.
/// </summary>
internal static class NativeProvinceIndex
{
    private const KernelId Kernel = KernelId.ProvinceIndex;
    private const string Export = "dof_province_index_v1";
    private const int NeighborsPerProvince = 8;
    private static long _runs;
    private static int _scratch;
    internal static long Runs => Interlocked.Read(ref _runs);
    internal static int LastNativeScratchBytes => Volatile.Read(ref _scratch);
    internal static bool Available => NativeKernelsLoader.TryOptionalExport(
        NativeKernelsLoader.CapAbiV1Base, Export, out _);
    // Paired cold and warm runs on all three shipped maps covered Win64.
    // Other platforms stay opt-in pending native measurements there.
    internal static bool Enabled { get; set; } =
        Environment.GetEnvironmentVariable("DOF_NATIVE_PROVINCE_INDEX")?.ToLowerInvariant() switch
        {
            "1" or "true" => true,
            "0" or "false" => false,
            _ => OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64
        };

    internal readonly record struct Index(ushort[] Cells, ushort[] Regions, ushort[] Owners,
        int[] Centers, int[][] Neighbors);

    internal static bool TryBuild(ushort[] states, ushort[] control, int width, int height, byte[] rgb,
        IReadOnlyDictionary<int, int> definitions, int maxProvince, out Index result)
    {
        result = default;
        if (!Enabled) return Fallback(KernelFallbackReason.FlagDisabled, states.Length);
        if (!NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapAbiV1Base, Export, out var address))
            return Fallback(KernelFallbackReason.NoCapability, states.Length);
        // Keep custom key equality, sparse exotic palettes and invalid shapes
        // on the managed path. A file may map multiple RGBs to a single ID.
        if (width <= 0 || height <= 0 || (long)width * height != states.Length ||
            control.Length != states.Length || rgb.Length != states.Length * 3L ||
            maxProvince is <= 0 or > ushort.MaxValue || definitions.Count is <= 0 or > ushort.MaxValue ||
            definitions is not Dictionary<int, int> table || table.GetType() != typeof(Dictionary<int, int>) ||
            table.Comparer != EqualityComparer<int>.Default)
            return Fallback(KernelFallbackReason.InvalidArgs, states.Length);

        var pack = KernelTelemetry.Begin();
        var palette = new int[table.Count * 2];
        var i = 0;
        foreach (var (color, id) in table)
        {
            palette[i++] = color;
            palette[i++] = id;
        }
        var lakes = new byte[ushort.MaxValue + 1];
        if (LakeRegions.CreatedCount > 0)
            for (var state = 1; state < lakes.Length; state++)
                if (LakeRegions.IsLakeRegion(state)) lakes[state] = 1;

        var rows = maxProvince + 1;
        var cells = new ushort[states.Length];
        var regions = new ushort[rows];
        var owners = new ushort[rows];
        var centers = new int[rows];
        var offsets = new int[rows + 1];
        // An ordinary connected map needs about six directed edges per
        // province. Denser disconnected mod geometries can use BuildGraph.
        var adjacency = new ushort[NeighborsPerProvince * rows];
        KernelTelemetry.EndPack(Kernel, pack);
        var run = KernelTelemetry.Begin();
        var rc = Invoke(address, width, height, states, control, rgb, lakes, palette, cells, regions, owners,
            centers, offsets, adjacency, out var scratchBytes);
        if (rc != 0) return Fallback(KernelFallbackReason.NativeError, states.Length, run);
        KernelTelemetry.RecordSuccess(Kernel, run, states.Length);
        var apply = KernelTelemetry.Begin();
        var neighbors = new int[rows][];
        neighbors[0] = Array.Empty<int>();
        if (offsets[0] != 0 || offsets[1] != 0 || centers[0] != -1) return Fallback(KernelFallbackReason.NativeError, states.Length);
        for (int p = 1; p < rows; p++)
        {
            var first = offsets[p];
            var end = offsets[p + 1];
            if (first > end || (uint)end > (uint)adjacency.Length ||
                (uint)centers[p] >= (uint)cells.Length || cells[centers[p]] != p)
                return Fallback(KernelFallbackReason.NativeError, states.Length);
            var row = end == first ? Array.Empty<int>() : new int[end - first];
            var previous = 0;
            for (int at = first; at < end; at++)
            {
                var other = adjacency[at];
                if (other <= previous || other >= rows || other == p)
                    return Fallback(KernelFallbackReason.NativeError, states.Length);
                row[at - first] = previous = other;
            }
            neighbors[p] = row;
        }
        result = new(cells, regions, owners, centers, neighbors);
        Volatile.Write(ref _scratch, scratchBytes);
        Interlocked.Increment(ref _runs);
        KernelTelemetry.EndApply(Kernel, apply);
        return true;
    }

    private static bool Fallback(KernelFallbackReason reason, int count, long start = 0)
    {
        KernelTelemetry.RecordFallback(Kernel, reason, start, count);
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Frame
    {
        internal uint Width, Height, MaxProvince, PaletteCount, NeighborCapacity, ScratchBytes;
        internal ushort* States, Control;
        internal byte* Rgb, LakeStates;
        internal int* Palette;
        internal ushort* Cells, Regions, Owners;
        internal int* Centers, Offsets;
        internal ushort* Neighbors;
    }

    // Only the call boundary uses pointers. All outputs are distinct arrays,
    // input lengths are checked before pinning and the verified DLL is retained.
    private static unsafe int Invoke(nint address, int width, int height, ushort[] states, ushort[] control,
        byte[] rgb, byte[] lakes, int[] palette, ushort[] cells, ushort[] regions, ushort[] owners,
        int[] centers, int[] offsets, ushort[] adjacency, out int scratchBytes)
    {
        fixed (ushort* s = states, c = control, map = cells, r = regions, o = owners, n = adjacency)
        fixed (byte* pixels = rgb, l = lakes)
        fixed (int* colors = palette, center = centers, starts = offsets)
        {
            var frame = new Frame
            {
                Width = (uint)width, Height = (uint)height, MaxProvince = (uint)regions.Length - 1,
                PaletteCount = (uint)palette.Length / 2, NeighborCapacity = (uint)adjacency.Length,
                States = s, Control = c, Rgb = pixels, LakeStates = l, Palette = colors,
                Cells = map, Regions = r, Owners = o, Centers = center, Offsets = starts, Neighbors = n
            };
            var rc = ((delegate* unmanaged[Cdecl]<Frame*, int>)address)(&frame);
            scratchBytes = (int)frame.ScratchBytes;
            return rc;
        }
    }
}
