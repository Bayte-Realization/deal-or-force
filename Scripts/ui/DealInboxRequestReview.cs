// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private MailReview RequestReview(Nation player, PlayerLetter item)
    {
        if (!StillAddressed(player, item)) return null;
        var binding = RequestBinding(player, item);
        return binding is null ? null : binding with { Request = item, Call = ReviewedCall() };
    }

    private bool StillAddressed(Nation player, PlayerLetter item)
    {
        var letters = new List<PlayerLetter>();
        PlayerCorrespondence.Read(_campaign, player.Id, letters);
        return letters.Contains(item);
    }

    private MailReview RequestBinding(Nation player, PlayerLetter item) => item.Kind switch
    {
        LetterKind.Intervention => WarCallReview(player, item),
        LetterKind.Invitation => MembershipReview(player, item),
        _ => NationalRequestReview(player, item)
    };

    private MailReview WarCallReview(Nation player, PlayerLetter item)
    {
        var call = _campaign.InterventionRequests.Find(r => r.Id == item.Id);
        var war = Warfare.WarById(_campaign, item.Detail);
        if (call is null) return null;
        if (war is not { Ended: false } || !war.Involves(item.From)) return null;
        var offer = WarInterventions.AssessForWar(_campaign, item.From, player.Id, war);
        var promise = DefencePromise.Read(_campaign, player.Id, item.From, war.IsDefending(item.From),
            DefencePromise.CharterMayApply(war));
        var cost = promise.Binding ? Math.Min(player.Stability, _campaign.Defines.BrokenPromiseStabilityCost) : 0f;
        var terms = (war, _campaign.NationById(item.From), offer.Pretext, cost);
        return new(_campaign, call, terms, offer.Allowed);
    }

    private MailReview MembershipReview(Nation player, PlayerLetter item)
    {
        var org = _campaign.Organizations.Find(o => o.Id == item.Id);
        if (org is null) return null;
        var terms = (org.Name, org.CharterId, org.FounderId, InternationalOrganizations.Dues(_campaign, org, player));
        var command = ReplyToLetterCommand.OrganizationReply(player.Id, item, true);
        return new(_campaign, org, terms, string.IsNullOrEmpty(InternationalOrganizations.Refusal(_campaign, command)));
    }

    private MailReview RelationshipReview(Nation player, PlayerLetter item)
    {
        var sender = _campaign.NationById(item.From);
        var pair = CampaignDiplomacy.Peek(_campaign, player.Id, item.From);
        if (pair is null || sender is null) return null;
        var allowed = pair.Stance != DiplomaticStance.AtWar && !CampaignDiplomacy.AtWar(_campaign, player.Id, item.From);
        if (item.Kind == LetterKind.Alliance)
            allowed &= !sender.IsSubject && !player.IsSubject && pair.Stance != DiplomaticStance.Allied;
        var reason = item.Kind == LetterKind.Rival ? pair.RivalShiftReason : "";
        return new(_campaign, pair, (sender, pair.Stance, reason), allowed);
    }

    private MailReview NationalRequestReview(Nation player, PlayerLetter item) => item.Kind switch
    {
        LetterKind.Lease => LeaseReview(player, item),
        LetterKind.LeaseNotice => DepartureReview(player, item),
        LetterKind.TroopEntry => TroopEntryReview(player, item),
        _ => RelationshipReview(player, item)
    };

    private MailReview LeaseReview(Nation player, PlayerLetter item)
    {
        var offer = _campaign.LeaseOffers.Find(o => o.Id == item.Id);
        if (offer is null) return null;
        var region = _campaign.StateByMapIndex(offer.Region);
        var allowed = region?.NationMapIndex == player.MapIndex && !LandArrangementSystem.AtWar(_campaign, item.From, player.Id);
        var prior = offer.Renewal ? _campaign.LandArrangements.Find(a => a.Id == offer.ArrangementId) : null;
        allowed &= offer.Renewal ? ValidRenewal(prior, offer) : LandArrangementSystem.Covering(_campaign, offer.Region) == null;
        var ground = prior?.Regions.ToArray() ?? new[] { offer.Region };
        var terms = LeaseTerms(offer, prior, ground);
        return new(_campaign, offer, terms, allowed);
    }

    private object LeaseTerms(LeaseOffer offer, LandArrangement prior, int[] ground) =>
        (_campaign.NationById(offer.FromId), PaperTerms(offer), prior, PaperTerms(prior),
            PaperTerms(Ultimatum.ReviewedGround(_campaign, ground)));

    private bool ValidRenewal(LandArrangement lease, LeaseOffer offer)
    {
        if (lease is not { Kind: LandArrangementSystem.Lease, LeavingOnDay: < 0, EndDay: >= 0 }) return false;
        if (lease.OwnerId != offer.ToId || lease.HolderId != offer.FromId) return false;
        return lease.EndDay <= _campaign.ElapsedDays && lease.Regions.Contains(offer.Region);
    }

    private MailReview DepartureReview(Nation player, PlayerLetter item)
    {
        var lease = LeaseNotices.Find(_campaign, player.Id, item);
        if (lease is null) return null;
        var ground = Ultimatum.ReviewedGround(_campaign, lease.Regions.ToArray());
        var terms = (_campaign.NationById(item.From), PaperTerms(lease), PaperTerms(ground));
        return new(_campaign, lease, terms, true);
    }
}
