// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private (StrategicWar War, int Viewer, bool Ended, string Language) _warDesk;
    private (int Map, int Ownership, int Expiry, bool Incoming, int Armies, int Banks, float Support)? _warNoticeStamp;
    private VBoxContainer _warBanner;
    private PanelContainer _warNotice;
    private WarContinuation? _shownContinuation;
    private int _warFieldCount, _warRosterSize;
    private int? WarNetworkSeat => _networkGameStarted || _networkConnected || _networkPeer is not null
        ? _networkLocalNationId : null;

    private int WarViewer(StrategicWar war) => WarContinuation.Viewer(_campaign, war,
        ObserverUiRules.IsObserving(_campaign, _observerMode), WarNetworkSeat);

    private void ClearWarContinuation()
    {
        // The previous banner may stay in the tree until the frame ends.
        if (IsInstanceValid(_warNotice)) _warNotice.Visible = false;
        _warBanner = null;
        _warNotice = null;
        _shownContinuation = null;
        _warNoticeStamp = null;
        _warDesk = default;
    }

    private void ShowWarContinuation(StrategicWar war, VBoxContainer banner, int field)
    {
        _warBanner = banner;
        _warFieldCount = field;
        _warRosterSize = _campaign.Armies.Count;
        RefreshWarContinuation(war);
    }

    // An offer may arrive or a province change hands while today's ledger
    // remains open. Update just this line without rebuilding the battle list.
    private void RefreshWarContinuation(StrategicWar war)
    {
        if (_warBanner is null) return;
        var player = _campaign.Player;
        var stamp = (_campaign.MapRevision, _campaign.OwnershipRevision, war.PendingOfferExpiresDay,
            WarContinuation.Offered(_campaign, war, _warDesk.Viewer), _campaign.Armies.Count,
            player.FightersGoneToGround.Count, player.WarSupport);
        if (_warNoticeStamp == stamp) return;
        _warNoticeStamp = stamp;
        var next = WarContinuation.Read(_campaign, war,
            _warRosterSize == _campaign.Armies.Count ? _warFieldCount : null, _observerMode, WarNetworkSeat);
        if (next is { } current)
        {
            _warRosterSize = _campaign.Armies.Count;
            _warFieldCount = current.Field;
        }
        if (_shownContinuation == next) return;
        _shownContinuation = next;
        if (IsInstanceValid(_warNotice))
        {
            _warNotice.Visible = false;
            _warNotice.QueueFree();
            _warNotice = null;
        }
        if (next is not { } report) return;
        DrawWarContinuation(war, report);
    }

    private void DrawWarContinuation(StrategicWar war, WarContinuation report)
    {
        _warNotice = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _warNotice.AddThemeStyleboxOverride("panel", WarCardStyle(true, false));
        _warBanner.AddChild(_warNotice);
        _warBanner.MoveChild(_warNotice, 1);
        var rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _warNotice.AddChild(rows);
        var heading = new HBoxContainer();
        rows.AddChild(heading);
        var title = Title(Loc.Get("war.continue.title"), 16, Ui.Colour("text.accent"));
        title.Name = "WarContinuationTitle";
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        title.VerticalAlignment = VerticalAlignment.Center;
        heading.AddChild(title);
        var incoming = report.AnswerDays > 0;
        var viewer = _warDesk.Viewer;
        var action = ActionButton(Loc.Get(incoming ? "war.continue.offer" : "war.continue.options"),
            () => ReadWarTerms(war, viewer, incoming), 232, Math.Max(44, WarActionHeight), incoming);
        action.Name = "WarContinuationAction";
        heading.AddChild(action);
        bool touch = CurrentWorkspaceAppearance.Touch;
        var counts = Title(Loc.Format("war.continue.forces", report.Field, Fmt.PeopleExact(report.Hidden),
            Fmt.Percent(report.Support)), touch ? 16 : 14, Ui.Colour("text.bright"));
        counts.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        counts.Name = "WarContinuationForces";
        rows.AddChild(counts);
        var why = report.Owned > 0 ? Loc.Format("war.continue.owned", report.Owned) : Loc.Get("war.continue.arms");
        if (report.Hidden >= 1)
            why += " " + (report.CanReform ? Loc.Format("war.continue.return", report.Possible) : Loc.Get("war.continue.wait"));
        if (incoming) why += " " + Loc.Format("war.continue.deadline", report.AnswerDays);
        var detail = Title(why, touch ? 15 : 13, Ui.Colour("text.body"));
        detail.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        detail.Name = "WarContinuationReason";
        rows.AddChild(detail);
    }

    private void ReadWarTerms(StrategicWar war, int viewer, bool incoming)
    {
        if (!_warLedgerLayer.Visible || _warLedgerOpenWarId != war.Id || WarViewer(war) != viewer ||
            !_campaign.Wars.Contains(war) || incoming != WarContinuation.Offered(_campaign, war, viewer)) return;
        if (!incoming)
        {
            if (_warDetailActions.FindChild("PeaceReviewWhitePeace", true, false) is Control choices)
                _warDetailScroll.EnsureControlVisible(choices);
            return;
        }
        EnsureScreen("peace_offer", BuildPeaceOfferInterface);
        OpenPeaceOffer(war.Id);
        if (_peaceOfferLayer.Visible && _shownPeaceOfferWar == war.Id) CloseWarLedger();
    }
}
