using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public static partial class ResearchSystem
{
    // One price rule, three ways to collect its inputs. Keep the same order of
    // additions in the world, the workspace and the weekly research pass.
    private readonly record struct Reach(float Output, int Borders, float Partners)
    {
        public static Reach operator +(Reach a, Reach b) =>
            new(a.Output + b.Output, a.Borders + b.Borders, a.Partners + b.Partners);
    }

    private static float PartnerWeight(DiplomaticRelation relation) => relation switch
    {
        { Stance: DiplomaticStance.Allied } => 2f,
        { TradeAgreement: true } => 1f,
        { NonAggressionPact: true } => 0.5f,
        _ => 0f
    };

    private static DiffusionBreakdown Price(Campaign campaign, Nation buyer, TechnologyDefinition technology, Reach total, Reach known)
    {
        var d = campaign.Defines;
        var global = M.Clamp01(d.ResearchDiffusion) * (total.Output <= 0f ? 0f : known.Output / total.Output);
        var border = M.Clamp01(d.ResearchNeighbourDiffusion) * (total.Borders == 0 ? 0f : known.Borders / (float)total.Borders);
        var partners = M.Clamp01(d.ResearchPartnerDiffusion) * (total.Partners <= 0f ? 0f : known.Partners / total.Partners);
        if (campaign.HistoricalEra is { } era) era.AdjustDiffusion(ref global, ref partners);
        var discount = MathF.Min(M.Clamp01(d.ResearchMaximumDiscount), global + border + partners);
        float cost = technology.Cost;
        if (campaign.HistoricalEra is { Continuous: true } clock) cost *= clock.ResearchFactor(technology, d, buyer);
        return new(global, border, partners, discount, cost * (1f - discount));
    }

    private static Reach Contribution(Campaign campaign, Nation buyer, Nation other, IReadOnlyCollection<int> neighbours)
    {
        // The buyer contributes to world GDP but never to the numerator.
        var output = other.Gdp > 0f ? other.Gdp : 0f;
        if (other == buyer || other.Population <= 0 || other.Landless) return new(output, 0, 0);
        var relation = CampaignDiplomacy.Peek(campaign, buyer.Id, other.Id);
        if (Isolated(relation, buyer, other)) return new(output, 0, 0);
        return new(output, neighbours.Contains(other.MapIndex) ? 1 : 0, PartnerWeight(relation));
    }

    public static DiffusionBreakdown DiffusionFor(Campaign campaign, Nation nation, TechnologyDefinition technology)
    {
        if (campaign is null || nation is null || technology is null) return default;
        var neighbours = CampaignDiplomacy.Neighbours(campaign, nation.MapIndex);
        Reach total = default, known = default;
        foreach (var other in campaign.Nations)
        {
            var contribution = Contribution(campaign, nation, other, neighbours);
            total += contribution;
            if (other != nation && other.HasTechnology(technology.Id)) known += contribution;
        }
        return Price(campaign, nation, technology, total, known);
    }

    public static float CostFor(Campaign campaign, Nation nation, TechnologyDefinition technology) =>
        DiffusionFor(campaign, nation, technology).EffectiveCost;

    /// <summary>One buyer, many prices. Rebuild once per refresh, never across world changes.</summary>
    internal sealed class BuyerSurvey
    {
        private Reach _total;
        private Nation _buyer;
        // Keep only potential contributors. Reading every known technology here
        // costs more than a page of quotes in a technologically mature world.
        private readonly List<(Nation Source, Reach Weight)> _sources = new();

        public static BuyerSurvey Take(Campaign campaign, Nation nation)
        {
            var survey = new BuyerSurvey();
            survey.Refresh(campaign, nation);
            return survey;
        }

        public void Refresh(Campaign campaign, Nation nation)
        {
            _total = default;
            _buyer = nation;
            _sources.Clear();
            if (campaign is null || nation is null) return;
            var neighbours = CampaignDiplomacy.Neighbours(campaign, nation.MapIndex);
            foreach (var other in campaign.Nations)
            {
                var contribution = Contribution(campaign, nation, other, neighbours);
                _total += contribution;
                if (other != nation && other.Technologies.Count != 0 && contribution != default)
                    _sources.Add((other, contribution));
            }
        }

        internal DiffusionBreakdown Quote(Campaign campaign, TechnologyDefinition technology)
        {
            Reach known = default;
            foreach (var (source, weight) in _sources)
                if (source.HasTechnology(technology.Id)) known += weight;
            return Price(campaign, _buyer, technology, _total, known);
        }
    }

    internal static DiffusionBreakdown DiffusionFor(Campaign campaign, BuyerSurvey survey, TechnologyDefinition technology) =>
        survey.Quote(campaign, technology);

    internal static float CostFor(Campaign campaign, BuyerSurvey survey, TechnologyDefinition technology) =>
        campaign is null || survey is null || technology is null ? technology?.Cost ?? 0f
            : survey.Quote(campaign, technology).EffectiveCost;

    /// <summary>
    /// Who knows what, for one research week.
    ///
    /// Pricing a technology asks every other country whether it knows it, what share of the
    /// world's output it is, whether it borders the buyer and how close a partner it is. Asked
    /// buyer by buyer, that was every pair of countries in the world each week, and choosing what
    /// to research next asked it again for every technology on offer - nine tenths of the research
    /// pass. Most of the answers do not depend on the buyer and are worked out here once: the
    /// world's output, and each technology's output already knowing it, summed in the order the
    /// pair walk summed them so that every price comes out the same to the last bit. What does
    /// depend on the buyer - its neighbours, its partners, who it will not learn from - is a
    /// handful of countries each, read from the relations that exist rather than from all pairs.
    /// </summary>
    private sealed class Survey
    {
        public float World;
        internal readonly Kernels.NativeResearchWeek Week = new();
        public readonly Dictionary<string, float> KnownOutput = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<int, Nation> ByMapIndex = new();
        public readonly Dictionary<int, List<(Nation Other, DiplomaticRelation Relation)>> Ties = new();
        private readonly Stack<List<(Nation Other, DiplomaticRelation Relation)>> _tieListPool = new();
        private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Campaign, Survey> Reused = new();

        public static Survey Take(Campaign campaign)
        {
            using var stage = SimProfiler.Measure("  research:survey");
            var survey = Reused.GetOrCreateValue(campaign);
            survey.ResetAndTake(campaign);
            return survey;
        }

        private void ResetAndTake(Campaign campaign)
        {
            World = 0f;
            KnownOutput.Clear();
            ByMapIndex.Clear();
            foreach (var list in Ties.Values)
            {
                list.Clear();
                _tieListPool.Push(list);
            }
            Ties.Clear();

            var seen = _seen;
            var nations = campaign.Nations;
            var native = Week.TrySurvey(campaign, KnownOutput, out World);
            for (var ni = 0; ni < nations.Count; ni++)
            {
                var nation = nations[ni];
                ByMapIndex[nation.MapIndex] = nation;
                if (native || nation.Gdp <= 0f) continue;
                World += nation.Gdp;
                seen.Clear();
                var techs = nation.Technologies;
                for (var ti = 0; ti < techs.Count; ti++)
                {
                    var id = techs[ti];
                    if (id is not null && seen.Add(id))
                        KnownOutput[id] = KnownOutput.GetValueOrDefault(id) + nation.Gdp;
                }
            }
            foreach (var relation in campaign.Relations.Values)
            {
                var weight = PartnerWeight(relation);
                if (weight <= 0f) continue;
                var a = campaign.NationById(relation.A);
                var b = campaign.NationById(relation.B);
                if (a is null || b is null) continue;
                Tie(a, b, relation);
                Tie(b, a, relation);
            }
        }

        private void Tie(Nation from, Nation to, DiplomaticRelation relation)
        {
            if (!Ties.TryGetValue(from.Id, out var list))
                Ties[from.Id] = list = _tieListPool.Count > 0 ? _tieListPool.Pop() : new List<(Nation Other, DiplomaticRelation Relation)>(4);
            list.Add((to, relation));
        }

        /// <summary>A country has learned it: its known output, summed again in the world's order.</summary>
        public void Learned(Campaign campaign, int index, string technology)
        {
            if (Week.TryLearned(campaign, index, technology, out var output))
            {
                KnownOutput[technology] = output;
                return;
            }
            var sum = 0f;
            var nations = campaign.Nations;
            for (var i = 0; i < nations.Count; i++)
            {
                var nation = nations[i];
                if (nation.Gdp > 0f && nation.HasTechnology(technology)) sum += nation.Gdp;
            }
            KnownOutput[technology] = sum;
        }
    }

    private static bool Isolated(DiplomaticRelation relation, Nation nation, Nation other) =>
        relation is { Stance: DiplomaticStance.AtWar or DiplomaticStance.Rival } ||
        relation?.EmbargoBy(nation.Id) == true || relation?.EmbargoBy(other.Id) == true;

    /// <summary>The price against a survey: for a technology the buyer does not know, which is the only kind it buys.</summary>
    private static float CostFor(Campaign campaign, Survey survey, Nation nation, TechnologyDefinition technology)
    {
        var having = survey.KnownOutput.GetValueOrDefault(technology.Id);
        var borderCount = 0;
        var borderHaving = 0;
        foreach (var mapIndex in CampaignDiplomacy.Neighbours(campaign, nation.MapIndex))
        {
            if (!survey.ByMapIndex.TryGetValue(mapIndex, out var other) || other == nation ||
                other.Population <= 0 || other.Landless) continue;
            if (Isolated(CampaignDiplomacy.Peek(campaign, nation.Id, other.Id), nation, other)) continue;
            borderCount++;
            if (other.HasTechnology(technology.Id)) borderHaving++;
        }
        var partnerWeight = 0f;
        var partnerHaving = 0f;
        if (survey.Ties.TryGetValue(nation.Id, out var ties))
            for (var i = 0; i < ties.Count; i++)
            {
                var (other, relation) = ties[i];
                if (other == nation || other.Population <= 0 || other.Landless || Isolated(relation, nation, other)) continue;
                var weight = PartnerWeight(relation);
                partnerWeight += weight;
                if (other.HasTechnology(technology.Id)) partnerHaving += weight;
            }
        return Price(campaign, nation, technology, new(survey.World, borderCount, partnerWeight),
            new(having, borderHaving, partnerHaving)).EffectiveCost;
    }
}
