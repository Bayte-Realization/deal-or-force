// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace DealOrForce.Simulation.Kernels;

internal static class NativeTerritoryLabels
{
    private const KernelId Kernel = KernelId.TerritoryLabels;
    private const string Export = "dof_territory_labels_v1";
    // Both the national grid and the denser quarter-size regional grid use
    // this routine. Larger custom maps have the managed overflow fallback.
    internal const int Limit = 8192;
    private static long _runs;
    internal static long Runs => Interlocked.Read(ref _runs);
    internal static bool Enabled { get; set; } =
        Environment.GetEnvironmentVariable("DOF_NATIVE_LABELS") switch
        {
            "1" => true,
            null => OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64,
            _ => false
        };
    internal static bool Available => NativeKernelsLoader.TryOptionalExport(
        NativeKernelsLoader.CapAbiV1Base, Export, out _);

    [StructLayout(LayoutKind.Sequential)]
    internal struct Anchor
    {
        internal int Nation, Cells;
        internal float X, Y, AxisX, AxisY, HalfSpan, Thickness;

        internal readonly bool IsValid(int pixels) =>
            Nation is > 0 and <= ushort.MaxValue && Cells > 0 && Cells <= pixels &&
            float.IsFinite(X) && float.IsFinite(Y) && float.IsFinite(AxisX) && float.IsFinite(AxisY) &&
            float.IsFinite(HalfSpan) && float.IsFinite(Thickness) && HalfSpan >= 3 && Thickness >= 2 &&
            AxisX * AxisX + AxisY * AxisY is > .9999f and < 1.0001f;
    }

    internal static unsafe int Build(ushort[] map, int width, int height, int scale, Span<Anchor> output)
    {
        if (!Enabled) return Declined(KernelFallbackReason.FlagDisabled, map.Length);
        if (width <= 0 || height <= 0 || (long)width * height != map.Length || map.Length > 1 << 26 ||
            scale is < 1 or > 64 || (long)map.Length * scale * scale > int.MaxValue ||
            output.Length is 0 or > ushort.MaxValue || sizeof(Anchor) != 32)
            return Declined(KernelFallbackReason.InvalidArgs, map.Length);
        if (!NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapAbiV1Base, Export, out var address))
            return Declined(KernelFallbackReason.NoCapability, map.Length);
        int count;
        var start = KernelTelemetry.Begin();
        fixed (ushort* input = map)
        fixed (Anchor* destination = output)
        {
            var call = (delegate* unmanaged[Cdecl]<ushort*, int, int, int, int, Anchor*, int, int>)address;
            count = call(input, map.Length, width, height, scale, destination, output.Length);
        }
        if ((uint)count > (uint)output.Length) return Declined(KernelFallbackReason.NativeError, map.Length, start);
        for (var i = 0; i < count; ++i)
            if (!output[i].IsValid(map.Length * scale * scale))
                return Declined(KernelFallbackReason.NativeError, map.Length, start);
        KernelTelemetry.RecordSuccess(Kernel, start, map.Length);
        Interlocked.Increment(ref _runs);
        return count;
    }

    private static int Declined(KernelFallbackReason reason, int count, long start = 0)
    {
        KernelTelemetry.RecordFallback(Kernel, reason, start, count);
        return -1;
    }
}
