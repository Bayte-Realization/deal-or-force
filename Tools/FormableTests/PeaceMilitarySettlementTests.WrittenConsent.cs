// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static partial class PeaceMilitarySettlementTests
{
    [TestSuite("--peace-consent-only", IncludeInDefaultRun = false,
        Description = "A stored peace letter cannot change land, payments or recipients while its answer is in flight.")]
    public static void CheckWrittenConsent()
    {
        var previous = Loc.Language;
        try
        {
            foreach (bool ai in new[] { false, true })
            foreach (bool opens in new[] { false, true })
                ChangedFront(ai, opens);
            DelayedSignature();
            ReplacementLetter();
            ChangedWithdrawal();
            SeparatePayment(memberWrites: true);
            SeparatePayment(memberWrites: false);
            SavedLetter();
        }
        finally { Loc.Language = previous; }
    }

    private static Campaign LetterWorld(bool ai = false, bool occupied = false)
    {
        var c = World(true, counterattack: false, allied: true);
        c.ConfigureSinglePlayer(1);
        c.Nations[0].IsHuman = !ai;
        var war = c.Wars[0];
        war.DefenderAllies.Remove(2);
        var other = new StrategicWar { Id = 191, AttackerId = 2, DefenderId = 1 };
        c.Wars.Add(other);
        other.OriginalController[10] = 2;
        ChangeFront(c, occupied);
        var draft = Paper(c, false);
        draft.Provinces.Add(9);
        draft.OfferReparations = true;
        Check(PeaceOffers.Put(c, war, c.Nations[0], c.Nations[1], draft) &&
            war.PendingOffer.Provinces.Count == (occupied ? 3 : 4) &&
            PeaceOffers.SigningBlock(c, war, 1).Length == 0, "send a priced letter before the front moves");
        return c;
    }

    private static void ChangeFront(Campaign c, bool occupied)
    {
        c.Wars[1].Ended = !occupied;
        c.SetProvinceController(10, (ushort)(occupied ? 3 : 2));
        c.ProvinceOccupation[10] = occupied ? 1f : 0f;
        c.MarkWarsChanged();
    }

    private static AnswerPeaceOfferCommand Reply(Campaign c, bool accept)
    {
        var war = c.Wars[0];
        var letter = CampaignFingerprint.OfPeaceLetter(war);
        return new AnswerPeaceOfferCommand
        {
            WarId = war.Id, IssuerId = 1, Accept = accept,
            ReviewedBorder = accept ? CampaignFingerprint.OfWrittenSignature(c, war, letter) : letter
        };
    }

    private static void ChangedFront(bool ai, bool opens)
    {
        Loc.Language = "english";
        var c = LetterWorld(ai, !opens);
        var war = c.Wars[0];
        var offer = war.PendingOffer;
        var reply = Reply(c, true);
        ChangeFront(c, opens);
        var before = CampaignFingerprint.Of(c);
        var rng = c.Random.State;
        var reason = PeaceOffers.SigningBlock(c, war, 1);
        Loc.Language = "russian";
        var translated = PeaceOffers.SigningBlock(c, war, 1);
        var priceBlock = PeaceConference.BlockReason(c, war, offer, out var current);
        Check(reason.Length > 0 && translated.Length > 0 && reason != translated &&
            priceBlock.Length == 0 && !current.Provinces.SetEquals(offer.Provinces), "even a legal smaller or larger border requires new consent");
        reply.Apply(c);
        new AnswerPeaceOfferCommand { WarId = war.Id, IssuerId = 1, Accept = true }.Apply(c);
        Check(!war.Ended && war.LastNegotiation == translated && ReferenceEquals(war.PendingOffer, offer) &&
            PeaceOffers.AwaitingAnswer(war, 1) && c.Nations.All(n => n.Treasury == 10f) &&
            before == CampaignFingerprint.Of(c) && rng == c.Random.State,
            $"blocked signature keeps letter, land, cash and RNG (AI={ai}, new front={opens})");
        if (ai)
        {
            ChangeFront(c, !opens);
            reply.Apply(c);
            Check(war.Ended && war.PendingOffer is null && c.Nations[0].Treasury < 10f &&
                c.Nations[1].Treasury > 10f, "a restored front permits exactly the original AI proposal");
            return;
        }

        Reply(c, false).Apply(c);
        Check(war.PendingOffer is null && !war.Ended && c.Nations.All(n => n.Treasury == 10f),
            "the recipient may refuse the blocked paper without paying");
        var replacement = BilateralPeaceCommand.From(current);
        replacement.Apply(c);
        Check(replacement.Delivered && war.PendingOffer.Provinces.SetEquals(current.Provinces),
            "the author can submit the changed border as a new offer after refusal");
        Reply(c, true).Apply(c);
        Check(war.Ended && current.Provinces.All(p => c.ProvinceMap.ProvinceToNation[p] == 1) &&
            c.ProvinceMap.ProvinceToNation[10] == (opens ? 2 : 1), "only the newly agreed land passes");
    }

    private static void DelayedSignature()
    {
        var client = LetterWorld();
        var host = LetterWorld();
        Loc.Language = "english";
        var request = Reply(client, true);
        string type = "", json = "";
        client.Commands.SubmitInterceptor = command => NetworkCommandCodec.TryEncode(command, out type, out json);
        client.Commands.Enqueue(request);
        client.Commands.ApplyAll(client);
        client.Commands.SubmitInterceptor = null;
        Check(client.Commands.Count == 0 && PeaceOffers.AwaitingAnswer(client.Wars[0], 1),
            "submission to the host keeps the local letter open");
        if (!NetworkCommandCodec.TryDecode(type, json, out var command)) throw new InvalidOperationException(type);
        Check(command is AnswerPeaceOfferCommand reply && reply.ReviewedBorder == request.ReviewedBorder,
            "the existing command field round-trips the reviewed terms");
        Loc.Language = "russian";
        Check(request.ReviewedBorder == Reply(host, true).ReviewedBorder, "two seats review the same amount across languages");
        client.Nations[0].Treasury = host.Nations[0].Treasury = .2f;
        var original = CampaignFingerprint.Of(host);
        host.Commands.Enqueue(command);
        host.Commands.ApplyAll(host);
        Check(host.Wars[0].LastNegotiation == Loc.Get("peace.review.changed") &&
            CampaignFingerprint.Of(host) == original, "the host rejects a different payment without a transfer");
        Loc.Language = "english";
        var held = new NetworkHeldOrders();
        held.ApplyOrHold(20, 19, () => command.Apply(client));
        Check(held.ApplyDue(19) == 0 && PeaceOffers.AwaitingAnswer(client.Wars[0], 1) &&
            held.ApplyDue(20) == 1 && client.Wars[0].LastNegotiation == Loc.Get("peace.review.changed") &&
            CampaignFingerprint.Of(client) == original, "a held rejection leaves both worlds and the letter intact");
        var reviewed = Reply(client, true);
        reviewed.Apply(client);
        Loc.Language = "russian";
        reviewed.Apply(host);
        var after = CampaignFingerprint.Of(host);
        reviewed.Apply(host);
        Check(CampaignFingerprint.Of(host) == after && host.Wars[0].Ended && client.Wars[0].Ended && host.Nations[0].Treasury == 0f &&
            host.Nations[1].Treasury == 10.2f && CampaignFingerprint.Of(host) == CampaignFingerprint.Of(client) &&
            host.Random.State == client.Random.State, "the newly reviewed amount is paid once on both peers");
    }

    private static void ReplacementLetter()
    {
        var c = LetterWorld();
        var war = c.Wars[0];
        var accept = Reply(c, true);
        var refuse = Reply(c, false);
        refuse.Apply(c);
        var replacement = Paper(c);
        replacement.LongTruce = true;
        Check(PeaceOffers.Put(c, war, c.Nations[0], c.Nations[1], replacement),
            "a second letter can arrive on the same day");
        var before = CampaignFingerprint.Of(c);
        accept.Apply(c);
        refuse.Apply(c);
        Check(war.PendingOffer is { LongTruce: true } && CampaignFingerprint.Of(c) == before,
            "old acceptance and old refusal cannot decide the replacement");
    }

    private static void ChangedWithdrawal()
    {
        var c = LetterWorld();
        var war = c.Wars[0];
        var request = Reply(c, true);
        Occupy(c, 17, 1);
        var before = CampaignFingerprint.Of(c);
        request.Apply(c);
        Check(war.LastNegotiation == Loc.Get("peace.review.changed") && !war.Ended &&
            before == CampaignFingerprint.Of(c), "a new garrison return must be reviewed before signing");
        Reply(c, true).Apply(c);
        Check(war.Ended && c.ProvinceController[17] == 2, "the fresh signature includes the return");
    }

    private static void SeparatePayment(bool memberWrites)
    {
        var c = World(true, counterattack: false, allied: true);
        var war = c.Wars[0];
        int sender = memberWrites ? 2 : 0, recipient = memberWrites ? 0 : 2;
        c.ConfigureSinglePlayer(recipient);
        c.Nations[sender].IsHuman = true;
        var draft = new PeaceDemand
        {
            WarId = war.Id, ProposerId = sender, SeparateMemberId = 2, OfferReparations = true
        };
        Check(PeaceOffers.Put(c, war, c.Nations[sender], c.Nations[recipient], draft),
            "an ally may leave the war on written terms");
        AnswerPeaceOfferCommand Sign() => new()
        {
            WarId = war.Id, IssuerId = recipient, Accept = true,
            ReviewedBorder = CampaignFingerprint.OfWrittenSignature(c, war, CampaignFingerprint.OfPeaceLetter(war))
        };
        var first = Sign();
        c.Nations[sender].Treasury = .1f;
        var before = CampaignFingerprint.Of(c);
        first.Apply(c);
        Check(war.Involves(2) && PeaceOffers.AwaitingAnswer(war, recipient) &&
            before == CampaignFingerprint.Of(c), "separate payment must be reviewed too");
        Sign().Apply(c);
        Check(!war.Ended && !war.Involves(2) && war.PendingOffer is null && c.Nations[sender].Treasury == 0f &&
            c.Nations[recipient].Treasury == 10.1f, "the separate signature settles only that ally's payment");
    }

    private static void SavedLetter()
    {
        var c = LetterWorld();
        var root = Path.Combine(Path.GetTempPath(), "dof-peace-consent-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            SaveSystem.Save(root, "letter", c, "");
            var loaded = SaveSystem.Load(root, "letter", "", c.ProvinceMap.ProvinceCount);
            Check(loaded.Success, "restore a pending offer " + loaded.Warning);
            var other = loaded.Campaign;
            other.AttachProvinceTopology(World(true, false, true).ProvinceMap);
            var war = other.Wars.Single(w => w.Id == 17);
            Check(war.PendingOffer is { OfferReparations: true } &&
                war.PendingOffer.Provinces.SetEquals(c.Wars[0].PendingOffer.Provinces) &&
                CampaignFingerprint.OfPeaceLetter(war) == CampaignFingerprint.OfPeaceLetter(c.Wars[0]),
                "save retains the priced paper and its identity");
            new AnswerPeaceOfferCommand { WarId = war.Id, IssuerId = 1, Accept = true }.Apply(other);
            Check(war.Ended && war.PendingOffer is null, "an older answer without a review token signs an unchanged paper");
        }
        finally { Directory.Delete(root, true); }
    }
}
