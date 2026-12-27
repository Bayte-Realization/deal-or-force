using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The diplomacy screen: one country at a time, the whole of what that relationship is.
///
/// Diplomacy used to be a side dossier: a flag, six figures, two buttons and a line about
/// the non-aggression pact, rebuilt by a method that also had to keep the map, the armies
/// and the region panel in step. Nothing in it was wrong - and nothing in it could be
/// read. The opinion was a number with its reasons hidden under the cursor, there was no
/// way to see the country against your own, the actions were five buttons in a column with
/// no order to them, and finding the country you wanted meant clicking your way around the
/// globe one neighbour at a time.
///
/// This is the shape EU5 and Hearts of Iron have taught players to expect:
///
///   - a LIST, searchable and filterable, so the country you want is found by its name
///     rather than by geography;
///   - a PAGE for the country: what it is, how it stands against yours, what its opinion
///     is made of, what it has signed, what it answers to, what its trade is worth to you;
///   - ACTIONS by category - influence, agreements, hostile - each saying what it costs
///     and, where the answer is knowable, what the answer would be before you ask.
///
/// The side dossier a map click opens stays: a click on the map asks "what is this", and
/// this screen is for "who do I deal with and how".
/// </summary>
public partial class DealOrForceGame
{
    private Control _diplomacyLayer = null!;
    private Button _diplomacyMyCountry = null!;
    private Label _diplomacySummary = null!;
    private PanelContainer _diplomacyEraBadge = null!;
    private Label _diplomacyEraLabel = null!;
    private LineEdit _diplomacySearch = null!;
    private VBoxContainer _diplomacyListRows = null!;
    private Control _diplomacyDetailRows = null!;
    private VBoxContainer _diplomacyDetailBody = null!;
    private VBoxContainer _diplomacyPactRows = null!;
    private VBoxContainer _diplomacyActionRows = null!;
    private Control _diplomacyActionColumn = null!;
    private Label _diplomacyFeedback = null!;
    private Button _diplomacyImproveButton = null!;
    private Button _diplomacyDenounceButton = null!;
    private Button _diplomacyAllianceButton = null!;
    private Button _diplomacyGuaranteeButton = null!;
    private Button _diplomacyGuaranteeRequestButton = null!;
    private Button _diplomacyWarButton = null!;
    private Button _diplomacyUltimatumButton = null!;
    private Button _diplomacyPartitionButton = null!;
    private int _diplomacyPendingPartitionTarget = -1;
    private Button _diplomacyDealButton = null!;
    private Button _diplomacyPeaceButton = null!;
    private Button _diplomacyTradeButton = null!;
    private Button _diplomacyPactButton = null!;
    private Button _diplomacyAidButton = null!;
    private Button _diplomacyEmbargoButton = null!;
    private VBoxContainer _diplomacySubmissionActions = null!;
    private readonly Dictionary<SubmissionRoute, Button> _diplomacySubmissionButtons = new();
    private VBoxContainer _diplomacySubjectActions = null!;
    private Button _diplomacyReleaseButton = null!;
    private Button _diplomacyIntegrateButton = null!;
    private int _diplomacySelectedId = -1;
    private int _diplomacyMarkedId = -1;
    private int _diplomacyPendingWarTarget = -1;
    private int _diplomacyListBuiltDay = int.MinValue;
    private string _diplomacyListSignature = "";
    private int _diplomacyListRevision;
    private bool _diplomacyRelayoutQueued;
    private bool _diplomacySettledOnce;
    private int _diplomacyFitBatchDepth;
    private bool _diplomacyFitDirty;
    private bool _diplomacyFitDirtyFull;

    private enum DiplomacyMobilePane { List, Dossier, Actions }
    private DiplomacyMobilePane _diplomacyMobilePane = DiplomacyMobilePane.List;
    private Control _diplomacyPageColumn = null!;
    private HBoxContainer _diplomacyMobilePaneBar = null!;
    private readonly Dictionary<DiplomacyMobilePane, Button> _diplomacyMobilePaneButtons = new();
    private bool _diplomacyActionsAvailable = true;
    private DiplomacyMobilePane? _styledDiplomacyPane;
    private Label _diplomacyActionTarget;
    private long _diplomacyIdentityMapRevision = -1;
    private static bool CompactDiplomacy => InterfaceScale.CompactCanvas ||
        DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true;
    // The loading cover exercises every column once. In play a phone shows just
    // one column, and the country chosen in the picker can differ from the preview.
    private bool SingleDiplomacyPane => !_isLoading && Platform.PlatformProfile.Current?.IsTouchPrimary == true;
    private string _diplomacyActionsKey = "";
    private string _diplomacyMobileBarLanguage = "";

    private Campaign _diplomacyIdentityCacheCampaign;
    private int _diplomacyIdentityCacheDay = int.MinValue;
    private string _diplomacyIdentityCacheLang = "";
    private readonly Dictionary<(int NationId, string Culture, string Religion), string> _diplomacyIdentityBriefCache = new();

    private StyleBoxFlat _diplomacyChipNormalStyle, _diplomacyChipHoverStyle, _diplomacyChipPressedStyle, _diplomacyChipFocusStyle;
    private Color _diplomacyChipNormalBg, _diplomacyChipHoverBg;

    private DiplomacyFilter _diplomacyFilter = DiplomacyFilter.All;
    private readonly Dictionary<DiplomacyFilter, Button> _diplomacyFilterButtons = new();
    private readonly List<DiplomacyRow> _diplomacyRows = new();
    private ScrollContainer _countryScroll = null!;
    private Control _countryHead = null!, _countryTail = null!;
    private Nation[] _countries = Array.Empty<Nation>();
    private readonly Dictionary<int, float> _countryHeights = new();
    private int _countryFirst, _countryCount;
    private bool _countryLayoutPending;
    private string _countryScope = "";

    private void BuildDiplomacyScreen()
    {
        _diplomacyLayer = FullLayer("Diplomacy");
        _diplomacyLayer.Visible = false;
        _hudLayer.AddChild(_diplomacyLayer);
        _diplomacyLayer.VisibilityChanged += () =>
        {
            if (!_diplomacyLayer.Visible) CancelWorkspaceNavigation(_diplomacyLayer);
        };

        var shade = new ColorRect
        {
            Color = Ui.Colour("surface.overlay"),
            MouseFilter = MouseFilterEnum.Stop
        };
        shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _diplomacyLayer.AddChild(shade);

        var panel = TexturedPanel(_diplomacyLayer);
        ChromePlateArt.AttachSurfaceTexture(panel, "laid_paper");
        panel.Name = "DiplomacyWorkspacePanel";
        Ui.Place(panel, "modal.diplomacy");

        var touch = IsTouchPrimaryUi;
        var rows = touch ? PanelRows(panel, 12, 8, 4) : PanelRows(panel, 22, 16, 9);

        var ownCountry = ActionButton("My country", () =>
        {
            if (_campaign?.Player is { } player) SelectDiplomacyNation(player);
        }, 0, 32,
            iconPath: "res://game/gfx/interface/icons/icon_diplomacy.png");
        ownCountry.Name = "DiplomacyMyCountry";
        _diplomacyMyCountry = ownCountry;
        ownCountry.TooltipText = Ui.Tip(Tr("Open your own country's diplomacy dossier."));
        _diplomacyInboxButton = ActionButton(touch ? "diplomacy.phone.inbox" : "Diplomatic inbox", OpenDealInbox, 0, 32);
        _diplomacyInboxButton.Name = "DiplomacyInbox";
        _diplomacyInboxButton.Disabled = ObserverUiRules.IsObserving(_campaign, _observerMode) || _campaign?.Player is null;
        var organizations = ActionButton("Organizations", () => { CloseDiplomacyScreen(); _conflictTab = 4; OpenScreen("Conflicts"); }, 0, 32,
            iconPath: "res://game/gfx/interface/icons/icon_diplomacy.png");
        var toConflicts = ActionButton("Conflicts", () => { CloseDiplomacyScreen(); OpenConflictsScreen(); }, 0, 32,
            iconPath: "res://game/gfx/interface/icons/icon_unrest.png");
        var toWars = ActionButton("Wars", () => { CloseDiplomacyScreen(); OpenWarLedger(); }, 0, 32,
            iconPath: "res://game/gfx/interface/icons/icon_wars.png");
        var subjects = ActionButton("Subjects", () => OpenSubjectsModal(), 0, 32);
        var release = ActionButton("Release country", () => OpenReleaseCountryModal(), 0, 32);
        var handbook = HandbookButton("diplomacy");
        var close = ActionButton("×", CloseDiplomacyScreen, 38, 32);
        close.TooltipText = Ui.Tip(Tr("Close"));

        // The head of the page, from the shared vocabulary: a display title, what the screen is
        // for, and the shortcuts on the right, over one rule.
        var header = ScreenHeader(rows, "Diplomacy",
            "Who deals with whom, on what terms, and what can be done about it today.",
            right: new Control[] { handbook, close });
        var shortcuts = new HFlowContainer { Name = "DiplomacyShortcuts" };
        shortcuts.AddThemeConstantOverride("h_separation", touch ? 4 : 6);
        shortcuts.AddThemeConstantOverride("v_separation", 6);
        rows.AddChild(shortcuts);
        foreach (var shortcut in new[] { ownCountry, _diplomacyInboxButton, toConflicts, toWars, organizations, subjects, release })
        {
            if (touch)
            {
                // Seven fully written buttons fit beside the header at phone width
                // when the decorative pictures don't reserve a second line.
                shortcut.Icon = null;
                shortcut.CustomMinimumSize = new Vector2(0, 44);
                FitDiplomacyButtonPlate(shortcut);
            }
            shortcuts.AddChild(shortcut);
        }
        // On a short canvas the shortcuts stand in the head's line, beside the title.
        DockInScreenHeader(header, shortcuts);

        BoxContainer summaryRow = touch ? new VBoxContainer() : new HBoxContainer();
        summaryRow.Name = "DiplomacySummaryRow";
        summaryRow.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        summaryRow.AddThemeConstantOverride("separation", touch ? 0 : 10);
        if (touch) summaryRow.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        rows.AddChild(summaryRow);

        _diplomacySummary = Title("", (int)Ui.Metric("ui.font.body", 12), Ui.Colour("text.body_soft"));
        _diplomacySummary.CustomMinimumSize = new Vector2(0, 22);
        _diplomacySummary.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        summaryRow.AddChild(_diplomacySummary);

        _diplomacyEraBadge = new PanelContainer
        {
            Name = "DiplomacyGlobalEraBadge",
            MouseFilter = MouseFilterEnum.Pass,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            ClipContents = true
        };
        var eraStyle = new StyleBoxFlat
        {
            BgColor = Ui.Colour("surface.inset"),
            BorderColor = Ui.Colour("surface.line"),
            ContentMarginLeft = 9,
            ContentMarginRight = 9,
            ContentMarginTop = 2,
            ContentMarginBottom = 2
        };
        eraStyle.SetBorderWidthAll(1);
        eraStyle.SetCornerRadiusAll(3);
        _diplomacyEraBadge.AddThemeStyleboxOverride("panel", eraStyle);
        _diplomacyEraLabel = Title("", (int)Ui.Metric("ui.font.caption", 11), Ui.Colour("text.caption"));
        _diplomacyEraBadge.AddChild(_diplomacyEraLabel);
        summaryRow.AddChild(_diplomacyEraBadge);

        // Compact segmented pane switcher (Countries / Dossier / Actions), visible ONLY on compact canvases.
        _diplomacyMobilePaneBar = new HBoxContainer
        {
            Name = "DiplomacyMobilePaneBar",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            Visible = CompactDiplomacy
        };
        _diplomacyMobilePaneBar.AddThemeConstantOverride("separation", 6);
        rows.AddChild(_diplomacyMobilePaneBar);
        AddDiplomacyMobilePaneButton(DiplomacyMobilePane.List, "dip.mobile.pane_list");
        AddDiplomacyMobilePaneButton(DiplomacyMobilePane.Dossier, "dip.mobile.pane_dossier");
        AddDiplomacyMobilePaneButton(DiplomacyMobilePane.Actions, "dip.mobile.pane_actions");
        _diplomacyMobileBarLanguage = Loc.Language;

        // ------------------------------------------------------------------ the three columns
        var body = new HBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        body.AddThemeConstantOverride("separation", 14);
        rows.AddChild(body);

        // ---- the list: find a country by its name rather than by walking the globe.
        var list = new VBoxContainer
        {
            CustomMinimumSize = new Vector2(360, 0),
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        list.AddThemeConstantOverride("separation", touch ? 4 : 6);
        _diplomacyCountryColumn = list;
        body.AddChild(list);

        // The touch picker owns the whole page. Keep search, filters and country
        // count on the same line, with a flow for longer translations.
        Container tools = list;
        if (touch)
        {
            tools = new HBoxContainer { Name = "DiplomacyCountryTools" };
            tools.AddThemeConstantOverride("separation", 8);
            list.AddChild(tools);
        }

        _diplomacySearch = Placeholder(new LineEdit
        {
            CustomMinimumSize = new Vector2(0, 30),
            RightIcon = null,
            ClearButtonEnabled = true
        }, "Find a country...");
        _diplomacySearch.Name = "DiplomacySearch";
        _diplomacySearch.TooltipText = Ui.Tip(Tr("Find a country by name or tag. Ctrl+F focuses this field; Enter opens the first result."));
        _diplomacySearch.TextChanged += _ => RebuildDiplomacyList();
        _diplomacySearch.TextSubmitted += _ => OpenFirstDiplomacySearchResult();
        if (touch) _diplomacySearch.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        tools.AddChild(_diplomacySearch);

        // A flow, not a row: five equal columns cut "Neighbours" to "Neighbo" at every size where the
        // list is narrower than five captions (the pill's clip cut it with no ellipsis; trimming it
        // would only have written "Neigh…"). The buttons keep their own width, take what the column
        // holds and the rest goes to a second line, so no caption is ever shortened or pushes the window.
        var filters = new HFlowContainer { Name = "DiplomacyCountryFilters" };
        if (touch)
        {
            filters.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            filters.SizeFlagsStretchRatio = 2.15f;
            filters.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        }
        filters.AddThemeConstantOverride("h_separation", 4);
        filters.AddThemeConstantOverride("v_separation", 4);
        tools.AddChild(filters);
        AddDiplomacyFilter(filters, "All", DiplomacyFilter.All);
        AddDiplomacyFilter(filters, "Allies", DiplomacyFilter.Allies);
        AddDiplomacyFilter(filters, "Rivals", DiplomacyFilter.Rivals);
        AddDiplomacyFilter(filters, "At war", DiplomacyFilter.AtWar);
        AddDiplomacyFilter(filters, "Neighbours", DiplomacyFilter.Neighbours);
        AddDiplomacyFilter(filters, "dip.filter.influence", DiplomacyFilter.Influence);

        // On a short canvas the count and the era stand over the list they count instead of across
        // the whole window: the page and the actions get the line back (a phone's dossier had 109
        // canvas pixels for a war it was showing, 5 December 2026). The era's name gives way first.
        _diplomacyEraLabel.ClipText = !touch;
        if (!touch) _diplomacyEraLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        void FitDiplomacySummary()
        {
            if (!IsInstanceValid(summaryRow) || !IsInstanceValid(list) || !IsInstanceValid(rows)) return;
            var compact = CompactDiplomacy;
            Node home = compact ? tools : rows;
            if (summaryRow.GetParent() == home) return;
            summaryRow.Reparent(home, false);
            if (compact) tools.MoveChild(summaryRow, filters.GetIndex() + 1);
            else rows.MoveChild(summaryRow, body.GetIndex());
        }
        FitDiplomacySummary();
        InterfaceScale.Changed += FitDiplomacySummary;

        var listScroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto, FollowFocus = true
        };
        _countryScroll = listScroll;
        listScroll.Name = "DiplomacyCountryScroll";
        list.AddChild(listScroll);
        _diplomacyListRows = new VBoxContainer { Name = "DiplomacyListRows", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _diplomacyListRows.AddThemeConstantOverride("separation", 2);
        listScroll.AddChild(_diplomacyListRows);
        _countryHead = new Control { MouseFilter = MouseFilterEnum.Ignore, Visible = false };
        _countryTail = new Control { MouseFilter = MouseFilterEnum.Ignore, Visible = false };
        _diplomacyListRows.AddChild(_countryHead);
        _diplomacyListRows.AddChild(_countryTail);
        listScroll.GetVScrollBar().ValueChanged += _ => QueueCountryWindow();
        listScroll.Resized += QueueCountryWindow;
        _diplomacyCountryEmpty = Title("No countries match. Try a name, a country tag or another filter.", 13, Ui.Colour("text.muted"));
        _diplomacyCountryEmpty.Name = "DiplomacyCountryEmpty";
        _diplomacyCountryEmpty.Visible = false; list.AddChild(_diplomacyCountryEmpty);

        // ---- the page: the country itself.
        var page = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        page.AddThemeConstantOverride("separation", 8);
        _diplomacyPageColumn = page;
        body.AddChild(page);
        BuildDiplomacyDossierChrome(page);
        var pageScroll = new ScrollContainer
        {
            Name = "DiplomacyDossierScroll",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            ClipContents = true,
            FollowFocus = true
        };
        _diplomacyDossierScroll = pageScroll;
        page.AddChild(pageScroll);
        var detailMargin = new MarginContainer
        {
            Name = "DiplomacyDetailMargin",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            ClipContents = true
        };
        detailMargin.AddThemeConstantOverride("margin_right", 12);
        pageScroll.AddChild(detailMargin);
        _diplomacyDetailBody = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = Vector2.Zero,
            ClipContents = true
        };
        _diplomacyDetailBody.AddThemeConstantOverride("separation", 12);
        detailMargin.AddChild(_diplomacyDetailBody);
        _diplomacyDetailRows = _diplomacyDetailBody;

        // ---- the actions: what you can do about any of it.
        var actions = new VBoxContainer
        {
            Name = "DiplomacyActionColumn",
            CustomMinimumSize = new Vector2(270, 0),
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        actions.AddThemeConstantOverride("separation", touch ? 4 : 7);
        _diplomacyActionColumn = actions;
        body.AddChild(actions);
        _diplomacyActionTarget = RowLabel("", 16, Ui.Colour("text.accent"));
        _diplomacyActionTarget.Name = "DiplomacyActionTarget";
        DiplomaticBrief.WrapTitle(_diplomacyActionTarget);
        actions.AddChild(_diplomacyActionTarget);
        BuildDiplomacyActionDiscovery(actions);
        if (touch) ArrangeDiplomacyActionSearch(actions);
        var actionScroll = new ScrollContainer
        {
            Name = "WideDiplomaticActionScroll", SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            FollowFocus = true, MouseForcePassScrollEvents = false
        };
        actions.AddChild(actionScroll);
        _diplomacyActionRows = new VBoxContainer { Name = "WideDiplomaticActions", SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        _diplomacyActionRows.AddThemeConstantOverride("separation", touch ? 4 : 7);
        actionScroll.AddChild(_diplomacyActionRows);

        _diplomacyImproveButton = AddDiplomacyAction("INFLUENCE", "Improve relations",
            ImproveDiplomacyRelations, primary: true);
        _diplomacyImproveButton.Name = "DiplomaticMissionOrder";
        _diplomacyImproveButton.TooltipText = Ui.Tip(Tr(
            "A diplomatic mission: money for goodwill. It costs treasury, it may be sent once a " +
            "fortnight to the same country, and what it buys is remembered, not permanent."));
        _diplomacyDenounceButton = AddDiplomacyAction("INFLUENCE", "Denounce",
            DenounceDiplomacyTarget);
        _diplomacyDenounceButton.TooltipText = Ui.Tip(Tr(
            "Say in public what you think of them. Their opinion of you falls - and so, a little, " +
            "does the opinion of anyone who likes them."));
        _diplomacyAllianceButton = AddDiplomacyAction("AGREEMENTS", "Propose alliance",
            ToggleDiplomacyAlliance);
        _diplomacyGuaranteeButton = AddDiplomacyAction("AGREEMENTS", "Guarantee",
            ToggleDiplomacyGuarantee);
        _diplomacyGuaranteeRequestButton = AddDiplomacyAction("AGREEMENTS", "Request guarantee",
            () => RequestGuaranteeFrom(DiplomacyTarget(), _diplomacyFeedback));
        _diplomacyGuaranteeRequestButton.Name = "WideRequestGuarantee";
        _diplomacyTradeButton = AddDiplomacyAction("AGREEMENTS", "Trade agreement",
            () => ToggleAgreement(AgreementKind.TradeAgreement, DiplomacyTarget(), _diplomacyFeedback));
        AttachTradeTermsRow(_diplomacyActionRows, _diplomacyTradeButton, DiplomacyTarget);
        _diplomacyPactButton = AddDiplomacyAction("AGREEMENTS", "Non-aggression pact",
            () => ToggleAgreement(AgreementKind.NonAggressionPact, DiplomacyTarget(), _diplomacyFeedback));
        AddMilitaryAccessControls(_diplomacyActionRows, DiplomacyTarget, "Wide");
        _diplomacyDealButton = AddDiplomacyAction("AGREEMENTS", "Propose a deal",
            ConfirmOrProposeDeal);
        _diplomacyDealButton.Name = "ProposeDealWide";
        _diplomacyDealButton.TooltipText = Ui.Tip(Tr(
            "Lay a table both sides put something on: cash, provinces, promises. Review before sending."));
        _diplomacyAidButton = AddDiplomacyAction("AGREEMENTS", "Send aid",
            () => SendAidTo(DiplomacyTarget(), _diplomacyFeedback));
        _diplomacyRequestAssistance = AddDiplomacyAction("AGREEMENTS", "Request funds",
            () => RequestAssistanceFrom(DiplomacyTarget()));
        _diplomacyRequestAssistance.Name = "RequestFinancialAssistance";
        _diplomacyAskArms = AddDiplomacyAction("AGREEMENTS", "Ask for a shipment",
            () => RequestArmsFrom(DiplomacyTarget()));
        _diplomacyAskArms.Name = "AskForArmsShipment";
        _diplomacyEmbargoButton = AddDiplomacyAction("AGREEMENTS", "Embargo",
            () => ToggleEmbargoOn(DiplomacyTarget(), _diplomacyFeedback));
        AddDiplomaticActButtons();
        AddIntelNetworkAction();

        _diplomacySubmissionActions = new VBoxContainer { Name = "WideInfluenceActions" };
        _diplomacySubmissionActions.AddThemeConstantOverride("separation", 6);
        _diplomacyActionRows.AddChild(_diplomacySubmissionActions);
        _diplomacySubmissionActions.AddChild(Title("Influence and protection", 12, Ui.Colour("text.caption")));
        foreach (var (route, caption) in new[]
        {
            (SubmissionRoute.Protection, "Offer protection"),
            (SubmissionRoute.Economic, "Buy influence"),
            (SubmissionRoute.Political, "Back a government")
        })
        {
            var captured = route;
            var button = ActionButton(caption, () => OfferSubmission(captured, DiplomacyTarget(), _diplomacyFeedback), 0, 34);
            _diplomacySubmissionActions.AddChild(button);
            _diplomacySubmissionButtons[route] = button;
        }
        _diplomacyPeaceButton = AddDiplomacyAction("War and peace", "Negotiate peace",
            () => OpenDiplomaticPeace(DiplomacyTarget()));
        _diplomacyPeaceButton.Name = "WideNegotiatePeace";
        _diplomacyWarButton = AddDiplomacyAction("War and peace", "Declare war",
            ConfirmOrDeclareDiplomacyWar);
        _diplomacyWarButton.TooltipText = Ui.Tip(Tr("This begins an immediate land war. Click the highlighted button again to confirm."));
        _diplomacyUltimatumButton = AddDiplomacyAction("War and peace", "Issue ultimatum",
            ConfirmOrIssueUltimatum);
        _diplomacyUltimatumButton.Name = "IssueUltimatumWide";
        _diplomacyUltimatumButton.TooltipText = Ui.Tip(Tr(
            "Compose territorial, financial and treaty demands. Review before sending."));
        _diplomacyPartitionButton = AddDiplomacyAction("War and peace", "Divide them with allies",
            ConfirmOrProposePartition);
        _diplomacyPartitionButton.Name = "ProposePartitionWide";
        _diplomacyPartitionButton.TooltipText = Ui.Tip(Tr(
            "Agree with your allies on a weak neighbour and have each of you demand, the same day, " +
            "the region that touches your own border. Every slice is an ultimatum; the victim " +
            "answers them one by one."));

        _diplomacySubjectActions = new VBoxContainer { Visible = false };
        _diplomacySubjectActions.AddThemeConstantOverride("separation", 6);
        _diplomacyActionRows.AddChild(_diplomacySubjectActions);
        var subjectHeading = Title("SUBJECTS", 12, Ui.Colour("text.caption"));
        _diplomacySubjectActions.AddChild(subjectHeading);
        var openSubjectManager = ActionButton("Manage satellite...", () => OpenSubjectsModal(DiplomacyTarget()), 0, 32, true);
        openSubjectManager.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _diplomacySubjectActions.AddChild(openSubjectManager);
        _diplomacyReleaseButton = ActionButton("Release", ReleaseDiplomacySubject, 0, 32);
        _diplomacyReleaseButton.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _diplomacySubjectActions.AddChild(_diplomacyReleaseButton);
        _diplomacyIntegrateButton = ActionButton("Integrate", IntegrateDiplomacySubject, 0, 32);
        _diplomacyIntegrateButton.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _diplomacySubjectActions.AddChild(_diplomacyIntegrateButton);

        // Spacer takes all leftover vertical room so the action buttons never float in an
        // empty actions column when only a few actions are available for the selected country.
        var _ = new Control { SizeFlagsVertical = SizeFlags.ExpandFill };
        _diplomacyActionRows.AddChild(_);
        WrapDiplomacyActionBlocks();
        if (touch) ArrangeDiplomacyActionButtons();

        _diplomacyFeedback = Title("", 12, Ui.Colour("text.body_soft"));
        _diplomacyFeedback.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        actions.AddChild(_diplomacyFeedback);
        // The root window outlives the campaign and must release its resize handler.
        var window = GetWindow();
        void FitNegotiationsOnResize()
        {
            if (_diplomacyLayer.Visible) FitNegotiationTypography(_diplomacyLayer);
            if (_peaceLayer is { Visible: true }) FitNegotiationTypography(_peaceWorkspacePanel);
        }
        window.SizeChanged += FitNegotiationsOnResize;
        panel.Resized += () => { if (_diplomacyLayer.Visible) FitDiplomacyComfort(); };
        _hudNavigationPanel.Resized += () => FitWorkspaceNavigationInset(_diplomacyLayer);
        InterfaceScale.Changed += ApplyDiplomacyMobilePaneLayout;
        _diplomacyLayer.TreeExiting += () =>
        {
            window.SizeChanged -= FitNegotiationsOnResize;
            InterfaceScale.Changed -= ApplyDiplomacyMobilePaneLayout;
            InterfaceScale.Changed -= FitDiplomacySummary;
        };
        ApplyDiplomacyMobilePaneLayout();
    }

    private void AddDiplomacyMobilePaneButton(DiplomacyMobilePane pane, string locKey)
    {
        var touch = DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true || InterfaceScale.CompactCanvas;
        var button = ActionButton(locKey, () => SelectDiplomacyMobilePane(pane), 0, touch ? 44f : 32f, pane == _diplomacyMobilePane);
        button.Name = "DiplomacyMobilePane" + pane;
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        button.ClipText = true;
        button.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        button.SetMeta("atlas_tab_button", true);
        StyleButton(button, pane == _diplomacyMobilePane);
        _diplomacyMobilePaneBar.AddChild(button);
        _diplomacyMobilePaneButtons[pane] = button;
    }

    private bool _resolveDiplomacyPartner;
    private bool _diplomacyOpenOnDossier;

    private void NavigateDiplomacy(Action navigate) => NavigateWorkspace(_diplomacyLayer, () =>
    {
        ResolveDiplomacyPartner();
        navigate();
    });

    /// <summary>
    /// Opens Diplomacy focused on a specific country. On compact/touch layouts this lands
    /// directly on that country's dossier instead of resetting to the full country list.
    /// </summary>
    private void OpenDiplomacyScreenFor(Nation nation, bool viaOpenScreen = true)
    {
        if (nation is null)
        {
            if (viaOpenScreen) OpenScreen("Diplomacy");
            else OpenDiplomacyScreen();
            return;
        }
        _selectedNation = nation;
        _diplomacySelectedId = nation.Id;
        _globe?.SetMapModeSubject(nation);
        _diplomacyOpenOnDossier = true;
        try
        {
            if (viaOpenScreen) OpenScreen("Diplomacy");
            else OpenDiplomacyScreen();
        }
        finally
        {
            _diplomacyOpenOnDossier = false;
        }
    }

    private void ResolveDiplomacyPartner()
    {
        if (!_resolveDiplomacyPartner) return;
        _resolveDiplomacyPartner = false;
        if (_selectedNation is null || _selectedNation.Id == _campaign.Player?.Id)
            _selectedNation = DiplomacyDefaultPartner() ?? _selectedNation;
        _diplomacySelectedId = _selectedNation?.Id ?? -1;
    }

    private void SelectDiplomacyMobilePane(DiplomacyMobilePane pane)
    {
        if (pane == DiplomacyMobilePane.Actions && !_diplomacyActionsAvailable) return;
        if (SingleDiplomacyPane)
        {
            NavigateDiplomacy(() =>
            {
                _diplomacyMobilePane = pane;
                if (pane == DiplomacyMobilePane.Actions) _diplomacyActionsKey = "";
                RefreshDiplomacyScreenLocked();
                if (pane == DiplomacyMobilePane.List)
                {
                    QueueCountryWindow();
                    FitDiplomacyComfort(full: false);
                }
            });
            return;
        }
        _diplomacyMobilePane = pane;
        ApplyDiplomacyMobilePaneLayout();
        if (pane == DiplomacyMobilePane.List) QueueCountryWindow();
    }

    private void SetDiplomacyActionsAvailable(bool available)
    {
        _diplomacyActionsAvailable = available;
        if (_diplomacyActionRows is not null) _diplomacyActionRows.Visible = available;
        if (!available && _diplomacyMobilePane == DiplomacyMobilePane.Actions)
            _diplomacyMobilePane = DiplomacyMobilePane.Dossier;
        if (_diplomacyFitBatchDepth == 0) ApplyDiplomacyMobilePaneLayout();
    }

    private void ApplyDiplomacyMobilePaneLayout()
    {
        if (_diplomacyCountryColumn is null || _diplomacyPageColumn is null || _diplomacyActionColumn is null) return;
        if (!IsInstanceValid(_diplomacyCountryColumn) || !IsInstanceValid(_diplomacyPageColumn) || !IsInstanceValid(_diplomacyActionColumn)) return;
        var compact = CompactDiplomacy;
        if (_resolveDiplomacyPartner)
        {
            _diplomacyCountryColumn.Show();
            _diplomacyPageColumn.Hide();
            _diplomacyActionColumn.Hide();
            return;
        }
        _diplomacyActionTarget.Visible = compact;
        var touch = DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true || compact;
        if (_diplomacyMobilePaneBar is not null && IsInstanceValid(_diplomacyMobilePaneBar))
        {
            _diplomacyMobilePaneBar.Visible = compact;
            if (_diplomacyMobileBarLanguage != Loc.Language)
            {
                _diplomacyMobileBarLanguage = Loc.Language;
                if (_diplomacyMobilePaneButtons.TryGetValue(DiplomacyMobilePane.List, out var lb)) lb.Text = Loc.Get("dip.mobile.pane_list");
                if (_diplomacyMobilePaneButtons.TryGetValue(DiplomacyMobilePane.Dossier, out var db)) db.Text = Loc.Get("dip.mobile.pane_dossier");
                if (_diplomacyMobilePaneButtons.TryGetValue(DiplomacyMobilePane.Actions, out var ab)) ab.Text = Loc.Get("dip.mobile.pane_actions");
            }
            if (compact && _diplomacyMobilePane == DiplomacyMobilePane.Actions && !_diplomacyActionsAvailable)
                _diplomacyMobilePane = DiplomacyMobilePane.Dossier;
            var btnH = touch ? 44f : 32f;
            foreach (var (pane, btn) in _diplomacyMobilePaneButtons)
            {
                btn.Disabled = pane == DiplomacyMobilePane.Actions && !_diplomacyActionsAvailable;
                if (MathF.Abs(btn.CustomMinimumSize.Y - btnH) > .5f)
                    btn.CustomMinimumSize = new Vector2(0, btnH);
                if (compact && _styledDiplomacyPane != _diplomacyMobilePane) StyleButton(btn, pane == _diplomacyMobilePane);
            }
        }
        if (compact)
        {
            _styledDiplomacyPane = _diplomacyMobilePane;
            _diplomacyCountryColumn.Visible = _diplomacyMobilePane == DiplomacyMobilePane.List;
            _diplomacyPageColumn.Visible = _diplomacyMobilePane == DiplomacyMobilePane.Dossier;
            _diplomacyActionColumn.Visible = _diplomacyActionsAvailable && _diplomacyMobilePane == DiplomacyMobilePane.Actions;
            if (_diplomacyCountryColumn.CustomMinimumSize.X != 0f)
                _diplomacyCountryColumn.CustomMinimumSize = new Vector2(0, _diplomacyCountryColumn.CustomMinimumSize.Y);
            if (_diplomacyActionColumn.CustomMinimumSize.X != 0f)
                _diplomacyActionColumn.CustomMinimumSize = new Vector2(0, _diplomacyActionColumn.CustomMinimumSize.Y);
            _diplomacyCountryColumn.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            _diplomacyPageColumn.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            _diplomacyActionColumn.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        }
        else
        {
            _diplomacyCountryColumn.Visible = true;
            _diplomacyPageColumn.Visible = true;
            _diplomacyActionColumn.Visible = _diplomacyActionsAvailable;
            _diplomacyCountryColumn.SizeFlagsHorizontal = SizeFlags.Fill;
            _diplomacyPageColumn.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            _diplomacyActionColumn.SizeFlagsHorizontal = SizeFlags.Fill;
        }
    }

    private void BeginDiplomacyFitBatch()
    {
        if (_diplomacyFitBatchDepth == 0)
        {
            _diplomacyFitDirty = false;
            _diplomacyFitDirtyFull = false;
        }
        _diplomacyFitBatchDepth++;
    }

    private void EndDiplomacyFitBatch()
    {
        if (_diplomacyFitBatchDepth <= 0) return;
        _diplomacyFitBatchDepth--;
        if (_diplomacyFitBatchDepth > 0) return;
        ApplyDiplomacyMobilePaneLayout();
        if (!_diplomacyFitDirty) return;
        var full = _diplomacyFitDirtyFull;
        _diplomacyFitDirty = false;
        _diplomacyFitDirtyFull = false;
        if (_diplomacyRelayoutQueued) return;
        FitDiplomacyComfort(full);
    }

    private readonly HashSet<string> _diplomacyActionSections = new();

    private Button AddDiplomacyAction(string section, string caption, System.Action callback, bool primary = false)
    {
        // One heading per section, not one per button: a category is a shelf, and the
        // shelf does not need its own label under every jar on it.
        if (_diplomacyActionSections.Add(section))
            _diplomacyActionRows.AddChild(Title(section, 12, Ui.Colour("text.caption")));
        var button = ActionButton(caption, callback, 0, 34, primary);
        button.ClipText = true;
        button.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _diplomacyActionRows.AddChild(button);
        return button;
    }

    private void AddDiplomacyFilter(Container parent, string caption, DiplomacyFilter filter)
    {
        var button = ActionButton(caption, () => SetDiplomacyFilter(filter), 0, 28, filter == _diplomacyFilter);
        button.Name = "DiplomacyFilter" + filter;
        button.SetMeta("atlas_tab_button", true);
        StyleButton(button, filter == _diplomacyFilter);
        parent.AddChild(button);
        _diplomacyFilterButtons[filter] = button;
    }

    private void SetDiplomacyFilter(DiplomacyFilter filter) => NavigateDiplomacy(() =>
    {
        _diplomacyFilter = filter;
        foreach (var (known, button) in _diplomacyFilterButtons)
            StyleButton(button, known == filter);
        if (filter == DiplomacyFilter.Influence && _diplomacyDossierTabs.ContainsKey("Influence"))
        {
            if (CompactDiplomacy) _diplomacyMobilePane = DiplomacyMobilePane.Dossier;
            _diplomacyDossierPage = "Influence";
            _diplomacyDossierScroll.SetDeferred(ScrollContainer.PropertyName.ScrollVertical, 0);
            _diplomacyPageKey = "";
        }
        RefreshDiplomacyScreenLocked();
    });

    // Making the workspace visible can synchronously ask the shell to refresh every
    // visible panel. Wait for the real partner before building a dossier and its actions.
    private bool _openingDiplomacy;

    private void OpenDiplomacyScreen()
    {
        var openOnDossier = _diplomacyOpenOnDossier;
        _diplomacyOpenOnDossier = false;
        EnsureScreen("diplomacy", BuildDiplomacyScreen);
        _openScreen = "Diplomacy";
        _sidePanel.Visible = false;
        if (CompactDiplomacy)
            _diplomacyMobilePane = openOnDossier ? DiplomacyMobilePane.Dossier : DiplomacyMobilePane.List;
        BeginDiplomacyFitBatch();
        try
        {
            _openingDiplomacy = true;
            try { RaiseWorkspaceLayer(_diplomacyLayer); }
            finally { _openingDiplomacy = false; }
            _diplomacyPageKey = "";
            _diplomacyActionsKey = "";
            _diplomacyListSignature = "";
            _resolveDiplomacyPartner = !openOnDossier;
            NavigateDiplomacy(() =>
            {
                RefreshDiplomacyScreenLocked();
                if (!_diplomacySettledOnce) QueueDiplomacyRelayout();
            });
        }
        finally
        {
            EndDiplomacyFitBatch();
        }
        UpdateScreenButtons();
    }

    /// <summary>
    /// Who diplomacy opens on when the player has not chosen anybody: the neighbour the player
    /// is on worst terms with, or the largest country in the world if there is no land
    /// neighbour. The choice itself lives in the simulation (<see cref="CampaignDiplomacy.DefaultPartner"/>)
    /// so it can be tested without a scene; this only asks for it.
    /// </summary>
    private Nation DiplomacyDefaultPartner() =>
        _campaign?.Player is { } player
            ? CampaignDiplomacy.DefaultPartner(_campaign, player)
            : ObserverUiRules.DefaultObservedNation(_campaign);

    private void CloseDiplomacyScreen()
    {
        if (_diplomacyLayer is null) return;
        _diplomacyLayer.Visible = false;
        if (_openScreen == "Diplomacy") _openScreen = "";
        UpdateScreenButtons();
    }

    // ------------------------------------------------------------------ the list

    private bool DiplomacyListShows(Nation nation, HashSet<int> neighbours) =>
        DiplomacyListController.ShouldShowNation(_campaign, _campaign?.Player, nation, _diplomacyFilter, neighbours);

    private void RebuildDiplomacyList(bool force = false)
    {
        if (_diplomacyLayer is null || !_diplomacyLayer.Visible || _campaign is null) return;
        if (!_campaign.TryEnterRead(50, true)) return;
        try
        {
            RebuildDiplomacyListLocked(force);
        }
        finally
        {
            _campaign.ExitRead();
        }
    }

    private void RebuildDiplomacyListLocked(bool force = false)
    {
        if (_diplomacyLayer is null || !_diplomacyLayer.Visible || _campaign is null) return;
        if (force)
        {
            _diplomacyListRevision++;
            _diplomacyListSignature = "";
        }
        var player = _campaign.Player;
        var query = _diplomacySearch.Text?.Trim() ?? "";
        var observerAnchor = player is null && _diplomacyFilter == DiplomacyFilter.Neighbours ? _diplomacySelectedId : -1;
        var signature = $"{player?.Id ?? -1}|{_diplomacyFilter}|{query}|{Loc.Language}|{_campaign.ElapsedDays}|{_diplomacyListRevision}|{_campaign.MapRevision}|{observerAnchor}";
        // The list is rebuilt when what it is made of changes - a filter, a search, a new
        // day, or an explicit revision bump - and never torn down/repainted redundantly on
        // subsequent ticks or tab switches right after opening.
        if (signature == _diplomacyListSignature) return;
        _diplomacyListSignature = signature;
        _diplomacyListBuiltDay = _campaign.ElapsedDays;

        HashSet<int> neighbours = null;
        if (_diplomacyFilter == DiplomacyFilter.Neighbours)
        {
            neighbours = new HashSet<int>();
            var anchor = player ?? _campaign.NationById(_diplomacySelectedId) ?? ObserverUiRules.DefaultObservedNation(_campaign);
            if (anchor is not null)
                foreach (var mapIndex in CampaignDiplomacy.Neighbours(_campaign, anchor.MapIndex))
                    neighbours.Add(mapIndex);
        }

        var matchesQuery = _campaign.Nations
            .Where(nation => DiplomacyListShows(nation, neighbours))
            .Where(nation => query.Length == 0 ||
                             nation.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                             nation.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                             nation.Tag.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                             Simulation.StateIdentity.Caption(_campaign, nation, true)
                                 .Contains(query, StringComparison.OrdinalIgnoreCase) ||
                             Simulation.StateIdentity.Caption(_campaign, nation, false)
                                 .Contains(query, StringComparison.OrdinalIgnoreCase));
        var matches = (_diplomacyFilter == DiplomacyFilter.Influence
            ? matchesQuery.OrderByDescending(nation => DiplomacyDossierHelpers.InfluenceSortScore(_campaign, player, nation))
                          .ThenByDescending(nation => nation.Gdp)
            : matchesQuery.OrderByDescending(nation => nation.Gdp))
            .ToArray();

        var scope = $"{player?.Id}|{_diplomacyFilter}|{query}|{Loc.Language}";
        if (_countryScope != scope)
        {
            _countryScope = scope;
            _countryScroll.ScrollVertical = 0;
        }
        _countries = matches;
        var added = DisplayCountryWindow(refresh: true);
        _diplomacyMarkedId = _diplomacySelectedId;
        _diplomacySummary.Text = Simulation.Loc.Format("Countries shown: {0:N0}", (float)matches.Length) +
                                 (query.Length > 0 ? " · " + Tr("found by name") : "");
        _diplomacyCountryEmpty.Visible = matches.Length == 0;
        if (added)
        {
            FitNegotiationTypography(_diplomacyLayer, full: true);
            QueueDiplomacyRelayout();
        }
        else FitNegotiationTypography(_diplomacyLayer, full: false);
    }

    /// <summary>
    /// Sorts the list's rows once more on the frame after they were built, and lets every row take its height
    /// from the column it holds at the width it now has. Untouched, the first open of diplomacy drew one row
    /// with its flag hundreds of pixels below it: the height was read in the first frame, when the text still
    /// wrapped into no width at all. Only the heights and the sort are redone, never the rows themselves, so
    /// a press that is under way still lands on the row it began on.
    /// </summary>
    private void QueueDiplomacyRelayout()
    {
        if (_diplomacyRelayoutQueued) return;
        _diplomacyRelayoutQueued = true;
        GetTree().ProcessFrame += RelayoutDiplomacyList;
    }

    private void RelayoutDiplomacyList()
    {
        GetTree().ProcessFrame -= RelayoutDiplomacyList;
        _diplomacyRelayoutQueued = false;
        if (_diplomacyLayer is not { Visible: true } || _diplomacyListRows is null) return;
        _diplomacySettledOnce = true;
        FitNegotiationTypography(_diplomacyLayer, full: true);
        _diplomacyListRows.QueueSort();
    }

    internal string VerificationDiplomacyRowProblems() => DiplomacyListController.VerificationProblems(_diplomacyRows);

    /// <summary>
    /// Keep a small pool ready when prebuilding on desktop.
    /// </summary>
    // Bound the tree to the viewport plus a small keyboard/touch overscan.
    // Measured heights include wrapped names and identity lines in the current locale.
    private void WarmDiplomacyRows()
    {
        if (_diplomacyListRows is null || _campaign is null) return;
        while (_diplomacyRows.Count < Math.Min(12, _campaign.Nations.Count))
            _diplomacyRows.Add(BuildDiplomacyRow());
    }

    private void QueueCountryWindow()
    {
        if (_countryLayoutPending || _diplomacyLayer is not { Visible: true }) return;
        _countryLayoutPending = true;
        GetTree().ProcessFrame += UpdateCountryWindow;
    }

    private void UpdateCountryWindow()
    {
        GetTree().ProcessFrame -= UpdateCountryWindow;
        _countryLayoutPending = false;
        if (_diplomacyLayer is not { Visible: true } || _campaign is null) return;
        if (!_campaign.TryEnterRead(0, true))
        {
            QueueCountryWindow();
            return;
        }
        try
        {
            if (DisplayCountryWindow(refresh: false)) QueueDiplomacyRelayout();
        }
        finally { _campaign.ExitRead(); }
    }

    private bool DisplayCountryWindow(bool refresh)
    {
        const int buffer = 4;
        const float gap = 2f;
        if (!refresh)
        {
            for (var i = 0; i < _countryCount; i++)
            {
                var row = _diplomacyRows[i];
                if (row.Select.Size.Y >= 44 && row.Nation is not null)
                    _countryHeights[row.Nation.Id] = row.Select.Size.Y;
            }
        }
        var estimate = IsTouchPrimaryUi ? 44f : 68f;
        float Step(int i) => _countryHeights.GetValueOrDefault(_countries[i].Id, estimate) + gap;
        var y = _countryScroll.ScrollVertical;
        var count = Math.Min(_countries.Length, Math.Max(12,
            (int)Math.Ceiling(_countryScroll.Size.Y / (44f + gap)) + buffer * 2));
        var index = 0;
        var head = 0f;
        while (index < _countries.Length && head + Step(index) <= y)
        {
            head += Step(index);
            index++;
        }
        var first = Math.Clamp(index - buffer, 0, _countries.Length - count);
        if (!refresh && first == _countryFirst && count == _countryCount) return false;
        while (index > first) head -= Step(--index);
        var added = count > _diplomacyRows.Count;
        while (_diplomacyRows.Count < count) _diplomacyRows.Add(BuildDiplomacyRow());
        // Retain the same button for every country still in view during a focus move.
        var shift = first - _countryFirst;
        if (count == _countryCount && Math.Abs(shift) < count)
        {
            var from = shift > 0 ? 0 : count - 1;
            var to = shift > 0 ? count - 1 : 0;
            for (var i = 0; i < Math.Abs(shift); i++)
            {
                var row = _diplomacyRows[from];
                _diplomacyRows.RemoveAt(from);
                _diplomacyRows.Insert(to, row);
                _diplomacyListRows.MoveChild(row.Select, to + 1);
            }
        }
        _countryFirst = first;
        _countryCount = count;
        var tail = 0f;
        for (var i = first + count; i < _countries.Length; i++) tail += Step(i);
        _countryHead.CustomMinimumSize = new Vector2(0, Math.Max(0, head - gap));
        _countryTail.CustomMinimumSize = new Vector2(0, Math.Max(0, tail - gap));
        _countryHead.Visible = first > 0;
        _countryTail.Visible = first + count < _countries.Length;
        for (var i = 0; i < _diplomacyRows.Count; i++)
        {
            var row = _diplomacyRows[i];
            row.Select.Visible = i < count;
            if (i >= count) { row.Nation = null; continue; }
            var nation = _countries[first + i];
            if (refresh || row.Nation != nation) RepaintDiplomacyRow(row, nation);
        }
        return added;
    }

    private DiplomacyRow BuildDiplomacyRow()
    {
        var row = new DiplomacyRow();
        // A Button is not a container: a child laid out inside it goes by its anchors, and
        // a child with no anchors goes nowhere - it sits at the top-left corner at its own
        // minimum size, so the row reads as a one-pixel smear. Anchor the inner box to the
        // full rectangle, inset by the row style's own padding, and give the button the
        // height the row needs, which a plain Button does not take from its children.
        row.Select = new Button { SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 44) };
        row.Select.AddThemeStyleboxOverride("normal", AtlasSurfaceSkin.NavTile(false, 0));
        row.Select.AddThemeStyleboxOverride("hover", AtlasSurfaceSkin.NavTile(false, 1));
        row.Select.AddThemeStyleboxOverride("pressed", AtlasSurfaceSkin.NavTile(false, 2));
        row.Select.AddThemeStyleboxOverride("focus", AtlasSurfaceSkin.NavTile(false, 0));
        ButtonFocusPresentation.Style(row.Select, false);

        var inner = new HBoxContainer();
        inner.AddThemeConstantOverride("separation", 8);
        inner.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        inner.OffsetLeft = 9;
        inner.OffsetRight = -9;
        inner.OffsetTop = 3;
        inner.OffsetBottom = -3;
        row.Select.AddChild(inner);

        row.Flag = FlagBadge("", 18);
        row.Flag.SetMeta(DiplomaticBrief.Marker, true);
        row.Select.SetMeta(DiplomaticBrief.Marker, true);
        // A fixed slot, so the names line up down the list whatever each flag's proportions.
        // Its height is fixed too: a row's height must not depend on whether the flag's texture has loaded yet.
        var flagSlot = new CenterContainer { CustomMinimumSize = new Vector2(40, 24), MouseFilter = MouseFilterEnum.Ignore };
        flagSlot.AddChild(row.Flag);
        inner.AddChild(flagSlot);
        // A phone shows the list across the whole workspace. Line up country,
        // identity and relations in columns, keeping desktop's narrow vertical card.
        var touch = IsTouchPrimaryUi;
        BoxContainer text = touch ? new HBoxContainer() : new VBoxContainer();
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        text.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        text.AddThemeConstantOverride("separation", touch ? 10 : 0);
        inner.AddChild(text);
        row.Name = Title("", 13, Ui.Colour("text.body"));
        row.Name.Name = "DiplomacyCountryName";
        Fixed(row.Name, 0);
        row.Name.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        row.Name.MaxLinesVisible = touch ? -1 : 3;
        row.Name.VerticalAlignment = VerticalAlignment.Center;
        row.Name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        text.AddChild(row.Name);
        row.Identity = Title("", 10, Ui.Colour("text.muted"));
        row.Identity.Name = "DiplomacyCountryIdentity";
        // Not clipped: this line wraps, and a clipped label keeps a one-line minimum however
        // many lines it draws, so the row never learns that Russian needs three of them.
        row.Identity.ClipText = false;
        // Both demographics are useful when choosing a diplomatic partner. Ellipsising
        // this line hid the culture almost everywhere, especially in Russian at 720p.
        // Wrap in the existing column instead of widening the whole window over the map.
        row.Identity.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        // Keep both demographics visible even for long localized or modded names.
        // FitDiplomacyName ignores the temporary zero-width layout while rebinding.
        row.Identity.MaxLinesVisible = -1;
        text.AddChild(row.Identity);
        row.Stance = Title("", 11, Ui.Colour("text.caption"));
        row.Stance.Name = "DiplomacyCountryStance";
        row.Stance.MaxLinesVisible = 3;
        row.Stance.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.Stance.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        row.Stance.VerticalAlignment = VerticalAlignment.Center;
        var relationship = new HBoxContainer();
        relationship.AddThemeConstantOverride("separation", 6);
        text.AddChild(relationship);
        relationship.AddChild(row.Stance);
        row.InfluenceBadge = Title("", 10, Ui.Colour("state.info"));
        row.InfluenceBadge.Name = "DiplomacyCountryInfluenceBadge";
        row.InfluenceBadge.ClipText = true;
        row.InfluenceBadge.AutowrapMode = TextServer.AutowrapMode.Off;
        row.InfluenceBadge.Visible = false;
        relationship.AddChild(row.InfluenceBadge);
        row.Opinion = Title("", 13, Ui.Colour("text.bright"));
        row.Opinion.Name = "DiplomacyCountryOpinion";
        Fixed(row.Opinion, 44);
        row.Opinion.HorizontalAlignment = HorizontalAlignment.Right;
        row.Opinion.VerticalAlignment = VerticalAlignment.Center;
        relationship.AddChild(row.Opinion);
        if (touch)
        {
            row.Identity.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.Identity.SizeFlagsStretchRatio = 1.65f;
            row.Identity.VerticalAlignment = VerticalAlignment.Center;
            relationship.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.InfluenceBadge.ClipText = false;
            row.InfluenceBadge.VerticalAlignment = VerticalAlignment.Center;
            // Taps and drags everywhere in the card belong to the same Button.
            inner.MouseFilter = MouseFilterEnum.Ignore;
            foreach (var visual in inner.FindChildren("*", "Control", true, false).OfType<Control>())
                visual.MouseFilter = MouseFilterEnum.Ignore;
        }

        // ShrinkCenter reports the actual wrapped column height once the container
        // has settled. A font or width change may finish after the first fit pass.
        // Never feed the provisional minimum of a zero-width column back to the row.
        text.Resized += () =>
        {
            if (text.Size.X < 40f || !row.Select.Visible) return;
            var actual = MathF.Max(44f, MathF.Ceiling(text.Size.Y) + 10f);
            if (Math.Abs(row.Select.CustomMinimumSize.Y - actual) > .5f)
                row.Select.CustomMinimumSize = new Vector2(0, actual);
        };

        float lastNameWidth = -1, lastIdentityWidth = -1;
        row.Name.Resized += () =>
        {
            if (row.Name.Size.X < 40f || Math.Abs(row.Name.Size.X - lastNameWidth) < .5f) return;
            lastNameWidth = row.Name.Size.X;
            FitDiplomacyName(row);
        };
        // The identity line wraps too, and its width settles on its own layout pass.
        row.Identity.Resized += () =>
        {
            if (row.Identity.Size.X < 40f || Math.Abs(row.Identity.Size.X - lastIdentityWidth) < .5f) return;
            lastIdentityWidth = row.Identity.Size.X;
            FitDiplomacyName(row);
        };

        row.Select.Pressed += () => SelectDiplomacyNation(row.Nation);
        row.Select.Name = "DiplomacyRow" + _diplomacyRows.Count;
        row.Select.Visible = false;
        _diplomacyListRows.AddChild(row.Select);
        _diplomacyListRows.MoveChild(_countryTail, -1);
        return row;
    }

    /// <summary>The declared name with the exact share of the country it stands on.</summary>
    private string StateIdentityWithShare(Nation nation, bool religion)
    {
        var caption = Simulation.StateIdentity.Caption(_campaign, nation, religion);
        if (caption == Tr("none declared")) return caption;
        var share = religion
            ? Simulation.StateIdentity.ReligionShare(_campaign, nation, nation.DeclaredReligion)
            : Simulation.StateIdentity.CultureShare(_campaign, nation, nation.DeclaredCulture);
        return Simulation.Loc.Format("{0} · {1:0.0%} of the country", caption, share);
    }

    private string CachedDiplomacyIdentityBrief(Nation nation)
    {
        if (_campaign is null || nation is null) return "";
        var day = _campaign.ElapsedDays;
        var lang = Loc.Language;
        if (!ReferenceEquals(_diplomacyIdentityCacheCampaign, _campaign) ||
            _diplomacyIdentityCacheDay != day || _diplomacyIdentityMapRevision != _campaign.MapRevision ||
            !string.Equals(_diplomacyIdentityCacheLang, lang, StringComparison.Ordinal))
        {
            _diplomacyIdentityBriefCache.Clear();
            _diplomacyIdentityCacheCampaign = _campaign;
            _diplomacyIdentityCacheDay = day;
            _diplomacyIdentityMapRevision = _campaign.MapRevision;
            _diplomacyIdentityCacheLang = lang;
        }
        var key = (nation.Id, nation.DeclaredCulture ?? "", nation.DeclaredReligion ?? "");
        if (_diplomacyIdentityBriefCache.TryGetValue(key, out var cached)) return cached;
        var brief = Simulation.StateIdentity.Brief(_campaign, nation);
        _diplomacyIdentityBriefCache[key] = brief;
        return brief;
    }

    private void RepaintDiplomacyRow(DiplomacyRow row, Nation nation)
    {
        row.Nation = nation;
        SetFlag(row.Flag, nation.Tag, 18);
        // Who the state says it is, on every row: the two names a diplomat scans for, with
        // the exact share each stands on. The same line answers the map tooltip and the
        // country dossier, so the number cannot disagree between screens.
        var identity = CachedDiplomacyIdentityBrief(nation);
        row.Identity.Text = identity;
        row.Identity.TooltipText = Ui.Tip(identity);
        row.Select.TooltipText = DiplomaticBrief.For(_campaign, _campaign.Player, nation);
        row.Flag.TooltipText = row.Select.TooltipText;
        row.Name.Text = nation.DisplayName;
        var player = _campaign.Player;
        var relation = player is null ? null : CampaignDiplomacy.Peek(_campaign, player.Id, nation.Id);
        var opinion = relation?.Opinion ?? 0;
        row.Opinion.Text = opinion == 0 ? "·" : opinion.ToString("+0;-0;0");
        row.Opinion.AddThemeColorOverride("font_color",
            opinion > 20 ? Ui.Colour("state.positive") :
            opinion < -20 ? Ui.Colour("state.negative") : Ui.Colour("text.caption"));
        var truceRem = relation is not null && relation.TruceUntil > _campaign.ElapsedDays
            ? relation.TruceUntil - _campaign.ElapsedDays
            : 0;
        row.Stance.Text = relation is null ? ""
            : relation.Stance == DiplomaticStance.Truce && truceRem > 0
                ? Simulation.Loc.Format("shell.dip.badge_truce_fmt", truceRem)
                : Tr(DiplomaticVocabulary.StanceName(relation.Stance));
        row.Stance.TooltipText = truceRem > 0
            ? Ui.Tip(Simulation.Loc.Format("dyn.ui.truce_tip_fmt", truceRem, relation!.TruceUntil))
            : "";
        var (swayTxt, swayTok, swayTip) = DiplomacyDossierHelpers.BuildRowInfluenceBadge(_campaign, player, nation);
        if (row.InfluenceBadge is not null)
        {
            row.InfluenceBadge.Visible = swayTxt.Length > 0;
            if (swayTxt.Length > 0)
            {
                row.InfluenceBadge.Text = swayTxt;
                row.InfluenceBadge.AddThemeColorOverride("font_color", Ui.Colour(swayTok));
                row.InfluenceBadge.TooltipText = Ui.Tip(swayTip);
            }
        }
        var hasRelation = row.Stance.Text.Length > 0 || opinion != 0 || swayTxt.Length > 0;
        ((Control)row.Stance.GetParent()).Visible = hasRelation || IsTouchPrimaryUi;
        if (IsTouchPrimaryUi)
        {
            if (!hasRelation) row.Opinion.Text = "";
            row.Select.AccessibilityName = $"{nation.DisplayName} · {nation.Tag} · {identity} {row.Stance.Text} {swayTxt} {row.Opinion.Text}";
        }
        FitDiplomacyName(row);
        StyleDiplomacyCountrySelection(row);
    }

    private static float ReserveWrappedLabelLines(Label label) => DiplomacyListController.ReserveWrappedLabelLines(label);
    private static void FitDiplomacyName(DiplomacyRow row) => DiplomacyListController.FitDiplomacyName(row);

    // ------------------------------------------------------------------ the page

    private string _diplomacyPageKey = "";

    /// <summary>The page again now, whatever the day: something on it has just been done.</summary>
    private void ForceDiplomacyRefresh()
    {
        _diplomacyPageKey = "";
        _diplomacyActionsKey = "";
        _diplomacyListRevision++;
        _diplomacyIdentityBriefCache.Clear();
        _diplomacyListSignature = "";
        RefreshDiplomacyScreen();
    }

    /// <summary>Another country on this page - from the list, or from a flag on the page itself.</summary>
    private void SelectDiplomacyNation(Nation nation)
    {
        if (nation is null) return;
        NavigateDiplomacy(() =>
        {
            if (!_campaign.Nations.Contains(nation)) return;
            _selectedNation = nation;
            _diplomacySelectedId = nation.Id;
            _globe.SetMapModeSubject(nation);
            if (CompactDiplomacy) _diplomacyMobilePane = DiplomacyMobilePane.Dossier;
            _diplomacyPageKey = "";
            _diplomacyActionsKey = "";
            RefreshDiplomacyScreenLocked();
        });
    }

    /// <summary>The selected row lit, without rebuilding a list that has not changed.</summary>
    private void MarkDiplomacySelection()
    {
        if (_diplomacyMarkedId == _diplomacySelectedId) return;
        foreach (var row in _diplomacyRows)
            if (row.Nation is { } nation && (nation.Id == _diplomacyMarkedId || nation.Id == _diplomacySelectedId) &&
                GodotObject.IsInstanceValid(row.Select))
                StyleDiplomacyCountrySelection(row);
        _diplomacyMarkedId = _diplomacySelectedId;
    }

    /// <summary>The war page for a war, from wherever the war was mentioned.</summary>
    private void OpenWarPage(int warId)
    {
        CloseDiplomacyScreen();
        OpenWarLedger();
        ShowWarLedgerDetail(warId);
    }

    /// <summary>
    /// A country, as a button: its flag and its name. Pressed, this page turns to it - so an
    /// ally of an ally is one click away rather than a search.
    /// </summary>
    private Button DiplomacyChip(Nation member, string suffix = "")
    {
        var fullText = member.DisplayName + suffix;
        var displayText = fullText.Length > 26 ? fullText[..25].TrimEnd() + "…" : fullText;
        var chip = new Button
        {
            Text = displayText,
            Icon = FlagTexture(member.Tag),
            // Not expanded: an expanded icon adds nothing to a button's minimum width, and a
            // chip in a flow is given exactly its minimum - the flag would get no room at all.
            ExpandIcon = false,
            ClipContents = true,
            CustomMinimumSize = new Vector2(0, 24),
            TooltipText = DiplomaticBrief.For(_campaign, _selectedNation, member, suffix?.Trim())
        };
        chip.AddThemeConstantOverride("icon_max_width", 22);
        chip.AddThemeConstantOverride("h_separation", 6);
        chip.AddThemeFontSizeOverride("font_size", Ui.Text((int)Ui.Metric("ui.font.button_small", 12)));
        chip.SetMeta(DiplomaticBrief.Marker, true);
        chip.AddThemeColorOverride("font_color", Ui.Colour("text.body_soft"));
        chip.AddThemeColorOverride("font_hover_color", Ui.Colour("text.bright"));
        EnsureDiplomacyChipStyles();
        chip.AddThemeStyleboxOverride("normal", _diplomacyChipNormalStyle);
        chip.AddThemeStyleboxOverride("hover", _diplomacyChipHoverStyle);
        chip.AddThemeStyleboxOverride("pressed", _diplomacyChipPressedStyle);
        chip.AddThemeStyleboxOverride("focus", _diplomacyChipFocusStyle);
        var captured = member;
        chip.Pressed += () => SelectDiplomacyNation(captured);
        return chip;
    }

    private void EnsureDiplomacyChipStyles()
    {
        var normalBg = Ui.Colour("war.card");
        var hoverBg = Ui.Colour("war.card_hover");
        if (_diplomacyChipNormalStyle is not null &&
            _diplomacyChipNormalBg == normalBg &&
            _diplomacyChipHoverBg == hoverBg)
            return;
        _diplomacyChipNormalBg = normalBg;
        _diplomacyChipHoverBg = hoverBg;
        static StyleBoxFlat Make(Color bg, Color border)
        {
            var style = new StyleBoxFlat
            {
                BgColor = bg,
                BorderColor = border,
                ContentMarginLeft = 6, ContentMarginRight = 8, ContentMarginTop = 2, ContentMarginBottom = 2
            };
            style.SetBorderWidthAll(1);
            style.SetCornerRadiusAll(3);
            return style;
        }
        var normalBorder = Ui.Colour("war.card_border");
        var hoverBorder = Ui.Colour("war.card_border_hover");
        _diplomacyChipNormalStyle = Make(normalBg, normalBorder);
        _diplomacyChipHoverStyle = Make(hoverBg, hoverBorder);
        _diplomacyChipPressedStyle = Make(hoverBg, hoverBorder);
        _diplomacyChipFocusStyle = Make(hoverBg, hoverBorder);
    }

    /// <summary>
    /// Countries as a flow of chips, or a word saying there are none. A bloc of sixty is shown
    /// by its first two dozen and a count: the page is about one country, not about its bloc.
    /// </summary>
    private Control DiplomacyChips(IEnumerable<Nation> members, string none, Func<Nation, string> suffix = null)
    {
        var flow = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true };
        flow.AddThemeConstantOverride("h_separation", 6);
        flow.AddThemeConstantOverride("v_separation", 6);
        var limit = (int)Ui.Metric("diplomacy.chips_shown", 24f);
        var shown = 0;
        var more = 0;
        foreach (var member in members)
        {
            if (shown >= limit) { more++; continue; }
            flow.AddChild(DiplomacyChip(member, suffix?.Invoke(member) ?? ""));
            shown++;
        }
        if (more > 0)
        {
            var rest = RowLabel("", 12, Ui.Colour("text.muted"));
            rest.Text = Simulation.Loc.Format("+{0} more", more.ToString("N0"));
            rest.CustomMinimumSize = new Vector2(0, 24);
            flow.AddChild(rest);
        }
        if (flow.GetChildCount() > 0) return flow;
        flow.QueueFree();
        var label = RowLabel(none, 12, Ui.Colour("text.muted"));
        return label;
    }

    /// <summary>
    /// The page for one country, laid out as the Wars screen is: the country across the top with
    /// what it thinks of us, then fields to read across rather than down - the balance of power
    /// as bars of ours against theirs, what the opinion is made of, the war if there is one, and
    /// every tie between us, the countries in them shown by their flags and one click away.
    /// Opened on the player's own country, it is the player's standing in the world: allies,
    /// subjects, wars, and who thinks well and ill of us.
    ///
    /// It is rebuilt when the day turns or the country changes rather than on every step: a page
    /// torn down several times a second is a page whose buttons cannot be clicked.
    /// </summary>
    private void RefreshDiplomacyScreen(bool periodic = false)
    {
        if (_openingDiplomacy || _diplomacyLayer is null || !_diplomacyLayer.Visible || _campaign is null) return;
        // A passive repaint may miss one HUD cycle: keep the current page rather
        // than stall a frame while the simulation owns the write side.
        if (!_campaign.TryEnterRead(periodic ? 0 : 50, requestWindowOnMiss: true)) return;
        try
        {
            RefreshDiplomacyScreenLocked();
        }
        finally
        {
            _campaign.ExitRead();
        }
    }

    private void RefreshDiplomacyScreenLocked()
    {
        BeginDiplomacyFitBatch();
        try
        {
            RefreshDiplomacyScreenBodyLocked();
        }
        finally
        {
            EndDiplomacyFitBatch();
        }
    }

    private void RefreshDiplomacyScreenBodyLocked()
    {
        ResolveDiplomacyPartner();
        var player = _campaign.Player;
        var observing = ObserverUiRules.IsObserving(_campaign, _observerMode);
        _diplomacyMyCountry.Disabled = player is null || WatchingWorld;
        if (_diplomacyInboxButton is not null)
        {
            _diplomacyInboxButton.Disabled = observing || player is null;
            if (IsTouchPrimaryUi)
            {
                var caption = DiplomacyInboxCaption(_diplomacyInboxButton.Disabled ? 0 : CountIncomingDiplomaticInbox());
                if (_diplomacyInboxButton.Text != caption) _diplomacyInboxButton.Text = caption;
            }
        }

        var nation = _campaign.Nations.Find(candidate => candidate.Id == _diplomacySelectedId)
                     ?? player
                     ?? _selectedNation
                     ?? ObserverUiRules.DefaultObservedNation(_campaign);
        if (nation is null) return;
        _diplomacySelectedId = nation.Id;
        _diplomacyActionTarget.Text = nation.DisplayName;

        if (_diplomacyEraBadge is not null && _diplomacyEraLabel is not null)
        {
            var era = GeopoliticalCycle.CurrentEraRegime(_campaign);
            var eraName = Simulation.Loc.Get(EraDisplayKey(era));
            _diplomacyEraLabel.Text = $"{Simulation.Loc.Get("dyn.ui.global_era_label")}{DealOrForce.Simulation.Loc.Colon}{eraName}";
            _diplomacyEraLabel.AddThemeColorOverride("font_color", Ui.Colour(EraModalColorToken(era)));
            _diplomacyEraBadge.TooltipText = Ui.Tip(Simulation.Loc.Format("dyn.ui.era_tip_fmt", eraName));
        }

        // Repainting rows already marks the selected country.
        RebuildDiplomacyListLocked();
        MarkDiplomacySelection();
        var singlePane = SingleDiplomacyPane;
        if (singlePane)
        {
            var available = player is not null && player.Id != nation.Id && !observing;
            if (available != _diplomacyActionsAvailable) SetDiplomacyActionsAvailable(available);
            if (_diplomacyMobilePane == DiplomacyMobilePane.List) return;
        }
        var relPeek = player is not null && nation.Id != player.Id ? CampaignDiplomacy.Peek(_campaign, player.Id, nation.Id) : null;
        var truceUntil = relPeek?.TruceUntil ?? 0;
        var key = $"{player?.Id ?? -1}|{nation.Id}|{_campaign.ElapsedDays}|{_campaign.WarRevision}|{_campaign.MapRevision}|{truceUntil}|{_diplomacyPendingWarTarget}|{_diplomacyPendingPartitionTarget}|{_diplomacyDossierPage}|{observing}|{Loc.Language}";
        if (singlePane && _diplomacyMobilePane == DiplomacyMobilePane.Actions)
        {
            if (_diplomacyActionsKey == key) return;
            _diplomacyFitDirty = _diplomacyFitDirtyFull = true;
            RefreshDiplomacyActions(player, nation);
            _diplomacyActionsKey = key;
            return;
        }
        if (key == _diplomacyPageKey) return;
        _diplomacyPageKey = key;
        _diplomacyFitDirty = true;
        _diplomacyFitDirtyFull = true;
        var scrollY = _diplomacyDossierScroll.ScrollVertical;
        foreach (var child in _diplomacyDetailBody.GetChildren())
        {
            _diplomacyDetailBody.RemoveChild(child);
            child.QueueFree();
        }
        _diplomacyDossierScroll.SetDeferred(ScrollContainer.PropertyName.ScrollVertical, scrollY);

        Label Text(string words, int size, Color colour)
        {
            var label = RowLabel("", size, colour);
            label.Text = words;
            return label;
        }

        Label Giving(Label label)
        {
            label.ClipText = false;
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            return label;
        }

        // A recessed field with a caption, and a note on the caption's right when it has one.
        VBoxContainer Field(string caption, string aside = "", Color? asideColour = null)
        {
            var panel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true };
            panel.AddThemeStyleboxOverride("panel", WarInsetStyle(16, 12));
            AtlasSurfaceSkin.Attach(panel, AtlasSurfaceSkin.Level.Inset, "war.card");
            _diplomacyDetailBody.AddChild(panel);
            var stack = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true };
            stack.AddThemeConstantOverride("separation", 7);
            panel.AddChild(stack);
            var head = new HBoxContainer();
            head.AddThemeConstantOverride("separation", 10);
            head.AddChild(Giving(RowLabel(caption, 11, Ui.Colour("text.caption"))));
            if (aside.Length > 0)
            {
                var note = Text(aside, 13, asideColour ?? Ui.Colour("text.accent"));
                note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                note.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                note.HorizontalAlignment = HorizontalAlignment.Right;
                head.AddChild(note);
            }
            stack.AddChild(head);
            return stack;
        }

        WarBar Bar(float height, float width = 0f) => new()
        {
            CustomMinimumSize = new Vector2(width, height),
            SizeFlagsHorizontal = width > 0f ? SizeFlags.ShrinkCenter : SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            Track = Ui.Colour("war.track"),
            MarkerColour = Ui.Colour("war.front_line")
        };

        var ourColour = player is not null ? WarSideColour(player) : Ui.Colour("text.muted");
        var theirColour = WarSideColour(nation);
        var positive = Ui.Colour("state.positive");
        var negative = Ui.Colour("state.negative");
        var own = player is not null && nation.Id == player.Id;
        var canSee = own || observing || CanInspectNation(nation.Id);

        // ---- who they are, and what they think of us.
        RefreshDiplomacyDossierChrome(nation, canSee);
        var aside = _diplomacyDossierOpinion;
        ClearChildren(aside);
        aside.Visible = !own || !CompactDiplomacy || observing;
        Label Right(Label label)
        {
            label.HorizontalAlignment = HorizontalAlignment.Right;
            return label;
        }

        // What a society thinks and what it has got used to come after what a player opens this
        // page for - who is bound to whom, who is at war, what is between us. They used to open
        // the page, and the first thing a player read about their own country was that its
        // reputation "has not formed yet" and its habit of its institutions stood at 0%.
        void Society()
        {
            if (player is not null) AddSocialMemoryDiplomacy(nation, player, Field);
            if (_campaign.FeatureEnabled("national_courses") && nation.NationalCourse.Initialized)
                Field("National agenda", Tr(NationalCourseCatalog.Find(nation.NationalCourse.Dominant)?.Name ?? nation.NationalCourse.Dominant));
        }
        if (_diplomacyDossierPage == "Government")
        {
            var institutions = Field("Government");
            institutions.AddChild(BuildGrandStrategyLeaderHeader(nation, compact: false));
            CardRow(institutions, "Form of government", Tr(PoliticsCore.GovernmentOf(nation).Name),
                Tr(PoliticsCore.GovernmentOf(nation).Description));
            CardRow(institutions, "Ideology", Tr(PoliticsCore.IdeologyOf(nation).Name),
                Tr(PoliticsCore.IdeologyOf(nation).Description));
            CardRow(institutions, "State culture", StateIdentityWithShare(nation, false));
            CardRow(institutions, "State religion", StateIdentityWithShare(nation, true));
            foreach (var portfolio in Rulers.AllPortfolios)
                if (Rulers.ActiveMinister(nation, portfolio.Id) is { } min)
                    CardRow(institutions, portfolio.Name,
                        $"{Rulers.MinisterPersonName(nation, portfolio.Id)} ({Simulation.Loc.Format("{0} yrs", Rulers.MinisterPersonAge(_campaign, nation, portfolio.Id))}) · {Tr(min.Name)}");
            if (canSee) AddSpiritRows(Field("NATIONAL SPIRITS"), nation);
            var showGovActions = !own && player is not null && !observing;
            SetDiplomacyActionsAvailable(showGovActions);
            if (showGovActions && !singlePane) RefreshDiplomacyActions(player, nation);
            return;
        }
        if (player is null)
        {
            SetDiplomacyActionsAvailable(false);
            aside.AddChild(Right(RowLabel(Tr("shell.obs.badge_world"), 11, Ui.Colour("text.accent"))));
            if (_diplomacyDossierPage == "Overview")
                RefreshOwnDiplomacy(nation, Field, Text, Giving, Bar);
            else if (_diplomacyDossierPage == "Influence")
            {
                DiplomacyInfluenceSection.Populate(_diplomacyDetailBody, _campaign, null, nation, isOwn: false, observing: true,
                    Text, Field, ForceDiplomacyRefresh, () => FitDiplomacyComfort(), dedicatedPage: true);
            }
            else if (_diplomacyDossierPage == "Comparison")
            {
                var balance = Field("THE BALANCE OF POWER", Tr("obs.ui.diplomacy.compare_need_player"));
                var divisions = DivisionsByNation();
                var readouts = new HBoxContainer();
                readouts.AddThemeConstantOverride("separation", 18);
                balance.AddChild(readouts);
                foreach (var (caption, value) in new[]
                         {
                             ("GDP", Fmt.Money(nation.Gdp)),
                             ("Divisions", divisions.GetValueOrDefault(nation.Id).ToString("0.#")),
                             ("Population", Fmt.People(nation.Population)),
                             ("Stability", Fmt.Percent(nation.Stability))
                         })
                {
                    var readout = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                    readout.AddThemeConstantOverride("separation", 0);
                    readout.AddChild(RowLabel(caption, 10, Ui.Colour("text.caption"), upper: true));
                    readout.AddChild(Text(value, 20, Ui.Colour("text.bright")));
                    readouts.AddChild(readout);
                }
            }
            else if (_diplomacyDossierPage == "Relations")
            {
                AddWorldStanding(nation, Field, Text, Bar);
                var ties = Field("TIES");
                _diplomacyPactRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                _diplomacyPactRows.AddThemeConstantOverride("separation", 5);
                ties.AddChild(_diplomacyPactRows);
                var allies = AllianceSystem.AlliesOf(_campaign, nation);
                if (allies.Count > 0)
                {
                    var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 6);
                    _diplomacyPactRows.AddChild(row);
                    var label = Title(Tr("Allied to"), 13, Ui.Colour("text.body_soft"));
                    Fixed(label, 150); label.SizeFlagsVertical = SizeFlags.ShrinkBegin; row.AddChild(label);
                    row.AddChild(DiplomacyChips(allies, ""));
                }
                var subjects = SubjectSystem.SubjectsOf(_campaign, nation);
                if (subjects.Count > 0)
                {
                    var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 6);
                    _diplomacyPactRows.AddChild(row);
                    var label = Title(Tr("Subjects"), 13, Ui.Colour("text.body_soft"));
                    Fixed(label, 150); label.SizeFlagsVertical = SizeFlags.ShrinkBegin; row.AddChild(label);
                    row.AddChild(DiplomacyChips(subjects, ""));
                }
                if (_diplomacyPactRows.GetChildCount() == 0)
                    _diplomacyPactRows.AddChild(Text(Tr("obs.ui.diplomacy.no_world_ties"), 12, Ui.Colour("text.muted")));
                Society();
            }
            return;
        }
        if (own)
        {
            SetDiplomacyActionsAvailable(false);
            if (aside.Visible)
                aside.AddChild(Right(RowLabel(observing ? Tr("shell.obs.badge_world") : Tr("YOUR COUNTRY"), 11, Ui.Colour("text.accent"))));
            if (_diplomacyDossierPage == "Influence")
            {
                DiplomacyInfluenceSection.Populate(_diplomacyDetailBody, _campaign, player, nation, isOwn: true, observing: observing,
                    Text, Field, ForceDiplomacyRefresh, () => FitDiplomacyComfort(), dedicatedPage: true,
                    makeChips: (members, none, suffix) => DiplomacyChips(members, none, suffix), game: this);
                return;
            }
            RefreshOwnDiplomacy(player, Field, Text, Giving, Bar);
            DiplomacyInfluenceSection.Populate(_diplomacyDetailBody, _campaign, player, nation, isOwn: true, observing: observing,
                Text, Field, ForceDiplomacyRefresh, () => FitDiplomacyComfort(), dedicatedPage: false,
                makeChips: (members, none, suffix) => DiplomacyChips(members, none, suffix));
            Society();
            return;
        }
        SetDiplomacyActionsAvailable(!observing);

        var relation = CampaignDiplomacy.ReadOrNeutral(_campaign, player.Id, nation.Id);
        var opinionColour = relation.Opinion > 0 ? positive : relation.Opinion < 0 ? negative : Ui.Colour("text.body_soft");
        aside.AddChild(Right(RowLabel("THEIR OPINION OF US", 10, Ui.Colour("text.caption"))));
        aside.AddChild(Right(Text(relation.Opinion.ToString("+0;-0;0"), 28, opinionColour)));
        var mood = Bar(8, 160);
        mood.Magnitude(relation.Opinion / 100f, positive, negative);
        aside.AddChild(mood);
        var truceDaysRemaining = relation.TruceUntil > _campaign.ElapsedDays
            ? relation.TruceUntil - _campaign.ElapsedDays
            : 0;
        var stanceLabelText = relation.Stance == DiplomaticStance.Truce && truceDaysRemaining > 0
            ? Simulation.Loc.Format("shell.dip.badge_truce_fmt", truceDaysRemaining).ToUpperInvariant()
            : DiplomaticVocabulary.StanceName(relation.Stance).ToUpperInvariant();
        var stanceLbl = Right(Text(stanceLabelText, 11,
            relation.Stance switch
            {
                DiplomaticStance.Allied or DiplomaticStance.Friendly => positive,
                DiplomaticStance.Rival or DiplomaticStance.AtWar => negative,
                DiplomaticStance.Truce when truceDaysRemaining > 0 => Ui.Colour("state.info"),
                _ => Ui.Colour("text.caption")
            }));
        if (truceDaysRemaining > 0)
        {
            stanceLbl.MouseFilter = MouseFilterEnum.Pass;
            stanceLbl.TooltipText = Ui.Tip(Simulation.Loc.Format("dyn.ui.truce_tip_fmt", truceDaysRemaining, relation.TruceUntil));
        }
        aside.AddChild(stanceLbl);

        if (_diplomacyDossierPage == "Overview" || _diplomacyDossierPage == "Relations")
            AddDiplomacyDynamismField(player, nation, relation, truceDaysRemaining, Field, Text, Giving);

        // ---- what they are in: wars, blocs, backers, claims (DiplomacyStandingUI).
        if (_diplomacyDossierPage == "Overview")
        {
            DiplomacyInfluenceSection.Populate(_diplomacyDetailBody, _campaign, player, nation, isOwn: false, observing: observing, Text, Field, ForceDiplomacyRefresh, () => FitDiplomacyComfort());
            AddWorldStanding(nation, Field, Text, Bar);
        }

        if (_diplomacyDossierPage == "Influence")
        {
            DiplomacyInfluenceSection.Populate(_diplomacyDetailBody, _campaign, player, nation, isOwn: false, observing: observing, Text, Field, ForceDiplomacyRefresh, () => FitDiplomacyComfort(), dedicatedPage: true, game: this);
        }

        if (_diplomacyDossierPage == "Comparison")
        {
        // ---- the balance of power: a sentence, then each weight as a bar of ours against theirs.
        var mine = DiplomacyStrength(player);
        var theirs = DiplomacyStrength(nation);
        var ratio = theirs <= 0.0001f ? 99f : mine / theirs;
        var verdict = !canSee ? Tr("We cannot see enough of them to judge.") :
            ratio > 2.5f ? Tr("We are much stronger than them.") :
            ratio > 1.25f ? Tr("We are stronger than them.") :
            ratio > 0.8f ? Tr("We are evenly matched.") :
            ratio > 0.4f ? Tr("We are weaker than them.") :
            Tr("We are much weaker than them.");
        var balance = Field("THE BALANCE OF POWER", verdict);
        var sides = new HBoxContainer();
        sides.AddThemeConstantOverride("separation", 10);
        sides.AddChild(new Control { CustomMinimumSize = new Vector2(100, 0) });
        var ourName = Right(Text(player.DisplayName, 11, Ui.Colour("text.caption")));
        ourName.CustomMinimumSize = new Vector2(96, 0);
        ourName.ClipText = true;
        ourName.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        ourName.MaxLinesVisible = 3;
        ourName.Name = "DiplomacyComparisonPlayer";
        ourName.TooltipText = Ui.Tip(player.DisplayName);
        float lastPlayerComparisonWidth = -1;
        ourName.Resized += () =>
        {
            if (Math.Abs(ourName.Size.X - lastPlayerComparisonWidth) < .5f) return;
            lastPlayerComparisonWidth = ourName.Size.X;
            ReserveWrappedLabelLines(ourName);
        };
        sides.AddChild(ourName);
        sides.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        var theirName = Text(nation.DisplayName, 11, Ui.Colour("text.caption"));
        theirName.CustomMinimumSize = new Vector2(96, 0);
        theirName.ClipText = true;
        theirName.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        theirName.MaxLinesVisible = 3;
        theirName.Name = "DiplomacyComparisonCountry";
        float lastComparisonWidth = -1;
        theirName.Resized += () =>
        {
            if (Math.Abs(theirName.Size.X - lastComparisonWidth) < .5f) return;
            lastComparisonWidth = theirName.Size.X;
            ReserveWrappedLabelLines(theirName);
        };
        theirName.TooltipText = Ui.Tip(nation.DisplayName);
        sides.AddChild(theirName);
        balance.AddChild(sides);
        // Measure only after attachment: the UI's inherited font is unavailable off-tree.
        ReserveWrappedLabelLines(theirName);
        ReserveWrappedLabelLines(ourName);

        var divisions = DivisionsByNation();
        void Weigh(string caption, float ours, float others, string ourText, string theirText)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 10);
            var label = Text(Tr(caption), 13, Ui.Colour("text.body_soft"));
            label.CustomMinimumSize = new Vector2(100, 0);
            row.AddChild(label);
            var us = Right(Text(ourText, 13, Ui.Colour(!canSee || ours >= others ? "text.bright" : "text.muted")));
            us.CustomMinimumSize = new Vector2(96, 0);
            row.AddChild(us);
            var bar = Bar(10);
            if (canSee && ours + others > 0f)
                bar.Shares((ours / (ours + others), ourColour), (others / (ours + others), theirColour));
            bar.CentreTick = true;
            row.AddChild(bar);
            var them = Text(canSee ? theirText : "?", 13, Ui.Colour(canSee && others > ours ? "text.bright" : "text.muted"));
            them.CustomMinimumSize = new Vector2(96, 0);
            row.AddChild(them);
            balance.AddChild(row);
        }
        Weigh("GDP", (float)player.Gdp, (float)nation.Gdp, Fmt.Money(player.Gdp), Fmt.Money(nation.Gdp));
        Weigh("Divisions", divisions.GetValueOrDefault(player.Id), divisions.GetValueOrDefault(nation.Id),
            divisions.GetValueOrDefault(player.Id).ToString("0.#"), divisions.GetValueOrDefault(nation.Id).ToString("0.#"));
        Weigh("Population", player.Population, nation.Population, Fmt.People(player.Population), Fmt.People(nation.Population));
        Weigh("Stability", player.Stability, nation.Stability, Fmt.Percent(player.Stability), Fmt.Percent(nation.Stability));
        }

        if (_diplomacyDossierPage == "Relations")
        {
        Simulation.OpinionSystem.Explain(_campaign, relation);
        // ---- the opinion, and what it is made of.
        var drivers = relation.OpinionDrivers.Entries
            .OrderByDescending(item => Math.Abs(item.Value))
            .Take(8)
            .ToList();
        var reasons = Field("WHAT THEIR OPINION IS MADE OF",
            Simulation.Loc.Format("Their opinion of us: {0:+0;-0;0}", relation.Opinion), opinionColour);
        if (drivers.Count == 0)
            reasons.AddChild(Text(Tr("Nothing in particular: they have no reason to think of us either way."), 12, Ui.Colour("text.muted")));
        var largest = drivers.Count == 0 ? 1f : Math.Max(1f, drivers.Max(item => Math.Abs((float)item.Value)));
        foreach (var entry in drivers)
        {
            var value = (float)entry.Value;
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 10);
            row.AddChild(Giving(Text(TranslateOpinionDriver(entry.Source), 12, Ui.Colour("text.body_soft"))));
            var bar = Bar(8, 120);
            bar.Lean(value / largest, positive, negative);
            row.AddChild(bar);
            var figure = Right(Text(value.ToString("+0.0;-0.0;0.0"), 12, value >= 0f ? positive : negative));
            figure.CustomMinimumSize = new Vector2(46, 0);
            row.AddChild(figure);
            reasons.AddChild(row);
        }
        }

        // ---- the war, if there is one: the same bar as on the Wars screen, our side on the left.
        var war = DiplomaticPeaceWar(nation);
        if (war is not null)
        {
            var attacking = war.IsAttacking(player.Id);
            var score = attacking ? war.WarScore : -war.WarScore;
            var front = Field("AT WAR", WarNames.Of(_campaign, war), negative);
            var tug = Bar(18);
            tug.Name = "DiplomacyPlayerScoreBar" + war.Id;
            tug.Tug(Mathf.Clamp(score / WarLedgerBarScale, -1f, 1f), ourColour, theirColour);
            front.AddChild(tug);
            var line = new HBoxContainer();
            line.AddThemeConstantOverride("separation", 10);
            line.AddChild(Giving(Text(Simulation.Loc.Format("War score {0} for us · {1} lost on our side, {2} on theirs",
                score.ToString("+0.0;-0.0;0.0"),
                Fmt.People(attacking ? war.AttackerLosses : war.DefenderLosses),
                Fmt.People(attacking ? war.DefenderLosses : war.AttackerLosses)), 12, Ui.Colour("text.body_soft"))));
            var warId = war.Id;
            line.AddChild(ActionButton("Open the war's page", () => OpenWarPage(warId), 190, 28));
            front.AddChild(line);
        }

        // ---- every tie between us, and what their trade is worth.
        if (_diplomacyDossierPage == "Relations")
        {
            DiplomacyInfluenceSection.Populate(_diplomacyDetailBody, _campaign, player, nation, isOwn: false, observing: observing, Text, Field, ForceDiplomacyRefresh, () => FitDiplomacyComfort());
            var ties = Field("TIES");
            _diplomacyPactRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            _diplomacyPactRows.AddThemeConstantOverride("separation", 5);
            ties.AddChild(_diplomacyPactRows);
            RefreshDiplomacyPacts(player, nation, relation, war is not null);
            if (_diplomacyPactRows.GetChildCount() == 0)
                _diplomacyPactRows.AddChild(Text(Tr("No treaty, no tie and no trade between us."), 12, Ui.Colour("text.muted")));

            Society();
        }
        if (!singlePane) RefreshDiplomacyActions(player, nation);
    }

    /// <summary>
    /// The player's own page: where the country stands in the world rather than against one
    /// other country - its figures, who it is bound to, the wars it is in, and who thinks well
    /// and ill of it, each of them a click away.
    /// </summary>
    private void RefreshOwnDiplomacy(Nation player,
        Func<string, string, Color?, VBoxContainer> field,
        Func<string, int, Color, Label> text,
        Func<Label, Label> giving,
        Func<float, float, WarBar> bar)
    {
        var divisions = DivisionsByNation();
        var standing = field("YOUR STANDING", "", null);
        var readouts = new HBoxContainer();
        readouts.AddThemeConstantOverride("separation", 18);
        standing.AddChild(readouts);
        foreach (var (caption, value) in new[]
                 {
                     ("GDP", Fmt.Money(player.Gdp)),
                     ("Divisions", divisions.GetValueOrDefault(player.Id).ToString("0.#")),
                     ("Population", Fmt.People(player.Population)),
                     ("Stability", Fmt.Percent(player.Stability))
                 })
        {
            var readout = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            readout.AddThemeConstantOverride("separation", 0);
            readout.AddChild(RowLabel(caption, 10, Ui.Colour("text.caption"), upper: true));
            readout.AddChild(text(value, 20, Ui.Colour("text.bright")));
            readouts.AddChild(readout);
        }

        AddWorldStanding(player, field, text, bar);

        // Who thinks well and ill of us, five each - the people to call on and the people to watch.
        var opinions = _campaign.Nations
            .Where(other => other.Id != player.Id && other.Population > 0)
            .Select(other => (Nation: other, Opinion: CampaignDiplomacy.Peek(_campaign, player.Id, other.Id)?.Opinion ?? 0))
            .ToList();
        var friends = opinions.Where(item => item.Opinion > 0).OrderByDescending(item => item.Opinion).Take(6).ToList();
        var critics = opinions.Where(item => item.Opinion < 0).OrderBy(item => item.Opinion).Take(6).ToList();
        var opinion = friends.ToDictionary(item => item.Nation.Id, item => item.Opinion);
        foreach (var item in critics) opinion[item.Nation.Id] = item.Opinion;
        string Says(Nation other) => "  " + opinion.GetValueOrDefault(other.Id).ToString("+0;-0;0");
        field("WHO THINKS WELL OF US", "", null)
            .AddChild(DiplomacyChips(friends.Select(item => item.Nation), Tr("Nobody in particular."), Says));
        field("WHO THINKS ILL OF US", "", null)
            .AddChild(DiplomacyChips(critics.Select(item => item.Nation), Tr("Nobody in particular."), Says));
    }

    /// <summary>
    /// One number that answers "could we take them". GDP for the weight of the country,
    /// divisions for the weight of the army, population for the weight left to draw on.
    /// Deliberately coarse: the sentence at the top of the page is an opening position,
    /// not a verdict.
    /// </summary>
    private static float DiplomacyStrength(Nation nation) =>
        (float)(nation.Gdp / 1_000_000_000_000.0) * 1.5f + nation.Population / 100_000_000f;

    private Dictionary<int, float> DivisionsByNation()
    {
        var table = new Dictionary<int, float>();
        foreach (var army in _campaign.Armies)
            table[army.NationId] = table.GetValueOrDefault(army.NationId) + army.Divisions;
        return table;
    }

    private void RefreshDiplomacyPacts(Nation player, Nation nation, DiplomaticRelation relation, bool atWar) =>
        DiplomacyDossierHelpers.PopulatePacts(_campaign, player, nation, relation, ObserverUiRules.IsObserving(_campaign, _observerMode),
            _diplomacyPactRows, (t, s, c) => Title(t, s, c), Fixed, ActionButton, WrappedUltimatumText,
            (m, n) => DiplomacyChips(m, n), ForceDiplomacyRefresh);

    // ------------------------------------------------------------------ the actions

    private void RefreshDiplomacyActions(Nation player, Nation nation)
    {
        if (player is null || _observerMode) return;
        RefreshAgreementButtons(nation, _diplomacyTradeButton, _diplomacyPactButton, _diplomacyAidButton, _diplomacyEmbargoButton);
        RefreshDiplomaticActButtons(nation);
        RefreshAssistanceAction(nation);
        RefreshArmsRequestAction(nation);
        RefreshSubmissionButtons(nation, _diplomacySubmissionActions, _diplomacySubmissionButtons);
        RefreshDiplomaticPeaceButton(_diplomacyPeaceButton, nation);
        RefreshIntelNetworkAction(player, nation);
        _diplomacyWarButton.Visible = !_diplomacyPeaceButton.Visible;
        var relation = CampaignDiplomacy.ReadOrNeutral(_campaign, player.Id, nation.Id);
        var cooldown = _campaign.ElapsedDays - relation.LastActionDay < 14;
        RefreshOutreachButton(_diplomacyImproveButton, nation);
        _diplomacyDenounceButton.Disabled = cooldown;

        if (relation.Stance == DiplomaticStance.Allied)
        {
            _diplomacyAllianceButton.Text = Tr("Break alliance");
            _diplomacyAllianceButton.Disabled = false;
            _diplomacyAllianceButton.TooltipText = Ui.Tip(Tr("Walk out. They remember it, and so does everybody watching."));
        }
        else if (AllianceSystem.OfferedTo(_campaign, player) is { } waiting && waiting.Id == nation.Id)
        {
            _diplomacyAllianceButton.Text = Tr("Accept alliance");
            _diplomacyAllianceButton.Disabled = false;
            _diplomacyAllianceButton.TooltipText = Ui.Tip(Tr("They asked. Accepting binds you to their wars and them to yours."));
        }
        else
        {
            _diplomacyAllianceButton.Text = Tr("Propose alliance");
            var can = AllianceSystem.CanPropose(_campaign, player, nation, out var refusal, preview: true);
            _diplomacyAllianceButton.Disabled = !can;
            _diplomacyAllianceButton.TooltipText = AllianceProposalTooltip(nation);
        }

        var guaranteed = relation.GuaranteedBy(player.Id);
        var asked = Guarantee.RequesterTo(_campaign, player) is { } asking && asking.Id == nation.Id;
        _diplomacyGuaranteeButton.Text = guaranteed
            ? Tr("Withdraw guarantee")
            : asked ? Tr("Grant guarantee") : Tr("Guarantee");
        _diplomacyGuaranteeButton.Disabled = relation.Stance == DiplomaticStance.AtWar;
        _diplomacyGuaranteeButton.TooltipText = Ui.Tip(guaranteed
            ? Tr("Take back the promise. They will notice.")
            : asked
                ? Tr("They have asked you to stand behind them. Answering here is a yes.")
                : Tr("Promise to fight for them if they are attacked. It costs nothing until it costs everything."));
        RefreshGuaranteeRequestButton(_diplomacyGuaranteeRequestButton, nation);

        var canDeclare = CampaignDiplomacy.CanDeclareWar(_campaign, player.Id, nation.Id, out var reason);
        _diplomacyWarButton.Disabled = !canDeclare;
        if (!canDeclare) _diplomacyWarButton.TooltipText = Ui.Tip(reason);
        _diplomacyWarButton.Text = Tr("Declare war");
        if (canDeclare) _diplomacyWarButton.TooltipText = Ui.Tip(Tr("Review allies and intervention risks before declaring war."));

        _diplomacyUltimatumButton.Disabled = !canDeclare || nation.IsHuman;
        _diplomacyUltimatumButton.TooltipText = Ui.Tip(!canDeclare ? reason : nation.IsHuman
            ? Tr("Human-controlled countries cannot be forced to answer automatically.")
            : Tr("Compose territorial, financial and treaty demands. Review before sending."));
        StyleButton(_diplomacyUltimatumButton, false);
        _diplomacyUltimatumButton.Text = Tr("Issue ultimatum");
        RefreshPartitionButton(player, nation);
        var canDeal = Ultimatum.CanNegotiateDeal(_campaign, player, nation, out var dealRefusal);
        _diplomacyDealButton.Disabled = !canDeal;
        _diplomacyDealButton.TooltipText = Ui.Tip(!canDeal ? dealRefusal : nation.IsHuman
            ? Tr("Send an offer to this player's inbox. They must explicitly accept; nothing is signed automatically.")
            : Tr("Compose a peaceful exchange of cash, treaties or regions. Review before sending."));

        _diplomacySubjectActions.Visible = nation.AnswersTo(player.Id);
        if (_diplomacySubjectActions.Visible)
        {
            var may = SubjectSystem.MayAnnex(_campaign, player, nation, out var why);
            _diplomacyIntegrateButton.Disabled = !may;
            _diplomacyIntegrateButton.TooltipText = Ui.Tip(may
                ? Tr("Take it into your country. Its regions become yours.")
                : why);
        }
        FilterDiplomacyActions();
        FitNegotiationTypography(_diplomacyLayer, full: false);
    }

    private Nation DiplomacyTarget()
    {
        if (_campaign?.Player is null) return null;
        return _campaign.Nations.Find(candidate => candidate.Id == _diplomacySelectedId);
    }

    private bool ValidDiplomacyTarget()
    {
        if (ObserverUiRules.IsObserving(_campaign, _observerMode)) return false;
        var target = DiplomacyTarget();
        return target is not null && target != _campaign.Player;
    }

    private void ImproveDiplomacyRelations()
    {
        if (!ValidDiplomacyTarget()) return;
        var target = DiplomacyTarget();
        var feedback = SendOrRecallDiplomaticMission(target);
        _diplomacyPendingWarTarget = -1;
        if (_diplomacyFeedback is not null) _diplomacyFeedback.Text = feedback;
        if (_mapDiplomacyFeedback is not null) _mapDiplomacyFeedback.Text = feedback;
        ForceDiplomacyRefresh();
    }

    private void DenounceDiplomacyTarget()
    {
        if (!ValidDiplomacyTarget()) return;
        var target = DiplomacyTarget();
        var relation = CampaignDiplomacy.Get(_campaign, _campaign.Player.Id, target.Id);
        var before = relation.Opinion;
        _campaign.Commands.Enqueue(new DenounceCommand { IssuerId = _campaign.Player.Id, TargetId = target.Id });
        _campaign.Commands.ApplyAll(_campaign);
        _diplomacyPendingWarTarget = -1;
        _diplomacyFeedback.Text = relation.Opinion < before
            ? Simulation.Loc.Format("Denunciation issued: their opinion of us is {0:+0;-0;0}.", relation.Opinion)
            : Tr("Diplomatic action is still on cooldown.");
        ForceDiplomacyRefresh();
    }

    private void ToggleDiplomacyAlliance()
    {
        if (!ValidDiplomacyTarget()) return;
        var player = _campaign.Player;
        var target = DiplomacyTarget();
        var relation = CampaignDiplomacy.ReadOrNeutral(_campaign, player.Id, target.Id);

        if (relation.Stance == DiplomaticStance.Allied)
        {
            _campaign.Commands.Enqueue(new BreakAllianceCommand { IssuerId = player.Id, TargetId = target.Id });
            _campaign.Commands.ApplyAll(_campaign);
            _diplomacyFeedback.Text = Simulation.Loc.Format("Left the alliance with {0}.", target.DisplayName);
        }
        else if (AllianceSystem.OfferedTo(_campaign, player) is { } waiting && waiting.Id == target.Id)
        {
            _campaign.Commands.Enqueue(new AnswerAllianceCommand { IssuerId = player.Id, Accept = true });
            _campaign.Commands.ApplyAll(_campaign);
            _diplomacyFeedback.Text = Simulation.Loc.Format("Allied with {0}.", target.DisplayName);
        }
        else if (!AllianceSystem.CanPropose(_campaign, player, target, out var refusal, preview: true))
        {
            _diplomacyFeedback.Text = refusal;
        }
        else
        {
            OpenAllianceProposalReview(target);
            return;
        }
        ForceDiplomacyRefresh();
    }

    private void ToggleDiplomacyGuarantee()
    {
        if (!ValidDiplomacyTarget()) return;
        var target = DiplomacyTarget();
        var relation = CampaignDiplomacy.Get(_campaign, _campaign.Player.Id, target.Id);
        var on = !relation.GuaranteedBy(_campaign.Player.Id);
        _campaign.Commands.Enqueue(new GuaranteeCommand
        {
            IssuerId = _campaign.Player.Id,
            TargetId = target.Id,
            Guarantee = on
        });
        _campaign.Commands.ApplyAll(_campaign);
        _diplomacyFeedback.Text = relation.GuaranteedBy(_campaign.Player.Id)
            ? Simulation.Loc.Format("You guarantee {0}.", target.DisplayName)
            : Simulation.Loc.Format("You no longer guarantee {0}.", target.DisplayName);
        ForceDiplomacyRefresh();
    }

    private void ConfirmOrDeclareDiplomacyWar()
    {
        if (!ValidDiplomacyTarget()) return;
        var target = DiplomacyTarget();
        OpenWarDeclaration(target, _selectedState?.NationMapIndex == target.MapIndex ? _selectedState.MapIndex : -1);
    }

    private void ConfirmOrIssueUltimatum() => OpenUltimatumComposer(DiplomacyTarget());

    /// <summary>
    /// The player's half of the instrument the computer has always had
    /// (AiStatecraft.TryCoordinatePartition): the same question, about a victim the player picked
    /// on this screen, answered by the same allies on the same die - and it says who would join,
    /// and for what, before anything is sent.
    /// </summary>
    private void RefreshPartitionButton(Nation player, Nation nation)
    {
        _diplomacyPartitionButton.Visible = _campaign.Defines.AiMayCoordinatePartitions && nation != player;
        if (!_diplomacyPartitionButton.Visible) return;
        var confirming = _diplomacyPendingPartitionTarget == nation.Id;
        var ready = PartitionCoordination.Project(_campaign, player, nation, out var takers, out var refusal);
        if (!ready && confirming) _diplomacyPendingPartitionTarget = -1;
        _diplomacyPartitionButton.Text = confirming
            ? Simulation.Loc.Format("CONFIRM THE DIVISION ({0} demands)", takers.Count)
            : Tr("Divide them with allies");
        _diplomacyPartitionButton.Disabled = !ready;
        if (!ready)
        {
            _diplomacyPartitionButton.TooltipText = Ui.Tip(refusal);
        }
        else
        {
            var names = string.Join(", ", takers.Take(4).Select(taker => taker.DisplayName));
            if (takers.Count > 4) names += ", …";
            _diplomacyPartitionButton.TooltipText = Ui.Tip(confirming
                ? Simulation.Loc.Format("{0} government(s) demand their slices the same day: {1}.",
                    takers.Count, names)
                : Simulation.Loc.Format("They would be divided by {0} government(s): {1}.",
                    takers.Count, names));
        }
        StyleButton(_diplomacyPartitionButton, confirming);
    }

    private void ConfirmOrProposePartition() => ConfirmOrProposePartition(DiplomacyTarget(), _diplomacyFeedback);

    private void ConfirmOrProposePartition(Nation target, Label feedback)
    {
        if (target is null || _campaign?.Player is null) return;
        var player = _campaign.Player;
        if (!PartitionCoordination.Project(_campaign, player, target, out var takers, out var refusal))
        {
            feedback.Text = refusal;
            _diplomacyPendingPartitionTarget = -1;
            ForceDiplomacyRefresh();
            return;
        }
        if (_diplomacyPendingPartitionTarget != target.Id)
        {
            _diplomacyPendingPartitionTarget = target.Id;
            feedback.Text = Simulation.Loc.Format(
                "Click again to divide {0}: {1} demands will go out the same day.",
                target.DisplayName, takers.Count);
            ForceDiplomacyRefresh();
            return;
        }
        var command = new ProposePartitionCommand { IssuerId = player.Id, VictimId = target.Id };
        _campaign.Commands.Enqueue(command);
        _campaign.Commands.ApplyAll(_campaign);
        _diplomacyPendingPartitionTarget = -1;
        feedback.Text = command.Note;
        if (command.Coordinated) PlayStrategicCue("war_declared");
        ForceDiplomacyRefresh();
    }

    internal static void AddShellOverviewDynamismPills(ShellContext ctx, VBoxContainer dipStrip, Campaign world, Nation nation, bool isOwn) =>
        DiplomacyDossierHelpers.AddShellOverviewDynamismPills(ctx, dipStrip, world, nation, isOwn);

    internal static void AppendShellDiplomacyDynamismCard(ShellContext ctx, VBoxContainer bodyRows, Campaign world, Nation nation, bool isOwn) =>
        DiplomacyDossierHelpers.AppendShellDiplomacyDynamismCard(ctx, bodyRows, world, nation, isOwn);

    internal static string EraDisplayKey(GlobalEraRegime era) => DiplomacyDossierHelpers.EraDisplayKey(era);
    private static string EraModalColorToken(GlobalEraRegime era) => DiplomacyDossierHelpers.EraModalColorToken(era);

    internal static int CountLostHomeland(Campaign world, Nation claimant, Nation holder, out string sampleNames) =>
        DiplomacyDossierHelpers.CountLostHomeland(world, claimant, holder, out sampleNames);

    private void AddDiplomacyDynamismField(
        Nation player, Nation nation, DiplomaticRelation relation, int truceDaysRemaining,
        Func<string, string, Color?, VBoxContainer> field, Func<string, int, Color, Label> text, Func<Label, Label> giving) =>
        DiplomacyDossierHelpers.AddDiplomacyDynamismField(_campaign, player, nation, relation, truceDaysRemaining, field, text, giving);

    private void ConfirmOrProposeDeal()
    {
        if (!ValidDiplomacyTarget()) return;
        var target = DiplomacyTarget();
        if (!Ultimatum.CanNegotiateDeal(_campaign, _campaign.Player, target, out var reason))
        { _diplomacyFeedback.Text = reason; return; }
        OpenDealComposer(target);
    }

    private void IssueSelectedUltimatum(Nation target, Label feedback) => OpenUltimatumComposer(target);

    private void ReleaseDiplomacySubject()
    {
        if (_campaign?.Player is null || !ValidDiplomacyTarget()) return;
        var target = DiplomacyTarget();
        if (!target.AnswersTo(_campaign.Player.Id)) return;
        SubjectSystem.Release(_campaign, target);
        _diplomacyFeedback.Text = Simulation.Loc.Format("{0} answers to nobody now.", target.DisplayName);
        ForceDiplomacyRefresh();
        Refresh();
    }

    private void IntegrateDiplomacySubject()
    {
        if (_campaign?.Player is null || !ValidDiplomacyTarget()) return;
        var target = DiplomacyTarget();
        var name = target.DisplayName;
        if (!SubjectSystem.Annex(_campaign, _campaign.Player, target, out var refusal))
        {
            _diplomacyFeedback.Text = refusal;
            return;
        }
        _diplomacySelectedId = _campaign.Player.Id;
        _diplomacyFeedback.Text = Simulation.Loc.Format("{0} is part of your country now.", name);
        ForceDiplomacyRefresh();
        Refresh();
    }
}
