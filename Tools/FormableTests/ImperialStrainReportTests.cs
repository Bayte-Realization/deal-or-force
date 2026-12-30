// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class ImperialStrainReportTests
{
    [TestSuite("--imperial-strain-only", IncludeInDefaultRun = false,
        Description = "Own-country strain attribution, permitted relief and read-only previews.")]
    public static void Run()
    {
        DemographyCatalog.Declare("QIW", new[] { "serbian" });
        MixedContributions();
        PoliticalThreshold();
        ContinuousWeights();
        Availability();
        SubjectOnly();
        TieBreak();
        Saturation();
    }

    private static Campaign Fixture()
    {
        var c = new Campaign(42);
        c.AddNation(new Nation { Tag = "QIW", Name = "Owner", MapIndex = 51, CapitalStateMapIndex = 1,
            Population = 10_000_000, PoliticalPoints = 40, WeeklyTaxIncome = 10f, Gdp = 100, Treasury = 100 });
        c.ConfigureSinglePlayer(c.Nations[0].Id);
        c.Defines.BaseImperialCapacity = 0;
        Add(c, 1, true, .90f);
        return c;
    }

    private static ScenarioState Add(Campaign c, int index, bool home, float divergence)
    {
        var s = new ScenarioState { Id = "reg" + index, Name = "Region " + index, MapIndex = index,
            NationMapIndex = c.Player.MapIndex, NationId = c.Player.Tag, Population = 1_000_000,
            PoliticalDivergence = divergence, GovernmentApproval = .3f, SecessionPressure = .4f, Radicalism = .4f };
        if (home) s.CoreTags.Add(c.Player.Tag);
        s.PopulationGroups.Add(new PopulationGroup { Culture = home ? "serbian" : "bulgarian", Size = s.Population });
        c.States.Add(s);
        c.InvalidateStateIndex(); // Taking the seat already read the accounts of an empty map.
        return s;
    }

    private static void Day(Campaign c, int day) =>
        c.RestoreRuntimeState(c.Date, day, true, c.Random.State, c.Player.Id, new[] { c.Player.Id },
            0, c.NextBattleId, c.MapRevision, true, null, null, null, null);

    private static ImperialStrainReport Read(Campaign c) => ImperialStrainReport.Read(c, c.Player, c.StateByMapIndex(2));

    private static void MixedContributions()
    {
        var c = Fixture();
        var foreign = Add(c, 2, false, .6f);
        var political = Add(c, 3, true, .6f);
        Day(c, 7);
        var fingerprint = CampaignFingerprint.Of(c);
        var seed = c.Random.State;
        var report = Read(c);
        Check(report.Acceptance.Leader == foreign && report.Politics.Leader == political, "exclusive causes");
        Near(report.SelectedWeight, 1f, "a divided foreign region is counted once");
        Near(report.Total, 1.5f, "capital excluded from political weight");
        Near(report.Total, StabilityCore.StrainedWeight(c, c.Player), "same total as the simulation");
        Check(report.Best.Autonomy && report.Best.Region == foreign, "largest available reduction");
        Near(report.Best.Price, RegionalAutonomy.WeeklyPrice(c, c.Player, foreign), "weekly cost");
        Check(CampaignFingerprint.Of(c) == fingerprint && seed == c.Random.State, "read-only review");
        var estimate = report.Estimate();
        Near(estimate.Current, .12f, "actual strain before the measure");
        Check(estimate.Threshold == 0f && estimate.Projected < estimate.Current, "a grant makes an immediate difference");
        Check(RegionalAutonomy.Grant(c, c.Player, foreign), "suggested grant is legal");
        Near(estimate.Projected, StabilityCore.Overstretch(c, c.Player), "forecast matches the granted autonomy");
        Near(report.Total - StabilityCore.StrainedWeight(c, c.Player), report.Best.Reduction, "actual grant");
        Check(Read(c).Best.Region == political, "next best after grant");
    }

    private static void Saturation()
    {
        var c = Fixture();
        for (int i = 2; i <= 16; ++i) Add(c, i, false, .6f);
        Day(c, 7);
        var estimate = Read(c).Estimate();
        Near(estimate.Current, 1f, "overstretch has a ceiling");
        Near(estimate.Projected, 1f, "one grant leaves too much load to change the result");
        Near(estimate.Threshold, 12.5f, "weight needed to get off the ceiling");
        Near(StabilityCore.LoadPenalty(16, 0, -.06f), .94f, "charter reduces the capped value");
        Near(StabilityCore.LoadPenalty(0, 0, -.06f), 0f, "no negative strain");
    }

    private static void PoliticalThreshold()
    {
        var c = Fixture();
        var region = Add(c, 2, true, .82f);
        Check(Read(c) is null, "day zero");
        Day(c, 7);
        var report = Read(c);
        Check(report.SelectedPolitical && report.Best is null, "no autonomy or ineffective settlement");
        region.PoliticalDivergence = .60f;
        region.GovernmentApproval = -1;
        Check(Read(c).Best is null, "missing approval prevents political cooling");
        region.GovernmentApproval = .3f;
        var best = Read(c).Best;
        Check(!best.Autonomy && best.Region == region, "settlement crosses the standalone threshold");
        Near(best.Reduction, .5f, "political share");
        Near(best.Price, DomesticCrises.ConciliationCost(c, c.Player, region), "one-off price");
        new ConciliateRegionCommand { IssuerId = c.Player.Id, StateMapIndex = region.MapIndex }.Apply(c);
        Check(Read(c).Best is null, "a second settlement is refused");
        var days = c.Defines.CrisisConciliationDays;
        Day(c, 7 + days);
        DomesticCrises.ReviewConciliation(c, c.Player, days);
        Near(StabilityCore.StrainedWeight(c, c.Player), 0f, "settlement in isolation");
    }

    private static void ContinuousWeights()
    {
        var c = Fixture();
        c.ScenarioMeta = new() { EraSet = EraSets.DefaultSetId, Era = "imperialism" };
        c.ScenarioFlags = new() { ScenarioWorld.AuthoritativeProvinces };
        LateModernEra.Start(c);
        var region = Add(c, 2, true, .65f);
        region.Population = 10_000;
        Day(c, 7);
        Near(StabilityCore.StrainedWeight(c, c.Player), .005f, "population and political severity");
        region.PoliticalDivergence = .50f;
        Near(StabilityCore.StrainedWeight(c, c.Player), 0f, "continuous lower threshold");
    }

    private static void Availability()
    {
        var c = Fixture();
        var region = Add(c, 2, false, .8f);
        c.Defines.BaseImperialCapacity = 1;
        Check(Read(c) is null, "capacity reached without excess");
        c.Defines.BaseImperialCapacity = 0;
        Check(ImperialStrainReport.Read(c, new Nation()) is null, "no foreign detail");
        c.ObserverMode = true;
        Check(Read(c) is null, "observer");
        c.ObserverMode = false;
        c.FeatureOverrides["domestic_crises"] = false;
        Check(Read(c) is null, "disabled mechanic");
        c.FeatureOverrides["domestic_crises"] = true;
        c.Player.PoliticalPoints = 0;
        Check(Read(c).Best is { Autonomy: false }, "no political credit");
        Check(Read(c).WaitingForCredit == region, "political credit is the only obstacle to autonomy");
        c.Player.Treasury = -1;
        Check(Read(c).Best is null, "empty treasury");
        c.Player.PoliticalPoints = 40;
        region.AutonomyRevokedDay = 0;
        Check(Read(c).Best is null, "autonomy cooldown");
        Check(Read(c).WaitingForCredit is null, "do not suggest saving credit during a cooldown");
        region.AutonomyRevokedDay = -1;
        c.Defines.FeatureCommands[nameof(GrantRegionalAutonomyCommand)] = "custom_off";
        Check(Read(c).Best is null, "modded command switch");
    }

    private static void SubjectOnly()
    {
        var c = Fixture();
        for (var i = 1; i <= 3; i++)
            c.AddNation(new Nation { Tag = "QW" + i, MapIndex = 51 + i, SubjectType = "satellite", OverlordId = c.Player.Id });
        Check(Read(c) is null, "no subject load at day zero");
        Day(c, 7);
        var report = Read(c);
        Near(report.SubjectWeight, .5f, "only the third subject adds weight");
        Check(report.SubjectCount == 3 && report.Best is null, "no unrelated regional remedy");
    }

    private static void TieBreak()
    {
        var c = Fixture();
        var first = Add(c, 3, false, .5f);
        var second = Add(c, 2, false, .5f);
        Check(Read(c).Best.Region == second, "stable id when costs match");
        first.Population /= 2;
        Check(Read(c).Best.Region == first, "cheaper of two equal grants");
    }

    private static void Near(float actual, float expected, string note) =>
        Check(float.IsFinite(actual) && MathF.Abs(actual - expected) < .00001f, note);

    private static void Check(bool ok, string note)
    {
        if (!ok) throw new Exception("imperial strain: " + note);
        Console.WriteLine("PASS imperial strain: " + note);
    }
}
