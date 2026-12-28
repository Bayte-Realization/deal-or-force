// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private ulong? ReviewedCall()
    {
        if (_readRequest is not { Kind: LetterKind.Intervention } item) return null;
        var request = _campaign.InterventionRequests.Find(r => r.Id == item.Id);
        return request is null ? 0UL : CampaignFingerprint.ForCall(_campaign, request);
    }

    private void ShowWarCall(PlayerLetter item, Nation asker)
    {
        var war = Warfare.WarById(_campaign, item.Detail);
        if (war is null || war.Ended || !war.Involves(asker.Id)) { RequestLine(Tr("mail.closed")); return; }
        var offer = WarInterventions.AssessForWar(_campaign, asker.Id, _dealAnswerSeat, war);
        var promise = DefencePromise.Read(_campaign, _dealAnswerSeat, asker.Id, war.IsDefending(asker.Id),
            DefencePromise.CharterMayApply(war));
        var foes = war.EnemiesOf(asker.Id).OrderBy(id => id).Select(id => _campaign.NationById(id)?.DisplayName ?? "?");
        RequestLine(Loc.Format(promise.Defending ? "mail.call.defend" : "mail.call.attack", asker.DisplayName,
            WarNames.Of(_campaign, war), string.Join(", ", foes)), 16).Name = "CallOpponents";
        if (!string.IsNullOrEmpty(offer.Pretext)) RequestLine(Tr(offer.Pretext), 14);
        if (promise.Binding)
        {
            var loss = Math.Min(_campaign.Player.Stability, _campaign.Defines.BrokenPromiseStabilityCost);
            var tie = promise switch
            {
                { Alliance: true, Guarantee: true } => "mail.call.both",
                { Alliance: true } => "mail.call.alliance",
                { Guarantee: true } => "mail.call.guarantee",
                _ => "mail.call.charter"
            };
            RequestLine(Loc.Format("mail.call.cost", Tr(tie), loss * 100, DefencePromise.PrestigeCost))
                .Name = "CallRefusal";
            if (promise.Charters > 0) RequestLine(Loc.Format("mail.call.cohesion",
                promise.Charters, DefencePromise.CohesionCost * 100), 14);
        }
        else RequestLine(Tr(promise.Defending ? "mail.call.refuse" : "mail.call.optional")).Name = "CallRefusal";
        RequestLine(Tr("mail.call.timeout"), 14);
        RequestChoices(item, Tr("mail.join"), Tr("Decline"), confirmYes: true, confirmNo: promise.Defending,
            blocked: offer.Allowed ? "" : Tr(offer.Reason));
    }

    private void ShowDecisionLink(PlayerLetter item)
    {
        if (item.Kind == LetterKind.Peace)
        {
            var war = Warfare.WarById(_campaign, item.Id);
            if (war is null) { RequestLine(Tr("mail.closed")); return; }
            RequestLine(WarNames.Of(_campaign, war), 16);
            RequestLine(PeaceOffers.Describe(_campaign, war));
        }
        else if (_campaign.PendingEvents.Find(e => e.Id == item.Id && e.NationId == _dealAnswerSeat) is { } pending)
            RequestLine(Tr(pending.Description));

        var peace = item.Kind == LetterKind.Peace;
        RequestAction("ReadDecision", Tr(peace ? "Read the peace terms" : "mail.event.open"), () =>
        {
            if (!StillReading(item)) return;
            CloseDealComposer();
            if (peace) OpenPeaceOffer(item.Id);
            else
            {
                RefreshEventInterface();
                if (_eventLayer is { Visible: true }) _eventLayer.MoveToFront();
            }
        }, primary: true);
    }

    private void ShowAssemblyRequest(PlayerLetter item)
    {
        var org = _campaign.Organizations.Find(o => o.Id == item.Id && !o.Dissolved);
        if (org is null) { RequestLine(Tr("mail.closed")); return; }
        var vote = item.Kind == LetterKind.Vote;
        if (vote && org.Motion is { } motion && item.Issued == motion.Id)
            AddVoteTerms(_dealInboxDetail, org, motion);
        else if (!vote)
        {
            var charter = InternationalOrganizations.Charter(org.CharterId);
            RequestLine(Loc.Format("mail.invitation.terms", Tr(charter?.Name ?? org.CharterId),
                Fmt.Money(InternationalOrganizations.Dues(_campaign, org, _campaign.Player))));
            if (charter is not null) RequestLine(Tr(charter.Description), 14);
        }
        else { RequestLine(Tr("mail.closed")); return; }

        var reason = InternationalOrganizations.Refusal(_campaign,
            ReplyToLetterCommand.OrganizationReply(_dealAnswerSeat, item, true));
        RequestChoices(item, Tr(vote ? "Vote yes" : "Accept membership"),
            Tr(vote ? "Vote no" : "Decline invitation"), confirmYes: !vote, blocked: reason);
        if (!_confirmRequest.HasValue) RequestAction("OpenLetterOrganization", Tr("mail.organization"), () =>
        {
            if (!StillReading(item)) return;
            CloseDealComposer();
            OpenLoanFund(item.Id);
        });
    }
}
