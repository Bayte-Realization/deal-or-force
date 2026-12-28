using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class RegionalPoliticsTests
{
    [TestSuite("--regional-politics-only", Order = 3178, IncludeInDefaultRun = false,
        Description = "Regional memory, coalition bargaining, genuine economic recovery, spending permissions and saves.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        var c = Scenario2024GoldenTests.MappedBootstrap(42);
        var n = c.NationByTag("POL");
        c.ConfigureSinglePlayer(n.Id);
        c.Defines.PoliticsStrikesPlayers = true;
        var country = c.StatesOf(n);
        var s = country.OrderByDescending(x => x.Population).First();
        foreach (var state in country)
        {
            state.NonBuildingJobs = 0f;
            state.LastHouseholdReviewDay = c.ElapsedDays;
            state.EmploymentTarget = .9f;
        }
        n.Treasury = 100;
        n.PoliticalPoints = 100;
        var start = CampaignFingerprint.Of(c);
        RegionalPolitics.Review(c, n);
        Check(RegionalPolitics.Views(c,n).Count == 0 && start == CampaignFingerprint.Of(c), "pre-pilot campaign untouched");
        PoliticalCareers.Begin(c, n);
        var r = c.PoliticalRosters[n.Id];
        var desk = r.Regional;
        var ruling = PartyPolitics.RulingOf(n);
        var partner = n.Parties.Parties.First(x => x.Role != PartyRole.Ruling && x.Status == PartyStatus.Legal);
        foreach (var party in n.Parties.Parties)
        {
            party.Seats = 0;
            party.Role = PartyRole.Opposition;
        }
        ruling.Role = PartyRole.Ruling;
        ruling.Seats = .43f;
        partner.Role = PartyRole.Partner;
        partner.Seats = .16f;
        var opposition = n.Parties.Parties.First(x => x != ruling && x != partner);
        opposition.Seats = .41f;
        opposition.LeftGovernmentDay = 0;
        n.Parties.Minority = false;
        int day = 0;
        void At(int t)
        {
            day = t;
            typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, 24L * t);
            RegionalPolitics.Review(c, n);
        }
        void Respond(string choice, int region = -1)
        {
            c.Commands.Enqueue(new RegionalResponseCommand { IssuerId = n.Id, OpenDay = desk.Current?.OpenDay ?? -1, StateMapIndex = region < 0 ? s.MapIndex : region, Choice = choice });
            c.Commands.ApplyAll(c);
        }
        void Shock()
        {
            s.EmploymentTarget = .91f;
            At(Math.Max(desk.NextAppeal, day + 28));
            s.EmploymentTarget = .69f;
            At(day + 28);
            Check(desk.Current is { Agreed: false } a && a.Region == s.MapIndex, "local employment loss opens one appeal");
        }
        var originalState = s.MapIndex;
        Shock();
        Check(desk.Current.Partner == partner.Id && desk.Current.Severe, "regional sponsor is an actual junior partner");
        var hash = CampaignFingerprint.Of(c);
        var rng = c.Random.State;
        var choices = RegionalPolitics.Options(c, n, s.MapIndex);
        var cards = RegionalPolitics.Views(c, n);
        Check(cards.First().Region == originalState && cards.First().CanAnswer && choices.Count == 3 &&
            CampaignFingerprint.Of(c) == hash && c.Random.State == rng, "read-only view, prioritised issue, three options");
        Check(RegionalPolitics.HasPendingAnswer(c, n), "human cabinet has a pending regional answer");
        new RegionalResponseCommand { IssuerId = n.Id, StateMapIndex = s.MapIndex,
            OpenDay = desk.Current.OpenDay - 1, Choice = "relief" }.Apply(c);
        Check(hash == CampaignFingerprint.Of(c), "a stale order cannot respond to a new case in the same region");
        Respond("fake");
        Respond("relief", 0);
        Check(CampaignFingerprint.Of(c) == hash, "unknown response and wrong region have no effect");
        var cash = n.Treasury;
        n.Treasury = 0;
        Respond("relief");
        Check(desk.Current is not null && n.Treasury == 0 && RegionalPolitics.Options(c,n,s.MapIndex)[0].Refusal.Length > 0,
            "no spending with an empty treasury");
        n.Treasury = cash;
        var before = s.EmploymentTarget;
        Respond("relief");
        var paid = n.Treasury;
        Respond("relief");
        Check(n.Treasury < cash && n.Treasury == paid && desk.Relief == 1 && s.EmploymentTarget == before,
            "relief paid once, without fabricating employment");
        Check(partner.Role == PartyRole.Partner, "a settlement keeps the partner");
        Shock();
        var pp = n.PoliticalPoints;
        Respond("deal");
        Check(desk.Current.Agreed && n.PoliticalPoints == pp - c.Defines.RegionalPactPoints &&
            RegionalPolitics.JobsRegion(c, n) == originalState, "binding promise has a real political cost");
        var save = SaveSystem.ExportNetworkSnapshot(c, "");
        var restored = SaveSystem.ImportNetworkSnapshot(save, "");
        Check(restored.Success && restored.Campaign.PoliticalRosters[n.Id].Regional.Current.Agreed &&
            CampaignFingerprint.Of(restored.Campaign) == CampaignFingerprint.Of(c), "agreement and local attribution survive save and load");
        s.EmploymentTarget = desk.Current.Target + .01f;
        At(desk.Current.Deadline);
        Check(desk.Kept == 1 && desk.Current is null && partner.Role == PartyRole.Partner, "recovery honours the bargain");
        MissingReviewDate(c, n, s);
        var local = desk.Regions[s.MapIndex];
        var prior = local.Memory;
        var other = country.First(x => x.MapIndex != originalState);
        var neutral = desk.Regions[other.MapIndex].Memory;
        Shock();
        Respond("deal");
        At(desk.Current.Deadline);
        Check(desk.Broken == 1 && desk.Walkouts == 1 && partner.Role == PartyRole.Opposition &&
            partner.LeftGovernmentDay == day, "serious broken promise causes a real walkout");
        Check(n.Parties.CoalitionDeadlineDay > day, "loss of majority starts the ordinary negotiation clock");
        Check(local.Memory < prior && desk.Regions[other.MapIndex].Memory == neutral, "memory of a local loss stays local");
        Check(RegionalPolitics.VoteFactor(c,n,ruling.Id) < 1f && RegionalPolitics.VoteFactor(c,n,partner.Id) == 1f,
            "electoral cost belongs to the responsible party");
        Shock();
        At(desk.Current.Deadline);
        Check(desk.Rejected == 1, "unanswered appeal expires exactly once");
        Shock();
        var old = r.ExecutiveId;
        Rulers.ReplaceHeadOfGovernment(c, n);
        At(day + 7);
        Check(r.ExecutiveId != old && desk.Current is null && desk.Rejected == 1, "old obligations do not punish a successor");
        Shock();
        Delegation.Set(n, Delegation.Cabinet, true);
        Delegation.Set(n, Delegation.Construction, false);
        Delegation.Set(n, Delegation.Budget, false);
        cash = n.Treasury;
        At(day + 7);
        Check(n.Treasury == cash && desk.Current is { Agreed: false }, "cabinet waits for a new budget without committing player funds");
        At(desk.Current.Deadline - 7);
        Check(n.Treasury == cash && desk.Current is null && desk.Rejected == 2, "delegated cabinet respects manual budget and works");
        Check(RegionalPolitics.Views(c,n).All(v => v.EmploymentHistory.Length <= 6), "history storage bounded");
    }

    private static void MissingReviewDate(Campaign c, Nation n, ScenarioState state)
    {
        int date = state.LastHouseholdReviewDay;
        state.LastHouseholdReviewDay = -1;
        var save = SaveSystem.ExportNetworkSnapshot(c, "");
        state.LastHouseholdReviewDay = date;
        var result = SaveSystem.ImportNetworkSnapshot(save, "");
        Check(result.Success, "a save without the household date can still be read");
        var loaded = result.Campaign;
        var owner = loaded.NationById(n.Id);
        var region = loaded.StateByMapIndex(state.MapIndex);
        var regions = loaded.StatesOf(owner);
        var desk = loaded.PoliticalRosters[n.Id].Regional;
        Check(region.NonBuildingJobs >= 0f && region.LastHouseholdReviewDay < 0 &&
            float.IsNaN(PoliticalMandates.MeasuredUnemployment(regions)),
            "one undated region prevents a partial employment baseline");
        HouseholdEconomy.Review(loaded, owner, region, 0f);
        Check(region.LastHouseholdReviewDay == loaded.ElapsedDays &&
            float.IsFinite(PoliticalMandates.MeasuredUnemployment(regions)) &&
            desk.Kept == 1 && desk.Relief == 1 && desk.Current is null,
            "the next household review restores measurement without reopening settled cases");
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException("Regional politics: " + message);
        Console.WriteLine("PASS regional politics: " + message);
    }
}
