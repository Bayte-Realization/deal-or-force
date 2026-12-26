// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

public static partial class NativeKernelsLoader
{
    internal static bool EnableEscalationReview { get; set; } = ReadEnvFlag("DOF_NATIVE_ESCALATION_REVIEW", true);
    internal static bool EnableEscalationOrder { get; set; } = ReadEnvFlag("DOF_NATIVE_ESCALATION_ORDER", true);

    internal static bool TryEscalationReview(out nint address)
    {
        address = 0;
        return EnableDiplomacyDefault && EnableEscalationReview &&
            TryOptionalExport(CapDiplomacy, "dof_escalation_review_v1", out address);
    }
}

internal static class NativeEscalationReview
{
    internal static unsafe bool TryOrder(Span<long> keys, out int unique)
    {
        unique = keys.Length;
        if (unique is < 256 or > 4194304 || !NativeKernelsLoader.EnableEscalationOrder ||
            !NativeKernelsLoader.EnableEscalationReview || !NativeKernelsLoader.EnableDiplomacyDefault ||
            !NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapDiplomacy,
                "dof_escalation_order_v1", out var address)) return false;
        var call = (delegate* unmanaged[Cdecl]<long*, int, int>)address;
        var started = KernelTelemetry.Begin();
        int kept;
        fixed (long* data = keys) kept = call(data, keys.Length);
        if (kept <= 0 || kept > keys.Length)
        {
            KernelTelemetry.RecordFallback(KernelId.EscalationReview, KernelFallbackReason.NativeError, started, keys.Length);
            return false;
        }
        KernelTelemetry.RecordSuccess(KernelId.EscalationReview, started, keys.Length);
        unique = kept;
        return true;
    }

    [Flags]
    internal enum Facts : uint
    {
        War = 1, Border = 2, Rival = 4, Ally = 8, Pact = 16, Trade = 32, Guarantee = 64,
        Subject = 128, Talks = 256, Truce = 512, Refusal = 1024, Claim = 2048,
        Quarrel = 4096, Defer = 8192
    }

    [Flags]
    internal enum Actions : uint { ByA = 1, BorderWar = 2 }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rules
    {
        internal int Day, Days, Seed, Cooldown, BorderAfter;
        internal float Global, GrievanceFade, BaselineFade, Rise, Fall;
        internal float Friction, Crisis, Clashes, Hysteresis;
        internal float Hostility, Grievance, Lost, Rivalry, Proxy, Ideology;
        internal float Border, Distant, Alliance, Pact, Trade;
        internal float Talks, RivalryThreshold, Incident, Era, BorderChance, Losses, Support;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Pair
    {
        internal int A, B;
        internal Facts Flags;
        internal int Stage, StageDay;
        internal int RefusalDay, ClaimDay, RivalDay, BorderDay;
        internal float Tension, Baseline, Anchor, Structural, Opinion, GrievanceA, GrievanceB;
        internal float Lost, Proxy, Alignment, EconomyA, AuthorityA, EconomyB, AuthorityB;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Incident
    {
        internal float Weight;
        internal int Stage, MaxStage;
        internal uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Path
    {
        internal float Tension, Losses, Support;
        internal TensionStage Stage;
        internal int Ordinary, Naval;
        internal Actions Actions;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Outcome
    {
        internal float GrievanceA, GrievanceB, Baseline, Anchor;
        internal int Cause, CheckDeterrence;
        internal Path Normal, Deterred;
    }

    internal static unsafe bool TryRun(nint address, Rules rules, ReadOnlySpan<Pair> pairs,
        ReadOnlySpan<Incident> incidents, Span<Outcome> outcomes)
    {
        if (address == 0 || pairs.IsEmpty || outcomes.Length < pairs.Length) return false;
        var call = (delegate* unmanaged[Cdecl]<Rules*, Pair*, int, Incident*, int, Outcome*, int>)address;
        fixed (Pair* input = pairs)
        fixed (Incident* catalogue = incidents)
        fixed (Outcome* output = outcomes)
            return call(&rules, input, pairs.Length, catalogue, incidents.Length, output) == pairs.Length;
    }
}
