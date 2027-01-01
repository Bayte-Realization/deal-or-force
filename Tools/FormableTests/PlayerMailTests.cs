// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static class PlayerMailTests
{
    [TestSuite("--player-mail-only", Order = 3992, IncludeInDefaultRun = true,
        Description = "Diplomatic requests, local notices, consent, targeted replies and war-call deadlines")]
    public static void Run()
    {
        AllKinds();
        Disambiguate();
        NetworkPromise();
        DeadlineTakesPriority();
        DefensiveCall();
        ChangedTerms();
        Lapse();
    }

    private static void Check(bool ok, string meaning)
    {
        if (!ok) throw new Exception("player mail: " + meaning);
        Console.WriteLine("PASS player mail: " + meaning);
    }

    private static T Remote<T>(T command) where T : ICampaignCommand
    {
        if (!NetworkCommandCodec.TryEncode(command, out var type, out var json) ||
            !NetworkCommandCodec.TryDecode(type, json, out var copy) || copy is not T decoded)
            throw new Exception("mail reply lost in transit");
        return decoded;
    }

    private static void Day(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(c, (long)day * 24L);

    private static void CheckPriority(PlayerMailbox mail)
    {
        Check(mail.Letters[0].Kind == LetterKind.TroopEntry && mail.Notice.LatestEntry == mail.Letters[0],
            "the imminent troop request is also visible separately");
        Check(!mail.TakeArrival() && mail.Letters[1].Kind == LetterKind.Demand &&
            mail.Letters[2].Kind == LetterKind.Intervention, "urgent requests first and no sound on first view");
    }

    private static void LandPapers(Campaign c)
    {
        c.LeaseOffers.Add(new() { Id = 1, ToId = 0, FromId = 1, ExpiresDay = 5 });
        c.LeaseOffers.Add(new() { Id = 2, ToId = 0, FromId = 1, ExpiresDay = 7,
            Region = 1000, EntryRegionId = "wd_0", EntryClaim = "claim" });
    }

    private static void AllKinds()
    {
        var c = WarDeclarationTests.Rack();
        c.FeatureOverrides["organizations"] = true;
        c.FeatureOverrides["land_arrangements"] = true;
        c.LandArrangements.Add(new() { Id = 81, OwnerId = 1, HolderId = 0,
            Regions = new() { 1001 }, LeavingOnDay = 90 });
        var mail = new PlayerMailbox();
        var council = InternationalOrganizations.Seed(c, "Council", "development", new[] { 0, 1, 2 });
        var bloc = InternationalOrganizations.Seed(c, "Bloc", "development", new[] { 3, 4, 5 });
        var r = CampaignDiplomacy.Get(c, 0, 1);
        r.GuaranteeRequestedBy = 1;
        r.GuaranteeRequestedDay = 0;
        r.AgreementOfferedBy = 1;
        r.AgreementOfferedDay = 0;
        r.MilitaryAccessRequestedBy = 1;
        r.MilitaryAccessRequestedDay = 0;
        r.AllianceOfferedBy = 1;
        r.AllianceOfferedDay = 0;
        var p = CampaignDiplomacy.Get(c, 0, 3);
        p.DiplomaticActBy = 3;
        p.DiplomaticActKind = 1;
        p.DiplomaticActDay = 0;
        p.RivalShiftPaperBy = 3;
        p.RivalShiftPaperDay = 0;
        c.DealOffers.Add(new() { Id = 1, ToId = 0, FromId = 1, ExpiresDay = 12 });
        c.DealOffers.Add(new() { Id = 2, ToId = 0, FromId = 1, ExpiresDay = 0 });
        c.DealOffers.Add(new() { Id = 3, ToId = 1, FromId = 0, ExpiresDay = 5 });
        c.AssistanceRequests.Add(new() { Id = 1, DonorId = 0, RequesterId = 1, ExpiresDay = 3 });
        c.ArmsShipmentRequests.Add(new() { Id = 1, DonorId = 0, RequesterId = 1, ExpiresDay = 9 });
        c.UltimatumPapers.Add(new() { Id = 1, ToId = 0, FromId = 1, ExpiresDay = 10 });
        LandPapers(c);
        c.InterventionRequests.Add(new() { Id = 1, DonorId = 0, RequesterId = 1, HumanConsent = true, WarId = 2, ExpiresDay = 4 });
        c.Wars.Add(new StrategicWar { Id = 1, AttackerId = 0, DefenderId = 5, PendingOfferFromId = 5, PendingOfferExpiresDay = 6 });
        c.Wars.Add(new StrategicWar { Id = 2, AttackerId = 5, DefenderId = 1 });
        c.PendingEvents.Add(new() { Id = 1, NationId = 0, ExpiresDay = 8 });
        c.PendingEvents.Add(new() { Id = 2, NationId = 1, ExpiresDay = 10 });
        bloc.Invitations.Add(0);
        council.Motion = new() { Id = 5, ProposerId = 1, EndsDay = 7, Kind = "grant" };
        var snapshot = CampaignFingerprint.ForNetwork(c);
        var count = mail.Refresh(c, 0);
        var distinct = mail.Letters.Select(i => i.Kind).Distinct().Count();
        Console.WriteLine("letters " + string.Join(", ", mail.Letters.Select(i => i.Kind)));
        Check(count == Enum.GetValues<LetterKind>().Length && count == distinct,
            "all types appear once, excluding sent, lapsed and foreign letters");
        CheckPriority(mail);
        Check(CampaignHudSnapshot.Capture(c, 1).IncomingDiplomaticCount == count, "frozen clock and live list agree");
        Check(CampaignFingerprint.ForNetwork(c) == snapshot, "all mailbox reads are pure");
        r.MilitaryAccessRequestedBy = -1;
        var s = CampaignDiplomacy.Get(c, 0, 5);
        s.GuaranteeRequestedBy = 5;
        s.GuaranteeRequestedDay = 0;
        Check(mail.Refresh(c, 0) == count && mail.TakeArrival() && !mail.TakeArrival(), "new mail at an unchanged count produces one sound");
        council.Motion.Votes[0] = false;
        Check(mail.Refresh(c, 0) == count - 1 && !mail.TakeArrival(), "even a no vote clears the reminder without new sound");
        mail.Refresh(c, 1);
        Check(!mail.TakeArrival() && mail.Letters.All(i => i.Kind != LetterKind.Event || i.Id == 2),
            "hotseat switches silently and isolates event decisions");
        mail.Refresh(WarDeclarationTests.Rack(), 1);
        Check(!mail.TakeArrival(), "a replacement campaign is primed silently");
        Day(c, c.Defines.AllianceOfferDays);
        mail.Refresh(c, 0);
        Check(mail.Letters.Single(i => i.Kind == LetterKind.Alliance).Remaining(c.ElapsedDays) == 1,
            "the last inclusive alliance day still allows a reply");
        Day(c, c.ElapsedDays + 1);
        mail.Refresh(c, 0);
        Check(mail.Letters.All(i => i.Kind != LetterKind.Alliance), "the following morning removes the alliance offer");
    }

    private static void Disambiguate()
    {
        var c = WarDeclarationTests.Rack();
        var player = c.NationById(0);
        var low = c.NationById(1); var high = c.NationById(5);
        AllianceSystem.Propose(c, high, player, out _);
        AllianceSystem.Propose(c, low, player, out _);
        var rows = new List<PlayerLetter>();
        PlayerCorrespondence.Read(c, 0, rows);
        var item = rows.Single(i => i.Kind == LetterKind.Alliance && i.From == 5);
        var last = Remote(new ReplyToLetterCommand { IssuerId = 0, Letter = item, Accept = true });
        var leave = CampaignDiplomacy.Peek(c, 0, 1);
        last.Apply(c);
        Check(CampaignDiplomacy.Peek(c, 0, 5).Stance == DiplomaticStance.Allied &&
            AllianceSystem.HasOffer(c, leave, 1), "replying to the second of two alliances signs only that one");
        last.Apply(c);
        Check(AllianceSystem.HasOffer(c, leave, 1), "a second tap cannot be redirected to the first country");
        var first = rows.Single(i => i.Kind == LetterKind.Alliance && i.From == 1);
        Day(c, 2);
        leave.AllianceOfferedDay = 2;
        Remote(new ReplyToLetterCommand { IssuerId = 0, Letter = first, Accept = true }).Apply(c);
        Check(AllianceSystem.HasOffer(c, leave, 1), "a renewed letter must be read again");
        leave.GuaranteeRequestedBy = 1;
        leave.GuaranteeRequestedDay = 2;
        PlayerCorrespondence.Read(c, 0, rows);
        var ask = rows.Single(i => i.Kind == LetterKind.Guarantee);
        Remote(new ReplyToLetterCommand { IssuerId = 5, Letter = ask, Accept = true }).Apply(c);
        Check(!leave.GuaranteedBy(0), "the wrong seat cannot pledge a guarantee");
        Remote(new ReplyToLetterCommand { IssuerId = 0, Letter = ask, Accept = true }).Apply(c);
        Check(leave.GuaranteedBy(0) && !Guarantee.Pending(c, leave), "the intended protection request is fulfilled");
    }

    private static void DeadlineTakesPriority()
    {
        var c = WarDeclarationTests.Rack();
        var mail = new PlayerMailbox();
        c.UltimatumPapers.Add(new() { Id = 1, FromId = 1, ToId = 0, ExpiresDay = 17 });
        c.DealOffers.Add(new() { Id = 1, FromId = 2, ToId = 0, ExpiresDay = 3 });
        mail.Refresh(c, 0);
        Check(mail.Notice is { Count: 2, Days: 17, Urgent: true, First.Kind: LetterKind.Demand } &&
            !mail.TakeArrival(), "a high-stakes request is prominent even before the deadline");
        Day(c, 1);
        mail.Refresh(c, 0);
        var urgent = mail.Notice;
        Check(urgent is { Count: 2, Days: 2, Urgent: true, First.Kind: LetterKind.Deal } &&
            urgent.First == mail.Letters[0] && CampaignHudSnapshot.Capture(c, 2).Inbox == urgent &&
            !mail.TakeArrival(), "a closing offer moves to the front silently on the clock and in the inbox");
        Day(c, 3);
        mail.Refresh(c, 0);
        Check(mail.Notice is { Count: 1, Days: 14, First.Kind: LetterKind.Demand } &&
            CampaignHudSnapshot.Capture(c, 3).Inbox == mail.Notice, "expiry restores the next request without a stale countdown");
        c.UltimatumPapers.Clear();
        mail.Refresh(c, 0);
        Check(mail.Notice == default && !mail.Notice.Urgent, "zero letters clear every reminder");
    }

    private static void NetworkPromise()
    {
        var c = WarDeclarationTests.Rack();
        var r = CampaignDiplomacy.Get(c, 0, 1);
        r.GuaranteeByA = r.GuaranteeByB = false;
        var initial = CampaignFingerprint.ForNetwork(c);
        r.AllianceOfferedBy = 0;
        r.AllianceOfferedDay = 0;
        var offer = CampaignFingerprint.ForNetwork(c);
        Check(offer != initial, "a day-zero offer from the first seat changes the live fingerprint");
        r.AllianceOfferedBy = 1;
        Check(CampaignFingerprint.ForNetwork(c) != offer, "peers agree on the sender of the offer");
        r.GuaranteeByA = true;
        var a = CampaignFingerprint.ForNetwork(c);
        r.GuaranteeByA = false;
        r.GuaranteeByB = true;
        Check(CampaignFingerprint.ForNetwork(c) != a, "peers distinguish the two directions of protection");
    }

    private static (Campaign Game, PlayerLetter Letter, WarInterventionRequest Offer) Call()
    {
        var c = WarDeclarationTests.Rack();
        c.NationById(3).IsHuman = true;
        new DeclareWarCampaignCommand { IssuerId = 0, TargetId = 1 }.Apply(c);
        var mail = new List<PlayerLetter>();
        PlayerCorrespondence.Read(c, 3, mail);
        var letter = mail.Single(i => i.Kind == LetterKind.Intervention);
        var call = c.InterventionRequests.Single(r => r.Id == letter.Id);
        Check(!c.Wars[0].Involves(3) && call.HumanConsent && call.RequesterId == 1 && call.WarId == c.Wars[0].Id,
            "defender automatically calls a non-host human ally without entering the war for them");
        return (c, letter, call);
    }

    private static void DefensiveCall()
    {
        var (c, item, call) = Call();
        var cmd = Remote(new ReplyToLetterCommand { IssuerId = 3, Letter = item, Accept = true,
            ReviewedCall = CampaignFingerprint.ForCall(c, call) });
        cmd.Apply(c);
        Check(c.Wars.Count == 1 && c.Wars[0].IsDefending(3) && call.State == WarInterventionState.Joined,
            "explicit consent joins the named war on the correct side");
        var snapshot = CampaignFingerprint.ForNetwork(c);
        cmd.Apply(c);
        Check(CampaignFingerprint.ForNetwork(c) == snapshot, "a duplicate packet cannot apply the intervention twice");
    }

    private static void ChangedTerms()
    {
        var (c, item, call) = Call();
        var cmd = new ReplyToLetterCommand { IssuerId = 3, Letter = item, Accept = false,
            ReviewedCall = CampaignFingerprint.ForCall(c, call) };
        var bond = CampaignDiplomacy.Get(c, 1, 3);
        var donor = c.NationById(3);
        var stable = donor.Stability;
        bond.GuaranteeByB = true;
        Remote(cmd).Apply(c);
        Check(bond.Stance == DiplomaticStance.Allied && call.State == WarInterventionState.Pending,
            "a newly added guarantee disarms a previously reviewed refusal");
        var review = CampaignFingerprint.ForCall(c, call);
        c.Wars[0].AttackerAllies.Add(5);
        Check(review != CampaignFingerprint.ForCall(c, call), "another opponent invalidates the consent preview");
        Remote(new ReplyToLetterCommand { IssuerId = 3, Letter = item, Accept = false,
            ReviewedCall = CampaignFingerprint.ForCall(c, call) }).Apply(c);
        Check(bond.Stance == DiplomaticStance.Neutral && !bond.GuaranteedBy(3) && call.State == WarInterventionState.Declined &&
            donor.Stability == stable - c.Defines.BrokenPromiseStabilityCost, "the stated price of a broken promise is paid once");
    }

    private static void Lapse()
    {
        var (c, item, call) = Call();
        var before = CampaignFingerprint.ForNetwork(c);
        call.ExpiresDay++;
        Check(before != CampaignFingerprint.ForNetwork(c), "a mismatched deadline changes the network fingerprint");
        Day(c, call.ExpiresDay);
        WarInterventions.Tick(c);
        Check(call.State == WarInterventionState.Expired && !c.Wars[0].Involves(3) && WarInterventions.Incoming(c, 3) == 0,
            "expiry frees the pending slot and never commits an army");
    }
}
