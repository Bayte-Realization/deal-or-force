using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static class EconomyCauseTests
{
    [TestSuite("--economy-cause-only", Order = 3587, IncludeInDefaultRun = false,
        Description = "Poland, three regional GDP estimates, a civilian factory and the first income-tax settlement.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        var world = Campaign.CreateBootstrap(42);
        var n = world.NationByTag("POL");
        world.ConfigureSinglePlayer(n.Id);
        world.Defines.EconomyTickDays = 7;
        world.Defines.StaggerWeeklyEconomy = world.Defines.EconomyWeekStaggered = false;
        var states = world.StatesOf(n);
        var silesia = states.First(s => s.Id == "pl_sl");
        var mazovia = states.First(s => s.Id == "pl_mz");
        bool AtWar() => Warfare.OpenWars(world).Any(w => !w.Ended && w.Involves(n.Id));
        BudgetReading Statement() => BudgetReading.Of(n, n.Gdp / 52f, AtWar());
        EconomyCauseReading Read() => EconomyCauseReading.Read(world, n, AtWar(), Statement(),
            SovereignBalanceSheet.Read(world, n), mazovia);
        var opening = CampaignFingerprint.Of(world);
        var data = Read();
        var projected = BudgetCore.Evaluate(n, n.Gdp / 52f, AtWar());
        var larger = BudgetCore.Evaluate(n, n.Gdp / 52f * 1.01f, AtWar());
        Check(data.WeeklyBase == n.Gdp / 52f && data.PlannedRevenue == projected.Revenue &&
            data.RevenueChange == larger.Revenue - projected.Revenue, "the only variable in the 1% example is the GDP base");
        Check(data.Population == n.Population && data.Productivity == n.Productivity &&
            data.Debt == SovereignFinance.Outstanding(n), "population, productivity and principal are separate facts");
        Check(data.Regions.Length == 3 && data.Regions.Select(r => r.MapIndex).Distinct().Count() == 3 &&
            data.Regions[0].MapIndex == mazovia.MapIndex, "three distinct regions include the selected one");
        foreach (var region in data.Regions)
        {
            var state = world.StateByMapIndex(region.MapIndex);
            Check(region.EstimatedGdp == RegionalStatistics.EstimatedGdp(world, state) &&
                region.CivilianFactories == state.Buildings.GetValueOrDefault(BuildingKind.CivilianIndustry),
                state.Id + " agrees with its own dossier");
        }
        Check(opening == CampaignFingerprint.Of(world), "opening the readout changes neither campaign nor RNG");

        var factory = ConstructionRoiEstimate.Evaluate(world, n, silesia, BuildingKind.CivilianIndustry);
        var output = factory.WeeklyValueAddedDelta;
        var revenue = EconomyCauseReading.FactoryRevenueChange(world, n, output);
        Check(revenue.HasValue && revenue.Value ==
            BudgetCore.Evaluate(n, data.WeeklyBase + output, AtWar()).Revenue - projected.Revenue &&
            revenue.Value > 0 && revenue.Value < output,
            "factory value added and the budget receipts from that output are distinct");
        Check(!EconomyCauseReading.FactoryRevenueChange(world, n, float.NaN).HasValue &&
            !EconomyCauseReading.FactoryRevenueChange(world, n, 0).HasValue,
            "an unknown factory gain does not create an income promise");
        Check(opening == CampaignFingerprint.Of(world), "the factory estimate is also read-only");

        var oldDebt = n.PublicDebt;
        var oldPopulation = n.Population;
        var oldCash = n.Treasury;
        n.PublicDebt += 3;
        n.Population += 100000;
        var changed = Read();
        Check(changed.WeeklyBase == data.WeeklyBase && n.Treasury == oldCash &&
            changed.PlannedRevenue == BudgetCore.Evaluate(n, data.WeeklyBase, AtWar()).Revenue,
            "neither new inhabitants nor debt enter the treasury as receipts");
        n.PublicDebt = oldDebt;
        n.Population = oldPopulation;
        var oldOutput = silesia.RegionalOutputValue;
        silesia.RegionalOutputValue = -1;
        Check(Read().PopulationWeights, "a missing output stamp discloses the population fallback");
        silesia.RegionalOutputValue = oldOutput;

        var factories = silesia.Buildings.GetValueOrDefault(BuildingKind.CivilianIndustry);
        world.Commands.Enqueue(new QueueConstructionCommand
            { IssuerId = n.Id, StateMapIndex = silesia.MapIndex, Building = BuildingKind.CivilianIndustry });
        world.Commands.ApplyAll(world);
        var building = Read();
        Check(building.SiteCount == data.SiteCount + 1 && building.ConstructionDue > 0 &&
            building.ConstructionDue == ConstructionQueue.Bill(world, n, 1),
            "Silesia's site enters the seven-day construction bill");
        Check(building.Regions.Any(r => r.MapIndex == silesia.MapIndex && r.CivilianFactories == factories && r.Sites > 0)
            && n.Treasury == oldCash && building.PlannedRevenue == data.PlannedRevenue,
            "placing an order creates neither an operational factory nor immediate income");

        var tax = BudgetCore.Find("income_tax");
        var before = BudgetRateReading.Of(world, n, tax, AtWar(), Statement());
        world.Commands.Enqueue(new SetPolicyRateCommand { IssuerId = n.Id, LineId = tax.Id, Value = before.Rate + .05f });
        world.Commands.ApplyAll(world);
        var after = BudgetRateReading.Of(world, n, tax, AtWar(), Statement());
        var effect = new BudgetRateEffect(before, after);
        var newPlan = BudgetCore.Evaluate(n, n.Gdp / 52f, AtWar());
        Check(before.CanCompare(after) && effect.RevenueChange != 0f &&
            effect.RevenueChange == newPlan.Revenue - projected.Revenue &&
            MathF.Abs(effect.BalanceChange - (newPlan.Balance - projected.Balance)) < .00001f,
            "income tax uses the whole budget including compliance and penalties");
        Check(!before.CanCompare(after with { WeeklyBase = after.WeeklyBase + 1 }) &&
            !before.CanCompare(after with { Day = after.Day + 1 }) && !before.CanCompare(before),
            "stale or rejected decisions are not attributed to the rate");
        Check(n.Treasury == oldCash && !effect.HasReport(n), "a rate decision is not a payment");
        for (var day = 1; day <= 7; day++)
        {
            world.IsPaused = false;
            world.TickDay();
            world.FinishStep();
            Check(world.SimulationFault.Length == 0 && world.ElapsedDays == day && effect.HasReport(n) == (day == 7),
                "report is gated by the country's actual closing on day " + day);
        }
        var report = Statement();
        Check(n.LedgerClosedDay == 7 && report.Revenue == n.WeeklyBalance + n.WeeklyExpenses &&
            report.Expenses == n.WeeklyExpenses && report.Balance == n.WeeklyBalance,
            "the settled figures match the actual weekly statement");
        Check(!Read().PopulationWeights, "market production replaces the initial population fallback");
        Console.WriteLine(FormattableString.Invariant(
            $"ECONOMY_CAUSE tag={n.Tag} seed=42 day={world.ElapsedDays} before={before.Revenue:R} estimate={after.Revenue:R} actual={report.Revenue:R} weekly_bill={building.ConstructionDue:R} factory_output={output:R} factory_revenue={revenue:R}"));
    }

    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("Economy cause: " + detail);
        Console.WriteLine("PASS economy cause: " + detail);
    }
}
