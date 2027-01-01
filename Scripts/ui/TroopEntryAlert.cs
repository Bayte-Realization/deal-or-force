// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private readonly WeakReference<Campaign> _entryWorld = new(null);
    private int _entrySeat = -1;
    private (int Revision, int Offers, int Day) _entryStamp;
    private PlayerLetter? _entryLetter;
    private bool _entryUnread;
    private Button _entryAlert;
    private (string Locale, int Days) _entryLabel;

    // Reading a snapshot never opens mail or changes the clock. It only asks
    // for the next consistent read, even at x8 with a different letter first.
    private bool EntryNeedsRead(CampaignHudSnapshot hud) =>
        hud?.Inbox.LatestEntry is { } letter && (letter != _entryLetter || !SameEntryOwner(hud.PlayerId));

    // The local clock may finish multiple steps between paints. Yield its
    // current batch at a new request. The next frame honours the pause option.
    private bool EntryArrivedDuringStep()
    {
        if (_entrySeat < 0 || _campaign.DealInboxRevision == _entryStamp.Revision) return false;
        return CurrentMail().LatestEntry is { } letter && letter != _entryLetter;
    }

    private bool SameEntryOwner(int seat) =>
        seat == _entrySeat && _entryWorld.TryGetTarget(out var old) && old == _campaign;

    // Called inside the frame's live read. Most frames only compare counters.
    private void RefreshTroopEntryAlert()
    {
        if (!CanSeeEntryMail())
        {
            HideEntryAlert();
            return;
        }
        TrackEntryMail(_campaign.Player.Id);
        if (_entryLetter is not { } item) return;
        if (ReadingEntry(item)) _entryUnread = false;
        if (EntryCovered(item))
        {
            HideEntryAlert();
            return;
        }
        if (_entryUnread && MayOpenEntry())
        {
            ReadEntryNow(item);
            return;
        }
        ShowEntryAlert(item);
    }

    private bool CanSeeEntryMail() =>
        _hudLayer is { Visible: true } && _handoverLayer is not { Visible: true } &&
        ObserverUiRules.CanIssuePlayerOrders(_campaign, _observerMode) && _campaign.Player.IsHuman;

    private bool ReadingEntry(PlayerLetter item) =>
        _dealInboxVisible && _readRequest == item;

    private bool EntryCovered(PlayerLetter item) =>
        IsSystemModalBlockingCampaignInput() || IsMapFilmOpen || ReadingEntry(item);

    private bool MayOpenEntry() =>
        !EvaluateAnyShellModalOpen() && !InterfaceInteractionGuard.Busy(_hudLayer) &&
        !_openingInbox && _pendingWorkspaceNavigation is null;

    private void TrackEntryMail(int seat)
    {
        var changed = !SameEntryOwner(seat);
        var stamp = (_campaign.DealInboxRevision, _campaign.LeaseOffers.Count, _campaign.ElapsedDays);
        if (!changed && _entryStamp == stamp) return;
        _entryWorld.SetTarget(_campaign);
        _entrySeat = seat;
        _entryStamp = stamp;
        var latest = _campaign.LeaseOffers.Count == 0 ? null : CurrentMail().LatestEntry;
        if (!changed && latest == _entryLetter) return;
        _entryLetter = latest;
        _entryUnread = latest.HasValue;
        HideEntryAlert();
        if (_entryUnread) PauseForEntry();
    }

    private void PauseForEntry()
    {
        if (_networkConnected || !SettingsCatalog.Flag("pause_on_event")) return;
        var worker = WorkerOwnsUpdates;
        if (worker ? _simRunner.DesiredPaused : _campaign.IsPaused) return;
        ApplyCampaignClock(worker, desiredPaused: true, pauseChanged: true);
    }

    private void ReadEntryNow(PlayerLetter item)
    {
        if (LandArrangementSystem.EntryRequest(_campaign, _entrySeat, item.Id) is null) return;
        _entryUnread = false;
        HideEntryAlert();
        if (!_dealInboxVisible) OpenDealInbox();
        _dealAnswersOpen = _dealRuledOpen = false;
        _dealAnswerConfirmKind = "";
        ReadMail(item.Kind, item.Id, item);
    }

    // Only the player can interrupt a draft or an open review. A queued
    // navigation must still refer to the same owner, world and live letter.
    private void FollowEntryAlert(PlayerLetter item, int seat, Button source)
    {
        if (source != _entryAlert) return;
        NavigateWorkspace(_hudLayer, () =>
        {
            if (source != _entryAlert || !CanSeeEntryMail()) return;
            if (!SameEntryOwner(seat) || _campaign.Player.Id != seat) return;
            if (!EntryCovered(item) && CurrentMail().LatestEntry == item) ReadEntryNow(item);
        });
    }

    private void HideEntryAlert()
    {
        // Hide can synchronously release touch focus and refresh the HUD.
        // Detach first so a nested refresh cannot dispose a replacement.
        var old = _entryAlert;
        _entryAlert = null;
        if (!IsInstanceValid(old)) return;
        old.Hide();
        old.QueueFree();
    }

    private void MakeEntryAlert(PlayerLetter item)
    {
        var seat = _entrySeat;
        Button source = null;
        source = ActionButton("", () => FollowEntryAlert(item, seat, source), 0, DealAnswerTouch, true);
        _entryAlert = source;
        _entryAlert.Name = "EntryRequestAlert";
        _entryAlert.ClipText = true;
        _entryAlert.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _hudLayer.AddChild(_entryAlert);
        _entryLabel = default;
    }

    private void ShowEntryAlert(PlayerLetter item)
    {
        var stamp = (Loc.Language, item.Remaining(_campaign.ElapsedDays));
        if (!IsInstanceValid(_entryAlert)) MakeEntryAlert(item);
        FitEntryAlert();
        if (_entryLabel == stamp) return;
        _entryLabel = stamp;
        var region = _campaign.StateByMapIndex(item.Detail);
        _entryAlert.Text = Loc.Format("presence.reply.alert", region?.DisplayName ?? "?", MailTime(item.Expires));
        _entryAlert.AccessibilityName = _entryAlert.Text;
        _entryAlert.TooltipText = Ui.Tip(_entryAlert.Text);
    }

    private void FitEntryAlert()
    {
        var width = Mathf.Clamp(_hudLayer.Size.X - 24f, 1f, Ui.Metric("headline.width", 480f));
        var scale = IsTouchPrimaryUi ? Mathf.Clamp(Ui.PixelScale(_hudLayer), .5f, 1f) : 1f;
        _entryAlert.Position = new((_hudLayer.Size.X - width) / 2f, 6f);
        _entryAlert.Size = new(width, Mathf.Ceil(DealAnswerTouch / scale));
    }
}
