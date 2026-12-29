// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // One immutable reading. Source is the actual paper or relation. Replacing
    // an entry with an identical ID must also replace the player's consent.
    private sealed record MailReview(Campaign World, object Source, object Terms, bool Allowed)
    {
        public Nation Player { get; } = World.Player;
        public int Seat { get; } = World.Player.Id;
        public string Language { get; } = Loc.Language;
        public float Grant { get; init; }
        public PlayerLetter? Request { get; init; }
        public ulong? Call { get; init; }
    }

    private static readonly JsonSerializerOptions MailFields = new()
    {
        IncludeFields = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    private static string PaperTerms<T>(T value) => JsonSerializer.Serialize(value, MailFields);

    private MailReview CurrentMailReview()
    {
        if (!_dealInboxVisible || !ObserverUiRules.CanIssuePlayerOrders(_campaign, _observerMode)) return null;
        var player = _campaign.Player;
        if (!player.IsHuman || player.Id != _dealAnswerSeat) return null;
        return SelectedMailReview(player);
    }

    private MailReview SelectedMailReview(Nation player)
    {
        if (_readRequest is { } item) return RequestReview(player, item);
        if (_ultimatumInboxSelected >= 0) return DemandReview(player);
        if (_assistanceInboxSelected >= 0) return GrantReview(player);
        if (_armsInboxSelected >= 0) return ShipmentReview(player);
        return BargainReview(player);
    }

    private bool HasReadableParties(DealOffer paper) =>
        paper is { From: not null, To: not null, SwayAsk: not null } &&
        _campaign.NationById(paper.FromId) != null && _campaign.NationById(paper.ToId) != null;

    private static string MissingOfferText(DealOffer paper) => Tr(paper == null ? "mail.select" : "mail.changed");

    private bool CanSignPaper(DealOffer paper, Ultimatum.DealReview quote) =>
        paper.ToId == _dealAnswerSeat && quote.Valid && DealNegotiations.SameGround(_campaign, paper);

    private MailReview BargainReview(Nation player)
    {
        var paper = _campaign.DealOffers.FirstOrDefault(p => p.Id == _dealInboxSelected);
        if (paper is not { Pending: true } || paper.ExpiresDay <= _campaign.ElapsedDays) return null;
        if (!HasReadableParties(paper)) return null;
        var from = _campaign.NationById(paper.FromId);
        var to = _campaign.NationById(paper.ToId);
        if (from != player && to != player) return null;
        if (paper.SwayAsk.Length > 0) return InfluencePaperReview(player, paper, from, to);
        var quote = Ultimatum.ReviewDeal(_campaign, from, to, paper.Terms);
        var terms = (paper.Id, paper.CreatedDay, paper.ExpiresDay, paper.ParentOfferId, paper.CounterDepth, paper.ByRule, quote);
        return new(_campaign, paper, terms, CanSignPaper(paper, quote));
    }

    private MailReview InfluencePaperReview(Nation player, DealOffer paper, Nation from, Nation to)
    {
        // The simulation's own ask check temporarily hides the paper and
        // changes its cooldown. Keep those mutations out of the preview.
        var ask = InfluenceAsks.Find(paper.SwayAsk);
        var terms = (from, to, PaperTerms(paper), ask, PaperTerms(ask), DealInboxKey());
        var countries = ForeignSway.IsCountry(_campaign, from) && ForeignSway.IsCountry(_campaign, to);
        return new(_campaign, paper, terms, to == player && ask != null && countries);
    }

    private MailReview DemandReview(Nation player)
    {
        var paper = _campaign.UltimatumPapers.Find(p => p.Id == _ultimatumInboxSelected);
        if (paper is not { Pending: true } || paper.ExpiresDay <= _campaign.ElapsedDays) return null;
        var from = _campaign.NationById(paper.FromId);
        var valid = paper.ToId == player.Id && from != null &&
            Ultimatum.ValidateTerms(_campaign, from, player, paper.Terms, out _);
        if (!valid) return new(_campaign, paper, (from, PaperTerms(paper)), false);
        var ground = Ultimatum.ReviewedGround(_campaign, paper.Regions);
        var terms = (from, PaperTerms(paper), PaperTerms(ground), DemandContext(paper, from, player));
        return new(_campaign, paper, terms, valid);
    }

    private MailReview GrantReview(Nation player)
    {
        var letter = _campaign.AssistanceRequests.Find(r => r.Id == _assistanceInboxSelected);
        if (letter?.State != ForeignAssistanceState.Pending || letter.ExpiresDay <= _campaign.ElapsedDays) return null;
        var live = ForeignAssistance.Assess(_campaign, letter.RequesterId, letter.DonorId, letter.Amount, letter.WarId);
        var terms = (PaperTerms(letter), TransferParties(letter.RequesterId, letter.DonorId, letter.WarId));
        var authorized = letter.HumanConsent && letter.DonorId == player.Id;
        var exact = live.Allowed && SameGrantPayment(letter, live.PayableAmount);
        return new(_campaign, letter, terms, authorized && exact) { Grant = live.PayableAmount };
    }

    private bool SameGrantPayment(ForeignAssistanceRequest letter, float approved)
    {
        var payable = ForeignAssistance.Assess(_campaign, letter.RequesterId, letter.DonorId,
            Math.Min(letter.Amount, approved), letter.WarId);
        return payable.Allowed && payable.PayableAmount == approved;
    }

    private object TransferParties(int requester, int donor, int war) =>
        (_campaign.NationById(requester), _campaign.NationById(donor), war < 0 ? null : Warfare.WarById(_campaign, war));

    private MailReview ShipmentReview(Nation player)
    {
        var letter = _campaign.ArmsShipmentRequests.Find(r => r.Id == _armsInboxSelected);
        if (letter?.State != ArmsShipmentState.Pending || letter.ExpiresDay <= _campaign.ElapsedDays) return null;
        var live = ArmsShipmentRequests.Assess(_campaign, letter.RequesterId, letter.DonorId, letter.WarId, letter.Share, letter.Days);
        var donor = _campaign.NationById(letter.DonorId);
        var terms = (PaperTerms(letter), TransferParties(letter.RequesterId, letter.DonorId, letter.WarId), live.Share, live.Days,
            live.Pretext, live.Quoted, StrategicStockpiles.DaysOnHand(donor, "Ammunition"));
        var authorized = letter.HumanConsent && donor == player;
        return new(_campaign, letter, terms, authorized && live.Allowed);
    }
}
