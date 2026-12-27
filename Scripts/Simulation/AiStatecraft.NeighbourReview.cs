using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation;

public static partial class AiStatecraft
{
    private readonly record struct DueEntry(Nation Nation, bool IsHuman, bool DiplomacyDue, bool EconomyDue, bool WarmakingDue)
    {
        public bool IsDue => DiplomacyDue || EconomyDue || WarmakingDue;
    }

    private sealed class DueSlot
    {
        public IReadOnlyCollection<int> Neighbours;
        public readonly List<Nation> Circle = new();
        public readonly List<WeeklyPairPrecheck> Prechecks = new();

        public bool HasWarmaking;
        public readonly List<int> ReachableTargets = new();
        public readonly List<float> Judgements = new();
        public (int Hulls, List<int> Targets) NewOverseas;

        public void Clear()
        {
            Neighbours = null;
            Circle.Clear();
            Prechecks.Clear();
            HasWarmaking = false;
            ReachableTargets.Clear();
            Judgements.Clear();
            NewOverseas = default;
        }
    }

    /// <summary>One read-only view for all workers. Slots and deferred cache
    /// writes follow the same order as the subsequent serial decisions.</summary>
    private sealed class NeighbourReview
    {
        public readonly List<DueEntry> Due = new(64);
        public readonly List<DueSlot> Slots = new(64);
        public readonly HashSet<int> MutatedNations = new();
        public readonly HashSet<long> MutatedPairs = new(PairKeyComparer.Instance);
        public Campaign World => _circle.World;
        public WeeklyPolicy Rules => _circle.Rules;

        private readonly Action<int, int> _reviewRange;
        private CircleContext _circle;
        private DailyTables _tables;
        private WarPolicy _war;
        private InvasionPolicy _invasion;

        public NeighbourReview() => _reviewRange = ReviewRange;

        public void Clear()
        {
            _circle = default;
            _tables = null;
            for (int i = 0; i < Math.Min(Due.Count, Slots.Count); i++) Slots[i].Clear();
            Due.Clear();
            MutatedNations.Clear();
            MutatedPairs.Clear();
        }

        public void Prepare(Campaign campaign, DailyTables tables)
        {
            _tables = tables;
            var active = campaign.ActiveNations;
            int maxId = NationCapacity(campaign);
            Schedule(campaign, active, maxId);
            if (Due.Count == 0) return;

            WarmTables(campaign, active, maxId);
            bool anyDiplomacy = WarmNeighbours(campaign);
            _circle = PrepareCircles(campaign, anyDiplomacy);
            var defines = campaign.Defines;
            _invasion = InvasionPolicy.From(defines);
            _war = new WarPolicy(defines.AiMayDeclareWar, defines.AiWarSupportFloor,
                defines.AiWarStabilityFloor, defines.AiTreasuryFloor);

            tables.InStatecraftParallel = true;
            try
            {
                DeterministicParallel.ForRange(campaign, 0, Due.Count, _reviewRange, minItems: 8);
            }
            finally
            {
                tables.InStatecraftParallel = false;
            }
            for (int i = 0; i < Due.Count; i++)
            {
                var pending = Slots[i].NewOverseas;
                if (pending.Targets is not null) tables.Overseas[Due[i].Nation.Id] = pending;
            }
        }

        private static int NationCapacity(Campaign campaign)
        {
            var nations = campaign.Nations;
            int capacity = nations.Count;
            for (int i = 0; i < nations.Count; i++)
                if (nations[i].Id >= capacity) capacity = nations[i].Id + 1;
            return capacity;
        }

        private void Schedule(Campaign campaign, IReadOnlyList<Nation> active, int maxId)
        {
            int elapsed = campaign.ElapsedDays;
            bool checkCalm = campaign.Defines.AiCalmCadenceDays > 1;
            _tables.EnsureWarSummary(campaign);
            if (checkCalm) _tables.EnsurePendingUltimatums(campaign, maxId);

            // Active nations normally arrive in ID order. Keep the sort as a
            // fallback for reordered or duplicate IDs in customised worlds.
            bool ordered = true;
            int previous = int.MinValue;
            for (int i = 0; i < active.Count; i++)
            {
                var nation = active[i];
                if (nation.Population <= 0) continue;
                var entry = ScheduleNation(campaign, nation, elapsed + nation.Id, checkCalm);
                if (!entry.IsDue) continue;
                ordered &= previous < nation.Id;
                previous = nation.Id;
                Due.Add(entry);
            }
            if (!ordered) Due.Sort(static (left, right) => left.Nation.Id.CompareTo(right.Nation.Id));
        }

        private DueEntry ScheduleNation(Campaign campaign, Nation nation, int day, bool checkCalm)
        {
            bool economy = day % 30 == 0;
            if (campaign.IsHumanControlled(nation))
            {
                bool diplomacy = day % 7 == 0 && Delegation.Holds(nation, Delegation.Diplomacy);
                return new DueEntry(nation, true, diplomacy, economy, false);
            }
            int diplomacyDays = 7, warmakingDays = 11;
            if (checkCalm && IsCalmAiTableFast(_tables, nation, _tables.IsAtWarFast(nation.Id)))
                CalmCadences(campaign, nation, out diplomacyDays, out warmakingDays);
            return new DueEntry(nation, false, day % diplomacyDays == 0, economy, day % warmakingDays == 0);
        }

        private void WarmTables(Campaign campaign, IReadOnlyList<Nation> active, int maxId)
        {
            EnsureDailyTables(campaign);
            if (_tables.FriendsDay != campaign.ElapsedDays)
            {
                _tables.FriendsDay = campaign.ElapsedDays;
                campaign.Caches.Protectors.CopyProtectorIdsInto(campaign, _tables.FriendsOf);
            }
            InternationalOrganizations.WarmDefencePartners(campaign);
            DiplomaticOutreach.WarmCensus(campaign);
            EnsureGeography(campaign);
            _ = campaign.Caches.Protectors.AlliesOf(campaign, 0);
            CheckOverseasCount(_tables, active.Count);
            for (int i = 0; i < active.Count; i++) active[i].CachedSocialKey();

            _tables.EnsureFleetHulls(campaign, maxId);
            _tables.EnsureLandLeases(campaign, maxId);
            _tables.EnsureConstructionIndex(campaign, maxId);
            _tables.EnsureWarSummary(campaign);
        }

        private bool WarmNeighbours(Campaign campaign)
        {
            bool anyWarmaking = false, anyDiplomacy = false;
            bool checkFormables = campaign.FeatureEnabled("formable_nations");
            while (Slots.Count < Due.Count) Slots.Add(new DueSlot());
            for (int i = 0; i < Due.Count; i++)
            {
                var entry = Due[i];
                var nation = entry.Nation;
                anyDiplomacy |= entry.DiplomacyDue;
                Slots[i].Neighbours = NeighboursOf(campaign, nation.MapIndex);
                if (!entry.WarmakingDue || entry.IsHuman) continue;
                anyWarmaking = true;
                if (checkFormables && !string.IsNullOrEmpty(nation.ConsolidationProject))
                    _ = Consolidation.WarValue(campaign, nation, nation);
            }
            if (anyWarmaking) WarmWarAssessment(campaign);
            campaign.Caches.TerritorialDisputes.WarmForTick(campaign);
            return anyDiplomacy;
        }

        private static void WarmWarAssessment(Campaign campaign)
        {
            foreach (var _ in BorderShape.EnsureStages(campaign)) { }
            NuclearPosture.WarmUmbrellaCache(campaign);
        }

        private static CircleContext PrepareCircles(Campaign campaign, bool anyDiplomacy)
        {
            var rules = new WeeklyPolicy(campaign.FeatureEnabled("state_identity"),
                campaign.FeatureEnabled("intelligence"), ComputeStandingMultiMask());
            var memory = WeeklyScanOf(campaign);
            var lod = anyDiplomacy && NormalizeDiplomaticLodMode(campaign.Defines.AiDiplomacyLodMode) != "full"
                ? GetLodSnapshot(campaign, fastInTick: true) : null;
            return new CircleContext(campaign, memory, rules, lod)
            {
                Scan = anyDiplomacy ? EnsureDipScanTable(campaign, rules) : null
            };
        }

        private void ReviewRange(int from, int to)
        {
            for (int i = from; i < to; i++)
            {
                var entry = Due[i];
                var slot = Slots[i];
                if (entry.DiplomacyDue) ReviewCircle(entry.Nation, slot);
                if (entry.WarmakingDue && !entry.IsHuman && _war.Allows(_circle.World, _tables, entry.Nation))
                    ReviewTargets(entry.Nation, slot);
            }
        }

        private void ReviewCircle(Nation nation, DueSlot slot)
        {
            var campaign = _circle.World;
            Circles.Fill(campaign, nation, campaign.NationById(nation.WarPlanTargetId), slot.Neighbours, slot.Circle);
            if (slot.Circle.Count == 0) return;

            var strength = M.Max(0.01f, Strength(campaign, nation));
            using var batchProbe = ProfileDiplomacyBoundary ? SimProfiler.Measure("    dip:precheck-worker") : default;
            int cadence = _circle.Lod is null ? 1 : BackgroundCadenceWeeks(campaign, nation, _circle.Lod);
            CollectionsMarshal.SetCount(slot.Prechecks, slot.Circle.Count);
            var actor = new CircleActor(nation, slot.Neighbours, strength, cadence);
            PrecheckWeeklyCircleBatch(_circle, actor, slot.Circle, CollectionsMarshal.AsSpan(slot.Prechecks));
        }

        private void ReviewTargets(Nation nation, DueSlot slot)
        {
            slot.HasWarmaking = true;
            int hulls = _tables.GetFleetHulls(nation.Id, out float latitude, out float longitude);
            var fleet = new FleetOrigin(hulls, latitude, longitude);
            var overseas = OverseasTargets(_circle.World, _tables, nation, fleet, _invasion, slot);
            var targets = slot.ReachableTargets;
            int landCount = FillTargets(targets, slot.Neighbours, overseas);
            if (targets.Count == 0) return;

            var context = BuildWarNationContext(_circle.World, nation);
            for (int i = 0; i < targets.Count; i++)
                slot.Judgements.Add(ReviewTarget(_circle.World, nation, targets[i], i < landCount, hulls > 0, in context));
        }
    }

    private readonly record struct WarPolicy(bool Enabled, float SupportFloor, float StabilityFloor, float TreasuryFloor)
    {
        public bool Allows(Campaign campaign, DailyTables tables, Nation nation) =>
            Enabled && !tables.IsAtWarFast(nation.Id) &&
            nation.WarSupport >= SupportFloor && nation.Stability >= StabilityFloor &&
            AiFiscalPolicy.Assess(campaign, nation, TreasuryFloor).CanSpend;
    }

    private static bool SkipWarTarget(Campaign campaign, Nation nation, Nation other)
    {
        if (other is null || other.Id == nation.Id) return true;
        return campaign.IsHumanControlled(other) && !campaign.Defines.AiMayAttackPlayer;
    }

    // One judgement per map index, including ignored (NaN) and blocked (-infinity)
    // targets. WarmakingStages distinguishes these cases when counting decisions.
    private static float ReviewTarget(Campaign campaign, Nation nation, int mapIndex, bool onLand, bool hasFleets,
        in WarNationContext context)
    {
        var other = campaign.NationByMapIndex(mapIndex);
        if (SkipWarTarget(campaign, nation, other)) return float.NaN;
        var defines = campaign.Defines;

        bool sharesLand = onLand && other.MapIndex == mapIndex;
        bool allied = CampaignDiplomacy.Peek(campaign, nation.Id, other.Id) is { Stance: DiplomaticStance.Allied };
        if (!allied && !CampaignDiplomacy.CanDeclareWarQuietFast(campaign, nation.Id, other.Id,
                checkAtWar: false, knownSharesLandBorder: sharesLand, attackerHasFleets: hasFleets))
            return float.NegativeInfinity;

        float judgement = JudgeWarForReadOnly(campaign, nation, other, in context);
        float appetite = AnnexationAmbition.Appetite(campaign, nation, other);
        if (appetite > 0f) judgement += defines.AiAnnexationTargetBonus * appetite;
        if (allied && judgement <= 0f) return float.NegativeInfinity;
        if (!sharesLand) judgement -= defines.AiOverseasCaution;
        return judgement;
    }
}
