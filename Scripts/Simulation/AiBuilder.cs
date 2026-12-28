using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>
    /// A good the country's market supplies less than this share of is one a country nobody
    /// plays builds for, at peace and with nothing more pressing to build.
    /// </summary>
    public float AiBuildShortage { get; set; } = 0.9f;

    /// <summary>How many of the worst shortages it looks at before it settles for civilian industry.</summary>
    public int AiBuildShortagesConsidered { get; set; } = 3;

    /// <summary>The deposit a region must hold of a good before a country opens a mine there for it.</summary>
    public float AiMineDeposit { get; set; } = 0.5f;

    /// <summary>
    /// A good the whole world makes this many times what it wants is one a country short of it
    /// buys rather than builds for: its shortage is a trade route, not a missing factory.
    /// </summary>
    public float AiBuildWorldGlut { get; set; } = 1.4f;

    /// <summary>
    /// A country whose buildings already ask for more hands than it has - it fills less than
    /// this share of its jobs - builds for its shortages but puts up no factory just to have
    /// one. 0: civilian industry whatever the labour, as before.
    /// </summary>
    public float AiBuildLabourFloor { get; set; } = 0.95f;
}

/// <summary>
/// What a country nobody plays builds when it is at peace and has nothing more pressing to
/// build - no congested supply lines, a literate people, a decent standard of living.
///
/// It used to build civilian industry, always: the AI put up five kinds of building out of
/// seventeen, and never a mine, a power plant, a refinery or a port, whatever its market was
/// short of and whatever lay in its ground. Now it looks at its market's worst shortages, finds
/// the buildings whose recipes make that good (<see cref="ProductionChains.RolesOf"/>, so a
/// chain a mod adds is found the same way), the specialist first - the building that makes the
/// fewest different goods - and builds the first that can go somewhere:
///
/// - a mine where the deposit of that good is richest, for the mines already there;
/// - anything else in the biggest region with fewest of it, as before - where water allows.
///
/// With no shortage worth building for, it builds civilian industry, as it always did.
/// </summary>
public static partial class AiBuilder
{
    /// <summary>What each kind of building has been chosen for, for the bench.</summary>
    public static readonly Dictionary<BuildingKind, int> Chosen = new();

    [ThreadStatic] private static List<Commodity> _makes;
    [ThreadStatic] private static List<Commodity> _uses;
    [ThreadStatic] private static List<(Commodity Good, float Weight)> _shortages;
    [ThreadStatic] private static Dictionary<Commodity, List<Producer>> _producers;
    [ThreadStatic] private static int _catalogue;
    [ThreadStatic] private static Pipeline _pipeline;
    [ThreadStatic] private static List<(Commodity Good, float Amount)> _extraOutput;
    [ThreadStatic] private static List<(Commodity Good, float Amount)> _extraInputs;
    [ThreadStatic] private static List<Commodity> _extraNeeds;

    private static List<Commodity> Makes => _makes ??= new();
    private static List<Commodity> Uses => _uses ??= new();
    private static List<(Commodity Good, float Weight)> Shortages => _shortages ??= new();
    private readonly record struct Producer(BuildingKind Kind, int Goods, bool AlsoConsumes);

    // The recipe catalogue is common to every country. Rebuild this index on a
    // catalogue reload, but evaluate availability for the actual country below.
    private static Dictionary<Commodity, List<Producer>> Producers(Campaign campaign)
    {
        bool secondary = ProductionChains.Secondary(campaign);
        int version = ProductionChains.VersionFor(secondary);
        if (_producers is not null && _catalogue == version) return _producers;
        var index = new Dictionary<Commodity, List<Producer>>();
        foreach (var building in BuildingCatalog.All)
        {
            ProductionChains.RolesOf(building, Makes, Uses, primaryOnly: true, secondary: secondary);
            foreach (var good in Makes)
            {
                if (!index.TryGetValue(good, out var producers)) index[good] = producers = new();
                producers.Add(new(building, Makes.Count, Uses.Contains(good)));
            }
        }
        foreach (var list in index.Values)
            list.Sort((a, b) => a.Goods != b.Goods ? a.Goods.CompareTo(b.Goods) : a.Kind.CompareTo(b.Kind));
        _catalogue = version;
        return _producers = index;
    }

    // Scratch lives only for one cabinet review. A project does not produce
    // anything yet, but it does answer the same request at the same location.
    internal sealed class Pipeline
    {
        private readonly HashSet<(int Region, BuildingKind Kind)> _sites = new();
        private readonly HashSet<BuildingKind> _kinds = new();
        internal int Count { get; private set; }
        internal bool Has(BuildingKind kind) => _kinds.Contains(kind);
        internal bool Has(int region, BuildingKind kind) => _sites.Contains((region, kind));
        internal void Reset()
        {
            _sites.Clear();
            _kinds.Clear();
            Count = 0;
        }
        internal void Add(ConstructionProject project)
        {
            _sites.Add((project.StateMapIndex, project.Building));
            _kinds.Add(project.Building);
            Count++;
        }
    }

    internal static Pipeline Pending(Campaign campaign, Nation nation)
    {
        var pipeline = _pipeline ??= new();
        pipeline.Reset();
        if (AiStatecraft.TryGetConstructionForNation(campaign, nation.Id, out var local))
        {
            if (local is not null)
                foreach (var p in local) pipeline.Add(p);
        }
        else
            foreach (var p in campaign.Construction)
                if (p.NationId == nation.Id) pipeline.Add(p);
        return pipeline;
    }

    public static bool Choose(Campaign campaign, Nation nation, ScenarioState[] states,
        out BuildingKind kind, out ScenarioState where) =>
        Choose(campaign, nation, states, Pending(campaign, nation), out kind, out where);

    internal static bool Choose(Campaign campaign, Nation nation, ScenarioState[] states, Pipeline pending,
        out BuildingKind kind, out ScenarioState where)
    {
        kind = BuildingKind.CivilianIndustry;
        where = null;
        var defines = campaign.Defines;

        // The worst shortages first, by what the unmet part is worth.
        Shortages.Clear();
        foreach (var quote in nation.Market.Values)
        {
            if (quote.Demand <= 0.05f || quote.Satisfaction >= defines.AiBuildShortage) continue;
            // Twenty-eight countries short of coal while the world mined six times what it burned
            // each opened mines of their own, and the glut fed on itself for five years.
            if (WorldRatio(campaign, quote.Commodity) > defines.AiBuildWorldGlut) continue;
            Shortages.Add((quote.Commodity, (1f - quote.Satisfaction) * quote.Demand * MathF.Max(0.01f, quote.Price)));
        }
        Shortages.Sort((a, b) => b.Weight != a.Weight ? b.Weight.CompareTo(a.Weight) : a.Good.CompareTo(b.Good));
        if (defines.AiBuildExportMines &&
            ExportMine(campaign, nation, states, pending, Shortages.Count == 0 ? 0 : Shortages[0].Weight) is { } mine)
        {
            kind = BuildingKind.ExtractionIndustry;
            where = mine;
            Chosen[kind] = Chosen.GetValueOrDefault(kind) + 1;
            return true;
        }
        if (Shortages.Count == 0) return false;

        var producers = Producers(campaign);
        var considered = Math.Min(Shortages.Count, Math.Max(1, defines.AiBuildShortagesConsidered));
        for (var index = 0; index < considered; index++)
        {
            var good = Shortages[index].Good;

            // Of the buildings that make it, the specialist first: a power plant for energy
            // rather than a mine whose coal might become some, an electronics plant for
            // electronics rather than the civilian industry that makes a little of everything.
            if (!producers.TryGetValue(good, out var choices)) continue;
            foreach (var (candidate, _, alsoConsumes) in choices)
            {
                if (nation.EmployedShare < defines.AiBuildLabourFloor && pending.Has(candidate)) continue;
                if (BuildingRules.Refusal(campaign, nation, candidate).Length > 0) continue;
                var target = candidate == BuildingKind.ExtractionIndustry
                    ? RichestFor(campaign, states, good, pending)
                    : Biggest(campaign, states, candidate, good, alsoConsumes, pending);
                if (target is null) continue;
                if (alsoConsumes && !(ProductionChains.ShortageRelief(campaign, nation, target, candidate, good) > 0d))
                    continue;
                if (BuildingCatalog.Get(candidate).AiCheckInputCosts &&
                    !CoversScarceInputs(campaign, nation, target, candidate)) continue;
                kind = candidate;
                where = target;
                Chosen[kind] = Chosen.GetValueOrDefault(kind) + 1;
                return true;
            }
        }
        return false;
    }

    // The market can sell a replacement for imports at home. Do not assume all
    // excess production will sell abroad while the plant's own inputs are short.
    internal static bool CoversScarceInputs(Campaign campaign, Nation nation, ScenarioState state, BuildingKind kind)
    {
        // Marginal clears these before every use. Keep the full amounts even
        // for small sites, where UI rounding would hide part of the bill.
        var makes = _extraOutput ??= new();
        var uses = _extraInputs ??= new();
        var needs = _extraNeeds ??= new();
        var factor = MarketSystem.RegionOutputFactor(campaign, nation, state);
        float gross = ProductionChains.Marginal(nation, state, kind, factor, makes, uses, needs, unfiltered: true, secondary: ProductionChains.Secondary(campaign), preview: campaign);
        if (campaign.HistoricalEra is { Continuous: true } era)
            HistoricalMarkets.Project(era, nation, gross, makes, uses, needs, unfiltered: true);
        double cost = 0, sales = 0;
        bool shortOfInputs = false;
        foreach (var (good, amount) in uses)
        {
            if (amount <= 0f || !nation.Market.TryGetValue(good, out var q)) continue;
            shortOfInputs |= q.Demand > 0f && q.Satisfaction < campaign.Defines.AiBuildShortage;
            cost += (double)amount * q.Price;
        }
        if (!shortOfInputs) return true;
        foreach (var (good, amount) in makes)
            if (amount > 0f && nation.Market.TryGetValue(good, out var q))
                sales += (double)MathF.Min(amount, MathF.Max(0f, q.Demand - q.Made)) * q.Price;
        return sales > cost;
    }

    /// <summary>
    /// Whether the country is short of anything an arms factory makes. A country at war built
    /// one every month whatever its arsenals held: in five years the world made four times the
    /// missiles, tanks and aircraft it wanted.
    /// </summary>
    public static bool ShortOfArms(Campaign campaign, Nation nation)
    {
        ProductionChains.RolesOf(BuildingKind.ArmsIndustry, Makes, Uses, primaryOnly: true, secondary: ProductionChains.Secondary(campaign));
        foreach (var good in Makes)
            if (nation.Market.TryGetValue(good, out var quote) && quote.Demand > 0.05f &&
                quote.Satisfaction < campaign.Defines.AiBuildShortage &&
                WorldRatio(campaign, good) <= campaign.Defines.AiBuildWorldGlut)
                return true;
        return false;
    }

    /// <summary>What the world makes of a good for each unit it wants.</summary>
    internal static float WorldRatio(Campaign campaign, Commodity good)
    {
        if (AiStatecraft.TryGetWorldRatio(campaign, good, out var cached)) return cached;
        var (production, demand) = SumMarket(campaign, good);
        return demand <= 0.001f ? float.MaxValue : production / demand;
    }

    private static (float Prod, float Dem) SumMarket(Campaign campaign, Commodity good)
    {
        var production = 0f;
        var demand = 0f;
        var nations = campaign.Nations;
        for (var i = 0; i < nations.Count; i++)
        {
            if (!nations[i].Market.TryGetValue(good, out var quote)) continue;
            production += quote.Production;
            demand += quote.Demand;
        }
        return (production, demand);
    }

    /// <summary>The region whose deposit of this good is richest for the mines it already has.</summary>
    private static ScenarioState RichestFor(Campaign campaign, ScenarioState[] states, Commodity good, Pipeline pending)
    {
        ScenarioState best = null;
        var bestScore = 0f;
        foreach (var state in states)
        {
            var deposit = state.ResourceDeposits.GetValueOrDefault(good);
            if (deposit < campaign.Defines.AiMineDeposit) continue;
            if (pending.Has(state.MapIndex, BuildingKind.ExtractionIndustry) || LakeRegions.IsWaterState(state)) continue;
            if (Waterfront.Refusal(campaign, state.MapIndex, BuildingKind.ExtractionIndustry).Length > 0) continue;
            var score = deposit / (1f + state.Buildings.GetValueOrDefault(BuildingKind.ExtractionIndustry));
            if (score <= bestScore) continue;
            bestScore = score;
            best = state;
        }
        return best;
    }

    /// <summary>The biggest region with fewest of these, where the building may stand at all.</summary>
    private static ScenarioState Biggest(Campaign campaign, ScenarioState[] states, BuildingKind kind,
        Commodity good, bool alsoConsumes, Pipeline pending)
    {
        ScenarioState best = null;
        var bestScore = float.MinValue;
        var bestDeposit = 0f;
        foreach (var state in states)
        {
            if (pending.Has(state.MapIndex, kind) || LakeRegions.IsWaterState(state)) continue;
            if (Waterfront.Refusal(campaign, state.MapIndex, kind).Length > 0) continue;
            // A grain farm can consume more grain than it grows. Test relief at
            // the strongest local deposit before falling back to another good.
            var deposit = alsoConsumes ? state.ResourceDeposits.GetValueOrDefault(good) : 0f;
            var score = state.Population / 1_000_000f - state.Buildings.GetValueOrDefault(kind) * campaign.Defines.AiBuildSaturation;
            if (deposit < bestDeposit || (deposit == bestDeposit && score <= bestScore)) continue;
            bestDeposit = deposit;
            bestScore = score;
            best = state;
        }
        return best;
    }
}
