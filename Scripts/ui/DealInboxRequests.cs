// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private string MailSender(PlayerLetter item) => item.Kind switch
    {
        LetterKind.Vote or LetterKind.Invitation => _campaign.Organizations.Find(o => o.Id == item.Id)?.Name ?? "?",
        LetterKind.Event => EventLetterTitle(item),
        _ => _campaign.NationById(item.From)?.DisplayName ?? "?"
    };

    private string EventLetterTitle(PlayerLetter item) =>
        _campaign.PendingEvents.Find(e => e.Id == item.Id && e.NationId == item.From) is { } pending
            ? LostLandText.TitleFor(_campaign, pending) : Tr("Event");

    private string RequestHeading(PlayerLetter item) => item.Kind switch
    {
        LetterKind.DiplomaticAct => Tr(DiplomaticActs.Name((DiplomaticAct)item.Detail)),
        LetterKind.Agreement => Tr((AgreementKind)item.Detail == AgreementKind.TradeAgreement
            ? "Trade agreement" : "Non-aggression pact"),
        _ => Tr("mail.kind." + item.Kind)
    };

    private void ShowPlayerRequest(PlayerLetter item)
    {
        var sender = _campaign.NationById(item.From);
        var title = RequestLine(RequestHeading(item), 20);
        title.Name = "LetterTitle";
        title.LabelSettings.FontColor = Ui.Colour("text.accent");
        var row = new HBoxContainer { Name = "LetterSender" };
        _dealInboxDetail.AddChild(row);
        if (sender != null && item.Kind is not (LetterKind.Event or LetterKind.Vote or LetterKind.Invitation))
            row.AddChild(FlagBadge(sender.Tag, 26));
        var name = WrappedUltimatumText(MailSender(item), 17);
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(name);
        if (item.Kind == LetterKind.Vote)
            RequestLine(Loc.Format("mail.vote.left", MailTime(item.Expires), ShellMessageModalView.DispatchDate(_campaign, item.Expires)));
        else if (item.Kind != LetterKind.LeaseNotice && item.Expires != int.MaxValue)
            AddInboxDates(true, item.Issued, item.Expires, -1, item.Remaining(_campaign.ElapsedDays));
        _dealInboxDetail.AddChild(new HSeparator());
        if (item.Kind is LetterKind.Invitation or LetterKind.Vote) ShowAssemblyRequest(item);
        else if (item.Kind is LetterKind.Peace or LetterKind.Event) ShowDecisionLink(item);
        else if (sender is null) RequestLine(Tr("mail.closed"));
        else ShowNationalRequest(item, sender);
    }

    private void ShowNationalRequest(PlayerLetter item, Nation sender)
    {
        switch (item.Kind)
        {
            case LetterKind.Intervention: ShowWarCall(item, sender); break;
            case LetterKind.Rival: ShowRivalRequest(item); break;
            case LetterKind.Access: ShowAccessRequest(item, sender); break;
            case LetterKind.DiplomaticAct: ShowActRequest(item, sender); break;
            case LetterKind.Agreement: ShowAgreementRequest(item, sender); break;
            case LetterKind.Alliance:
                RequestLine(Loc.Format("mail.alliance.terms", sender.DisplayName));
                var player = _campaign.Player;
                var blocked = sender.IsSubject || player.IsSubject || CampaignDiplomacy.AtWar(_campaign, player.Id, sender.Id);
                RequestChoices(item, Tr("Accept alliance"), Tr("Decline"), confirmYes: true,
                    blocked: blocked ? Tr("mail.alliance.blocked") : "");
                break;
            case LetterKind.Guarantee:
                RequestLine(Loc.Format("mail.guarantee.terms", sender.DisplayName));
                RequestChoices(item, Tr("Grant guarantee"), Tr("Decline"), confirmYes: true,
                    blocked: CampaignDiplomacy.AtWar(_campaign, _dealAnswerSeat, sender.Id) ? Tr("Already at war.") : "");
                break;
            default: ShowLandRequest(item, sender); break;
        }
    }

    private void ShowLandRequest(PlayerLetter item, Nation sender)
    {
        switch (item.Kind)
        {
            case LetterKind.Lease: ShowLeaseRequest(item, sender); break;
            case LetterKind.LeaseNotice: ShowDepartureNotice(item); break;
            case LetterKind.TroopEntry: ShowTroopEntry(item, sender); break;
        }
    }

    private Label RequestLine(string text, int size = 15)
    {
        var line = WrappedUltimatumText(text, size);
        line.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _dealInboxDetail.AddChild(line);
        return line;
    }

    private void RequestAction(string id, string label, Action click, bool primary = false, string blocked = "")
    {
        _dealInboxActions.Visible = true;
        var button = ActionButton(label, click, 116, DealAnswerTouch, primary);
        button.Name = id;
        button.Disabled = !string.IsNullOrEmpty(blocked);
        if (button.Disabled)
        {
            button.TooltipText = Ui.Tip(blocked);
            RequestLine(blocked, 14);
        }
        _dealInboxActions.AddChild(button);
    }

    private bool StillReading(PlayerLetter item, ulong? reviewedCall = null)
    {
        if (!_dealInboxVisible || _observerMode || _campaign?.ObserverMode != false ||
            _campaign.Player?.Id != _dealAnswerSeat || _readRequest != item ||
            _dealAnswerCampaign?.TryGetTarget(out var prior) != true || !ReferenceEquals(prior, _campaign)) return false;
        InvalidateInboxCountCache();
        CountIncomingDiplomaticInbox();
        if (_mailbox.Letters.Contains(item) && reviewedCall == ReviewedCall()) return true;
        ResetMailChoice();
        _replyReceipt = Tr("mail.changed");
        RefreshDealInbox(force: true);
        return false;
    }

    private void RequestChoices(PlayerLetter item, string yes, string no, bool confirmYes = false,
        bool confirmNo = false, string blocked = "")
    {
        var reviewed = ReviewedCall();
        var shown = _displayedMail;
        if (_confirmRequest is { } choice)
        {
            var label = choice ? yes : no;
            var caption = ConfirmRequestCaption(item.Kind, choice, label);
            RequestAction("ConfirmLetter", caption,
                MailPress(choice, confirmation: true), primary: true, blocked: choice ? blocked : "");
            RequestAction("ReconsiderLetter", Tr("Cancel"), () =>
            {
                if (!CurrentMailPage(shown)) return;
                DisarmMail();
                RefreshDealInbox(force: true);
            });
            return;
        }

        Action Reply(bool yesReply, bool confirm)
        {
            if (confirmYes || confirmNo) return MailPress(yesReply, confirm);
            return () => AnswerPlayerRequest(item, yesReply, reviewed);
        }
        RequestAction("AcceptLetter", yes, Reply(true, confirmYes), primary: true, blocked: blocked);
        RequestAction("DeclineLetter", no, Reply(false, confirmNo));
    }

    private void ShowLetterReceipt()
    {
        var receipt = RequestLine(_replyReceipt, 17);
        receipt.Name = "LetterOutcome";
        if (_mailbox.Letters.Count == 0) return;
        RequestAction("NextLetter", Tr("mail.next"), ReadFirstPending);
    }

    private void ReadFirstPending() => RedrawSameLetter(SelectFirstPending);

    private void SelectFirstPending()
    {
        InvalidateInboxCountCache();
        if (CountIncomingDiplomaticInbox() == 0) { RefreshDealInbox(force: true); return; }
        _dealAnswersOpen = _dealRuledOpen = false;
        _dealAnswerConfirmKind = "";
        _dealInboxScroll.ScrollVertical = 0;
        var first = _mailbox.Letters[0];
        ReadMail(first.Kind, first.Id, first);
    }
}
