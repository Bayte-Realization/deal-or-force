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
    // The full Windows image saved roughly 63 MiB at first launch. A packed
    // atlas needed slightly more resident memory on its first call, so that
    // layout and unmeasured platforms remain opt-in.
    internal static bool? Override { get; set; } =
        Environment.GetEnvironmentVariable("DOF_NATIVE_RIVER_SURFACE")?.ToLowerInvariant() switch
        {
            "1" or "true" => true,
            "0" or "false" => false,
            _ => null
        };

    internal static bool Enabled(bool packed) => Override ??
        (!packed && OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64);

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

        internal bool Supported(Request request) =>
            request.InBounds(Ax, Ay) && request.InBounds(Bx, By) &&
            MathF.Abs(Ax - Bx) <= request.Width * .5f + .001f && (Style & 255) != 0;
    }

    internal readonly record struct Request(int Width, int Height, bool Packed, nint Address, long Started)
    {
        internal int Cells => Width * Height;
        internal int Capacity => Packed ? Math.Min(MaxPackedBytes / 4, Cells - 1) : Cells;
        internal int StagingBytes => Packed ? checked(4 * Capacity) : 0;
        internal bool InBounds(float x, float y) =>
            x >= -.5f && x <= 1.5f * Width && y >= -.5f && y <= Height - .5f;

        internal bool HasSupportedShape()
        {
            if (Width is <= 0 or > 8192 || Height is <= 0 or > 8192) return false;
            if (Cells > 16 * 1024 * 1024) return false;
            return !Packed || (Math.Max(Width, Height) >= SheetWidth && Cells > SheetWidth);
        }
    }

    internal static bool TryBegin(int width, int height, bool packed, out Request request)
    {
        request = default;
        if (!Enabled(packed)) return Fallback(KernelFallbackReason.FlagDisabled);
        if (!NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapAbiV1Base, Export, out var address))
            return Fallback(KernelFallbackReason.NoCapability);
        request = new Request(width, height, packed, address, KernelTelemetry.Begin());
        return request.HasSupportedShape() || Fallback(KernelFallbackReason.InvalidArgs);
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

        internal readonly bool Fits(int capacity) =>
            WrittenPixels > 0 && WrittenPixels <= capacity && ScratchBytes <= 6 * 1024 * 1024;

        internal readonly bool TryShape(Request request, ReadOnlySpan<byte> pixels, out int height, out int header)
        {
            if (request.Packed) return ValidateSheet(request, pixels, WetTiles, out height, out header);
            height = request.Height;
            header = 0;
            return WrittenPixels == request.Cells && WetTiles == 0;
        }
    }

    private static bool WithinBudget(Request request, ReadOnlySpan<Segment> input)
    {
        if (input.Length is <= 0 or > MaxSegments) return false;
        // Decline unusual, very long mod strokes before allocating the full
        // destination. Bounds include the 7.9-texel reach and inclusive ends.
        long visits = 0;
        var references = 0;
        foreach (var segment in input)
        {
            if (!segment.Supported(request)) return false;
            var spanX = (int)MathF.Abs(segment.Bx - segment.Ax) + 19;
            var spanY = (int)MathF.Abs(segment.By - segment.Ay) + 19;
            visits += spanX * spanY;
            references += 1 + (spanY + TileSide - 2) / TileSide;
            if (visits > 256 * 1024 * 1024 || references > (request.Packed ? MaxSegments : 4 * MaxSegments))
                return false;
        }
        return true;
    }

    internal static unsafe bool TryRender(Request request, ReadOnlySpan<Segment> input, out CachedRiverAtlas result)
    {
        result = default;
        if (request.Address == 0 || !WithinBudget(request, input)) return Unsupported(request);
        var direct = request.Packed ? null : new byte[checked(4 * request.Capacity)];
        uint* staging = null;
        try
        {
            if (request.Packed) staging = (uint*)NativeMemory.AllocZeroed((nuint)request.StagingBytes);
            fixed (Segment* strokes = input)
            fixed (byte* full = direct)
            {
                var output = request.Packed ? staging : (uint*)full;
                var frame = new Frame
                {
                    Width = (uint)request.Width, Height = (uint)request.Height, Count = (uint)input.Length,
                    Packed = request.Packed ? 1u : 0u, CapacityPixels = (uint)request.Capacity,
                    Segments = strokes, Pixels = output
                };
                KernelTelemetry.EndPack(Kernel, request.Started);
                var run = KernelTelemetry.Begin();
                var rc = ((delegate* unmanaged[Cdecl]<Frame*, int>)request.Address)(&frame);
                if (rc != 0 || !frame.Fits(request.Capacity))
                    return Fallback(KernelFallbackReason.NativeError, request.Cells, run);
                var bytes = new ReadOnlySpan<byte>(output, (int)frame.WrittenPixels * 4);
                if (!frame.TryShape(request, bytes, out var height, out var headerRows))
                    return Fallback(KernelFallbackReason.NativeError, request.Cells, run);
                KernelTelemetry.RecordSuccess(Kernel, run, request.Cells);
                var apply = KernelTelemetry.Begin();
                result = request.Packed
                    ? new CachedRiverAtlas(bytes.ToArray(), SheetWidth, height, headerRows)
                    : new CachedRiverAtlas(direct, request.Width, request.Height, 0);
                Volatile.Write(ref _scratch, (int)frame.ScratchBytes);
                Volatile.Write(ref _stage, request.StagingBytes);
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
