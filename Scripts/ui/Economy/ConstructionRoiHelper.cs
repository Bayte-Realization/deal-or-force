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
    internal static string Standing(Campaign world, Nation nation, ScenarioState state, BuildingKind kind, int levels)
    {
        var jobs = levels > 0 ? BuildingEraPresentation.InstalledJobs(world, nation, state, kind) : 0L;
        return jobs > 0 ? Loc.Format("works.staff.standing", levels, Fmt.People(jobs))
            : Loc.Format("works.staff.level", levels);
    }

    internal static (string Added, string Brief, string Detail) Jobs(Campaign world, Nation nation, ScenarioState state, BuildingKind kind)
    {
        var posts = BuildingEraPresentation.PreviewJobs(world, nation, state, kind);
        if (posts.Added <= 0) return ("", "", "");
        string count = Fmt.PeopleExact(posts.Added);
        string added = Loc.Format("works.staff.add", count);
        string brief = added, detail = Loc.Format("works.staff.next", count);
        if (posts.Filled is long filled && posts.Unemployed is long available)
        {
            if (filled < posts.Added)
                brief = Loc.Format("works.staff.fill", count, Fmt.PeopleExact(filled));
            detail += "\n  " + Loc.Format("works.staff.estimate", Fmt.PeopleExact(filled), Fmt.PeopleExact(available));
        }
        if (posts.Installed > 0)
            detail = Loc.Format("works.staff.total", Fmt.PeopleExact(posts.Installed)) + "\n  " + detail;
        return (added, brief, detail);
    }

    internal static string BatchTip(ConstructionCost.SitePrice price, int requested, int slots, Nation nation)
    {
        var count = price.Admitted(Math.Min(requested, slots), nation.Treasury);
        return count == 0 ? "" : Loc.Format("works.batch.total", count, Fmt.Money(price.Total(count))) + LocalWorks(price);
    }

    internal static string LocalWorks(ConstructionCost.SitePrice price, bool brief = false)
    {
        string size = price.LevelSize is > 0f and < 1f
            ? "\n" + Loc.Format(brief ? "works.size.short" : "works.size.detail", Fmt.Number(100f * price.LevelSize, "0.###")) : "";
        return price.LocalContribution <= 0 ? size : size + "\n" + Loc.Format(brief ? "works.first.short" : "works.first.detail",
            Fmt.Money(price.LocalContribution), Fmt.Money(price.Standard), Fmt.Money(price.Cost)) +
            (!brief && size.Length > 0 ? "\n" + Loc.Get("works.size.founding") : "");
    }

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
        var target = state ?? world.StatesOf(nation).FirstOrDefault(s => !LakeRegions.IsWaterState(s));
        var roi = ConstructionRoiEstimate.Evaluate(world, nation, target, kind);
        var cost = MathF.Max(0.001f, target is not null ? roi.ConstructionCost : ConstructionCost.Of(world, nation, kind));
        var jobsCount = target is not null ? roi.JobsCreatedPeople : 0L;
        var netWeekly = float.IsFinite(roi.WeeklyValueAddedDelta) ? roi.WeeklyValueAddedDelta : 0f;
        var bottleneck = roi.HasBottleneck ? roi.BottleneckNote : "";
        // The standard ROI holds existing plants at their old staffing. Do not
        // promise a payback while most workers must leave other sites to fill it.
        if (kind == BuildingKind.CivilianIndustry && target is not null &&
            CivilianSites.OrderSize(world, nation, target, kind) < 1f && MarketSystem.HasHouseholdJobs(world, target))
        {
            var staff = MarketSystem.StaffRegion(world, target, kind, nation);
            if (staff.PlantCoverage < .72f) return WorkshopRisk(world, nation, target, jobsCount, staff, bottleneck);
        }
        if (roi.DemandCoverage is < .60f && roi.WeeklyCommodityValueAddedDelta > roi.WeeklyServicesValueAddedDelta)
        {
            string share = Fmt.Percent(roi.DemandCoverage.Value);
            string risk = Loc.Format("works.sales.low", share);
            var details = Loc.Format("works.staff.sales", share);
            if (bottleneck.Length != 0) details += "\n" + bottleneck;
            return new RoiSummary(false, 0f, 0f, float.PositiveInfinity, jobsCount, risk, risk, details);
        }

        if (netWeekly > 0.0005f)
        {
            var annualValue = netWeekly * 52f;
            var paybackYears = Math.Clamp(float.IsFinite(roi.PaybackYears) ? roi.PaybackYears : cost / annualValue, 0.1f, 99.9f);
            var roiPct = Math.Clamp(annualValue / cost, 0f, 9.99f);
            var compact = string.IsNullOrEmpty(bottleneck)
                ? Loc.Format("ui.build.roi.compact_fmt", Fmt.Money(netWeekly), Fmt.Number(paybackYears, "0.0"))
                : Loc.Format("ui.build.roi.compact_warn_fmt", Fmt.Money(netWeekly), Fmt.Number(paybackYears, "0.0"), bottleneck);
            var tip = Loc.Format("works.staff.return",
                Fmt.Money(netWeekly), Fmt.Percent(roiPct), Fmt.Number(paybackYears, "0.0"))
                + (string.IsNullOrEmpty(bottleneck) ? "" : "\n" + bottleneck);
            return new RoiSummary(true, netWeekly, roiPct, paybackYears, jobsCount, bottleneck, compact, tip);
        }

        // The effect line already explains the building and its posts.
        return new RoiSummary(false, 0f, 0f, 0f, jobsCount, bottleneck, bottleneck, bottleneck);
    }

    private static RoiSummary WorkshopRisk(Campaign world, Nation nation, ScenarioState target, long jobs,
        MarketSystem.RegionStaffing staff, string bottleneck)
    {
        string share = Fmt.Percent(staff.PlantCoverage);
        string risk = Loc.Format("works.staff.workshop", Fmt.PeopleExact(BuildingEraPresentation.Unemployed(staff)), share);
        string details = Loc.Format("works.size.staff", share);
        string compact = risk;
        if (LabourSavingMethod(world, nation, target) is { } option)
        {
            var active = ProductionMethods.ActiveFor(nation, option.Building);
            string name = Loc.Get(option.Name);
            string fewer = Fmt.Percent(1f - option.JobsMultiplier / (active?.JobsMultiplier ?? 1f));
            compact += "\n" + Loc.Format("works.size.method", name, fewer);
            details += "\n" + Loc.Format("works.size.method.detail", Loc.Get("wave6.ui.pm.heading"), name, fewer);
            var inputs = option.ExtraInputs.Select(input => input.Good);
            if (option.EnergyMultiplier > (active?.EnergyMultiplier ?? 1f)) inputs = inputs.Append(Commodity.Energy);
            string goods = string.Join(", ", inputs.Distinct().Select(good => BuildingEraPresentation.GoodName(world, good)));
            if (goods.Length > 0) details += "\n" + Loc.Format("works.size.inputs", goods);
        }
        if (bottleneck.Length != 0 && bottleneck != Loc.Get("roi.bottleneck.labour_shortage")) details += "\n" + bottleneck;
        return new RoiSummary(false, 0f, 0f, float.PositiveInfinity, jobs, risk, compact, details);
    }

    // Match the production screen: only methods available to this country on
    // building classes it already operates. Never switch one from a preview.
    internal static ProductionMethodDefinition LabourSavingMethod(Campaign world, Nation nation, ScenarioState region)
    {
        ProductionMethodDefinition best = null;
        float gain = 0f;
        foreach (var kind in Enum.GetValues<BuildingKind>())
        {
            if (!region.Buildings.TryGetValue(kind, out int levels) || levels <= 0) continue;
            var options = ProductionMethods.ForBuilding(kind);
            if (options.Count <= 1) continue;
            float current = ProductionMethods.ActiveFor(nation, kind)?.JobsMultiplier ?? 1f;
            float posts = EconomyValueAdded.EffectiveBuildingUnits(region, kind, levels, world.Defines) * BuildingCatalog.Get(kind).Jobs;
            foreach (var option in options)
            {
                float saved = posts * (current - option.JobsMultiplier);
                if (saved <= gain || !ProductionMethods.CanUse(world, nation, option, out _)) continue;
                best = option;
                gain = saved;
            }
        }
        return best;
    }
}
