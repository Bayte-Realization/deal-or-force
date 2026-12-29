// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyRequestConsent(DealOrForceGame game)
    {
        var sender = game.VerificationWorld.NationByTag("URY");
        await UpdateInbox(game, c =>
        {
            Guarantee.Ask(c, sender, c.Player, out _);
            c.MarkStrategicChange();
        }, force: true);
        await PressInbox(game, "Letter_Guarantee_" + sender.Id);
        await PressInbox(game, "AcceptLetter");
        await UpdateInbox(game, c => c.MarkMapChanged());
        Check(DispatchShown(game, "ConfirmLetter"), "an unrelated border revision retains the guarantee review");
        await PressInbox(game, "ReconsiderLetter");
        Check(!DispatchShown(game, "ConfirmLetter"), "cancel withdraws consent without an answer");
        await PressInbox(game, "AcceptLetter");
        await UpdateInbox(game, c =>
        {
            var pair = CampaignDiplomacy.Get(c, c.Player.Id, sender.Id);
            pair.GuaranteeRequestedBy = -1;
        }, force: true);
        Check(!DispatchShown(game, "ConfirmLetter"), "a withdrawn request cannot be approved");
    }

    private static ForeignAssistanceRequest FileGrant(Campaign world)
    {
        var recipient = world.NationByTag("CHE");
        var donor = world.Player;
        donor.Treasury = 120;
        donor.Gdp = 400;
        recipient.Gdp = 500;
        recipient.Treasury = 0;
        recipient.WeeklyBalance = -1;
        CampaignDiplomacy.Get(world, donor.Id, recipient.Id).AidSentDay = -9999;
        var request = new ForeignAssistanceRequest
        {
            Id = world.NextAssistanceRequestId++, RequesterId = recipient.Id, DonorId = donor.Id,
            CreatedDay = world.ElapsedDays, ExpiresDay = world.ElapsedDays + 21,
            State = ForeignAssistanceState.Pending, HumanConsent = true, Amount = 2
        };
        world.AssistanceRequests.Add(request);
        return request;
    }

    private async Task VerifyGrantConsent(DealOrForceGame game, InboxSubmissionGuard guard)
    {
        ForeignAssistanceRequest letter = null;
        await UpdateInbox(game, c => letter = FileGrant(c), force: true);
        var world = game.VerificationWorld;
        var recipient = world.NationById(letter.RequesterId);
        await PressInbox(game, "AssistanceRequest_" + letter.Id);
        await PressInbox(game, "AcceptFinancialAssistance");
        await UpdateInbox(game, c => { c.Player.Treasury += 4; recipient.Treasury += 1; });
        bool Reviewing() => InboxTarget(game, "AcceptFinancialAssistance").Text == Loc.Get("Confirm financial grant");
        Check(Reviewing(), "an identical payable grant survives changes to both balances");
        await UpdateInbox(game, _ => letter.Amount = 3);
        Check(!Reviewing() && letter.GrantedAmount == 0, "a different grant amount needs a new review");
        await PressInbox(game, "AcceptFinancialAssistance");
        Check(Reviewing(), "the replacement quote has been presented");
        guard.Permit = order => order is RespondForeignAssistanceCommand
            { Reply: ForeignAssistanceReply.Accept, ApprovedAmount: 3 } grant &&
            grant.IssuerId == letter.DonorId && grant.RequestId == letter.Id;
        await PressInbox(game, "AcceptFinancialAssistance");
        guard.Permit = null;
        Check(guard.Forwarded is RespondForeignAssistanceCommand && letter.GrantedAmount == 3,
            "the command carries precisely the last approved grant");
        Check(recipient.Treasury == 4 && world.Player.Treasury == 121, "one debit and one credit in the grant");
    }

    private static ArmsShipmentRequest FileShipment(Campaign world)
    {
        var requester = world.NationByTag("UKR");
        var donor = world.Player;
        var war = world.Wars.First(w => !w.Ended && w.DefenderId == requester.Id);
        CampaignDiplomacy.Get(world, requester.Id, donor.Id).Stance = DiplomaticStance.Allied;
        donor.StockpilesSeeded = requester.StockpilesSeeded = true;
        donor.DailyStockpileBurn["Ammunition"] = requester.DailyStockpileBurn["Ammunition"] = 2;
        donor.StockpileCoverage["Ammunition"] = 1;
        donor.Stockpiles["Ammunition"] = 20;
        requester.Stockpiles["Ammunition"] = 0;
        var quote = ArmsShipmentRequests.Assess(world, requester.Id, donor.Id, war.Id, .25f, 14);
        if (!quote.Allowed) throw new InvalidOperationException(quote.Reason);
        var letter = new ArmsShipmentRequest
        {
            Id = world.NextArmsShipmentRequestId++, RequesterId = requester.Id, DonorId = donor.Id,
            WarId = war.Id, CreatedDay = world.ElapsedDays, ExpiresDay = world.ElapsedDays + 14,
            Share = quote.Share, Days = quote.Days, Pretext = quote.Pretext,
            HumanConsent = true, State = ArmsShipmentState.Pending
        };
        world.ArmsShipmentRequests.Add(letter);
        return letter;
    }

    private async Task VerifyShipmentConsent(DealOrForceGame game)
    {
        ArmsShipmentRequest letter = null;
        await UpdateInbox(game, c => letter = FileShipment(c), force: true);
        await PressInbox(game, "ArmsShipment_" + letter.Id);
        await PressInbox(game, "AcceptArmsShipment");
        bool Reviewing() => InboxTarget(game, "AcceptArmsShipment").Text == Loc.Get("Confirm the shipment");
        await UpdateInbox(game, c => c.MarkMapChanged());
        Check(Reviewing(), "an unrelated map update preserves the reviewed shipment");
        await UpdateInbox(game, _ => letter.Days++);
        Check(!Reviewing(), "a changed shipment duration cancels the review");
        await PressInbox(game, "AcceptArmsShipment");
        await UpdateInbox(game, c => c.Player.Stockpiles["Ammunition"] = 10, force: true);
        Check(!Reviewing(), "a changed depot quote requires review");
        await PressInbox(game, "AcceptArmsShipment");
        await UpdateInbox(game, _ => letter.HumanConsent = false, force: true);
        Check(InboxTarget(game, "AcceptArmsShipment").Disabled && letter.Shipped == 0,
            "loss of consent blocks the shipment without spending stores");
    }

    private static UltimatumPaper FileDemand(Campaign world)
    {
        var terms = new Ultimatum.Demand { Reparations = 1 };
        var sender = world.Nations.First(n => Ultimatum.ValidateTerms(world, n, world.Player, terms, out _));
        var paper = new UltimatumPaper
        {
            Id = world.NextUltimatumId++, FromId = sender.Id, ToId = world.Player.Id,
            CreatedDay = world.ElapsedDays, ExpiresDay = world.ElapsedDays + 5,
            State = UltimatumPaperState.Pending, Reparations = 1
        };
        world.UltimatumPapers.Add(paper);
        world.DealInboxRevision++;
        return paper;
    }

    private async Task VerifyDemandConsent(DealOrForceGame game)
    {
        UltimatumPaper demand = null;
        await UpdateInbox(game, c => demand = FileDemand(c), force: true);
        await PressInbox(game, "Ultimatum_" + demand.Id);
        await PressInbox(game, "YieldUltimatum");
        bool Reviewing() => InboxTarget(game, "YieldUltimatum").Text == Loc.Get("CONFIRM YIELD");
        await UpdateInbox(game, c => c.MarkMapChanged());
        Check(Reviewing(), "a cash-only demand survives an unrelated map update");
        await UpdateInbox(game, _ => demand.Reparations = 2, force: true);
        Check(!Reviewing() && demand.Pending, "revised reparations require new consent");
    }

    private async Task VerifySeatConsent(DealOrForceGame game)
    {
        DealOffer letter = null;
        await UpdateInbox(game, c => letter = FileInboxOffer(c, "ITA", false), force: true);
        await PressInbox(game, "DiplomaticOffer_" + letter.Id);
        await PressInbox(game, "AcceptDiplomaticOffer");
        Check(SignatureShown(game), "the first seat is reviewing its own offer");
        await UpdateInbox(game, c => c.ConfigureSinglePlayer(c.NationByTag("MEX").Id), force: true);
        await UpdateInbox(game, c => c.ConfigureSinglePlayer(letter.ToId), force: true);
        Check(!DispatchShown(game, "AcceptDiplomaticOffer") || !SignatureShown(game),
            "returning to the same seat never restores an old signature");
    }
}
