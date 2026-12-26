using System;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private Button _diplomacyInboxButton;
    private VBoxContainer _dealInboxRows, _dealInboxDetail;
    private HBoxContainer _dealInboxBody;
    private ScrollContainer _dealInboxScroll, _dealInboxTerms;
    private (int Deal, int Ultimatum, int Assistance, int Arms) _dealInboxReading;
    private HFlowContainer _dealInboxActions;
    private bool _dealInboxVisible;
    private int _dealInboxSelected = -1, _dealInboxConfirm = -1, _ultimatumInboxSelected = -1, _ultimatumInboxConfirm = -1;
    private string _dealInboxKey = "", _dealInboxConfirmKey = "", _dealInboxMessage = "";
    private int _dealNoticeViewer = -1;
    // Whose standing answers the strip last showed: an armed "sign if beneficial" is the press of
    // that player in that campaign, never a step another seat or another save inherits.
    private int _dealAnswerSeat = -1;
    private WeakReference<Campaign> _dealAnswerCampaign;
    private bool _dealNoticeObserver;
    private System.Collections.Generic.HashSet<int> _dealNoticeIds = new();
    private System.Collections.Generic.HashSet<int> _ultimatumNoticeIds = new();

    private string DealInboxKey()
    {
        var paper = _campaign.DealOffers.FirstOrDefault(o => o.Id == _dealInboxSelected);
        var demand = _campaign.UltimatumPapers.FirstOrDefault(candidate => candidate.Id == _ultimatumInboxSelected);
        return $"{Loc.Language}|{_campaign.Player?.Id ?? -1}|{_campaign.ElapsedDays}|{_campaign.MapRevision}|" +
            $"{_campaign.DealInboxRevision}|{_campaign.NationById(paper?.FromId ?? -1)?.Treasury:R}|" +
            $"{_campaign.NationById(paper?.ToId ?? -1)?.Treasury:R}|u:{_ultimatumInboxSelected}|{demand?.State}|{demand?.ExpiresDay}|{AssistanceInboxKey()}|{ArmsInboxKey()}|{LeaseInboxKey()}|{DealAnswerKey()}";
    }

    private int _dealInboxLastShellCount = -1;

    // Asked on every interface refresh, by the date plate and again by the shell's inbox bar. Four of its parts walked
    // every relation in the world, one of them building a list only to count it; they are one walk now
    // (RelationPapersIncoming). The answer is kept for the rest of the frame unless the inbox moved or the hour turned.
    // Not across frames: agreements, assistance, arms, and leases do not move DealInboxRevision.
    private Campaign _inboxCountCampaign;
    private (ulong Frame, int Day, long Hours, int Relations, int Revision, int Offers, int Ultimatums, int Assist, int Arms, int Leases, int Pid) _inboxCountKey;
    private int _inboxCount;

    internal void InvalidateInboxCountCache() => _inboxCountCampaign = null;

    internal int CountIncomingDiplomaticInbox()
    {
        if (_observerMode || _campaign?.Player is null) return 0;
        var pid = _campaign.Player.Id;
        var key = (Engine.GetProcessFrames(), _campaign.ElapsedDays, _campaign.ElapsedHours, _campaign.Relations.Count,
            _campaign.DealInboxRevision, _campaign.DealOffers.Count, _campaign.UltimatumPapers.Count,
            _campaign.AssistanceRequests.Count, _campaign.ArmsShipmentRequests.Count, _campaign.LeaseOffers.Count, pid);
        if (ReferenceEquals(_inboxCountCampaign, _campaign) && key == _inboxCountKey) return _inboxCount;
        _inboxCountCampaign = _campaign;
        _inboxCountKey = key;
        return _inboxCount = DealNegotiations.Incoming(_campaign, pid)
            + ForeignAssistance.Incoming(_campaign, pid)
            + ArmsShipmentRequests.Incoming(_campaign, pid)
            + Ultimatum.Incoming(_campaign, pid)
            + LeaseOffersIncoming()
            + RelationPapersIncoming(pid);
    }

    /// <summary>
    /// The papers waiting on the player's relations, in one walk: an access request (MilitaryAccess.Incoming), a
    /// diplomatic act (DiplomaticActs.Incoming), an ally-rival paper (AllyRivalShift.Incoming) and an agreement offer
    /// (AgreementSystem.OfferedTo), each by its own Pending rule and each not of the player's own asking.
    /// </summary>
    private int RelationPapersIncoming(int pid)
    {
        var count = 0;
        foreach (var r in _campaign.Relations.Values)
        {
            if (r.A != pid && r.B != pid) continue;
            if (MilitaryAccess.Pending(_campaign, r) && r.MilitaryAccessRequestedBy != pid) count++;
            if (DiplomaticActs.Pending(_campaign, r) && r.DiplomaticActBy != pid) count++;
            if (AllyRivalShift.Pending(_campaign, r) && r.RivalShiftPaperBy != pid) count++;
            if (r.AgreementOfferedBy != pid && AgreementSystem.OfferPending(_campaign, r) &&
                _campaign.NationById(r.AgreementOfferedBy) is not null) count++;
        }
        return count;
    }

    private readonly System.Collections.Generic.HashSet<int> _dealNoticeScratch = new();
    private readonly System.Collections.Generic.HashSet<int> _ultimatumNoticeScratch = new();
    private readonly System.Collections.Generic.HashSet<int> _assistanceNoticeScratch = new();
    private readonly System.Collections.Generic.HashSet<int> _armsNoticeScratch = new();

    private static bool SyncNoticeSet(System.Collections.Generic.HashSet<int> previous, System.Collections.Generic.HashSet<int> next)
    {
        var added = false;
        foreach (var id in next)
            if (!previous.Contains(id)) { added = true; break; }
        previous.Clear();
        foreach (var id in next) previous.Add(id);
        return added;
    }

    private void RefreshNegotiationNotifications(bool allowShellRefresh = true)
    {
        var count = CountIncomingDiplomaticInbox();
        var playerId = _campaign?.Player?.Id ?? -1;
        var day = _campaign.ElapsedDays;
        _dealNoticeScratch.Clear();
        _ultimatumNoticeScratch.Clear();
        _assistanceNoticeScratch.Clear();
        _armsNoticeScratch.Clear();
        if (!_observerMode && playerId >= 0)
        {
            var offers = _campaign.DealOffers;
            for (var i = 0; i < offers.Count; i++)
            {
                var o = offers[i];
                if (o.Pending && o.ToId == playerId && o.ExpiresDay > day) _dealNoticeScratch.Add(o.Id);
            }
            var papers = _campaign.UltimatumPapers;
            for (var i = 0; i < papers.Count; i++)
            {
                var o = papers[i];
                if (o.Pending && o.ToId == playerId && o.ExpiresDay > day) _ultimatumNoticeScratch.Add(o.Id);
            }
            var assistanceReqs = _campaign.AssistanceRequests;
            for (var i = 0; i < assistanceReqs.Count; i++)
            {
                var r = assistanceReqs[i];
                if (r.State == ForeignAssistanceState.Pending && r.DonorId == playerId && r.ExpiresDay > day) _assistanceNoticeScratch.Add(r.Id);
            }
            var armsReqs = _campaign.ArmsShipmentRequests;
            for (var i = 0; i < armsReqs.Count; i++)
            {
                var r = armsReqs[i];
                if (r.State == ArmsShipmentState.Pending && r.DonorId == playerId && r.ExpiresDay > day) _armsNoticeScratch.Add(r.Id);
            }
        }
        var shouldNotify = !_observerMode && !_dealNoticeObserver && _dealNoticeViewer == playerId;
        var hasNewDeal = SyncNoticeSet(_dealNoticeIds, _dealNoticeScratch);
        var hasNewUltimatum = SyncNoticeSet(_ultimatumNoticeIds, _ultimatumNoticeScratch);
        var hasNewAssistance = SyncNoticeSet(_assistanceNoticeIds, _assistanceNoticeScratch);
        var hasNewArms = SyncNoticeSet(_armsNoticeIds, _armsNoticeScratch);
        // A load or hotseat change primes quietly; receipt still is not a signature.
        if (shouldNotify && (hasNewDeal || hasNewUltimatum || hasNewAssistance || hasNewArms))
            PlayStrategicCue("deal_received");
        _dealNoticeViewer = playerId;
        _dealNoticeObserver = _observerMode;
        // The date plate keeps the same target even when the last paper expires.
        RefreshDatePlateDeals(count);
        if (IsNewShellActive && _dealInboxLastShellCount != count)
        {
            _dealInboxLastShellCount = count;
            if (allowShellRefresh) RefreshNewShell();
            else _shell?.MarkInboxAndAlertsDirty();
        }
        if (IsInstanceValid(_diplomacyInboxButton))
        {
            var label = DiplomacyInboxCaption(count);
            if (_diplomacyInboxButton.Text != label) _diplomacyInboxButton.Text = label;
        }
        if (_dealInboxVisible && IsInstanceValid(_dealComposer)) RefreshDealInbox();
    }

    private static string DiplomacyInboxCaption(int count)
    {
        if (IsTouchPrimaryUi) return count > 0 ? Simulation.Loc.Format("diplomacy.phone.inbox_count", count) : Tr("diplomacy.phone.inbox");
        return count > 0 ? Simulation.Loc.Format("Diplomatic inbox ({0})", count) : Tr("Diplomatic inbox");
    }

    private UltimatumPaper NearestIncomingDemand()
    {
        if (_observerMode || _campaign?.Player is not { } player || _campaign.ObserverMode) return null;
        return _campaign.UltimatumPapers.Where(p => p.ToId == player.Id && p.Pending && p.ExpiresDay > _campaign.ElapsedDays)
            .MinBy(p => p.ExpiresDay);
    }

    private void OpenUrgentDemand()
    {
        // A new day may have overtaken the header. Resolve the live letter at the press.
        if (NearestIncomingDemand() is not { } paper) { RefreshDealInbox(force: true); return; }
        _dealAnswersOpen = _dealRuledOpen = false;
        _dealAnswerConfirmKind = "";
        _dealInboxScroll.ScrollVertical = 0;
        ReadInboxDemand(paper.Id);
    }

    private void ReadInboxDemand(int id)
    {
        _ultimatumInboxSelected = id;
        _dealInboxSelected = _assistanceInboxSelected = -1;
        ClearArmsInboxSelection();
        _dealInboxMessage = "";
        _dealInboxConfirm = _ultimatumInboxConfirm = -1;
        RefreshDealInbox(force: true);
    }

    internal void OpenDealInbox()
    {
        if (_campaign?.Player is null || _observerMode || _campaign.ObserverMode) return;
        _shell?.Messages.Close();
        CloseDealComposer();
        CloseUltimatumComposer();
        _dealReturnFocus = GetViewport().GuiGetFocusOwner();
        _dealInboxVisible = true;
        _dealInboxKey = ""; _dealInboxMessage = ""; _dealInboxConfirm = -1; _dealAnswerConfirmKind = "";
        _dealComposer = FullLayer("DiplomaticInbox");
        _hudLayer.AddChild(_dealComposer);
        var shade = new ColorRect { Color = Ui.Colour("surface.overlay"), MouseFilter = MouseFilterEnum.Stop };
        shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect); _dealComposer.AddChild(shade);
        var panel = TexturedPanel(_dealComposer);
        ChromePlateArt.AttachSurfaceTexture(panel, "laid_paper");
        panel.Name = "DiplomaticInboxPanel";
        Ui.Place(panel, "modal.deal");
        if (IsNewShellActive)
        {
            OnNewShellWorkspaceRaised(_dealComposer);
            FitNewShellWorkspaceLayer(_dealComposer);
        }
        var touch = IsTouchPrimaryUi;
        var rows = touch ? PanelRows(panel, 12, 8, 5) : PanelRows(panel, 20, 16, 12);
        var closeSize = IsTouchPrimaryUi ? 48 : 36;
        var close = ActionButton("×", CloseDealComposer, closeSize, closeSize);
        close.Name = "CloseDiplomaticInbox";
        close.AccessibilityName = Tr("Close");
        var header = ScreenHeader(rows, "Diplomatic inbox", Loc.Get("dispatch.inbox.review"), false, HandbookButton("deals"), close);
        BuildDealAnswerStrip(rows, header);
        _dealInboxBody = new HBoxContainer { Name = "DiplomaticPapers", SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill, ClipContents = true };
        _dealInboxBody.AddThemeConstantOverride("separation", touch ? 8 : 16);
        rows.AddChild(_dealInboxBody);
        var listFrame = new PanelContainer { Name = "OfferListFrame", CustomMinimumSize = new(touch ? 0 : 290, 0),
            SizeFlagsHorizontal = touch ? SizeFlags.ExpandFill : SizeFlags.Fill, SizeFlagsVertical = SizeFlags.ExpandFill, ClipContents = true };
        listFrame.SetMeta("atlas_section_ground", "surface.inset");
        listFrame.AddThemeStyleboxOverride("panel", AtlasSurfaceSkin.Section("surface.inset"));
        AtlasSurfaceSkin.Attach(listFrame, AtlasSurfaceSkin.Level.Inset, "surface.inset");
        _dealInboxBody.AddChild(listFrame);
        _dealInboxScroll = new ScrollContainer { Name = "DiplomaticPaperScroll", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill, ClipContents = true, FollowFocus = true };
        listFrame.AddChild(_dealInboxScroll);
        _dealInboxRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _dealInboxRows.AddThemeConstantOverride("separation", touch ? 2 : 6); _dealInboxScroll.AddChild(_dealInboxRows);
        var detailFrame = new PanelContainer { Name = "OfferDetailFrame", SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill, ClipContents = true };
        detailFrame.SetMeta("atlas_section_ground", "surface.inset");
        detailFrame.AddThemeStyleboxOverride("panel", AtlasSurfaceSkin.Section("surface.inset"));
        AtlasSurfaceSkin.Attach(detailFrame, AtlasSurfaceSkin.Level.Inset, "surface.inset");
        if (touch) detailFrame.SizeFlagsStretchRatio = 2;
        _dealInboxBody.AddChild(detailFrame);
        var detailColumn = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill, ClipContents = true };
        detailFrame.AddChild(detailColumn);
        _dealInboxTerms = new ScrollContainer { Name = "DiplomaticTermsScroll", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill, ClipContents = true, FollowFocus = true };
        detailColumn.AddChild(_dealInboxTerms);
        _dealInboxDetail = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _dealInboxDetail.AddThemeConstantOverride("separation", touch ? 4 : 10); _dealInboxTerms.AddChild(_dealInboxDetail);
        // Keep consent actions visible even while a small window scrolls a long letter.
        _dealInboxActions = new HFlowContainer { Name = "DealInboxActions", Visible = false, SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkEnd, ClipContents = true };
        _dealInboxActions.AddThemeConstantOverride("h_separation", 10);
        _dealInboxActions.AddThemeConstantOverride("v_separation", 6);
        detailColumn.AddChild(_dealInboxActions);
        var player = _campaign?.Player;
        if (player is not null)
        {
            // A direct link to another paper supersedes a previously read ultimatum.
            if (_dealInboxSelected >= 0 || _assistanceInboxSelected >= 0 || _armsInboxSelected >= 0 ||
                !_campaign.UltimatumPapers.Any(paper => paper.Id == _ultimatumInboxSelected && paper.ToId == player.Id && paper.Pending))
                _ultimatumInboxSelected = -1;
            if (_ultimatumInboxSelected < 0 && _assistanceInboxSelected < 0 && _armsInboxSelected < 0 &&
                !_campaign.DealOffers.Any(o => o.Id == _dealInboxSelected && (o.FromId == player.Id || o.ToId == player.Id)))
            {
                _dealInboxSelected = _campaign.DealOffers.Where(o => o.ToId == player.Id && o.Pending)
                    .OrderBy(o => o.ExpiresDay).Select(o => o.Id).DefaultIfEmpty(-1).First();
                if (_dealInboxSelected < 0) _ultimatumInboxSelected = NearestIncomingDemand()?.Id ?? -1;
            }
        }
        else
        {
            _ultimatumInboxSelected = -1;
            _dealInboxSelected = -1;
        }
        RefreshDealInbox(force: true);
    }

    private static string OfferStateKey(DealOffer paper) => paper.State switch
    {
        DealOfferState.Pending => "Awaiting reply", DealOfferState.Accepted => "Signed",
        DealOfferState.Declined => "Declined", DealOfferState.Withdrawn => "Withdrawn",
        DealOfferState.Expired => "Expired", DealOfferState.Invalidated => "No longer valid",
        _ => "Counterproposal sent"
    };

    /// <summary>
    /// The answer to a press. A rebuild for a changed key clears the message with every armed
    /// confirmation, and the press itself changed the key, so the message is set after that rebuild.
    /// </summary>
    private void ShowDealInboxOutcome(string message)
    {
        if (_dealInboxVisible && IsInstanceValid(_dealInboxRows) && DealInboxKey() != _dealInboxKey)
            RefreshDealInbox(force: true);
        _dealInboxMessage = message;
        RefreshDealInbox(force: true);
    }

    private void AddInboxDates(bool pending, int created, int expires, int closed, int remaining)
    {
        string DateAt(int day) => ShellMessageModalView.DispatchDate(_campaign, day);
        // Expiry is exclusive. A paper with ExpiresDay == today cannot be signed.
        var dates = pending
            ? Loc.Format(Plural.Key("dispatch.inbox.deadline", remaining), DateAt(created), DateAt(expires), remaining)
            : Loc.Format("dispatch.inbox.closed", DateAt(created), DateAt(closed));
        var line = WrappedUltimatumText(dates, 14);
        line.Name = "DiplomaticOfferDates";
        _dealInboxDetail.AddChild(line);
    }

    private void RefreshDealInbox(bool force = false)
    {
        if (!_dealInboxVisible || !IsInstanceValid(_dealInboxRows)) return;
        if (_observerMode || _campaign?.ObserverMode != false) { CloseDealComposer(); return; }
        var player = _campaign?.Player;
        var playerId = player?.Id ?? -1;
        // Before the key, which holds the armed kind: the other player's strip starts unarmed.
        if (_dealAnswerSeat != playerId || _dealAnswerCampaign is null ||
            !_dealAnswerCampaign.TryGetTarget(out var shown) || !ReferenceEquals(shown, _campaign))
        {
            _dealAnswerConfirmKind = "";
            _dealInboxConfirm = _ultimatumInboxConfirm = -1;
            _dealAnswersOpen = _dealRuledOpen = false;
            _dealInboxKey = "";
            _dealAnswerSeat = playerId;
            _dealAnswerCampaign = new WeakReference<Campaign>(_campaign);
        }
        var key = DealInboxKey();
        if (!force && (key == _dealInboxKey || InterfaceInteractionGuard.Busy(_dealComposer))) return;
        if (key != _dealInboxKey) { _dealInboxConfirm = -1; _ultimatumInboxConfirm = -1; _dealInboxMessage = ""; }
        _dealInboxKey = key;
        var scroll = _dealInboxScroll.ScrollVertical;
        var reading = (_dealInboxSelected, _ultimatumInboxSelected, _assistanceInboxSelected, _armsInboxSelected);
        if (reading != _dealInboxReading) _dealInboxTerms.ScrollVertical = 0;
        _dealInboxReading = reading;
        foreach (var child in _dealInboxRows.GetChildren()) { _dealInboxRows.RemoveChild(child); child.QueueFree(); }
        foreach (var child in _dealInboxDetail.GetChildren()) { _dealInboxDetail.RemoveChild(child); child.QueueFree(); }
        foreach (var child in _dealInboxActions.GetChildren()) { _dealInboxActions.RemoveChild(child); child.QueueFree(); }
        _dealInboxActions.Visible = false;
        RefreshDealAnswerStrip();
        if (player is null)
        {
            _dealInboxRows.AddChild(WrappedUltimatumText(Tr("obs.ui.inbox.no_player"), 14));
            _dealInboxDetail.AddChild(WrappedUltimatumText(Tr("obs.ui.inbox.no_player"), 14));
            return;
        }
        AddMilitaryAccessInboxRows();
        AddAllyRivalInboxRows();
        AddDiplomaticActInboxRows();
        AddAgreementInboxRows();
        var touch = IsTouchPrimaryUi;
        var papers = _campaign.DealOffers.Where(o => o.FromId == player.Id || o.ToId == player.Id)
            .OrderBy(o => !o.Pending).ThenBy(o => touch && o.Pending && o.ToId != player.Id)
            .ThenBy(o => o.Pending ? o.ExpiresDay : -o.Id).ToArray();
        Button ordinaryStyle = null;
        void AddLetter(Button row, bool selected)
        {
            if (touch)
            {
                row.CustomMinimumSize = new Vector2(0, DealAnswerTouch);
                row.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                row.Alignment = HorizontalAlignment.Left;
                row.AddThemeFontSizeOverride("font_size", Ui.Text(Ui.TypeStep(14)));
                FitDiplomacyButtonPlate(row, selected ? null : ordinaryStyle);
                if (!selected) ordinaryStyle ??= row;
            }
            _dealInboxRows.AddChild(row);
        }
        foreach (var paper in papers)
        {
            var counterpart = _campaign.NationById(paper.FromId == player.Id ? paper.ToId : paper.FromId);
            var id = paper.Id;
            var worth = DealWorthLine(paper);
            var state = Tr(OfferStateKey(paper));
            if (paper.ByRule) state = Loc.Format("{0} by rule", state);
            // A renewal is the same agreement asked again at its term's end, not a new question.
            if (paper.Trade is { Renewal: true }) state = Loc.Format("Renewal · {0}", state);
            if (worth.Length > 0) state += "\n" + worth;
            var title = Loc.Format("{0} · {1}\n{2}", paper.ToId == player.Id ? Tr("Incoming") : Tr("Outgoing"),
                counterpart?.DisplayName ?? "?", state);
            // The deadline distinguishes a live incoming offer. Keep the signed value,
            // threshold and any exceptional renewal or standing-rule status visible.
            if (touch && paper.Pending && paper.ToId == player.Id && paper.ExpiresDay > _campaign.ElapsedDays)
            {
                var heading = Loc.Format("diplomacy.phone.incoming", counterpart?.DisplayName ?? "?", paper.ExpiresDay - _campaign.ElapsedDays);
                title = heading + "\n" + (paper.ByRule || paper.Trade is { Renewal: true } || worth.Length == 0 ? state : worth);
            }
            var current = id == _dealInboxSelected && _ultimatumInboxSelected < 0;
            var row = ActionButton(title, () =>
            {
                _dealInboxSelected = id; _ultimatumInboxSelected = -1; _assistanceInboxSelected = -1; ClearArmsInboxSelection();
                _dealInboxMessage = ""; _dealInboxConfirm = _ultimatumInboxConfirm = -1;
                RefreshDealInbox(force: true);
            }, 0, worth.Length > 0 ? 76 : 54, current);
            row.Name = $"DiplomaticOffer_{id}"; row.TooltipText = Loc.Format("Offer #{0}", id);
            AddLetter(row, current);
        }
        var ultimatumPapers = _campaign.UltimatumPapers.Where(paper => paper.FromId == player.Id || paper.ToId == player.Id)
            .OrderBy(paper => !paper.Pending).ThenBy(paper => paper.Pending ? paper.ExpiresDay : -paper.Id).ToArray();
        var urgentIndex = 0;
        foreach (var demand in ultimatumPapers)
        {
            var id = demand.Id;
            var urgent = demand.Pending && demand.ToId == player.Id && demand.ExpiresDay > _campaign.ElapsedDays;
            var other = _campaign.NationById(demand.FromId == player.Id ? demand.ToId : demand.FromId);
            var state = touch && urgent ? Loc.Format("diplomacy.phone.demand", demand.ExpiresDay - _campaign.ElapsedDays)
                : Tr(UltimatumStateKey(demand));
            var title = touch && urgent ? state + "\n" + (other?.DisplayName ?? "?")
                : Loc.Format("Ultimatum · {0}\n{1}", other?.DisplayName ?? "?", state);
            var row = ActionButton(title, () => ReadInboxDemand(id), 0, 54, id == _ultimatumInboxSelected);
            row.Name = $"Ultimatum_{id}";
            row.TooltipText = Loc.Format("Ultimatum #{0}", id);
            AddLetter(row, id == _ultimatumInboxSelected);
            if (urgent) _dealInboxRows.MoveChild(row, urgentIndex++);
        }
        var showUltimatum = ultimatumPapers.Any(paper => paper.Id == _ultimatumInboxSelected);
        if (!showUltimatum) _ultimatumInboxSelected = -1;
        playerId = player.Id;
        var armsExplicit = _campaign.ArmsShipmentRequests.Any(r => r.Id == _armsInboxSelected && (r.RequesterId == playerId || r.DonorId == playerId));
        var assistanceSelected = AddAssistanceInboxRows(showDetail: !showUltimatum && !armsExplicit);
        var armsSelected = AddArmsInboxRows(showDetail: !showUltimatum && !assistanceSelected);
        AddLeaseInboxRows();
        if (papers.Length == 0 && _dealInboxRows.GetChildCount() == 0)
            _dealInboxRows.AddChild(WrappedUltimatumText("No offers yet. Propose a deal from a country's diplomacy page.", 14));
        _dealInboxScroll.SetDeferred("scroll_vertical", scroll);
        if (showUltimatum)
        {
            ShowUltimatumPaper(ultimatumPapers.First(paper => paper.Id == _ultimatumInboxSelected));
            _dealInboxKey = DealInboxKey();
            return;
        }
        if (assistanceSelected) { _dealInboxKey = DealInboxKey(); return; }
        if (armsSelected) { _dealInboxKey = DealInboxKey(); return; }
        var selected = papers.FirstOrDefault(o => o.Id == _dealInboxSelected) ?? papers.FirstOrDefault();
        if (selected is null)
        {
            _dealInboxDetail.AddChild(WrappedUltimatumText("Offers of cash, treaties and regions from other governments.", 16));
            return;
        }
        _dealInboxSelected = selected.Id;
        // Selection is part of the cache key; avoid a redundant rebuild next frame.
        _dealInboxKey = DealInboxKey();
        var from = _campaign.NationById(selected.FromId); var to = _campaign.NationById(selected.ToId);
        _dealInboxDetail.AddChild(Title(Loc.Format("Offer #{0} · {1}", selected.Id, Tr(OfferStateKey(selected))), 20, Ui.Colour("text.accent")));
        var countries = new HBoxContainer(); countries.AddThemeConstantOverride("separation", 10);
        _dealInboxDetail.AddChild(countries);
        countries.AddChild(FlagBadge(from?.Tag ?? "", 26));
        var names = WrappedUltimatumText(Loc.Format("{0} → {1}", from?.DisplayName ?? "?", to?.DisplayName ?? "?"), 17);
        countries.AddChild(names); countries.AddChild(FlagBadge(to?.Tag ?? "", 26));
        var remaining = Math.Max(0, selected.ExpiresDay - _campaign.ElapsedDays);
        AddInboxDates(selected.Pending, selected.CreatedDay, selected.ExpiresDay, selected.ClosedDay, remaining);
        _dealInboxDetail.AddChild(WrappedUltimatumText("Offered money is not reserved. Funds, territorial control and treaties are checked again when signing.", 13));
        _dealInboxDetail.AddChild(new HSeparator());
        if (selected.SwayAsk.Length > 0) { ShowInfluenceAsk(selected, from, to, player, remaining); return; }
        var terms = WrappedUltimatumText(Ultimatum.DealSummary(_campaign, from, to, selected.Terms), 16);
        terms.Name = "DiplomaticOfferTerms";
        _dealInboxDetail.AddChild(terms);
        var preview = new DealTerritoryPreview(); _dealInboxDetail.AddChild(preview);
        var ours = selected.FromId == player.Id ? selected.From : selected.To;
        var theirs = selected.FromId == player.Id ? selected.To : selected.From;
        preview.Refresh(_campaign, ours.Regions, theirs.Regions, ours.ReleaseRegions, theirs.ReleaseRegions);
        if (preview.Visible)
            _dealInboxDetail.AddChild(WrappedUltimatumText("Gold: you give. Green: you receive. Hatched: becomes independent.", 12));
        var legal = Ultimatum.ValidateNegotiatedDeal(_campaign, from, to, selected.Terms, out var refusal);
        if (legal && !DealNegotiations.SameGround(_campaign, selected))
        { legal = false; refusal = Tr("The selected regions changed shape. Send a new offer for the current territory."); }
        if (selected.Pending && !legal) _dealInboxDetail.AddChild(WrappedUltimatumText(refusal, 14));
        else if (!selected.Pending && selected.Reason.Length > 0) _dealInboxDetail.AddChild(WrappedUltimatumText(Tr(selected.Reason), 14));
        if (legal && selected.Pending)
        {
            var assessment = Ultimatum.AssessNegotiatedDeal(_campaign, from, to, selected.Terms);
            var balance = WrappedUltimatumText(Loc.Format(touch ? "diplomacy.phone.balance" : "Treasury after signing\nYou: {0}\nPartner: {1}",
                Fmt.Money(selected.FromId == player.Id ? assessment.FromTreasuryAfter : assessment.ToTreasuryAfter),
                Fmt.Money(selected.FromId == player.Id ? assessment.ToTreasuryAfter : assessment.FromTreasuryAfter)), 15);
            balance.Name = "DiplomaticOfferBalance";
            _dealInboxDetail.AddChild(balance);
            AddDealWorth(selected, from, to);
        }
        var actions = _dealInboxActions;
        actions.Visible = selected.Pending;
        if (selected.Pending && selected.ToId == player.Id)
        {
            var accept = ActionButton(_dealInboxConfirm == selected.Id ? "CONFIRM SIGNATURE" : "Review and accept", () =>
            {
                if (_dealInboxConfirm != selected.Id || _dealInboxConfirmKey != DealInboxKey())
                {
                    _dealInboxConfirm = selected.Id; _dealInboxConfirmKey = DealInboxKey();
                    RefreshDealInbox(force: true); return;
                }
                ReplyToDeal(selected.Id, DealReply.Accept);
            }, 180, DealAnswerTouch, true);
            accept.Name = "AcceptDiplomaticOffer"; accept.Disabled = !legal || remaining == 0;
            accept.TooltipText = Ui.Tip(!legal ? refusal : Tr("Press twice to sign."));
            actions.AddChild(accept);
            actions.AddChild(ActionButton("Decline", () => ReplyToDeal(selected.Id, DealReply.Decline), 120, DealAnswerTouch));
            var counter = ActionButton("Counterproposal", () => CounterDeal(selected), 170, DealAnswerTouch);
            counter.Name = "CounterDiplomaticOffer"; counter.Disabled = remaining == 0 || !_campaign.FeatureEnabled("deals");
            counter.TooltipText = Ui.Tip(Tr("Swap the sides into an editable draft. A refused counterproposal leaves the original offer available."));
            actions.AddChild(counter);
        }
        else if (selected.Pending && selected.FromId == player.Id)
            actions.AddChild(ActionButton("Withdraw offer", () => ReplyToDeal(selected.Id, DealReply.Withdraw), 170, DealAnswerTouch));
        if (_dealInboxMessage.Length > 0) _dealInboxDetail.AddChild(WrappedUltimatumText(_dealInboxMessage, 14));
    }

    /// <summary>
    /// A paper of an influence ask (II.12): what the power asks, the region it names, and the price of
    /// refusing known beforehand; Accept and Decline only - an ultimatum has no counterproposal. A lapse
    /// is a refusal.
    /// </summary>
    private void ShowInfluenceAsk(DealOffer selected, Nation from, Nation to, Nation player, int remaining)
    {
        var ask = InfluenceAsks.Find(selected.SwayAsk);
        var name = ask is null ? selected.SwayAsk : ShellCountrySwayView.AskName(ask);
        _dealInboxDetail.AddChild(WrappedUltimatumText(Loc.Format("influence.paper.title_fmt", from?.DisplayName ?? "?", name), 16));
        if (selected.SwayRegion >= 0 && _campaign.StateByMapIndex(selected.SwayRegion) is { } region)
            _dealInboxDetail.AddChild(WrappedUltimatumText(Loc.Format("influence.paper.region_fmt", region.DisplayName), 14));
        _dealInboxDetail.AddChild(WrappedUltimatumText(Loc.Get("influence.paper.body"), 13));
        if (ask is not null)
        {
            var parts = new System.Collections.Generic.List<string>(4);
            if (ask.CallDebt) parts.Add(Loc.Get("influence.paper.yours_call_debt"));
            if (ask.SponsoredCoup) parts.Add(Loc.Get("influence.paper.yours_coup"));
            if (ask.DiscountCb) parts.Add(Loc.Get("influence.paper.yours_cb"));
            if (ask.RefusalStakeLoss > 0f) parts.Add(Loc.Format("influence.paper.yours_stake_fmt", Fmt.Number(ask.RefusalStakeLoss, "0")));
            _dealInboxDetail.AddChild(WrappedUltimatumText(parts.Count == 0 ? Loc.Get("influence.paper.price_none")
                : Loc.Format("influence.paper.price_fmt", string.Join("; ", parts)), 14));
        }
        if (!selected.Pending && selected.Reason.Length > 0) _dealInboxDetail.AddChild(WrappedUltimatumText(Tr(selected.Reason), 14));
        var actions = _dealInboxActions;
        actions.Visible = selected.Pending;
        if (selected.Pending && selected.ToId == player.Id)
        {
            var accept = ActionButton(_dealInboxConfirm == selected.Id ? "CONFIRM SIGNATURE" : "Review and accept", () =>
            {
                if (_dealInboxConfirm != selected.Id || _dealInboxConfirmKey != DealInboxKey())
                {
                    _dealInboxConfirm = selected.Id; _dealInboxConfirmKey = DealInboxKey();
                    RefreshDealInbox(force: true); return;
                }
                ReplyToDeal(selected.Id, DealReply.Accept);
            }, 180, DealAnswerTouch, true);
            accept.Name = "AcceptDiplomaticOffer"; accept.Disabled = remaining == 0;
            accept.TooltipText = Ui.Tip(Tr("Press twice to sign."));
            actions.AddChild(accept);
            actions.AddChild(ActionButton("Decline", () => ReplyToDeal(selected.Id, DealReply.Decline), 120, DealAnswerTouch));
        }
        else if (selected.Pending && selected.FromId == player.Id)
            actions.AddChild(ActionButton("Withdraw offer", () => ReplyToDeal(selected.Id, DealReply.Withdraw), 170, DealAnswerTouch));
        if (_dealInboxMessage.Length > 0) _dealInboxDetail.AddChild(WrappedUltimatumText(_dealInboxMessage, 14));
    }

    private static string UltimatumStateKey(UltimatumPaper demand) => demand.State switch
    {
        UltimatumPaperState.Pending => "Awaiting reply",
        UltimatumPaperState.Yielded => "Yielded",
        UltimatumPaperState.Refused => "Refused",
        UltimatumPaperState.Expired => "Expired",
        _ => "No longer valid"
    };

    private void ShowUltimatumPaper(UltimatumPaper demand)
    {
        var from = _campaign.NationById(demand.FromId);
        var to = _campaign.NationById(demand.ToId);
        _dealInboxDetail.AddChild(Title(Loc.Format("Ultimatum #{0} · {1}", demand.Id, Tr(UltimatumStateKey(demand))), 20, Ui.Colour("text.accent")));
        var countries = new HBoxContainer();
        countries.AddThemeConstantOverride("separation", 10);
        _dealInboxDetail.AddChild(countries);
        countries.AddChild(FlagBadge(from?.Tag ?? "", 26));
        var names = WrappedUltimatumText(Loc.Format("{0} → {1}", from?.DisplayName ?? "?", to?.DisplayName ?? "?"), 17);
        countries.AddChild(names);
        countries.AddChild(FlagBadge(to?.Tag ?? "", 26));
        var remaining = Math.Max(0, demand.ExpiresDay - _campaign.ElapsedDays);
        AddInboxDates(demand.Pending, demand.CreatedDay, demand.ExpiresDay, demand.ClosedDay, remaining);
        _dealInboxDetail.AddChild(WrappedUltimatumText("Nothing has been handed over. Yielding gives them exactly what this paper asks and starts a truce. Refusing keeps everything and gives them a reason for war.", 13));
        _dealInboxDetail.AddChild(new HSeparator());
        _dealInboxDetail.AddChild(WrappedUltimatumText(Ultimatum.Summary(_campaign, demand.Terms), 16));
        var preview = new DealTerritoryPreview();
        _dealInboxDetail.AddChild(preview);
        preview.Refresh(_campaign, System.Array.Empty<int>(), demand.Regions, false, false);
        if (preview.Visible)
            _dealInboxDetail.AddChild(WrappedUltimatumText("Green: they are asking you to give this. Gold is not used on an ultimatum.", 12));
        var refusal = "";
        var legal = demand.Pending && from is not null && to is not null &&
            Ultimatum.ValidateTerms(_campaign, from, to, demand.Terms, out refusal);
        if (demand.Pending && !legal) _dealInboxDetail.AddChild(WrappedUltimatumText(refusal, 14));
        else if (!demand.Pending && demand.Reason.Length > 0) _dealInboxDetail.AddChild(WrappedUltimatumText(Tr(demand.Reason), 14));
        var actingPlayer = _observerMode ? null : _campaign?.Player;
        _dealInboxActions.Visible = actingPlayer is not null && demand.Pending && demand.ToId == actingPlayer.Id;
        if (!_dealInboxActions.Visible)
        {
            if (_dealInboxMessage.Length > 0) _dealInboxDetail.AddChild(WrappedUltimatumText(_dealInboxMessage, 14));
            return;
        }
        var yield = ActionButton(_ultimatumInboxConfirm == demand.Id ? "CONFIRM YIELD" : "Yield", () =>
        {
            if (_ultimatumInboxConfirm != demand.Id || _dealInboxConfirmKey != DealInboxKey())
            {
                _ultimatumInboxConfirm = demand.Id;
                _dealInboxConfirmKey = DealInboxKey();
                RefreshDealInbox(force: true);
                return;
            }
            ReplyToUltimatum(demand.Id, Ultimatum.Answer.Yield);
        }, 180, IsTouchPrimaryUi ? DealAnswerTouch : 36, true);
        yield.Name = "YieldUltimatum";
        yield.Disabled = !legal || remaining == 0;
        yield.TooltipText = Ui.Tip(!legal ? refusal : Tr("Two clicks hand over exactly what this paper asks. Opening or reading it never counts as yielding."));
        _dealInboxActions.AddChild(yield);
        var refuse = ActionButton("Refuse", () => ReplyToUltimatum(demand.Id, Ultimatum.Answer.Refuse), 120, IsTouchPrimaryUi ? DealAnswerTouch : 36);
        refuse.Name = "RefuseUltimatum";
        refuse.TooltipText = Ui.Tip(Tr("The land stays. They remember the refusal and may go to war after the short truce."));
        _dealInboxActions.AddChild(refuse);
        if (_dealInboxMessage.Length > 0) _dealInboxDetail.AddChild(WrappedUltimatumText(_dealInboxMessage, 14));
    }

    private void ReplyToUltimatum(int id, Ultimatum.Answer reply)
    {
        if (_observerMode || _campaign?.Player is not { } player) return;
        var command = new AnswerUltimatumCommand { IssuerId = player.Id, PaperId = id, Reply = reply };
        _campaign.Commands.Enqueue(command);
        _campaign.Commands.ApplyAll(_campaign);
        InvalidateInboxCountCache();
        _shell?.MarkInboxAndAlertsDirty();
        ForceDiplomacyRefresh();
        Refresh();
        _dealInboxMessage = _networkConnected && !_networkIsHost
            ? Tr("Answer sent to the host. Awaiting confirmation.") : command.Outcome.Note;
        _ultimatumInboxConfirm = -1;
        RefreshDealInbox(force: true);
    }

    private void ReplyToDeal(int id, DealReply reply)
    {
        if (_observerMode || _campaign?.Player is not { } player) return;
        var command = new RespondDealCommand { IssuerId = player.Id, OfferId = id, Reply = reply };
        _campaign.Commands.Enqueue(command); _campaign.Commands.ApplyAll(_campaign);
        InvalidateInboxCountCache();
        _shell?.MarkInboxAndAlertsDirty();
        ForceDiplomacyRefresh(); Refresh();
        _dealInboxMessage = _networkConnected && !_networkIsHost
            ? Tr("Answer sent to the host. Awaiting confirmation.") : command.Outcome.Note;
        _dealInboxConfirm = -1;
        RefreshDealInbox(force: true);
    }

    private void CounterDeal(DealOffer paper)
    {
        if (_observerMode || _campaign?.Player is not { } player) return;
        if (!paper.Pending || paper.ToId != player.Id || paper.ExpiresDay <= _campaign.ElapsedDays) return;
        var target = _campaign.NationById(paper.FromId);
        // The trade terms are the pair's, not a half's: they open in the shared strip as written.
        OpenDealComposer(target, Ultimatum.TradeOf(paper.Terms));
        _dealCounterParentId = paper.Id;
        void LoadHalf(Ultimatum.Side half, bool give)
        {
            var chosen = give ? _dealGiveRegions : _dealAskRegions;
            chosen.UnionWith(half.Regions ?? Array.Empty<int>());
            foreach (var choice in _dealComposer.FindChildren(give ? "DealGiveRegion_*" : "DealAskRegion_*", "CheckBox", true, false).OfType<CheckBox>())
                if (int.TryParse(choice.Name.ToString().Split('_').Last(), out var region)) choice.SetPressedNoSignal(chosen.Contains(region));
            (give ? _dealGivePact : _dealAskPact).SetPressedNoSignal(half.NonAggression);
            (give ? _dealGiveEmbargo : _dealAskEmbargo).SetPressedNoSignal(half.LiftEmbargo);
            (give ? _dealGiveRelease : _dealAskRelease).SetPressedNoSignal(half.ReleaseRegions);
            (give ? _dealGiveCash : _dealAskCash).Value = half.Cash;
            LoadDealPactTerms(half, give);
        }
        LoadHalf(paper.To, give: true); LoadHalf(paper.From, give: false);
        RefreshDealComposer();
    }
}
