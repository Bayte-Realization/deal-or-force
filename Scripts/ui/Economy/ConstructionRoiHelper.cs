using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce;

internal readonly record struct RegionalBuildSite(Campaign World, Nation Owner, ScenarioState State)
{
    public string BuildHint(bool observer, (string Admission, string Rule) refusal)
    {
        if (observer) return Loc.Get("blocked.build.observer");
        if (State is null) return Loc.Get("blocked.build.land");
        if (refusal.Admission == Loc.Get("Select an owned region.") || refusal.Admission == Loc.Get("Buildings need a land region."))
            return Loc.Get("blocked.build.land");
        if (!World.FeatureEnabled("construction")) return Loc.Get("blocked.build.scenario");
        if (refusal.Rule.Length > 0) return Loc.Get("blocked.build.rules");
        return refusal.Admission == Loc.Get("The treasury cannot start it.") ? Loc.Get("blocked.build.funds") : Loc.Get("blocked.build.queue");
    }
}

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
        var (count, total) = BatchOrder(price, Math.Min(requested, slots), nation);
        return count == 0 ? "" : total + LocalWorks(price);
    }

    // One project fits. Check the queue and the price of further projects independently.
    internal static (string Total, IReadOnlyList<BlockedActionHelp.Issue> Issues) ExplainBatch(
        RegionalBuildSite site, ConstructionCost.SitePrice quote, int slots)
    {
        var issues = new List<BlockedActionHelp.Issue>(2);
        var one = Loc.Format("shell.ws.build.build_one_tip_fmt", site.State.DisplayName, SiteMoney(quote.Cost));
        if (slots < 2)
            issues.Add(new(Loc.Format("Queue up to {0} at once; the national limit leaves room for {1}.", 3, slots), one));
        if (quote.Admitted(3, site.Owner.Treasury) < 2)
            issues.Add(new(Loc.Get("The treasury cannot start it."), slots < 2 ? Loc.Get("blocked.build.funds") : one));
        return (Loc.Format("works.batch.total", 3, SiteMoney(quote.Total(3))), issues);
    }

    internal static (int Count, string Total) BatchOrder(ConstructionCost.SitePrice price, int limit, Nation nation)
    {
        var count = price.Admitted(limit, nation.Treasury);
        return (count, count == 0 ? "" : Loc.Format("works.batch.total", count, SiteMoney(price.Total(count))));
    }

    // The compact money formatter rounds sums up to $500 to zero.
    internal static string SiteMoney(float value) =>
        value is > 0f and <= .0000005f ? Fmt.ContractMoney(value) : Fmt.Money(value);

    internal static string LocalWorks(ConstructionCost.SitePrice price, bool brief = false)
    {
        string size = CapacityLine(price, brief);
        if (price.LocalContribution <= 0) return size;
        return size + "\n" + Loc.Format(brief ? "works.first.short" : "works.first.detail",
            SiteMoney(price.LocalContribution), SiteMoney(price.Standard), SiteMoney(price.Cost)) +
            (!brief && size.Length > 0 ? "\n" + Loc.Get("works.size.founding") : "");
    }

    private static string CapacityLine(ConstructionCost.SitePrice price, bool brief)
    {
        if (price.LevelSize is not (> 0f and < 1f)) return "";
        var key = brief ? "works.size.short" : "works.size.detail";
        return "\n" + Loc.Format(key, Fmt.Number(100f * price.LevelSize, "0.###"));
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
        var jobsCount = target is not null ? roi.JobsCreatedPeople : 0L;
        var bottleneck = roi.HasBottleneck ? roi.BottleneckNote : "";
        var site = new RegionalBuildSite(world, nation, target);
        if (WorkshopShortage(site, kind) is { } staff)
            return WorkshopRisk(site, jobsCount, staff, bottleneck);
        if (roi.DemandCoverage is < .60f && roi.WeeklyCommodityValueAddedDelta > roi.WeeklyServicesValueAddedDelta)
            return DemandRisk(roi.DemandCoverage.Value);
        return ReturnEstimate();

        RoiSummary DemandRisk(float coverage)
        {
            string share = Fmt.Percent(coverage);
            string risk = Loc.Format("works.sales.low", share);
            var details = Loc.Format("works.staff.sales", share);
            if (bottleneck.Length != 0) details += "\n" + bottleneck;
            return new RoiSummary(false, 0f, 0f, float.PositiveInfinity, jobsCount, risk, risk, details);
        }

        RoiSummary ReturnEstimate()
        {
            // The simulation decides whether the new site pays back. Its quote already
            // includes any one-off local contribution and the current workshop size.
            if (AnnualReturn(roi) is not { } rate)
                return new RoiSummary(false, 0f, 0f, 0f, jobsCount, bottleneck, bottleneck, bottleneck);
            var weekly = SiteMoney(roi.WeeklyValueAddedDelta);
            var years = Fmt.Number(roi.PaybackYears, roi.PaybackYears < .1f ? "0.0###" : "0.0");
            var compact = string.IsNullOrEmpty(bottleneck)
                ? Loc.Format("ui.build.roi.compact_fmt", weekly, years)
                : Loc.Format("ui.build.roi.compact_warn_fmt", weekly, years, bottleneck);
            var tip = Loc.Format("works.staff.return", weekly, Fmt.Percent(rate), years)
                + (string.IsNullOrEmpty(bottleneck) ? "" : "\n" + bottleneck);
            return new RoiSummary(true, roi.WeeklyValueAddedDelta, rate, roi.PaybackYears, jobsCount, bottleneck, compact, tip);
        }
    }

    private static float? AnnualReturn(in ConstructionRoiResult roi)
    {
        if (!float.IsFinite(roi.PaybackYears) || roi.PaybackYears <= 0f) return null;
        var rate = roi.WeeklyValueAddedDelta * 52f / roi.ConstructionCost;
        return rate > 0f && float.IsFinite(rate) ? rate : null;
    }

    // The standard ROI holds existing plants at their old staffing. Do not
    // promise a payback while most workers must leave other sites to fill it.
    private static MarketSystem.RegionStaffing? WorkshopShortage(RegionalBuildSite site, BuildingKind kind)
    {
        var (world, nation, target) = site;
        if (kind != BuildingKind.CivilianIndustry || target is null) return null;
        if (!(CivilianSites.OrderSize(world, nation, target, kind) < 1f) ||
            !MarketSystem.HasHouseholdJobs(world, target)) return null;
        var staff = MarketSystem.StaffRegion(world, target, kind, nation);
        return staff.PlantCoverage < .72f ? staff : null;
    }

    private static RoiSummary WorkshopRisk(RegionalBuildSite site, long jobs, MarketSystem.RegionStaffing staff, string bottleneck)
    {
        var (world, nation, target) = site;
        string share = Fmt.Percent(staff.PlantCoverage);
        string risk = Loc.Format("works.staff.workshop", Fmt.PeopleExact(BuildingEraPresentation.Unemployed(staff)), share);
        string details = Loc.Format("works.size.staff", share);
        string compact = risk;
        if (LabourSavingMethod(world, nation, target) is { } option)
        {
            var active = ProductionMethods.ActiveFor(nation, option.Building);
            string name = Loc.Get(option.Name);
            string fewer = Fmt.Percent(1f - option.JobsMultiplier / JobsMultiplier(active));
            compact += "\n" + Loc.Format("works.size.method", name, fewer);
            details += "\n" + Loc.Format("works.size.method.detail", Loc.Get("wave6.ui.pm.heading"), name, fewer);
            string goods = AdditionalInputs(world, option, active);
            if (goods.Length > 0) details += "\n" + Loc.Format("works.size.inputs", goods);
        }
        if (bottleneck.Length != 0 && bottleneck != Loc.Get("roi.bottleneck.labour_shortage")) details += "\n" + bottleneck;
        return new RoiSummary(false, 0f, 0f, float.PositiveInfinity, jobs, risk, compact, details);
    }

    private static float JobsMultiplier(ProductionMethodDefinition method) => method?.JobsMultiplier ?? 1f;

    private static string AdditionalInputs(Campaign world, ProductionMethodDefinition option, ProductionMethodDefinition active)
    {
        var inputs = option.ExtraInputs.Select(input => input.Good);
        if (option.EnergyMultiplier > (active?.EnergyMultiplier ?? 1f)) inputs = inputs.Append(Commodity.Energy);
        return string.Join(", ", inputs.Distinct().Select(good => BuildingEraPresentation.GoodName(world, good)));
    }

    // Match the production screen: only methods available to this country on
    // building classes it already operates. Never switch one from a preview.
    internal static ProductionMethodDefinition LabourSavingMethod(Campaign world, Nation nation, ScenarioState region)
    {
        ProductionMethodDefinition best = null;
        float gain = 0f;
        foreach (var kind in Enum.GetValues<BuildingKind>())
            if (region.Buildings.TryGetValue(kind, out int levels) && levels > 0)
                CompareMethods(kind, levels);
        return best;

        void CompareMethods(BuildingKind kind, int levels)
        {
            var options = ProductionMethods.ForBuilding(kind);
            if (options.Count <= 1) return;
            float current = JobsMultiplier(ProductionMethods.ActiveFor(nation, kind));
            float posts = EconomyValueAdded.EffectiveBuildingUnits(region, kind, levels, world.Defines) * BuildingCatalog.Get(kind).Jobs;
            foreach (var option in options)
            {
                float saved = posts * (current - option.JobsMultiplier);
                if (saved <= gain || !ProductionMethods.CanUse(world, nation, option, out _)) continue;
                best = option;
                gain = saved;
            }
        }
    }
}
