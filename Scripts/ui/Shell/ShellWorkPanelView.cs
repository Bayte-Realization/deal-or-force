using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

/// <summary>
/// Step 6 Left Dossier (Country, Region, Foreign Country) in the Wave 2 campaign shell:
/// chamfered antique-brass frame docked at x = rail.Right + 8, wider for touch text,
/// natural-aspect flag or brass-ringed category emblem, display title + subtitle,
/// Back/Pin/Close header buttons, 3 inlaid KPI headline cards, flush folder tabs joined cleanly
/// to the body well, explicit 16px scrollbar clearance with ClipContents, and a responsive
/// two-row footer with brass-rimmed primary CTA.
/// </summary>
internal sealed partial class ShellWorkPanelView
{
    public enum DossierMode { None, Country, Region }

    private readonly ShellContext _ctx;

    private PanelContainer _panel;
    private Control _emblemHost;
    private TextureRect _flagTex;
    private Control _flagEdge;
    private PanelContainer _roundEmblem;
    private TextureRect _roundEmblemIcon;
    private Label _titleLabel, _countryHeading;
    private Label _subtitleLabel;
    private HBoxContainer _headerActions;
    private Button _backBtn;
    private Button _pinBtn;
    private Button _closeBtn;

    private HBoxContainer _figuresRow;
    private readonly Label[] _figMainLabels = new Label[3];
    private readonly Label[] _figSubLabels = new Label[3];

    private HBoxContainer _tabsRow;
    private readonly List<Button> _tabButtons = new();
    private ScrollContainer _bodyScroll;
    private MarginContainer _bodyMargin;
    private VBoxContainer _bodyRows;
    private VBoxContainer _footerHost;
    private Label _feedbackLabel;

    private DossierMode _mode = DossierMode.None;
    private int _activeTab;
    private bool _pinned;
    private int _targetNationId = -1;
    private int _targetStateMapIndex = -1;
    private int _targetProvinceId = -1;
    private ShellLayoutProfile _profile;
    private int? _lastBuildHash;
    private string _lastTabSig = "";
    private readonly Dictionary<int, int> _rankByNationCache = new();
    private (Campaign World, int Day, int Rev, int WarRev) _rankCacheStamp;
    private readonly List<(string Caption, bool Primary, Action OnClick)> _pendingFooterActions = new();

    public bool IsVisible => _panel is { Visible: true };
    public bool IsPinned => _pinned;
    public DossierMode Mode => _mode;

    public ShellWorkPanelView(ShellContext ctx) => _ctx = ctx;

    public void Build()
    {
        _panel = new PanelContainer { Name = "ShellWorkPanel", Visible = false, ClipContents = true, MouseFilter = Control.MouseFilterEnum.Stop };
        _panel.AddThemeStyleboxOverride("panel", _ctx.NineSlice("plate_brass_9s", 16, 14, 12, 14, 10, "shell.body_top", "shell.brass_hi", 3));
        _ctx.Root.AddChild(_panel);
        ChromePlateArt.AttachSurfaceTexture(_panel, "linen", 0.30f);

        var frame = new Control { Name = "WorkPanelFrame", ClipContents = true, CustomMinimumSize = Vector2.Zero, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        _panel.AddChild(frame);

        if (_ctx.LoadTexture(SpriteCatalog.TextureOf("shell_dossier_header", "res://game/gfx/interface/shell/dossier_paper_header.png")) is { } hdrTex)
        {
            var hdrBg = new TextureRect
            {
                Texture = hdrTex, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
                Modulate = Ui.Colour("shell.paper", 0.20f), MouseFilter = Control.MouseFilterEnum.Ignore, AnchorRight = 1f, OffsetBottom = 96f
            };
            frame.AddChild(hdrBg);
        }

        var rootCol = new VBoxContainer { ClipContents = true };
        rootCol.AddThemeConstantOverride("separation", 6);
        rootCol.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        frame.AddChild(rootCol);

        BuildHeader(rootCol);
        BuildFiguresRow(rootCol);
        _headlineRule = ShellContext.CreateRuledLine(11, "shell.ruled_stroke", 1.5f, 4f);
        rootCol.AddChild(_headlineRule);

        // Flush tab strip joined directly to the recessed body well (zero seam)
        var tabsAndBody = new VBoxContainer { Name = "WorkPanelTabsAndBody", ClipContents = true, SizeFlagsVertical = Control.SizeFlags.ExpandFill, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        tabsAndBody.AddThemeConstantOverride("separation", 0);
        rootCol.AddChild(tabsAndBody);

        _tabsRow = new HBoxContainer { Name = "WorkPanelTabs", ClipContents = true };
        _tabsRow.AddThemeConstantOverride("separation", 3);
        tabsAndBody.AddChild(_tabsRow);

        var bodyWell = new PanelContainer { Name = "WorkPanelBodyWell", ClipContents = true, SizeFlagsVertical = Control.SizeFlags.ExpandFill, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        var bodyBox = new StyleBoxFlat
        {
            BgColor = Ui.Colour("shell.body_bottom"), BorderColor = Ui.Colour("shell.engrave"),
            ContentMarginLeft = 10, ContentMarginRight = 4, ContentMarginTop = 8, ContentMarginBottom = 8
        };
        bodyBox.SetBorderWidthAll(1);
        bodyBox.SetCornerRadiusAll(2);
        bodyWell.AddThemeStyleboxOverride("panel", bodyBox);
        tabsAndBody.AddChild(bodyWell);

        _bodyScroll = new ScrollContainer { Name = "WorkPanelBodyScroll", ClipContents = true, SizeFlagsVertical = Control.SizeFlags.ExpandFill, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        bodyWell.AddChild(_bodyScroll);
        _bodyScroll.GetVScrollBar().Changed += UpdateRegionPageButtons;
        _bodyScroll.GetVScrollBar().ValueChanged += _ => UpdateRegionPageButtons();

        // Explicit >=16px right scrollbar clearance so controls never collide with scrollbar/border
        _bodyMargin = new MarginContainer { Name = "WorkPanelBodyMargin", ClipContents = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _bodyMargin.AddThemeConstantOverride("margin_right", 16);
        _bodyMargin.AddThemeConstantOverride("margin_bottom", 4);
        _bodyScroll.AddChild(_bodyMargin);

        _bodyRows = new VBoxContainer { Name = "WorkPanelBodyRows", ClipContents = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _bodyRows.AddThemeConstantOverride("separation", 5);
        _bodyMargin.AddChild(_bodyRows);

        _feedbackLabel = new Label { Text = "", Visible = false, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _feedbackLabel.AddThemeFontOverride("font", _ctx.Font("shell.sans"));
        _feedbackLabel.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        _feedbackLabel.AddThemeColorOverride("font_color", Ui.Colour("shell.state.warning_text"));
        rootCol.AddChild(_feedbackLabel);

        _footerHost = new VBoxContainer { Name = "WorkPanelFooterHost", ClipContents = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _footerHost.AddThemeConstantOverride("separation", 5);
        rootCol.AddChild(_footerHost);
    }

    private void BuildHeader(VBoxContainer parent)
    {
        _countryHeading = new Label { Name = "ShellCountryHeading", Visible = false };
        DiplomaticBrief.WrapTitle(_countryHeading);
        _countryHeading.AddThemeFontOverride("font", _ctx.Font("shell.serif_semibold"));
        _countryHeading.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        parent.AddChild(_countryHeading);
        var head = new HBoxContainer { ClipContents = true };
        head.AddThemeConstantOverride("separation", 8);
        parent.AddChild(head);

        _emblemHost = new Control { Name = "ShellDossierEmblem", CustomMinimumSize = new Vector2(54, 44), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, ClipContents = true };
        head.AddChild(_emblemHost);

        _flagTex = new TextureRect
        {
            Material = FlagClothPresentation.Material,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _emblemHost.AddChild(_flagTex);

        _flagEdge = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        _flagEdge.Draw += () =>
        {
            var sz = _flagEdge.Size;
            if (sz.X > 2 && sz.Y > 2) _flagEdge.DrawRect(new Rect2(0, 0, sz.X, sz.Y), Ui.Colour("shell.brass_hi", 0.85f), filled: false, width: 1f);
        };
        _emblemHost.AddChild(_flagEdge);

        _roundEmblem = new PanelContainer { Visible = false };
        _roundEmblem.AddThemeStyleboxOverride("panel", _ctx.NineSlice("round_bezel", 0, 10, 10, 10, 10, "shell.plate_top", "shell.brass", 24));
        _roundEmblem.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _emblemHost.AddChild(_roundEmblem);

        _roundEmblemIcon = new TextureRect { Texture = _ctx.Icon("icon_region"), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, Modulate = Ui.Colour("shell.icon") };
        _roundEmblem.AddChild(_roundEmblemIcon);

        var titles = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        titles.AddThemeConstantOverride("separation", 1);
        head.AddChild(titles);

        _titleLabel = new Label { Text = "", AutowrapMode = TextServer.AutowrapMode.Off, ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        _titleLabel.AddThemeFontOverride("font", _ctx.Font("shell.serif_semibold"));
        _titleLabel.AddThemeFontSizeOverride("font_size", Ui.Text(21));
        _titleLabel.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        titles.AddChild(_titleLabel);

        _subtitleLabel = new Label { Text = "", AutowrapMode = TextServer.AutowrapMode.WordSmart, MaxLinesVisible = 2, ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        _subtitleLabel.AddThemeFontOverride("font", _ctx.Font("shell.sans"));
        _subtitleLabel.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        _subtitleLabel.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
        titles.AddChild(_subtitleLabel);

        var touchInit = _ctx.IsTouchMode?.Invoke() ?? (DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true);
        _headerActions = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ShrinkBegin };
        _headerActions.AddThemeConstantOverride("separation", touchInit ? 6 : 4);
        head.AddChild(_headerActions);

        _backBtn = CreateHeaderIconButton("icon_shell_back", Loc.Get("Back"), () => _ctx.NavigateBack?.Invoke(), touchInit);
        _pinBtn = CreateHeaderIconButton("icon_shell_pin", Loc.Get("Pin or unpin headline"), () => { _pinned = !_pinned; UpdatePinButtonState(); }, touchInit);
        _pinBtn.Name = "PinShellWorkPanel";
        _closeBtn = CreateHeaderIconButton("icon_shell_close", Loc.Get("Close"), Close, touchInit);
        _closeBtn.Name = "CloseShellWorkPanel";
        _headerActions.AddChild(_backBtn);
        _headerActions.AddChild(_pinBtn);
        _headerActions.AddChild(_closeBtn);
    }

    private Button CreateHeaderIconButton(string iconName, string tip, Action onClick, bool touch)
    {
        var sz = touch ? 42f : 32f;
        var inset = touch ? 9f : 7f;
        var btn = new Button { CustomMinimumSize = new Vector2(sz, sz), SizeFlagsVertical = Control.SizeFlags.ShrinkBegin, MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None, TooltipText = Ui.Tip(tip) };
        btn.AddThemeStyleboxOverride("normal", _ctx.BorderedBox("shell.well", "shell.engrave", 1, 2, 0, 0, 0, 0));
        btn.AddThemeStyleboxOverride("hover", _ctx.BorderedBox("shell.plate_hover", "shell.brass_hi", 1, 2, 0, 0, 0, 0));
        btn.AddThemeStyleboxOverride("pressed", _ctx.PressedWellStyle());
        btn.Pressed += () => { _ctx.PlayCue?.Invoke("ui_select"); onClick(); };

        var tex = new TextureRect { Texture = _ctx.Icon(iconName), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, Modulate = Ui.Colour("shell.paper_muted"), MouseFilter = Control.MouseFilterEnum.Ignore };
        tex.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        tex.OffsetLeft = inset; tex.OffsetRight = -inset; tex.OffsetTop = inset; tex.OffsetBottom = -inset;
        btn.AddChild(tex);
        return btn;
    }

    private void BuildFiguresRow(VBoxContainer parent)
    {
        _figuresRow = new HBoxContainer { Name = "WorkPanelHeadlineKpis", ClipContents = true };
        _figuresRow.AddThemeConstantOverride("separation", 5);
        parent.AddChild(_figuresRow);

        var kpiStyle = _ctx.BorderedBox("shell.well_bottom", "shell.engrave", 1, 3, 7, 4, 7, 4);
        for (var i = 0; i < 3; i++)
        {
            var card = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
            card.AddThemeStyleboxOverride("panel", kpiStyle);
            _figuresRow.AddChild(card);

            var stack = new VBoxContainer { ClipContents = true };
            stack.AddThemeConstantOverride("separation", 0);
            card.AddChild(stack);

            var mainLbl = new Label { VerticalAlignment = VerticalAlignment.Center, ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
            mainLbl.AddThemeFontOverride("font", _ctx.Font("shell.sans", tabular: true));
            mainLbl.AddThemeFontSizeOverride("font_size", Ui.Text(i == 0 ? 16 : 14));
            mainLbl.AddThemeColorOverride("font_color", Ui.Colour(i == 0 ? "shell.paper" : "shell.paper_muted"));
            stack.AddChild(mainLbl);
            _figMainLabels[i] = mainLbl;

            var subLbl = new Label { VerticalAlignment = VerticalAlignment.Center, ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
            subLbl.AddThemeFontOverride("font", _ctx.Font("shell.sans"));
            subLbl.AddThemeFontSizeOverride("font_size", Ui.Text(10));
            subLbl.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
            stack.AddChild(subLbl);
            _figSubLabels[i] = subLbl;
        }
    }

    public int TargetNationId => _targetNationId;

    public void OpenCountry(Nation nation)
    {
        if (nation is null) return;
        if (nation.Movement is { Landless: true })
        {
            _ctx.OpenObservedMovement?.Invoke(nation.Id);
            return;
        }
        CancelRegionConfirmation();
        if (TouchDossier && _mode != DossierMode.Country) { _activeTab = 0; _bodyScroll.ScrollVertical = 0; }
        if (_mode == DossierMode.Region) _ctx.ClearRegionSelection?.Invoke();
        _mode = DossierMode.Country;
        if (_targetNationId != nation.Id) _activeTab = 0;
        _targetNationId = nation.Id;
        _ctx.HighlightNation?.Invoke(nation.MapIndex);
        _feedbackLabel.Visible = false;
        _lastBuildHash = null;
        _panel.Visible = true;
        Refresh(priority: true);
    }

    public void OpenRegion(Nation owner, ScenarioState state, int provinceId)
    {
        if (state is null && owner is not null) { OpenCountry(owner); return; }
        if (state is null) return;
        _ctx.HighlightNation?.Invoke(-1);
        CancelRegionConfirmation();
        if (TouchDossier && (_mode != DossierMode.Region || _targetStateMapIndex != state.MapIndex || _targetProvinceId != provinceId))
        {
            if (_mode != DossierMode.Region) _activeTab = 0;
            _bodyScroll.ScrollVertical = 0;
        }
        _mode = DossierMode.Region;
        if (_targetStateMapIndex != state.MapIndex) _activeTab = 0;
        _targetNationId = owner?.Id ?? -1;
        _targetStateMapIndex = state.MapIndex;
        _targetProvinceId = provinceId;
        _feedbackLabel.Visible = false;
        _lastBuildHash = null;
        _panel.Visible = true;
        Refresh(priority: true);
    }

    public void Close()
    {
        // Raising another workspace also asks an already closed dossier to close.
        // RefreshAll here would render the new workspace twice before its first draw.
        if (_mode == DossierMode.None && !IsVisible && !_pinned) return;
        if (_mode == DossierMode.Region) _ctx.ClearRegionSelection?.Invoke();
        if (_mode == DossierMode.Country) _ctx.HighlightNation?.Invoke(-1);
        _mode = DossierMode.None;
        CancelRegionConfirmation();
        _pinned = false;
        if (_panel is not null) _panel.Visible = false;
        _ctx.RefreshAll?.Invoke();
    }

    private (bool Compact, bool Touch, int Title, int Main, int Detail)? _dockStyle;

    public void ApplyDock(ShellLayoutProfile profile, ShellDockGeometry dock)
    {
        var compactChanged = _profile is null || _profile.Compact != profile.Compact || _profile.TouchMode != profile.TouchMode;
        _profile = profile;
        if (_panel is null) return;
        var compact = profile.Compact;
        var touch = profile.TouchMode || (DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true);
        var style = (Compact: compact, Touch: touch, Title: Ui.Text(compact ? 17 : 21),
            Main: Ui.Text(compact ? 14 : 16), Detail: Ui.Text(compact ? 13 : 14));
        var rectChanged = _workRect != dock.LeftPanel;
        if (!profile.TouchMode || rectChanged)
        {
            _workRect = dock.LeftPanel;
            _panel.CustomMinimumSize = Vector2.Zero;
            ShellContext.PlaceRect(_panel, dock.LeftPanel);
        }
        if (!compactChanged && _dockStyle == style)
        {
            if (rectChanged) FitDossier();
            return;
        }
        _dockStyle = style;
        _titleLabel.AddThemeFontSizeOverride("font_size", style.Title);
        _figMainLabels[0].AddThemeFontSizeOverride("font_size", style.Main);
        _figMainLabels[1].AddThemeFontSizeOverride("font_size", style.Detail);
        _figMainLabels[2].AddThemeFontSizeOverride("font_size", style.Detail);

        var btnSize = touch ? new Vector2(42, 42) : new Vector2(32, 32);
        var inset = touch ? 9f : 7f;
        _headerActions?.AddThemeConstantOverride("separation", touch ? 6 : 4);
        foreach (var hb in new[] { _backBtn, _pinBtn, _closeBtn })
        {
            if (hb is null) continue;
            hb.CustomMinimumSize = btnSize;
            if (hb.GetChildCount() > 0 && hb.GetChild(0) is TextureRect tex)
            {
                tex.OffsetLeft = inset; tex.OffsetRight = -inset;
                tex.OffsetTop = inset; tex.OffsetBottom = -inset;
            }
        }
        _emblemHost.CustomMinimumSize = compact ? new Vector2(46, 38) : new Vector2(54, 44);
        if (!profile.TouchMode) _subtitleLabel.CustomMinimumSize = Vector2.Zero;
        FitDossier();
        if (compactChanged) { _lastTabSig = ""; _lastBuildHash = null; }
    }


    public void Refresh(bool priority = false)
    {
        if (!IsVisible || _ctx.World is not { } world) return;
        // A dossier opened by the player (a map tap, a tab, a link) takes the interactive lane:
        // the background worker yields at the next stage boundary. A periodic refresh never
        // waits and never asks for a window; it simply tries again on the next pass.
        var entered = priority
            ? world.AccessGate.TryEnterPriorityRead(60)
            : world.TryEnterRead(0, requestWindowOnMiss: false);
        if (!entered) return;
        bool lost = false;
        try
        {
            var state = _mode == DossierMode.Region ? LiveRegion(world) : null;
            lost = _mode == DossierMode.Region && state is null;
            if (!lost) RefreshLocked(world, state);
        }
        finally
        {
            world.ExitRead();
        }
        if (lost) Close();
    }

    private static int StaffMask(Campaign world, Nation player)
    {
        var mask = Delegation.MayChange(world) ? 0 : 1 << 20;
        for (int i = 0; i < DealOrForceGame.StaffPortfolios.Length; i++)
            if (Delegation.Holds(player, DealOrForceGame.StaffPortfolios[i].Portfolio)) mask |= 1 << i;
        return mask;
    }

    private int IncomingCount()
    {
        var frozen = _ctx.HudSnapshot is { Version: > 0, PlayerId: >= 0 } snap ? snap : null;
        if (_ctx.GetIncomingDiplomaticCount is null || (frozen != null && _ctx.CanReadCampaignLive?.Invoke() != true))
            return frozen?.IncomingDiplomaticCount ?? 0;
        return Math.Max(0, _ctx.GetIncomingDiplomaticCount());
    }

    private void RefreshLocked(Campaign world, ScenarioState state)
    {
        var canBack = _ctx.CanNavigateBack?.Invoke() ?? false;
        if (_backBtn.Disabled == canBack) _backBtn.Disabled = !canBack;

        var player = world.Player;
        var target = _mode == DossierMode.Country ? world.NationById(_targetNationId) ?? player : null;
        var own = player != null && ReferenceEquals(target, player);
        var staffMask = own ? StaffMask(world, player) : 0;
        var inboxCount = own ? IncomingCount() : 0;
        var observerMode = _ctx.IsObserverMode?.Invoke() ?? world.ObserverMode;
        var compactFlag = _profile?.Compact == true ? 1 : 0;
        var prestigeSig = (int)MathF.Round(target?.Prestige ?? 0f);
        var hc = new HashCode();
        hc.Add((int)_mode); hc.Add(_targetNationId); hc.Add(world.Player?.Id ?? -1); hc.Add(observerMode);
        hc.Add(_targetStateMapIndex); hc.Add(_targetProvinceId); hc.Add(_activeTab); hc.Add(staffMask);
        hc.Add(state?.NationMapIndex);
        hc.Add(target?.CustomName, StringComparer.Ordinal);
        hc.Add(inboxCount); hc.Add(compactFlag); hc.Add(prestigeSig);
        hc.Add(world.ElapsedDays); hc.Add(world.MapRevision); hc.Add(world.WarRevision);
        hc.Add(Loc.Language, StringComparer.Ordinal);
        var buildHash = hc.ToHashCode();
        if (_lastBuildHash == buildHash) return;
        _lastBuildHash = buildHash;
        UpdatePinButtonState();

        if (target is not null) PopulateCountry(world, target);
        else if (state is not null) PopulateRegion(world, world.NationById(_targetNationId), state);
        FitDossier();
    }

    private void PopulateCountry(Campaign world, Nation nation)
    {
        var observerMode = ObserverUiRules.IsObserving(world, _ctx.IsObserverMode?.Invoke() ?? false);
        var isOwn = !observerMode && world.Player?.Id == nation.Id;
        ShowFlagEmblem(nation.Tag);
        DiplomaticBrief.Flag(_emblemHost, DiplomaticBrief.For(world, observerMode ? null : world.Player, nation));
        _titleLabel.Text = nation.DisplayName;
        var overallRank = ResolveOverallRank(world, nation.Id);
        var rankText = overallRank > 0 ? $"№ {overallRank}" : "№ —";
        // The overview already carries the leader and cabinet card.
        _subtitleLabel.Text = $"{nation.Tag} · {rankText} · {Loc.Get(PoliticsCore.GovernmentOf(nation).Name)}";

        PopulateCountryFigures(world, nation);
        SetFolderTabs(isOwn
            ? new[] { "Overview", "Society", "shell.tab_staff", "Diplomacy" }
            : new[] { "Overview", "Society", "Decisions", "Diplomacy" });
        ClearBodyAndFooter();

        if (_activeTab == 0)
            ShellCountryDossierView.PopulateOverview(_ctx, _bodyRows, world, nation, isOwn, OpenCountry, () => { _activeTab = 2; _lastBuildHash = null; Refresh(priority: true); });
        else if (_activeTab == 1)
            ShellCountryDossierView.PopulateSociety(_ctx, _bodyRows, world, nation);
        else if (_activeTab == 2)
        {
            if (isOwn) ShellCountryDossierView.PopulateStaff(_ctx, _bodyRows, world, nation, () => { _lastBuildHash = null; Refresh(priority: true); });
            else ShellCountryDossierView.PopulateDecisions(_ctx, _bodyRows, world, nation);
        }
        else
            ShellCountryDossierView.PopulateDiplomacy(_ctx, _bodyRows, _feedbackLabel, world, nation, isOwn, OpenCountry, () => { _lastBuildHash = null; Refresh(priority: true); _ctx.RefreshAll?.Invoke(); });

        if (isOwn)
        {
            QueueScreen("Laws");
            QueueScreen("Economy");
            QueueScreen("Trade");
            QueueScreen("Military");
            QueueScreen("Decisions", primary: true);
        }
        else
        {
            QueueScreen("Ledger", caption: "Reports");
            QueueScreen("Trade");
            QueueFooterAction(Loc.Get("Diplomacy"), true, () => { Close(); _ctx.OpenDiplomacyFor?.Invoke(nation); });
        }
        BuildFooterButtons();
    }

    private void QueueScreen(string screen, bool primary = false, string caption = null) =>
        QueueFooterAction(Loc.Get(caption ?? screen), primary, () => { Close(); _ctx.OpenScreen?.Invoke(screen); });

    private void PopulateCountryFigures(Campaign world, Nation nation)
    {
        var rawDivs = 0f;
        for (var i = 0; i < world.Armies.Count; i++)
            if (world.Armies[i].NationId == nation.Id) rawDivs += world.Armies[i].Divisions;
        var armyDivs = (int)MathF.Ceiling(rawDivs);
        var stabPct = (int)MathF.Round(nation.Stability * 100f);
        var stabTok = nation.Stability < 0.35f ? "shell.state.negative_text" : nation.Stability < 0.55f ? "shell.state.warning_text" : "shell.state.positive";
        SetFigures(
            (Fmt.People(nation.Population), Loc.Get("Population"), "shell.paper"),
            (Fmt.Money(nation.Gdp), Loc.Get("GDP"), "shell.brass_hi"),
            (Fmt.Pc($"{stabPct}% · {armyDivs} {Loc.Get("shell.div_short")}"), $"{Loc.Get("Stability")} · {Loc.Get("Army")}", stabTok));
    }

    private void PopulateRegion(Campaign world, Nation owner, ScenarioState state)
    {
        ShowRoundCategoryEmblem("icon_region");
        var observerMode = ObserverUiRules.IsObserving(world, _ctx.IsObserverMode?.Invoke() ?? false);
        var isOwn = owner is not null && owner.MapIndex == state.NationMapIndex && !observerMode && world.Player?.Id == owner.Id;

        _titleLabel.Text = state.DisplayName;
        var provCount = ShellRegionKpiCardsView.CountStateProvinces(world, state.MapIndex);
        _subtitleLabel.Text = $"{owner?.DisplayName ?? "—"} · {provCount} {Loc.Get("shell.provinces_count")}";

        var estGdp = RegionalStatistics.EstimatedGdp(world, state);
        var gdpShare = owner is not null && owner.Gdp > 0.01f ? estGdp / owner.Gdp : 0f;
        SetFigures(
            (Fmt.People(state.Population), Loc.Get("Population"), "shell.paper"),
            (Fmt.Money(estGdp), Fmt.Pc($"{(int)MathF.Round(gdpShare * 100f)}% {Loc.Get("GDP")}"), "shell.brass_hi"),
            (Fmt.Pc($"{(int)MathF.Round(state.Stability * 100f)}%"), Loc.Get("Stability"),
                state.Stability < 0.35f ? "shell.state.negative_text" : state.Stability < 0.55f ? "shell.state.warning_text" : "shell.state.positive"));

        SetFolderTabs(TouchRegion && Loc.IsTranslated("shell.region.build") && Loc.IsTranslated("shell.region.recruit")
            ? new[] { "Overview", "Population", "shell.region.build", "shell.region.recruit" }
            : new[] { "Overview", "Population", "shell.tab_build", "shell.tab_recruit" });
        ClearBodyAndFooter();

        void CountryLink()
        {
            if (owner is not null)
                AddCountryComparisonRow(owner, "", Loc.Get("shell.to_country_link"), "shell.paper_muted", () => OpenCountry(owner));
        }
        bool linkLast = TouchRegion && _activeTab != 0;
        if (!linkLast) CountryLink();

        ShellRegionVisualsView.PopulateRegion(
            _ctx, _bodyRows, _feedbackLabel, world, owner, state, _targetProvinceId, provCount, _activeTab, isOwn,
            () => { _lastBuildHash = null; Refresh(priority: true); });
        if (linkLast) CountryLink();

        if (isOwn && !observerMode)
        {
            QueueFooterAction(Loc.Get("Economy"), false, () => { Close(); _ctx.OpenScreen?.Invoke("Economy"); });
            QueueFooterAction(Loc.Get("shell.btn_recruit"), true, () => _ctx.OpenRecruitment?.Invoke(state.MapIndex));
        }
        else if (owner is not null)
        {
            var capturedOwner = owner;
            QueueFooterAction(Loc.Get("Country"), false, () => OpenCountry(capturedOwner));
            if (observerMode)
                QueueFooterAction(Loc.Get("Economy"), true, () => { Close(); _ctx.OpenScreen?.Invoke("Economy"); });
            else
                QueueFooterAction(Loc.Get("Diplomacy"), true, () => { Close(); _ctx.OpenDiplomacyFor?.Invoke(capturedOwner); });
        }
        BuildFooterButtons();
    }

    private int ResolveOverallRank(Campaign world, int nationId)
    {
        var snap = world.RenderSnapshot;
        var recent = snap is { Version: > 0, NationRanksById.Count: > 0 } && snap.RankWeek == world.ElapsedDays / 7;
        if (recent && snap.RankMapRev == world.MapRevision && snap.RankWarRev == world.WarRevision)
            return snap.NationRanksById.GetValueOrDefault(nationId);

        var stamp = (world, world.ElapsedDays, world.MapRevision, world.WarRevision);
        if (_rankCacheStamp == stamp) return _rankByNationCache.GetValueOrDefault(nationId);
        if (world.MidStep)
        {
            if (recent) return snap.NationRanksById.GetValueOrDefault(nationId);
            // Never borrow a ranking from a different save or invent first place.
            return ReferenceEquals(_rankCacheStamp.World, world) ? _rankByNationCache.GetValueOrDefault(nationId) : 0;
        }
        var weights = new CountryRankings.Weights(
            Ui.Metric("rankings.weight.economy", 42), Ui.Metric("rankings.weight.population", 14),
            Ui.Metric("rankings.weight.field_power", 12), Ui.Metric("rankings.weight.technology", 17),
            Ui.Metric("rankings.weight.prestige", 15));
        _rankByNationCache.Clear();
        foreach (var r in CountryRankings.Read(world, weights)) _rankByNationCache[r.NationId] = r.OverallRank;
        _rankCacheStamp = stamp;
        return _rankByNationCache.GetValueOrDefault(nationId);
    }

    // Keep an open dossier on the picked province across a split or a reunion.
    // Occupation changes its control card, never its legal owner or orders.
    private ScenarioState LiveRegion(Campaign world)
    {
        int stateId = _targetStateMapIndex, province = _targetProvinceId, ownerMap = -1;
        if (province > 0 && world.ProvinceMap is { } map)
        {
            if (province >= map.ProvinceToState.Length || province >= map.ProvinceToNation.Length) return null;
            stateId = map.ProvinceToState[province];
            ownerMap = map.ProvinceToNation[province];
        }
        var state = world.StateByMapIndex(stateId);
        if (state is null) return null;
        if (ownerMap < 0) ownerMap = state.NationMapIndex;
        int owner = ownerMap > 0 ? world.NationByMapIndex(ownerMap)?.Id ?? -1 : -1;
        if (stateId == _targetStateMapIndex && owner == _targetNationId) return state;
        CancelRegionConfirmation();
        _targetStateMapIndex = stateId;
        _targetNationId = owner;
        _bodyScroll.ScrollVertical = _activeTab = 0;
        _feedbackLabel.Visible = false;
        return state;
    }

    private void ShowFlagEmblem(string tag)
    {
        _roundEmblem.Visible = false;
        _flagTex.Visible = true;
        var hostSz = _emblemHost.CustomMinimumSize;
        var tex = _ctx.FlagTexture(tag);
        _flagTex.Texture = tex;
        var fit = ShellLayout.FitFlag(tex?.GetWidth() ?? 300, tex?.GetHeight() ?? 200, hostSz.X - 2f, hostSz.Y - 6f, tag);
        var pos = new Vector2((hostSz.X - fit.Width) * 0.5f, (hostSz.Y - fit.Height) * 0.5f);
        _flagTex.Position = pos;
        _flagTex.Size = new Vector2(fit.Width, fit.Height);
        _flagEdge.Visible = !fit.CutoutSilhouette;
        _flagEdge.Position = pos;
        _flagEdge.Size = new Vector2(fit.Width, fit.Height);
        _flagEdge.QueueRedraw();
    }

    private void ShowRoundCategoryEmblem(string iconName)
    {
        _emblemHost.TooltipText = "";
        _emblemHost.AccessibilityName = "";
        _flagTex.Visible = false;
        _flagEdge.Visible = false;
        _roundEmblem.Visible = true;
        _roundEmblemIcon.Texture = _ctx.Icon(iconName);
    }

    private void SetFigures((string Main, string Sub, string ColorTok) f0, (string Main, string Sub, string ColorTok) f1, (string Main, string Sub, string ColorTok) f2)
    {
        var arr = new[] { f0, f1, f2 };
        for (var i = 0; i < 3; i++)
        {
            _figMainLabels[i].Text = arr[i].Main;
            _figMainLabels[i].AddThemeColorOverride("font_color", Ui.Colour(arr[i].ColorTok));
            _figSubLabels[i].Text = arr[i].Sub;
        }
    }

    private void SetFolderTabs(string[] tabKeys)
    {
        if (_activeTab >= tabKeys.Length) _activeTab = 0;
        var touch = _profile?.TouchMode == true || (_ctx.IsTouchMode?.Invoke() ?? (DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true));
        var tabSig = string.Join("|", tabKeys) + $"|{_activeTab}|{_profile?.Compact ?? false}|{touch}|{Loc.Language}";
        if (_lastTabSig == tabSig && _tabButtons.Count == tabKeys.Length) return;
        _lastTabSig = tabSig;

        foreach (var ch in _tabsRow.GetChildren()) { _tabsRow.RemoveChild(ch); ch.QueueFree(); }
        _tabButtons.Clear();

        var pad = touch ? 5 : 8;
        var onStyle = _ctx.NineSlice("tab_folder_9s", 10, pad, 5, pad, 5, "shell.body_bottom", "shell.brass_hi", 2);
        var offStyle = _ctx.PressedWellStyle(padX: pad, padY: 5);
        var offHover = _ctx.BorderedBox("shell.plate_hover", "shell.engrave", 1, 2, pad, 5, pad, 5);

        for (var i = 0; i < tabKeys.Length; i++)
        {
            var idx = i;
            var on = i == _activeTab;
            var compact = _profile?.Compact == true;
            var text = Loc.Get(tabKeys[i]);
            var b = new Button
            {
                Text = text, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, touch ? 38 : (compact ? 28 : 32)),
                ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, TooltipText = Ui.Tip(text),
                MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None
            };
            b.AddThemeFontOverride("font", _ctx.Font("shell.serif_semibold"));
            b.AddThemeFontSizeOverride("font_size", Ui.Text(compact ? 12 : 13));
            b.AddThemeStyleboxOverride("normal", on ? onStyle : offStyle);
            b.AddThemeStyleboxOverride("hover", on ? onStyle : offHover);
            b.AddThemeColorOverride("font_color", Ui.Colour(on ? "shell.paper" : "shell.paper_faint"));
            b.Pressed += () => SelectFolderTab(idx);
            _tabsRow.AddChild(b);
            _tabButtons.Add(b);
        }
    }

    private void ClearBodyAndFooter()
    {
        _regionUp = _regionDown = null;
        foreach (var ch in _bodyRows.GetChildren()) if (ch != _figuresRow) { _bodyRows.RemoveChild(ch); ch.QueueFree(); }
        foreach (var ch in _footerHost.GetChildren()) { _footerHost.RemoveChild(ch); ch.QueueFree(); }
        _pendingFooterActions.Clear();
        PlaceHeadlineFigures();
    }

    private void AddCountryComparisonRow(Nation nation, string midStat, string rightStat, string rightColorTok, Action onClick)
    {
        var btn = new Button
        {
            Name = "RegionCountryLink", CustomMinimumSize = new Vector2(0, TouchRegion ? 46 : 30), ClipContents = true,
            TooltipText = Ui.Tip($"{nation.DisplayName} · {rightStat}"),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None
        };
        btn.AddThemeStyleboxOverride("normal", _ctx.BorderedBox("shell.plate_bottom", "shell.engrave", 1, 2, 6, 0, 6, 0));
        btn.AddThemeStyleboxOverride("hover", _ctx.BorderedBox("shell.plate_hover", "shell.brass_hi", 1, 2, 6, 0, 6, 0));
        btn.Pressed += () => { _ctx.PlayCue?.Invoke("ui_select"); onClick(); };

        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore, ClipContents = true };
        row.AddThemeConstantOverride("separation", 7);
        row.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        row.OffsetLeft = 6; row.OffsetRight = -6;
        btn.AddChild(row);

        row.AddChild(ShellRegionKpiCardsView.BuildMiniFlagFrame(_ctx, nation.Tag, "shell.border", nation.DisplayName));

        var nm = new Label { Text = nation.DisplayName, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, VerticalAlignment = VerticalAlignment.Center, ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        nm.AddThemeFontOverride("font", _ctx.Font("shell.sans"));
        nm.AddThemeFontSizeOverride("font_size", TouchRegion ? Math.Max(16, Ui.Text(12)) : Ui.Text(12));
        nm.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        row.AddChild(nm);

        if (!string.IsNullOrEmpty(midStat))
        {
            var m = new Label { Text = midStat, HorizontalAlignment = HorizontalAlignment.Right, CustomMinimumSize = new Vector2(52, 0) };
            m.AddThemeFontOverride("font", _ctx.Font("shell.sans", tabular: true));
            m.AddThemeFontSizeOverride("font_size", Ui.Text(11));
            m.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_muted"));
            row.AddChild(m);
        }

        var r = new Label { Text = rightStat, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        r.AddThemeFontOverride("font", _ctx.Font("shell.sans", tabular: true));
        r.AddThemeFontSizeOverride("font_size", TouchRegion ? Math.Max(14, Ui.Text(11)) : Ui.Text(11));
        r.AddThemeColorOverride("font_color", Ui.Colour(rightColorTok));
        row.AddChild(r);
        _bodyRows.AddChild(btn);
    }

    private void QueueFooterAction(string caption, bool primary, Action onClick) =>
        _pendingFooterActions.Add((caption, primary, onClick));

    private void BuildFooterButtons()
    {
        if (_pendingFooterActions.Count == 0 && !TouchRegion) return;
        if (_pendingFooterActions.Count <= 3)
        {
            var row = new HBoxContainer { ClipContents = true };
            row.AddThemeConstantOverride("separation", 6);
            if (TouchRegion) row.AddChild(_regionUp = CreateRegionPageButton(-1));
            foreach (var act in _pendingFooterActions) row.AddChild(CreateFooterButton(act.Caption, act.Primary, act.OnClick));
            if (TouchRegion) row.AddChild(_regionDown = CreateRegionPageButton(1));
            _footerHost.AddChild(row);
            UpdateRegionPageButtons();
            return;
        }

        var secondary = _pendingFooterActions.Where(a => !a.Primary).ToList();
        var primary = _pendingFooterActions.Where(a => a.Primary).ToList();
        if (secondary.Count > 0)
        {
            var topRow = new HBoxContainer { ClipContents = true };
            topRow.AddThemeConstantOverride("separation", 5);
            foreach (var act in secondary) topRow.AddChild(CreateFooterButton(act.Caption, false, act.OnClick));
            _footerHost.AddChild(topRow);
        }
        if (primary.Count > 0)
        {
            var ctaRow = new HBoxContainer { ClipContents = true };
            ctaRow.AddThemeConstantOverride("separation", 6);
            foreach (var act in primary) ctaRow.AddChild(CreateFooterButton(act.Caption, true, act.OnClick));
            _footerHost.AddChild(ctaRow);
        }
    }

    private Button CreateFooterButton(string caption, bool primary, Action onClick)
    {
        var compact = _profile?.Compact == true;
        var touch = _profile?.TouchMode == true || (_ctx.IsTouchMode?.Invoke() ?? (DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true));
        var btnH = touch ? (primary ? 44 : 40) : (primary ? (compact ? 32 : 36) : (compact ? 28 : 31));
        var btn = new Button
        {
            Text = caption, CustomMinimumSize = new Vector2(0, btnH),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, TooltipText = Ui.Tip(caption),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None
        };
        btn.AddThemeStyleboxOverride("normal", primary
            ? _ctx.NineSlice("button_brass_cta_9s", 10, 8, 4, 8, 4, "shell.plate_top", "shell.brass_hi", 3)
            : _ctx.NineSlice("button_umber_9s", 10, 6, 3, 6, 3, "shell.plate_bottom", "shell.engrave", 3));
        btn.AddThemeStyleboxOverride("hover", primary
            ? _ctx.NineSlice("button_brass_cta_9s", 10, 8, 4, 8, 4, "shell.plate_hover", "shell.paper", 3)
            : _ctx.BorderedBox("shell.plate_hover", "shell.brass_hi", 1, 3, 6, 3, 6, 3));
        btn.AddThemeStyleboxOverride("pressed", _ctx.PressedWellStyle(padX: 8, padY: 4));
        btn.AddThemeFontOverride("font", _ctx.Font(primary ? "shell.serif_semibold" : "shell.sans"));
        btn.AddThemeFontSizeOverride("font_size", Ui.Text(primary ? (compact ? 13 : 14) : (compact ? 11 : 12)));
        btn.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        btn.Pressed += () => { _ctx.PlayCue?.Invoke("ui_select"); onClick(); };
        return btn;
    }

    private void UpdatePinButtonState()
    {
        if (_pinBtn is null) return;
        _pinBtn.AddThemeStyleboxOverride("normal", _pinned
            ? _ctx.PressedWellStyle(underlineBottom: true)
            : _ctx.BorderedBox("shell.well", "shell.engrave", 1, 2, 0, 0, 0, 0));
    }
}
