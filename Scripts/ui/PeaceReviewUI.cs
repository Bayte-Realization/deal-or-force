// SPDX-License-Identifier: GPL-3.0-only
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private PeaceReview _peaceReview;
    private Control _peaceReviewStrip;
    private ColorRect _peaceReviewShade;
    private Label _peaceReviewVictor;
    private readonly Label[] _peaceReviewValues = new Label[3], _peaceReviewLabels = new Label[3];
    private (int Day, int Strategy, string Language) _peaceReviewState;

    private void BuildPeaceReviewStrip(VBoxContainer rows)
    {
        _peaceReviewShade = new ColorRect
        {
            Color = Ui.Colour("surface.overlay", .48f), Visible = false, MouseFilter = MouseFilterEnum.Ignore
        };
        _peaceOfferLayer.AddChild(_peaceReviewShade);
        _peaceReviewShade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _peaceOfferLayer.MoveChild(_peaceReviewShade, 0);
        var strip = new VBoxContainer { Name = "PeaceForecast", Visible = false };
        _peaceReviewStrip = strip;
        strip.AddThemeConstantOverride("separation", 6);
        rows.AddChild(strip);
        _peaceReviewVictor = Title("", 15, Ui.Colour("text.accent"));
        _peaceReviewVictor.Name = "PeaceVictor";
        strip.AddChild(_peaceReviewVictor);
        var cells = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        cells.AddThemeConstantOverride("separation", 6);
        strip.AddChild(cells);
        for (int i = 0; i < _peaceReviewValues.Length; i++)
        {
            var cell = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            cell.AddThemeStyleboxOverride("panel", WarInsetStyle(8, 5));
            cells.AddChild(cell);
            var pair = new VBoxContainer();
            pair.AddThemeConstantOverride("separation", 0);
            cell.AddChild(pair);
            var label = _peaceReviewLabels[i] = Title("", 12, Ui.Colour("text.caption"));
            var value = _peaceReviewValues[i] = Title("", 19, Ui.Colour("text.bright"));
            label.HorizontalAlignment = value.HorizontalAlignment = HorizontalAlignment.Center;
            label.Name = "PeaceMetricName" + i;
            value.Name = "PeaceMetricValue" + i;
            pair.AddChild(label);
            pair.AddChild(value);
        }
    }

    private void ReviewMetric(int index, string key, int amount, string colour = "text.bright", bool minimum = false)
    {
        _peaceReviewLabels[index].Text = Tr(key);
        var value = _peaceReviewValues[index];
        value.Text = minimum ? Loc.Format("peace.review.min", amount) : amount.ToString();
        value.AddThemeColorOverride("font_color", Ui.Colour(colour));
    }

    private void ShowPeaceReview(StrategicWar war, PeaceReview review, bool changed)
    {
        var player = _campaign.Player;
        var enemy = _campaign.NationById(review.Recipient);
        var victor = _campaign.NationById(review.Victor);
        var totals = review.CountFor(player);
        _peaceReview = review;
        _requestedPeaceOfferWar = _shownPeaceOfferWar = -1;
        _peaceReviewState = (_campaign.ElapsedDays, _campaign.StrategicRevision, Loc.Language);
        _peaceReviewStrip.Visible = _peaceReviewShade.Visible = true;
        _peaceOfferTitle.Text = Tr(PeaceTermsName(review.Terms));
        _peaceReviewVictor.Text = player.DisplayName + "   /   " + enemy.DisplayName + "    ·    " +
            (victor is null ? Tr("peace.review.draw") : Loc.Format("peace.review.victor", victor.DisplayName));
        ReviewMetric(0, "peace.review.held", totals.Held);
        if (review.Terms == PeaceTerms.Ceasefire)
            ReviewMetric(1, "peace.review.retained", totals.Frozen, "text.accent");
        else ReviewMetric(1, "peace.review.kept", totals.Kept, totals.Kept > 0 ? "state.positive" : "text.bright");
        if (totals.Lost > 0 || review.Terms == PeaceTerms.Capitulate)
            ReviewMetric(2, "peace.review.ceded", totals.Lost, "state.negative", review.Outcome.MinimumOnly);
        else ReviewMetric(2, "peace.review.gained", totals.Gained, totals.Gained > 0 ? "state.positive" : "text.bright");
        _peaceOfferBody.Text = review.Describe(_campaign, war, player);
        if (review.Terms == PeaceTerms.FieldVictory)
        {
            var field = FieldVictory.Read(_campaign, war, player.Id);
            _peaceOfferBody.Text = Loc.Format("peace.review.field", field.Wins, field.Fought, field.DaysHeld)
                + "\n" + _peaceOfferBody.Text;
        }
        _peaceOfferScroll.ScrollVertical = 0;
        ReviewSigningControls(war, review, changed);
        _shownPeaceTransfers = review.Outcome.Transfers;
        if (_shownPeaceTransfers.Count > 0) _globe.SetPeacePreview(_shownPeaceTransfers);
        else _globe.ClearPeacePreview();
        _peaceOfferLayer.Visible = true;
        _peaceOfferLayer.MoveToFront();
        _peaceOfferLater.GrabFocus();
    }

    private void ReviewSigningControls(StrategicWar war, PeaceReview review, bool changed)
    {
        var reason = PeaceReview.Block(_campaign, war, _campaign.Player, review.Terms);
        var blocked = reason.Length > 0;
        _peaceOfferDeadline.Text = blocked ? reason : changed ? Tr("peace.review.changed")
            : review.RequiresAnswer ? Loc.Format("peace.review.answer", _campaign.NationById(review.Recipient).DisplayName)
            : Tr("peace.review.now");
        _peaceOfferDeadline.AddThemeColorOverride("font_color", Ui.Colour(blocked || changed ? "text.accent" : "text.body_soft"));
        _peaceOfferRefuse.Visible = false;
        _peaceOfferAccept.Disabled = blocked;
        SetPreviewCaption(_peaceOfferAccept, review.RequiresAnswer ? "peace.review.propose"
            : review.Terms == PeaceTerms.Capitulate ? "peace.review.surrender" : "peace.review.confirm");
        SetPreviewCaption(_peaceOfferLater, "Back");
        _peaceOfferAccept.TooltipText = Ui.Tip(_peaceOfferDeadline.Text);
        _peaceOfferLater.TooltipText = "";
    }

    private void RefreshPeaceReview()
    {
        var war = _campaign.WarById(_peaceReview.WarId);
        if (_observerMode || _campaign.Player.Id != _peaceReview.Proposer || war is not { Ended: false } ||
            !_hudLayer.Visible)
        {
            ClosePeaceOffer();
            return;
        }
        var state = (_campaign.ElapsedDays, _campaign.StrategicRevision, Loc.Language);
        if (state == _peaceReviewState) return;
        var languageChanged = _peaceReviewState.Language != Loc.Language;
        _peaceReviewState = state;
        // An open forecast is a quote. Never replace a live signable quote
        // under a finger. Recheck it when the player confirms.
        if (_peaceOfferAccept.Disabled || languageChanged)
        {
            var updated = PeaceReview.Read(_campaign, war, _peaceReview.Proposer, _peaceReview.Terms);
            if (updated is null) ClosePeaceOffer();
            else if (languageChanged || updated.Revision != _peaceReview.Revision ||
                PeaceReview.Block(_campaign, war, _campaign.Player, updated.Terms).Length == 0)
                ShowPeaceReview(war, updated, updated.Revision != _peaceReview.Revision);
            else ReviewSigningControls(war, updated, changed: false);
        }
    }

    private void ConfirmPeaceReview()
    {
        if (_peaceOfferAccept.Disabled || _peaceReview is not { } review || _observerMode ||
            _campaign.Player?.Id != review.Proposer) return;
        var war = _campaign.WarById(review.WarId);
        var now = PeaceReview.Read(_campaign, war, review.Proposer, review.Terms);
        if (now is null) { ClosePeaceOffer(); return; }
        if (now.Revision != review.Revision || PeaceReview.Block(_campaign, war, _campaign.Player, review.Terms).Length > 0)
        {
            ShowPeaceReview(war, now, changed: true);
            return;
        }
        ClosePeaceOffer();
        CommitImmediateCampaignCommand(new ProposePeaceCommand
        {
            IssuerId = review.Proposer, WarId = war.Id, Terms = review.Terms, ReviewedBorder = review.Revision
        }, refreshHud: false, wakeGlobe: true);
        if (war.Ended)
        {
            PlayStrategicCue("peace_signed");
            if (_peaceLayer is { Visible: true }) ClosePeaceConference();
            if (_warLedgerLayer is { Visible: true }) ShowWarLedgerList();
            SetArmyFeedback(war.PeaceSummary);
        }
        else if (war.PendingOfferFromId == review.Proposer) SetArmyFeedback(Tr("peace.review.awaiting"));
        else if (war.LastNegotiation.Length > 0) SetArmyFeedback(war.LastNegotiation);
        _warDetailDay = int.MinValue;
        Refresh();
        RefreshWarLedger();
    }

    private void ResetPeaceReview()
    {
        _peaceReview = null;
        _peaceReviewStrip.Visible = _peaceReviewShade.Visible = false;
        _peaceOfferRefuse.Visible = true;
        _peaceOfferAccept.Disabled = false;
        SetPreviewCaption(_peaceOfferAccept, "Sign it");
        SetPreviewCaption(_peaceOfferLater, "Later");
        _peaceOfferLater.TooltipText = Ui.Tip(Tr("Put the terms down without answering. The offer waits in your alerts until it lapses."));
        _peaceOfferDeadline.AddThemeColorOverride("font_color", Ui.Colour("text.faint"));
    }
}
