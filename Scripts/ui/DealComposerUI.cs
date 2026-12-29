using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The deal composer: the ultimatum's table turned level. The ultimatum composer asks
/// "what do we take"; this one builds both halves of the table at once - what we put on
/// it, and what we ask the other side to put - and shows the answer they are expected to
    /// give before anything is sent, using the simulation's read-only assessment.
    /// Sending still revalidates ownership, funds and consent against current state.
/// </summary>
public partial class DealOrForceGame
{
    private Control _dealComposer;
    private readonly HashSet<int> _dealGiveRegions = new();
    private readonly HashSet<int> _dealAskRegions = new();
    private SpinBox _dealGiveCash, _dealAskCash;
    private CheckBox _dealGivePact, _dealGiveEmbargo;
    private CheckBox _dealAskPact, _dealAskEmbargo;
    private CheckBox _dealGiveCorridor, _dealGiveTech, _dealGiveBase, _dealGiveCredit;
    private CheckBox _dealAskCorridor, _dealAskTech, _dealAskBase, _dealAskCredit;
    private CheckBox _dealChokepointTransit, _dealCeasefireMediation;
    private Label _dealTruceLine;
    private CheckBox _dealGiveRelease, _dealAskRelease;
    private Label _dealAssessment, _dealTerms, _dealTreasuries, _dealValuation;
    private Label _dealWeightFigure, _dealPayFigure, _dealAskFigure;
    private Control _dealReturnFocus;
    private Button _dealSend, _dealClose, _dealBalance, _dealAskMore;
    private WarBar _dealMeter;
    private DealTerritoryPreview _dealTerritoryPreview;
    private Label _dealMapHint;
    private float _dealBalanceCash, _dealAskMoreCash;
    private int _dealTarget = -1;
    private sealed record ReviewedOffer(Ultimatum.DealReview Terms, int ParentId, ulong FirstFrame);
    private ReviewedOffer _reviewedOffer;
    private bool _dealCompleted;
    private int _dealCounterParentId;

    private void CloseDealComposer()
    {
        if (IsInstanceValid(_dealComposer))
        {
            CancelWorkspaceNavigation(_dealComposer);
            _dealComposer.GetParent()?.RemoveChild(_dealComposer);
            _dealComposer.QueueFree();
        }
        _dealComposer = null;
        if (_dealInboxVisible)
        {
            ResetMailChoice();
            _dealInboxRows = _dealInboxDetail = null;
            _dealInboxScroll = _dealInboxTerms = null;
            _dealInboxActions = null;
            _dealInboxBody = null;
        }
        _dealInboxVisible = false;
        _dealCounterParentId = 0;
        _dealGiveRegions.Clear();
        _dealAskRegions.Clear();
        ClearDealPactTerms();
        _reviewedOffer = null;
        _dealCompleted = false;
        if (IsInstanceValid(_dealReturnFocus) && _dealReturnFocus.IsVisibleInTree()) _dealReturnFocus.GrabFocus();
        _dealReturnFocus = null;
        if (IsNewShellActive && _hudLayer is { Visible: true }) { SyncNewShellModalState(); RefreshNewShell(force: true); }
    }

    private Ultimatum.Side DealGiveSide() => WithDealPactTerms(new()
    {
        Regions = _dealGiveRegions.OrderBy(id => id).ToArray(),
        ReleaseRegions = _dealGiveRelease.ButtonPressed,
        Cash = (float)_dealGiveCash.Value,
        LiftEmbargo = _dealGiveEmbargo.ButtonPressed,
        NonAggression = _dealGivePact.ButtonPressed,
        EnclaveCorridor = _dealGiveCorridor?.ButtonPressed == true,
        TechnologyTransfer = _dealGiveTech?.ButtonPressed == true,
        BaseAccessLease = _dealGiveBase?.ButtonPressed == true,
        SovereignCredit = _dealGiveCredit?.ButtonPressed == true
    }, ours: true);

    private Ultimatum.Side DealAskSide() => WithDealPactTerms(new()
    {
        Regions = _dealAskRegions.OrderBy(id => id).ToArray(),
        ReleaseRegions = _dealAskRelease.ButtonPressed,
        Cash = (float)_dealAskCash.Value,
        LiftEmbargo = _dealAskEmbargo.ButtonPressed,
        NonAggression = _dealAskPact.ButtonPressed,
        EnclaveCorridor = _dealAskCorridor?.ButtonPressed == true,
        TechnologyTransfer = _dealAskTech?.ButtonPressed == true,
        BaseAccessLease = _dealAskBase?.ButtonPressed == true,
        SovereignCredit = _dealAskCredit?.ButtonPressed == true
    }, ours: false);

    private Ultimatum.Deal ComposedDeal() => new(DealGiveSide(), DealAskSide())
    {
        Trade = DealTradeDraft(),
        ChokepointTransit = _dealChokepointTransit?.ButtonPressed == true,
        CeasefireMediation = _dealCeasefireMediation?.ButtonPressed == true
    };

    /// <param name="trade">Terms to open the trade strip with (the country page's "Terms..." and
    /// "Revise"); null leaves the strip closed.</param>
    internal void OpenDealComposer(Nation target, TradeTerms trade = null)
    {
        if (_campaign?.Player is null || target is null || target.Id == _campaign.Player.Id) return;
        CloseDealComposer();
        CloseUltimatumComposer();
        CloseWarDeclaration();
        PlayStrategicCue("diplomacy_page");
        _dealReturnFocus = GetViewport().GuiGetFocusOwner();
        _dealTarget = target.Id;
        _dealComposer = FullLayer("DealComposer");
        _hudLayer.AddChild(_dealComposer);
        var shade = new ColorRect { Color = Ui.Colour("surface.overlay"), MouseFilter = MouseFilterEnum.Stop };
        shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _dealComposer.AddChild(shade);
        var panel = TexturedPanel(_dealComposer);
        panel.Name = "DealPanel";
        Ui.Place(panel, "modal.deal");
        var rows = PanelRows(panel, 20, 16, 12);
        var close = ActionButton("×", CloseDealComposer, 38, 32);
        close.Name = "CloseDealComposer"; close.TooltipText = Ui.Tip(Tr("Close"));
        var dealHead = ScreenHeader(rows, Loc.Format("Deal with {0}", target.DisplayName),
            "A voluntary exchange. Review what each side gives, then confirm once. A refusal transfers nothing.",
            false, HandbookButton("deals"), close);
        PrependToScreenHeader(dealHead, FlagBadge(target.Tag, 30, target.DisplayName));
        NavigateWorkspace(_dealComposer, () => BuildDealContents(target, trade, panel, rows));
    }

    private void BuildDealContents(Nation target, TradeTerms trade, PanelContainer panel, VBoxContainer rows)
    {

        // Scrollable middle document keeps the header and DealSettlementFooter permanently pinned on-screen
        // at both 1920x1080 and 1280x720 even when the Trade agreement strip and strategic clauses are open.
        var bodyScroll = new ScrollContainer { Name = "DealBodyScroll", SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, VerticalScrollMode = ScrollContainer.ScrollMode.Auto, ClipContents = true, FollowFocus = false };
        rows.AddChild(bodyScroll);
        var bodyPad = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill, ClipContents = true };
        bodyPad.AddThemeConstantOverride("margin_right", 10);
        bodyScroll.AddChild(bodyPad);
        var bodyStack = new VBoxContainer { Name = "DealBodyStack", SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill, ClipContents = true };
        bodyStack.AddThemeConstantOverride("separation", 10);
        bodyPad.AddChild(bodyStack);

        var body = new HBoxContainer { Name = "DealColumns", SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 290), ClipContents = true };
        body.AddThemeConstantOverride("separation", 16);
        bodyStack.AddChild(body);
        var player = _campaign.Player;
        var relation = CampaignDiplomacy.Peek(_campaign, player.Id, target.Id);

        BuildDealHalf(body, Tr("You give"), player, target, ours: true, relation,
            _dealGiveRegions, out _dealGiveCash, out _dealGivePact, out _dealGiveEmbargo, out _dealGiveRelease,
            out _dealGiveCorridor, out _dealGiveTech, out _dealGiveBase, out _dealGiveCredit);
        BuildDealHalf(body, Tr("You ask"), target, player, ours: false, relation,
            _dealAskRegions, out _dealAskCash, out _dealAskPact, out _dealAskEmbargo, out _dealAskRelease,
            out _dealAskCorridor, out _dealAskTech, out _dealAskBase, out _dealAskCredit);
        // Shared pair terms sit cleanly inside the scrollable middle stack under both columns,
        // so opening Trade agreement never crushes the table or pushes DealSettlementFooter off-screen.
        BuildDealSharedGuarantees(bodyStack, player, target);
        BuildDealTradeStrip(bodyStack, player, target, relation, trade);
        BuildSettlementReview(body);
        BuildSettlementFooter(rows);
        ReadableDecision(panel, "modal.deal");
        if (IsNewShellActive) { OnNewShellWorkspaceRaised(_dealComposer); FitNewShellWorkspaceLayer(_dealComposer); }
        RefreshDealComposer();
        Ui.FocusInputIfDesktop(_dealGiveCash.GetLineEdit());
    }

    private void BuildSettlementReview(HBoxContainer body)
    {
        var reviewFrame = new PanelContainer { Name = "DealReviewPanel", SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill, ClipContents = true };
        reviewFrame.AddThemeStyleboxOverride("panel", WarInsetStyle(12, 10)); body.AddChild(reviewFrame);
        var reviewScroll = new ScrollContainer { Name = "DealReviewScroll", CustomMinimumSize = new(0, 0),
            SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, ClipContents = true, FollowFocus = true };
        reviewFrame.AddChild(reviewScroll);
        var review = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        review.AddThemeConstantOverride("separation", 10); reviewScroll.AddChild(review);
        SectionRule(review, "REVIEW BEFORE SIGNING");
        // How far the table leans for them: right of the tick they sign, left they refuse.
        _dealMeter = new WarBar { Name = "DealMeter", CustomMinimumSize = new Vector2(0, 12),
            SizeFlagsHorizontal = SizeFlags.ExpandFill, Track = Ui.Colour("war.track"),
            MarkerColour = Ui.Colour("war.front_line"), CentreTick = true,
            TooltipText = Ui.Tip(Tr("Right of the middle they sign; left of it they refuse. The further, the clearer their answer.")) };
        review.AddChild(_dealMeter);
        // The two moves of haggling, done for the player: pay what closes the gap, or ask
        // for what the other side would still give.
        _dealBalance = ActionButton("", () =>
        {
            if (_dealBalanceCash > 0f) _dealGiveCash.Value = Math.Min(_dealGiveCash.MaxValue, _dealGiveCash.Value + _dealBalanceCash);
        }, 0, 32);
        _dealBalance.Name = "DealBalanceWithCash";
        _dealBalance.TooltipText = Ui.Tip(Tr("Adds to your payment exactly what they would still need to sign."));
        review.AddChild(_dealBalance);
        _dealAskMore = ActionButton("", () =>
        {
            if (_dealAskMoreCash > 0f) _dealAskCash.Value = Math.Min(_dealAskCash.MaxValue, _dealAskCash.Value + _dealAskMoreCash);
        }, 0, 32);
        _dealAskMore.Name = "DealAskMoreCash";
        _dealAskMore.TooltipText = Ui.Tip(Tr("Asks them for the most they would still pay and sign."));
        review.AddChild(_dealAskMore);
        _dealTreasuries = WrappedUltimatumText("", 13); _dealTreasuries.Name = "DealTreasuryAfter";
        review.AddChild(_dealTreasuries);
        review.AddChild(new HSeparator());
        _dealValuation = WrappedUltimatumText("", 13); _dealValuation.Name = "DealValuationBreakdown";
        _dealValuation.TooltipText = Ui.Tip(Tr("Diplomatic value is how the other government weighs the deal, in points: not money, and not a forecast of profit."));
        review.AddChild(_dealValuation);
        SectionRule(review, "TERRITORIAL PACKAGE");
        _dealTerritoryPreview = new DealTerritoryPreview(); review.AddChild(_dealTerritoryPreview);
        _dealMapHint = WrappedUltimatumText("", 12); review.AddChild(_dealMapHint);
        review.AddChild(new HSeparator());
        _dealTerms = WrappedUltimatumText("", 13);
        _dealTerms.Name = "DealTerms";
        review.AddChild(_dealTerms);
        _dealTruceLine = WrappedUltimatumText("", 13);
        review.AddChild(_dealTruceLine);
    }

    private void BuildSettlementFooter(VBoxContainer rows)
    {
        var footer = new PanelContainer
        {
            Name = "DealSettlementFooter",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkEnd,
            ClipContents = true
        };
        footer.AddThemeStyleboxOverride("panel", WarInsetStyle(10, 10));
        AtlasSurfaceSkin.Attach(footer, AtlasSurfaceSkin.Level.Inset, "war.card");
        rows.AddChild(footer);
        var foot = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        foot.AddThemeConstantOverride("separation", 6);
        footer.AddChild(foot);
        var figures = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        figures.AddThemeConstantOverride("separation", 16);
        foot.AddChild(figures);
        var weight = NumberCell("Their weight", "—");
        var pay = NumberCell("You pay", "—");
        var ask = NumberCell("They pay", "—");
        foreach (var cell in new[] { weight, pay, ask })
        { cell.SizeFlagsHorizontal = SizeFlags.ExpandFill; figures.AddChild(cell); }
        _dealWeightFigure = weight.GetNode<Label>("FigureValue");
        _dealPayFigure = pay.GetNode<Label>("FigureValue");
        _dealAskFigure = ask.GetNode<Label>("FigureValue");
        foreach (var fig in new[] { _dealWeightFigure, _dealPayFigure, _dealAskFigure })
            fig.AddThemeFontOverride("font", PresentationFonts.Tabular());
        _dealAssessment = WrappedUltimatumText("", 16);
        _dealAssessment.Name = "DealAssessment";
        foot.AddChild(_dealAssessment);
        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", 12);
        foot.AddChild(actions);
        _dealClose = ActionButton("Cancel", CloseDealComposer, 0, 36);
        _dealClose.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        actions.AddChild(_dealClose);
        _dealSend = ActionButton("Review deal", SendComposedDeal, 0, 36, true);
        _dealSend.Name = "SendComposedDeal";
        _dealSend.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        actions.AddChild(_dealSend);
    }

    private static Label DealRefusal(string text)
    {
        var why = WrappedUltimatumText(text, 12);
        why.LabelSettings.FontColor = Ui.Colour("state.warning");
        return why;
    }

    private void BuildDealSharedGuarantees(VBoxContainer parent, Nation player, Nation target)
    {
        var frame = new PanelContainer { Name = "DealStrategicPanel", SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkBegin, ClipContents = true };
        frame.AddThemeStyleboxOverride("panel", WarInsetStyle(12, 8));
        parent.AddChild(frame);
        var box = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkBegin, ClipContents = true };
        box.AddThemeConstantOverride("separation", 6);
        frame.AddChild(box);
        box.AddChild(Title(Loc.Get("deal.section.shared_guarantees"), 13, Ui.Colour("text.accent")));
        // 2-column HBoxContainer (never HFlowContainer) so wrapping CheckBoxes get half the modal width instead of 0px.
        var row = new HBoxContainer { Name = "DealSharedGuaranteesRow", SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkBegin, ClipContents = true };
        row.AddThemeConstantOverride("separation", 16);
        box.AddChild(row);
        CheckBox MakeSharedGuarantee(string name, string clauseId, string labelKey, string tipKey)
        {
            var refusal = Ultimatum.ClauseRefusal(_campaign, player, target, clauseId);
            var cb = new CheckBox
            {
                Name = name, Text = Loc.Get(labelKey), Disabled = refusal.Length > 0, ClipText = false,
                AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill,
                SizeFlagsVertical = SizeFlags.ShrinkCenter, CustomMinimumSize = new Vector2(180, 32),
                TooltipText = Ui.Tip(refusal.Length > 0 ? refusal : Loc.Get(tipKey))
            };
            cb.Toggled += _ => RefreshDealComposer();
            row.AddChild(cb);
            return cb;
        }
        _dealChokepointTransit = MakeSharedGuarantee("DealChokepointTransit", "chokepoint_transit", "deal.clause.chokepoint_transit", "deal.tip.chokepoint_transit");
        _dealCeasefireMediation = MakeSharedGuarantee("DealCeasefireMediation", "ceasefire_mediation", "deal.clause.ceasefire_mediation", "deal.tip.ceasefire_mediation");
    }

    /// <summary>One half of the table: a cheque, the promises that side can honestly make,
    /// and the land it could actually part with. Which promises are greyed out is the
    /// relation's own state - a pact that exists buys nothing, and an embargo one side
    /// never imposed cannot be lifted by it.</summary>
    private void BuildDealHalf(HBoxContainer body, string caption, Nation owner, Nation partner, bool ours,
        DiplomaticRelation relation, HashSet<int> chosen,
        out SpinBox cash, out CheckBox pact, out CheckBox embargo, out CheckBox release,
        out CheckBox corridor, out CheckBox tech, out CheckBox baseLease, out CheckBox credit)
    {
        var frame = new PanelContainer { Name = ours ? "DealGivePanel" : "DealAskPanel",
            SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill, ClipContents = true };
        frame.AddThemeStyleboxOverride("panel", WarInsetStyle(12, 10)); body.AddChild(frame);
        // The whole half scrolls when the screen is short, and the region list below keeps a
        // real height of its own: it used to get whatever the treaties left over, which on a
        // 1080p screen was one row - one region visible at a time out of thirty-five.
        var halfScroll = new ScrollContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, ClipContents = true, FollowFocus = false };
        frame.AddChild(halfScroll);
        var half = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        half.AddThemeConstantOverride("separation", 7); halfScroll.AddChild(half);
        half.AddChild(Title(caption, 17, Ui.Colour("text.accent")));
        var party = new HBoxContainer(); party.AddThemeConstantOverride("separation", 9); half.AddChild(party);
        party.AddChild(FlagBadge(owner.Tag, 24, owner.DisplayName));
        var country = Title(owner.DisplayName, 15, Ui.Colour("text.body"));
        country.SizeFlagsHorizontal = SizeFlags.ExpandFill; country.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        party.AddChild(country);
        half.AddChild(new HSeparator());
        half.AddChild(WrappedUltimatumText("One-time payment · billions of dollars", 13));
        cash = new SpinBox { Name = ours ? "DealGiveCash" : "DealAskCash", MinValue = 0, Step = .01,
            MaxValue = Math.Max(0, owner.Treasury) * (ours ? 1f : Math.Clamp(_campaign.Defines.DealMaxTreasuryShare, 0f, 1f)),
            TooltipText = Ui.Tip(Tr("0.01 means $10 million. Payments use existing treasury, not new debt. Cash moves only after agreement.")),
            CustomMinimumSize = new(0, 36) };
        half.AddChild(cash);
        half.AddChild(Title(Loc.Format("Maximum: {0}", Fmt.Money((float)cash.MaxValue)), 12, Ui.Colour("text.muted")));
        half.AddChild(Title("TREATIES", 13, Ui.Colour("text.accent")));
        pact = new CheckBox { Name = ours ? "DealGivePact" : "DealAskPact", Text = Tr("Non-aggression pact"),
            Disabled = relation?.NonAggressionPact == true,
            AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill,
            TooltipText = Ui.Tip(Tr("This is a mutual pact. Select it on one side only; an existing treaty cannot be sold again.")) };
        half.AddChild(pact);
        if (pact.Disabled) half.AddChild(DealRefusal("This is a mutual pact. Select it on one side only; an existing treaty cannot be sold again."));
        embargo = new CheckBox
        {
            Name = ours ? "DealGiveEmbargo" : "DealAskEmbargo",
            Text = Tr(ours ? "Lift our embargo" : "Lift their embargo"),
            // Our half lifts an embargo we imposed; their half asks them to lift theirs.
            Disabled = relation?.EmbargoBy(owner.Id) != true,
            AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill,
            TooltipText = Ui.Tip(Tr("Only the country that imposed this embargo can lift it. Disabled means it has no embargo to remove."))
        };
        half.AddChild(embargo);
        if (embargo.Disabled) half.AddChild(DealRefusal("Only the country that imposed this embargo can lift it. Disabled means it has no embargo to remove."));

        // ---- Wave 5F Strategic Clauses (DIP-01 + CONS-03)
        half.AddChild(new HSeparator());
        half.AddChild(Title(Loc.Get("deal.section.strategic_clauses"), 13, Ui.Colour("text.accent")));
        CheckBox AddStrategicClause(string suffix, string clauseId, string label, string tip)
        {
            var refusal = Ultimatum.ClauseRefusal(_campaign, owner, partner, clauseId);
            var cb = new CheckBox
            {
                Name = (ours ? "DealGive" : "DealAsk") + suffix,
                Text = label,
                Disabled = refusal.Length > 0,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                TooltipText = Ui.Tip(refusal.Length > 0 ? refusal : tip)
            };
            half.AddChild(cb);
            if (cb.Disabled) half.AddChild(DealRefusal(refusal));
            cb.Toggled += _ => RefreshDealComposer();
            return cb;
        }
        var pockets = BorderDiplomacy.CountIsolatedPockets(_campaign, partner, owner);
        var corridorLabel = pockets > 0
            ? Loc.Format("deal.clause.enclave_corridor_pockets_fmt", pockets)
            : Loc.Get("deal.clause.enclave_corridor");
        corridor = AddStrategicClause("Corridor", "enclave_corridor", corridorLabel, Loc.Get("deal.tip.enclave_corridor"));
        tech = AddStrategicClause("Tech", "tech_transfer", Loc.Get("deal.clause.tech_transfer"), Loc.Get("deal.tip.tech_transfer"));
        baseLease = AddStrategicClause("Base", "base_access", Loc.Get("deal.clause.base_access"), Loc.Get("deal.tip.base_access"));
        var creditAmt = Ultimatum.SovereignCreditAmount(owner, partner);
        var creditLabel = CreditCaption(creditAmt);
        credit = AddStrategicClause("Credit", "sovereign_credit", creditLabel, Loc.Get("deal.tip.sovereign_credit"));
        var halfKey = ours ? "give" : "ask";
        KeepDealPactBox(ours, "guarantee", AddStrategicClause("Guarantee", "guarantee",
            Loc.Get($"deal.{halfKey}.guarantee"), Loc.Get("deal.tip.guarantee")));
        KeepDealPactBox(ours, "renounce_claims", AddStrategicClause("RenounceClaims", "renounce_claims",
            Loc.Get($"deal.{halfKey}.renounce_claims"), Loc.Get("deal.tip.renounce_claims")));
        BuildDealSubjectTerms(half, owner, partner, ours);

        half.AddChild(new HSeparator());
        half.AddChild(Title("REGIONS TO TRANSFER", 13, Ui.Colour("text.accent")));
        release = new CheckBox { Name = ours ? "DealGiveRelease" : "DealAskRelease", Text = Tr("Establish an independent country"),
            Disabled = !_campaign.FeatureEnabled("secession"),
            AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill,
            TooltipText = Ui.Tip(Tr("Release selected whole, connected regions instead of transferring them to the partner. The new country receives its population share of treasury and debt. Its identity follows local peoples and the largest region. Voluntary release renounces the parent's homeland title to these original regions. One settlement per deal; the parent must retain land.")) };
        half.AddChild(release);
        if (release.Disabled) half.AddChild(DealRefusal("Secession is turned off for this campaign."));
        var search = new LineEdit { Name = ours ? "DealGiveRegionSearch" : "DealAskRegionSearch",
            PlaceholderText = Tr("Search regions…"), ClearButtonEnabled = true,
            TooltipText = Ui.Tip(Tr("Filter by the displayed region name. Filtering does not remove your selected terms.")) };
        half.AddChild(search);
        var regionCount = Title("", 11, Ui.Colour("text.muted"));
        regionCount.Name = ours ? "DealGiveRegionCount" : "DealAskRegionCount";
        half.AddChild(regionCount);
        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, Ui.Metric("deal.region_list_height", 170f)),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, ClipContents = true, FollowFocus = true };
        half.AddChild(scroll);
        var regionRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        regionRows.AddThemeConstantOverride("separation", 4);
        scroll.AddChild(regionRows);
        foreach (var state in _campaign.States.Where(s => s.NationMapIndex == owner.MapIndex).OrderBy(s => s.Name))
        {
            var id = state.MapIndex;
            var capital = id == owner.CapitalStateMapIndex;
            var choice = new CheckBox { Name = $"{(ours ? "DealGiveRegion_" : "DealAskRegion_")}{id}",
                Text = state.DisplayName + "  ·  " + Fmt.People(state.Population) + (capital ? "  ·  " + Tr("capital") : ""),
                Disabled = capital,
                TooltipText = (capital ? Tr("A capital is not for sale.") + "\n" : "") +
                    state.DisplayName + " · " + Fmt.People(state.Population) + "\n" +
                    Loc.Format("Worth to {0}: {1} points", owner.DisplayName, Ultimatum.RegionWorth(_campaign, owner, state, receiving: false).ToString("0")) + "\n" +
                    Loc.Format("Largest people: {0}", Loc.Get(DemographyCatalog.CultureKey(EconomySystem.Cultures(state).FirstOrDefault().Culture ?? "Unknown"))) + "\n" +
                    Tr("Only fully owned and controlled regions may be exchanged. Each country must retain actual territory."),
                AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            choice.Toggled += selected =>
            {
                if (selected) chosen.Add(id); else chosen.Remove(id);
                RefreshDealComposer();
            };
            regionRows.AddChild(choice);
        }
        var empty = WrappedUltimatumText("No matching regions. Clear the search; monetary and treaty terms remain available.", 13);
        empty.Name = ours ? "DealGiveEmpty" : "DealAskEmpty";
        empty.Visible = regionRows.GetChildCount() == 0; regionRows.AddChild(empty);
        void ShowRegionCount(string text)
        {
            var shown = 0;
            var selectable = 0;
            foreach (var choice in regionRows.GetChildren().OfType<CheckBox>())
            {
                var match = choice.Text.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase);
                choice.Visible = match;
                if (!match) continue;
                shown++;
                if (!choice.Disabled) selectable++;
            }
            empty.Visible = shown == 0;
            regionCount.Text = Loc.Format("{0} regions · {1} selectable", shown, selectable);
        }
        search.TextChanged += text => ShowRegionCount(text);
        ShowRegionCount("");
        cash.ValueChanged += _ => RefreshDealComposer();
        pact.Toggled += _ => RefreshDealComposer();
        embargo.Toggled += _ => RefreshDealComposer();
        release.Toggled += _ => RefreshDealComposer();
    }

    private void RefreshDealComposer()
    {
        if (_dealCompleted || _dealInboxVisible || !IsInstanceValid(_dealComposer)) return;
        _reviewedOffer = null;
        if (_campaign.AccessGate.IsHeldByCurrentThread) AssessDealDraft();
        else NavigateWorkspace(_dealComposer, AssessDealDraft);
    }

    private void AssessDealDraft()
    {
        var player = _campaign.Player;
        var target = _campaign.NationById(_dealTarget);
        var deal = ComposedDeal();
        var assessment = Ultimatum.AssessNegotiatedDeal(_campaign, player, target, deal);
        UpdateSettlementFigures(player, target, deal, assessment);
        AdjustSettlementOffer(player, target, deal, assessment);
        ShowDealAssessment(target, assessment);
        ExplainDealTerms(player, target, deal, assessment.Valid);
        ShowDealValuation(player, target, deal, assessment);
        _dealTerritoryPreview.Refresh(_campaign, deal.From.Regions, deal.To.Regions, deal.From.ReleaseRegions, deal.To.ReleaseRegions);
        RefreshDealTradeStrip(player, target);
        // A trade agreement alone buys no truce (Ultimatum.ResolveDeal); everything else does.
        _dealTruceLine.Text = Ultimatum.IsTradeOnly(deal)
            ? Tr("Signed: a trade agreement alone brings no period of protected peace.")
            : Loc.Format("Signed: {0} days of protected peace on both sides of the table.",
                Math.Clamp(_campaign.Defines.DealSettlementTruceDays, 0, 3650));
        _dealMapHint.Text = Tr(_dealGiveRegions.Count + _dealAskRegions.Count == 0
            ? "Select regions to see their actual location before signing."
            : "Gold: you give. Green: you ask. Hatching: independence, not annexation. Preview only; no borders change until agreement.");
    }

    private void UpdateSettlementFigures(Nation player, Nation target, Ultimatum.Deal deal, Ultimatum.DealAssessment assessment)
    {
        if (_dealWeightFigure is null) return;
        var valid = assessment.Valid;
        var forecast = valid && target?.IsHuman != true;
        var net = assessment.ToValuation.Total - assessment.GrudgePenalty;
        var quote = valid ? Ultimatum.QuoteSettlement(_campaign, player, target, deal) : default;
        var ourCredit = quote.From.CreditSent;
        var theirCredit = quote.To.CreditSent;
        _dealGiveCredit.Text = CreditCaption(deal.From.SovereignCredit && valid ? ourCredit : Ultimatum.SovereignCreditAmount(player, target));
        _dealAskCredit.Text = CreditCaption(deal.To.SovereignCredit && valid ? theirCredit : Ultimatum.SovereignCreditAmount(target, player));
        _dealWeightFigure.Text = forecast ? net.ToString("+0.0;-0.0;0.0") : "—";
        _dealPayFigure.Text = Fmt.Money(deal.From.Cash + ourCredit);
        _dealAskFigure.Text = Fmt.Money(deal.To.Cash + theirCredit);
        _dealMeter.Visible = forecast;
        if (forecast) _dealMeter.Lean(Mathf.Clamp(net / 40f, -1f, 1f), Ui.Colour("state.positive"), Ui.Colour("state.negative"));
    }

    private void AdjustSettlementOffer(Nation player, Nation target, Ultimatum.Deal deal, Ultimatum.DealAssessment assessment)
    {
        var predict = assessment.Valid && target?.IsHuman != true;
        var balance = predict && !assessment.Acceptable;
        var surplus = predict && assessment.Acceptable;
        _dealBalanceCash = balance ? Ultimatum.CashToBalance(_campaign, player, target, deal) : 0f;
        _dealBalance.Visible = balance;
        _dealBalance.Disabled = _dealBalanceCash <= 0f;
        _dealBalance.Text = _dealBalanceCash > 0f
            ? Loc.Format("Pay what they still need: {0}", Fmt.Money(_dealBalanceCash))
            : Tr("Our treasury cannot close this gap");
        _dealAskMoreCash = surplus ? Ultimatum.CashToAskMore(_campaign, player, target, deal) : 0f;
        _dealAskMore.Visible = surplus && _dealAskMoreCash >= 0.01f;
        _dealAskMore.Text = Loc.Format("They would still pay {0} more - ask for it", Fmt.Money(_dealAskMoreCash));
    }

    private void ShowDealAssessment(Nation target, Ultimatum.DealAssessment assessment)
    {
        _dealSend.Disabled = !assessment.Valid;
        _dealSend.Text = Tr("Review deal");
        _dealSend.TooltipText = assessment.Valid ? "" : Tr(assessment.Reason);
        var (label, colour) = (assessment.Valid, target?.IsHuman, assessment.Acceptable) switch
        {
            (false, _, _) => (assessment.Reason, "state.warning"),
            (_, true, _) => ("The other player decides; no automatic signature.", "text.body"),
            (_, _, true) => ("They are expected to agree", "state.positive"),
            _ => ("They are expected to refuse", "state.warning")
        };
        _dealAssessment.Text = Tr(label);
        _dealAssessment.LabelSettings.FontColor = Ui.Colour(colour);
    }

    private void ExplainDealTerms(Nation player, Nation target, Ultimatum.Deal deal, bool valid)
    {
        _dealTerms.Text = valid ? Ultimatum.DealSummary(_campaign, player, target, deal)
            : Tr("No offer has been sent. Change the package to resolve this restriction.");
        if (valid && (deal.From.ReleaseRegions || deal.To.ReleaseRegions))
        {
            var owner = deal.From.ReleaseRegions ? player : target;
            var side = deal.From.ReleaseRegions ? deal.From : deal.To;
            var share = Dismantlement.Share(_campaign, owner, side.Regions);
            _dealTerms.Text += "\n\n" + Loc.Format("Independent settlement: {0}% of the parent's population and debt. These regions do not become yours.", (share * 100).ToString("0.0"));
        }
    }

    private void ShowDealValuation(Nation player, Nation target, Ultimatum.Deal deal, Ultimatum.DealAssessment assessment)
    {
        _dealTreasuries.Text = Loc.Format("Treasury after signing\nYou: {0}\nPartner: {1}",
            Fmt.Money(assessment.FromTreasuryAfter), Fmt.Money(assessment.ToTreasuryAfter));
        string Points(float value) => value.ToString("+0.0;-0.0;0.0");
        var clauseLines = target?.IsHuman == true ? "" : DealTally.FormatClauseWeights(Ultimatum.ExplainClauseWeights(_campaign, target, player, deal));
        _dealValuation.Text = target?.IsHuman == true
            ? Tr("A player chooses whether to agree. No score predicts their signature. Sending places these exact terms in their inbox; cash and borders stay unchanged until acceptance.")
            : Loc.Format("How they weigh it, in points\nThe money: {0}\nThe land: {1}\nThe treaties: {2}\nBorder cohesion: {6}\nOld grievances: {3}\nIn all: {4} - they sign at 0 or more\n\nHow we weigh it: {5}",
            Points(assessment.ToValuation.Cash), Points(assessment.ToValuation.Land), Points(assessment.ToValuation.Treaties),
            Points(-assessment.GrudgePenalty), Points(assessment.ToValue), Points(assessment.FromValue), Points(assessment.ToValuation.Borders)) +
            (clauseLines.Length > 0 ? "\n\n" + Loc.Get("deal.review.clause_weights") + "\n" + clauseLines : "");
    }

    private static string CreditCaption(float amount) => amount >= .05f
        ? Loc.Format("deal.clause.sovereign_credit_fmt", Fmt.Money(amount))
        : Loc.Get("deal.clause.sovereign_credit");

    private void ReviewComposedDeal()
    {
        if (_dealCompleted || _dealInboxVisible) return;
        // The confirmation page and its quote must see the same read window.
        AssessDealDraft();
        if (_dealSend.Disabled) return;
        var target = _campaign.NationById(_dealTarget);
        var terms = Ultimatum.ReviewDeal(_campaign, _campaign.Player, target, ComposedDeal());
        if (!terms.Valid) return;
        _reviewedOffer = new(terms, _dealCounterParentId, (ulong)Engine.GetFramesDrawn());
        _dealSend.Text = Tr("CONFIRM AND SEND");
    }

    private void SendComposedDeal()
    {
        if (_dealCompleted) return;
        if (_reviewedOffer is not { } review)
        {
            NavigateWorkspace(_dealComposer, ReviewComposedDeal);
            return;
        }

        if (review.FirstFrame == (ulong)Engine.GetFramesDrawn()) return;
        _reviewedOffer = null;
        var deal = ComposedDeal();
        var command = ReviewedProposal(review, deal);
        // Recheck the parties, deliverables and ability to pay in the same
        // write as submission. No retry ever replays a player's signature.
        if (review.ParentId != _dealCounterParentId || _dealTarget != command.ToId ||
            !CommitImmediateCampaignWrite(c => SubmitReviewedDeal(c, review, deal, command), refreshHud: false))
        {
            NavigateWorkspace(_dealComposer, () =>
            {
                RefreshDealComposer();
                _dealAssessment.Text = Tr("The world changed since your review. Review the current terms again before signing.");
            });
            return;
        }
        ShowDealOutcome(command);
    }

    private static bool SubmitReviewedDeal(Campaign world, ReviewedOffer review, Ultimatum.Deal deal, ProposeDealCommand command)
    {
        if (world.ObserverMode || world.Player?.Id != command.IssuerId) return false;
        world.FinishStep();
        var target = world.NationById(command.ToId);
        if (review.Terms != Ultimatum.ReviewDeal(world, world.Player, target, deal)) return false;
        world.Commands.Enqueue(command);
        world.Commands.ApplyAll(world);
        return true;
    }

    private static ProposeDealCommand ReviewedProposal(ReviewedOffer review, Ultimatum.Deal deal)
    {
        return new ProposeDealCommand
        {
            IssuerId = review.Terms.From.Id, ToId = review.Terms.To.Id, ParentOfferId = review.ParentId,
            FromRegions = deal.From.Regions, FromCash = deal.From.Cash,
            FromReleaseRegions = deal.From.ReleaseRegions,
            FromLiftEmbargo = deal.From.LiftEmbargo, FromNonAggression = deal.From.NonAggression,
            FromEnclaveCorridor = deal.From.EnclaveCorridor, FromTechnologyTransfer = deal.From.TechnologyTransfer,
            FromBaseAccessLease = deal.From.BaseAccessLease, FromSovereignCredit = deal.From.SovereignCredit,
            ToRegions = deal.To.Regions, ToCash = deal.To.Cash,
            ToReleaseRegions = deal.To.ReleaseRegions,
            ToLiftEmbargo = deal.To.LiftEmbargo, ToNonAggression = deal.To.NonAggression,
            ToEnclaveCorridor = deal.To.EnclaveCorridor, ToTechnologyTransfer = deal.To.TechnologyTransfer,
            ToBaseAccessLease = deal.To.BaseAccessLease, ToSovereignCredit = deal.To.SovereignCredit,
            FromSubjectTransfer = deal.From.SubjectTransfer, FromSubjectTransferId = deal.From.SubjectTransferId,
            FromSubjectRelease = deal.From.SubjectRelease, FromSubjectReleaseId = deal.From.SubjectReleaseId,
            FromBecomeSubject = deal.From.BecomeSubject, FromSubjectKind = deal.From.SubjectKind ?? "",
            FromGuaranteeIndependence = deal.From.GuaranteeIndependence, FromRenounceClaims = deal.From.RenounceClaims,
            ToSubjectTransfer = deal.To.SubjectTransfer, ToSubjectTransferId = deal.To.SubjectTransferId,
            ToSubjectRelease = deal.To.SubjectRelease, ToSubjectReleaseId = deal.To.SubjectReleaseId,
            ToBecomeSubject = deal.To.BecomeSubject, ToSubjectKind = deal.To.SubjectKind ?? "",
            ToGuaranteeIndependence = deal.To.GuaranteeIndependence, ToRenounceClaims = deal.To.RenounceClaims,
            Trade = TradeTerms.Copy(deal.Trade),
            ChokepointTransit = deal.ChokepointTransit,
            CeasefireMediation = deal.CeasefireMediation
        };
    }

    private void ShowDealOutcome(ProposeDealCommand command)
    {
        if (command.Outcome.Accepted) PlayStrategicCue("deal_concluded");
        else if (command.Outcome.PendingOfferId > 0 || IsNetworkClient) PlayStrategicCue("deal_sent");
        ForceDiplomacyRefresh();
        RefreshCountryViews("Diplomacy");
        Refresh();
        if (IsNetworkClient)
        {
            _dealCompleted = true;
            _dealSend.Disabled = true;
            _dealAssessment.Text = Tr("Offer sent to the host. Awaiting confirmation.");
            return;
        }
        if (command.Outcome.Accepted || command.Outcome.PendingOfferId > 0)
        {
            _dealCompleted = true;
            _dealGiveCash.Editable = _dealAskCash.Editable = false;
            foreach (var choice in _dealComposer.FindChildren("*", "CheckBox", true, false).OfType<CheckBox>())
                choice.Disabled = true;
            _dealSend.Disabled = true;
            _dealSend.Text = Tr("Deal delivered");
            _dealClose.Text = Tr("Close");
            _dealAssessment.Text = Tr(command.Outcome.Accepted ? "The bargain is signed" : "Offer delivered; awaiting a reply.");
            _dealAssessment.LabelSettings.FontColor = Ui.Colour("state.positive");
            _dealTerms.Text = command.Outcome.Note;
            return;
        }
        // Refused: the table stays open. The composer resets so the improved offer is a
        // new package, not a silent repeat of the one they just declined.
        _dealSend.Text = Tr("Review deal");
        _dealClose.Text = Tr("Close");
        _dealSend.Disabled = false;
        _dealAssessment.Text = Tr(command.Outcome.Note);
        _dealAssessment.LabelSettings.FontColor = Ui.Colour("state.warning");
        _dealTerms.Text = Tr("The table is still open - change the terms and send it again.");
    }
}
