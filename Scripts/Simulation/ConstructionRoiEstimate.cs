using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>
/// Immutable construction return-on-investment evaluation for UI tooltips and build lists.
/// Returned by <see cref="ConstructionRoiEstimate.Evaluate"/>.
/// </summary>
public readonly record struct ConstructionRoiResult(
    BuildingKind Building,
    float ConstructionCost,
    int ExpectedDays,
    float WeeklyValueAddedDelta,
    float WeeklyCommodityValueAddedDelta,
    float WeeklyServicesValueAddedDelta,
    float WeeklyUpkeepCost,
    float JobsCreated,
    float PaybackYears,
    float DiminishingReturnsFactor,
    string BottleneckNote,
    bool HasBottleneck)
{
    public long JobsCreatedPeople => (long)MathF.Round(MathF.Max(0f, JobsCreated) * 1_000_000f);
}

/// <summary>
/// Read-only estimator answering what one additional building in a region would yield per week:
/// net weekly value-added delta ($B/week), jobs created (millions), primary bottleneck note, and payback years.
/// Strictly read-only: never mutates <see cref="Campaign"/>, <see cref="Nation"/>, or <see cref="ScenarioState"/>.
/// </summary>
public static class ConstructionRoiEstimate
{
    public static ConstructionRoiResult Evaluate(Campaign campaign, Nation nation, ScenarioState state, BuildingKind kind)
    {
        if (campaign is null || nation is null || state is null)
            return new ConstructionRoiResult(kind, 0f, 0, 0f, 0f, 0f, 0f, 0f, float.PositiveInfinity, 1f, "", false);

        var cost = Simulation.ConstructionCost.Of(campaign, nation, state, kind);
        var expectedDays = Simulation.ConstructionCost.ExpectedDays(campaign, nation, kind);
        var def = BuildingCatalog.Get(kind);
        var scale = nation.OutputScale > 0f && float.IsFinite(nation.OutputScale) ? nation.OutputScale : 1f;

        var outputFactor = MarketSystem.RegionOutputFactor(campaign, nation, state);
        var makes = new List<(Commodity Good, float Amount)>();
        var uses = new List<(Commodity Good, float Amount)>();
        var needs = new List<Commodity>();
        var marginalGrossCommodity = BuildingEraPresentation.Marginal(campaign, nation, state, kind, outputFactor, makes, uses, needs);
        var marginalIntermediateBurn = ProductionChains.MarginalIntermediateBurn(nation, state, kind, outputFactor, ProductionChains.Secondary(campaign));

        var beforeGross = MathF.Max(0f, state.RegionalOutputValue);
        var beforeBurn = MathF.Max(0f, state.RegionalIntermediateBurn);
        var netCommodityBefore = EconomyValueAdded.SmoothNetCommodityValueAdded(beforeGross, beforeBurn, campaign.Defines);
        var netCommodityAfter = EconomyValueAdded.SmoothNetCommodityValueAdded(
            beforeGross + MathF.Max(0f, marginalGrossCommodity),
            beforeBurn + MathF.Max(0f, marginalIntermediateBurn),
            campaign.Defines);
        var commodityVaDelta = (netCommodityAfter - netCommodityBefore) * scale;

        var servicesBefore = EconomyValueAdded.RegionServicesValueAdded(campaign, nation, state);
        var servicesAfter = EconomyValueAdded.RegionServicesValueAdded(campaign, nation, state, kind, out var localStaffing);
        var servicesVaDelta = (servicesAfter - servicesBefore) * scale;

        var existing = state.Buildings.GetValueOrDefault(kind);
        var upkeepBefore = EconomyValueAdded.BuildingWeeklyUpkeepOutputUnits(campaign, nation, state, kind, existing);
        var upkeepAfter = EconomyValueAdded.BuildingWeeklyUpkeepOutputUnits(campaign, nation, state, kind, existing + 1);
        var weeklyUpkeep = MathF.Max(0f, upkeepAfter - upkeepBefore) * scale;

        var weeklyVaDelta = commodityVaDelta + servicesVaDelta - weeklyUpkeep * 0.35f;
        var diminishingFactor = EconomyValueAdded.MarginalBuildingFactor(state, kind, existing, campaign.Defines);
        var jobsCreated = EconomyValueAdded.AdaptiveStaffingJobs(campaign, nation, state, def.Jobs);

        var annualNet = weeklyVaDelta * 52f;
        var paybackYears = annualNet > 1e-5f && cost > 0f
            ? MathF.Min(999f, cost / annualNet)
            : float.PositiveInfinity;

        var bottleneck = DetectBottleneck(campaign, nation, state, kind, def, uses, needs, jobsCreated, localStaffing, diminishingFactor);

        return new ConstructionRoiResult(
            Building: kind,
            ConstructionCost: cost,
            ExpectedDays: expectedDays,
            WeeklyValueAddedDelta: weeklyVaDelta,
            WeeklyCommodityValueAddedDelta: commodityVaDelta,
            WeeklyServicesValueAddedDelta: servicesVaDelta,
            WeeklyUpkeepCost: weeklyUpkeep,
            JobsCreated: jobsCreated,
            PaybackYears: paybackYears,
            DiminishingReturnsFactor: diminishingFactor,
            BottleneckNote: bottleneck,
            HasBottleneck: !string.IsNullOrEmpty(bottleneck));
    }

    private static string DetectBottleneck(
        Campaign campaign,
        Nation nation,
        ScenarioState state,
        BuildingKind kind,
        BuildingDefinition def,
        List<(Commodity Good, float Amount)> uses,
        List<Commodity> needs,
        float jobsCreated,
        float localStaffing,
        float diminishingFactor)
    {
        if (def.NeedsWater && Waterfront.Yield(campaign, state.MapIndex, kind) < 0.25f)
            return Loc.Get("roi.bottleneck.no_water");

        if (state.WarDamage >= 0.35f)
            return Loc.Get("roi.bottleneck.war_damage");

        var worstSat = 1f;
        Commodity? scarceGood = null;
        for (var i = 0; i < needs.Count; i++)
        {
            if (nation.Market.TryGetValue(needs[i], out var q) && q.Satisfaction < worstSat)
            {
                worstSat = q.Satisfaction;
                scarceGood = needs[i];
            }
        }
        for (var i = 0; i < uses.Count; i++)
        {
            if (nation.Market.TryGetValue(uses[i].Good, out var q) && q.Satisfaction < worstSat)
            {
                worstSat = q.Satisfaction;
                scarceGood = uses[i].Good;
            }
        }
        if (scarceGood is { } missing && worstSat < 0.72f)
            return Loc.Format("roi.bottleneck.input_shortage", BuildingEraPresentation.GoodName(campaign, missing));

        if (jobsCreated > 0f && (localStaffing < 0.72f || nation.EmployedShare is > 0f and < 0.72f))
            return Loc.Get("roi.bottleneck.labour_shortage");

        if (diminishingFactor < 0.78f)
            return Loc.Get("roi.bottleneck.overstacked");

        return "";
    }
}
