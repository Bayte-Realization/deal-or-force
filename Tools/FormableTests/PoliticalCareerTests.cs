using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class PoliticalCareerTests
{
    [TestSuite("--political-careers-only", Order = 3172, IncludeInDefaultRun = false,
        Description = "Political careers, personal records, replacement, archives, fiscal commitments and replay.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        var c = Scenario2024GoldenTests.MappedBootstrap(42);
        var n = c.NationByTag("POL");
        c.ConfigureSinglePlayer(n.Id);
        var begin = new StartPoliticalCareersCommand { IssuerId = n.Id };
        var legacy = SaveSystem.ExportNetworkSnapshot(c, "");
        var original = CampaignFingerprint.Of(c);
        var rng = c.Random.State;
        Check(PoliticalCareers.Leaders(c, n).Count == 0 && !PoliticalCareers.Enabled(c), "opt-in only");
        c.Defines.PoliticalCareersAvailable = false;
        begin.Apply(c);
        c.Defines.PoliticalCareersAvailable = true;
        new StartPoliticalCareersCommand { IssuerId = 999999 }.Apply(c);
        Check(original == CampaignFingerprint.Of(c), "disabled feature and invalid issuer leave baseline intact");
        var old = SaveSystem.ImportNetworkSnapshot(legacy, "");
        Check(old.Success && !PoliticalCareers.Enabled(old.Campaign) && old.Campaign.Characters.Count == 0,
            "legacy snapshot does not seed a new political system");
        Check(NetworkCommandCodec.TryEncode(begin, out var commandType, out var json) &&
              NetworkCommandCodec.TryDecode(commandType, json, out _), "start command round trip");

        c.Commands.Enqueue(begin);
        c.Commands.ApplyAll(c);
        var leaders = PoliticalCareers.Leaders(c, n);
        var incumbent = leaders.Single(p => p.Incumbent);
        Check(incumbent.Name == Rulers.HeadOfGovernment(c, n).Name, "existing prime minister retained");
        Check(leaders.Count(p => p.PartyId.Length > 0) == n.Parties.Parties.Count,
            "one identity per party, with the sitting executive already accounted for");
        Check(c.Random.State == rng, "seeding never consumes the shared random stream");
        var active = CampaignFingerprint.Of(c);
        begin.Apply(c);
        for (int i = 0; i < 10; i++) _ = PoliticalCareers.Leaders(c, n);
        Check(active != original && active == CampaignFingerprint.Of(c), "idempotent activation and pure readout");
        var party = PartyPolitics.RulingOf(n);
        n.PublicDebt = n.Gdp * .8f;
        n.Treasury = n.Gdp * .10f;
        party.Organisation = .70f;
        new AdoptPoliticalMandateCommand { IssuerId = n.Id, Goal = "debt" }.Apply(c);
        Check(PoliticalCareers.Mandate(c, n) is { Active: true }, "debt mandate accepted");
        var debt = n.PublicDebt;
        var cash = n.Treasury;
        var budget = new AiFiscalAssessment(AiFiscalReason.Ready, cash, 0, cash * .9f, 0, 0, 0);
        PoliticalMandates.PayDownDebt(c, n, budget with { Arrears = .1f });
        Check(cash == n.Treasury && debt == n.PublicDebt, "overdue bills take precedence");
        PoliticalMandates.PayDownDebt(c, n, budget);
        Check(n.PublicDebt < debt && n.Treasury >= budget.Reserve &&
            Math.Abs(debt - n.PublicDebt - (cash - n.Treasury)) < .001f, "actual repayment inside available cash");
        var snapshot = SaveSystem.CampaignSave.Capture(c, "");
        var originalId = incumbent.PersonId;
        var priorHash = CampaignFingerprint.Of(c);
        var packed = SaveSystem.ExportNetworkSnapshot(c, "");
        var reload = SaveSystem.ImportNetworkSnapshot(packed, "");
        Check(reload.Success && PoliticalCareers.Incumbent(reload.Campaign, reload.Campaign.NationById(n.Id)) == originalId,
            "incumbent id after reload");
        Check(CampaignFingerprint.Of(reload.Campaign) == priorHash, "full fingerprint including all careers after reload");
        Rulers.ReplaceHeadOfGovernment(c, n, "ruler_died");
        Check(PoliticalCareers.Mandate(c, n) is { Active: false, Interrupted: 1 } &&
            PoliticalCareers.Incumbent(c, n) != incumbent.PersonId, "succession immediately interrupts prior cabinet obligation");
        Check(snapshot.PoliticalRosters[n.Id].ExecutiveId == originalId && snapshot.PoliticalRosters[n.Id].Mandate.Active,
            "background snapshot independent of the next administration");
        Check(PoliticalCareers.Leaders(c, n).Single(p => p.PersonId == originalId).PartyId == "", "departed incumbent cannot lead a party");
        var initial = c.Characters.Count;
        for (int i = 0; i < 100; i++) Rulers.ReplaceHeadOfGovernment(c, n, "ruler_died");
        Check(c.Characters.Count <= initial + 7, "the personal archive is bounded after one hundred successions");
        var current = PoliticalCareers.Incumbent(c, n);
        Check(current > originalId + 90 && c.Characters.Records.ToArray().Select(p => p.CharacterId).Distinct().Count() == c.Characters.Count,
            "recycling archive storage never recycles a person's id");
        c.HomelandChanges = 3;
        for (int i = 0; i < 12; i++) PoliticalCareers.RecordMandate(c, n, current, "jobs", i % 2 == 0);
        Check(PoliticalCareers.Leaders(c, n).Single(p => p.PersonId == current).History.Length == 8,
            "career retains the latest eight events");
        var after = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
        Check(after.Success && after.Campaign.HomelandChanges == 3 &&
            CampaignFingerprint.Of(after.Campaign) == CampaignFingerprint.Of(c), "archive and homeland revision round trip");
    }

    private static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException("Political careers: " + description);
        Console.WriteLine("PASS political careers: " + description);
    }
}
