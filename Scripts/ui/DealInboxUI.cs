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
    // Whose standing answers the strip last showed: an armed "sign if beneficial" is the press of
    // that player in that campaign, never a step another seat or another save inherits.
    private int _dealAnswerSeat = -1;
    private WeakReference<Campaign> _dealAnswerCampaign;

    private string DealInboxKey()
    {
        CountIncomingDiplomaticInbox();
        var paper = _campaign.DealOffers.FirstOrDefault(o => o.Id == _dealInboxSelected);
        var demand = _campaign.UltimatumPapers.FirstOrDefault(candidate => candidate.Id == _ultimatumInboxSelected);
        return $"{Loc.Language}|{_mailbox.Revision}|{_campaign.Player?.Id ?? -1}|{_campaign.ElapsedDays}|{_campaign.MapRevision}|" +
            $"{_campaign.DealInboxRevision}|{_campaign.NationById(paper?.FromId ?? -1)?.Treasury:R}|" +
            $"{_campaign.NationById(paper?.ToId ?? -1)?.Treasury:R}|u:{_ultimatumInboxSelected}|{demand?.State}|{demand?.ExpiresDay}|" +
            $"{AssistanceInboxKey()}|{ArmsInboxKey()}|{DealAnswerKey()}|{_readRequest?.Kind}|{_readRequest?.Id}|{ReviewedCall()}";
    }

    private int _dealInboxLastShellRevision = -1;
    private readonly PlayerMailbox _mailbox = new();
    private readonly WeakReference<Campaign> _mailWorld = new(null);
    private (ulong Frame, long Hour, int Seat, int Strategy, int Offers, int Deals, int Demands, int Calls,
        int Assistance, int Arms, int Leases, int Events) _mailStamp;

    internal void InvalidateInboxCountCache() => _mailWorld.SetTarget(null);

    internal int CountIncomingDiplomaticInbox() => CurrentMail().Count;

    private InboxNotice CurrentMail()
    {
        if (_observerMode || _campaign?.Player is not { } player || _campaign.ObserverMode)
        {
            if (_mailWorld.TryGetTarget(out _))
            {
                _mailbox.Reset();
                InvalidateInboxCountCache();
            }
            return default;
        }
        // The shell, clock and dossier request this same list while building
        // a single frame. A paused order can change its contents during it.
        var c = _campaign;
        var stamp = (Engine.GetProcessFrames(), c.ElapsedHours, player.Id, c.StrategicRevision,
            c.DealInboxRevision, c.DealOffers.Count, c.UltimatumPapers.Count, c.InterventionRequests.Count,
            c.AssistanceRequests.Count, c.ArmsShipmentRequests.Count, c.LeaseOffers.Count, c.PendingEvents.Count);
        if (_mailStamp == stamp && _mailWorld.TryGetTarget(out var world) && ReferenceEquals(world, c))
            return _mailbox.Notice;
        _mailStamp = stamp;
        _mailWorld.SetTarget(c);
        _mailbox.Refresh(c, player.Id);
        return _mailbox.Notice;
    }

    private void RefreshNegotiationNotifications(bool allowShellRefresh = true)
    {
        var inbox = CurrentMail();
        if (!_observerMode && _campaign is { ObserverMode: false, Player: not null } && _mailbox.TakeArrival())
            PlayStrategicCue("deal_received");

        RefreshDatePlateDeals(inbox);
        if (IsNewShellActive && _dealInboxLastShellRevision != _mailbox.Revision)
        {
            _dealInboxLastShellRevision = _mailbox.Revision;
            if (allowShellRefresh) RefreshNewShell();
            else _shell?.MarkInboxAndAlertsDirty();
        }
        if (IsInstanceValid(_diplomacyInboxButton))
        {
            var label = DiplomacyInboxCaption(inbox.Count);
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
        ReadMail(LetterKind.Demand, paper.Id);
    }

    private bool _openingInbox;

    internal void OpenDealInbox()
    {
        // Hiding the mobile strip can synchronously release its pressed button.
        // Do not replace the live inbox while its controls are still being built.
        if (_openingInbox || _campaign?.Player is null || _observerMode || _campaign.ObserverMode) return;
        _openingInbox = true;
        try
        {
            _shell?.Messages.Close();
            CloseDealComposer();
            CloseUltimatumComposer();
            _dealReturnFocus = GetViewport().GuiGetFocusOwner();
            _dealInboxVisible = true;
            _dealInboxKey = _dealInboxMessage = _dealAnswerConfirmKind = "";
            _dealInboxConfirm = -1;
            BuildMailWindow();
        }
        finally { _openingInbox = false; }
    }

    private void BuildMailWindow()
    {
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
        InvalidateInboxCountCache();
        CountIncomingDiplomaticInbox();
        if (_dealInboxSelected < 0 && _ultimatumInboxSelected < 0 && _assistanceInboxSelected < 0 &&
            _armsInboxSelected < 0 && _mailbox.Letters.Count > 0)
        {
            var first = _mailbox.Letters[0];
            ChooseMail(first.Kind, first.Id, first);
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
            if (_dealAnswerSeat >= 0 && _dealInboxVisible && _dealAnswerSeat != playerId) ResetMailChoice();
            _dealAnswerSeat = playerId;
            _dealAnswerCampaign = new WeakReference<Campaign>(_campaign);
        }
        var key = DealInboxKey();
        if (!force && (key == _dealInboxKey || InterfaceInteractionGuard.Busy(_dealComposer))) return;
        if (key != _dealInboxKey)
        {
            _dealInboxConfirm = _ultimatumInboxConfirm = _assistanceConfirm = _armsConfirm = -1;
            _confirmRequest = null;
            _dealInboxMessage = "";
        }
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
        DrawInboxLetters(player, scroll);
    }

    private void ShowSelectedOffer(DealOffer[] papers, Nation player)
    {
        var touch = IsTouchPrimaryUi;
        var selected = papers.FirstOrDefault(o => o.Id == _dealInboxSelected) ?? papers.FirstOrDefault();
        if (selected is null)
        {
            _dealInboxDetail.AddChild(WrappedUltimatumText(Tr("mail.select"), 16));
            return;
        }
        _dealInboxSelected = selected.Id;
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
