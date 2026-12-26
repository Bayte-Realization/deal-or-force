using System;
using System.Collections.Generic;
using System.Linq;
using Native = DealOrForce.Simulation.Kernels.NativeDiplomacyKernels;

namespace DealOrForce.Simulation;

public static partial class AiStatecraft
{
    /// <summary>
    /// Immutable to parallel workers. Sequential offers can invalidate this table,
    /// so their changed pairs take the single-pair path
    /// when a country or the world mutates during serial commit.
    /// </summary>
    internal sealed class AiDiplomacyScanTable
    {
        internal Native.AiDipPolicy Policy;
        internal Native.AiDipCountry[] Countries = Array.Empty<Native.AiDipCountry>();
        internal bool[] Populated = Array.Empty<bool>();
        internal int Slots;
        internal bool ImagesOn;
        internal bool IdentityOn;
        internal bool IntelligenceOn;
        internal float Ramp;
        internal int StandingMultiMask;
        internal HashSet<int> GreatPowers;
        internal readonly Dictionary<string, int> FaithCodes = new(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, int> CultureCodes = new(StringComparer.OrdinalIgnoreCase);
        internal int BuiltDay = int.MinValue;
        internal int BuiltOwnershipRev = int.MinValue;
        internal int BuiltWarRev = int.MinValue;
        internal int BuiltNationsCount = -1;
        internal int BuiltStrategicRev = int.MinValue;
        internal int BuiltAllianceRev = int.MinValue;
        internal int BuiltProtectorRev = int.MinValue;

        internal bool IsFresh(Campaign campaign, bool identityOn, bool intelligenceOn, int standingMultiMask) =>
            Slots > 0 &&
            BuiltDay == campaign.ElapsedDays &&
            BuiltOwnershipRev == campaign.OwnershipRevision &&
            BuiltWarRev == campaign.WarRevision &&
            BuiltNationsCount == campaign.Nations.Count &&
            BuiltStrategicRev == campaign.StrategicRevision &&
            BuiltAllianceRev == DiplomaticRelation.AllianceStanceVersion &&
            BuiltProtectorRev == DiplomaticRelation.ProtectorMutationVersion &&
            IdentityOn == identityOn &&
            IntelligenceOn == intelligenceOn &&
            StandingMultiMask == standingMultiMask;

        internal bool Prepare(Campaign campaign, bool identityOn, bool intelligenceOn, int standingMultiMask)
        {
            var nations = campaign.Nations;
            var active = campaign.ActiveNations;
            var maxId = nations.Count;
            for (var i = 0; i < active.Count; i++)
            {
                var id = active[i].Id;
                if (id >= maxId) maxId = id + 1;
            }
            if (maxId is < 1 or > 1_048_576)
            {
                Slots = 0;
                return false;
            }
            if (Countries.Length < maxId)
            {
                var cap = Math.Max(maxId, 256);
                Countries = new Native.AiDipCountry[cap];
                Populated = new bool[cap];
            }
            else
            {
                Array.Clear(Populated, 0, maxId);
            }
            Slots = maxId;
            FaithCodes.Clear();
            CultureCodes.Clear();

            var defines = campaign.Defines;
            var today = campaign.ElapsedDays;
            ImagesOn = SocialMemory.ImagesEnabled(campaign);
            IdentityOn = identityOn;
            IntelligenceOn = intelligenceOn;
            StandingMultiMask = standingMultiMask >= 0 ? standingMultiMask : ComputeStandingMultiMask();
            Ramp = M.Clamp01((today - 365f) / 1095f);
            var regime = GeopoliticalCycle.CurrentEraRegime(campaign);
            var eraMode = GeopoliticalCycle.IsDetenteEra(campaign) ? 1 : (GeopoliticalCycle.IsFrictionEra(campaign) ? 2 : 0);
            var eraShift = GeopoliticalCycle.RealignmentShift(regime);
            GreatPowers = AllianceSystem.GreatPowers(campaign);

            uint polFlags = 0u;
            if (identityOn) polFlags |= Native.AiDipPolIdentityOn;
            if (ImagesOn) polFlags |= Native.AiDipPolImagesOn;
            if (defines.DiplomaticMissionsEnabled) polFlags |= Native.AiDipPolMissionsEnabled;

            Policy = new Native.AiDipPolicy
            {
                Seed = unchecked((uint)campaign.Seed),
                Today = today,
                Year = today / 365,
                EraMode = eraMode,
                StandingMultiMask = StandingMultiMask,
                Flags = polFlags,
                EraShift = eraShift,
                IdeologyWeight = defines.IdeologyOpinionWeight,
                IdentityWeight = defines.IdentityOpinionWeight,
                SocialWeight = defines.SocialOpinionWeight,
                IntelError = defines.IntelEstimateError,
                IntelInspect = defines.IntelInspectStrength,
                IntelAssessDays = Math.Max(1, defines.IntelAssessmentDays),
                WitnessNearKm = defines.WitnessNearKm,
                WitnessRegionKm = defines.WitnessRegionKm,
                FearFarShare = M.Clamp01(defines.FearOfStrengthFarShare),
                TradeThreshold = defines.AiTradeThreshold,
                PactThreshold = defines.AiPactThreshold,
                AllianceThreshold = defines.AiAllianceThreshold,
                FriendshipThreshold = defines.AiFriendshipThreshold,
                EmbargoReconcileOp = defines.AiEmbargoReconcileOpinion,
                AidFriendshipThreshold = defines.AiAidFriendshipThreshold,
            };

            for (var i = 0; i < active.Count; i++)
                PopulateCountry(campaign, active[i]);

            BuiltDay = today;
            BuiltOwnershipRev = campaign.OwnershipRevision;
            BuiltWarRev = campaign.WarRevision;
            BuiltNationsCount = nations.Count;
            BuiltStrategicRev = campaign.StrategicRevision;
            BuiltAllianceRev = DiplomaticRelation.AllianceStanceVersion;
            BuiltProtectorRev = DiplomaticRelation.ProtectorMutationVersion;
            return true;
        }

        internal void PopulateCountry(Campaign campaign, Nation n)
        {
            if (n is null) return;
            var id = n.Id;
            if ((uint)id >= (uint)Slots) return;
            const float DegToRad = MathF.PI / 180f;
            var ideol = PoliticsCore.IdeologyOf(n);
            var latRad = n.CapitalLatitude * DegToRad;
            var lonRad = n.CapitalLongitude * DegToRad;
            Countries[id] = new Native.AiDipCountry
            {
                Tag = PackAsciiTag(n.Tag),
                FaithCode = EncodeFaith(n.DeclaredReligion),
                CultureCode = EncodeCulture(n.DeclaredCulture),
                Flags = GreatPowers is not null && GreatPowers.Contains(id)
                    ? Native.AiDipCountryGreatPower : 0u,
                Econ = ideol.Economic,
                Auth = ideol.Authority,
                LatRad = latRad,
                LonRad = lonRad,
                CosLat = MathF.Cos(latRad),
                CachedStrength = CachedStrength(campaign, n),
            };
            Populated[id] = true;
        }

        private int EncodeFaith(string religion)
        {
            if (string.IsNullOrEmpty(religion)) return 0;
            var canon = StateIdentity.CanonicalFaith(religion);
            var key = string.IsNullOrEmpty(canon) ? religion : canon;
            ref var code = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(FaithCodes, key, out var found);
            if (!found) code = FaithCodes.Count;
            return (string.IsNullOrWhiteSpace(religion) || StateIdentity.IsSecular(religion)) ? -code : code;
        }

        private int EncodeCulture(string culture)
        {
            if (string.IsNullOrEmpty(culture)) return 0;
            ref var code = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(CultureCodes, culture, out var found);
            if (!found) code = CultureCodes.Count;
            return code;
        }

        private static uint PackAsciiTag(string tagText)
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
    }

    private sealed class CirclePrecheckScratch
    {
        public Native.AiDipPrecheckPair[] Pairs = new Native.AiDipPrecheckPair[128];
        public Native.AiDipPrecheckOut[] Outputs = new Native.AiDipPrecheckOut[128];
        public int[] OrigIndices = new int[128];

        public void EnsureCapacity(int needed)
        {
            if (needed <= Pairs.Length) return;
            var cap = Pairs.Length * 2;
            if (cap < needed) cap = needed;
            Pairs = new Native.AiDipPrecheckPair[cap];
            Outputs = new Native.AiDipPrecheckOut[cap];
            OrigIndices = new int[cap];
        }
    }

    [ThreadStatic]
    private static CirclePrecheckScratch _circlePrecheckScratch;

    internal static AiDiplomacyScanTable EnsureDipScanTable(Campaign campaign, bool identityOn, bool intelligenceOn,
        int standingMultiMask, bool forceRebuild = false)
    {
        if (!Kernels.NativeKernelsLoader.EnableAiPrecheck ||
            !Kernels.NativeKernelsLoader.HasCapability(Kernels.NativeKernelsLoader.CapAiDiplomacyPrecheck))
            return null;
        var tables = TablesOf(campaign);
        var scan = tables.DipScanTable ??= new AiDiplomacyScanTable();
        if (forceRebuild || !scan.IsFresh(campaign, identityOn, intelligenceOn, standingMultiMask))
        {
            if (!scan.Prepare(campaign, identityOn, intelligenceOn, standingMultiMask))
                return null;
        }
        return scan;
    }

    /// <summary>
    /// Batched weekly precheck + additive pair scoring for an actor's diplomacy circle.
    /// Packs only due non-AtWar pairs once against the hoisted per-scan country table and
    /// evaluates them via a single native/fallback batch call.
    /// </summary>
    internal static void PrecheckWeeklyCircleBatch(
        Campaign campaign,
        WeeklyScanMemory memory,
        AiDiplomacyScanTable scan,
        Nation nation,
        List<Nation> circle,
        IReadOnlyCollection<int> neighbours,
        float myStrength,
        bool identityOn,
        bool intelligenceOn,
        int standingMultiMask,
        DiplomaticLodSnapshot lod,
        int workerCadenceWeeks,
        Span<WeeklyPairPrecheck> dest)
    {
        var circleCount = circle.Count;
        if (circleCount == 0) return;

        var borderSet = neighbours as HashSet<int>;
        var actorId = nation.Id;
        var canBatchActor = scan is not null &&
            (uint)actorId < (uint)scan.Slots &&
            scan.Populated[actorId] &&
            (scan.Ramp <= 0f || scan.Countries[actorId].Tag != 0u);

        if (!canBatchActor)
        {
            for (var ci = 0; ci < circleCount; ci++)
            {
                var partner = circle[ci];
                if (partner is null || partner.Id == actorId)
                {
                    dest[ci] = new WeeklyPairPrecheck { Unchanged = true };
                    continue;
                }
                var borders = borderSet is not null ? borderSet.Contains(partner.MapIndex) : neighbours.Contains(partner.MapIndex);
                dest[ci] = PrecheckWeeklyPair(campaign, memory, nation, partner, borders, myStrength,
                    identityOn, intelligenceOn, standingMultiMask, lod, workerCadenceWeeks);
            }
            return;
        }

        var scratch = _circlePrecheckScratch ??= new CirclePrecheckScratch();
        scratch.EnsureCapacity(circleCount);
        var pairsBuf = scratch.Pairs;
        var outBuf = scratch.Outputs;
        var origBuf = scratch.OrigIndices;
        var batchCount = 0;

        var today = campaign.ElapsedDays;
        var friendshipThreshold = campaign.Defines.AiFriendshipThreshold;
        var respectCalm = lod is not null || TablesOf(campaign).InStatecraftTick;
        var imagesOn = scan.ImagesOn;
        var actorHasImages = imagesOn && nation.PublicImages.Count > 0;
        var actorHasNetworks = intelligenceOn && nation.IntelNetworks.Count > 0;
        var actorHasTradePartners = nation.TradePartners.Count > 0;
        var nationIsHuman = nation.IsHuman;
        var disputes = campaign.Caches.TerritorialDisputes;
        var useDisputes = disputes.IsActiveFor(campaign);
        var anyCheckFriendly = false;

        var tPack = Kernels.KernelTelemetry.Begin();
        for (var ci = 0; ci < circleCount; ci++)
        {
            var partner = circle[ci];
            if (partner is null || partner.Id == actorId)
            {
                dest[ci] = new WeeklyPairPrecheck { Unchanged = true };
                continue;
            }
            var borders = borderSet is not null ? borderSet.Contains(partner.MapIndex) : neighbours.Contains(partner.MapIndex);
            var partnerId = partner.Id;
            var peeked = CampaignDiplomacy.Peek(campaign, actorId, partnerId, out var awake);
            if (!IsPairDueThisCycle(campaign, nation, partner, peeked, bordersKnown: true, borders,
                    respectStatecraftCalmCadence: respectCalm, lodSnapshot: lod, workerCadenceWeeks: workerCadenceWeeks))
            {
                dest[ci] = new WeeklyPairPrecheck
                {
                    Peeked = peeked,
                    Awake = awake,
                    Borders = borders,
                    Unchanged = true,
                    SkipFriendly = workerCadenceWeeks > 0 &&
                        peeked is { Stance: not DiplomaticStance.AtWar } &&
                        peeked.Opinion >= friendshipThreshold
                };
                continue;
            }

            var stampMatches = false;
            WeeklyStamp stamp = default;
            if (peeked is not null && memory is not null &&
                memory.Stamps.TryGetValue(WeeklyPairKey(actorId, partnerId), out stamp) &&
                stamp.Borders == borders && stamp.Opinion == peeked.Opinion && stamp.Stance == peeked.Stance)
            {
                stampMatches = true;
                if (peeked.Stance == DiplomaticStance.AtWar)
                {
                    dest[ci] = new WeeklyPairPrecheck { Peeked = peeked, Awake = awake, Borders = borders, Unchanged = true };
                    continue;
                }
            }
            if (peeked is { Stance: DiplomaticStance.AtWar })
            {
                dest[ci] = new WeeklyPairPrecheck { Peeked = peeked, Awake = awake, Borders = borders, Unchanged = false };
                continue;
            }

            if ((uint)partnerId >= (uint)scan.Slots || !scan.Populated[partnerId] ||
                (scan.Ramp > 0f && scan.Countries[partnerId].Tag == 0u))
            {
                dest[ci] = PrecheckWeeklyPair(campaign, memory, nation, partner, borders, myStrength,
                    identityOn, intelligenceOn, standingMultiMask, lod, workerCadenceWeeks);
                continue;
            }

            dest[ci] = new WeeklyPairPrecheck { Peeked = peeked, Awake = awake, Borders = borders };
            origBuf[batchCount] = ci;

            uint pf = 0u;
            if (borders) pf |= Native.AiDipPfBorders;
            if (peeked is not null) pf |= Native.AiDipPfHasRelation;
            if (awake) pf |= Native.AiDipPfAwake;
            if (stampMatches) pf |= Native.AiDipPfStampMatches;
            var isAllied = peeked is { Stance: DiplomaticStance.Allied };
            if (isAllied) pf |= Native.AiDipPfIsAllied;
            if (peeked is { Stance: DiplomaticStance.Truce } && today >= peeked.TruceUntil)
                pf |= Native.AiDipPfTruceExpired;

            float heldBorderScale = 0f, heldAllianceScale = 0f, heldFaithScale = 0f, heldFearScale = 0f;
            float tradeDep = 0f;
            if (stampMatches)
            {
                PackReasons(peeked, today, ref pf, out heldBorderScale, out heldAllianceScale,
                    out heldFaithScale, out heldFearScale);
                if (stamp.Sway != ForeignSway.OpinionTerm(peeked))
                    pf |= Native.AiDipPfSwayChanged;

                if (workerCadenceWeeks > 0 && peeked.Opinion >= friendshipThreshold)
                {
                    anyCheckFriendly = true;
                    pf |= Native.AiDipPfCheckFriendly;
                    // The native predicate accepts every non-negative opinion.
                    if (peeked.Opinion < 0f)
                    {
                        if (peeked.EmbargoBy(actorId)) pf |= Native.AiDipPfEmbargoByUs;
                        if (DiplomaticOutreach.Of(peeked, actorId) is not null) pf |= Native.AiDipPfHasMission;
                        if (actorHasTradePartners) tradeDep = nation.TradeDependenceOn(partnerId);
                    }
                }
            }

            var wantAdditives = !nationIsHuman && !partner.IsHuman;
            if (wantAdditives) pf |= Native.AiDipPfWantAdditives;

            float esteemAb = 0f, esteemBa = 0f, claimLeft = 0f, claimRight = 0f, claimBonus = 0f;
            if (stampMatches || wantAdditives)
            {
                if (actorHasImages) esteemAb = SocialMemory.EsteemOf(nation, partner);
                if (imagesOn && partner.PublicImages.Count > 0) esteemBa = SocialMemory.EsteemOf(partner, nation);
                var left = actorId < partnerId ? nation : partner;
                var right = actorId < partnerId ? partner : nation;
                OpinionSystem.ClaimTerms(campaign, left, right, disputes, useDisputes, out claimLeft, out claimRight, out claimBonus);
            }

            pairsBuf[batchCount++] = new Native.AiDipPrecheckPair
            {
                OtherId = (uint)partnerId,
                PairFlags = pf,
                OtherAssessedDay = partner.AssessedDay,
                OtherAssessedStrength = partner.AssessedStrength,
                IntelNetwork = actorHasNetworks ? nation.IntelNetworks.GetValueOrDefault(partnerId) : 0f,
                Opinion = peeked?.Opinion ?? 0f,
                TradeDep = tradeDep,
                HeldBorderScale = heldBorderScale,
                HeldAllianceScale = heldAllianceScale,
                HeldFaithScale = heldFaithScale,
                HeldFearScale = heldFearScale,
                EsteemAb = esteemAb,
                EsteemBa = esteemBa,
                ClaimLeft = claimLeft,
                ClaimRight = claimRight,
                ClaimBonus = claimBonus,
                StampPolitics = stamp.Politics,
                StampIdentity = stamp.Identity,
                StampSocial = stamp.Social,
                StampClaims = stamp.Claims,
                StampGeopolitics = stamp.Geopolitics,
            };
        }
        Kernels.KernelTelemetry.EndPack(Kernels.KernelId.DipAiPrecheck, tPack);

        if (batchCount == 0) return;

        var actorStruct = new Native.AiDipActor
        {
            ActorId = (uint)actorId,
            MyStrength = myStrength,
            Sociability = anyCheckFriendly ? AiStrategyCatalog.Of(campaign, nation).Sociability : 1f,
            Treasury = nation.Treasury,
            PoliticalPoints = nation.PoliticalPoints,
        };

        if (!Native.TryNativeAiPrecheckBatch(
                in scan.Policy, in actorStruct,
                scan.Countries.AsSpan(0, scan.Slots),
                pairsBuf.AsSpan(0, batchCount),
                outBuf.AsSpan(0, batchCount)))
        {
            for (var bi = 0; bi < batchCount; bi++)
            {
                var ci = origBuf[bi];
                var partner = circle[ci];
                dest[ci] = PrecheckWeeklyPair(campaign, memory, nation, partner, dest[ci].Borders, myStrength,
                    identityOn, intelligenceOn, standingMultiMask, lod, workerCadenceWeeks);
            }
            return;
        }

        var tApply = Kernels.KernelTelemetry.Begin();
        for (var bi = 0; bi < batchCount; bi++)
        {
            ref readonly var res = ref outBuf[bi];
            ref var slot = ref dest[origBuf[bi]];
            var f = res.OutFlags;
            slot.Unchanged = (f & Native.AiDipOutUnchanged) != 0;
            slot.Faith = (f & Native.AiDipOutFaith) != 0;
            slot.AssessmentDue = (f & Native.AiDipOutAssessmentDue) != 0;
            slot.SkipFriendly = (f & Native.AiDipOutSkipFriendly) != 0;
            slot.HasComputed = (f & Native.AiDipOutHasComputed) != 0;
            slot.Strength = res.Strength;
            slot.Fear = res.Fear;
            slot.HasAdditives = (f & Native.AiDipOutHasAdditives) != 0;
            slot.Politics = res.Politics;
            slot.Identity = res.Identity;
            slot.Social = res.Social;
            slot.Claims = res.Claims;
            slot.Geopolitics = res.Geopolitics;
        }
        Kernels.KernelTelemetry.EndApply(Kernels.KernelId.DipAiPrecheck, tApply);
    }

    private static void PackReasons(DiplomaticRelation peeked, int today, ref uint pf,
        out float heldBorderScale, out float heldAllianceScale, out float heldFaithScale, out float heldFearScale)
    {
        heldBorderScale = heldAllianceScale = heldFaithScale = heldFearScale = 0f;
        var reasons = peeked.Reasons;
        var foundBorder = false;
        var foundAlliance = false;
        var foundFaith = false;
        var foundFear = false;
        var anyDecayOrExpiry = false;
        for (var ri = 0; ri < reasons.Count; ri++)
        {
            var r = reasons[ri];
            var id = r.Id;
            if (!foundBorder && string.Equals(id, "shared_border", StringComparison.OrdinalIgnoreCase))
            {
                foundBorder = true;
                heldBorderScale = r.Scale;
            }
            else if (!foundAlliance && string.Equals(id, "alliance", StringComparison.OrdinalIgnoreCase))
            {
                foundAlliance = true;
                heldAllianceScale = r.Scale;
            }
            else if (!foundFaith && string.Equals(id, "shared_state_faith", StringComparison.OrdinalIgnoreCase))
            {
                foundFaith = true;
                heldFaithScale = r.Scale;
            }
            else if (!foundFear && string.Equals(id, "fear_of_strength", StringComparison.OrdinalIgnoreCase))
            {
                foundFear = true;
                heldFearScale = r.Scale;
            }

            if (!anyDecayOrExpiry && r.ExpiresDay > 0 && OpinionCatalog.TryFind(id, out var def))
            {
                if (r.ExpiresDay <= today || (def.Decays && def.Days > 0))
                    anyDecayOrExpiry = true;
            }
        }
        if (foundBorder) pf |= Native.AiDipPfHeldBorder;
        if (foundAlliance) pf |= Native.AiDipPfHeldAlliance;
        if (foundFaith) pf |= Native.AiDipPfHeldFaith;
        if (foundFear) pf |= Native.AiDipPfHeldFear;
        if (anyDecayOrExpiry) pf |= Native.AiDipPfAnyDecayExpiry;
    }
}
