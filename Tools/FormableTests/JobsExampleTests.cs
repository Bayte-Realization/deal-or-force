using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class JobsExampleTests
{
    [TestSuite("--jobs-examples-only", Order = 3199, IncludeInDefaultRun = false,
        Description = "Paid local employment evidence, neighbouring mandates and construction authority.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        try { Verify(); }
        finally { ScenarioHistory.UseBase(); }
    }

    private static void Verify()
    {
        var c = Scenario2024GoldenTests.MappedBootstrap(42);
        var de = c.NationByTag("DEU");
        var pl = c.NationByTag("POL");
        Check(c.Defines.JobsExamplesEnabled && SaveSystem.CampaignSave.Capture(c, "").JobsExampleLifetimeDays is null,
            "new rules are available without adding exchange state to an ordinary 2024 world");
        c.ConfigureSinglePlayer(pl.Id);
        var d = c.Defines;
        d.JobsExamplesEnabled = d.RegionalPoliticsEnabled = true;
        d.PopularityReviewDays = 7;
        d.RegionalReviewDays = 28;
        d.RegionalJobShock = d.RegionalJobsGap = 1f;
        d.MandateDurationDays = 182;
        d.ConstructionBudgetShare = 0;
        d.ConstructionSitesInParallel = false;
        d.ConstructionTimeScale = 1;
        c.Construction.Clear();
        var source = Prepare(c, de);
        var local = Prepare(c, pl);
        PoliticalCareers.Begin(c, pl);
        PartyPolitics.PrepareForCareers(c, de);
        PoliticalCareers.Sync(c, de);
        RegionalPolitics.Review(c, de);
        var party = PartyPolitics.RulingOf(pl);
        party.Organisation = .8f;
        var relation = CampaignDiplomacy.Get(c, de.Id, pl.Id);
        relation.Stance = DiplomaticStance.Friendly;
        float rate = PoliticalMandates.MeasuredUnemployment(c.StatesOf(pl));
        float target = rate - d.MandateJobsStep;
        var budget = AiFiscalPolicy.Assess(c, pl, d.AiBuildTreasuryFloor);
        var basePlan = PoliticalMandates.PlanEmployment(c, pl, budget, target, 175, 30);
        Check(basePlan.Region == local && basePlan.Cost > 0, "a real affordable destination exists");

        PoliticalMandate Term(bool complete, bool hires, bool oldVacancies = false)
        {
            if (PoliticalCareers.Mandate(c, de) is { } past) Day(c, past.NextDay);
            source.EmploymentTarget = .25f;
            Workers(source, oldVacancies ? .10f : .25f);
            RegionalPolitics.Review(c, de);
            PartyPolitics.RulingOf(de).Organisation = .8f;
            new AdoptPoliticalMandateCommand { IssuerId = de.Id, Goal = "jobs" }.Apply(c);
            var m = PoliticalCareers.Mandate(c, de);
            Check(m is { Active: true, JobsAudit: not null }, "fresh commitment opens one audit");
            if (complete)
            {
                new QueueConstructionCommand
                    { IssuerId = de.Id, StateMapIndex = source.MapIndex, Building = basePlan.Kind }.Apply(c);
                var site = c.Construction.Single();
                Check(m.JobsAudit.FinishedDay == -1, "ordering a site is not employment evidence");
                Day(c, m.StartDay + 1);
                // Place a real site just before its last instalment, then let the
                // normal construction system debit the treasury and complete it.
                site.Paid = site.Cost * .9999f;
                site.ProgressDays = site.DurationDays * .9999f;
                // A last instalment this small would round out of a GDP-sized
                // single-precision balance. Measure it against the project price.
                de.Treasury = site.Cost * 2f;
                var opening = de.Treasury;
                ConstructionSystem.Tick(c);
                Check(m.JobsAudit.FinishedDay == c.ElapsedDays && c.Construction.Count == 0 &&
                    de.Treasury < opening, $"payment and completion before hiring (day={c.ElapsedDays}, " +
                    $"audit={m.JobsAudit.FinishedDay}, sites={c.Construction.Count}, cost={site.Cost:R}, paid={site.Paid:R}, " +
                    $"cash={opening:R}->{de.Treasury:R}, last survey={c.PoliticalRosters[de.Id].Regional.LastSurvey})");
                de.Treasury = de.Gdp;
            }
            source.EmploymentTarget = .85f;
            if (hires) Workers(source, oldVacancies ? .20f : .80f);
            Day(c, m.DueDay - 7);
            RegionalPolitics.Review(c, de);
            PoliticalMandates.Review(c, de);
            Check(m is { Active: true, MetAtReview: true, JobsExample: null }, "one national review is insufficient");
            Day(c, m.DueDay);
            PoliticalMandates.Review(c, de);
            Check(!m.Active && m.LastOutcome == "kept", "the original national goal held twice");
            return m;
        }

        Check(Term(false, true).JobsExample is null, "a general recovery does not prove a project");
        Check(Term(true, false).JobsExample is null, "more theoretical places without workers do not qualify");
        Check(Term(true, true, oldVacancies: true).JobsExample is null,
            "filling pre-existing vacancies alone is not evidence for the new project");
        var mandate = Term(true, true);
        var proof = mandate.JobsExample;
        Check(proof is { Adopted: 0, LocalGain: > 0 } && proof.Kind == BuildingCatalog.IdOf(basePlan.Kind),
            "a documented local gain and two national reviews publish the actual project kind");
        RegionalPolitics.Review(c, pl);
        var published = proof.PublishedDay;
        AdoptPoliticalMandateCommand Import(int day) => new()
            { IssuerId = pl.Id, SourceId = de.Id, SourceDay = day, Goal = "jobs" };
        void Reject(string reason, int day)
        {
            var before = CampaignFingerprint.Of(c);
            Import(day).Apply(c);
            Check(CampaignFingerprint.Of(c) == before && proof.Adopted == 0 &&
                PoliticalCareers.Mandate(c, pl) is null, reason);
        }
        var hash = CampaignFingerprint.Of(c);
        var offer = PoliticalMandates.Choices(c, pl).Single(p => p.Goal == "jobs" && p.SourceId == de.Id);
        _ = PoliticalMandates.ExampleSummary(c, de, false);
        Check(offer.Refusal == "" && offer.SourceDay == published && CampaignFingerprint.Of(c) == hash,
            "a neighbour sees a feasible option without spending, touching RNG or mutating state");
        Reject("stale publication date", published - 1);
        relation.Stance = DiplomaticStance.Rival;
        Reject("rival cabinet", published);
        relation.Stance = DiplomaticStance.Friendly;
        var owner = source.NationMapIndex;
        source.NationMapIndex = pl.MapIndex;
        Reject("the source no longer controls the site", published);
        source.NationMapIndex = owner;
        var history = c.PoliticalRosters[pl.Id].Regional.Regions[local.MapIndex];
        var previous = history.Before;
        history.Jobs[history.Count - 2] = 1f;
        Reject("temporary loss of jobs is not a persistent local gap", published);
        history.Jobs[history.Count - 2] = previous;
        var cash = pl.Treasury;
        pl.Treasury = 0;
        Reject("insufficient local operating reserve", published);
        pl.Treasury = cash;
        d.JobsExamplesEnabled = false;
        Reject("disabled exchange", published);
        d.JobsExamplesEnabled = true;
        d.JobsExampleLifetimeDays = 1;
        Day(c, published + 2);
        Reject("expired offer", published);
        d.JobsExampleLifetimeDays = 730;
        var price = party.Organisation;
        var command = Import(published);
        Check(NetworkCommandCodec.TryEncode(command, out var type, out var json), "existing pledge command encodes");
        Check(NetworkCommandCodec.TryDecode(type, json, out var decoded), "existing pledge command decodes");
        decoded.Apply(c);
        var saved = PoliticalCareers.Mandate(c, pl);
        Check(saved is { Active: true, JobsAudit: not null } && saved.JobsAudit.SourceId == de.Id &&
            saved.JobsAudit.ImportedKind == proof.Kind && saved.Target == target && proof.Adopted == 1 &&
            party.Organisation == price - d.MandateOrganisationCost && pl.Treasury == cash &&
            c.Construction.Count == 0 && PoliticalMandates.MeasuredUnemployment(c.StatesOf(pl)) == rate,
            "one political price, same target and no free construction or jobs");
        hash = CampaignFingerprint.Of(c);
        command.Apply(c);
        Check(hash == CampaignFingerprint.Of(c), "a repeated command cannot charge twice");
        saved.JobsAudit.SourceDay--;
        Check(hash != CampaignFingerprint.Of(c), "import identity participates in the fingerprint");
        saved.JobsAudit.SourceDay++;
        var copy = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
        Check(copy.Success && PoliticalCareers.Mandate(copy.Campaign, copy.Campaign.NationById(pl.Id))?.JobsAudit?.SourceDay == published &&
            PoliticalCareers.Mandate(copy.Campaign, copy.Campaign.NationById(de.Id))?.JobsExample?.Adopted == 1,
            "local project, publication and import survive a snapshot " + copy.Warning);
        Delegation.Set(pl, Delegation.Construction, false);
        Check(!PoliticalMandates.JobsInvestment(c, pl, budget, out _, out _), "manual authority is retained");
        Delegation.Set(pl, Delegation.Construction, true);
        Check(PoliticalMandates.JobsInvestment(c, pl, budget, out var site, out var kind) &&
            site == local && kind == basePlan.Kind, "delegated investment uses a domestic site and a real project");
        CompareForecasts(c, pl, local, budget, saved);

        // A subsequent, ordinary pledge did not request the method. Only an
        // accepted order on the cabinet's own construction turn should adopt it.
        Day(c, saved.DueDay);
        PoliticalMandates.Review(c, pl);
        Day(c, saved.NextDay);
        RegionalPolitics.Review(c, pl);
        party.Organisation = .8f;
        new AdoptPoliticalMandateCommand { IssuerId = pl.Id, Goal = "jobs" }.Apply(c);
        var next = PoliticalCareers.Mandate(c, pl);
        Check(next is { Active: true, JobsAudit.SourceId: -1 }, "a domestic mandate remains available");
        Day(c, next.StartDay + 1);
        var reserve = party.Organisation;
        hash = CampaignFingerprint.Of(c);
        Check(PoliticalMandates.JobsInvestment(c, pl, budget, out var planned, out var plannedKind, out var advice) &&
            advice.Example == proof && planned == local && plannedKind == basePlan.Kind &&
            CampaignFingerprint.Of(c) == hash, "reconsidering a viable example does not count as adoption");
        foreach (var army in c.Armies) if (army.NationId == pl.Id) army.SupplyCongestion = 1;
        AiStatecraft.PlanConstruction(c, pl);
        Check(next.JobsAudit.SourceId == de.Id && next.JobsAudit.ImportedDay == c.ElapsedDays &&
            next.JobsAudit.SourceDay == published && proof.Adopted == 2 &&
            c.Construction.Any(p => p.NationId == pl.Id && p.Building == plannedKind && p.StateMapIndex == local.MapIndex) &&
            next.Target == target && party.Organisation == reserve && cash == pl.Treasury,
            "a real monthly order can borrow later, without a second pledge or free employment");
        d.JobsExampleLifetimeDays = 876;
        var reloaded = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
        Check(reloaded.Success && reloaded.Campaign.Defines.JobsExamplesEnabled &&
            reloaded.Campaign.Defines.JobsExampleLifetimeDays == 876 &&
            PoliticalCareers.Mandate(reloaded.Campaign, reloaded.Campaign.NationById(pl.Id))
            ?.JobsAudit?.ImportedDay == c.ElapsedDays, "late publication identity survives reload " + reloaded.Warning);
        PoliticalMandates.ForgetEmploymentRegion(c, de, source.MapIndex);
        Check(mandate.JobsExample is null && mandate.JobsAudit.FinishedDay == -1 &&
            next.JobsAudit.SourceId == de.Id, "lost regional evidence does not erase a neighbour's own decision");
        d.JobsExamplesEnabled = false;
        var disabled = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
        Check(disabled.Success && !disabled.Campaign.Defines.JobsExamplesEnabled,
            "an omitted rule cannot turn exchange on when an older or disabled career reloads");
    }

    private static void CompareForecasts(Campaign c, Nation n, ScenarioState local, AiFiscalAssessment budget,
        PoliticalMandate pledge)
    {
        int days = pledge.DueDay - c.Defines.PopularityReviewDays - c.ElapsedDays;
        var plan = PoliticalMandates.PlanEmployment(c, n, budget, pledge.Target, days, 0);
        var ordinary = PoliticalMandates.ProjectEmployment(c, n, plan, days);
        var other = c.StatesOf(n).First(s => s != local && !LakeRegions.IsWaterState(s));
        Check(ordinary.ExpectedWorkers > 0 && ordinary.ScoreAfterSurvey < ordinary.Score,
            "a real project leaves survey time for local hiring");
        var candidate = ordinary with { Region = other, Score = ordinary.ScoreAfterSurvey,
            ExpectedWorkers = ordinary.ExpectedWorkers * 1.1f };
        Check(PoliticalMandates.PreferEmployment(ordinary, candidate, default),
            "within one survey of the ordinary score, strictly more hires can change the region");
        Check(!PoliticalMandates.PreferEmployment(ordinary, candidate with { Score = MathF.BitDecrement(candidate.Score) }, default),
            "a lower score outside the survey window cannot buy priority");
        Check(!PoliticalMandates.PreferEmployment(ordinary, candidate with { ExpectedWorkers = ordinary.ExpectedWorkers }, default),
            "a tie keeps the domestic plan");
        Check(!PoliticalMandates.PreferEmployment(ordinary, candidate with { Additional = 0 }, default),
            "worker count cannot excuse a smaller contribution to the national pledge");
        var history = c.PoliticalRosters[n.Id].Regional.Regions[local.MapIndex];
        var previous = history.Before;
        history.Jobs[history.Count - 2] = 1;
        Check(PoliticalMandates.ProjectEmployment(c, n, plan, days).ExpectedWorkers == 0,
            "one bad survey cannot establish a persistent pool of workers");
        history.Jobs[history.Count - 2] = previous;
        Check(PoliticalMandates.ProjectEmployment(c, n, plan, plan.CompletionDays).ExpectedWorkers == 0,
            "no post-completion survey means no forecast hires");
        float speed = c.Defines.HouseholdEmploymentApproach;
        c.Defines.HouseholdEmploymentApproach = 0;
        Check(PoliticalMandates.ProjectEmployment(c, n, plan, days).ExpectedWorkers == 0,
            "frozen household employment produces no hiring premium");
        c.Defines.HouseholdEmploymentApproach = speed;
        c.Defines.JobsExamplesEnabled = false;
        Check(PoliticalMandates.JobsInvestment(c, n, budget, out var original, out var building, out var advice) &&
            original == plan.Region && building == plan.Kind && advice.SourceId == -1 && !advice.Redirected,
            "disabling exchange restores the exact local choice even after an import");
        c.Defines.JobsExamplesEnabled = true;
    }

    private static ScenarioState Prepare(Campaign c, Nation n)
    {
        var states = c.StatesOf(n);
        var local = states.Where(s => !LakeRegions.IsWaterState(s)).MaxBy(s => s.Population)!;
        foreach (var s in states)
        {
            s.NonBuildingJobs = 0;
            s.LastHouseholdReviewDay = c.ElapsedDays;
            s.EmploymentTarget = s == local ? .25f : 1f;
        }
        Workers(local, .25f);
        n.Treasury = n.Gdp;
        n.DebtArrears = n.PaymentArrears = 0;
        n.DebtCondition = DebtCondition.Current;
        n.EmployedShare = n.ConstructionCapacity = 1;
        n.WeeklyBalance = 0;
        return local;
    }

    private static void Workers(ScenarioState s, float rate)
    {
        if (s.PopulationGroups.Count == 0) s.PopulationGroups.Add(new PopulationGroup { Size = s.Population });
        foreach (var group in s.PopulationGroups) group.Employment = rate;
    }

    private static void Day(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException("Jobs examples: " + message);
        Console.WriteLine("PASS jobs examples: " + message);
    }
}
