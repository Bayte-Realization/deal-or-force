// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

public static partial class NativeDiplomacyKernels
{
    // Independent managed translation for ABI tests. In the actual game the existing
    // per-pair logic is the fallback, so an unavailable DLL skips all packing.
    public static bool ManagedAiPrecheckBatch(
        in AiDipPolicy policy,
        in AiDipActor actor,
        ReadOnlySpan<AiDipCountry> countries,
        ReadOnlySpan<AiDipPrecheckPair> pairs,
        Span<AiDipPrecheckOut> output)
    {
        var n = pairs.Length;
        if (output.Length < n) return false;
        if (actor.ActorId >= (uint)countries.Length) return false;
        if (n == 0) return true;

        var ramp = Clamp01((policy.Today - 365.0f) / 1095.0f);
        var hasRamp = ramp > 0.0f;
        var a = countries[(int)actor.ActorId];
        if (hasRamp && a.Tag == 0) return false;

        for (var i = 0; i < n; i++)
        {
            var oid = pairs[i].OtherId;
            if (oid >= (uint)countries.Length) return false;
            if (hasRamp && oid != actor.ActorId && countries[(int)oid].Tag == 0) return false;
        }

        var identityOn = (policy.Flags & AiDipPolIdentityOn) != 0;
        var imagesOn = (policy.Flags & AiDipPolImagesOn) != 0;
        var missionsEnabled = (policy.Flags & AiDipPolMissionsEnabled) != 0;
        var hasIdeology = policy.IdeologyWeight > 0.0f;
        var hasIdentityWeight = policy.IdentityWeight > 0.0f;
        var aGp = (a.Flags & AiDipCountryGreatPower) != 0;
        var aFaithAbs = Math.Abs(a.FaithCode);
        var every = policy.IntelAssessDays > 1 ? policy.IntelAssessDays : 1;

        uint decade = 0, century = 0, seedHash = 0;
        float blend = 0.0f;
        if (hasRamp)
        {
            var days = (uint)policy.Today;
            decade = days / 3650u;
            century = days / 36500u;
            var t = (days % 3650u) / 3650.0f;
            blend = t * t * (3.0f - 2.0f * t);
            seedHash = FnvMixU32(2166136261u, policy.Seed);
        }

        var reach = Clamp(actor.Sociability, 0.25f, 2.5f);
        var tradeTh = policy.TradeThreshold / reach;
        var pactTh = policy.PactThreshold / reach;
        var allianceTh = policy.AllianceThreshold / reach;
        if (policy.EraMode == 1)
        {
            tradeTh *= 0.88f;
            pactTh *= 0.90f;
        }
        else if (policy.EraMode == 2)
        {
            tradeTh *= 1.10f;
            pactTh *= 1.10f;
        }
        var canMissionActor = missionsEnabled && actor.PoliticalPoints >= 18.0f && actor.Treasury >= 0.2f;
        var canSpendSmall = actor.Treasury >= 0.1f;
        var farShare = Clamp01(policy.FearFarShare);

        for (var i = 0; i < n; i++)
        {
            ref readonly var p = ref pairs[i];
            var b = countries[(int)p.OtherId];
            var pf = p.PairFlags;
            var borders = (pf & AiDipPfBorders) != 0;
            var stampMatches = (pf & AiDipPfStampMatches) != 0;
            var allied = (pf & AiDipPfIsAllied) != 0;
            var wantAdditives = (pf & AiDipPfWantAdditives) != 0;

            var faith = identityOn && a.FaithCode > 0 && a.FaithCode == b.FaithCode;
            var canInspect = actor.ActorId == p.OtherId;
            var assessmentDue = !(canInspect || p.IntelNetwork >= policy.IntelInspect) &&
                (p.OtherAssessedDay < 0 || policy.Today < p.OtherAssessedDay || (policy.Today - p.OtherAssessedDay) >= every);

            var wouldWrite = !stampMatches;
            if (stampMatches)
            {
                if ((pf & AiDipPfTruceExpired) != 0 ||
                    StandingWouldWrite((pf & AiDipPfHeldBorder) != 0, p.HeldBorderScale, borders, 1.0f, 1, policy.StandingMultiMask) ||
                    StandingWouldWrite((pf & AiDipPfHeldAlliance) != 0, p.HeldAllianceScale, allied, 1.0f, 2, policy.StandingMultiMask) ||
                    StandingWouldWrite((pf & AiDipPfHeldFaith) != 0, p.HeldFaithScale, faith, 1.0f, 4, policy.StandingMultiMask) ||
                    assessmentDue)
                {
                    wouldWrite = true;
                }
            }

            bool hasComputed;
            float strength;
            float fear;
            if (assessmentDue)
            {
                hasComputed = true;
                strength = 0.0f;
                fear = 0.0f;
            }
            else
            {
                float estStrength;
                if (canInspect)
                {
                    estStrength = b.CachedStrength;
                }
                else
                {
                    var errScale = policy.IntelError * (1.0f - Clamp01(p.IntelNetwork));
                    var errRoll = IntelErrorRoll(policy.Seed, (int)actor.ActorId, (int)p.OtherId, policy.Year);
                    var mult = 1.0f + errScale * (2.0f * errRoll - 1.0f);
                    var baseStr = p.IntelNetwork >= policy.IntelInspect ? b.CachedStrength : p.OtherAssessedStrength;
                    estStrength = baseStr * mult;
                }
                strength = estStrength / actor.MyStrength;
                var rawFear = Clamp(strength - 1.0f, 0.0f, 2.0f);
                if (rawFear == 0.0f)
                {
                    fear = 0.0f;
                }
                else
                {
                    var fr = borders
                        ? 1.0f
                        : FearReachKm(a.LatRad, a.LonRad, a.CosLat, b.LatRad, b.LonRad, b.CosLat,
                            policy.WitnessNearKm, policy.WitnessRegionKm, farShare);
                    if (allied) fr *= 0.25f;
                    fear = rawFear * fr;
                }

                if (stampMatches && !wouldWrite)
                {
                    if (fear > 0.05f)
                    {
                        if (StandingWouldWrite((pf & AiDipPfHeldFear) != 0, p.HeldFearScale, true, fear, 8, policy.StandingMultiMask))
                            wouldWrite = true;
                    }
                    else if (strength >= 0.95f && (pf & AiDipPfHeldFear) != 0)
                    {
                        wouldWrite = true;
                    }
                    if (!wouldWrite && ((pf & AiDipPfAnyDecayExpiry) != 0 || (pf & AiDipPfSwayChanged) != 0))
                        wouldWrite = true;
                }
                hasComputed = true;
            }

            var needAdditives = (stampMatches && !wouldWrite) || wantAdditives;
            bool hasAdditives = false;
            float politics = 0.0f, identity = 0.0f, social = 0.0f, claims = 0.0f, geopolitics = 0.0f;
            if (needAdditives)
            {
                hasAdditives = true;
                var de = a.Econ - b.Econ;
                var da = a.Auth - b.Auth;
                var ideolDist = Clamp01(MathF.Sqrt(de * de + da * da) / 2.8284f);
                politics = hasIdeology ? (0.38f - ideolDist) * policy.IdeologyWeight : 0.0f;

                if (hasIdentityWeight)
                {
                    if (a.FaithCode != 0 && aFaithAbs == Math.Abs(b.FaithCode))
                        identity += policy.IdentityWeight;
                    if (a.CultureCode != 0 && a.CultureCode == b.CultureCode)
                        identity += policy.IdentityWeight * 0.5f;
                }

                social = imagesOn ? (p.EsteemAb + p.EsteemBa) * 0.5f * policy.SocialWeight : 0.0f;

                if (p.ClaimLeft != 0.0f || p.ClaimRight != 0.0f)
                {
                    var mx = MaxF32(p.ClaimLeft, p.ClaimRight);
                    var mn = MinF32(p.ClaimLeft, p.ClaimRight);
                    var intensity = Clamp01(mx + mn * 0.5f + p.ClaimBonus);
                    claims = -(22.0f + 13.0f * intensity);
                }

                if (hasRamp && !canInspect)
                {
                    var tMin = a.Tag < b.Tag ? a.Tag : b.Tag;
                    var tMax = a.Tag > b.Tag ? a.Tag : b.Tag;
                    var key = FnvMixTag(FnvMixTag(seedHash, tMin), tMax);
                    var now = GeoPhase(key, decade, 0xb10cu);
                    var next = GeoPhase(key, decade + 1u, 0xb10cu);
                    var slow = GeoPhase(key, century, 0xce47u);
                    var bias = Clamp((now + (next - now) * blend) * 0.68f + slow * 0.32f + policy.EraShift, -1.0f, 1.0f);
                    geopolitics = bias * 18.0f * ramp;
                    if (aGp && (b.Flags & AiDipCountryGreatPower) != 0)
                    {
                        var gpDist = ideolDist < 1.0f ? ideolDist : 1.0f;
                        geopolitics -= (8.0f + 10.0f * gpDist) * ramp;
                    }
                }

                if (stampMatches && !wouldWrite &&
                    (p.StampPolitics != politics || p.StampIdentity != identity ||
                     p.StampSocial != social || p.StampClaims != claims || p.StampGeopolitics != geopolitics))
                {
                    wouldWrite = true;
                }
            }

            var unchanged = stampMatches && !wouldWrite;
            var skipFriendly = false;
            if (unchanged && (pf & AiDipPfCheckFriendly) != 0)
            {
                var op = p.Opinion;
                var canWrite =
                    op >= 0.0f ||
                    ((pf & AiDipPfEmbargoByUs) != 0 && op >= policy.EmbargoReconcileOp) ||
                    ((pf & AiDipPfIsRival) != 0 && op >= 35.0f && (pf & AiDipPfLastActionCool) != 0 && canSpendSmall) ||
                    (canMissionActor && op < allianceTh && (pf & AiDipPfHasMission) == 0 &&
                     (p.TradeDep > 0.02f || borders || op >= 10.0f)) ||
                    op >= tradeTh || op >= pactTh ||
                    (!allied && op >= allianceTh) ||
                    allied || op >= policy.AidFriendshipThreshold ||
                    (op >= 15.0f && !allied) ||
                    (!missionsEnabled && (pf & AiDipPfIsNeutral) != 0 && op >= 35.0f &&
                     (pf & AiDipPfLastActionCool) != 0 && canSpendSmall);
                skipFriendly = !canWrite;
            }

            uint flagsOut = 0;
            if (unchanged) flagsOut |= AiDipOutUnchanged;
            if (faith) flagsOut |= AiDipOutFaith;
            if (assessmentDue) flagsOut |= AiDipOutAssessmentDue;
            if (skipFriendly) flagsOut |= AiDipOutSkipFriendly;
            if (hasComputed) flagsOut |= AiDipOutHasComputed;
            if (hasAdditives) flagsOut |= AiDipOutHasAdditives;

            output[i] = new AiDipPrecheckOut
            {
                OutFlags = flagsOut,
                Strength = strength,
                Fear = fear,
                Politics = politics,
                Identity = identity,
                Social = social,
                Claims = claims,
                Geopolitics = geopolitics,
            };
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint FnvMixByte(uint h, byte v) => unchecked((h ^ v) * 16777619u);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint FnvMixU32(uint h, uint v)
    {
        h = FnvMixByte(h, (byte)(v & 0xFFu));
        h = FnvMixByte(h, (byte)((v >> 8) & 0xFFu));
        h = FnvMixByte(h, (byte)((v >> 16) & 0xFFu));
        return FnvMixByte(h, (byte)((v >> 24) & 0xFFu));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint FnvMixTag(uint h, uint tag)
    {
        for (var shift = 24; shift >= 0; shift -= 8)
        {
            var b = (byte)((tag >> shift) & 0xFFu);
            if (b == 0) break;
            h = FnvMixByte(h, b);
        }
        return FnvMixByte(h, (byte)0x5a);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float GeoPhase(uint pairHash, uint epoch, uint salt)
    {
        unchecked
        {
            var v = FnvMixU32(FnvMixU32(pairHash, epoch), salt);
            v = (v ^ (v >> 16)) * 0x85EBCA6Bu;
            v = (v ^ (v >> 13)) * 0xC2B2AE35u;
            return (((v ^ (v >> 16)) & 0x00FFFFFFu) / 16777216.0f) * 2.0f - 1.0f;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float IntelErrorRoll(uint seed, int viewer, int target, int year)
    {
        unchecked
        {
            var hash = seed * 2654435761u ^ (uint)(viewer + 1) * 2246822519u ^ (uint)(target + 1) * 3266489917u ^ (uint)year * 668265263u;
            hash ^= hash >> 15; hash *= 2246822519u;
            hash ^= hash >> 13; hash *= 3266489917u;
            hash ^= hash >> 16;
            return (hash & 0x00FFFFFFu) / 16777216.0f;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float FearReachKm(
        float lat1, float lon1, float cos1,
        float lat2, float lon2, float cos2,
        float nearKm, float regionKm, float farShare)
    {
        var dLat = lat2 - lat1;
        var dLon = lon2 - lon1;
        var sLat = MathF.Sin(dLat / 2.0f);
        var sLon = MathF.Sin(dLon / 2.0f);
        var h = sLat * sLat + cos1 * cos2 * sLon * sLon;
        var sq = MathF.Sqrt(h);
        var clamped = float.IsNaN(sq) ? sq : (sq < 1.0f ? sq : 1.0f);
        var km = 2.0f * 6371.0f * MathF.Asin(clamped);
        if (!float.IsFinite(km)) return 1.0f;
        if (km <= nearKm) return 0.75f;
        if (km <= regionKm) return 0.4f;
        return farShare;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool StandingWouldWrite(bool hasHeld, float heldScale, bool present, float scale, int bit, int multiMask)
    {
        if (!present) return hasHeld;
        if (!hasHeld || heldScale != scale) return true;
        return (multiMask & bit) != 0;
    }
}
