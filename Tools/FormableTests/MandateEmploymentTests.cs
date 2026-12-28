using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class MandateEmploymentTests
{
    [TestSuite("--mandate-employment-only", Order = 3187, IncludeInDefaultRun = false,
        Description = "Real household baseline, feasible employment projects and cabinet authority.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        var c = Scenario2024GoldenTests.MappedBootstrap(42);
        var n = c.NationByTag("POL");
        c.ConfigureSinglePlayer(n.Id);
        var states = c.StatesOf(n);
        var local = states.Where(s => !LakeRegions.IsWaterState(s)).MaxBy(s => s.Population)!;
        foreach (var s in states)
        {
            s.NonBuildingJobs = -1;
            s.EmploymentTarget = .9f;
        }
        PoliticalCareers.Begin(c, n);
        var desk = c.PoliticalRosters[n.Id].Regional;
        var party = PartyPolitics.RulingOf(n);
        party.Organisation = .8f;
        var command = new AdoptPoliticalMandateCommand { IssuerId = n.Id, Goal = "jobs" };
        command.Apply(c);
        Check(PoliticalCareers.Mandate(c, n) is null && party.Organisation == .8f,
            "a placeholder rate cannot start a mandate or spend organisation");
        Check(desk.LastSurvey == -1 && desk.Opened == 0, "no synthetic regional baseline");
        foreach (var s in states)
        {
            s.NonBuildingJobs = 0f;
            s.LastHouseholdReviewDay = -1;
        }
        command.Apply(c);
        RegionalPolitics.Review(c, n);
        Check(PoliticalCareers.Mandate(c, n) is null && party.Organisation == .8f && desk.LastSurvey == -1,
            "opening work counts alone cannot authorise a pledge or a political survey");
        foreach (var s in states)
        {
            s.LastHouseholdReviewDay = c.ElapsedDays;
            s.EmploymentTarget = s == local ? .3f : 1f;
        }
        RegionalPolitics.Review(c, n);
        Check(desk.Regions[local.MapIndex].Count == 1 && desk.Opened == 0 &&
            desk.Regions[local.MapIndex].Memory == 0, "first real observation is not a shock");
        Check(PoliticalMandates.MeasuredUnemployment(states) == CountryConditions.Unemployment(c, n),
            "the goal uses exactly the existing population weights");

        c.Construction.Clear();
        var d = c.Defines;
        d.ConstructionBudgetShare = 0f;
        d.ConstructionSitesInParallel = false;
        d.ConstructionTimeScale = 1f;
        n.Treasury = n.Gdp;
        n.DebtArrears = n.PaymentArrears = 0f;
        n.DebtCondition = DebtCondition.Current;
        n.EmployedShare = 1f;
        n.ConstructionCapacity = 1f;
        n.WeeklyBalance = 0;
        var fiscal = new AiFiscalAssessment(AiFiscalReason.Ready, n.Treasury, 0, .05f * n.Gdp, 0, 0, 0);
        float rate = CountryConditions.Unemployment(c, n);
        float target = rate - d.MandateJobsStep;
        var hash = CampaignFingerprint.Of(c);
        var plan = PoliticalMandates.PlanEmployment(c, n, fiscal, target, 175, 30);
        Check(plan.Region == local && plan.Additional > 0 && plan.Cost > 0 && plan.CompletionDays <= 175 &&
            plan.CompletionDays >= ConstructionCost.ExpectedDays(c, n, plan.Kind) + 30,
            "a real affordable site can hire only in the region with idle workers");
        Check(plan.Additional <= rate + .000001f && plan.Required >= d.MandateJobsStep - .000001f,
            "local labour caps the national gain without moving the target");
        Check(PoliticalMandates.PlanEmployment(c, n, fiscal, target, 30, 30).Region is null,
            "a build started after the review window is too late");
        Check(PoliticalMandates.PlanEmployment(c, n, fiscal with { Cash = fiscal.Reserve }, target, 175, 30)
            .Region is null, "projects cannot consume the operating reserve");
        Check(CampaignFingerprint.Of(c) == hash, "forecasts do not spend money, consume RNG or alter the world");
        n.EmployedShare = 0;
        Check(PoliticalMandates.PlanEmployment(c, n, fiscal, target, 175, 30).Region is null,
            "a national labour shortage is not bypassed");
        n.EmployedShare = 1f;
        command.Apply(c);
        var m = PoliticalCareers.Mandate(c, n);
        Check(m is { Active: true, Goal: "jobs" } && m.Target == target,
            "the same mandate opens once real observations exist");
        Delegation.Set(n, Delegation.Construction, false);
        Check(!PoliticalMandates.JobsInvestment(c, n, fiscal, out _, out _),
            "the elected cabinet cannot override manual construction");
        Delegation.Set(n, Delegation.Construction, true);
        Check(PoliticalMandates.JobsInvestment(c, n, fiscal, out var employer, out var kind) && employer == local,
            "the construction portfolio may propose a real job site");
        float oldRate = local.EmploymentTarget;
        new QueueConstructionCommand { IssuerId = n.Id, StateMapIndex = local.MapIndex, Building = kind }.Apply(c);
        Check(c.Construction.Count == 1 && local.EmploymentTarget == oldRate && m.Target == target,
            "the order enters the actual queue and does not award employment");
        var site = c.Construction[0];
        var queued = PoliticalMandates.PlanEmployment(c, n, fiscal, target, 175, 30);
        Check(queued.Region is null && queued.Pending > 0 && queued.Additional == 0,
            "a busy crew cannot be allocated twice; a timely existing site counts");
        site.DurationDays = 400;
        Check(PoliticalMandates.PlanEmployment(c, n, fiscal, target, 175, 30).Pending == 0,
            "an unfinished contract does not count towards this pledge");
        site.ProgressDays = 390;
        site.Paid = site.Cost * .975f;
        Check(PoliticalMandates.PlanEmployment(c, n, fiscal, target, 175, 30).Pending > 0,
            "the forecast uses remaining work and outstanding payments");
        site.Waiting = ConstructionQueue.Treasury;
        Check(PoliticalMandates.PlanEmployment(c, n, fiscal, target, 175, 30).Pending == 0,
            "a frozen site does not promise jobs");
    }

    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("Mandate employment: " + detail);
        Console.WriteLine("PASS mandate employment: " + detail);
    }
}
