using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class SuccessionBriefTests
{
    [TestSuite("--succession-brief-only", IncludeInDefaultRun = false,
        Description = "A ruler inherits a live programme at the actual seat. Timing, elections, privacy and v2 saves.")]
    public static void Run()
    {
        var language = Loc.Language;
        try
        {
            Loc.Language = "english";
            var c = Campaign.CreateBootstrap(47);
            Check(ScenarioWorldCheck.AttachMap(c, out _), "real map attached");
            var n = c.NationByTag("POL");
            var other = c.NationByTag("DEU");
            c.ConfigureSinglePlayer(n.Id);
            var province = CapitalCore.EffectiveProvinceId(c, n);
            var seat = c.StateByMapIndex(c.ProvinceMap.ProvinceToState[province]);
            Check(province > 0 && seat.NationMapIndex == n.MapIndex, "the current seat is on owned ground");
            var former = Rulers.HeadOfState(c, n).Name;
            n.Treasury = 100;
            n.PoliticalPoints = 100;
            new TakeDecisionCommand { IssuerId = n.Id, DecisionId = "anti_corruption" }.Apply(c);
            var modifier = n.Modifiers.Single(a => a.Id == "revenue_compliance_audit");
            Check(modifier.ExpiresDay == 270 && n.DecisionAvailableDay["anti_corruption"] == 600,
                "the audit and the waiting period run on different schedules");

            SetDay(c, 1);
            Rulers.ReplaceHeadOfState(c, n, "ruler_died");
            var entry = c.Chronicle.Entries.Single(e => e.Handover is not null);
            var policy = entry.Handover;
            Check(entry.Day == 1 && !entry.Public && entry.ActorId == n.Id &&
                  policy.Previous == former && policy.Incoming == n.HeadOfStateName &&
                  policy.Cause == "ruler_died" && !policy.Cabinet && policy.RegionId == seat.Id &&
                  policy.EraKey == "The world in 2024" && policy.Expires == 270 && policy.Began == 0,
                "first day stores the names, cause, seat, era and the actual expiry");
            var fingerprint = CampaignFingerprint.Of(c);
            var english = Read(c, n);
            Check(english.Contains(former) && english.Contains(n.HeadOfStateName) &&
                  english.Contains(seat.DisplayName) && english.Contains("After the death") &&
                  english.Contains("Anti-corruption drive") && english.Contains("27 September 2024") &&
                  english.Contains("Tax efficiency") && english.Contains("+6%") &&
                  english.Contains("Construction cost") && english.Contains("+2%"),
                "the English entry explains the benefit, price and date: " + english);
            Check(!NewsFeed.Lines(c).Any(l => l.Kind == SuccessionBrief.Kind) &&
                  !c.Chronicle.Read(other.Id, n.Id, false).Contains(entry) &&
                  !c.Chronicle.Read(n.Id, n.Id, true).Contains(entry),
                "the note stays out of the public feed and foreign files");

            Loc.Language = "russian";
            var russian = Read(c, n);
            Check(russian.Contains(former) && russian.Contains(n.HeadOfStateName) &&
                  russian.Contains(seat.DisplayName) && russian.Contains("уходит из жизни") &&
                  russian.Contains(Loc.Get("Anti-corruption drive")) && russian.Contains("27 сентября 2024") &&
                  russian.Contains("Собираемость налогов") && russian.Contains("Стоимость строительства") &&
                  russian.Contains(Loc.Get("The world in 2024")) && !russian.Contains("succession."),
                "Russian renders the same historical facts: " + russian);
            Check(CampaignFingerprint.Of(c) == fingerprint, "reading the journal in either language never advances the world");
            Check(!CampaignChronicle.Read(c, n, other).Any(l => l.Kind == SuccessionBrief.Kind),
                "a foreign reader cannot inspect the handover");
            c.ObserverMode = true;
            Check(!CampaignChronicle.Read(c, n, n).Any(l => l.Kind is "decision_taken" or SuccessionBrief.Kind) &&
                  !ChartMarkers.For(c, n.Id, new[] { 0, 1 }).Any(m => m.Kind == SuccessionBrief.Kind) &&
                  NewsFeed.TextFor(c, entry).Length == 0 && !NewsFeed.Lines(c).Any(l => l.Kind == SuccessionBrief.Kind),
                "an observer has no private record, chart mark or news line");
            c.ObserverMode = false;
            c.ConfigureSinglePlayer(other.Id);
            Check(!CampaignChronicle.Read(c, n).Any(l => l.Kind is "decision_taken" or SuccessionBrief.Kind) &&
                  !ChartMarkers.For(c, n.Id, new[] { 0, 1 }).Any(m => m.Kind == SuccessionBrief.Kind),
                "the name of a country on a console command or chart grants no access");
            c.ConfigureSinglePlayer(n.Id);
            Loc.Language = "english";
            var old = JsonSerializer.Deserialize<ChronicleEntry>(
                """[9,0,2024,1,1,0,"ruler_changed",0,-1,"State","","","Name",true]""");
            Check(old.Handover is null && old.Place == "Name" && old.Public &&
                  JsonSerializer.Serialize(old) == """[9,0,2024,1,1,0,"ruler_changed",0,-1,"State","","","Name",true]""",
                "ordinary v2 rows keep their fourteen columns");
            var raw = JsonSerializer.Serialize(entry);
            var roundTrip = JsonSerializer.Deserialize<ChronicleEntry>(raw);
            using (var row = JsonDocument.Parse(raw))
                Check(row.RootElement.GetArrayLength() == 14 && roundTrip == (entry with { Handover = null }) &&
                    !roundTrip.Public, "the private entry has the same fourteen columns as every older v2 row");
            var history = c.Chronicle.Entries.ToArray();
            var stored = CampaignFingerprint.Of(c);
            c.Chronicle.Restore(history.Select(e => e with { Handover = null }));
            Check(!CampaignChronicle.Read(c, n).Any(l => l.Kind == SuccessionBrief.Kind) &&
                  CampaignFingerprint.Of(c) == stored,
                "dropping the optional presentation table leaves no empty heading or fingerprint change");
            var handovers = WorldChronicle.CaptureHandovers(history.ToList());
            Check(handovers.Count == 1 && handovers[entry.Sequence] == policy,
                "the auxiliary table includes only live handover rows");
            handovers[entry.Sequence] = policy with { Owner = other.Id };
            c.Chronicle.Restore(new[] { roundTrip }, handovers);
            Check(c.Chronicle.Entries.Single().Handover is null,
                "a foreign note cannot be attached by a matching sequence number alone");
            c.Chronicle.Restore(history);
            CheckScenarioPrivacy(policy);

            var folder = Directory.CreateTempSubdirectory("dof-succession-");
            try
            {
                SaveSystem.Save(folder.FullName, "handover", c, "");
                var loaded = SaveSystem.Load(folder.FullName, "handover", "", c.ProvinceMap.ProvinceCount);
                var resumed = loaded.Campaign ?? throw new InvalidDataException(loaded.Warning);
                var savedNation = resumed.NationByTag("POL");
                Check(SaveSystem.FormatVersion == 2 &&
                      resumed.Chronicle.Entries.Single(e => e.Handover is not null) == entry &&
                      Read(resumed, savedNation) == english,
                    "the normal v2 campaign save retains the private handover");
                savedNation.HeadOfStateName = "Later leader";
                savedNation.GovernmentSeatProvinceId = -1;
                savedNation.Modifiers.Clear();
                Check(Read(resumed, savedNation) == english, "later changes of ruler, seat and programmes cannot rewrite the day");
            }
            finally { folder.Delete(true); }

            Check(Rulers.OfficeOf(n).Dual && ElectoralPolitics.Eligible(n), "the elected office is the premier");
            var outgoing = Rulers.HeadOfGovernment(c, n).Name;
            SetDay(c, 2);
            n.Elections = new ElectionState { Government = n.Government, TransferOnDay = 2,
                Winner = "Eliza Kos", WinnerTrait = "reformer", WinnerBirthYear = 1972 };
            ElectoralPolitics.Tick(c);
            Check(c.Chronicle.Entries.Last(e => e.Handover is not null).Handover is
                  { Cabinet: true, Cause: "election_transfer", Incoming: "Eliza Kos" } winner &&
                  winner.Previous == outgoing && Read(c, n).Contains("After the election"),
                "an election records the actual incoming premier and the right predecessor");
            var count = c.Chronicle.Entries.Count(e => e.Handover is not null);
            SetDay(c, 3);
            Check(SuccessionBrief.Before(c, n, false, "succession") is null,
                "a later government cannot claim the earlier ruler's decision");
            n.HeadOfStateSinceDay = 0;
            Check(SuccessionBrief.Before(c, n, false, "succession") is not null,
                "a matching record, grant and term still establish the active policy");
            modifier.GrantedDay = 2;
            Check(SuccessionBrief.Before(c, n, false, "succession") is null,
                "an unrelated grant refreshing the same modifier is not the old policy");
            modifier.GrantedDay = 0;
            n.GovernmentSeatProvinceId = -1;
            Check(SuccessionBrief.Before(c, n, false, "succession") is null, "no invented seat after evacuation");
            n.GovernmentSeatProvinceId = 0;
            SetDay(c, 270);
            Rulers.ReplaceHeadOfState(c, n);
            Check(c.Chronicle.Entries.Count(e => e.Handover is not null) == count &&
                  n.DecisionAvailableDay["anti_corruption"] > c.ElapsedDays,
                "cooldown alone does not pass on an expired programme");
        }
        finally { Loc.Language = language; }
    }

    private static void CheckScenarioPrivacy(SuccessionBrief policy)
    {
        var sample = ExclaveSupplyTests.Rack();
        const string privateName = "unpublished-test-policy";
        sample.Chronicle.RecordHandover(sample, sample.Nations[0], policy with { Owner = 0, Decision = privateName });
        var export = SaveSystem.ExportScenarioJson(sample, "new_scenario");
        Check(!export.Contains(privateName) && !export.Contains("ChronicleHandovers"),
            "an exported scenario starts with neither private history nor an attached detail table");
        for (int i = 0; i < WorldChronicle.Capacity; ++i)
            sample.Chronicle.Record(sample, "decision_taken", 0, isPublic: false);
        Check(WorldChronicle.CaptureHandovers(sample.Chronicle.Entries.ToList()) is null,
            "private details leave the save when their journal entry leaves the ring");
    }

    [TestSuite("--succession-historical-only", IncludeInDefaultRun = false,
        Description = "An actual late Cold War cabinet handover keeps the original era and government seat.")]
    public static void Historical()
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1986"), 47);
        Check(ScenarioWorldCheck.AttachMap(c, out _) && c.HistoricalEra?.Id == "late_cold_war",
            "1986 campaign with live progression attached");
        var n = c.NationByTag("GBR");
        c.ConfigureSinglePlayer(n.Id);
        var earlier = Rulers.HeadOfGovernment(c, n).Name;
        var seat = c.StateByMapIndex(c.ProvinceMap.ProvinceToState[CapitalCore.EffectiveProvinceId(c, n)]);
        n.Treasury = 100;
        n.PoliticalPoints = 100;
        new TakeDecisionCommand { IssuerId = n.Id, DecisionId = "anti_corruption" }.Apply(c);
        Check(ModifierSystem.Has(n, "revenue_compliance_audit"), "an actual historical cabinet has a funded programme");
        Rulers.ReplaceHeadOfGovernment(c, n);
        var row = c.Chronicle.Entries.Single(e => e.Handover is not null);
        Check(row.Handover is { Cabinet: true, EraKey: "era.late_cold_war" } &&
              row.Handover.Previous == earlier && row.Handover.Incoming == n.HeadOfGovernmentName &&
              row.Handover.RegionId == seat.Id, "the historical premier and seat enter the journal");
        var shown = Read(c, n);
        c.HistoricalEra = null;
        c.ScenarioMeta.Era = "multipolar";
        Check(shown.Contains(Loc.Get("era.late_cold_war")) && Read(c, n) == shown,
            "a later era cannot change the time of an earlier transfer");
    }

    private static void SetDay(Campaign c, int day)
    {
        var date = new HistoricalDate(2024, 1, 1).AddDays(day);
        c.Date = new GameDate(date.Year, date.Month, date.Day);
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, 24L * day);
    }

    private static string Read(Campaign c, Nation n) =>
        CampaignChronicle.Read(c, n).First(l => l.Kind == SuccessionBrief.Kind).Text;

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Succession brief " + label);
        Console.WriteLine("PASS succession " + label);
    }
}
