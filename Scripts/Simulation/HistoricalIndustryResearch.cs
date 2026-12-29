// SPDX-License-Identifier: GPL-3.0-only
namespace DealOrForce.Simulation;

/// <summary>
/// In a continuous campaign the modern catalogue can open by calendar alone.
/// A cheap undated project should not keep displacing an older prerequisite
/// for electricity while households and industry are short of energy.
/// </summary>
internal static class HistoricalIndustryResearch
{
    internal static TechnologyDefinition Choose(Campaign campaign, Nation nation,
        TechnologyDefinition cheapest, bool atWar)
    {
        if (campaign?.HistoricalEra is not { Continuous: true }) return cheapest;
        if (atWar || cheapest is not { Era.Length: 0 }) return cheapest;
        if (!NeedsPower(campaign, nation)) return cheapest;

        var goal = MissingTechnology(campaign, nation);
        return goal is null ? cheapest : NextStep(campaign, nation, goal) ?? cheapest;
    }

    // Follow the same prerequisite order shown in the ministry. Respect
    // closed or broken mod routes, and only suggest a legal next project.
    private static TechnologyDefinition NextStep(Campaign campaign, Nation nation, TechnologyDefinition goal)
    {
        var route = ResearchRoute.Build(TechnologyCatalog.All, nation, goal.Id);
        if (!route.Valid || !ResearchSystem.Available(campaign, nation, route.Next)) return null;
        foreach (var step in route.Steps)
            if (!Availability.Allowed(campaign, nation, step)) return null;
        return route.Next;
    }

    private static bool NeedsPower(Campaign campaign, Nation nation) =>
        nation is { Population: > 0, Landless: false } && campaign.FeatureEnabled("construction") &&
        BuildingCatalog.Contains(BuildingKind.PowerPlant) &&
        nation.Market.TryGetValue(Commodity.Energy, out var quote) &&
        quote.Demand > 0.05f && quote.Satisfaction < campaign.Defines.AiBuildShortage &&
        campaign.StatesOf(nation).Length > 0 &&
        BuildingRules.ScenarioRefusal(campaign, nation, BuildingKind.PowerPlant).Length == 0;

    private static TechnologyDefinition MissingTechnology(Campaign campaign, Nation nation)
    {
        var id = BuildingCatalog.IdOf(BuildingKind.PowerPlant);
        var rule = Availability.RuleOf(Availability.Buildings, id);
        if (rule?.Trigger is not null ||
            Availability.Verdict(campaign, nation, rule, out var missing) != AvailabilityVerdict.NeedsTechnology)
            return null;

        var target = TechnologyCatalog.Of(missing);
        if (target is null) return null;
        int now = Availability.WorldEra(campaign, out var ladder);
        int period = EraSets.IndexOf(ladder, target.Era);
        return period >= 0 && period < now ? target : null;
    }
}
