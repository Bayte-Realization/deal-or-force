using System;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private Control _pickerLayer;
    private PanelContainer _pickerHeadingPanel;
    private PanelContainer _pickerCountryPanel;
    private PanelContainer _pickerResultsFrame;
    private CountryPickerDossier _pickerDossier;
    private ScrollContainer _pickerDossierScroll;
    private readonly System.Collections.Generic.List<PickerResult> _pickerRows = new();
    private Label _pickerEmpty;
    private LineEdit _pickerSearch = null!;
    private ScrollContainer _pickerResultsScroll = null!;
    private VBoxContainer _pickerResults = null!;
    private Label _pickerResultsCount = null!;
    private Label _pickerName = null!;
    private Label _pickerTier = null!;
    private Label _pickerLocation = null!;
    private Button _pickerBegin = null!;
    private Button _pickerSeatToggle = null!;
    private Label _pickerHeading = null!;
    private Label _pickerSubheading = null!;
    private VBoxContainer _pickerSeats = null!;
    private VBoxContainer _pickerLeaderBox;
    private Nation _pickerNation;
    private bool _pickerHotseatMode;
    private LineEdit _pickerSeed = null!;
    private Button _pickerSeedApply = null!;
    private Label _pickerSeedNote = null!;
    private OptionButton _pickerMapSelect = null!;
    private OptionButton _pickerTempoSelect = null!;
    private bool _syncingPickerSelectors;
    private PanelContainer _pickerActionsPanel;
    private VBoxContainer _pickerActionsStack;
    private VBoxContainer _pickerAdvanced;
    private Button _pickerAdvancedFold;
    private bool _pickerActionsLayoutQueued;

    private GridContainer _pickerMovements;
    private VBoxContainer _pickerMovementsBox;
    private PanelContainer _pickerMovementsWell;
    private Button _pickerMovementsFold;
    private Campaign _pickerMovementsCampaign;
    private readonly System.Collections.Generic.List<(Nation Movement, Button Button)> _pickerMovementButtons = new();
    private void BuildCountryPicker()
    {
        _pickerLayer = FullLayer("CountryPicker");
        _pickerLayer.Visible = false;
        _pickerLayer.Resized += QueuePickerActionsLayout;
        _pickerLayer.VisibilityChanged += LayoutPickerActions;
        AddChild(_pickerLayer);

        var heading = TexturedPanel(_pickerLayer);
        Ui.Place(heading, "picker.heading");
        MenuChromeTheme.StyleArchitecturalPlate(heading, brassCorners: true, padX: 0, padY: 0);
        ChromePlateArt.AttachHeaderFiligree(heading, 0.36f);
        _pickerHeadingPanel = heading;
        var headingRows = PanelRows(heading, 18, 10, 3);
        _pickerHeading = Title("SELECT A COUNTRY", 24, MenuChromeTheme.Paper);
        MenuChromeTheme.StyleExistingLabel(_pickerHeading, 24, MenuChromeTheme.Paper, serif: true);
        _pickerHeading.AutowrapMode = TextServer.AutowrapMode.Off;
        _pickerHeading.ClipText = false;
        _pickerHeading.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        headingRows.AddChild(_pickerHeading);
        _pickerSubheading = Title("1 January 2024 · click the political map or search", 12, MenuChromeTheme.PaperDim);
        MenuChromeTheme.StyleExistingLabel(_pickerSubheading, 12, MenuChromeTheme.PaperDim);
        _pickerSubheading.AutowrapMode = TextServer.AutowrapMode.Off;
        _pickerSubheading.ClipText = false;
        _pickerSubheading.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _pickerSubheading.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        headingRows.AddChild(_pickerSubheading);

        var panel = TexturedPanel(_pickerLayer);
        Ui.Place(panel, "picker.country");
        MenuChromeTheme.StyleArchitecturalPlate(panel, brassCorners: true, padX: 0, padY: 0);
        ChromePlateArt.AttachSurfaceTexture(panel, "slate");
        _pickerCountryPanel = panel;
        var rows = PanelRows(panel, 18, 14, 7);

        var listHeader = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        listHeader.AddThemeConstantOverride("separation", 6);
        rows.AddChild(listHeader);
        var listCaption = Title("COUNTRIES", 12, MenuChromeTheme.BrassHi);
        listCaption.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        listHeader.AddChild(listCaption);
        _pickerResultsCount = Title("", 11, MenuChromeTheme.PaperDim);
        _pickerResultsCount.AutowrapMode = TextServer.AutowrapMode.Off;
        _pickerResultsCount.HorizontalAlignment = HorizontalAlignment.Right;
        MenuChromeTheme.StyleExistingLabel(_pickerResultsCount, 11, MenuChromeTheme.PaperDim, tabular: true);
        listHeader.AddChild(_pickerResultsCount);

        var touchBtn = DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        _pickerSearch = new LineEdit
        {
            Name = "PickerCountrySearch",
            CustomMinimumSize = new Vector2(0, touchBtn ? 46 : 36),
            ClearButtonEnabled = true
        };
        Placeholder(_pickerSearch, "Search countries or tags…");
        MenuChromeTheme.StyleLineEdit(_pickerSearch);
        _pickerSearch.TextChanged += _ =>
        {
            if (_pickerResultsScroll is not null) _pickerResultsScroll.ScrollVertical = 0;
            RebuildPickerResults();
        };
        rows.AddChild(_pickerSearch);

        var resultsFrame = new PanelContainer
        {
            Name = "PickerResultsFrame",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, touchBtn ? 148 : 114),
            ClipContents = true
        };
        _pickerResultsFrame = resultsFrame;
        resultsFrame.AddThemeStyleboxOverride("panel", MenuChromeTheme.WellBox(6, 6));
        rows.AddChild(resultsFrame);

        _pickerResultsScroll = new ScrollContainer
        {
            Name = "PickerResultsScroll",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            ClipContents = true
        };
        resultsFrame.AddChild(_pickerResultsScroll);

        var resultsMargin = new MarginContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClipContents = true
        };
        resultsMargin.AddThemeConstantOverride("margin_right", 14);
        resultsMargin.AddThemeConstantOverride("margin_left", 2);
        resultsMargin.AddThemeConstantOverride("margin_top", 2);
        resultsMargin.AddThemeConstantOverride("margin_bottom", 2);
        _pickerResultsScroll.AddChild(resultsMargin);

        _pickerResults = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _pickerResults.AddThemeConstantOverride("separation", 1);
        resultsMargin.AddChild(_pickerResults);
        _pickerRows.Clear();
        _pickerEmpty = Title(Tr("aaa.ui.picker_results_none"), 13, MenuChromeTheme.PaperFaint);
        _pickerEmpty.Visible = false;
        _pickerEmpty.HorizontalAlignment = HorizontalAlignment.Center;
        _pickerEmpty.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _pickerResults.AddChild(_pickerEmpty);

        // The countries without land (Movements): a headquarters instead of a map, so a row of
        // their own rather than something a player has to know to search for. A movement's
        // name sets its own width, so an unchecked flow left the buttons a ragged pile - two
        // wide, three narrow, wrapping wherever they met. Now a two-column grid of equal cells
        // in a scroll, reading like the country list above it; a long name clips and leaves
        // the full text to the tooltip.
        //
        // Folded away until asked for. Open, it put "Alaska", "Ambazonia" and "Bavaria Party"
        // between the search box and the country a newcomer had just clicked, and nothing on
        // the screen said what they were. One row now says it - a movement is something you
        // can play - and the list is a press away for whoever wants it.
        _pickerMovementsBox = new VBoxContainer();
        _pickerMovementsBox.AddThemeConstantOverride("separation", 4);
        rows.AddChild(_pickerMovementsBox);
        _pickerMovementsFold = ActionButton("Play a movement without land", () =>
        {
            _pickerMovementsWell.Visible = !_pickerMovementsWell.Visible;
            MenuChromeTheme.StylePlateButton(_pickerMovementsFold, _pickerMovementsWell.Visible, 12);
            if (_pickerMovementsWell.Visible)
                SyncPickerMovements();
            QueuePickerActionsLayout();
        }, 330, DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true ? PickerTouchRowHeight : 32);
        _pickerMovementsFold.Name = "PickerMovementsFold";
        _pickerMovementsFold.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _pickerMovementsFold.ClipText = true;
        _pickerMovementsFold.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        MenuChromeTheme.StylePlateButton(_pickerMovementsFold, false, 12);
        _pickerMovementsFold.TooltipText = Tr("Parties, fronts and governments in exile: a headquarters and supporters instead of provinces.");
        _pickerMovementsBox.AddChild(_pickerMovementsFold);

        _pickerMovementsWell = new PanelContainer
        {
            Visible = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _pickerMovementsWell.AddThemeStyleboxOverride("panel", MenuChromeTheme.WellBox(6, 6));
        _pickerMovementsBox.AddChild(_pickerMovementsWell);

        var movementScroll = new ScrollContainer
        {
            CustomMinimumSize = new Vector2(0, 88),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        _pickerMovementsWell.AddChild(movementScroll);
        _pickerMovements = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _pickerMovements.AddThemeConstantOverride("h_separation", 4);
        _pickerMovements.AddThemeConstantOverride("v_separation", 4);
        movementScroll.AddChild(_pickerMovements);

        rows.AddChild(MenuChromeTheme.CreateEngravedRule("PickerListDivider", 1f));

        var dossierScroll = new ScrollContainer
        {
            Name = "PickerDossierScroll",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        _pickerDossierScroll = dossierScroll;
        rows.AddChild(dossierScroll);

        var dossierMargin = new MarginContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClipContents = true
        };
        dossierMargin.AddThemeConstantOverride("margin_right", 12);
        dossierMargin.AddThemeConstantOverride("margin_bottom", 4);
        dossierScroll.AddChild(dossierMargin);

        _pickerDossier = new CountryPickerDossier();
        _pickerName = _pickerDossier.NameLabel;
        _pickerTier = _pickerDossier.TierLabel;
        _pickerLeaderBox = _pickerDossier.LeaderBox;
        _pickerLocation = _pickerDossier.LocationLabel;
        dossierMargin.AddChild(_pickerDossier.Root);

        rows.AddChild(MenuChromeTheme.CreateEngravedRule("PickerBeginDivider", 1f));

        _pickerSeats = new VBoxContainer { Visible = false, CustomMinimumSize = new Vector2(0, 52) };
        _pickerSeats.AddThemeConstantOverride("separation", 3);
        rows.AddChild(_pickerSeats);

        _pickerSeatToggle = ActionButton("ADD PLAYER", TogglePickerSeat, 330, 34);
        _pickerSeatToggle.Visible = false;
        MenuChromeTheme.StylePlateButton(_pickerSeatToggle, false, 13);
        rows.AddChild(_pickerSeatToggle);

        _pickerBegin = ActionButton("BEGIN CAMPAIGN", BeginPickedCampaign, 330, touchBtn ? PickerTouchBeginHeight : 44, true);
        _pickerBegin.Name = "PickerBeginButton";
        MenuChromeTheme.StylePrimaryCta(_pickerBegin, touchBtn ? 17 : 16, serif: true);
        rows.AddChild(_pickerBegin);

        var actions = TexturedPanel(_pickerLayer);
        actions.Name = "CountryPickerActions"; _pickerActionsPanel = actions;
        Ui.Place(actions, "picker.actions");
        MenuChromeTheme.StyleArchitecturalPlate(actions, brassCorners: true, padX: 0, padY: 0);
        var actionMargin = Margin(actions, 8, 5);
        // A MarginContainer gives its one child the whole rectangle, so the rows stack in a
        // box of their own inside it: the 1-row action bar, the collapsed format bar, and drawers.
        var actionStack = new VBoxContainer();
        _pickerActionsStack = actionStack;
        actionStack.MinimumSizeChanged += QueuePickerActionsLayout;
        actions.Resized += QueuePickerActionsLayout;
        actionStack.AddThemeConstantOverride("separation", 4);
        actionMargin.AddChild(actionStack);
        var actionRow = new HBoxContainer { Name = "PickerActionsFlow", ClipContents = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        actionRow.AddThemeConstantOverride("separation", 5);
        actionStack.AddChild(actionRow);
        actionRow.AddChild(PickerActionChip("Back", ShowMainMenu, touchBtn ? 86 : 80));
        var random = PickerActionChip("picker.action.random", PickRandomNation, touchBtn ? 92 : 86);
        random.TooltipText = Ui.Tip(Tr("Random nation"));
        actionRow.AddChild(random);
        // Watching without a country: players asked for it, and before it the only way in was
        // to start as somebody and press F7, which still left that country the player's.
        var watch = PickerActionChip("Observe", BeginObserving, touchBtn ? 96 : 88);
        watch.TooltipText = Ui.Tip(Tr("Start without a country: the computer runs every nation and nothing stops the clock. F7 shows the controls."));
        actionRow.AddChild(watch);
        // The language, the step length and the sound are all decisions a player makes
        // BEFORE they pick a country, and until now the only door to them was the pause
        // menu, which does not exist until a campaign is running.
        actionRow.AddChild(PickerActionChip("Settings", ShowSettings, touchBtn ? 112 : 104));
        _pickerAdvanced = new VBoxContainer { Name = "PickerAdvanced", Visible = false };
        _pickerAdvanced.AddThemeConstantOverride("separation", 6);
        _pickerAdvancedFold = ActionButton("picker.action.more", TogglePickerAdvanced, touchBtn ? 78 : 72, touchBtn ? PickerTouchChipHeight : 32);
        _pickerAdvancedFold.Name = "PickerAdvancedFold";
        _pickerAdvancedFold.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _pickerAdvancedFold.ClipText = true;
        _pickerAdvancedFold.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        MenuChromeTheme.StylePlateButton(_pickerAdvancedFold, false, touchBtn ? PickerTouchFont : 12);
        _pickerAdvancedFold.TooltipText = Ui.Tip(Tr("picker.action.more_tip"));
        actionRow.AddChild(_pickerAdvancedFold);
        BuildPickerWorldFormatCard(actionStack, touchBtn);
        actionStack.AddChild(_pickerAdvanced);
        var weatherRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        weatherRow.AddThemeConstantOverride("separation", 6);
        _pickerAdvanced.AddChild(weatherRow);
        weatherRow.AddChild(PickerActionChip("Scenarios / editor", OpenScenarioLibrary, touchBtn ? 168 : 156));
        // The globe here is a map being studied for its borders, and clouds are in the way of it.
        var pickerClouds = PickerWeatherToggle("map_clouds", "Clouds", "Clouds over the world. Press to hide or show them - the same option as in the settings.", 90);
        weatherRow.AddChild(pickerClouds);
        var pickerFog = PickerWeatherToggle("map_mist", "FOG", "Hide or show the visual mist. Unseen provinces remain unseen.", 76);
        pickerFog.Name = "PickerFog";
        weatherRow.AddChild(pickerFog);
        weatherRow.AddChild(PickerNightToggle());

        // The seed the next world is built from. The same seed builds the same world to the
        // digit - which is what a bug report is made of - and a different seed builds a
        // different one out of the same scenario. Changing it asks for a rebuild rather
        // than doing one behind the field: a world is not a small thing to replace.
        var seedRow = new HBoxContainer();
        seedRow.AddThemeConstantOverride("separation", 6);
        _pickerAdvanced.AddChild(seedRow);
        var seedCaption = Title("WORLD SEED", 11, MenuChromeTheme.PaperFaint);
        seedCaption.AutowrapMode = TextServer.AutowrapMode.Off;
        seedCaption.CustomMinimumSize = new Vector2(88, 0);
        seedRow.AddChild(seedCaption);
        _pickerSeed = new LineEdit { Name = "WorldSeedInput", CustomMinimumSize = new Vector2(132, 32) };
        _pickerSeed.MaxLength = 10;
        _pickerSeed.Text = _campaignSeed.ToString();
        Placeholder(_pickerSeed, "Any number");
        MenuChromeTheme.StyleLineEdit(_pickerSeed);
        _pickerSeed.TextChanged += _ => OnPickerSeedChanged();
        _pickerSeed.TextSubmitted += _ => ApplyPickerSeed();
        seedRow.AddChild(_pickerSeed);
        var randomSeed = ActionButton("Random seed", RollPickerSeed, 118, 32);
        MenuChromeTheme.StyleWellButton(randomSeed, false, 12);
        seedRow.AddChild(randomSeed);
        _pickerSeedApply = ActionButton("Rebuild the world", ApplyPickerSeed, 146, 32, true);
        MenuChromeTheme.StylePrimaryCta(_pickerSeedApply, 12, serif: false);
        _pickerSeedApply.Visible = false;
        seedRow.AddChild(_pickerSeedApply);
        _pickerSeedNote = Title("", 11, MenuChromeTheme.BrassHi);
        _pickerSeedNote.AutowrapMode = TextServer.AutowrapMode.Off;
        _pickerSeedNote.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _pickerSeedNote.ClipText = true;
        seedRow.AddChild(_pickerSeedNote);
        RefreshPickerSeedNote();
        QueuePickerActionsLayout();
    }

    private void TogglePickerAdvanced()
    {
        if (_pickerAdvanced is null || !IsInstanceValid(_pickerAdvanced)) return;
        var next = !_pickerAdvanced.Visible;
        if (next) CollapsePickerWorldFormat();
        SetPickerAdvancedExpanded(next);
    }

    private void CollapsePickerAdvanced() => SetPickerAdvancedExpanded(false);

    private void SetPickerAdvancedExpanded(bool expanded)
    {
        if (_pickerAdvanced is null || !IsInstanceValid(_pickerAdvanced)) return;
        _pickerAdvanced.Visible = expanded;
        if (_pickerAdvancedFold is not null && IsInstanceValid(_pickerAdvancedFold))
        {
            var touch = DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true;
            var key = expanded ? "picker.action.more_open" : "picker.action.more";
            var caption = Tr(key);
            _pickerAdvancedFold.Text = caption;
            _pickerAdvancedFold.SetMeta(LocSourceMeta, key);
            _pickerAdvancedFold.SetMeta(LocAppliedMeta, caption);
            MenuChromeTheme.StylePlateButton(_pickerAdvancedFold, expanded, touch ? PickerTouchFont : 12);
        }
        QueuePickerActionsLayout();
    }

    private Button PickerActionChip(string text, Action onPressed, float width)
    {
        var touch = DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        var button = ActionButton(text, onPressed, width, touch ? PickerTouchChipHeight : 32);
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        button.ClipText = true;
        button.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        MenuChromeTheme.StyleWellButton(button, selected: false, fontSize: touch ? PickerTouchFont : 12);
        return button;
    }

    // Finger sizes of the country picker on a phone, in canvas pixels. One is half a dp on the S22
    // (a 1560x720 canvas on an xxhdpi screen): the bar's buttons were 18 dp and "Change" 14 dp, now
    // 30 and 26 dp, and a country row 26 dp; the panels grow upward to hold them.
    private const float PickerRowHeight = 34f;
    private const float PickerTouchChipHeight = 60f, PickerTouchRowHeight = 52f, PickerTouchBeginHeight = 72f;
    private const int PickerTouchFont = 15;

    /// <summary>The night and its lights, off and back: a choice of three, so not one of the flag switches beside it.</summary>
    private Button PickerNightToggle()
    {
        Button button = null!;
        void Sync()
        {
            if (!IsInstanceValid(button)) return;
            button.SetPressedNoSignal(GlobePresentation.NightLightsOn);
            MenuChromeTheme.StylePlateButton(button, GlobePresentation.NightLightsOn, 13);
        }
        button = ActionButton("LIGHTS", () => { ToggleNightLights(); Sync(); }, 86f, 34);
        button.Name = "PickerNightLights";
        button.ToggleMode = true;
        button.ClipText = true;
        button.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        Tip(button, "Cities' lights and the night on the map. Press to hide or show them - the same option as in the settings.");
        button.AccessibilityName = Tr("LIGHTS");
        _pickerLayer.VisibilityChanged += Sync;
        Sync();
        return button;
    }

    private Button PickerWeatherToggle(string setting, string caption, string help, float width)
    {
        var ownCaption = "map.toggle." + caption;
        var labelKey = Simulation.Loc.Has(ownCaption) ? ownCaption : caption;
        Button button = null!;
        button = ActionButton(labelKey, () =>
        {
            var next = !SettingsCatalog.Flag(setting);
            SettingsCatalog.Store(setting, next);
            ApplySetting(setting);
            RefreshMapVisualToggles();
            button.SetPressedNoSignal(next);
            MenuChromeTheme.StylePlateButton(button, next, 13);
        }, MathF.Max(width, 86f), 34);
        button.ToggleMode = true;
        button.ClipText = true;
        button.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        Tip(button, help);
        button.AccessibilityName = Tr(caption);

        void Sync()
        {
            if (!IsInstanceValid(button)) return;
            var on = SettingsCatalog.Flag(setting);
            button.SetPressedNoSignal(on);
            MenuChromeTheme.StylePlateButton(button, on, 13);
        }

        _pickerLayer.VisibilityChanged += Sync;
        Sync();
        return button;
    }

    private Texture2D PickerFlagTexture(string tag)
    {
        var flag = $"flag_{tag.ToLowerInvariant()}";
        var flagPath = SpriteCatalog.TextureOf(flag, $"res://game/gfx/flags/{flag}.png");
        return FlagTexture(tag) ?? (ResourceLoader.Exists(flagPath) ? GD.Load<Texture2D>(flagPath) : null);
    }

    private bool _pickerActionsLayoutInProgress;
    private bool _pickerActionsLayoutDirty;

    private void QueuePickerActionsLayout()
    {
        if (_pickerActionsLayoutInProgress) { _pickerActionsLayoutDirty = true; return; }
        if (_pickerActionsLayoutQueued) return;
        _pickerActionsLayoutQueued = true;
        Callable.From(() => { _pickerActionsLayoutQueued = false; LayoutPickerActions(); }).CallDeferred();
    }

    private void LayoutPickerActions()
    {
        if (_pickerActionsLayoutInProgress || _pickerActionsPanel is null || _pickerActionsStack is null) return;
        _pickerActionsLayoutInProgress = true;
        try
        {
            for (var pass = 0; pass < 2; pass++)
            {
                _pickerActionsLayoutDirty = false;
                var view = Size.X > 100 && Size.Y > 100 ? Size : GetViewportRect().Size;
                if (!float.IsFinite(view.X) || !float.IsFinite(view.Y) || view.X <= 0f || view.Y <= 0f) return;

                if (_pickerCountryPanel is not null)
                {
                    var touchBtn = DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true;
                    if (_pickerResultsFrame is not null)
                    {
                        // On short landscape screens give the dossier more room without
                        // shrinking a single tap target. All results remain scrollable.
                        var touchRows = view.Y < 750f || _pickerMovementsWell is { Visible: true } ? 2 : 3;
                        var targetResultsH = touchBtn ? PickerTouchRowHeight * touchRows + 20f :
                            PickerRowHeight * (view.Y >= 900f ? 4 : 3) + 20f;
                        if (Math.Abs(_pickerResultsFrame.CustomMinimumSize.Y - targetResultsH) > 0.5f)
                            _pickerResultsFrame.CustomMinimumSize = new Vector2(0, targetResultsH);
                    }
                    // Wider on a phone, where the country's card is set in the larger type.
                    var panelWidth = touchBtn ? Mathf.Clamp(view.X * 0.33f, 420f, 520f) : Mathf.Clamp(view.X * 0.28f, 396f, 444f);
                    var panelHeight = Mathf.Clamp(view.Y - 36f, 520f, 920f);
                    var right = view.X - 18f;
                    var leftCountry = right - panelWidth;
                    var topCountry = Mathf.Max(18f, (view.Y - panelHeight) * 0.5f);
                    PlaceHudBounds(_pickerCountryPanel, new(leftCountry, topCountry, panelWidth, panelHeight));
                }

                if (_pickerHeadingPanel is not null)
                {
                    var headingMaxRight = _pickerCountryPanel is not null ? _pickerCountryPanel.OffsetLeft - 18f : view.X - 440f;
                    var headingWidth = Mathf.Clamp(DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true ? 520f : 437f,
                        320f, Mathf.Max(320f, headingMaxRight - 18f));
                    PlaceHudBounds(_pickerHeadingPanel, new(18f, 18f, headingWidth, 88f));
                }

                var authored = InterfaceSkin.Layout(Ui.ForDevice("picker.actions"));
                var left = authored.AnchorLeft * view.X + authored.OffsetLeft;
                var rightEdge = authored.AnchorRight * view.X + authored.OffsetRight;
                if (_pickerCountryPanel is not null)
                    rightEdge = Mathf.Min(rightEdge, _pickerCountryPanel.OffsetLeft - 18f);
                var bottom = Mathf.Min(authored.AnchorBottom * view.Y + authored.OffsetBottom,
                    view.Y - Mathf.Clamp(Ui.Metric("picker.actions_bottom_inset", 36), 18, 120));
                var height = Mathf.Max(78, Mathf.Max(_pickerActionsPanel.GetCombinedMinimumSize().Y,
                    _pickerActionsStack.GetCombinedMinimumSize().Y + 10));
                var bounds = ResponsiveHudLayout.Fit(new(left, bottom - height, Mathf.Max(180, rightEdge - left), height), view.X, view.Y);
                PlaceHudBounds(_pickerActionsPanel, bounds);
                if (!_pickerActionsLayoutDirty) break;
            }
        }
        finally { _pickerActionsLayoutInProgress = false; _pickerActionsLayoutDirty = false; }
    }

    /// <summary>What the seed field says, if it says a number at all.</summary>
    private bool PickerSeedParsed(out int seed)
    {
        return CampaignSeedSelection.TryParse(_pickerSeed.Text, out seed);
    }

    private void OnPickerSeedChanged()
    {
        RefreshPickerSeedNote();
    }

    private void RefreshPickerSeedNote()
    {
        if (_campaign is null) return;
        if (!PickerSeedParsed(out var seed))
        {
            _pickerSeedApply.Visible = false;
            _pickerSeedNote.Text = Tr("A seed is any whole number.");
            return;
        }
        var stale = seed != _campaign.Seed;
        _pickerSeedApply.Visible = stale;
        // Nothing to explain when the field already names the world on screen: the note
        // exists for the moment the two stop agreeing, which is when a decision is needed.
        _pickerSeedNote.Text = stale ? Tr("A new seed builds a new world.") : "";
    }

    private void RollPickerSeed()
    {
        // Not the campaign's own generator: that one exists to make worlds reproducible,
        // and a dice that rolled the same world every time would be a strange dice.
        var rolled = CampaignSeedSelection.Roll();
        _pickerSeed.Text = rolled.ToString();
        RefreshPickerSeedNote();
    }

    private async void ApplyPickerSeed()
    {
        if (_isLoading || !PickerSeedParsed(out var seed) || seed == _campaign.Seed) return;
        var previousSeed = _campaignSeed;
        _campaignSeed = seed;
        _campaignSeedChosen = true;
        var rebuilt = _pickerScenarioEntry is null
            ? await RebuildCampaignWithLoading()
            : await RebuildAuthoredScenarioWithLoading(_pickerScenarioEntry);
        if (!rebuilt)
        {
            _campaignSeed = _campaign.Seed == seed ? seed : previousSeed;
            RefreshPickerSeedNote();
            return;
        }
        // The old world's countries are gone with it, and the one the player had highlighted
        // was one of them.
        _pickerNation = null;
        _pickerSubheading.Text = $"{_campaign.Date.Display()} · {Tr("Click the map or search")}";
        SetPickerNation(_campaign.Player, true);
        RefreshPickerWorldFormatSummary();
        RefreshPickerSeedNote();
    }

    private async void OpenCountryPicker()
    {
        // Built on first open: the picker is 2 980 ms - the single most expensive thing in the
        // interface pass - and it is only ever seen after a click on Singleplayer. See
        // EnsureScreen.
        EnsureScreen("picker", BuildCountryPicker);
        // A new game is a new world.
        //
        // Returning to the main menu only hid the campaign, so picking a country again
        // dropped the player into the one they had just left - same date, same armies, same
        // war - which is not what "Singleplayer" says on the button. The world is rebuilt
        // here rather than when the menu opens, so looking at the menu costs nothing and
        // only actually starting a game throws the old campaign away.
        if (_isLoading) return;
        if (_campaignInProgress && !await RebuildCampaignWithLoading()) return;

        _pickerHotseatMode = false;
        _pickerFreeProgression = _campaign.HistoricalEra?.FreeProgression == true;
        _campaign.IsPaused = true;
        _menuLayer.Visible = false;
        _hudLayer.Visible = false;
        _pickerLayer.Visible = true;
        _sidePanel.Visible = false;
        _pickerSearch.Text = Tr("");
        if (_pickerResultsScroll is not null) _pickerResultsScroll.ScrollVertical = 0;
        _pickerHeading.Text = Tr("SELECT A COUNTRY");
        // Display, not ToString: the bare date is the invariant one that goes into save
        // files, so interpolating it here put an English month beside a translated
        // sentence on the first screen of every campaign.
        _pickerSubheading.Text = $"{_campaign.Date.Display()} · {Tr("Click the map or search")}";
        _pickerSeats.Visible = false;
        _pickerSeatToggle.Visible = false;
        CollapsePickerMovements();
        CollapsePickerWorldFormat();
        CollapsePickerAdvanced();
        SyncPickerMapSelection();
        SyncPickerTempoSelection();
        SyncPickerMechanicsRow();
        SetPickerNation(_pickerNation ?? _campaign.Player, true);
        RefreshPickerSeedNote();
        Ui.FocusInputIfDesktop(_pickerSearch);
    }

    /// <summary>
    /// A capital's name in the player's language.
    ///
    /// Asked for under "capital.Kyiv" before "Kyiv", because a capital and a region can be
    /// the same word and the table is flat: Kyiv is a city and an oblast, and the oblast's
    /// file is read later, so the city inherited "Kyiv Oblast". Everywhere the two agree -
    /// which is everywhere else - the plain name answers and nothing extra is needed.
    /// </summary>
    private string CapitalName(Simulation.Nation nation) => CountryNames.Capital(nation, _campaign);

    private void SetPickerNation(Nation nation, bool focus)
    {
        if (nation is null) return;
        if (_pickerNation != nation && _pickerDossierScroll is not null) _pickerDossierScroll.ScrollVertical = 0;
        _pickerNation = nation;
        _selectedNation = nation;
        _globe.ClearSelection();
        _globe.HighlightNation(nation.MapIndex);

        var rank = 1 + _campaign.Nations.Count(other => other.Gdp > nation.Gdp);
        var tier = Tr(rank <= 8 ? "great power"
            : rank <= 24 ? "major power"
            : rank <= 80 ? "regional power"
            : "minor power");
        var states = _campaign.States.Count(state => state.NationMapIndex == nation.MapIndex);
        if (nation.Landless) tier = Tr("movement without land");
        if (focus && CapitalCore.HasSeat(_campaign, nation))
            _globe.FocusOn(CapitalCore.EffectiveLatitude(_campaign, nation), CapitalCore.EffectiveLongitude(_campaign, nation),
                states <= 2 ? 6.5f : states <= 5 ? 7.3f : 8.4f);
        var armies = _campaign.Armies.Where(army => army.NationId == nation.Id).ToArray();
        var divisions = armies.Sum(army => army.Divisions);
        var tierLine = Simulation.Loc.Format("№ {0} · {1} · {2}", rank, nation.Tag, tier);
        var prestigeRounded = MathF.Round(nation.Prestige).ToString("N0", Simulation.Loc.Culture);
        var eqPrestigeRounded = MathF.Round(PrestigeSystem.ComputeEquilibrium(_campaign, nation)).ToString("N0", Simulation.Loc.Culture);
        var prestigeLine = Simulation.Loc.Format("aaa.ui.picker_prestige_line_fmt", prestigeRounded, eqPrestigeRounded);
        var prestigeTip = Simulation.Loc.Format("aaa.ui.picker_prestige_tip_fmt", prestigeRounded, eqPrestigeRounded);
        _pickerDossier?.SetNationHeader(nation.MapName, tierLine, nation.Tag, PickerFlagTexture(nation.Tag), prestigeLine, prestigeTip, nation.Color);
        if (_pickerLeaderBox is not null)
        {
            ClearRuntimeChildren(_pickerLeaderBox);
            var leaderHeader = BuildGrandStrategyLeaderHeader(nation, compact: InterfaceScale.CompactCanvas);
            CountryPickerDossier.WarmSubtree(leaderHeader);
            _pickerLeaderBox.AddChild(leaderHeader);
        }

        if (_pickerDossier is not null)
        {
            if (nation.Landless)
            {
                var hqRegion = MovementRules.RegionName(_campaign, nation.Movement.HeadquartersStateMapIndex);
                var hostName = Movements.HostOf(_campaign, nation)?.MapName ?? "—";
                var chips = new (string, string)[]
                {
                    (Tr("Headquarters"), $"{hqRegion}, {hostName}"),
                    (Tr("Cadres"), Fmt.People(nation.Movement.Cadres)),
                    (Tr("Standing"), Fmt.Percent(nation.Movement.Legitimacy)),
                    (Tr("Treasury"), Fmt.Money(nation.Treasury))
                };
                var note = Tr("No land: it campaigns, raises money and rises up to take some.");
                _pickerDossier.SetStats(chips, note);
            }
            else
            {
                var gdpPc = ShellCornerTelemetry.FormatGdpPerCapita(nation.Gdp, nation.Population);
                var chips = new (string, string)[]
                {
                    (Tr("Capital"), CapitalName(nation)),
                    (Tr("Population"), Fmt.People(nation.Population)),
                    (Tr("GDP"), Fmt.Money(nation.Gdp)),
                    (Tr("GDP per head"), gdpPc),
                    (Tr("Treasury"), Fmt.Money(nation.Treasury)),
                    (Tr("Stability"), Fmt.Percent(nation.Stability)),
                    (Tr("Regions"), states.ToString("N0", Simulation.Loc.Culture)),
                    (Tr("Divisions"), divisions.ToString("0.#", Simulation.Loc.Culture))
                };
                var chipTips = new[]
                {
                    $"{Tr("Capital")}{DealOrForce.Simulation.Loc.Colon}{CapitalName(nation)}",
                    Simulation.Loc.Format("aaa.ui.picker_pop_tip_fmt", Fmt.PeopleExact(nation.Population), states),
                    Simulation.Loc.Format("aaa.ui.picker_gdp_tip_fmt", Fmt.MoneyExact(nation.Gdp), rank, gdpPc),
                    $"{Tr("GDP per head")}{Simulation.Loc.Colon}{gdpPc}",
                    $"{Tr("Treasury")}{DealOrForce.Simulation.Loc.Colon}{Fmt.MoneyExact(nation.Treasury)}",
                    $"{Tr("Stability")}{Simulation.Loc.Colon}{Fmt.Percent(nation.Stability)}",
                    $"{Tr("Regions")}{DealOrForce.Simulation.Loc.Colon}{states.ToString("N0", Simulation.Loc.Culture)}",
                    $"{Tr("Divisions")}{DealOrForce.Simulation.Loc.Colon}{divisions.ToString("0.#", Simulation.Loc.Culture)}"
                };
                var identityBrief = _campaign.FeatureEnabled("state_identity")
                    ? Simulation.StateIdentity.Brief(_campaign, nation)
                    : "";
                _pickerDossier.SetStats(chips, identityBrief, chipTips);
            }
        }
        _pickerLocation.Text = Platform.PlatformProfile.Current.IsTouchPrimary
            ? Tr("mobile.override.country_picker_hint")
            : Tr("Click a country on the map, or search for it by name.");
        _pickerBegin.Text = _pickerHotseatMode
            ? Simulation.Loc.Format("START HOTSEAT · {0} PLAYERS", _campaign.HumanSeats.Count)
            : Simulation.Loc.Format("BEGIN AS {0}", nation.Tag);
        _pickerBegin.Disabled = _pickerHotseatMode && _campaign.HumanSeats.Count < 2;
        _pickerSeatToggle.Text = _campaign.HumanSeats.Contains(nation.Id)
            ? Simulation.Loc.Format("REMOVE {0}", nation.Tag)
            : Simulation.Loc.Format("ADD {0} AS PLAYER", nation.Tag);
        MenuChromeTheme.StylePlateButton(_pickerSeatToggle, _campaign.HumanSeats.Contains(nation.Id), 13);
        RefreshPickerSeats();
        RebuildPickerResults();
        QueuePickerActionsLayout();
    }

    private void RebuildPickerResults()
    {
        if (_campaign is null || _pickerResults is null) return;
        var query = _pickerSearch?.Text?.Trim() ?? "";
        var playable = _campaign.Nations
            .Where(nation => _campaign.StatesOf(nation).Length > 0 || PlayableMovement(nation))
            .ToArray();
        var gdpOrder = playable
            .Where(n => !n.Landless)
            .OrderByDescending(n => n.Gdp)
            .Select((n, idx) => (n.Id, Rank: idx + 1))
            .ToDictionary(x => x.Id, x => x.Rank);

        var filtered = playable
            .Where(nation => query.Length == 0 ||
                nation.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                nation.MapName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                nation.Tag.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                Simulation.StateIdentity.Caption(_campaign, nation, true)
                    .Contains(query, StringComparison.OrdinalIgnoreCase) ||
                Simulation.StateIdentity.Caption(_campaign, nation, false)
                    .Contains(query, StringComparison.OrdinalIgnoreCase));

        // Caption matching can resolve culture and religion. Evaluate it once per search.
        if (query.Length != 0) filtered = filtered.ToArray();
        var maxRows = query.Length == 0 ? 16 : 24;
        var ordered = query.Length == 0
            ? filtered.Where(n => !n.Landless).OrderByDescending(n => n.Gdp)
            : filtered
                .OrderByDescending(n => string.Equals(n.Tag, query, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(n => n.MapName.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                .ThenBy(n => n.Landless)
                .ThenByDescending(n => n.Gdp);
        var allMatchedCount = query.Length == 0 ? gdpOrder.Count : filtered.Count();
        var matches = ordered.Take(maxRows).ToArray();

        if (_pickerResultsCount is not null)
        {
            _pickerResultsCount.Text = query.Length == 0
                ? Simulation.Loc.Format("aaa.ui.picker_results_browse_fmt", matches.Length, allMatchedCount)
                : Simulation.Loc.Format("aaa.ui.picker_results_search_fmt", allMatchedCount);
            _pickerResultsCount.TooltipText = Ui.Tip(Tr("aaa.ui.picker_scroll_hint"));
        }

        _pickerEmpty.Visible = matches.Length == 0;
        if (_pickerEmpty.Visible) _pickerEmpty.Text = Tr("aaa.ui.picker_results_none");
        for (var i = matches.Length; i < _pickerRows.Count; i++)
        {
            _pickerRows[i].Button.Hide();
            _pickerRows[i].Nation = null;
            _pickerRows[i].Flag.Texture = null;
        }
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        for (var i = 0; i < matches.Length; i++)
        {
            var nation = matches[i];
            var picked = _pickerHotseatMode ? _campaign.HumanSeats.Contains(nation.Id) : nation == _pickerNation;
            var rankBadge = !nation.Landless && gdpOrder.TryGetValue(nation.Id, out var r) ? $"№{r}" : "★";
            var displayName = nation.MapName;
            if (i == _pickerRows.Count) _pickerRows.Add(CreatePickerResult(i, touch));
            var row = _pickerRows[i];
            row.Nation = nation;
            var button = row.Button;
            button.Show();
            row.Rank.Text = rankBadge;
            row.Flag.Texture = PickerFlagTexture(nation.Tag);
            row.Title.Text = displayName;
            row.Tag.Text = nation.Tag;
            if (row.Selected != picked)
            {
                row.Selected = picked;
                if (picked) MenuChromeTheme.StylePlateButton(button, active: true);
                else
                {
                    MenuChromeTheme.StyleWellButton(button, selected: false);
                    button.AddThemeStyleboxOverride("normal", row.Resting);
                }
                row.Title.AddThemeColorOverride("font_color", picked ? MenuChromeTheme.Highlight : MenuChromeTheme.Paper);
                row.Tag.AddThemeColorOverride("font_color", picked ? MenuChromeTheme.BrassHi : MenuChromeTheme.PaperFaint);
            }
            button.AccessibilityName = $"{rankBadge} · {nation.Tag} · {displayName}";
            button.TooltipText = Ui.Tip(nation.Landless
                ? Simulation.Loc.Format("aaa.ui.picker_row_movement_tip_fmt",
                    displayName, nation.Tag, Fmt.People(nation.Movement.Cadres), Fmt.Percent(nation.Movement.Legitimacy))
                : Simulation.Loc.Format("aaa.ui.picker_row_tip_fmt",
                    displayName, nation.Tag, rankBadge.TrimStart('№'),
                    Fmt.Money(nation.Gdp), Fmt.People(nation.Population),
                    MathF.Round(nation.Prestige).ToString("N0", Simulation.Loc.Culture)));
            if (query.Length == 0 && nation == _pickerNation)
                Callable.From(() =>
                {
                    if (IsInstanceValid(button) && button.IsVisibleInTree() && row.Nation == _pickerNation)
                        _pickerResultsScroll.EnsureControlVisible(button);
                }).CallDeferred();
        }

        if (_pickerMovements is null) return;
        _pickerMovementsBox.Visible = _campaign.Nations.Any(PlayableMovement);
        if (!_pickerMovementsBox.Visible || _pickerMovementsWell is not { Visible: true })
            return;
        SyncPickerMovements();
    }

    // Rebind a short list of rows instead of rebuilding its nodes on every map
    // click. The callback always reads the nation currently assigned to the row.
    private sealed record PickerResult(Button Button, Label Rank, TextureRect Flag, Label Title,
        Label Tag, StyleBoxFlat Resting)
    {
        internal Nation Nation;
        internal bool? Selected;
    }

    private PickerResult CreatePickerResult(int index, bool touch)
    {
        PickerResult row = null;
        var button = ActionButton("", () => SetPickerNation(row.Nation, true), 0, touch ? PickerTouchRowHeight : PickerRowHeight);
        button.Name = "PickerCountryRow" + index;
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        button.ClipContents = true;
        _pickerResults.AddChild(button);
        var cells = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        button.AddChild(cells);
        cells.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        cells.OffsetLeft = 7;
        cells.OffsetRight = -9;
        cells.AddThemeConstantOverride("separation", 9);
        Label Column(string id, int size, Color colour, int width = 0)
        {
            var label = new Label
            {
                Name = id, MouseFilter = MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(width, 0),
                AutowrapMode = TextServer.AutowrapMode.Off, ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                SizeFlagsHorizontal = width == 0 ? SizeFlags.ExpandFill : SizeFlags.ShrinkBegin
            };
            MenuChromeTheme.StyleExistingLabel(label, size, colour, tabular: width > 0);
            cells.AddChild(label);
            return label;
        }
        var rank = Column("PickerRank", touch ? 13 : 12, MenuChromeTheme.BrassHi, touch ? 45 : 40);
        rank.HorizontalAlignment = HorizontalAlignment.Right;
        var flag = new TextureRect
        {
            Name = "PickerFlag", MouseFilter = MouseFilterEnum.Ignore,
            CustomMinimumSize = touch ? new Vector2(37, 26) : new Vector2(29, 21),
            SizeFlagsVertical = SizeFlags.ShrinkCenter, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            TextureFilter = CanvasItem.TextureFilterEnum.LinearWithMipmaps
        };
        cells.AddChild(flag);
        var name = Column("PickerCountryTitle", touch ? PickerTouchFont : 14, MenuChromeTheme.Paper);
        var tag = Column("PickerCountryTag", touch ? 14 : 12, MenuChromeTheme.PaperFaint, touch ? 42 : 38);
        tag.HorizontalAlignment = HorizontalAlignment.Right;
        var resting = new StyleBoxFlat
        {
            BgColor = index % 2 == 0 ? MenuChromeTheme.BodyBottom : MenuChromeTheme.WellBottom,
            BorderColor = MenuChromeTheme.RuleLight, BorderWidthBottom = 1
        };
        row = new PickerResult(button, rank, flag, name, tag, resting);
        return row;
    }

    private void CollapsePickerMovements()
    {
        if (_pickerMovementsWell is not null) _pickerMovementsWell.Visible = false;
        if (_pickerMovementsFold is not null) MenuChromeTheme.StylePlateButton(_pickerMovementsFold, false, 12);
    }

    private void SyncPickerMovements()
    {
        if (_campaign is null || _pickerMovements is null) return;
        if (ReferenceEquals(_pickerMovementsCampaign, _campaign) && _pickerMovementButtons.Count > 0)
        {
            foreach (var (movement, button) in _pickerMovementButtons)
            {
                if (!IsInstanceValid(button)) continue;
                var picked = movement == _pickerNation;
                if (picked)
                    MenuChromeTheme.StylePlateButton(button, active: true, fontSize: 12);
                else
                    MenuChromeTheme.StyleWellButton(button, selected: false, fontSize: 12);
            }
            return;
        }

        _pickerMovementsCampaign = _campaign;
        _pickerMovementButtons.Clear();
        foreach (var child in _pickerMovements.GetChildren())
        {
            _pickerMovements.RemoveChild(child);
            child.QueueFree();
        }
        // Alphabetical, so a movement stands where a reader looks for it rather than where the
        // nation list happened to load it.
        var movements = _campaign.Nations.Where(PlayableMovement).OrderBy(movement => movement.DisplayName).ToArray();
        _pickerMovementsBox.Visible = movements.Length > 0;
        foreach (var movement in movements)
        {
            var captured = movement;
            var picked = movement == _pickerNation;
            var button = ActionButton(movement.DisplayName, () => SetPickerNation(captured, true), 0, 28, picked);
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            button.ClipText = true;
            // Clipped mid-word read as a typo ("Ambazonia Interi"); an ellipsis reads as "more".
            button.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            if (picked)
                MenuChromeTheme.StylePlateButton(button, active: true, fontSize: 12);
            else
                MenuChromeTheme.StyleWellButton(button, selected: false, fontSize: 12);
            // Its own flag on the button, loaded lazily when the player expands the movement drawer.
            var flag = $"flag_{movement.Tag.ToLowerInvariant()}";
            var flagPath = SpriteCatalog.TextureOf(flag, $"res://game/gfx/flags/{flag}.png");
            button.Icon = FlagTexture(movement.Tag) ??
                (ResourceLoader.Exists(flagPath) ? GD.Load<Texture2D>(flagPath) : null);
            button.ExpandIcon = false;
            button.AddThemeConstantOverride("icon_max_width", 24);
            button.TooltipText = Ui.Tip(movement.DisplayName + "\n" +
                Simulation.Loc.Get(Movements.DefinitionOf(movement)?.Description ?? ""));
            _pickerMovements.AddChild(button);
            _pickerMovementButtons.Add((movement, button));
        }
    }

    /// <summary>A movement without land that its definition lets a player be.</summary>
    private static bool PlayableMovement(Nation nation) =>
        nation.Landless && !nation.Movement.Dissolved && Movements.DefinitionOf(nation)?.Playable == true;

    private void PickRandomNation()
    {
        var eligible = _campaign.Nations
            .Where(nation => _campaign.States.Count(state => state.NationMapIndex == nation.MapIndex) >= 3)
            .ToArray();
        if (eligible.Length == 0) return;
        SetPickerNation(eligible[Random.Shared.Next(eligible.Length)], true);
    }

    private void BeginPickedCampaign()
    {
        if (_pickerNation is null) return;
        if (_pickerHotseatMode && _campaign.HumanSeats.Count < 2) return;
        if (!PreparePickerWorld()) return;
        if (_pickerHotseatMode)
        {
            _campaign.TakeSeat(0);
        }
        else
        {
            _campaign.ConfigureSinglePlayer(_pickerNation.Id);
        }
        ApplyPickerMechanics();
        StartLocalPoliticalCareers(observing: false);
        _campaignInProgress = true;
        BeginSession();
    }

    /// <summary>
    /// The world with nobody steering it: every nation goes to the computer (the console's
    /// "observe" does the same), the session begins, and observer mode takes the controls out
    /// of the way and starts the clock.
    /// </summary>
    private void BeginObserving()
    {
        if (!PreparePickerWorld()) return;
        foreach (var nation in _campaign.Nations) nation.IsHuman = false;
        _campaign.HumanSeats.Clear();
        _campaign.SetPlayer(-1);
        _campaign.ObserverMode = true;
        _observerWatched = null;
        _observerReturnNationId = -1;
        Simulation.FrontPlanner.AssignAi(_campaign);
        ApplyPickerMechanics();
        StartLocalPoliticalCareers(observing: true);
        _campaignInProgress = true;
        BeginSession();
        _identityTag.Text = Tr("Observer mode");
        SetObserverMode(true);
    }

    private void TogglePickerSeat()
    {
        if (!_pickerHotseatMode || _pickerNation is null) return;
        if (_campaign.HumanSeats.Contains(_pickerNation.Id))
            _campaign.RemoveHumanSeat(_pickerNation.Id);
        else
            _campaign.AddHumanSeat(_pickerNation.Id);
        SetPickerNation(_pickerNation, false);
    }

    private void RefreshPickerSeats()
    {
        if (_pickerSeats is null) return;
        foreach (var child in _pickerSeats.GetChildren()) child.QueueFree();
        if (!_pickerHotseatMode) return;
        _pickerSeats.AddChild(Title(Simulation.Loc.Format("picker.human_seats", _campaign.HumanSeats.Count), 11, MenuChromeTheme.PaperFaint));
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 4);
        _pickerSeats.AddChild(row);
        foreach (var nationId in _campaign.HumanSeats.Take(5))
        {
            var nation = _campaign.NationById(nationId);
            if (nation is null) continue;
            var captured = nation;
            var chip = ActionButton($"× {nation.Tag}", () =>
            {
                _campaign.RemoveHumanSeat(captured.Id);
                SetPickerNation(_pickerNation ?? _campaign.Player, false);
            }, 56, 26);
            MenuChromeTheme.StyleWellButton(chip, false, 12);
            row.AddChild(chip);
        }
    }

    private void UpdatePickerLocation(GlobePick pick)
    {
        var region = pick.State is null
            ? Simulation.Loc.Get("Unmapped region")
            : pick.State.DisplayName + " · " + Simulation.Loc.Get(pick.State.Kind);
        var province = pick.ProvinceId > 0
            ? Simulation.Loc.Format("picker.province_number", pick.ProvinceId)
            : Simulation.Loc.Get("picker.loading_provinces");
        _pickerLocation.Text = Simulation.Loc.Format("Selected: {0} · {1}", region, province);
    }
}
