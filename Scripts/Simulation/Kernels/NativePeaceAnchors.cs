// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

/// <summary>One live map survey per settlement. The returned scratch is valid until
/// the next survey on this thread. No ownership or control result survives a call.</summary>
internal static partial class NativePeaceAnchors
{
    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_peace_anchors_v1(
        uint slots, ushort winner, float threshold, ushort* regions, ushort* owners,
        ushort* control, float* occupation, int* coastal, uint coastCount,
        int* held, uint regionSlots, ushort* secured, int* shores, uint* shoreCount);

    internal sealed class Survey
    {
        internal int[] Held = Array.Empty<int>();
        internal ushort[] Secured = Array.Empty<ushort>();
        internal int[] Shores = Array.Empty<int>();
        internal int SecuredCount;
        internal int ShoreCount;
    }

    [ThreadStatic] private static Survey? _scratch;

    internal static unsafe Survey? Collect(ProvinceTopology map, int winner, ushort[] control,
        float[] occupation, float threshold, ReadOnlySpan<int> coastal, int regionSlots)
    {
        const KernelId id = KernelId.PeaceAnchors;
        if (!NativeKernelsLoader.EnablePeaceAnchors) return null;
        if (!NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapPeaceAnchors))
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NoCapability);
            return null;
        }
        long pack = KernelTelemetry.Begin();
        int slots = map.ProvinceToState.Length;
        if (slots is < 2 or > 1_000_000 || winner is <= 0 or > ushort.MaxValue ||
            map.ProvinceToNation.Length < slots || control.Length < slots || occupation.Length < slots ||
            coastal.IsEmpty || coastal.Length >= slots || regionSlots is <= 0 or > 65_536)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs);
            return null;
        }

        var survey = _scratch ??= new Survey();
        if (survey.Held.Length != regionSlots) survey.Held = new int[regionSlots];
        if (survey.Secured.Length < coastal.Length)
        {
            survey.Secured = new ushort[coastal.Length];
            survey.Shores = new int[coastal.Length];
        }
        KernelTelemetry.EndPack(id, pack);
        long start = KernelTelemetry.Begin();
        int securedCount;
        uint shoreCount = 0;
        fixed (ushort* states = map.ProvinceToState, owners = map.ProvinceToNation,
                       controls = control, secured = survey.Secured)
        fixed (float* occupations = occupation)
        fixed (int* coasts = coastal, held = survey.Held, shores = survey.Shores)
            securedCount = dof_peace_anchors_v1((uint)slots, (ushort)winner, threshold, states, owners,
                controls, occupations, coasts, (uint)coastal.Length, held, (uint)regionSlots, secured, shores, &shoreCount);
        if ((uint)securedCount > (uint)coastal.Length || shoreCount > (uint)coastal.Length)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NativeError, start);
            return null;
        }
        KernelTelemetry.RecordSuccess(id, start, slots - 1);
        survey.SecuredCount = securedCount;
        survey.ShoreCount = (int)shoreCount;
        return survey;
    }
}
