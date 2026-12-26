using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class AiStatecraft
{
    private const float LodMajorGdpThreshold = 400f;

    internal static bool IsBackgroundSlotDueForWeek(int week, int idA, int idB, int outerCadenceWeeks = 1)
    {
        var slot = (int)(((uint)(idA + idB)) & 3u);
        var w = week < 0 ? 0 : week;
        if (outerCadenceWeeks <= 1) return (w & 3) == slot;
        if (outerCadenceWeeks == 2) return ((w >> 1) & 1) == ((slot >> 1) & 1);
        return true;
    }

    internal static bool IsActiveDiplomacyTier(Campaign campaign, Nation a, Nation b,
        DiplomaticRelation relation, bool bordersKnown, bool borders, DiplomaticLodSnapshot lodSnapshot = null) =>
        new DiplomaticPair(campaign, a, b).Active(relation, bordersKnown ? borders : null, lodSnapshot, false);

    // Check cheap country facts and current commitments before asking for
    // borders, distances and the immutable snapshot shared by the workers.
    private readonly record struct DiplomaticPair(Campaign World, Nation A, Nation B)
    {
        internal bool Present => World is not null && A is not null && B is not null;
        internal bool Valid => Present && A.Id != B.Id;

        internal bool Active(DiplomaticRelation relation, bool? frontier, DiplomaticLodSnapshot lod, bool fastInTick)
        {
            if (!Valid) return false;
            var mode = lod?.LodMode ?? NormalizeDiplomaticLodMode(World.Defines?.AiDiplomacyLodMode);
            if (mode == "full") return true;
            if (mode == "player_focus" && World.ObserverMode) mode = "world";
            if (ActiveByCountry(mode) || HasBindingTies(relation, frontier)) return true;
            return InRange(mode, lod, fastInTick);
        }

        private bool HasBindingTies(DiplomaticRelation relation, bool? frontier)
        {
            if (HasDirectTies(A, B)) return true;
            relation ??= CampaignDiplomacy.Peek(World, A.Id, B.Id);
            if (HasCurrentCommitment(relation, World.ElapsedDays)) return true;
            return frontier ?? ShareFrontier(World, A, B);
        }

        private bool ActiveByCountry(string mode)
        {
            if (mode == "world") return UnstableOrNotorious(A) || UnstableOrNotorious(B) || MajorOrRegional();
            if (mode != "player_focus" && MajorOrRegional()) return true;
            return !World.ObserverMode && (HumanOrPlayer(A) || HumanOrPlayer(B));
        }

        private bool MajorOrRegional() => MajorEconomy(A) || MajorEconomy(B) || SameRegion(A, B);

        private bool InRange(string mode, DiplomaticLodSnapshot lod, bool fastInTick)
        {
            bool focused = mode == "player_focus";
            if (!focused && CapitalsWithin(A, B, MathF.Max(1500f, World.Defines.WitnessNearKm))) return true;

            lod ??= GetLodSnapshot(World, fastInTick);
            if (GreatPowerPair(lod.GreatPowers, focused)) return true;
            if (WarKeepsActive(lod.NationsAtWar, mode == "world")) return true;
            long key = WeeklyPairKey(A.Id, B.Id);
            if (lod.DefencePartners.Contains(key)) return true;
            return focused ? InPlayerSphere(lod) : lod.SeaZoneNeighbors.Contains(key);
        }

        private bool GreatPowerPair(HashSet<int> powers, bool focused)
        {
            bool first = powers.Contains(A.Id);
            return focused ? first && powers.Contains(B.Id) : first || powers.Contains(B.Id);
        }

        private bool InPlayerSphere(DiplomaticLodSnapshot lod)
        {
            var sphere = lod.PlayerSphere;
            if (sphere is null) return false;
            if (sphere.Contains(A.Id)) return sphere.Contains(B.Id) || RelevantToSphere(B, lod);
            return sphere.Contains(B.Id) && RelevantToSphere(A, lod);
        }

        internal bool NearPlayer(SeaZonePairs sea, float nearKm) =>
            HasDirectDependency(A, B) || SameRegion(A, B) || ShareFrontier(World, A, B) ||
            CapitalsWithin(A, B, nearKm) || sea.Contains(WeeklyPairKey(A.Id, B.Id));

        private bool WarKeepsActive(HashSet<int> atWar, bool world)
        {
            bool first = atWar.Contains(A.Id);
            if (!world) return first && atWar.Contains(B.Id) && CampaignDiplomacy.AtWar(World, A.Id, B.Id);
            // World mode follows any two belligerents, including separate wars.
            bool second = atWar.Contains(B.Id);
            if (first && second) return true;
            const float regionalPower = LodMajorGdpThreshold * 0.25f;
            return first ? B.Gdp >= regionalPower : second && A.Gdp >= regionalPower;
        }

        internal bool FriendlyMoveCanWrite(DiplomaticRelation relation, bool borders)
        {
            if (relation is null or { Stance: DiplomaticStance.AtWar }) return false;
            float opinion = relation.Opinion;
            if (opinion >= 0f || relation.Stance == DiplomaticStance.Allied) return true;
            // Mods may set negative thresholds for trade, alliances, aid or reconciliation.
            if (opinion >= World.Defines.AiAidFriendshipThreshold) return true;
            if (relation.EmbargoBy(A.Id) && opinion >= World.Defines.AiEmbargoReconcileOpinion) return true;
            return AgreementOrMission(relation, borders);
        }

        private bool AgreementOrMission(DiplomaticRelation relation, bool borders)
        {
            float opinion = relation.Opinion;
            var (trade, pact, alliance) = FriendlyThresholds(World, A);
            if (opinion >= trade || opinion >= pact || opinion >= alliance) return true;
            return opinion < alliance && OutreachCanStart(relation, borders);
        }

        private bool OutreachCanStart(DiplomaticRelation relation, bool borders)
        {
            if (!World.Defines.DiplomaticMissionsEnabled) return false;
            if (!(A.PoliticalPoints >= 18f && A.Treasury >= 0.2f)) return false;
            if (DiplomaticOutreach.Of(relation, A.Id) is not null) return false;
            return borders || A.TradeDependenceOn(B.Id) > 0.02f;
        }
    }

    private static bool MajorEconomy(Nation nation) => nation.Gdp >= LodMajorGdpThreshold;
    private static bool HumanOrPlayer(Nation nation) => nation.IsHuman || nation.IsPlayer;
    private static bool UnstableOrNotorious(Nation nation) => nation.Notoriety >= 8f || nation.Stability < 0.30f;
    private static bool SameRegion(Nation a, Nation b) =>
        !string.IsNullOrEmpty(a.Region) && string.Equals(a.Region, b.Region, StringComparison.OrdinalIgnoreCase);

    private static bool HasDirectDependency(Nation a, Nation b) => a.AnswersTo(b.Id) || b.AnswersTo(a.Id);

    private static bool HasDirectTies(Nation a, Nation b) =>
        HasDirectDependency(a, b) || TradesWith(a, b.Id) || TradesWith(b, a.Id);

    private static bool TradesWith(Nation nation, int other) =>
        nation.TradePartners.Count > 0 && nation.TradePartners.GetValueOrDefault(other) > 0f;

    private static bool HasCurrentCommitment(DiplomaticRelation r, int today)
    {
        if (r is null) return false;
        if (r.Stance is DiplomaticStance.Allied or DiplomaticStance.AtWar or DiplomaticStance.Truce) return true;
        if (r.TruceUntil > today || r.TensionStage > 0) return true;
        return HasSecurityAgreement(r) || HasEconomicTie(r) || HasPendingDiplomacy(r);
    }

    private static bool HasSecurityAgreement(DiplomaticRelation r) =>
        r.GuaranteeByA || r.GuaranteeByB || r.NonAggressionPact || r.MilitaryAccessByA || r.MilitaryAccessByB;

    private static bool HasEconomicTie(DiplomaticRelation r) =>
        r.EmbargoByA || r.EmbargoByB || r.TradeAgreement || r.Trade is not null || r.LoanOutstanding > 0f;

    private static bool HasPendingDiplomacy(DiplomaticRelation r)
    {
        if (r.MissionByA is not null || r.MissionByB is not null) return true;
        if (r.AllianceOfferedBy >= 0 && r.AllianceOfferedDay >= 0) return true;
        return r.AgreementOfferedBy >= 0 || r.GuaranteeRequestedBy >= 0 || r.MilitaryAccessRequestedBy >= 0;
    }

    private static bool ShareFrontier(Campaign campaign, Nation a, Nation b) =>
        campaign.ProvinceMap is not null && CampaignDiplomacy.SharesLandBorder(campaign, a.MapIndex, b.MapIndex);

    private static bool HasCapitalPosition(Nation n) => n.CapitalLatitude != 0f || n.CapitalLongitude != 0f;

    private static bool CapitalsWithin(Nation a, Nation b, float kilometres) =>
        HasCapitalPosition(a) && HasCapitalPosition(b) && AllianceSystem.CapitalKm(a, b) <= kilometres;

    private static bool RelevantToSphere(Nation n, DiplomaticLodSnapshot lod) =>
        lod.GreatPowers.Contains(n.Id) || MajorEconomy(n) || lod.NationsAtWar.Contains(n.Id);

    // Includes delegated actors: their outer scheduling in ThinkAboutTheNeighbours
    // can differ from the cadence used for background pairs.
    internal static int BackgroundCadenceWeeks(Campaign campaign, Nation actor, DiplomaticLodSnapshot lod)
    {
        if (campaign.Defines.AiCalmCadenceDays <= 1 || !IsCalmAiFast(campaign, actor, lod.NationsAtWar.Contains(actor.Id)))
            return 1;
        CalmCadences(campaign, actor, out var diplomacyDays, out _);
        return Math.Max(1, diplomacyDays / 7);
    }

    internal static bool IsPairDueThisCycle(Campaign campaign, Nation actor, Nation other,
        DiplomaticRelation relation, bool bordersKnown, bool borders, bool respectStatecraftCalmCadence,
        DiplomaticLodSnapshot lodSnapshot = null, int workerCadenceWeeks = 0)
    {
        if ((lodSnapshot?.LodMode ?? NormalizeDiplomaticLodMode(campaign?.Defines?.AiDiplomacyLodMode)) == "full")
            return true;
        int week = Math.Max(0, campaign.ElapsedDays / 7);
        var pair = new DiplomaticPair(campaign, actor, other);
        bool? frontier = bordersKnown ? borders : null;
        // A worker knows the cadence. The live path can postpone calculating
        // it until the active tier check succeeds or fails.
        bool worker = workerCadenceWeeks > 0;
        if (worker || !respectStatecraftCalmCadence)
            return IsBackgroundSlotDueForWeek(week, actor.Id, other.Id, workerCadenceWeeks) ||
                pair.Active(relation, frontier, lodSnapshot, fastInTick: worker);
        if (pair.Active(relation, frontier, lodSnapshot, fastInTick: true)) return true;
        var cadence = campaign.Defines.AiCalmCadenceDays > 1
            ? BackgroundCadenceWeeks(campaign, actor, lodSnapshot ?? GetLodSnapshot(campaign, fastInTick: true))
            : 1;
        return IsBackgroundSlotDueForWeek(week, actor.Id, other.Id, cadence);
    }

    /// <summary>
    /// The friendly move is not repeated when the pair is the one last walked and none of
    /// its branches can write. A warm pair, a pair at a threshold, or a pair that has
    /// never been walked is still asked.
    /// </summary>
    internal static bool SkipUnchangedFriendly(Campaign campaign, Nation nation, Nation friend, bool borders,
        DiplomaticLodSnapshot lod = null)
    {
        var pair = new DiplomaticPair(campaign, nation, friend);
        if (!pair.Present) return false;
        var bond = CampaignDiplomacy.Peek(campaign, nation.Id, friend.Id);
        if (!IsPairDueThisCycle(campaign, nation, friend, bond, bordersKnown: true, borders,
                respectStatecraftCalmCadence: lod is not null || TablesOf(campaign).InStatecraftTick, lodSnapshot: lod))
            return true;
        if (bond is null) return false;
        if (!SameWeeklyPair(campaign, nation.Id, friend.Id, borders, bond.Opinion, bond.Stance)) return false;
        return !pair.FriendlyMoveCanWrite(bond, borders);
    }

    private static (float Trade, float Pact, float Alliance) FriendlyThresholds(Campaign campaign, Nation nation)
    {
        var defines = campaign.Defines;
        var reach = M.Clamp(AiStrategyCatalog.Of(campaign, nation).Sociability, 0.25f, 2.5f);
        var tradeThreshold = defines.AiTradeThreshold / reach;
        var pactThreshold = defines.AiPactThreshold / reach;
        var allianceThreshold = defines.AiAllianceThreshold / reach;
        if (GeopoliticalCycle.IsDetenteEra(campaign))
        {
            tradeThreshold *= 0.88f;
            pactThreshold *= 0.90f;
        }
        else if (GeopoliticalCycle.IsFrictionEra(campaign))
        {
            tradeThreshold *= 1.10f;
            pactThreshold *= 1.10f;
        }
        return (tradeThreshold, pactThreshold, allianceThreshold);
    }
}
