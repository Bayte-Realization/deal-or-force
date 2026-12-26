// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace DealOrForce.Simulation.Kernels;

// A single optional call per cold river surface. The desktop image is the final
// managed array. On a phone, a bounded native staging area avoids another large
// temporary array on the managed heap while the exact atlas height is unknown.
internal static class NativeRiverSurface
{
    private const KernelId Kernel = KernelId.RiverSurface;
    private const string Export = "dof_river_surface_v1";
    internal const int TileSide = 32;
    internal const int SheetWidth = 2048;
    internal const int MaxSegments = 256 * 1024;
    private const int MaxPackedBytes = 10 * 1024 * 1024;
    private static long _runs;
    private static int _scratch, _stage, _segments;
    internal static long Runs => Interlocked.Read(ref _runs);
    internal static int LastNativeScratchBytes => Volatile.Read(ref _scratch);
    internal static int LastStagingBytes => Volatile.Read(ref _stage);
    internal static int LastSegmentBytes => Volatile.Read(ref _segments);
    internal static bool Available => NativeKernelsLoader.TryOptionalExport(
        NativeKernelsLoader.CapAbiV1Base, Export, out _);
    internal static bool Enabled { get; set; } =
        Environment.GetEnvironmentVariable("DOF_NATIVE_RIVER_SURFACE")?.ToLowerInvariant() is "1" or "true";

    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct Segment
    {
        internal readonly float Ax, Ay, Bx, By;
        internal readonly uint Style;

        internal Segment(float ax, float ay, float bx, float by, byte importance, byte heading)
        {
            Ax = ax;
            Ay = ay;
            Bx = bx;
            By = by;
            Style = (uint)(importance | (heading << 8));
        }

        internal bool Supported(int width, int height) =>
            Ax >= -.5f && Ax <= 1.5f * width && Bx >= -.5f && Bx <= 1.5f * width &&
            Ay >= -.5f && Ay <= height - .5f && By >= -.5f && By <= height - .5f &&
            MathF.Abs(Ax - Bx) <= width * .5f + .001f && (Style & 255) != 0;
    }

    internal readonly record struct Request(int Width, int Height, bool Packed, nint Address, long Started)
    {
        internal int Cells => Width * Height;
    }

    internal static bool TryBegin(int width, int height, bool packed, out Request request)
    {
        request = default;
        if (!Enabled) return Fallback(KernelFallbackReason.FlagDisabled);
        if (!NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapAbiV1Base, Export, out var address))
            return Fallback(KernelFallbackReason.NoCapability);
        if (width is <= 0 or > 8192 || height is <= 0 or > 8192 || width * height > 16 * 1024 * 1024 ||
            packed && (Math.Max(width, height) < SheetWidth || width * height <= SheetWidth))
            return Fallback(KernelFallbackReason.InvalidArgs);
        request = new Request(width, height, packed, address, KernelTelemetry.Begin());
        return true;
    }

    internal static bool Unsupported(Request request) => Fallback(KernelFallbackReason.InvalidArgs, request.Cells);

    private static bool Fallback(KernelFallbackReason reason, int count = 0, long start = 0)
    {
        KernelTelemetry.RecordFallback(Kernel, reason, start, count);
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Frame
    {
        internal uint Width, Height, Count, Packed, CapacityPixels, WrittenPixels, WetTiles, ScratchBytes;
        internal Segment* Segments;
        internal uint* Pixels;
    }

    internal static unsafe bool TryRender(Request request, ReadOnlySpan<Segment> input, out CachedRiverAtlas result)
    {
        result = default;
        if (request.Address == 0 || input.Length is <= 0 or > MaxSegments) return Unsupported(request);
        // Decline unusual, very long mod strokes before allocating the full
        // destination. Bounds include the 7.9-texel reach and inclusive ends.
        long visits = 0;
        var references = 0;
        foreach (var segment in input)
        {
            if (!segment.Supported(request.Width, request.Height)) return Unsupported(request);
            var spanX = (int)MathF.Abs(segment.Bx - segment.Ax) + 19;
            var spanY = (int)MathF.Abs(segment.By - segment.Ay) + 19;
            visits += spanX * spanY;
            references += 1 + (spanY + TileSide - 2) / TileSide;
            if (visits > 256 * 1024 * 1024 || references > (request.Packed ? MaxSegments : 4 * MaxSegments))
                return Unsupported(request);
        }
        var capacity = request.Packed ? Math.Min(MaxPackedBytes / 4, request.Cells - 1) : request.Cells;
        var direct = request.Packed ? null : new byte[checked(4 * capacity)];
        var stagedBytes = request.Packed ? checked(4 * capacity) : 0;
        uint* staging = null;
        try
        {
            if (request.Packed) staging = (uint*)NativeMemory.AllocZeroed((nuint)stagedBytes);
            fixed (Segment* strokes = input)
            fixed (byte* full = direct)
            {
                var frame = new Frame
                {
                    Width = (uint)request.Width, Height = (uint)request.Height, Count = (uint)input.Length,
                    Packed = request.Packed ? 1u : 0u, CapacityPixels = (uint)capacity,
                    Segments = strokes, Pixels = request.Packed ? staging : (uint*)full
                };
                KernelTelemetry.EndPack(Kernel, request.Started);
                var run = KernelTelemetry.Begin();
                var rc = ((delegate* unmanaged[Cdecl]<Frame*, int>)request.Address)(&frame);
                if (rc != 0 || frame.WrittenPixels == 0 || frame.WrittenPixels > capacity ||
                    frame.ScratchBytes > 6 * 1024 * 1024)
                    return Fallback(KernelFallbackReason.NativeError, request.Cells, run);
                var bytes = new ReadOnlySpan<byte>(request.Packed ? staging : (uint*)full, (int)frame.WrittenPixels * 4);
                var headerRows = 0;
                var height = request.Height;
                if (request.Packed
                    ? !ValidateSheet(request, bytes, frame.WetTiles, out height, out headerRows)
                    : frame.WrittenPixels != request.Cells || frame.WetTiles != 0)
                    return Fallback(KernelFallbackReason.NativeError, request.Cells, run);
                KernelTelemetry.RecordSuccess(Kernel, run, request.Cells);
                var apply = KernelTelemetry.Begin();
                result = request.Packed
                    ? new CachedRiverAtlas(bytes.ToArray(), SheetWidth, height, headerRows)
                    : new CachedRiverAtlas(direct, request.Width, request.Height, 0);
                Volatile.Write(ref _scratch, (int)frame.ScratchBytes);
                Volatile.Write(ref _stage, stagedBytes);
                Volatile.Write(ref _segments, input.Length * sizeof(Segment));
                Interlocked.Increment(ref _runs);
                KernelTelemetry.EndApply(Kernel, apply);
                return true;
            }
        }
        finally { NativeMemory.Free(staging); }
    }

    private static bool ValidateSheet(Request request, ReadOnlySpan<byte> pixels, uint wetTiles,
        out int height, out int headerRows)
    {
        height = headerRows = 0;
        var tiles = ((request.Width + TileSide - 1) / TileSide) * ((request.Height + TileSide - 1) / TileSide);
        if (tiles > ushort.MaxValue || wetTiles > tiles) return false;
        headerRows = (tiles + SheetWidth - 1) / SheetWidth;
        const int columns = SheetWidth / TileSide;
        height = headerRows + ((int)wetTiles + columns - 1) / columns * TileSide;
        if (height > Math.Max(request.Width, request.Height) || pixels.Length != height * SheetWidth * 4) return false;

        var count = 0;
        for (var tile = 0; tile < tiles; tile++)
        {
            var offset = tile * 4;
            int ordinal = pixels[offset] | (pixels[offset + 1] << 8);
            if (ordinal != 0 && ordinal != ++count) return false;
        }
        return count == wetTiles;
    }
}
