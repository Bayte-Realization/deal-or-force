using System;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce;

/// <summary>
/// UI estimator for regional building Return On Investment (weekly value-added, jobs, bottleneck note,
/// and payback duration), worded from <see cref="ConstructionRoiEstimate.Evaluate"/>.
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

        // The simulation's own estimator (net value-added after intermediate burn, services, upkeep,
        // diminishing returns and adaptive staffing) is the only formula; this class only words it.
        var def = BuildingCatalog.Get(kind);
        var target = state ?? world.StatesOf(nation).FirstOrDefault(s => !LakeRegions.IsWaterState(s));
        var roi = ConstructionRoiEstimate.Evaluate(world, nation, target, kind);
        var cost = MathF.Max(0.001f, target is not null ? roi.ConstructionCost : ConstructionCost.Of(world, nation, kind));
        var jobsCount = target is not null ? roi.JobsCreatedPeople : (long)MathF.Max(0f, def.Jobs * 1_000_000f);
        var netWeekly = float.IsFinite(roi.WeeklyValueAddedDelta) ? roi.WeeklyValueAddedDelta : 0f;
        var bottleneck = roi.HasBottleneck ? roi.BottleneckNote : "";

        if (netWeekly > 0.0005f)
        {
            var annualValue = netWeekly * 52f;
            var paybackYears = Math.Clamp(float.IsFinite(roi.PaybackYears) ? roi.PaybackYears : cost / annualValue, 0.1f, 99.9f);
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
