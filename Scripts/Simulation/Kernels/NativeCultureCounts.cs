// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Count = DealOrForce.Simulation.PopulationFolding.CultureCount;

namespace DealOrForce.Simulation.Kernels;

internal static partial class NativeCultureCounts
{
    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_culture_counts_v1(
        int slots, int* offsets, int* lengths, int rows, ushort* ids, long* sizes,
        int capacity, Count* counts, ushort* order);

    // All buffers belong to the campaign and remain pinned for one synchronous call.
    // Rust validates every slot before clearing the first tally.
    internal static unsafe bool TryCount(
        ReadOnlySpan<int> offsets, ReadOnlySpan<int> lengths,
        ReadOnlySpan<ushort> ids, ReadOnlySpan<long> sizes,
        Span<Count> counts, Span<ushort> order, out int seen)
    {
        const KernelId kernel = KernelId.CultureCounts;
        seen = 0;
        if (offsets.IsEmpty || offsets.Length != lengths.Length || ids.IsEmpty ||
            ids.Length != sizes.Length || counts.Length is < 1 or > 65536 ||
            order.Length < counts.Length || sizeof(Count) != 24 || ids.Overlaps(order))
        {
            KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.InvalidArgs);
            return false;
        }
        if (!NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapCultureCounts))
        {
            KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.NoCapability);
            return false;
        }

        long start = KernelTelemetry.Begin();
        int result;
        fixed (int* first = offsets, length = lengths)
        fixed (ushort* cultures = ids, keys = order)
        fixed (long* people = sizes)
        fixed (Count* totals = counts)
            result = dof_culture_counts_v1(offsets.Length, first, length, ids.Length,
                cultures, people, counts.Length, totals, keys);
        if ((uint)result > (uint)counts.Length)
        {
            KernelTelemetry.RecordFallback(kernel, KernelFallbackReason.NativeError, start);
            return false;
        }
        seen = result;
        KernelTelemetry.RecordSuccess(kernel, start, ids.Length);
        return true;
    }
}
