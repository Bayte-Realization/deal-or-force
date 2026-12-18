// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

/// <summary>Optional native step for the historical age model. The caller selects the model and owns its managed fallback.</summary>
internal static partial class HistoricalCohortKernels
{
    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_historical_cohorts_v1(
        uint count,
        float* population,
        long* reviewBirths,
        long* reviewDeaths,
        float* youngShare,
        float* oldShare,
        float maturationAnnual,
        float ageingAnnual,
        float mortalityOldWeight,
        float interval,
        float* outYoung,
        float* outOld,
        float* outWorking);

    // Older ABI v1 libraries have CapEconomyDemo but no historical export.
    // Probe once, only after the loader has accepted a library. A disabled
    // setting or simulated failure must never permanently cache a false probe.
    private static class Export
    {
        internal static readonly bool Available;

        static Export()
        {
            try
            {
                unsafe
                {
                    Available = dof_historical_cohorts_v1(0, null, null, null, null, null,
                        0f, 0f, 0f, 0f, null, null, null) == 0;
                }
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException)
            {
                Available = false;
            }
        }
    }

    internal static bool IsAvailable =>
        NativeKernelsLoader.EnableEconomyDemoDefault &&
        NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapEconomyDemo) &&
        Export.Available;

    /// <summary>Uses disjoint buffers. False leaves the caller responsible for the complete batch.</summary>
    internal static unsafe bool TryStepCohortsBatch(
        ReadOnlySpan<float> population,
        ReadOnlySpan<long> reviewBirths,
        ReadOnlySpan<long> reviewDeaths,
        ReadOnlySpan<float> youngShare,
        ReadOnlySpan<float> oldShare,
        float maturationAnnual,
        float ageingAnnual,
        float mortalityOldWeight,
        float interval,
        Span<float> outYoung,
        Span<float> outOld,
        Span<float> outWorking)
    {
        int n = population.Length;
        if (reviewBirths.Length < n || reviewDeaths.Length < n ||
            youngShare.Length < n || oldShare.Length < n ||
            outYoung.Length < n || outOld.Length < n || outWorking.Length < n)
            return false;
        if (n == 0) return true;
        if (!IsAvailable) return false;

        fixed (float* pPop = population)
        fixed (long* pBirths = reviewBirths)
        fixed (long* pDeaths = reviewDeaths)
        fixed (float* pYoung = youngShare)
        fixed (float* pOld = oldShare)
        fixed (float* pOutY = outYoung)
        fixed (float* pOutO = outOld)
        fixed (float* pOutW = outWorking)
        {
            return dof_historical_cohorts_v1(
                (uint)n, pPop, pBirths, pDeaths, pYoung, pOld,
                maturationAnnual, ageingAnnual, mortalityOldWeight, interval,
                pOutY, pOutO, pOutW) == 0;
        }
    }
}
