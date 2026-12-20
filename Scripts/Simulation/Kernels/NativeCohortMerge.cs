// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

internal static partial class NativeCohortMerge
{
    // Each worker borrows just its region. The fixed lookup tables in Rust
    // bound the cost of a call. Larger modded regions stay in C#.
    internal const int MaxRows = 256;

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_cohort_shift_v1(int rows,
        ushort* religion, ushort* profession, byte* classSector, float* rates,
        long* people, int* sources, long* added);

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_cohort_merge_v1(int rows,
        ushort* culture, ushort* religion, ushort* profession, byte* classSector,
        long* people, float* employment, float* wealth, float* living, float* radicalism);

    private static bool Enabled(KernelId id, int n)
    {
        if (!NativeKernelsLoader.EnableCohortMerge)
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.FlagDisabled, elements: n);
        else if (n is < 1 or > MaxRows)
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.ThresholdSkipped, elements: n);
        else if (!NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapCohortMerge))
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NoCapability, elements: n);
        else return true;
        return false;
    }

    // 0 = unchanged, otherwise one plus the number of appended cohorts.
    // A negative return leaves every column intact for the managed pass.
    internal static unsafe int Shift(ReadOnlySpan<ushort> religion, ReadOnlySpan<ushort> profession,
        ReadOnlySpan<byte> classSector, ReadOnlySpan<float> rates, Span<long> people,
        Span<int> sources, Span<long> added)
    {
        const KernelId id = KernelId.CohortShift;
        int n = people.Length;
        if (!Enabled(id, n)) return -1;
        if (religion.Length < n || profession.Length < n || classSector.Length < n ||
            rates.Length < n || sources.Length < n || added.Length < n)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs, elements: n);
            return -1;
        }
        long start = KernelTelemetry.Begin();
        int result;
        fixed (ushort* r = religion, p = profession)
        fixed (byte* c = classSector)
        fixed (float* f = rates)
        fixed (long* s = people, a = added)
        fixed (int* i = sources)
            result = dof_cohort_shift_v1(n, r, p, c, f, s, i, a);
        if (result < 0) KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs, start, n);
        else KernelTelemetry.RecordSuccess(id, start, n);
        return result;
    }

    internal static unsafe int Merge(ReadOnlySpan<ushort> culture, ReadOnlySpan<ushort> religion,
        ReadOnlySpan<ushort> profession, ReadOnlySpan<byte> classSector, Span<long> people,
        Span<float> employment, Span<float> wealth, Span<float> living, Span<float> radicalism)
    {
        const KernelId id = KernelId.CohortMerge;
        int n = people.Length;
        if (!Enabled(id, n)) return -1;
        if (culture.Length < n || religion.Length < n || profession.Length < n || classSector.Length < n ||
            employment.Length < n || wealth.Length < n || living.Length < n || radicalism.Length < n)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs, elements: n);
            return -1;
        }
        long start = KernelTelemetry.Begin();
        int result;
        fixed (ushort* c = culture, r = religion, p = profession)
        fixed (byte* k = classSector)
        fixed (long* s = people)
        fixed (float* e = employment, w = wealth, l = living, a = radicalism)
            result = dof_cohort_merge_v1(n, c, r, p, k, s, e, w, l, a);
        if (result < 0) KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs, start, n);
        else KernelTelemetry.RecordSuccess(id, start, n);
        return result;
    }
}
