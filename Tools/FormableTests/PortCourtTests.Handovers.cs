// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

internal static partial class PortCourtTests
{
    [TestSuite("--port-handover-only", IncludeInDefaultRun = false,
        Description = "A port referral at succession, private first-day history, office, dates, lease and save continuity")]
    public static void Handovers()
    {
        using var catalogs = new ScenarioCatalogScope();
        string language = Loc.Language;
        try
        {
            Loc.Language = "english";
            SignedHearing();
            CabinetReply();
            NoHandover();
            TwoResponsibilities();
            SeparateTerms();
        }
        finally { Loc.Language = language; }
    }

    private static Campaign Referral(bool cabinet = false, int term = 0)
    {
        var c = World(disputed: !cabinet);
        var owner = c.Player;
        owner.Government = cabinet ? "parliamentary_republic" : "presidential_republic";
        owner.HeadOfStateName = "Ada Rivers";
        owner.HeadOfStateBirthYear = 1828;
        if (cabinet)
        {
            owner.HeadOfGovernmentName = "Helena Banks";
            owner.HeadOfGovernmentBirthYear = 1838;
            c.Nations[0].Treasury = .5f;
        }
        if (term != 0) c.LandArrangements.Single().EndDay = term;
        Week(c);
        Answer(c, owner.Id, c.PendingEvents.Single().Id, 2);
        Check(c.DeferredDecisions.Capture().Single().Signature?.Cabinet == cabinet, "the executive signed the referral");
        return c;
    }

    private static string Account(Campaign c) =>
        CampaignChronicle.Read(c, c.Nations[1]).Single(x => x.Kind == SuccessionBrief.Kind).Text;

    private static void SignedHearing()
    {
        var c = Reload(Referral());
        var owner = c.Nations[1];
        Day(c, 9);
        var booking = c.ScheduledEvents.Single();
        var hidden = EventCatalog.Find(booking.EventId);
        Rulers.ReplaceHeadOfState(c, owner, "ruler_died");
        var entry = c.Chronicle.Entries.Single(e => e.Handover is not null);
        Check(!entry.Public && entry.Day == 9 && entry.Handover is
            { Previous: "Ada Rivers", Cause: "ruler_died", EraKey: "era.imperialism",
              Port: { RegionId: "land_2", Day: 5, Appointment: 26, ReplyUntil: 0, Arrears: false } } &&
            entry.Handover.Incoming == owner.HeadOfStateName && entry.Handover.Expires == booking.Court.EndDay,
            "death, appointment, actual port outside the seat, lease end and original era");
        string english = CheckTranslations(c, owner, hidden);
        CheckPrivacy(c, owner, entry);
        c = Reload(c);
        var held = Deliver(c);
        Answer(c, 1, held.Id, 0);
        Check(c.PendingEvents.Contains(held), "the incoming ruler cannot reply for the tenant");
        Answer(c, 0, held.Id, 1);
        c = Reload(Reload(c));
        Stage(c, "total_war");
        c.Nations[0].Name = "Later country";
        c.StateByMapIndex(Port).Name = "Later port";
        Check(c.DeferredDecisions.Capture().Single().State == FollowUpState.Answered &&
            Account(c) == english, "the result, subsequent era and new names cannot rewrite the day");
    }

    private static string CheckTranslations(Campaign c, Nation owner, CampaignEventDefinition hidden)
    {
        var hash = CampaignFingerprint.Of(c);
        string english = Account(c);
        CheckEnglish(english, owner, hidden);
        Loc.Language = "russian";
        string russian = Account(c);
        Check(russian.Contains("Смерть предшественника") && russian.Contains("Предложить смешанную коллегию"),
            "translated succession and choice");
        Check(russian.Contains("право ответа оставалось") && russian.Contains("притязаний"),
            "the historical right to reply and cause");
        Check(!russian.Contains("succession.") && hash == CampaignFingerprint.Of(c), "translation is read-only");
        Console.WriteLine("PORT HANDOVER EN\n" + english + "\nRU\n" + russian);
        Loc.Language = "english";
        return english;
    }

    private static void CheckEnglish(string english, Nation owner, CampaignEventDefinition hidden)
    {
        Check(english.Contains("After the death of Ada Rivers") && english.Contains(owner.HeadOfStateName),
            "the late ruler and the new head of state");
        Check(english.Contains("Two laws in one harbour") && english.Contains("Propose a joint bench"),
            "the original question and the owner's actual answer");
        Check(english.Contains("27 January 1888"), "the hearing date");
        Check(english.Contains("Region 2") && english.Contains("Tenantland") && !english.Contains("Region 3"),
            "the port and tenant, without a false seat");
        Check(!english.Contains(Loc.Get(hidden.Title)) && !hidden.Options.Any(o => english.Contains(Loc.Get(o.Title))),
            "only the known decision and the appointment are shown");
    }

    private static void CheckPrivacy(Campaign c, Nation owner, ChronicleEntry entry)
    {
        c.ObserverMode = true;
        Check(!CampaignChronicle.Read(c, owner, owner).Any(l => l.Kind == SuccessionBrief.Kind) &&
            !ChartMarkers.For(c, owner.Id, new[] { 0, 9 }).Any(m => m.Kind == SuccessionBrief.Kind) &&
            NewsFeed.TextFor(c, entry).Length == 0, "observer has no private account");
        c.ObserverMode = false;
        c.SetPlayer(0);
        Check(!CampaignChronicle.Read(c, owner, owner).Any(l => l.Kind == SuccessionBrief.Kind) &&
            NewsFeed.TextFor(c, entry).Length == 0, "another human seat cannot open the owner's note");
        c.SetPlayer(1);
        var peer = Reconnect(c);
        Check(peer.Chronicle.Entries.All(e => e.Handover is null) && entry.Handover.Port is not null &&
            peer.ScheduledEvents.Single().Court == c.ScheduledEvents.Single().Court,
            "a guest receives the court appointment without the owner's private account");
    }

    private static void CabinetReply()
    {
        var c = Referral(cabinet: true, term: 28);
        Rulers.ReplaceHeadOfState(c, c.Player);
        Check(c.Chronicle.Entries.All(e => e.Handover is null), "the premier signed, not the ceremonial head");
        Deliver(c);
        c = Reload(c);
        int until = c.PendingEvents.Single().ExpiresDay;
        c.Nations[0].CustomName = "Northern Littoral";
        Rulers.ReplaceHeadOfGovernment(c, c.Player, "appointment");
        var note = c.Chronicle.Entries.Single(e => e.Handover is not null).Handover;
        Check(note is { Cabinet: true, Previous: "Helena Banks", Port.Arrears: true } &&
            note.Port.ReplyUntil == 28 && until > 28 && Account(c).Contains("until 29 January 1888 to reply") &&
            Account(c).Contains("Northern Littoral") && Account(c).Contains("missed rent payment"), "a live reply cannot outlast a short lease");
        Console.WriteLine("PORT REPLY\n" + Account(c));
        Rulers.ReplaceHeadOfGovernment(c, c.Player);
        Check(c.Chronicle.Entries.Count(e => e.Handover is not null) == 1, "no second inheritance on the same day");
    }

    private static void NoHandover()
    {
        CheckAbsent("expired", Changed(c => Day(c, Deliver(c).ExpiresDay)));
        CheckAbsent("notice", Changed(End));
        CheckAbsent("ended", Referral(term: 26));
        CheckAbsent("occupation", Changed(Occupy));
        CheckAbsent("era", Changed(c => Stage(c, "total_war")));
        CheckAbsent("answered", Changed(c => Answer(c, 0, Deliver(c).Id, 1)));
        CheckAbsent("legacy", UnsignedReferral());
        CheckAbsent("term", Changed(c => c.Player.HeadOfStateSinceDay = 5));
        CheckAbsent("namesake", Changed(c => c.Player.HeadOfStateBirthYear++));
        Console.WriteLine("PASS port handover: closed, expired, disputed, changed, unsigned and same-day terms");
    }

    private static Campaign Changed(Action<Campaign> apply)
    {
        var c = Referral();
        apply(c);
        return c;
    }

    private static Campaign UnsignedReferral()
    {
        var c = Referral();
        var old = c.DeferredDecisions.Capture().Single() with { Signature = null };
        Check(!JsonSerializer.Serialize(old).Contains("Signature"), "no new columns in unsigned notes");
        c.DeferredDecisions.Restore(c, new[] { old });
        return Reload(c);
    }

    private static void CheckAbsent(string why, Campaign c)
    {
        var hash = CampaignFingerprint.ForNetwork(c);
        Check(SuccessionBrief.Before(c, c.Player, false, "succession") is null &&
            CampaignFingerprint.ForNetwork(c) == hash, "no false or mutating account " + why);
    }

    private static void StartAudit(Campaign c)
    {
        c.Player.PoliticalPoints = 100;
        c.Player.Treasury = 100;
        new TakeDecisionCommand { IssuerId = 1, DecisionId = "anti_corruption" }.Apply(c);
    }

    private static Campaign ReopenTerm(Campaign c, string folder, string slot)
    {
        SaveSystem.Save(folder, slot, c, "");
        var result = SaveSystem.Load(folder, slot, "", c.ProvinceMap.ProvinceCount);
        var copy = result.Campaign ?? throw new InvalidOperationException(result.Warning);
        copy.AttachProvinceTopology(c.ProvinceMap);
        Check(c.Chronicle.Entries.SequenceEqual(copy.Chronicle.Entries) &&
            c.Random.State == copy.Random.State && CampaignFingerprint.Of(c) == CampaignFingerprint.Of(copy),
            "the office changes survived the " + slot + " save");
        return copy;
    }

    private static void SeparateTerms()
    {
        using var saves = new SaveFixtureDirectory("port-terms");
        var c = Referral(cabinet: true);
        Rulers.ReplaceHeadOfGovernment(c, c.Player, "appointment");
        StartAudit(c);
        Rulers.ReplaceHeadOfState(c, c.Player, "ruler_died");
        c = ReopenTerm(c, saves.Folder, "president");
        Check(SuccessionBrief.Before(c, c.Player, false, "succession") is null,
            "a second president cannot claim a decision made before taking office today");
        Check(SuccessionBrief.Before(c, c.Player, true, "appointment") is
            { Decision: "Anti-corruption drive", Port: null },
            "the premier's own decision survives a change of president on the same day");
        Rulers.ReplaceHeadOfGovernment(c, c.Player, "appointment");
        c = ReopenTerm(c, saves.Folder, "premier");
        Day(c, 6);
        Check(SuccessionBrief.Before(c, c.Player, true, "appointment") is null,
            "tomorrow's appointment cannot inherit the earlier premier's decision again");
        Check(c.Chronicle.Entries.Count(e => e.Handover is not null) == 3 &&
            c.DeferredDecisions.Capture().Single().Due == c.ScheduledEvents.Single().Day,
            "three handovers share one port appointment");
        saves.Passed();
    }

    private static void TwoResponsibilities()
    {
        var c = Referral();
        StartAudit(c);
        Rulers.ReplaceHeadOfState(c, c.Player);
        var rows = c.Chronicle.Entries.ToList();
        var note = rows.Single(e => e.Handover is not null).Handover;
        Check(note.RegionId == "land_3" && note.Port.RegionId == "land_2" &&
            Account(c).Contains("Anti-corruption drive") && Account(c).Contains("Propose a joint bench"),
            "an ongoing audit keeps its seat and the court keeps its port");
        var transfer = Reconnect(c).Chronicle.Entries.Single(e => e.Handover is not null);
        Check(transfer.Handover == (note with { Port = null }) && note.Port is not null,
            "the LAN export keeps national policy and leaves local history intact");
        Console.WriteLine("PASS port handover: programme and court coexist in a single entry");
    }
}
