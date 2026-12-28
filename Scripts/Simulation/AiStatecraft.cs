using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>
/// What a country does when nobody is playing it.
///
/// Until now: nothing. The operational AI moved divisions once a war existed, but no war
/// ever started - `ai_war_chance` was declared in the defines and read by nothing at all,
/// so two hundred and sixty countries sat at peace forever, never raised a tax, never
/// built anything, never improved or soured a relationship, and never signed a peace they
/// were winning. The scenario's one war was the only thing that ever happened.
///
/// This is the other half of an AI: the half that decides. Every country forms opinions of
/// its neighbours and acts on them; keeps its budget solvent; builds what it is short of;
/// and, when a neighbour is weak, hostile and worth taking, declares war on it and later
/// writes a peace out of what it won.
///
/// It is deliberately cheap. Countries are staggered across the week and the month so no
/// single day pays for all of them, and the border graph every decision leans on is built
/// once per change to the map rather than once per question.
/// </summary>
public static partial class AiStatecraft
{
    /// <summary>
    /// A running count of what the AI decided and why it stopped deciding. Not campaign
    /// state and not saved: it exists so "the AI never does anything" can be answered with
    /// the step it actually fails at rather than with a shrug.
    /// </summary>
    public static readonly Dictionary<string, int> Tally = new(StringComparer.Ordinal);

    private static void Count(string what) => Tally[what] = Tally.GetValueOrDefault(what) + 1;

    private static string FiscalReasonKey(AiFiscalReason reason) => reason switch
    {
        AiFiscalReason.Ready => "war_fiscal_Ready",
        AiFiscalReason.InvalidAccounts => "war_fiscal_InvalidAccounts",
        AiFiscalReason.OverdueBills => "war_fiscal_OverdueBills",
        AiFiscalReason.DebtWorkout => "war_fiscal_DebtWorkout",
        AiFiscalReason.ShortRunway => "war_fiscal_ShortRunway",
        _ => "war_fiscal_" + reason
    };

    /// <summary>
    /// The countries this one has an opinion about this week.
    ///
    /// Four reasons, in the order a foreign ministry would give them: we share a border, we
    /// have already signed something, they are large enough that everybody has a view, and
    /// they are fighting the country we like least. A country with none of the four - and
    /// there are a few, mostly islands - has no foreign policy this week, which is honest.
    /// </summary>
    [ThreadStatic] private static List<Nation> _circleScratch;
    [ThreadStatic] private static CircleBuilder _circleBuilder;
    private static List<Nation> Circle => _circleScratch ??= new();
    private static CircleBuilder Circles => _circleBuilder ??= new CircleBuilder();

    private static void BuildCircle(Campaign campaign, Nation nation, Nation worstRival)
    {
        EnsureDailyTables(campaign);
        Circles.Fill(campaign, nation, worstRival, NeighboursOf(campaign, nation.MapIndex), Circle);
    }

    /// <summary>Each worker needs only one membership buffer and one set of
    /// visited countries. The ordered result belongs to the individual slot.</summary>
    private sealed class CircleBuilder
    {
        private readonly HashSet<int> _seen = new();
        private readonly List<InternationalOrganization> _orgs = new(8);

        public void Fill(Campaign campaign, Nation nation, Nation worstRival, IReadOnlyCollection<int> neighbours,
            List<Nation> circle)
        {
            circle.Clear();
            _seen.Clear();
            _seen.Add(nation.Id);
            AddNeighbours(campaign, neighbours, circle);
            AddOrganizationMembers(campaign, nation.Id, circle);
            var tables = TablesOf(campaign);
            var partners = tables.GetSignedWith(nation.Id);
            if (partners is not null)
                for (int i = 0; i < partners.Count; i++) Consider(circle, campaign.NationById(partners[i]));
            var greatPowers = tables.GreatPowers;
            for (int i = 0; i < greatPowers.Count; i++) Consider(circle, greatPowers[i]);
            if (worstRival is not null) AddRivalOpponents(campaign, worstRival, circle);
        }

        private void Consider(List<Nation> circle, Nation other)
        {
            if (other is null || other.Population <= 0) return;
            if (_seen.Add(other.Id)) circle.Add(other);
        }

        private void AddNeighbours(Campaign campaign, IReadOnlyCollection<int> neighbours, List<Nation> circle)
        {
            // Keep the shared set's order without boxing its enumerator.
            if (neighbours is HashSet<int> set)
                foreach (int index in set) Consider(circle, ByMapIndex(campaign, index));
            else
                foreach (int index in neighbours) Consider(circle, ByMapIndex(campaign, index));
        }

        private void AddOrganizationMembers(Campaign campaign, int nationId, List<Nation> circle)
        {
            InternationalOrganizations.FillMemberships(campaign, nationId, _orgs);
            foreach (var org in _orgs)
            {
                var members = org.Members;
                for (int i = 0; i < members.Count; i++)
                    Consider(circle, campaign.NationById(members[i]));
            }
            _orgs.Clear();
        }

        private void AddRivalOpponents(Campaign campaign, Nation rival, List<Nation> circle)
        {
            var live = Warfare.LiveWars(campaign);
            for (int i = 0; i < live.Count; i++)
            {
                var war = live[i];
                if (war.Ended || !war.Involves(rival.Id)) continue;
                Consider(circle, campaign.NationById(war.AttackerId == rival.Id ? war.DefenderId : war.AttackerId));
            }
        }
    }

    /// <summary>How much ground a country holds, from the day's table.</summary>
    internal static int RegionsHeldBy(Campaign campaign, int mapIndex)
    {
        if (campaign is null) return 0;
        EnsureDailyTables(campaign);
        return TablesOf(campaign).GetRegionCount(mapIndex);
    }

    // The iterator can pause between countries. Borrow its buffers until disposal
    // so another campaign on this thread cannot overwrite a suspended review.
    [ThreadStatic] private static NeighbourReview _neighbourReviewScratch;
    [ThreadStatic] private static List<(Nation Friend, float Opinion, int CircleIdx)> _friendlyTriplesScratch;

    private static (int War, int Alliance, int Protector, int Ownership) WorldRevisions(Campaign campaign) =>
        (campaign.WarRevision, DiplomaticRelation.AllianceStanceVersion,
            DiplomaticRelation.ProtectorMutationVersion, campaign.OwnershipRevision);

    private static IEnumerable<int> ThinkAboutTheNeighbours(Campaign campaign)
    {
        var tables = TablesOf(campaign);
        var review = _neighbourReviewScratch ?? new NeighbourReview();
        _neighbourReviewScratch = null;
        tables.InStatecraftTick = true;
        tables.InStatecraftParallel = false;
        try
        {
            review.Prepare(campaign, tables);
            // Only this pass applies actions and consumes RNG, always in ascending nation ID.
            var worldInvalidated = false;
            for (var index = 0; index < review.Due.Count; index++)
            {
                var before = WorldRevisions(campaign);
                tables.EnsureWarSummary(campaign);
                var nationInWar = tables.IsAtWarFast(review.Due[index].Nation.Id);
                using var steps = ThinkTodayStages(review, index, worldInvalidated, nationInWar).GetEnumerator();
                while (AdvanceStage(steps, "statecraft")) yield return 0;
                worldInvalidated |= before != WorldRevisions(campaign);
                // Between countries, yield only when the frame's slice is spent.
                if (Campaign.StageOverdue()) yield return 0;
            }
        }
        finally
        {
            tables.InStatecraftParallel = false;
            tables.InStatecraftTick = false;
            campaign.Caches.TerritorialDisputes.EndTick();
            review.Clear();
            _neighbourReviewScratch = review;
        }
    }

    internal static bool InAnyWar(Campaign campaign, int nationId) =>
        HasLiveWar(campaign, nationId, requirePeaceOffer: false);

    internal static bool HasPendingPeaceOffer(Campaign campaign, int nationId) =>
        HasLiveWar(campaign, nationId, requirePeaceOffer: true);

    private static bool HasLiveWar(Campaign campaign, int nationId, bool requirePeaceOffer)
    {
        var liveWars = Warfare.LiveWars(campaign);
        for (int i = 0; i < liveWars.Count; i++)
        {
            var war = liveWars[i];
            if (war.Ended || !war.Involves(nationId)) continue;
            if (!requirePeaceOffer || war.PendingOfferFromId >= 0) return true;
        }
        return false;
    }

    internal static bool HasPendingUltimatum(Campaign campaign, int nationId)
    {
        var papers = campaign.UltimatumPapers;
        for (int i = 0; i < papers.Count; i++)
        {
            var paper = papers[i];
            if (!paper.Pending) continue;
            if (paper.FromId == nationId || paper.ToId == nationId) return true;
        }
        return false;
    }

    internal static bool IsCalmAi(Campaign campaign, Nation nation) =>
        !campaign.IsHumanControlled(nation) && IsCalmAiFast(campaign, nation, InAnyWar(campaign, nation.Id));

    private static bool NeedsFastReview(Nation nation, bool inWar)
    {
        if (inWar || nation.WarPlanTargetId > 0) return true;
        if (nation.DomesticCrisis is not { } crisis) return false;
        return crisis.CoupPressure > 0.35f || crisis.DaysAboveThreshold > 0;
    }

    private static bool IsCalmAiTableFast(DailyTables tables, Nation nation, bool inWar)
    {
        if (NeedsFastReview(nation, inWar)) return false;
        return !tables.HasPendingPeaceFast(nation.Id) && !tables.HasPendingUltimatumFast(nation.Id);
    }

    private static bool IsCalmAiFast(Campaign campaign, Nation nation, bool inWar)
    {
        if (NeedsFastReview(nation, inWar)) return false;
        return !HasPendingPeaceOffer(campaign, nation.Id) && !HasPendingUltimatum(campaign, nation.Id);
    }

    private static void CalmCadences(Campaign campaign, Nation nation, out int diplomacyDays, out int warmakingDays)
    {
        var cadence = Math.Max(2, campaign.Defines.AiCalmCadenceDays);
        var regionsHeld = campaign.StatesOf(nation).Length;
        var isMajor = nation.Population >= 25_000_000 || nation.Gdp >= 400f || regionsHeld >= 12;
        var isMicro = !isMajor && regionsHeld <= 2 && nation.Population < 5_000_000;
        diplomacyDays = isMajor ? Math.Max(7, cadence) : Math.Max(14, cadence * 2);
        warmakingDays = isMajor ? Math.Max(14, cadence * 2)
            : isMicro ? Math.Max(28, cadence * 4)
            : Math.Max(21, cadence * 3);
    }

    private static bool AdvanceStage(IEnumerator<int> steps, string section)
    {
        using (SimProfiler.Measure(section)) return steps.MoveNext();
    }

    // The human player's foreign ministry acts on the weekly cadence, while
    // other delegated portfolios retain their monthly review.
    private static void DelegatedTurn(NeighbourReview review, DueEntry entry, DueSlot slot, bool nationInWar)
    {
        var campaign = review.World;
        if (entry.EconomyDue)
            using (SimProfiler.Measure("  ai:delegated")) Delegation.Tick(campaign, entry.Nation, scheduled: true);
        if (!entry.DiplomacyDue) return;
        using (SimProfiler.Measure("  ai:delegated"))
            foreach (var _ in DiplomacyStages(campaign, entry.Nation, slot, review.MutatedNations, review.MutatedPairs,
                slot is null, nationInWar, review.Rules.IntelligenceOn, review.Rules.StandingMultiMask)) { }
    }

    private static IEnumerable<int> ThinkTodayStages(NeighbourReview review, int index, bool worldInvalidated, bool nationInWar)
    {
        var entry = review.Due[index];
        var slot = worldInvalidated ? null : review.Slots[index];
        if (entry.IsHuman)
        {
            DelegatedTurn(review, entry, slot, nationInWar);
            yield break;
        }

        var campaign = review.World;
        var nation = entry.Nation;
        if (entry.DiplomacyDue)
        {
            foreach (var _ in DiplomacyStages(campaign, nation, slot, review.MutatedNations, review.MutatedPairs,
                worldInvalidated, nationInWar, review.Rules.IntelligenceOn, review.Rules.StandingMultiMask)) yield return 0;
            if (Campaign.StageOverdue()) yield return 0;
        }
        if (entry.EconomyDue)
        {
            if (Campaign.StageOverdue()) yield return 0;
            using (SimProfiler.Measure("  ai:economy")) Economy(campaign, nation, nationInWar);
            using (SimProfiler.Measure("  ai:capital")) AiCapitalPolicy.Review(campaign, nation, nationInWar);
            review.MutatedNations.Add(nation.Id);
            campaign.Caches.TerritorialDisputes.Invalidate();
            if (Campaign.StageOverdue()) yield return 0;
        }
        if (!entry.WarmakingDue) yield break;

        using var warSteps = WarmakingStages(campaign, nation, slot, review.MutatedNations,
            review.MutatedPairs, worldInvalidated).GetEnumerator();
        while (AdvanceStage(warSteps, "  ai:warmaking")) yield return 0;
        review.MutatedNations.Add(nation.Id);
        campaign.Caches.TerritorialDisputes.Invalidate();
    }

    /// <summary>Countries this one can walk to. One shared index, built once per map change.</summary>
    public static IReadOnlyCollection<int> NeighboursOf(Campaign campaign, int nationMapIndex) =>
        CampaignDiplomacy.Neighbours(campaign, nationMapIndex);
}
