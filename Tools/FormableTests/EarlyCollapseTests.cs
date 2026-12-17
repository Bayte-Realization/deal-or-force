using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static class EarlyCollapseTests
{
    [TestSuite("--early-collapse-only", Order = 3281, IncludeInDefaultRun = false,
        Description = "Historical collapse reviews, paid settlement, actual local grievances and unchanged modern rules.")]
    public static void Run()
    {
        var (c, n) = Fixture();
        var day = n.CollapseStartDay;
        var initial = n.Population;
        var due = day + c.Defines.CollapseWaveDays;
        var region = c.States[2];
        region.SecessionPressure = .3f;
        Check(StateFailure.Signs(c, n).Count == 2 && StateFailure.WaveRegions(c, n).Count == 1, "two causes and one unrest region");
        n.PaymentArrears = 0f;
        Day(c, due - 1);
        StateFailure.Tick(c);
        Check(StateFailure.DaysToWave(c, n) == 1 && n.CollapseWaves == 1, "a quiet day does not cancel the scheduled review");
        Day(c, due);
        StateFailure.Tick(c);
        Check(n.CollapseStartDay < 0 && n.LastCollapseDay == day && n.Stability == .22f &&
            n.Population == initial && region.NationMapIndex == n.MapIndex && StateFailure.CollapseChance(c, n) == 0,
            "fewer live causes stop the next wave without a stability grant or a cooldown reset");

        (c, n) = Fixture("industrial");
        region = c.States[2];
        region.SecessionPressure = .30f;
        var cost = DomesticCrises.ConciliationCost(c, n, region);
        Check(cost > 0 && cost == n.Gdp * c.Defines.HistoricalReviewCostCap, "early minimum scales with GDP");
        n.Treasury = 0;
        var order = new ConciliateRegionCommand { IssuerId = n.Id, StateMapIndex = region.MapIndex };
        order.Apply(c);
        Check(n.DomesticCrisis?.ConciliationRegion != region.MapIndex && n.Treasury == 0, "an empty treasury cannot settle");
        n.Treasury = cost * 2;
        order.Apply(c);
        Check(n.Treasury == cost && StateFailure.WaveRegions(c, n).Count == 1, "payment charged once, no immediate immunity");
        order.Apply(c);
        Check(n.Treasury == cost, "overlapping settlement refused");
        Day(c, due);
        DomesticCrises.ReviewConciliation(c, n, c.Defines.CollapseWaveDays);
        Check(StateFailure.WaveRegions(c, n).Count == 0 && StateFailure.Signs(c, n).Count == 2,
            "real cooling can remove the last local cause while national problems persist");
        StateFailure.Tick(c);
        Check(n.CollapseStartDay < 0 && n.Population == initial, "a settled region stays in the country");

        (c, n) = Fixture();
        var hot = c.States[2];
        var calm = c.States[3];
        var other = c.States[4];
        hot.Radicalism = other.Radicalism = .62f;
        calm.Stability = 0f;
        c.States[0].Radicalism = .99f;
        var snapshot = CampaignFingerprint.Of(c);
        var risks = StateFailure.WaveRegions(c, n);
        Check(risks.Count == 2 && risks.Priority == hot,
            $"preview excludes the capital and breaks ties by map index (count {risks.Count}, first {risks.Priority?.MapIndex}, expected {hot.MapIndex})");
        Check(snapshot == CampaignFingerprint.Of(c), "reading the preview does not change the campaign");
        n.IsHuman = true;
        DomesticCrises.ConsiderWaveSettlement(c, n);
        Check(n.DomesticCrisis?.ConciliationRegion != hot.MapIndex, "no order for an undelegated human");
        n.IsHuman = false;
        n.Treasury = cost;
        DomesticCrises.ConsiderWaveSettlement(c, n);
        Check(n.DomesticCrisis?.ConciliationRegion != hot.MapIndex, "AI keeps its reserve");
        n.Treasury = 1f;
        DomesticCrises.ConsiderWaveSettlement(c, n);
        Check(n.DomesticCrisis?.ConciliationRegion == hot.MapIndex && n.Treasury == 1f - cost, "AI pays the same regional price");
        n.PoliticalPoints = 100;
        new GrantRegionalAutonomyCommand { IssuerId = n.Id, StateMapIndex = hot.MapIndex }.Apply(c);
        Check(RegionalAutonomy.Autonomous(hot) && n.PoliticalPoints == 100 - c.Defines.AutonomyPoliticalCost &&
            StateFailure.WaveRegions(c, n).Count == 2, "paying for autonomy alone cannot suppress a region");
        Day(c, due);
        DomesticCrises.ReviewConciliation(c, n, c.Defines.CollapseWaveDays);
        StateFailure.Tick(c);
        Check(c.Nations.Count == 2 && hot.NationMapIndex == n.MapIndex && other.NationMapIndex != n.MapIndex &&
            calm.NationMapIndex == n.MapIndex, "the still angrier region leaves first, no calm bridge is taken");
        Check(c.Nations.Sum(x => x.Population) == initial && n.CollapseWaves == 2 &&
            StateFailure.DaysToWave(c, n) == c.Defines.CollapseWaveDays, "population conserved and schedule anchored to the first wave");
        n.PaymentArrears = 0;
        n.GovernmentSeatProvinceId = 0;
        var remaining = n.Population;
        Day(c, due + c.Defines.CollapseWaveDays);
        StateFailure.Tick(c);
        Check(n.CollapseStartDay < 0 && n.Population == remaining && c.Nations.Count == 2,
            "ending the cascade does not restore lost population or land");

        foreach (var era in new[] { "late_cold_war", "multipolar", "confessional" })
        {
            (c, n) = Fixture(era);
            Check(StateFailure.ReviewsWaves(c, n), era + " wave review is on by default");
            if (era == "confessional") c.Defines.ModernCollapseReview = false;
            else c.Defines.HistoricalCollapseReview = false;
            Check(StateFailure.ReviewsWaves(c, n), era + " ignores the other period's switch");
            if (era == "confessional") c.Defines.HistoricalCollapseReview = false;
            else c.Defines.ModernCollapseReview = false;
            Check(!StateFailure.ReviewsWaves(c, n), era + " old wave rules preserved");
            if (era != "confessional")
                Check(DomesticCrises.ConciliationCost(c, n, c.States[1]) == c.Defines.CrisisConciliationCostFloor,
                    era + " unchanged minimum");
        }
    }

    // Same ten-region map as the modern regression suite. Start just after the
    // first wave to isolate the next review from random territorial selection.
    private static (Campaign, Nation) Fixture(string era = "confessional")
    {
        var c = StateFailureTests.Fixture(.22f);
        if (era != "multipolar")
        {
            c.ScenarioMeta = new ScenarioMetadata { EraSet = era == "late_cold_war" ? LateModernEra.SetId : EraSets.DefaultSetId, Era = era };
            c.ScenarioFlags = new HashSet<string> { ScenarioWorld.AuthoritativeProvinces };
            LateModernEra.Start(c);
        }
        c.Date = new GameDate(era switch { "multipolar" => 2024, "late_cold_war" => 1986, "industrial" => 1854, _ => 1620 }, 1, 1);
        c.Defines.Revolutions = c.Defines.CollapseReunions = false;
        var n = c.Nations[0];
        n.Gdp = .8f;
        n.Government = "absolute_monarchy";
        n.CollapseStartDay = n.LastCollapseDay = c.ElapsedDays;
        n.CollapseWaves = 1;
        n.CollapseStartPopulation = n.Population;
        // Map attachment can select a geographically central capital. Bind the
        // synthetic court and the temporary seat to explicit, distinct regions.
        n.CapitalStateMapIndex = c.States[0].MapIndex;
        n.CapitalProvinceId = c.ProvinceMap.ProvincesOfState(n.CapitalStateMapIndex)[0];
        n.GovernmentSeatProvinceId = c.ProvinceMap.ProvincesOfState(c.States[1].MapIndex)[0];
        n.PaymentArrears = 1f;
        foreach (var s in c.States)
        {
            s.SecessionPressure = 0;
            s.Radicalism = .06f;
        }
        return (c, n);
    }

    private static void Day(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, 24L * day);

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException("Early collapse: " + message);
        Console.WriteLine("PASS early collapse: " + message);
    }
}
