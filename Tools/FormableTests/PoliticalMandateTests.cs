using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class PoliticalMandateTests
{
    [TestSuite("--political-mandate-only", Order = 3165, IncludeInDefaultRun = false,
        Description = "Dated cabinet commitments, common AI/player eligibility, electoral accountability and reload.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        try
        {
            var c = Scenario2024GoldenTests.MappedBootstrap(42);
            var n = c.NationByTag("POL");
            c.ConfigureSinglePlayer(n.Id);
            var before = CampaignFingerprint.Of(c);
            Promise(n, "inflation").Apply(c);
            PoliticalMandates.Review(c, n);
            Check(before == CampaignFingerprint.Of(c) && PoliticalCareers.Mandate(c, n) is null,
                "no careers, no mandate changes");
            new StartPoliticalCareersCommand { IssuerId = n.Id }.Apply(c);
            var party = PartyPolitics.RulingOf(n);
            Check(party is not null && PoliticalCareers.Incumbent(c, n) > 0, "an identified cabinet in Poland");
            n.Inflation = .08f;
            n.PublicDebt = n.Gdp * .70f;
            party.Organisation = .6f;
            party.Cohesion = .55f;
            c.Defines.PoliticalMandatesEnabled = false;
            Promise(n, "inflation").Apply(c);
            Check(PoliticalCareers.Mandate(c, n) is null && PoliticalMandates.Choices(c, n).Count == 0,
                "a mod can disable mandates independently");
            c.Defines.PoliticalMandatesEnabled = true;
            before = CampaignFingerprint.Of(c);
            PoliticalMandates.Summary(c, n);
            var choices = PoliticalMandates.Choices(c, n);
            Check(choices.Count == 3 && choices[0].Refusal == "" && CampaignFingerprint.Of(c) == before,
                "opening all options leaves the campaign untouched");
            Promise(n, "invalid").Apply(c);
            Check(CampaignFingerprint.Of(c) == before, "unknown goal rejected without charge");
            n.Inflation = .01f;
            Promise(n, "inflation").Apply(c);
            Check(PoliticalCareers.Mandate(c, n) is null && PoliticalMandates.Choices(c, n)[0].Refusal.Length > 0,
                "low inflation cannot be pledged into deflation");
            n.Inflation = .08f;
            party.Organisation = c.Defines.OrganisationFloor;
            Promise(n, "inflation").Apply(c);
            Check(PoliticalCareers.Mandate(c, n) is null && PoliticalMandates.Choices(c, n)[0].Refusal.Length > 0,
                "the command and panel enforce the same organisation cost");
            party.Organisation = .6f;

            Check(NetworkCommandCodec.TryEncode(Promise(n, "inflation"), out var type, out var json),
                "command can be encoded");
            Check(NetworkCommandCodec.TryDecode(type, json, out var decoded), "command can be decoded");
            decoded.Apply(c);
            var m = PoliticalCareers.Mandate(c, n);
            var step = c.Defines.PopularityReviewDays;
            Check(m is { Active: true } && m.PartyId == party.Id && m.PersonId == PoliticalCareers.Incumbent(c, n)
                && m.Baseline == .08f && m.Target < m.Baseline && (m.DueDay + n.Id) % step == 0 &&
                party.Organisation == .6f - c.Defines.MandateOrganisationCost, "dated promise locked to its cabinet");
            before = CampaignFingerprint.Of(c);
            Promise(n, "debt").Apply(c);
            Check(PoliticalMandates.Choices(c, n).Count == 0 && CampaignFingerprint.Of(c) == before,
                "a second command cannot change the active goal or charge twice");
            m.DueDay++;
            Check(CampaignFingerprint.Of(c) != before, "the deadline participates in the campaign fingerprint");
            m.DueDay--;
            var reload = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, "mandate"), "mandate");
            Check(reload.Success, "snapshot reload succeeded (" + reload.Warning + ")");
            Check(PoliticalCareers.Mandate(reload.Campaign, reload.Campaign.NationById(n.Id))
                is { Active: true } other && other.PersonId == m.PersonId && other.Target == m.Target &&
                other.DueDay == m.DueDay, "active commitment survives a network snapshot");
            var trust = Trust(c, n);
            n.Inflation = m.Target;
            ReviewDay(c, n, m.DueDay - step);
            Check(m.Active && m.MetAtReview && m.Kept == 0 && Trust(c, n) == trust,
                "early success gives no instant credit");
            ReviewDay(c, n, m.DueDay);
            Check(!m.Active && m.Kept == 1 && party.Cohesion > .55f && Trust(c, n) > trust,
                "sustained success lifts the governing party and the same leader");
            before = CampaignFingerprint.Of(c);
            PoliticalMandates.Review(c, n);
            Promise(n, "debt").Apply(c);
            Check(CampaignFingerprint.Of(c) == before, "the verdict cannot repeat and the pause survives it");
            SetDay(c, m.NextDay);
            Promise(n, "debt").Apply(c);
            Check(m.Active && m.Goal == "debt" && m.Kept == 1, "the cabinet can make a new commitment after the pause");
            var cohesion = party.Cohesion;
            trust = Trust(c, n);
            ReviewDay(c, n, m.DueDay - step);
            n.PublicDebt = 0f;
            ReviewDay(c, n, m.DueDay);
            Check(m.Broken == 1 && !m.Active && party.Cohesion < cohesion && Trust(c, n) < trust,
                "one final favourable reading cannot erase a missed penultimate target");
            SetDay(c, m.NextDay);
            n.Inflation = .08f;
            Promise(n, "inflation").Apply(c);
            cohesion = party.Cohesion;
            trust = Trust(c, n);
            var oldId = party.Id;
            party.Id += ".replacement";
            ReviewDay(c, n, m.StartDay + step);
            party.Id = oldId;
            Promise(n, "inflation").Apply(c);
            Check(!m.Active && m.Interrupted == 1 && m.LastOutcome == "interrupted" && party.Cohesion == cohesion &&
                Trust(c, n) == trust && m.NextDay > m.DueDay, "the successor gets neither the reward nor a fresh deadline");

            var entry = ScenarioLibrary.Discover(Array.Empty<string>(), "").First(e => e.Id == "1986");
            var coldWar = ScenarioLibrary.Create(entry, 42);
            var poland = coldWar.NationByTag("POL");
            coldWar.ConfigureSinglePlayer(poland.Id);
            new StartPoliticalCareersCommand { IssuerId = poland.Id }.Apply(coldWar);
            var ruling = PartyPolitics.RulingOf(poland);
            Check(ruling is not null, "1986 also has an identified ruling party");
            ruling.Organisation = .6f;
            poland.Inflation = .08f;
            Promise(poland, "inflation").Apply(coldWar);
            Check(PoliticalCareers.Mandate(coldWar, poland) is { Active: true }, "1986 government can pledge a target");
            var bot = coldWar.NationByTag("USA");
            PartyPolitics.PrepareForCareers(coldWar, bot);
            PoliticalCareers.Sync(coldWar, bot);
            var botParty = PartyPolitics.RulingOf(bot);
            botParty.Organisation = .6f;
            bot.Inflation = .99f;
            PoliticalMandates.Review(coldWar, bot);
            Check(PoliticalCareers.Mandate(coldWar, bot) is { Active: true, Goal: "inflation" } &&
                botParty.Organisation == .6f - coldWar.Defines.MandateOrganisationCost,
                "AI responds to the strongest pressure and pays the same price");
        }
        finally { ScenarioHistory.UseBase(); }
    }

    private static AdoptPoliticalMandateCommand Promise(Nation n, string goal) =>
        new() { IssuerId = n.Id, Goal = goal };

    private static float Trust(Campaign c, Nation n) =>
        PoliticalCareers.Leaders(c, n).Single(p => p.Incumbent).Trust;

    private static void SetDay(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);

    private static void ReviewDay(Campaign c, Nation n, int day)
    {
        SetDay(c, day);
        PoliticalMandates.Review(c, n);
    }

    private static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException("Political mandate: " + description);
        Console.WriteLine("PASS political mandate: " + description);
    }
}
