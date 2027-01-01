// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private sealed record MailApproval(MailReview View, bool Yes);

    // Value equality keeps consent across harmless redraws. Reference equality
    // limits each callback to the actual set of controls that displayed it.
    private MailReview _displayedMail;
    private MailApproval _mailApproval;
    private (bool Answers, bool Log, string Rule) _mailReviewStrip;
    private long _mailSelectionRevision;
    private ulong? _confirmationDraw;

    // The headless display server never draws a frame. Keep the same-frame
    // guard there too, using the next process frame as its boundary.
    private static ulong DealReviewFrame() => DisplayServer.GetName() == "headless"
        ? Engine.GetProcessFrames() : (ulong)Engine.GetFramesDrawn();

    private bool? _confirmRequest => _mailApproval?.View.Request == null ? null : _mailApproval.Yes;

    private void DisarmMail()
    {
        _mailSelectionRevision++;
        _confirmationDraw = null;
        _mailApproval = null;
        _displayedMail = null;
    }

    private void BeginMailDraw()
    {
        _displayedMail = null;
        var strip = (_dealAnswersOpen, _dealRuledOpen, _dealAnswerConfirmKind);
        if (strip != _mailReviewStrip) _mailApproval = null;
        _mailReviewStrip = strip;
    }

    private bool DeferMailDraw(string key) =>
        key == _dealInboxKey || InterfaceInteractionGuard.Busy(_dealComposer);

    private Action ReviewCounter(DealOffer offer)
    {
        var view = _displayedMail;
        return () => RedrawSameLetter(() =>
        {
            if (!CurrentMailPage(view)) return;
            DisarmMail();
            if (CurrentMailReview() == view) CounterDeal(offer);
            else ReviewAgain(view);
        });
    }

    // Retry only a read-only redraw through the existing navigation lane.
    // A seat change, a new letter or closing the inbox invalidates the redraw.
    private void RedrawSameLetter(Action draw)
    {
        if (!_dealInboxVisible) return;
        var revision = _mailSelectionRevision;
        NavigateWorkspace(_dealComposer, () =>
        {
            if (revision == _mailSelectionRevision) draw();
        });
    }

    private bool DisplayMailTerms()
    {
        _displayedMail = CurrentMailReview();
        if (_mailApproval == null) return false;
        if (_mailApproval.View == _displayedMail)
        {
            // A second event in the same input batch cannot be consent to
            // a confirmation button the player has not yet seen. A redraw
            // of the same terms must not restart this guard at high speed.
            _confirmationDraw ??= DealReviewFrame();
            return true;
        }
        _dealInboxMessage = ReviewChanged(_mailApproval.View);
        _mailApproval = null;
        return false;
    }

    private static string ReviewChanged(MailReview view) => view.Source switch
    {
        ForeignAssistanceRequest => Tr("The financial situation changed. Review the current amount before confirming."),
        ArmsShipmentRequest => Tr("The depots changed. Review the shipment before confirming."),
        _ => Tr("mail.changed")
    };

    private bool CurrentMailPage(MailReview view) =>
        view != null && ReferenceEquals(view, _displayedMail) &&
        _dealInboxVisible && IsInstanceValid(_dealInboxActions) && _dealInboxActions.IsVisibleInTree();

    private Action MailPress(bool yes, bool confirmation = false)
    {
        var shown = _displayedMail;
        var choice = new MailApproval(shown, yes);
        var confirming = confirmation && _mailApproval == choice;
        return () =>
        {
            if (!CurrentMailPage(shown)) return;
            if (confirming && !CanConfirmMail(choice)) return;
            SubmitMailChoice(choice, confirmation && !confirming);
        };
    }

    private bool CanConfirmMail(MailApproval choice) =>
        _mailApproval == choice && _confirmationDraw is { } draw && draw != DealReviewFrame();

    private void SubmitMailChoice(MailApproval choice, bool reviewOnly)
    {
        // Consume this set of buttons before re-entrant HUD callbacks. Never
        // run a stale confirmation as the first press for a different quote.
        DisarmMail();
        ICampaignCommand sent = null;
        var view = choice.View;
        var landOrder = view.Request?.Kind is LetterKind.LeaseNotice or LetterKind.TroopEntry;
        CommitImmediateCampaignWrite(c =>
        {
            if (!ReviewStillApplies(c, choice)) return;
            if (reviewOnly) { _mailApproval = choice; return; }
            sent = ApplyMailOrder(c, choice);
        }, refreshHud: false, wakeGlobe: landOrder && !reviewOnly);

        if (sent != null) FinishMailReply(view, sent);
        else RedrawMailReview(view);
    }

    private static ICampaignCommand ApplyMailOrder(Campaign c, MailApproval choice)
    {
        var command = MailOrder(choice);
        c.Commands.Enqueue(command);
        c.Commands.ApplyAll(c);
        return command;
    }

    private void RedrawMailReview(MailReview view)
    {
        RedrawSameLetter(() =>
        {
            if (_mailApproval != null) RefreshDealInbox(force: true);
            else ReviewAgain(view);
        });
    }

    private bool ReviewStillApplies(Campaign world, MailApproval choice)
    {
        if (world != choice.View.World) return false;
        world.FinishStep();
        if (choice.Yes && !choice.View.Allowed) return false;
        return choice.View == CurrentMailReview();
    }

    private void ReviewAgain(MailReview view)
    {
        InvalidateInboxCountCache();
        if (view.Request.HasValue)
        {
            ResetMailChoice();
            _replyReceipt = Tr("mail.changed");
        }
        ShowDealInboxOutcome(ReviewChanged(view));
    }

    private void FinishMailReply(MailReview view, ICampaignCommand sent)
    {
        var message = _networkConnected && !_networkIsHost
            ? Tr("Answer sent to the host. Awaiting confirmation.") : MailReplyText(sent);
        if (view.Request.HasValue)
        {
            ResetMailChoice();
            _replyReceipt = message;
        }
        InvalidateInboxCountCache();
        _shell?.MarkInboxAndAlertsDirty();
        ForceDiplomacyRefresh();
        Refresh();
        RedrawSameLetter(() => ShowDealInboxOutcome(message));
    }

    private static ICampaignCommand MailOrder(MailApproval choice)
    {
        var view = choice.View;
        var yes = choice.Yes;
        var issuer = view.Seat;
        if (view.Request is { } item)
            return new ReplyToLetterCommand { IssuerId = issuer, Letter = item, Accept = yes, ReviewedCall = view.Call };
        return view.Source switch
        {
            DealOffer offer => new RespondDealCommand { IssuerId = issuer, OfferId = offer.Id,
                Reply = yes ? DealReply.Accept : offer.FromId == issuer ? DealReply.Withdraw : DealReply.Decline },
            UltimatumPaper demand => new AnswerUltimatumCommand { IssuerId = issuer, PaperId = demand.Id,
                Reply = yes ? Ultimatum.Answer.Yield : Ultimatum.Answer.Refuse },
            ForeignAssistanceRequest grant => new RespondForeignAssistanceCommand { IssuerId = issuer, RequestId = grant.Id,
                ApprovedAmount = yes ? view.Grant : float.MaxValue,
                Reply = yes ? ForeignAssistanceReply.Accept : grant.RequesterId == issuer
                    ? ForeignAssistanceReply.Withdraw : ForeignAssistanceReply.Decline },
            ArmsShipmentRequest arms => new RespondArmsShipmentCommand { IssuerId = issuer, RequestId = arms.Id,
                Reply = yes ? ArmsShipmentReply.Accept : arms.RequesterId == issuer
                    ? ArmsShipmentReply.Withdraw : ArmsShipmentReply.Decline },
            _ => throw new InvalidOperationException("Unknown diplomatic paper")
        };
    }

    private static string MailReplyText(ICampaignCommand sent) => sent switch
    {
        ReplyToLetterCommand request => Tr(request.Outcome),
        RespondDealCommand deal => deal.Outcome.Note,
        AnswerUltimatumCommand demand => demand.Outcome.Note,
        RespondForeignAssistanceCommand grant => Tr(grant.Outcome.Reason ?? ""),
        RespondArmsShipmentCommand arms => Tr(arms.Outcome.Reason ?? ""),
        _ => ""
    };
}
