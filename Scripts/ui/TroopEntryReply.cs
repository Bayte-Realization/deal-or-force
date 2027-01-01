// SPDX-License-Identifier: GPL-3.0-only
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private static string ConfirmRequestCaption(LetterKind kind, bool accept, string label) => kind switch
    {
        LetterKind.LeaseNotice => Tr(accept ? "lease.confirm_return" : "lease.confirm_stay"),
        LetterKind.TroopEntry => Tr("presence.reply.confirm"),
        _ => Loc.Format("mail.confirm", label)
    };

    // MailApproval compares the original offer object as well as a copy of the
    // displayed terms, lease and ground. The command checks the forces again.
    private MailReview TroopEntryReview(Nation owner, PlayerLetter item)
    {
        var offer = LandArrangementSystem.EntryRequest(_campaign, owner.Id, item.Id);
        if (offer is null) return null;
        if ((offer.FromId, offer.Region) != (item.From, item.Detail)) return null;
        var lease = LandArrangementSystem.Covering(_campaign, offer.Region);
        return new(_campaign, offer, LeaseTerms(offer, lease, new[] { offer.Region }), true);
    }

    private void ShowTroopEntry(PlayerLetter item, Nation sender)
    {
        if (_displayedMail?.Source is not LeaseOffer offer ||
            _campaign.StateByMapIndex(item.Detail) is not { } region)
        {
            RequestLine(Tr("presence.request.changed"));
            return;
        }
        var heading = Loc.Format("presence.reply.where", sender.DisplayName, region.DisplayName);
        RequestLine(heading, 17).Name = "EntryRegion";
        RequestLine(Tr("presence.reply.refusal")).Name = "EntryRefusal";
        RequestLine(Tr("presence.reply.consent")).Name = "EntryConsent";
        if (offer.ArrangementId >= 0)
            RequestLine(Tr("presence.reply.lease")).Name = "EntryLeaseRisk";
        RequestLine(Tr("presence.reply.vote")).Name = "EntryVoteRisk";
        var reason = Loc.GetOr("presence.reply.why." + offer.EntryClaim, "");
        if (reason.Length > 0) RequestLine(reason).Name = "EntryClaim";
        RequestChoices(item, Tr("presence.reply.allow"), Tr("presence.reply.deny"), confirmYes: true);
    }
}
