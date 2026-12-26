// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

public static partial class NativeDiplomacyKernels
{
    // Both diplomacy tables use lexicographic uppercase ASCII tags.
    // A zero marks tags which must use the managed comparison.
    internal static uint PackAsciiTag(string? tagText)
    {
        if (tagText is not { Length: >= 1 and <= 4 }) return 0u;
        uint tag = 0u;
        for (var i = 0; i < tagText.Length; i++)
        {
            int c = tagText[i];
            if (c is <= 0 or > 127) return 0u;
            if (c is >= 'a' and <= 'z') c -= 32;
            tag |= (uint)c << (24 - i * 8);
        }
        return tag;
    }

    public const uint AiDipPolIdentityOn = 1u << 0;
    public const uint AiDipPolImagesOn = 1u << 1;
    public const uint AiDipPolMissionsEnabled = 1u << 2;

    public const uint AiDipCountryGreatPower = 1u << 0;

    public const uint AiDipPfBorders = 1u << 0;
    public const uint AiDipPfHasRelation = 1u << 1;
    public const uint AiDipPfAwake = 1u << 2;
    public const uint AiDipPfStampMatches = 1u << 3;
    public const uint AiDipPfIsAllied = 1u << 4;
    public const uint AiDipPfTruceExpired = 1u << 5;
    public const uint AiDipPfHeldBorder = 1u << 6;
    public const uint AiDipPfHeldAlliance = 1u << 7;
    public const uint AiDipPfHeldFaith = 1u << 8;
    public const uint AiDipPfHeldFear = 1u << 9;
    public const uint AiDipPfAnyDecayExpiry = 1u << 10;
    public const uint AiDipPfSwayChanged = 1u << 11;
    public const uint AiDipPfEmbargoByUs = 1u << 12;
    public const uint AiDipPfIsRival = 1u << 13;
    public const uint AiDipPfIsNeutral = 1u << 14;
    public const uint AiDipPfHasMission = 1u << 15;
    public const uint AiDipPfLastActionCool = 1u << 16;
    public const uint AiDipPfHasClaimOrHome = 1u << 17;
    public const uint AiDipPfCheckFriendly = 1u << 18;
    public const uint AiDipPfWantAdditives = 1u << 19;

    public const uint AiDipOutUnchanged = 1u << 0;
    public const uint AiDipOutFaith = 1u << 1;
    public const uint AiDipOutAssessmentDue = 1u << 2;
    public const uint AiDipOutSkipFriendly = 1u << 3;
    public const uint AiDipOutHasComputed = 1u << 4;
    public const uint AiDipOutHasAdditives = 1u << 5;

    [StructLayout(LayoutKind.Sequential)]
    public struct AiDipPolicy
    {
        public uint Seed;
        public int Today;
        public int Year;
        public int EraMode;
        public int StandingMultiMask;
        public uint Flags;
        public float EraShift;
        public float IdeologyWeight;
        public float IdentityWeight;
        public float SocialWeight;
        public float IntelError;
        public float IntelInspect;
        public int IntelAssessDays;
        public float WitnessNearKm;
        public float WitnessRegionKm;
        public float FearFarShare;
        public float TradeThreshold;
        public float PactThreshold;
        public float AllianceThreshold;
        public float FriendshipThreshold;
        public float EmbargoReconcileOp;
        public float AidFriendshipThreshold;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AiDipActor
    {
        public uint ActorId;
        public float MyStrength;
        public float Sociability;
        public float Treasury;
        public float PoliticalPoints;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AiDipCountry
    {
        public uint Tag;
        public int FaithCode;
        public int CultureCode;
        public uint Flags;
        public float Econ;
        public float Auth;
        public float LatRad;
        public float LonRad;
        public float CosLat;
        public float CachedStrength;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AiDipPrecheckPair
    {
        public uint OtherId;
        public uint PairFlags;
        public int OtherAssessedDay;
        public float OtherAssessedStrength;
        public float IntelNetwork;
        public float Opinion;
        public float TradeDep;
        public float HeldBorderScale;
        public float HeldAllianceScale;
        public float HeldFaithScale;
        public float HeldFearScale;
        public float EsteemAb;
        public float EsteemBa;
        public float ClaimLeft;
        public float ClaimRight;
        public float ClaimBonus;
        public float StampPolitics;
        public float StampIdentity;
        public float StampSocial;
        public float StampClaims;
        public float StampGeopolitics;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AiDipPrecheckOut
    {
        public uint OutFlags;
        public float Strength;
        public float Fear;
        public float Politics;
        public float Identity;
        public float Social;
        public float Claims;
        public float Geopolitics;
    }

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_dip_ai_precheck_batch_v1(
        AiDipPolicy* policy,
        AiDipActor* actor,
        AiDipCountry* countries,
        uint countrySlots,
        AiDipPrecheckPair* pairs,
        uint pairCount,
        AiDipPrecheckOut* outBuf);

    public static unsafe bool TryNativeAiPrecheckBatch(
        in AiDipPolicy policy,
        in AiDipActor actor,
        ReadOnlySpan<AiDipCountry> countries,
        ReadOnlySpan<AiDipPrecheckPair> pairs,
        Span<AiDipPrecheckOut> output)
    {
        var n = pairs.Length;
        if (countries.Length is < 1 or > 1_048_576 || output.Length < n)
        {
            KernelTelemetry.RecordFallback(KernelId.DipAiPrecheck, KernelFallbackReason.InvalidArgs, 0, n);
            return false;
        }
        if (n == 0)
        {
            KernelTelemetry.RecordSuccess(KernelId.DipAiPrecheck, 0, 0);
            return true;
        }
        if (!NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapAiDiplomacyPrecheck))
        {
            KernelTelemetry.RecordFallback(KernelId.DipAiPrecheck, KernelFallbackReason.NoCapability, 0, n);
            return false;
        }

        var pol = policy;
        var act = actor;
        var t0 = KernelTelemetry.Begin();
        fixed (AiDipCountry* pCountries = countries)
        fixed (AiDipPrecheckPair* pPairs = pairs)
        fixed (AiDipPrecheckOut* pOut = output)
        {
            var rc = dof_dip_ai_precheck_batch_v1(
                &pol, &act, pCountries, (uint)countries.Length, pPairs, (uint)n, pOut);
            if (rc == 0)
            {
                KernelTelemetry.RecordSuccess(KernelId.DipAiPrecheck, t0, n);
                return true;
            }
            KernelTelemetry.RecordFallback(KernelId.DipAiPrecheck, KernelFallbackReason.NativeError, t0, n);
            return false;
        }
    }
}
