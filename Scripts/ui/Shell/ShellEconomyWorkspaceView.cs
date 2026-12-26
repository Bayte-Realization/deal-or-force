using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

/// <summary>
/// Full-screen 6-tab "Economy" workspace docked inside FullWorkspace:
/// top 4-card fiscal summary ribbon (Treasury, Weekly Flow, Debt/GDP, Inflation),
/// responsive 2-col/1-col Revenue &amp; Spending sliders with inline quick presets,
/// color-coded spending share bar, labeled 6-month treasury trajectory chart, prominent
/// Grand Projects CTA card, domestic supply-shortage alerts, and Debt quick repayment.
/// </summary>
internal sealed partial class ShellEconomyWorkspaceView
{
    private readonly ShellContext _ctx;

    private Control _layer;
    private PanelContainer _panel;
    private Label _subtitleLabel;
    private Button _closeBtn;
    private readonly Button[] _tabButtons = new Button[6];
    private EconomyFiscalRibbonNodes _ribbon;
    private EconomyBaseStripNodes _baseStrip;

    private GridContainer _budgetGrid;
    private VBoxContainer _revRows;
    private VBoxContainer _expRows;
    private Label _revSumLabel;
    private Label _expSumLabel;
    private EconomyTaxEfficiencyNodes _taxEfficiencyBanner;
    private HBoxContainer _spendingStackBar;
    private Control _treasuryChart;
    private VBoxContainer _productionMethodsBox;

    private ScrollContainer _rightScroll;
    private Label _balanceBigLabel;
    private float _meterRevenue, _meterExpenses;
    private Control _balanceMeter;
    private Label _forecastNoteLabel;
    private Label _fiscalWeek;
    private Label _treasuryReportLabel;
    private ShellEconomyBreakdownCard.CardNodes _breakdownCard;
    private Label _gpCardStatusLabel;
    private VBoxContainer _shortagesBox;

    private Label _debtSummaryLabel;
    private Button _repayAllBtn;
    private Button _zeroBtn;
    private readonly Button[] _repayQuarterBtns = new Button[4];
    private Label _repayAmountField;
    private Label _repayPreviewLabel;
    private Label _feedbackLabel;

    private int _selectedQuarter = 3;
    private string _focusedLineId = "";
    private bool _atWar;
    private ShellLayoutProfile _profile;
    private int _lastEcoSig;
    private bool _hasEcoSig;
    private int _localEcoRev;
    private readonly List<(string Name, float Amount)> _expSharesScratch = new(16);

    private readonly Dictionary<string, BudgetRowNodes> _lineNodes = new(StringComparer.OrdinalIgnoreCase);

    public bool IsVisible => _layer is { Visible: true };

    public ShellEconomyWorkspaceView(ShellContext ctx)
    {
        _ctx = ctx;
    }

    private string _builtLanguage = "";

    public void Build()
    {
        _builtLanguage = Loc.Language;
        _productionPage = false;
        _showHouseholds = false;
        _householdPanels = null;
        _layer = new Control { Name = "ShellEconomyWorkspaceLayer", Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore, ZIndex = 25 };
        _layer.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _ctx.Root.AddChild(_layer);

        var dim = new ColorRect { Color = Ui.Colour("shell.well", 0.45f), MouseFilter = Control.MouseFilterEnum.Ignore };
        dim.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _layer.AddChild(dim);

        _panel = new PanelContainer { Name = "ShellEconomyWorkspacePanel", ClipContents = true, MouseFilter = Control.MouseFilterEnum.Stop };
        _panel.AddThemeStyleboxOverride("panel", _ctx.NineSlice("plate_brass_9s", 16, 16, 12, 16, 12, "shell.body_top", "shell.brass_hi", 3));
        _layer.AddChild(_panel);
        ChromePlateArt.AttachSurfaceTexture(_panel, "linen", 0.30f);

        var rootCol = new VBoxContainer { ClipContents = true };
        rootCol.AddThemeConstantOverride("separation", 8);
        _panel.AddChild(rootCol);

        BuildHeader(rootCol);
        _ribbon = ShellEconomyCharts.BuildFiscalSummaryRibbon(_ctx, rootCol);
        _ribbon.DebtVal.MouseFilter = _ribbon.DebtSub.MouseFilter = Control.MouseFilterEnum.Pass;
        _baseStrip = ShellEconomyCharts.BuildBaseMetricsStrip(_ctx, rootCol);
        _baseStrip.GdpCard.Pressed += () => { _ctx.PlayCue?.Invoke("ui_select"); SelectPage(true); };
        _baseStrip.GdpPcCard.Pressed += () => { _ctx.PlayCue?.Invoke("ui_select"); SelectPage(true, households: true); };
        BuildEstateStrip(rootCol);
        BuildBody(rootCol);
        BuildFooter(rootCol);
    }

    private void BuildHeader(VBoxContainer parent)
    {
        var head = new HBoxContainer { ClipContents = true };
        head.AddThemeConstantOverride("separation", 10);
        parent.AddChild(head);

        var emb = new PanelContainer { CustomMinimumSize = new Vector2(44, 44), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
        emb.AddThemeStyleboxOverride("panel", _ctx.NineSlice("round_bezel", 0, 9, 9, 9, 9, "shell.plate_top", "shell.brass", 24));
        emb.AddChild(new TextureRect
        {
            Texture = _ctx.Icon("icon_economy"), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, Modulate = Ui.Colour("shell.brass_hi")
        });
        head.AddChild(emb);

        var titleCol = new VBoxContainer { CustomMinimumSize = new Vector2(180, 0), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, ClipContents = true };
        titleCol.AddThemeConstantOverride("separation", 1);
        head.AddChild(titleCol);

        var h2 = new Label { Text = Loc.Get("Economy"), ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        h2.AddThemeFontOverride("font", _ctx.Font("shell.serif_semibold"));
        h2.AddThemeFontSizeOverride("font_size", Ui.Text(22));
        h2.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        titleCol.AddChild(h2);

        _subtitleLabel = new Label
        {
            Name = "ShellEconomyCountry", MouseFilter = Control.MouseFilterEnum.Pass,
            AutowrapMode = TextServer.AutowrapMode.WordSmart, MaxLinesVisible = 2,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        _subtitleLabel.AddThemeFontOverride("font", _ctx.Font("shell.sans"));
        _subtitleLabel.AddThemeFontSizeOverride("font_size", StatementSize(13));
        _subtitleLabel.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_muted"));
        titleCol.AddChild(_subtitleLabel);

        var tabs = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ShrinkEnd, ClipContents = true };
        tabs.AddThemeConstantOverride("separation", 4);
        head.AddChild(tabs);

        var tabSpecs = new (string Key, Action Act)[]
        {
            ("Budget", () => SelectPage(false)),
            ("GDP", () => SelectPage(true)),
            ("shell.tab_debt", () => { Close(); _ctx.OpenSovereignFinance?.Invoke(); }),
            ("Market", () => { Close(); _ctx.OpenScreen?.Invoke("Trade"); }),
            ("shell.tab_build", () => { Close(); _ctx.OpenConstruction?.Invoke(); }),
            (HistoricalFinance.BankTab(_ctx.World), () => { Close(); _ctx.OpenMonetaryPolicy?.Invoke(); })
        };

        var tabHover = _ctx.BorderedBox("shell.plate_hover", "shell.brass_hi", 1, 2, 10, 5, 10, 5);
        for (var i = 0; i < tabSpecs.Length; i++)
        {
            var act = tabSpecs[i].Act;
            var on = i == (_productionPage ? 1 : 0);
            var txt = Loc.Get(tabSpecs[i].Key);
            var b = new Button
            {
                Text = txt, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 32),
                ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, TooltipText = Ui.Tip(txt),
                MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None
            };
            b.AddThemeFontOverride("font", _ctx.Font("shell.serif_semibold"));
            b.AddThemeFontSizeOverride("font_size", Ui.Text(13));
            var norm = on ? _ctx.NineSlice("tab_folder_9s", 10, 8, 5, 8, 5, "shell.body_bottom", "shell.brass_hi", 2) : _ctx.PressedWellStyle(padX: 8, padY: 5);
            b.AddThemeStyleboxOverride("normal", norm);
            b.AddThemeStyleboxOverride("hover", on ? norm : tabHover);
            b.AddThemeColorOverride("font_color", Ui.Colour(on ? "shell.paper" : "shell.paper_faint"));
            b.Pressed += () => { _ctx.PlayCue?.Invoke("ui_select"); act(); };
            if (i == 0) b.Name = "ShellEconomyBudgetTab";
            if (i == 1) b.Name = "ShellEconomyProductionTab";
            if (i == 5) b.Name = "ShellMonetaryPolicyTab";
            tabs.AddChild(b);
            _tabButtons[i] = b;
        }

        var gpBtn = new Button
        {
            Name = "ShellOpenGrandProjectsButton", Text = Loc.Get("gp.ui.title"),
            CustomMinimumSize = new Vector2(0, 32), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None,
            TooltipText = Ui.Tip(Loc.Get("gp.ui.subtitle"))
        };
        gpBtn.AddThemeFontOverride("font", _ctx.Font("shell.serif_semibold"));
        gpBtn.AddThemeFontSizeOverride("font_size", Ui.Text(12));
        gpBtn.AddThemeStyleboxOverride("normal", _ctx.NineSlice("button_brass_cta_9s", 8, 10, 4, 10, 4, "shell.plate_top", "shell.brass_hi", 3));
        gpBtn.AddThemeStyleboxOverride("hover", _ctx.NineSlice("button_brass_cta_9s", 8, 10, 4, 10, 4, "shell.plate_hover", "shell.paper", 3));
        gpBtn.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        gpBtn.Pressed += () => { _ctx.PlayCue?.Invoke("ui_select"); _ctx.OpenGrandProjects?.Invoke(); };
        head.AddChild(gpBtn);

        var isTouch = _ctx.IsTouchMode?.Invoke() ?? (DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true);
        _closeBtn = new Button
        {
            Name = "CloseShellEconomyWorkspace",
            Text = "×",
            CustomMinimumSize = isTouch ? new Vector2(44, 44) : new Vector2(34, 34),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            FocusMode = Control.FocusModeEnum.None,
            TooltipText = Ui.Tip(Loc.Get("Close"))
        };
        _closeBtn.AddThemeFontOverride("font", _ctx.Font("shell.serif_semibold"));
        _closeBtn.AddThemeFontSizeOverride("font_size", Ui.Text(isTouch ? 22 : 18));
        _closeBtn.AddThemeStyleboxOverride("normal", _ctx.BorderedBox("shell.well", "shell.engrave", 1, 2, 0, 0, 0, 0));
        _closeBtn.AddThemeStyleboxOverride("hover", _ctx.BorderedBox("shell.plate_hover", "shell.brass_hi", 1, 2, 0, 0, 0, 0));
        _closeBtn.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_muted"));
        _closeBtn.Pressed += () => { _ctx.PlayCue?.Invoke("ui_select"); Close(); };
        head.AddChild(_closeBtn);
    }

    private void BuildBody(VBoxContainer parent)
    {
        var bodyBox = new PanelContainer { ClipContents = true, SizeFlagsVertical = Control.SizeFlags.ExpandFill, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        var bodyStyle = new StyleBoxFlat
        {
            BgColor = Ui.Colour("shell.body_bottom"), BorderColor = Ui.Colour("shell.engrave"),
            ContentMarginLeft = 14, ContentMarginRight = 10, ContentMarginTop = 10, ContentMarginBottom = 10
        };
        bodyStyle.SetBorderWidthAll(1);
        bodyStyle.SetCornerRadiusAll(2);
        bodyBox.AddThemeStyleboxOverride("panel", bodyStyle);
        parent.AddChild(bodyBox);

        var mainSplit = new HBoxContainer { ClipContents = true, SizeFlagsVertical = Control.SizeFlags.ExpandFill, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        mainSplit.AddThemeConstantOverride("separation", 16);
        bodyBox.AddChild(mainSplit);

        _leftScroll = new ScrollContainer
        {
            Name = "ShellEconomyLeftScroll", ClipContents = true,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 2.45f, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        mainSplit.AddChild(_leftScroll);

        var leftMargin = new MarginContainer { ClipContents = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        leftMargin.AddThemeConstantOverride("margin_right", 16);
        _leftScroll.AddChild(leftMargin);

        var leftCol = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        leftCol.AddThemeConstantOverride("separation", 10);
        _budgetPage = leftCol;
        leftMargin.AddChild(leftCol);
        _productionCol = new VBoxContainer { Name = "ShellEconomyOutput", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Visible = false };
        _productionCol.AddThemeConstantOverride("separation", 8);
        leftMargin.AddChild(_productionCol);
        _productionMethodsBox = null;

        _budgetGrid = new GridContainer { Columns = _profile?.Compact == true ? 1 : 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        _budgetGrid.AddThemeConstantOverride("h_separation", 18);
        _budgetGrid.AddThemeConstantOverride("v_separation", 10);
        leftCol.AddChild(_budgetGrid);

        var revCol = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        revCol.AddThemeConstantOverride("separation", 2);
        revCol.AddChild(BuildSectionRule(Loc.Get("REVENUE"), out _revSumLabel));
        _revRows = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        _revRows.AddThemeConstantOverride("separation", 2);
        revCol.AddChild(_revRows);
        _taxEfficiencyBanner = ShellEconomyCharts.BuildTaxEfficiencyBanner(_ctx, revCol);
        _budgetGrid.AddChild(revCol);

        var expCol = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        expCol.AddThemeConstantOverride("separation", 2);
        expCol.AddChild(BuildSectionRule(Loc.Get("SPENDING"), out _expSumLabel));
        _expRows = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        _expRows.AddThemeConstantOverride("separation", 2);
        expCol.AddChild(_expRows);
        _budgetGrid.AddChild(expCol);

        foreach (var line in BudgetCore.FiscalLines) BuildBudgetSliderRow(line);

        leftCol.AddChild(BuildSectionRule(Loc.Get("shell.where_money_goes"), out var shareRight));
        shareRight.Text = Loc.Get("shell.share_of_spending");

        _spendingStackBar = new HBoxContainer { CustomMinimumSize = new Vector2(0, 42), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        _spendingStackBar.AddThemeConstantOverride("separation", 2);
        leftCol.AddChild(_spendingStackBar);

        leftCol.AddChild(BuildSectionRule(Loc.Get("shell.six_month_treasury"), out var chartRight));
        chartRight.Text = Loc.Get("shell.unit_billion");

        _treasuryChart = new Control { Name = "ShellEconomyTreasuryChart", CustomMinimumSize = new Vector2(0, 128), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        _treasuryChart.Draw += () => ShellEconomyCharts.DrawTreasuryChart(_treasuryChart, _ctx, _ctx.World, _ctx.World?.Player);
        leftCol.AddChild(_treasuryChart);

        _rightScroll = new ScrollContainer
        {
            Name = "ShellEconomyRightScroll", ClipContents = true, CustomMinimumSize = new Vector2(300, 0),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 1.0f, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        mainSplit.AddChild(_rightScroll);

        var rightMargin = new MarginContainer { ClipContents = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        rightMargin.AddThemeConstantOverride("margin_right", 15);
        _rightScroll.AddChild(rightMargin);

        var rightCol = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        rightCol.AddThemeConstantOverride("separation", 10);
        rightMargin.AddChild(rightCol);
        BuildRightSummaryColumn(rightCol);
    }

    private void BuildRightSummaryColumn(VBoxContainer rightCol)
    {
        BuildWeeklyStatement(rightCol);
        _balanceMeter = new Control { CustomMinimumSize = new Vector2(0, 10) };
        _balanceMeter.Draw += () => ShellEconomyCharts.DrawBalanceMeter(_balanceMeter, _meterRevenue, _meterExpenses);
        rightCol.AddChild(_balanceMeter);
        _fiscalWeek = StatementLabel(rightCol, "shell.paper");
        _fiscalWeek.Name = "ShellFiscalWeek";

        _forecastNoteLabel = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _forecastNoteLabel.AddThemeFontOverride("font", _ctx.Font("shell.sans"));
        _forecastNoteLabel.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        _forecastNoteLabel.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
        rightCol.AddChild(_forecastNoteLabel);

        // A delegated treasury's last month: its aim and every line it moved (MinistryReports).
        _treasuryReportLabel = new Label { Name = "ShellTreasuryReport", AutowrapMode = TextServer.AutowrapMode.WordSmart, Visible = false };
        _treasuryReportLabel.AddThemeFontOverride("font", _ctx.Font("shell.sans"));
        _treasuryReportLabel.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        _treasuryReportLabel.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_muted"));
        rightCol.AddChild(_treasuryReportLabel);

        rightCol.AddChild(BuildSectionRule(Loc.Get("ui.eco.breakdown_title"), out _));
        _breakdownCard = ShellEconomyBreakdownCard.Build(_ctx, rightCol);

        _gpCardStatusLabel = ShellEconomyCharts.BuildGrandProjectsCtaCard(_ctx, rightCol);

        rightCol.AddChild(BuildSectionRule(Loc.Get("shell.ws.eco.shortages_title"), out _));
        _shortagesBox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        _shortagesBox.AddThemeConstantOverride("separation", 4);
        rightCol.AddChild(_shortagesBox);

        rightCol.AddChild(BuildSectionRule(Loc.Get("shell.tab_debt"), out _debtSummaryLabel));

        _repayAllBtn = new Button
        {
            Text = Loc.Get("Repay all we can"), CustomMinimumSize = new Vector2(0, 34),
            ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None
        };
        _repayAllBtn.AddThemeStyleboxOverride("normal", _ctx.NineSlice("button_umber_9s", 10, 10, 4, 10, 4));
        _repayAllBtn.AddThemeStyleboxOverride("hover", _ctx.BorderedBox("shell.plate_hover", "shell.brass_hi", 1, 3, 10, 4, 10, 4));
        _repayAllBtn.AddThemeFontOverride("font", _ctx.Font("shell.sans", tabular: true));
        _repayAllBtn.AddThemeFontSizeOverride("font_size", Ui.Text(12));
        _repayAllBtn.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        _repayAllBtn.Pressed += ExecuteQuickDebtRepay;
        rightCol.AddChild(_repayAllBtn);

        var qRow = new HBoxContainer { ClipContents = true };
        qRow.AddThemeConstantOverride("separation", 4);
        rightCol.AddChild(qRow);
        for (var i = 0; i < 4; i++)
        {
            var idx = i;
            var qb = new Button { Text = Fmt.Pc($"{(i + 1) * 25}%"), CustomMinimumSize = new Vector2(44, 25), MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None };
            qb.AddThemeFontOverride("font", _ctx.Font("shell.sans", tabular: true));
            qb.AddThemeFontSizeOverride("font_size", Ui.Text(11));
            qb.Pressed += () => { _ctx.PlayCue?.Invoke("ui_select"); _selectedQuarter = idx; Refresh(); };
            qRow.AddChild(qb);
            _repayQuarterBtns[i] = qb;
        }

        qRow.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        var amtWell = new PanelContainer { CustomMinimumSize = new Vector2(82, 25), ClipContents = true };
        amtWell.AddThemeStyleboxOverride("panel", _ctx.NineSlice("well_recessed_9s", 8, 6, 2, 6, 2, "shell.well_top", "shell.engrave", 2));
        _repayAmountField = new Label { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _repayAmountField.AddThemeFontOverride("font", _ctx.Font("shell.sans", tabular: true));
        _repayAmountField.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        _repayAmountField.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        amtWell.AddChild(_repayAmountField);
        qRow.AddChild(amtWell);

        _repayPreviewLabel = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _repayPreviewLabel.AddThemeFontOverride("font", _ctx.Font("shell.sans"));
        _repayPreviewLabel.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        _repayPreviewLabel.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
        rightCol.AddChild(_repayPreviewLabel);

        _feedbackLabel = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, Visible = false };
        _feedbackLabel.AddThemeFontOverride("font", _ctx.Font("shell.sans"));
        _feedbackLabel.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        _feedbackLabel.AddThemeColorOverride("font_color", Ui.Colour("shell.state.positive"));
        rightCol.AddChild(_feedbackLabel);
    }

    private void BuildFooter(VBoxContainer parent)
    {
        var foot = new HBoxContainer { ClipContents = true };
        foot.AddThemeConstantOverride("separation", 8);
        parent.AddChild(foot);

        foot.AddChild(CreateFooterButton(Loc.Get("State Affairs"), primary: false, () => { Close(); _ctx.OpenScreen?.Invoke("State Affairs"); }));
        foot.AddChild(CreateFooterButton(Loc.Get("Sovereign finance"), primary: false, () => { Close(); _ctx.OpenSovereignFinance?.Invoke(); }));
        foot.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });

        var zeroBtn = CreateFooterButton(Loc.Get("shell.balance_to_zero"), primary: true, () =>
        {
            if (ObserverUiRules.IsObserving(_ctx.World, _ctx.IsObserverMode?.Invoke() ?? false)) return;
            _ctx.ExecuteZeroBudget?.Invoke(Input.IsKeyPressed(Key.Shift));
            Refresh();
            _ctx.RefreshAll?.Invoke();
        });
        _zeroBtn = zeroBtn;
        zeroBtn.GuiInput += ev =>
        {
            if (ev is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right })
            {
                if (ObserverUiRules.IsObserving(_ctx.World, _ctx.IsObserverMode?.Invoke() ?? false)) return;
                _ctx.PlayCue?.Invoke("ui_select");
                _ctx.ExecuteZeroBudget?.Invoke(true);
                Refresh();
                _ctx.RefreshAll?.Invoke();
                zeroBtn.AcceptEvent();
            }
        };
        zeroBtn.TooltipText = Ui.Tip(Loc.Get("shell.balance_to_zero_tip"));
        foot.AddChild(zeroBtn);
    }

    private Button CreateFooterButton(string text, bool primary, Action onClick)
    {
        var b = new Button
        {
            Text = text, CustomMinimumSize = new Vector2(primary ? 168 : 126, primary ? 36 : 32),
            ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None
        };
        b.AddThemeStyleboxOverride("normal", primary
            ? _ctx.NineSlice("button_brass_cta_9s", 10, 14, 5, 14, 5, "shell.plate_top", "shell.brass_hi", 3)
            : _ctx.NineSlice("button_umber_9s", 10, 10, 4, 10, 4, "shell.plate_bottom", "shell.engrave", 3));
        b.AddThemeStyleboxOverride("hover", primary
            ? _ctx.NineSlice("button_brass_cta_9s", 10, 14, 5, 14, 5, "shell.plate_hover", "shell.paper", 3)
            : _ctx.BorderedBox("shell.plate_hover", "shell.brass_hi", 1, 3, 10, 4, 10, 4));
        b.AddThemeFontOverride("font", _ctx.Font(primary ? "shell.serif_semibold" : "shell.sans"));
        b.AddThemeFontSizeOverride("font_size", Ui.Text(primary ? 14 : 12));
        b.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        // The caption is never cut: a longer word than the 126 px asks for its own width (the spacer gives way).
        var captionWidth = _ctx.Font(primary ? "shell.serif_semibold" : "shell.sans").GetStringSize(text, HorizontalAlignment.Left, -1, Ui.Text(primary ? 14 : 12)).X + 30f;
        b.CustomMinimumSize = new Vector2(MathF.Max(b.CustomMinimumSize.X, captionWidth), b.CustomMinimumSize.Y);
        b.Pressed += () => { _ctx.PlayCue?.Invoke("ui_select"); onClick(); };
        return b;
    }

    private HBoxContainer BuildSectionRule(string title, out Label rightLabel)
    {
        var h = new HBoxContainer { ClipContents = true };
        h.AddThemeConstantOverride("separation", 8);
        var l = new Label { Text = title };
        l.AddThemeFontOverride("font", _ctx.Font("shell.serif_semibold"));
        l.AddThemeFontSizeOverride("font_size", Ui.Text(13));
        l.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_muted"));
        h.AddChild(l);
        h.AddChild(new ColorRect { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, CustomMinimumSize = new Vector2(10, 1), Color = Ui.Colour("shell.engrave") });

        rightLabel = new Label();
        rightLabel.AddThemeFontOverride("font", _ctx.Font("shell.sans", tabular: true));
        rightLabel.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        rightLabel.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
        h.AddChild(rightLabel);
        return h;
    }

    private void RebuildForLanguage()
    {
        if (_layer is null || _builtLanguage == Loc.Language) return;
        var wasVisible = _layer.Visible;
        _layer.GetParent()?.RemoveChild(_layer);
        _layer.QueueFree();
        CancelPreviews();
        _lineNodes.Clear();
        _outputPanels = null;
        _budgetInstitutionText = default;
        _focusedLineId = "";
        _budgetNameWidth = 0f;
        _hasEcoSig = false;
        Build();
        if (_profile is not null) Layout(_profile);
        _layer.Visible = wasVisible;
    }

    public void Open()
    {
        RebuildForLanguage();
        if (!IsVisible) { SelectPage(false); _hasEcoSig = false; }
        _ctx.PlayCue?.Invoke("shell_drawer_slide");
        _layer.Visible = true;
        _layer.MoveToFront();
        _feedbackLabel.Visible = false;
        Refresh();
    }

    public void Close()
    {
        if (!IsVisible) return;
        CancelPreviews();
        _layer.Visible = false;
        _ctx.RefreshAll?.Invoke();
    }

    public void Layout(ShellLayoutProfile profile)
    {
        _profile = profile;
        if (_panel is null) return;
        if (_closeBtn is not null)
        {
            var isTouch = profile.TouchMode || (DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true);
            _closeBtn.CustomMinimumSize = isTouch ? new Vector2(44, 44) : new Vector2(34, 34);
            _closeBtn.AddThemeFontSizeOverride("font_size", Ui.Text(isTouch ? 22 : 18));
        }
        if (_baseStrip?.Root is not null)
            _baseStrip.Root.Columns = profile.Compact && profile.ViewportWidth < 1000f ? 2 : 4;
        if (_budgetGrid is not null) _budgetGrid.Columns = profile.Compact ? 1 : 2;
        if (_rightScroll is not null) _rightScroll.CustomMinimumSize = new Vector2(profile.Compact ? 280 : 336, 0);
        // A PanelContainer cannot shrink below its children's current minimum.
        // Apply the one-column budget before sizing it on narrow touch screens.
        ShellContext.PlaceRect(_panel, profile.FullWorkspace);
    }

    public void Refresh()
    {
        if (!IsVisible || _ctx.World is not { } world || !world.TryEnterRead(0)) return;
        try { RefreshEconomyLocked(world); }
        finally { world.ExitRead(); }
    }

    private void RefreshEconomyLocked(Campaign world)
    {
        var observer = ObserverUiRules.IsObserving(_ctx.World, _ctx.IsObserverMode?.Invoke() ?? false);
        var n = ObserverUiRules.ResolveInspectedNation(_ctx.World, _ctx.GetSelectedNation?.Invoke(), preferLanded: true);
        if (n is null)
        {
            if (_householdPanels is not null) _householdPanels.Visible = false;
            _subtitleLabel.Text = _subtitleLabel.AccessibilityName = "";
            _subtitleLabel.TooltipText = _subtitleLabel.AccessibilityDescription = "";
            _hasEcoSig = false;
            return;
        }
        var atWar = false;
        if (_ctx.HudSnapshot is { Version: > 0 } hs && hs.PlayerId == n.Id)
            atWar = hs.OpenPlayerWars.Length > 0;
        else
        {
            var openWars = Warfare.OpenWars(world);
            for (var i = 0; i < openWars.Count; i++)
                if (!openWars[i].Ended && openWars[i].Involves(n.Id)) { atWar = true; break; }
        }
        var weeklyOut = n.Gdp / 52f;

        var runningSites = 0;
        for (var i = 0; i < world.Construction.Count; i++)
            if (world.Construction[i].NationId == n.Id) runningSites++;
        var siteSlots = ConstructionCost.Limit(world, n, world.Defines.MaxConstructionProjects);
        var gpActive = 0;
        var gpDone = 0;
        for (var i = 0; i < world.GrandProjects.Count; i++)
        {
            var gp = world.GrandProjects[i];
            if (gp.HostNationId != n.Id && gp.PartnerNationId != n.Id) continue;
            if (gp.Status == GrandProjectStatus.Completed) gpDone++;
            else gpActive++;
        }
        var sheet = SovereignBalanceSheet.Read(world, n);
        var lang = Loc.Language;

        var ecoHc = new HashCode();
        ecoHc.Add(world);
        ecoHc.Add(n.DisplayName, StringComparer.Ordinal);
        ecoHc.Add(n.StandardOfLiving);
        ecoHc.Add(_showHouseholds);
        var households = _showHouseholds ? HouseholdReading.Read(world, n) : default;
        if (_showHouseholds)
        {
            ecoHc.Add(households);
            ecoHc.Add(MechanicFeatures.ScreenEnabled(world, "Trade"));
        }
        ecoHc.Add(n.Id); ecoHc.Add(n.Treasury); ecoHc.Add(n.WeeklyBalance); ecoHc.Add(n.Gdp);
        ecoHc.Add(n.Population); ecoHc.Add(n.Inflation); ecoHc.Add(sheet.Principal); ecoHc.Add(sheet.Cash);
        ecoHc.Add(atWar); ecoHc.Add(runningSites); ecoHc.Add(siteSlots); ecoHc.Add(gpActive); ecoHc.Add(gpDone);
        ecoHc.Add(_selectedQuarter); ecoHc.Add(_productionPage);
        ecoHc.Add(n.WeeklyExpenses); ecoHc.Add(n.WeeklyTaxIncome);
        ecoHc.Add(n.LedgerClosedDay);
        ecoHc.Add(n.DebtInterestWeekly); ecoHc.Add(n.DebtArrears); ecoHc.Add(n.PaymentArrears);
        ecoHc.Add(n.DebtCondition); ecoHc.Add(n.SettledPlanKnown); ecoHc.Add(n.DebtMechanicActive);
        ecoHc.Add(world.FeatureEnabled("public_debt")); ecoHc.Add(world.Defines.DebtRestructuringFeeShare);
        if (_productionPage)
        {
            ecoHc.Add(n.WeeklyCommodityValueAdded); ecoHc.Add(n.WeeklyServicesValueAdded);
            ecoHc.Add(n.WeeklyIntermediateBurn); ecoHc.Add(n.OutputScale);
            ecoHc.Add(n.Productivity);
            ecoHc.Add(_ctx.GetSelectedState?.Invoke()?.MapIndex ?? -1);
        }
        ecoHc.Add(_localEcoRev); ecoHc.Add(observer); ecoHc.Add(lang, StringComparer.Ordinal);
        ecoHc.Add(world.HistoricalEra?.Id); ecoHc.Add(Loc.Revision);
        if (EstateCouncil.Active(world))
        {
            ecoHc.Add(n.WarSupport);
            ecoHc.Add(world.Defines.EstateConsentWeight);
        }
        ecoHc.Add(world.ElapsedDays); ecoHc.Add(world.MapRevision); ecoHc.Add(world.WarRevision);
        foreach (var (_, node) in _lineNodes) ecoHc.Add(BudgetCore.RateOf(n, node.Line));
        var ecoSig = ecoHc.ToHashCode();
        if (_hasEcoSig && _lastEcoSig == ecoSig) return;
        _hasEcoSig = true;
        _lastEcoSig = ecoSig;

        var gdpPerCapita = ShellCornerTelemetry.FormatGdpPerCapita(n.Gdp, n.Population);
        var baseSubtitle = Loc.Format("shell.aaa.eco_sub_base_fmt",
            Fmt.Money(n.Gdp), Fmt.People(n.Population), gdpPerCapita, runningSites, siteSlots);
        // All four values are visible in the metric strip. Keep the compact summary
        // for desktop and assistive readers and use the heading for the country.
        _subtitleLabel.Text = _subtitleLabel.AccessibilityName = n.DisplayName;
        _subtitleLabel.AccessibilityDescription = baseSubtitle;
        _subtitleLabel.TooltipText = Ui.Tip(n.DisplayName + "\n" + baseSubtitle);

        _atWar = atWar;
        var reading = BudgetReading.Of(n, weeklyOut, atWar);
        RefreshInstitutionLabels(world);
        var breakdown = BudgetBreakdownAdapter.ReadBreakdown(n, atWar, reading, world);
        if (_zeroBtn is not null) _zeroBtn.Disabled = observer;
        if (_productionPage)
        {
            if (_productionMethodsBox is null)
            {
                BuildProductionSummary();
                ShellEconomyProductionMethods.BuildSection(_ctx, _productionCol, out _productionMethodsBox);
            }
            RefreshProductionSummary(world, n);
            RefreshEconomyCause(world, n, reading, sheet);
            if (_showHouseholds) RefreshHouseholdReport(world, n, households);
            ShellEconomyProductionMethods.Refresh(_ctx, _productionMethodsBox, world, n, () => { _localEcoRev++; Refresh(); _ctx.RefreshAll?.Invoke(); });
        }
        else
        {
            RefreshPolicyRows(n, breakdown, observer);
            ShellEconomyCharts.RefreshTaxEfficiencyBanner(_ctx, _taxEfficiencyBanner, n, weeklyOut, atWar);
        }

        RefreshEstateStrip(n);

        // One source for the balance: what the weekly pass settled, as the top panel and the treasury follow; the rows are only the lines the player sets.
        var bal = reading.Balance;
        _revSumLabel.Text = Fmt.Money(reading.Revenue);
        _expSumLabel.Text = Fmt.Money(reading.Expenses);
        _revSumLabel.TooltipText = _expSumLabel.TooltipText = Ui.Tip(Loc.Get("shell.ws.eco.settled_total_tip"));
        _revSumLabel.MouseFilter = _expSumLabel.MouseFilter = Control.MouseFilterEnum.Stop;
        var debtPct = (sheet.Principal / MathF.Max(0.01f, n.Gdp)) * 100f;
        var inflPct = n.Inflation * 100f;

        ShellEconomyCharts.RefreshFiscalSummaryRibbon(_ribbon, n, sheet, reading.Revenue, reading.Expenses, bal, debtPct, inflPct);
        ShellEconomyCharts.RefreshBaseMetricsStrip(_baseStrip, world, n, runningSites, siteSlots);

        RefreshWeeklyStatement(n, reading);
        RefreshRateComparison(world, n, reading, observer);
        // A profile may have arrived while the hidden controls still carried
        // the wider minimum of the other language or orientation.
        if (_profile is not null && _panel.Size.X > _profile.FullWorkspace.W + 1)
            ShellContext.PlaceRect(_panel, _profile.FullWorkspace);

        var week = FiscalDiagnostics.Weekly(world, n, includeArrears: true);
        _fiscalWeek.Text = week;
        _fiscalWeek.Visible = week.Length > 0;
        _ribbon.DebtVal.TooltipText = _ribbon.DebtSub.TooltipText = Ui.Tip(week);
        _forecastNoteLabel.Text = FiscalDiagnostics.Outlook(n.Treasury, bal, debtPct, inflPct);
        _treasuryReportLabel.Text = MinistryReports.Treasury(n, world);
        _treasuryReportLabel.Visible = _treasuryReportLabel.Text.Length > 0;
        ShellEconomyBreakdownCard.Refresh(_ctx, _breakdownCard, world, n, compact: true, data: breakdown);

        _gpCardStatusLabel.Text = gpActive + gpDone > 0
            ? Loc.Format("shell.ws.eco.gp_cta_active_fmt", gpActive, gpDone)
            : Loc.Get("shell.ws.eco.gp_cta_none");

        ShellEconomyCharts.PopulateSupplyShortages(_ctx, _shortagesBox, n, () => { Close(); _ctx.OpenScreen?.Invoke("Trade"); });

        _debtSummaryLabel.Text = $"{Fmt.Money(sheet.Principal)} · {Fmt.PercentPoints(debtPct)} {Loc.Get("GDP")}";
        var chosenAmt = sheet.RepaymentShare(_selectedQuarter + 1);
        _repayAllBtn.Text = $"{Loc.Get("Repay all we can")} · {Fmt.Money(chosenAmt)}";
        _repayAllBtn.Disabled = chosenAmt <= 0f || observer || !world.FeatureEnabled("public_debt");
        _repayAmountField.Text = Fmt.Money(chosenAmt);
        _repayPreviewLabel.Text = Loc.Format("shell.after_repay_fmt",
            Fmt.Money(MathF.Max(0f, sheet.Cash - chosenAmt)),
            Fmt.PercentPoints((MathF.Max(0f, sheet.Principal - chosenAmt) / MathF.Max(0.01f, n.Gdp)) * 100f));

        var chipNorm = _ctx.NineSlice("button_umber_9s", 8, 5, 2, 5, 2);
        var chipOn = _ctx.PressedWellStyle(underlineBottom: true, padX: 5, padY: 2);
        for (var i = 0; i < 4; i++)
        {
            var on = i == _selectedQuarter;
            _repayQuarterBtns[i].AddThemeStyleboxOverride("normal", on ? chipOn : chipNorm);
            _repayQuarterBtns[i].AddThemeColorOverride("font_color", Ui.Colour(on ? "shell.paper" : "shell.paper_muted"));
        }

        _treasuryChart.TooltipText = Ui.Tip(Loc.Format("shell.ws.eco.chart_tip_fmt",
            Fmt.Money(n.Treasury), BudgetBreakdownAdapter.WeeklyMoney(bal, signed: true), Fmt.Money(-sheet.NewCredit)));
        if (!_productionPage) _treasuryChart.QueueRedraw();
    }

    private void ExecuteQuickDebtRepay()
    {
        if (ObserverUiRules.IsObserving(_ctx.World, _ctx.IsObserverMode?.Invoke() ?? false)) return;
        if (_ctx.World?.Player is not { } n) return;
        var sheet = SovereignBalanceSheet.Read(_ctx.World, n);
        var amt = sheet.RepaymentShare(_selectedQuarter + 1);
        if (amt <= 0f || !_ctx.World.FeatureEnabled("public_debt")) return;

        _ctx.PlayCue?.Invoke("save_complete");
        var before = n.PublicDebt;
        _ctx.World.Commands.Enqueue(new ManageDebtCommand { IssuerId = n.Id, Action = "repay", Amount = amt });
        _ctx.World.Commands.ApplyAll(_ctx.World);
        if (n.PublicDebt >= before) { Refresh(); return; }
        EconomySystem.Explain(_ctx.World);
        _feedbackLabel.Visible = true;
        _feedbackLabel.Text = Loc.Get("Financial operation completed. Budget balance excludes bond proceeds and principal repayments.");
        Refresh();
        _ctx.RefreshAll?.Invoke();
    }
}
