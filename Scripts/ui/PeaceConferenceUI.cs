using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The peace conference: a map you draw the settlement on, and a bill that adds up.
///
/// The fixed terms are a menu, and a menu can only offer the peaces somebody thought of in
/// advance. This is the other half - you paint the ground you mean to keep, straight onto
/// the map, with the same drag a battle plan uses. Every province you claim is priced
/// against the war score the war is actually worth, and the map redraws in your colours as
/// you go, so what you are looking at is the border you are proposing rather than a list
/// describing one.
///
/// Clicking works as well as dragging, and a region in the ledger takes or gives back the
/// whole region at once, because painting twenty provinces one at a time is not a feature.
/// </summary>
public partial class DealOrForceGame
{
    private Control _peaceLayer = null!;
    private Label _peaceTitle = null!;
    private Label _peaceBudget = null!;
    private Label _peaceBorderNote = null!;
    private Label _peaceOutcomeNote = null!;
    private Button _peaceOutcomeToggle = null!;
    private bool _peaceOutcomeExpanded;
    private Label _peaceVerdict = null!;
    private VBoxContainer _peaceLedgerRows = null!;
    private VBoxContainer _peaceOfferStateRows = null!;
    private Label _peaceOfferSummary = null!;
    private Label _peaceHint = null!;
    private Label _peaceLegend = null!;
    private OptionButton _peaceBeneficiaryPicker;
    private Label _peaceBeneficiaryNote;
    private int _peacePriceRecipient = -1;
    private readonly Dictionary<string, Button> _peaceTermButtons = new();
    private Button _peaceBrushButton;
    private Button _peaceFrameButton;
    private Button _peaceMapButton;
    private bool _peaceFraming;
    private bool _peaceMapPan;
    private Platform.TouchTapMode? _peaceSavedTouchMode;
    private PeaceDemand _peaceDemand;
    private PeaceLedger _peaceLedgerModel;
    private Button _conferenceWhitePeaceButton;
    private Button _conferenceProposeButton;
    private StrategicWar _peaceWar;
    private readonly HashSet<ushort> _peaceClaimableOwners = new();

    /// <summary>
    /// The war whose page the player left to come here, so the Leave button puts them back.
    ///
    /// The conference is drawn on the map: you claim ground by dragging across provinces.
    /// The war ledger is a full-screen page, so opening the table from it left the table
    /// asking for a stroke the player physically could not make. Whatever screen sent the
    /// player here stands aside while they negotiate, and is put back exactly as it was.
    /// </summary>
    private int _peaceReturnsToWar = -1;

    /// <summary>
    /// The country a separate peace at this table takes out of the war, or -1 for a peace that ends the
    /// whole war. The same table, the same brush and the same terms (SeparatePeace.SignWritten); what
    /// changes is whose ground may be drawn on, who receives it, and the figures the bill is read against.
    /// </summary>
    private int _peaceSeparateMember = -1;
    private bool PeaceIsSeparate => _peaceSeparateMember >= 0;
    private Label _peaceLeverageCaption, _peaceDemandCaption;

    private void BuildPeaceConference()
    {
        _peaceLayer = FullLayer("PeaceConference");
        _peaceLayer.Visible = false;
        _peaceLayer.MouseFilter = MouseFilterEnum.Ignore;
        AddChild(_peaceLayer);

        var panel = TexturedPanel(_peaceLayer);
        panel.Name = "PeaceWorkspacePanel";
        _peaceWorkspacePanel = panel;
        Ui.Place(panel, "hud.peace_panel");
        panel.GrowHorizontal = GrowDirection.Begin;

        var shell = PanelRows(panel, 20, 16, 8);
        var leave = ActionButton("×", ClosePeaceConference, 36, 32);
        leave.Name = "ConferenceLeave";
        leave.TooltipText = Ui.Tip(Tr("Walk away from the table. The war continues."));
        var peaceHead = ScreenHeader(shell, "Peace conference", "", right: new Control[] { leave });
        _peaceTitle = HeaderTitle(peaceHead);
        _peaceTitle.AddThemeFontSizeOverride("font_size", Ui.Text(22));

        _peaceRecipientRow = new GridContainer { Name = "PeaceRecipientRow", Columns = 1 };
        _peaceRecipientRow.AddThemeConstantOverride("h_separation", 10);
        _peaceRecipientRow.AddThemeConstantOverride("v_separation", 4);
        shell.AddChild(_peaceRecipientRow);
        var recipientLabel = Title("Peace beneficiary", 12, Ui.Colour("text.caption"));
        recipientLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        recipientLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _peaceRecipientRow.AddChild(recipientLabel);
        _peaceBeneficiaryPicker = new OptionButton { Name = "PeaceBeneficiary", FitToLongestItem = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 34),
            ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        _peaceBeneficiaryPicker.ItemSelected += index =>
        {
            if (_peaceDemand is null) return;
            var chosen = _peaceBeneficiaryPicker.GetItemId((int)index);
            _peaceDemand.BeneficiaryId = chosen == _peaceDemand.ProposerId ? -1 : chosen;
            RefreshPeaceConference();
        };
        _peaceRecipientRow.AddChild(_peaceBeneficiaryPicker);
        BuildPeaceWorkspaceTabs(shell);
        var body = new ScrollContainer { Name = "PeaceBodyScroll", SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto, FollowFocus = true,
            MouseForcePassScrollEvents = false };
        shell.AddChild(body);
        var rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 8);
        body.AddChild(rows);
        _peaceTerritoryPage = rows;
        _peaceBeneficiaryNote = Title("", 12, Ui.Colour("text.body_soft"));
        _peaceBeneficiaryNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        rows.AddChild(_peaceBeneficiaryNote);

        _peaceBorderNote = Title("", 12, Ui.Colour("text.faint"));
        _peaceBorderNote.Name = "PeaceBorderNote";
        _peaceBorderNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        rows.AddChild(_peaceBorderNote);

        // Two tools, the way a unit selection has two: a brush that goes province by province
        // along a border, and a frame that takes or gives back everything inside a rectangle.
        // The frame used to exist only as Shift held during a drag, mentioned once in the hint,
        // which is as good as not existing.
        var tools = new HBoxContainer();
        tools.AddThemeConstantOverride("separation", 6);
        rows.AddChild(tools);
        var isTouchPeace = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        _peaceBrushButton = ActionButton("Brush", () => SetPeaceFraming(false), isTouchPeace ? 0 : 120, isTouchPeace ? 34 : 32);
        Tip(_peaceBrushButton, PeaceBrushTooltip());
        if (isTouchPeace) _peaceBrushButton.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        tools.AddChild(_peaceBrushButton);
        _peaceFrameButton = ActionButton("Frame", () => SetPeaceFraming(true), isTouchPeace ? 0 : 120, isTouchPeace ? 34 : 32);
        Tip(_peaceFrameButton, PeaceFrameTooltip());
        if (isTouchPeace) _peaceFrameButton.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        tools.AddChild(_peaceFrameButton);
        if (isTouchPeace)
        {
            _peaceMapButton = ActionButton("mobile.mode.pan.short", () => SetPeaceMapPan(true), 0, 34);
            Tip(_peaceMapButton, Tr("mobile.mode.pan.tip"));
            _peaceMapButton.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            tools.AddChild(_peaceMapButton);
        }

        var claims = new HBoxContainer();
        claims.AddThemeConstantOverride("separation", 6); rows.AddChild(claims);
        var clear = ActionButton("Clear", ClearPeaceDemand, 0, 34);
        clear.Name = "ConferenceClear";
        clear.TooltipText = Ui.Tip(Tr("Drop every claim and start the settlement again."));
        var occupied = ActionButton("Claim held", ClaimOccupiedGround, 0, 34);
        occupied.Name = "ConferenceClaimHeld";
        occupied.TooltipText = Ui.Tip(Tr("Claim every province you currently occupy. The cheapest demand there is."));
        foreach (var button in new[] { clear, occupied, CreatePeaceConferenceAnnexButton() })
        {
            button.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            claims.AddChild(button);
        }

        _peaceHint = Title(
            Platform.PlatformProfile.Current.IsTouchPrimary
                ? "mobile.override.peace_controls"
                : "LMB: claim · RMB: release · Shift: frame · WASD / MMB: move map",
            12, Ui.Colour("text.faint"));
        _peaceHint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        rows.AddChild(_peaceHint);

        // The one thing a settlement map has to say, and the thing this one used not to:
        // holding a province and owning it are different, and a treaty is written about the
        // second. Occupied ground kept its owner's colour under the occupier's stripes so
        // the border being proposed reads as a proposal rather than as the front line.
        _peaceLegend = Title(
            "Striped ground is theirs and you are only standing on it · " +
            "solid in your colour is what this treaty would sign over · " +
            "nothing changes ownership until they accept",
            12, Ui.Colour("text.faint"));
        _peaceLegend.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        rows.AddChild(_peaceLegend);

        SectionRule(rows, "TERRITORY DEMANDED");
        _peaceLedgerRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _peaceLedgerRows.AddThemeConstantOverride("separation", 2);
        rows.AddChild(_peaceLedgerRows);

        var treatyRows = new VBoxContainer { Name = "PeaceTreatyPage", Visible = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill };
        treatyRows.AddThemeConstantOverride("separation", 8);
        // One scroll viewport, two pages. Hidden pages must not reserve minimum height.
        body.RemoveChild(rows);
        var pages = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        body.AddChild(pages);
        // One result above both pages, including concessions edited on the terms page.
        _peaceOutcomeNote = Title("", 13, Ui.Colour("text.bright"));
        _peaceOutcomeNote.Name = "PeaceOutcome";
        _peaceOutcomeNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _peaceOutcomeNote.AddThemeConstantOverride("line_spacing", 0);
        pages.AddChild(_peaceOutcomeNote);
        _peaceOutcomeToggle = ActionButton("peace.outcome.expand", () =>
        {
            _peaceOutcomeExpanded = !_peaceOutcomeExpanded;
            RefreshPeaceConference();
        }, 0, 34);
        _peaceOutcomeToggle.Name = "PeaceOutcomeToggle";
        pages.AddChild(_peaceOutcomeToggle);
        pages.AddChild(rows); pages.AddChild(treatyRows);
        _peaceTreatyPage = treatyRows;
        var bilateral = new GridContainer { Name = "PeaceBilateralGrid", Columns = 2,
            SizeFlagsHorizontal = SizeFlags.ExpandFill };
        bilateral.AddThemeConstantOverride("h_separation", 10);
        bilateral.AddThemeConstantOverride("v_separation", 6);
        treatyRows.AddChild(bilateral);

        var demandsCol = new VBoxContainer { Name = "PeaceDemandsColumn",
            SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true };
        demandsCol.AddThemeConstantOverride("separation", 4);
        bilateral.AddChild(demandsCol);
        PeaceTermsHeading(demandsCol, "PeaceDemandHeading", "peace.bilateral.ui.we_demand");
        var terms = new VBoxContainer { Name = "PeaceTermsList", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        terms.AddThemeConstantOverride("separation", 3);
        demandsCol.AddChild(terms);
        AddPeaceTerm(terms, "reparations", "Reparations",
            "An indemnity scaled to what their economy can still bear.");
        AddPeaceTerm(terms, "trade", "Trade concessions",
            "A bilateral trade agreement they did not want to sign.");
        AddPeaceTerm(terms, "demilitarise", "Demilitarise them",
            "Their surviving formations give up equipment and cohesion.");
        AddPeaceTerm(terms, "humiliate", "Humiliate them",
            "Read the terms out in public. Three years of lost war support, stability and quiet anger.");
        AddPeaceTerm(terms, "truce", "Ten-year truce",
            "Neither side may declare on the other for a decade instead of four years.");
        // A separate peace only: the country leaving turns on its old allies as it goes.
        AddPeaceTerm(terms, "switch_sides", "Change sides",
            "The country leaving joins the other side of this war at once. The allies it leaves become its enemies and will not forget it.");
        AddPeaceTerm(terms, "release", "Establish an independent country",
            "Release the selected whole, connected regions as one independent country instead of annexing them. Treasury and debt are divided by population. The parent keeps other land and its homeland claims; independence cannot be combined with subjugation.");

        // One row for each kind in common/subjects, so a mod that adds an arrangement gets
        // a way to demand it without touching the interface. They exclude each other: a
        // country answers to you one way or not at all.
        foreach (var kind in SubjectCatalog.Imposable)
            AddPeaceTerm(terms, "subject:" + kind.Id,
                Simulation.Loc.Format("Make them a {0}", Tr(kind.Name).ToLowerInvariant()),
                kind.Description);

        var offersCol = new VBoxContainer { Name = "PeaceOffersColumn",
            SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true };
        offersCol.AddThemeConstantOverride("separation", 4);
        bilateral.AddChild(offersCol);
        PeaceTermsHeading(offersCol, "PeaceOfferHeading", "peace.bilateral.ui.we_offer");
        _peaceOfferSummary = Title(Simulation.Loc.Format("peace.bilateral.ui.offer_credit_fmt", 0f),
            12, Ui.Colour("state.positive"));
        _peaceOfferSummary.Name = "PeaceOfferCreditSummary";
        _peaceOfferSummary.AddThemeFontOverride("font", PresentationFonts.Tabular());
        _peaceOfferSummary.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        offersCol.AddChild(_peaceOfferSummary);

        var offerTerms = new VBoxContainer { Name = "PeaceOfferTermsList", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        offerTerms.AddThemeConstantOverride("separation", 3);
        offersCol.AddChild(offerTerms);
        AddPeaceTerm(offerTerms, "offer_reparations", "peace.bilateral.ui.offer_reparations",
            "peace.bilateral.ui.offer_reparations_tip");
        AddPeaceTerm(offerTerms, "offer_trade", "peace.bilateral.ui.offer_trade",
            "peace.bilateral.ui.offer_trade_tip");
        AddPeaceTerm(offerTerms, "offer_demilitarise", "peace.bilateral.ui.offer_demilitarise",
            "peace.bilateral.ui.offer_demilitarise_tip");
        AddPeaceTerm(offerTerms, "offer_drop_claims", "peace.bilateral.ui.offer_drop_claims",
            "peace.bilateral.ui.offer_drop_claims_tip");
        AddPeaceTerm(offerTerms, "offer_truce", "peace.bilateral.ui.offer_truce",
            "peace.bilateral.ui.offer_truce_tip");

        PeaceTermsHeading(offersCol, "PeaceOfferRegionsHeading", "peace.bilateral.ui.offer_regions");
        _peaceOfferStateRows = new VBoxContainer { Name = "PeaceOfferStatesList",
            SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _peaceOfferStateRows.AddThemeConstantOverride("separation", 3);
        offersCol.AddChild(_peaceOfferStateRows);

        BuildPeaceSettlementFooter(shell);
        panel.Resized += () => { if (!_peaceFitting) FitNegotiationTypography(panel); };
    }

    /// <summary>Brush or frame. Kept between conferences: whoever chose the frame once wants it again.</summary>
    private void SetPeaceFraming(bool framing)
    {
        _peaceFraming = framing;
        _peaceMapPan = false;
        if (_globe is not null && _peaceLayer is { Visible: true })
        {
            _globe.ResetPeaceTouchState();
            _globe.PaintPanMode = false;
            _globe.PaintBoxMode = framing;
            if (Platform.PlatformProfile.Current?.IsTouchPrimary == true)
                _globe.TouchAdapter?.SetTapMode(framing ? Platform.TouchTapMode.BoxSelect : Platform.TouchTapMode.Select);
        }
        RefreshPeaceToolButtons();
    }

    private void SetPeaceMapPan(bool panning)
    {
        _peaceMapPan = panning;
        if (_globe is not null && _peaceLayer is { Visible: true })
        {
            _globe.ResetPeaceTouchState();
            _globe.PaintPanMode = panning;
            _globe.PaintBoxMode = !panning && _peaceFraming;
            if (Platform.PlatformProfile.Current?.IsTouchPrimary == true)
                _globe.TouchAdapter?.SetTapMode(panning
                    ? Platform.TouchTapMode.Pan
                    : (_peaceFraming ? Platform.TouchTapMode.BoxSelect : Platform.TouchTapMode.Select));
        }
        RefreshPeaceToolButtons();
    }

    private void RefreshPeaceToolButtons()
    {
        if (IsInstanceValid(_peaceBrushButton)) StyleButton(_peaceBrushButton, !_peaceMapPan && !_peaceFraming);
        if (IsInstanceValid(_peaceFrameButton)) StyleButton(_peaceFrameButton, !_peaceMapPan && _peaceFraming);
        if (IsInstanceValid(_peaceMapButton)) StyleButton(_peaceMapButton, _peaceMapPan);
    }

    private void PeaceTermsHeading(VBoxContainer column, string name, string key)
    {
        // Size the divider from the translated heading, but retain the key for a live language change.
        var section = SectionRule(column, Loc.Get(key));
        section.Name = name;
        section.FindChild("SectionCaption", true, false)?.SetMeta(LocSourceMeta, key);
    }

    private void AddPeaceTerm(Container parent, string key, string caption, string help)
    {
        var button = ActionButton(caption, () => TogglePeaceTerm(key), 0, 36);
        button.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        Tip(button, help);
        _peaceTermButtons[key] = button;
        parent.AddChild(button);
    }

    /// <summary>
    /// "Make them a protectorate" is a sentence with a word put into it, not a key, so the
    /// language sweep has nothing to translate it from: a player who changed language after
    /// the game had started met the arrangements in English on an otherwise Russian table.
    /// They are written again, in whatever the language is now, each time the table opens.
    /// </summary>
    private void RecaptionSubjectTerms()
    {
        foreach (var kind in SubjectCatalog.Imposable)
            if (_peaceTermButtons.TryGetValue("subject:" + kind.Id, out var button) && IsInstanceValid(button))
                button.Text = Simulation.Loc.Format("Make them a {0}", Tr(kind.Name).ToLowerInvariant());
    }

    /// <summary>
    /// Open the table for a war the player is fighting: for its whole peace, or, with
    /// <paramref name="separateMemberId"/>, for one country's separate peace - the player's own way out,
    /// or the terms on which the player's side lets one of the other side's countries go.
    /// </summary>
    private void OpenPeaceConference(StrategicWar war, int separateMemberId = -1)
    {
        if (war is null || war.Ended || _campaign?.Player is null || !war.Involves(_campaign.Player.Id)) return;
        EnsureScreen("peace", BuildPeaceConference);
        _peaceWar = war;
        _peaceOutcomeExpanded = false;
        _showAllSeparateOffers = false;
        _peaceSeparateMember = separateMemberId >= 0 && war.Involves(separateMemberId) ? separateMemberId : -1;
        ForgetSeparateExitFigures();
        _peaceDemand = new PeaceDemand { WarId = war.Id, ProposerId = _campaign.Player.Id, SeparateMemberId = _peaceSeparateMember };
        _peaceClaimableOwners.Clear();
        foreach (var ownerId in PeaceIsSeparate ? SeparatePeace.Givers(_campaign, war, _peaceDemand) : war.EnemiesOf(_campaign.Player.Id).ToList())
            if (_campaign.NationById(ownerId) is { } owner)
                _peaceClaimableOwners.Add((ushort)owner.MapIndex);
        _peaceLedgerModel = NewPeaceLedger();
        _peacePriceRecipient = -1;
        _peaceLayer.Visible = true;
        SelectPeaceWorkspacePage(false);
        _sidePanel.Visible = false;
        SetArmyPanelVisible(false);
        _peaceReturnsToWar = _warLedgerLayer is { Visible: true } ? war.Id : -1;
        if (_warLedgerLayer is not null) _warLedgerLayer.Visible = false;
        if (_ledgerLayer is not null) _ledgerLayer.Visible = false;
        if (Platform.PlatformProfile.Current?.IsTouchPrimary == true && _globe.TouchAdapter is { } adapter)
        {
            _peaceSavedTouchMode ??= adapter.ActiveMode;
            if (adapter.ActiveMode == Platform.TouchTapMode.BoxSelect)
            {
                _peaceFraming = true;
                _peaceMapPan = false;
            }
            else if (adapter.ActiveMode == Platform.TouchTapMode.Pan)
            {
                _peaceMapPan = true;
            }
        }
        _globe.PaintMode = true;
        if (_peaceMapPan) SetPeaceMapPan(true);
        else SetPeaceFraming(_peaceFraming);
        RecaptionSubjectTerms();
        _globe.ProvincePainted -= OnProvincePainted;
        _globe.ProvincePainted += OnProvincePainted;
        _globe.ProvincesBoxPainted -= OnProvincesBoxPainted;
        _globe.ProvincesBoxPainted += OnProvincesBoxPainted;
        _campaign.IsPaused = true;
        StyleButton(_pause, true);
        RefreshPeaceConference();
    }

    private void ClosePeaceConference()
    {
        if (_peaceLayer is null) return;
        _peaceLayer.Visible = false;
        _peaceMapPan = false;
        _globe.PaintMode = false;
        _globe.PaintBoxMode = false;
        _globe.PaintPanMode = false;
        _globe.ResetPeaceTouchState();
        if (_peaceSavedTouchMode is { } restoredMode)
        {
            _peaceSavedTouchMode = null;
            _globe.TouchAdapter?.SetTapMode(restoredMode);
        }
        _globe.ProvincePainted -= OnProvincePainted;
        _globe.ProvincesBoxPainted -= OnProvincesBoxPainted;
        _globe.ClearPeacePreview();
        _peaceDemand = null;
        _peaceLedgerModel = null;
        _peaceWar = null;
        _peaceSeparateMember = -1;
        _peaceClaimableOwners.Clear();

        // Back to the war we were reading about. A war that ended while we were at the
        // table has no page any more, so that lands on the list instead.
        var resume = _peaceReturnsToWar;
        _peaceReturnsToWar = -1;
        if (resume < 0) return;
        OpenWarLedger();
        var war = _campaign?.Wars.FirstOrDefault(candidate => candidate.Id == resume);
        if (war is { Ended: false }) ShowWarLedgerDetail(resume);
    }

    /// <summary>One brush stroke: claim the province, or hand it back.</summary>
    private void OnProvincePainted(GlobePick pick, bool claiming)
    {
        if (_peaceDemand is null || _peaceLedgerModel is null || pick.ProvinceId <= 0) return;
        if (!IsPeaceClaimableProvince(pick.ProvinceId)) return;

        var changed = claiming
            ? _peaceDemand.Provinces.Add(pick.ProvinceId)
            : _peaceDemand.Provinces.Remove(pick.ProvinceId);
        if (changed) RefreshPeaceConference();
    }

    /// <summary>
    /// A rectangle's worth of ground at once.
    ///
    /// The brush is right for a border and wrong for half of Siberia. Only the other side's
    /// land is affected, exactly as with the brush, so a box thrown loosely across a front
    /// does the sensible thing instead of erroring.
    /// </summary>
    private void OnProvincesBoxPainted(IReadOnlyList<int> provinces, bool claiming)
    {
        if (_peaceDemand is null || _peaceLedgerModel is null || provinces is null) return;

        var changed = false;
        foreach (var province in provinces)
        {
            if (!IsPeaceClaimableProvince(province)) continue;
            changed |= claiming
                ? _peaceDemand.Provinces.Add(province)
                : _peaceDemand.Provinces.Remove(province);
        }
        if (changed) RefreshPeaceConference();
    }

    private void TogglePeaceTerm(string key)
    {
        if (_peaceDemand is null) return;
        switch (key)
        {
            case "reparations":
                _peaceDemand.Reparations = !_peaceDemand.Reparations;
                if (_peaceDemand.Reparations) _peaceDemand.OfferReparations = false;
                break;
            case "trade":
                _peaceDemand.TradeConcessions = !_peaceDemand.TradeConcessions;
                if (_peaceDemand.TradeConcessions) _peaceDemand.OfferTradeConcessions = false;
                break;
            case "demilitarise":
                _peaceDemand.Demilitarise = !_peaceDemand.Demilitarise;
                if (_peaceDemand.Demilitarise) _peaceDemand.OfferDemilitarise = false;
                break;
            case "humiliate": _peaceDemand.Humiliate = !_peaceDemand.Humiliate; break;
            case "truce":
                _peaceDemand.LongTruce = !_peaceDemand.LongTruce;
                if (_peaceDemand.LongTruce) _peaceDemand.OfferLongTruce = false;
                break;
            case "release": _peaceDemand.ReleaseRegions = !_peaceDemand.ReleaseRegions; break;
            case "switch_sides": _peaceDemand.SwitchSides = !_peaceDemand.SwitchSides; break;
            case "offer_reparations":
                _peaceDemand.OfferReparations = !_peaceDemand.OfferReparations;
                if (_peaceDemand.OfferReparations) _peaceDemand.Reparations = false;
                break;
            case "offer_trade":
                _peaceDemand.OfferTradeConcessions = !_peaceDemand.OfferTradeConcessions;
                if (_peaceDemand.OfferTradeConcessions) _peaceDemand.TradeConcessions = false;
                break;
            case "offer_demilitarise":
                _peaceDemand.OfferDemilitarise = !_peaceDemand.OfferDemilitarise;
                if (_peaceDemand.OfferDemilitarise) _peaceDemand.Demilitarise = false;
                break;
            case "offer_drop_claims":
                _peaceDemand.OfferDropClaims = !_peaceDemand.OfferDropClaims;
                break;
            case "offer_truce":
                _peaceDemand.OfferLongTruce = !_peaceDemand.OfferLongTruce;
                if (_peaceDemand.OfferLongTruce) _peaceDemand.LongTruce = false;
                break;
            default:
                if (key.StartsWith("subject:", StringComparison.Ordinal))
                {
                    var kind = key["subject:".Length..];
                    _peaceDemand.Subjugate = string.Equals(_peaceDemand.Subjugate, kind,
                        StringComparison.OrdinalIgnoreCase) ? "" : kind;
                }
                break;
        }
        RefreshPeaceConference();
    }

    private void TogglePeaceOfferRegion(int stateMapIndex)
    {
        if (_peaceDemand is null || _campaign?.ProvinceMap is null || _campaign.Player is null) return;
        var provinces = PeaceConference.ProvincesOfState(_campaign.ProvinceMap, stateMapIndex)
            .Where(p => p > 0 && p <= _campaign.ProvinceMap.ProvinceCount &&
                        _campaign.ProvinceMap.ProvinceToNation[p] == (ushort)_campaign.Player.MapIndex)
            .ToList();
        if (provinces.Count == 0) return;
        // The explicit territorial picker may offer only part of a region. A marked row removes it.
        var remove = PeaceOfferMarked(provinces.Count(_peaceDemand.OfferProvinces.Contains), provinces.Count);
        foreach (var p in provinces)
            if (remove) _peaceDemand.OfferProvinces.Remove(p);
            else _peaceDemand.OfferProvinces.Add(p);
        RefreshPeaceConference();
    }

    private void ClearPeaceDemand()
    {
        if (_peaceDemand is null) return;
        _peaceDemand = new PeaceDemand { WarId = _peaceDemand.WarId, ProposerId = _peaceDemand.ProposerId,
            SeparateMemberId = _peaceSeparateMember };
        _peacePriceRecipient = int.MinValue;
        RefreshPeaceConference();
    }

    /// <summary>
    /// The obvious opening bid, one click: everything you are standing on. It is also the
    /// cheapest ground there is, so it is where a settlement usually starts.
    /// </summary>
    private void ClaimOccupiedGround()
    {
        if (_peaceDemand is null || _peaceLedgerModel is null || _peaceWar is null) return;
        var player = _campaign.Player;
        if (PeaceIsSeparate)
        {
            // In a separate peace each country of the side keeps what it stands on, so "held" is
            // held by anybody on the player's side.
            var side = PeaceSideMapIndices();
            foreach (var province in SeparatePeace.Claimable(_campaign, _peaceWar, _peaceDemand))
                if (side.Contains(_campaign.ProvinceController[province]))
                    _peaceDemand.Provinces.Add(province);
            RefreshPeaceConference();
            return;
        }
        foreach (var province in PeaceConference.Claimable(_campaign, _peaceWar, player.Id))
            if (_campaign.ProvinceController[province] == (ushort)player.MapIndex)
                _peaceDemand.Provinces.Add(province);
        RefreshPeaceConference();
    }

    /// <summary>Take or give back a whole region from the ledger.</summary>
    private void TogglePeaceRegion(int stateMapIndex)
    {
        if (_peaceDemand is null || _peaceLedgerModel is null) return;
        var provinces = PeaceConference.ProvincesOfState(_campaign.ProvinceMap, stateMapIndex)
            .Where(IsPeaceClaimableProvince)
            .ToList();
        if (provinces.Count == 0) return;

        // A single painted province may become a whole region at signing. Clicking a row
        // that already appears whole should release it in one click, not claim it twice.
        var preview = PeaceConference.Round(_campaign, _peaceWar, _peaceDemand).Provinces;
        var whole = provinces.All(preview.Contains) ||
                    PeaceOccupation.CoversAvailable(_campaign, _peaceWar, stateMapIndex, preview);
        foreach (var province in provinces)
            if (whole) _peaceDemand.Provinces.Remove(province);
            else _peaceDemand.Provinces.Add(province);
        RefreshPeaceConference();
    }

    private bool IsPeaceClaimableProvince(int province) =>
        province > 0 && province <= _campaign.ProvinceMap.ProvinceCount &&
        _peaceClaimableOwners.Contains(_campaign.ProvinceMap.ProvinceToNation[province]);

    private void ProposeWrittenPeace()
    {
        if (_peaceDemand is null || _peaceWar is null) return;
        bool delivered;
        string note;
        if (_peaceDemand.HasOffers || PeaceIsSeparate)
        {
            var bilateral = BilateralPeaceCommand.From(_peaceDemand);
            CommitImmediateCampaignCommand(bilateral, refreshHud: false, wakeGlobe: true);
            delivered = bilateral.Delivered;
            note = bilateral.Note;
        }
        else
        {
            var command = WrittenPeaceCommand.From(_peaceDemand);
            CommitImmediateCampaignCommand(command, refreshHud: false, wakeGlobe: true);
            delivered = command.Delivered;
            note = command.Note;
        }
        if (_campaign.Commands.SubmitInterceptor is not null && !delivered && note.Length == 0)
        {
            ShowPeaceOrderNote(Tr("Order sent to the host. Awaiting confirmation."));
            return;
        }
        if (delivered)
        {
            ClosePeaceConference();
            SetArmyFeedback(note);
            Refresh();
            if (IsNewShellActive) RefreshNewShell(force: true);
            _globe?.WakeGlobeRendering();
            return;
        }
        RefreshPeaceConference();
        ShowPeaceOrderNote(note);
    }

    private void ShowPeaceOrderNote(string note)
    {
        // A message about another draft must never replace the current refusal.
        if (PeaceIsSeparate && _conferenceProposeButton.Disabled) return;
        if (note.Length > 0) _peaceVerdict.Text = note;
    }

    private void ProposeConferenceWhitePeace()
    {
        var war = _peaceWar;
        if (war is null || war.Ended) return;
        if (PeaceIsSeparate)
        {
            // Leaving on the old lines: the plainest separate peace, an empty treaty. The table goes back to
            // the treaty being drawn, and keeps saying what became of the exit.
            var keep = _peaceDemand;
            _peaceDemand = new PeaceDemand { WarId = war.Id, ProposerId = _campaign.Player.Id, SeparateMemberId = _peaceSeparateMember };
            ProposeWrittenPeace();
            if (_peaceDemand is null || _peaceLayer is not { Visible: true }) return;
            var note = _peaceVerdict.Text;
            _peaceDemand = keep;
            ForgetSeparateExitFigures();
            RefreshPeaceConference();
            ShowPeaceOrderNote(note);
            return;
        }
        ProposePeace(war, PeaceTerms.WhitePeace);
        if (war.Ended) ClosePeaceConference();
        else RefreshPeaceConference();
    }

    /// <summary>Re-price the demand, redraw the ledger, and repaint the border on the map.</summary>
    private void RefreshPeaceConference()
    {
        if (_peaceLayer is null || !_peaceLayer.Visible || _peaceDemand is null ||
            _peaceLedgerModel is null || _peaceWar is null) return;

        var player = _campaign.Player;
        RefreshPeaceBeneficiaryChoices();
        if (_peacePriceRecipient != _peaceDemand.BeneficiaryId)
        {
            _peacePriceRecipient = _peaceDemand.BeneficiaryId;
            _peaceLedgerModel = NewPeaceLedger();
        }
        RefreshPeaceTermVisibility();
        bool limited = PeaceAnnexation.LimitedFrontier(_campaign, _peaceWar);
        Recaption(_conferenceAnnex, limited ? "peace.frontier.review" : "peace.annex.btn");
        _conferenceAnnex.TooltipText = Ui.Tip(Tr(limited ? "peace.frontier.rule" : "peace.annex.conference_tip"));
        if (PeaceIsSeparate)
        {
            _peaceOutcomeToggle.Visible = false;
            RefreshSeparatePeaceTable();
            return;
        }
        HidePeaceLandBudget();
        Recaption(_peaceLeverageCaption, "War leverage", upper: true);
        Recaption(_peaceDemandCaption, "Settlement cost", upper: true);
        Recaption(_conferenceWhitePeaceButton, "White peace");
        var beneficiary = PeaceConference.Beneficiary(_campaign, _peaceDemand);
        var whitePeaceBlock = PeaceNegotiation.BlockReason(_campaign, _peaceWar, player.Id, PeaceTerms.WhitePeace);
        _conferenceWhitePeaceButton.Disabled = whitePeaceBlock.Length > 0;
        _conferenceWhitePeaceButton.TooltipText = Ui.Tip(whitePeaceBlock.Length > 0
            ? whitePeaceBlock
            : PeaceNegotiation.Description(PeaceTerms.WhitePeace) + "\n" + Loc.Format("Acceptance {0}%.",
                PeaceNegotiation.Acceptance(_campaign, _peaceWar, player.Id, PeaceTerms.WhitePeace).ToString("0")));
        var loser = _peaceLedgerModel.Loser;
        _peaceTitle.Text = Simulation.Loc.Format("Peace treaty: {0}", loser?.DisplayName ?? "?");

        var signed = PeaceConference.Round(_campaign, _peaceWar, _peaceDemand, out bool protectedLastRegion);
        var outcome = PeaceOutcome.Written(_campaign, _peaceWar, signed);
        RefreshPeaceOutcome(outcome, player);

        var added = signed.Provinces.Count(province => !_peaceDemand.Provinces.Contains(province));
        var removed = _peaceDemand.Provinces.Count(province => !signed.Provinces.Contains(province));
        _peaceBorderNote.Text = _peaceDemand.Provinces.Count == 0 ? "" :
            PeaceProvinceText.Border(signed.Provinces.Count, added, removed);
        if (_peaceDemand.ReleaseRegions) _peaceBorderNote.Text += "\n" + Tr("Selected regions become independent, not your territory. Homeland claims are retained after a compelled release.");
        else if (beneficiary is not null)
        {
            // A reading of the line already on the table. It does not put the terms.
            var why = PeaceShape.BorderWhy(_campaign, beneficiary, signed.Provinces, _peaceWar);
            if (why.Length > 0) _peaceBorderNote.Text += "\n" + why;
            // Occupation that same line keeps or sends back. Reading it does not put the terms.
            var transfer = PeaceShape.TransferLine(_campaign, beneficiary, signed.Provinces, _peaceWar);
            if (transfer.Length > 0) _peaceBorderNote.Text += "\n" + transfer;
        }

        // The years Resolve already writes. Reading them does not put the terms.
        if (limited)
        {
            var explanation = Tr(protectedLastRegion ? "peace.frontier.kept" : "peace.frontier.rule");
            if (protectedLastRegion && signed.Provinces.Count == 0) _peaceBorderNote.Text = "";
            if (signed.Reparations && loser is not null)
            {
                var cash = PeaceAnnexation.Indemnity(_campaign, _peaceWar, loser, .03f);
                explanation += " " + Loc.Format("peace.frontier.payment", BudgetBreakdownAdapter.WeeklyMoney(cash, full: true));
            }
            _peaceBorderNote.Text = _peaceBorderNote.Text.Length == 0 ? explanation : explanation + "\n" + _peaceBorderNote.Text;
        }
        _peaceBorderNote.AddThemeColorOverride("font_color", Ui.Colour(protectedLastRegion ? "text.accent" : "text.faint"));
        var truce = PeaceConference.TruceLine(signed);
        if (truce.Length > 0)
            _peaceBorderNote.Text = _peaceBorderNote.Text.Length == 0 ? truce : _peaceBorderNote.Text + "\n" + truce;

        var block = PeaceConference.BlockReason(_campaign, _peaceWar, _peaceDemand);
        if (block.Length == 0) block = PeaceOffers.DeliveryBlockReason(_campaign, _peaceWar, player, loser);
        RefreshPeacePrice(_peaceLedgerModel.Quote(signed), block.Length > 0);
        _peaceVerdict.Text = block.Length == 0
            ? loser is { IsHuman: true } ? Tr("These terms can be offered; a human player must confirm.")
                : Simulation.Loc.Format("{0} will sign this.", loser?.DisplayName ?? Tr("Unknown"))
            : block;
        _peaceVerdict.AddThemeColorOverride("font_color",
            block.Length == 0 ? Ui.Colour("state.positive") : Ui.Colour("state.warning"));
        _conferenceProposeButton.Disabled = block.Length > 0;
        _conferenceProposeButton.TooltipText = Ui.Tip(block.Length == 0
            ? Tr("Put the settlement to them.") : block);

        foreach (var (key, button) in _peaceTermButtons)
            StyleButton(button, key switch
            {
                "reparations" => signed.Reparations,
                "trade" => _peaceDemand.TradeConcessions,
                "demilitarise" => _peaceDemand.Demilitarise,
                "humiliate" => _peaceDemand.Humiliate,
                "truce" => _peaceDemand.LongTruce,
                "release" => _peaceDemand.ReleaseRegions,
                "offer_reparations" => _peaceDemand.OfferReparations,
                "offer_trade" => _peaceDemand.OfferTradeConcessions,
                "offer_demilitarise" => _peaceDemand.OfferDemilitarise,
                "offer_drop_claims" => _peaceDemand.OfferDropClaims,
                "offer_truce" => _peaceDemand.OfferLongTruce,
                _ => key.StartsWith("subject:", StringComparison.Ordinal) &&
                     string.Equals(_peaceDemand.Subjugate, key["subject:".Length..],
                         StringComparison.OrdinalIgnoreCase)
            });

        RefreshPeaceLedgerRows(signed);
        RefreshPeaceOfferStates();
        FitNegotiationTypography(_peaceWorkspacePanel);
        // The two legs of a swap go to different countries. An independent state has no colour yet.
        if (outcome.Transfers.Count == 0) _globe.ClearPeacePreview();
        else if (signed.OfferProvinces.Count == 0 && beneficiary is not null)
            _globe.SetPeacePreview(signed.Provinces, beneficiary.MapIndex);
        else _globe.SetPeacePreview(outcome.Transfers);
    }

    private void RefreshPeacePrice(PeaceLedger.PriceQuote quote, bool blocked)
    {
        var budget = _peaceLedgerModel.Budget;
        var bilateral = quote.OfferCredit > 0.01f;
        var unaffordable = quote.NetBalance < 0f && blocked;
        _peaceBudget.AddThemeFontOverride("font", PresentationFonts.Tabular());
        _peaceLeverageValue.AddThemeFontOverride("font", PresentationFonts.Tabular());
        _peaceDemandValue.AddThemeFontOverride("font", PresentationFonts.Tabular());
        _peaceBudget.Text = bilateral
            ? Simulation.Loc.Format("peace.bilateral.ui.budget_bilateral_fmt", budget, quote.DemandCost, quote.OfferCredit, quote.NetBalance)
            : Simulation.Loc.Format("This war is worth {0:0.0} · you are asking for {1:0.0}", budget, quote.Cost);
        _peaceLeverageValue.Text = budget.ToString("0.0");
        _peaceDemandValue.Text = quote.Cost.ToString("0.0");
        _peaceBudget.AddThemeColorOverride("font_color", Ui.Colour(unaffordable ? "state.negative" : "state.positive"));
        _peaceDemandValue.AddThemeColorOverride("font_color", Ui.Colour(unaffordable ? "state.negative" : "text.bright"));
        if (!IsInstanceValid(_peaceOfferSummary)) return;
        _peaceOfferSummary.Text = Simulation.Loc.Format("peace.bilateral.ui.offer_credit_fmt", quote.OfferCredit);
        _peaceOfferSummary.AddThemeColorOverride("font_color", Ui.Colour(bilateral ? "state.positive" : "text.muted"));
    }

    private void RefreshPeaceOutcome(PeaceOutcome outcome, Nation player)
    {
        const int brief = 2;
        var details = outcome.Describe(_campaign, player, _peaceOutcomeExpanded ? int.MaxValue : brief, out var rowCount);
        _peaceOutcomeNote.Visible = details.Length > 0;
        _peaceOutcomeToggle.Visible = rowCount > brief;
        if (rowCount > brief)
            Recaption(_peaceOutcomeToggle, _peaceOutcomeExpanded ? "peace.outcome.collapse" : "peace.outcome.expand");
        var hint = _peaceWar.OriginalController.Count > 0 ? Tr("peace.outcome.white") : "";
        if (ReturnsUnclaimedOccupation(outcome, player))
            hint += "\n" + Loc.Format("peace.outcome.claim", Tr("Claim held"));
        _peaceOutcomeNote.Text = hint.Length > 0 ? details + "\n" + hint : details;
    }

    private bool ReturnsUnclaimedOccupation(PeaceOutcome outcome, Nation player) =>
        _peaceDemand.Provinces.Count == 0 && outcome.Changes.Values.Any(change =>
            change.Controller == player.MapIndex && _peaceClaimableOwners.Contains((ushort)change.Owner) &&
            change.Kind == PeaceOutcome.Disposition.Return);

    private void RefreshPeaceBeneficiaryChoices()
    {
        var current = PeaceConference.Beneficiary(_campaign, _peaceDemand);
        var chosenId = _peaceDemand.BeneficiaryId == -1 ? _peaceDemand.ProposerId : _peaceDemand.BeneficiaryId;
        _peaceBeneficiaryPicker.Clear();
        // A country leaving the war takes for itself: there is nobody on its side to give anything to.
        var choices = PeaceIsSeparate && _peaceSeparateMember == _peaceDemand.ProposerId
            ? new[] { _campaign.NationById(_peaceDemand.ProposerId) }.Where(nation => nation is not null).ToList()
            : PeaceConference.Beneficiaries(_campaign, _peaceWar, _peaceDemand.ProposerId).ToList();
        foreach (var nation in choices)
            _peaceBeneficiaryPicker.AddItem(nation.DisplayName, nation.Id);
        var selected = _peaceBeneficiaryPicker.GetItemIndex(chosenId);
        if (selected < 0)
        {
            _peaceBeneficiaryPicker.AddItem(Loc.Format("Unavailable recipient: {0}", current?.DisplayName ?? Tr("Unknown")), chosenId);
            selected = _peaceBeneficiaryPicker.ItemCount - 1;
            _peaceBeneficiaryPicker.SetItemDisabled(selected, true);
        }
        _peaceBeneficiaryPicker.Select(selected);
        _peaceBeneficiaryPicker.TooltipText = Ui.Tip(Tr("One recipient per proposal. Territory, reparations, trade and subject terms go to the selected country."));
        _peaceBeneficiaryNote.Visible = PeaceIsSeparate || _peaceDemand.ReleaseRegions || !_peaceDemand.IsEmpty;
        _peaceBeneficiaryNote.Text = _peaceDemand.ReleaseRegions
            ? Tr("Independent release is not an award to an ally; choose your own country for this term.")
            : PeaceIsSeparate && _peaceSeparateMember == _peaceDemand.ProposerId
                ? Tr("What you take is yours. Every other occupation between you and them goes back.")
                : PeaceIsSeparate
                    ? Loc.Format("Each country on your side keeps the ground it stands on; the rest, and the money, go to {0}.", current?.DisplayName ?? Tr("Unknown"))
                    : Loc.Format("The whole package goes to {0}.", current?.DisplayName ?? Tr("Unknown"));
        if (!PeaceIsSeparate && !_peaceDemand.ReleaseRegions && _peaceDemand.OfferProvinces.Count > 0 &&
            _campaign.NationById(_peaceWar.EnemyLeaderOf(_peaceDemand.ProposerId)) is { } other)
        {
            _peaceBeneficiaryNote.Text = Loc.Format("peace.outcome.exchange", current?.DisplayName ?? Tr("Unknown"), other.DisplayName);
            _peaceBeneficiaryPicker.TooltipText = Ui.Tip(_peaceBeneficiaryNote.Text);
        }
        _peaceLegend.Text = Tr("peace.outcome.legend");
    }

    private void RefreshPeaceLedgerRows(PeaceDemand signed)
    {
        foreach (var child in _peaceLedgerRows.GetChildren())
        {
            _peaceLedgerRows.RemoveChild(child);
            child.QueueFree();
        }

        if (signed.Provinces.Count == 0)
        {
            _peaceLedgerRows.AddChild(Title("Nothing claimed yet.", 12, Ui.Colour("text.faint")));
            return;
        }

        var topology = _campaign.ProvinceMap;
        var mine = (ushort)(_campaign.Player?.MapIndex ?? -1);
        // In a separate peace each country of the side keeps what it stands on: "held" is the side's.
        var side = PeaceIsSeparate ? PeaceSideMapIndices() : new HashSet<ushort> { mine };
        var multiEnemy = !PeaceIsSeparate && _peaceClaimableOwners.Count > 1;
        var groups = signed.Provinces
            .GroupBy(province => (int)topology.ProvinceToState[province])
            .Select(group =>
            {
                var firstProv = group.First();
                var ownerNation = _campaign.NationByMapIndex(topology.ProvinceToNation[firstProv]);
                return new
                {
                    State = _campaign.States.Find(state => state.MapIndex == group.Key),
                    Owner = ownerNation,
                    MapIndex = group.Key,
                    Claimed = group.Count(),
                    // How much of what is being claimed the claimant is actually standing on.
                    // A demand for ground nobody has reached is not the same demand as a demand
                    // for ground already under occupation, it costs several times as much, and
                    // until now the ledger charged the difference without ever naming it.
                    Held = group.Count(province => side.Contains(_campaign.ProvinceController[province])),
                    Cost = group.Sum(province => _peaceLedgerModel.Price(province).Cost),
                    Total = _peaceLedgerModel.ProvincesPerState.GetValueOrDefault(group.Key)
                };
            })
            .OrderByDescending(entry => entry.Cost)
            .ToList();

        foreach (var entry in groups)
        {
            var name = entry.State is null
                ? Simulation.Loc.Format("region {0}", entry.MapIndex)
                : entry.State.DisplayName;
            var ownerTag = multiEnemy && entry.Owner is not null ? $" · {entry.Owner.DisplayName}" : "";
            var whole = entry.Total > 0 && entry.Claimed >= entry.Total;
            var otherFront = !whole && PeaceOccupation.CoversAvailable(_campaign, _peaceWar, entry.MapIndex, signed.Provinces);
            var unheld = entry.Claimed - entry.Held;
            var row = ActionButton(
                $"{(whole ? "▣" : "▤")} {name}{ownerTag}\n" +
                $"  {entry.Claimed}/{entry.Total} · " + (unheld > 0
                    ? Simulation.Loc.Format("{0} held", entry.Held)
                    : Tr("all held")) +
                $"  ·  {PeaceNegotiationWeight(entry.Cost)}",
                () => TogglePeaceRegion(entry.MapIndex), 0, 42);
            row.Alignment = HorizontalAlignment.Left;
            row.ClipText = true;
            row.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.TooltipText = Ui.Tip((otherFront
                    ? Loc.Format("peace.region.other_front", entry.Claimed, entry.Total, name)
                    : whole
                    ? Simulation.Loc.Format(
                        "All {0} provinces of {1} are on the table. Click to give the region back.",
                        entry.Total, name)
                    : Simulation.Loc.Format(
                        "{0} of {1} provinces of {2}. Click to demand the whole region.",
                        entry.Claimed, entry.Total, name)) + "\n" +
                (unheld > 0
                    ? Simulation.Loc.Format(
                        "You occupy {0}; the other {1} are still theirs on the ground, which is most of what this region is costing you.",
                        entry.Held, unheld)
                    : Tr("Every province claimed here is already under your occupation, which is why it is cheap.")));
            WrapSeparatePeaceRow(row);
            _peaceLedgerRows.AddChild(row);
        }
    }

    private void RefreshPeaceOfferStates()
    {
        if (!IsInstanceValid(_peaceOfferStateRows) || _peaceDemand is null ||
            _peaceLedgerModel is null || _peaceWar is null || _campaign?.Player is null) return;

        foreach (var child in _peaceOfferStateRows.GetChildren())
        {
            _peaceOfferStateRows.RemoveChild(child);
            child.QueueFree();
        }

        var offerable = PeaceConference.OfferableStates(_campaign, _peaceWar, _campaign.Player.Id);
        if (offerable.Count == 0)
        {
            var empty = Title(Simulation.Loc.Get("peace.bilateral.ui.no_offerable_regions"),
                12, Ui.Colour("text.faint"));
            empty.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _peaceOfferStateRows.AddChild(empty);
            return;
        }

        var topology = _campaign.ProvinceMap;
        var playerMap = (ushort)_campaign.Player.MapIndex;
        var shown = 0;
        int limit = _showAllSeparateOffers ? offerable.Count : 16;
        for (var i = 0; i < offerable.Count && shown < limit; i++)
        {
            var state = offerable[i];
            var provinces = PeaceConference.ProvincesOfState(topology, state.MapIndex)
                .Where(p => p > 0 && p <= topology.ProvinceCount && topology.ProvinceToNation[p] == playerMap)
                .ToList();
            if (provinces.Count == 0) continue;

            _peaceOfferStateRows.AddChild(PeaceOfferRegionRow(state, provinces));
            shown++;
        }
        AddRemainingPeaceOffers(offerable.Count);
    }

    private Button PeaceOfferRegionRow(ScenarioState state, List<int> provinces)
    {
        var (offered, count, credit, mark) = DescribePeaceOffer(provinces);
        var line = PeaceIsSeparate ? "\n" : "  ";
        var caption = $"{mark} {state.DisplayName}{line}{PeaceNegotiationWeight(credit, credit: true)}";
        var row = ActionButton(caption, () => TogglePeaceOfferRegion(state.MapIndex), 0, 36);
        row.Alignment = HorizontalAlignment.Left;
        row.ClipText = true;
        row.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddThemeFontOverride("font", PresentationFonts.Tabular());
        StyleButton(row, offered);
        WrapSeparatePeaceRow(row);
        row.TooltipText = Ui.Tip(Loc.Format(
            offered ? "peace.bilateral.ui.offer_region_remove_tip_fmt" : "peace.bilateral.ui.offer_region_add_tip_fmt",
            state.DisplayName, count, credit));
        return row;
    }
}
