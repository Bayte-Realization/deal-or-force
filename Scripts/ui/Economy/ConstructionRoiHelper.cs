using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce;

/// <summary>
/// UI estimator for regional building Return On Investment (weekly value-added, jobs, bottleneck note,
/// and payback duration). Ready to delegate cleanly to Track C's ConstructionRoiEstimate.Evaluate in Wave 2.
/// </summary>
internal static class ConstructionRoiHelper
{
    public sealed record RoiSummary(
        bool HasMarketValue,
        float WeeklyValueAdded,
        float AnnualReturnRate,
        float PaybackYears,
        long Jobs,
        string BottleneckNote,
        string CompactLine,
        string DetailedTip);

    public static RoiSummary Evaluate(Campaign world, Nation nation, ScenarioState state, BuildingKind kind)
    {
        if (world is null || nation is null)
            return new RoiSummary(false, 0f, 0f, 0f, 0, "", "", "");

        // WAVE2_HOOK: ConstructionRoiEstimate.Evaluate(world, nation, state, kind) — swap to Track C's simulation ROI evaluator when merged
        var def = BuildingCatalog.Get(kind);
        var target = state ?? world.StatesOf(nation).FirstOrDefault(s => !LakeRegions.IsWaterState(s));
        var cost = MathF.Max(0.001f, ConstructionCost.Of(world, nation, kind));
        var jobsCount = (long)MathF.Max(0f, def.Jobs * 1_000_000f);

        var makes = new List<(Commodity Good, float Amount)>(6);
        var uses = new List<(Commodity Good, float Amount)>(6);
        var needs = new List<Commodity>(4);
        if (target is not null)
        {
            var factor = MarketSystem.RegionOutputFactor(world, nation, target);
            ProductionChains.Marginal(nation, target, kind, factor, makes, uses, needs);
        }

        var outputValue = 0f;
        foreach (var (good, amount) in makes)
            if (nation.Market.TryGetValue(good, out var quote))
                outputValue += amount * MathF.Max(0f, quote.Price);

        var inputValue = 0f;
        Commodity? worstShortage = needs.Count > 0 ? needs[0] : null;
        var worstSat = 1f;
        foreach (var (good, amount) in uses)
        {
            if (nation.Market.TryGetValue(good, out var quote))
            {
                inputValue += amount * MathF.Max(0f, quote.Price);
                if (quote.IsShortage && quote.Satisfaction < worstSat)
                {
                    worstSat = quote.Satisfaction;
                    worstShortage = good;
                }
            }
        }

        var scale = nation.OutputScale > 0f ? nation.OutputScale : 1f;
        var netWeekly = (outputValue - inputValue) * scale;
        var bottleneck = worstShortage is { } bad
            ? Loc.Format("ui.build.roi.bottleneck_fmt", Loc.Get(CommodityCatalog.Get(bad).Name))
            : "";

        if (netWeekly > 0.0005f)
        {
            var annualValue = netWeekly * 52f;
            var paybackYears = Math.Clamp(cost / annualValue, 0.1f, 99.9f);
            var roiPct = Math.Clamp(annualValue / cost, 0f, 9.99f);
            var compact = string.IsNullOrEmpty(bottleneck)
                ? Loc.Format("ui.build.roi.compact_fmt", Fmt.Money(netWeekly), Fmt.Number(paybackYears, "0.0"))
                : Loc.Format("ui.build.roi.compact_warn_fmt", Fmt.Money(netWeekly), Fmt.Number(paybackYears, "0.0"), bottleneck);
            var tip = Loc.Format("ui.build.roi.tip_fmt",
                Fmt.MoneyExact(netWeekly), Fmt.Percent(roiPct), Fmt.Number(paybackYears, "0.0"),
                jobsCount > 0 ? Fmt.People(jobsCount) : Loc.Get("none"))
                + (string.IsNullOrEmpty(bottleneck) ? "" : "\n" + bottleneck);
            return new RoiSummary(true, netWeekly, roiPct, paybackYears, jobsCount, bottleneck, compact, tip);
        }

        var qualCompact = jobsCount > 0
            ? Loc.Format("ui.build.roi.civic_jobs_fmt", Fmt.People(jobsCount))
            : Loc.Get("ui.build.roi.civic_strategic");
        var qualTip = jobsCount > 0
            ? Loc.Format("ui.build.roi.civic_tip_fmt", Fmt.People(jobsCount), Loc.Get(def.Description))
            : Loc.Get(def.Description);
        return new RoiSummary(false, 0f, 0f, 0f, jobsCount, bottleneck, qualCompact, qualTip);
    }
}
