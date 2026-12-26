using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>One calculation for the active budget. Amounts are billions, not changes to the treasury.</summary>
public readonly record struct EconomyCauseReading(
    float Gdp, float WeeklyBase, float PlannedRevenue, float RevenueAtHigherBase,
    float Productivity, long Population, float Debt, float DebtInterest,
    float ConstructionDue, int SiteCount, bool PopulationWeights, RegionIncomeSource[] Regions)
{
    public float RevenueChange => RevenueAtHigherBase - PlannedRevenue;

    // The construction estimator already applies OutputScale and quotes one
    // week. Here we ask what full pass-through to GDP would mean at today's
    // rates. This is neither a completion-day payout nor a new growth rule.
    public static float? FactoryRevenueChange(Campaign world, Nation nation, float weeklyValueAdded)
    {
        if (!world.Defines.OrganicValueAddedGdpEnabled || world.Defines.GdpConvergenceRate <= 0f ||
            nation.OutputScale <= 0f || !float.IsFinite(weeklyValueAdded) || weeklyValueAdded <= 0f) return null;
        var war = false;
        foreach (var conflict in Warfare.OpenWars(world))
            if (!conflict.Ended && conflict.Involves(nation.Id)) { war = true; break; }
        var basis = nation.Gdp / 52f;
        var current = BudgetCore.Evaluate(nation, basis, war);
        var expanded = BudgetCore.Evaluate(nation, basis + weeklyValueAdded, war);
        var change = expanded.Revenue - current.Revenue;
        return float.IsFinite(change) ? change : null;
    }

    // The GDP tab is opened under the campaign read gate. Reuse its statement and
    // balance sheet. The alternative calculation changes only the output input.
    public static EconomyCauseReading Read(Campaign world, Nation nation, bool atWar,
        BudgetReading budget, SovereignBalanceSheet sheet, ScenarioState selected = null)
    {
        var basis = nation.Gdp / 52f;
        var higher = BudgetCore.Evaluate(nation, basis * 1.01f, atWar);
        var states = world.StatesOf(nation);
        var usePopulation = false;
        double total = 0;
        foreach (var state in states)
        {
            if (!float.IsFinite(state.RegionalOutputValue) || state.RegionalOutputValue < 0f)
            {
                usePopulation = true;
                break;
            }
            total += state.RegionalOutputValue;
        }
        usePopulation |= total <= 0;

        // Keep the inspected region and the oldest active site in view. Fill
        // the remaining spaces by the same weight used in RegionalStatistics.
        var sites = 0;
        ConstructionProject oldest = null;
        foreach (var site in world.Construction)
            if (site.NationId == nation.Id)
            {
                sites++;
                if (oldest is null || oldest.Id > site.Id) oldest = site;
            }
        var examples = new List<ScenarioState>(3);
        double Weight(ScenarioState state) => ReferenceEquals(state, selected) ? double.PositiveInfinity
            : oldest?.StateMapIndex == state.MapIndex ? double.MaxValue
            : usePopulation ? state.Population : state.RegionalOutputValue;
        foreach (var state in states)
        {
            if (LakeRegions.IsWaterState(state)) continue;
            var value = Weight(state);
            var index = 0;
            while (index < examples.Count && Weight(examples[index]) >= value) index++;
            if (index >= 3) continue;
            if (examples.Count == 3) examples.RemoveAt(2);
            examples.Insert(index, state);
        }
        var rows = new RegionIncomeSource[examples.Count];
        for (var i = 0; i < examples.Count; i++)
        {
            var state = examples[i];
            var localSites = 0;
            foreach (var site in world.Construction)
                if (site.NationId == nation.Id && site.StateMapIndex == state.MapIndex) localSites++;
            rows[i] = new RegionIncomeSource(state.MapIndex, state.DisplayName, RegionalStatistics.EstimatedGdp(world, state),
                state.Buildings.GetValueOrDefault(BuildingKind.CivilianIndustry), localSites);
        }
        return new EconomyCauseReading(nation.Gdp, basis, budget.PlannedRevenue, higher.Revenue,
            nation.Productivity, nation.Population, sheet.Principal, sheet.InterestPerWeek,
            sites == 0 ? 0f : ConstructionQueue.Bill(world, nation, 1f), sites, usePopulation, rows);
    }
}

public readonly record struct RegionIncomeSource(int MapIndex, string Name, float EstimatedGdp, int CivilianFactories, int Sites);

/// <summary>Two observations bracketing the ordinary rate command. No provisional rate is written to the nation.</summary>
public readonly record struct BudgetRateReading(int NationId, string LineId, int Day, int ReportDay,
    float Rate, float WeeklyBase, bool AtWar, float Revenue, float Expenses)
{
    public static BudgetRateReading Of(Campaign world, Nation nation, BudgetLine line, bool atWar, BudgetReading budget) =>
        new(nation.Id, line.Id, world.ElapsedDays, nation.LedgerClosedDay, BudgetCore.RateOf(nation, line),
            nation.Gdp / 52f, atWar, budget.PlannedRevenue, budget.PlannedExpenses);

    public bool CanCompare(BudgetRateReading other) =>
        NationId == other.NationId && LineId == other.LineId && Day == other.Day && ReportDay == other.ReportDay &&
        WeeklyBase == other.WeeklyBase && AtWar == other.AtWar && Rate != other.Rate;
}

public readonly record struct BudgetRateEffect(BudgetRateReading Before, BudgetRateReading After)
{
    public float RevenueChange => After.Revenue - Before.Revenue;
    public float BalanceChange => RevenueChange - (After.Expenses - Before.Expenses);

    // A country's own closing stamp works even for staggered or longer economic cycles.
    public bool HasReport(Nation nation) =>
        nation.Id == After.NationId && nation.LedgerClosedDay > After.ReportDay && nation.LedgerOpen;
}
