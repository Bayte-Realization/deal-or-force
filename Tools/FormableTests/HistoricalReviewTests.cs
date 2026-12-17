using System;
using System.Collections.Generic;
using DealOrForce.Simulation;

internal static class HistoricalReviewTests
{
    private const string ReviewId = "institutional_review";

    [TestSuite("--historical-review-only", Order = 3285, IncludeInDefaultRun = false,
        Description = "Peacetime crisis reviews in early campaigns, cabinet authority and spending limits.")]
    public static void Run()
    {
        try
        {
            Opening("1619", 42);
            Opening("1854", 13);
        }
        finally { ScenarioHistory.UseBase(); }

        Refused("manual cabinet", (c, n) => { n.IsHuman = true; Delegation.Set(n, Delegation.Budget, true); });
        Refused("player handover", (c, n) => n.IsPlayer = true);
        Refused("politics disabled", (c, n) => c.FeatureOverrides["politics"] = false);
        Refused("crises disabled", (c, n) => c.FeatureOverrides["domestic_crises"] = false);
        Refused("outside troubles", (c, n) => n.TroublesDays = 0);
        Refused("recovered before the next economic week", (c, n) => n.Stability = c.Defines.TroublesOverStability);
        Refused("no governance damage", (c, n) => n.StabilityGovernance = 0f);
        Refused("programme on cooldown", (c, n) => n.DomesticCrisis.ResponseCooldownUntilDay = c.ElapsedDays + 1);
        Refused("active war", (c, n) =>
        {
            c.Wars.Add(new StrategicWar { Id = 1, AttackerId = 1, DefenderId = n.Id });
            c.MarkWarsChanged();
            Check(AiFiscalPolicy.AtWar(c, n), "defender registered");
        });
        Refused("unpaid bills", (c, n) => n.PaymentArrears = 1f);
        Refused("cash promised to the budget", (c, n) =>
        {
            var price = DomesticCrises.Cost(c, n, ReviewId);
            n.Treasury = AiFiscalPolicy.Assess(c, n, c.Defines.AiTreasuryFloor).Reserve + price * .5f;
            Check(n.Treasury > price, "nominal cash alone would allow the expense");
        });
        Refused("regional revenue retained", (c, n) =>
        {
            n.WeeklyTaxIncome = 2f;
            c.States[1].AutonomousSinceDay = c.ElapsedDays;
            n.Treasury = AiFiscalPolicy.Assess(c, n, c.Defines.AiTreasuryFloor).Reserve + 2f * DomesticCrises.Cost(c, n, ReviewId);
            Check(RegionalAutonomy.WeeklyCost(c, n) > 0, "regional commitment in force");
        });
        Refused("settlement has priority", (c, n) =>
        {
            var hot = c.States[8];
            hot.SecessionPressure = .5f;
            new ConciliateRegionCommand { IssuerId = n.Id, StateMapIndex = hot.MapIndex }.Apply(c);
            Check(n.DomesticCrisis.ConciliationUntilDay > c.ElapsedDays, "regional order accepted first");
        });
        Refused("modern campaign", (c, n) => { }, historical: false);

        var (world, country) = Fixture(true);
        country.IsPlayer = country.IsHuman = true;
        Delegation.Set(country, Delegation.Cabinet, true);
        DomesticCrises.Tick(world);
        Check(country.DomesticCrisis.ResponseId == ReviewId, "explicit cabinet delegation permits a review");
    }

    // Historical data and province map, with a controlled peacetime crisis.
    // Cross a month boundary while exercising only the domestic review stage.
    private static void Opening(string scenario, int seed)
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find(scenario), seed);
        Check(ScenarioWorldCheck.AttachMap(c, out _), scenario + " map");
        var n = c.NationByTag("FRA");
        c.Wars.Clear();
        c.MarkWarsChanged();
        Prepare(c, n);
        var due = 35 - n.Id % 7;
        c.Date = new GameDate(int.Parse(scenario), 1, 31);
        DomesticCrisesTests.Day(c, due - 1);
        var cash = n.Treasury;
        var governance = n.StabilityGovernance;
        var cost = DomesticCrises.Cost(c, n, ReviewId);
        DomesticCrises.Tick(c);
        Check(n.Treasury == cash && n.DomesticCrisis.ResponseUntilDay < 0, scenario + " waits for its own week");
        c.Date = new GameDate(int.Parse(scenario), 2, 1);
        DomesticCrisesTests.Day(c, due);
        DomesticCrises.Tick(c);
        DomesticCrises.Tick(c);
        Check(cost > 0f && n.Treasury == cash - cost && n.DomesticCrisis.ResponseId == ReviewId &&
            n.DomesticCrisis.ResponseUntilDay == due + c.Defines.CrisisResponseDurationDays &&
            n.StabilityGovernance == governance, scenario + " one payment at manual price, no instant grant");
        DomesticCrisesTests.Day(c, due + 7);
        DomesticCrises.Tick(c);
        Check(n.Treasury == cash - cost && n.Stability == .10f &&
            Math.Abs(n.StabilityGovernance - (governance + 7 * c.Defines.CrisisReviewInstitutionsPerDay)) < .000001f,
            scenario + " seven paid days and no second charge");
    }

    private static void Prepare(Campaign c, Nation n)
    {
        c.FeatureOverrides["political_cohorts"] = c.FeatureOverrides["coups"] = false;
        n.IsHuman = n.IsPlayer = false;
        n.PoliticalPoints = n.DebtArrears = n.PaymentArrears = 0f;
        n.DebtCondition = DebtCondition.Current;
        n.Treasury = n.Gdp;
        n.Stability = .10f;
        n.TroublesDays = 28;
        n.StabilityGovernance = -.08f;
        n.DomesticCrisis = new();
    }

    private static (Campaign, Nation) Fixture(bool historical)
    {
        var c = StateFailureTests.Fixture(.10f);
        if (historical)
        {
            c.ScenarioMeta = new ScenarioMetadata { EraSet = EraSets.DefaultSetId, Era = "industrial" };
            c.ScenarioFlags = new HashSet<string> { ScenarioWorld.AuthoritativeProvinces };
            LateModernEra.Start(c);
            c.Date = new GameDate(1854, 2, 1);
        }
        DomesticCrisesTests.Day(c, 406);
        Prepare(c, c.Nations[0]);
        return (c, c.Nations[0]);
    }

    private static void Refused(string reason, Action<Campaign, Nation> arrange, bool historical = true)
    {
        var (c, n) = Fixture(historical);
        arrange(c, n);
        var cash = n.Treasury;
        DomesticCrises.Tick(c);
        Check(n.Treasury == cash && n.DomesticCrisis.ResponseUntilDay < 0, reason);
    }

    private static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException("Historical review: " + description);
        Console.WriteLine("PASS historical review: " + description);
    }
}
