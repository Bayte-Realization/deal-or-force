using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private Control _productionLayer;
    private Label _productionSummary, _productionFocusReadout, _productionCapacityLabel, _productionEmpty;
    private CheckButton _productionDelegated;
    private Label _productionMinistryNote, _productionOutside, _productionExplanation;
    private Button _productionCalculation;
    private VBoxContainer _productionMethodsRows;
    private readonly Dictionary<ProductionPool, ProductionPoolCard> _productionPoolCards = new();
    private readonly Dictionary<string, StyleBoxFlat> _productionStyles = new();
    private readonly Dictionary<string, Texture2D> _productionFactoryIcons = new();
    private VBoxContainer _productionLineRows, _productionShortageRows, _productionOutletRows;
    private OptionButton _productionLinePicker;
    private Button _productionAddLineButton;
    private readonly Dictionary<int, Button> _productionConversionButtons = new();
    private readonly List<ProductionLineRow> _productionLineControls = new();
    private ProductionAllocation _productionAllocation;
    private int ProductionCells => (int)Math.Clamp(InterfaceSkin.Metric("production.cells_per_page", 20), 10, 30);
    private int ProductionColumns => (int)Math.Clamp(InterfaceSkin.Metric("production.grid_columns", 10), 5, 10);

    private sealed class ProductionPoolCard
    {
        public Label Count, Free, Factories;
        public ProgressBar Usage;
    }

    private sealed class ProductionLineRow
    {
        public PanelContainer Root;
        public Label Name, Reading, Output, Range, Pool;
        public TextureRect Icon;
        public Button MinusTen, PlusTen;
        public SpinBox Amount, PagePicker;
        public OptionButton Priority;
        public ProgressBar Supply;
        public bool Updating;
        public readonly List<Button> Cells = new();
        public Commodity Good;
        public bool Bound;
        public int Page;
    }

    private void BuildProductionScreen()
    {
        _productionLayer = FullLayer("Production");
        _productionLayer.Visible = false;
        _hudLayer.AddChild(_productionLayer);
        var shade = new ColorRect { Color = Ui.Colour("surface.overlay", InterfaceSkin.Metric("production.map_shade", 0.30f)), MouseFilter = MouseFilterEnum.Stop };
        shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _productionLayer.AddChild(shade);
        var panel = TexturedPanel(_productionLayer);
        Ui.Place(panel, "modal.production");
        panel.Name = "ProductionPanel";
        var rows = PanelRows(panel, 16, 12, 10);
        // Same masthead as the other workspaces: the screen said PRODUCTION in the accent colour
        // with nothing under it, so the eye had no edge to start from.
        var toEconomy = ActionButton("Economy", () => { CloseProductionScreen(); OpenScreen("Economy"); }, 0, 32,
            iconPath: "res://game/gfx/interface/icons/icon_economy.png");
        var toTrade = ActionButton("Trade", () => { CloseProductionScreen(); OpenTradeScreen(); }, 0, 32,
            iconPath: "res://game/gfx/interface/icons/icon_trade.png");
        // The subtitle says what the screen is for in one sentence: units without a line are not idle.
        // A player reading "32 free" as 32 idle factories was the commonest misreading of the screen.
        ScreenHeader(rows, "Production",
            "Units without a line work for every good of their pool; a line puts one good first and takes units from the others.",
            false, toEconomy, toTrade, HandbookButton("production"), ActionButton("×", CloseProductionScreen, 38, 32));
        // The body scrolls under the header, on every screen: with the production methods under the
        // lines it is taller than a monitor too, and on a phone it always was. The lines - the point of
        // the screen - stack in that one scroll at their full height instead of sharing whatever the
        // rows above them left over.
        var body = ScrollingRowsIn(rows, "Production");
        // Only when there is something to say (an empty pool a line cannot be opened in).
        _productionSummary = ProductionLabel("", 12, "text.caption");
        _productionSummary.Name = "ProductionPools";
        _productionSummary.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _productionSummary.Visible = false;
        body.AddChild(_productionSummary);

        BuildProductionReview(body);
        var pools = new HBoxContainer();
        pools.AddThemeConstantOverride("separation", 10);
        body.AddChild(pools);
        BuildProductionPool(pools, ProductionPool.Civilian);
        BuildProductionPool(pools, ProductionPool.Military);

        var conversion = new HBoxContainer();
        body.AddChild(conversion);
        _productionFocusReadout = ProductionLabel("", 12, "text.body_soft");
        _productionFocusReadout.Name = "ProductionConversion";
        _productionFocusReadout.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _productionFocusReadout.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        conversion.AddChild(_productionFocusReadout);
        foreach (var step in new[] { -10, -1, 1, 10 })
        {
            var button = ActionButton(step > 0 ? "+" + step : step.ToString(), () => ChangeProductionConversion(step),
                Math.Max(42, StaffHeight), StaffHeight);
            button.Name = "Convert" + (step < 0 ? "Minus" : "Plus") + Math.Abs(step);
            button.TooltipText = Tr("Convert civilian units into military capacity. Conversion rounds down; existing line assignments may be reduced.");
            conversion.AddChild(button);
            _productionConversionButtons[step] = button;
        }
        _productionOutside = ProductionNote(body, "ProductionOutsideLines", "state.warning");
        _productionCapacityLabel = ProductionLabel("", 12, "text.caption");
        _productionCapacityLabel.ClipText = true;

        var add = new HBoxContainer();
        body.AddChild(add);
        _productionLinePicker = new OptionButton { Name = "ProductionGoodPicker", SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 34) };
        add.AddChild(_productionLinePicker);
        _productionAddLineButton = ActionButton("Open a line", OnProductionAddLine, 140, 34, true);
        _productionAddLineButton.Name = "AddProductionLine";
        _productionAddLineButton.TooltipText = Ui.Tip(Tr("A line reserves factory units for one good. It also keeps every unit nobody has claimed, so opening a line never lowers that good's output; it only takes units away from the other goods of its pool."));
        add.AddChild(_productionAddLineButton);
        var legend = new HBoxContainer();
        legend.AddThemeConstantOverride("separation", 16);
        body.AddChild(legend);
        foreach (var (word, token) in new[] { ("Assigned", "production.civilian"), ("Available", "production.empty_border"), ("Reserved", "production.blocked") })
        {
            var key = new HBoxContainer();
            key.AddChild(new ColorRect { Color = Ui.Colour(token), CustomMinimumSize = new Vector2(10, 10), SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore });
            key.AddChild(ProductionLabel(word, 11, "text.caption"));
            legend.AddChild(key);
        }
        _productionCapacityLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _productionCapacityLabel.HorizontalAlignment = HorizontalAlignment.Right;
        legend.AddChild(_productionCapacityLabel);

        // The body already scrolls, so the lines' box grows with its lines (a disabled scroll takes
        // its content's height) and no scroll sits inside another.
        var scroll = new ScrollContainer
        {
            Name = "ProductionLinesScroll", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Disabled, SizeFlagsVertical = SizeFlags.ShrinkBegin
        };
        body.AddChild(scroll);
        _productionLineRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _productionLineRows.AddThemeConstantOverride("separation", (int)Math.Clamp(InterfaceSkin.Metric("production.line_gap", 8), 2, 20));
        scroll.AddChild(_productionLineRows);
        _productionEmpty = Title("Open a production line and assign capacity by clicking its factory cells. Unassigned units keep serving the ordinary economy.", 14, Ui.Colour("text.caption"));
        _productionEmpty.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _productionLineRows.AddChild(_productionEmpty);
        var marketNote = ProductionLabel("National output from the last economic tick; changes apply on the next tick.", 11, "text.caption");
        marketNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        marketNote.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        marketNote.TooltipText = Ui.Tip("Output below includes the whole economy, not just assigned factories. Changes appear after the next economic tick.");
        body.AddChild(marketNote);
        _productionShortageRows = new VBoxContainer();
        body.AddChild(_productionShortageRows);
        // What the plants do once the home market is covered, good by good (ProductionOutlet).
        _productionOutletRows = new VBoxContainer { Name = "ProductionOutlets" };
        body.AddChild(_productionOutletRows);

        // The production methods, where a player looks for how the works work: they lived only at
        // the bottom of the Economy budget, and the owner never found them (5 December 2026).
        body.AddChild(new Control { CustomMinimumSize = new Vector2(0, 6) });
        ShellEconomyProductionMethods.BuildSection(ChromeKit, body, out _productionMethodsRows);
    }

    private Label ProductionLabel(string text, int size, string colour)
    {
        var label = Title(text, size, Ui.Colour(colour));
        label.AutowrapMode = TextServer.AutowrapMode.Off;
        return label;
    }

    private void BuildProductionReview(VBoxContainer body)
    {
        var ministryRow = new HBoxContainer { Name = "IndustryMinistryRow" };
        ministryRow.AddThemeConstantOverride("separation", 12);
        body.AddChild(ministryRow);
        var ministry = StaffPortfolio(Delegation.Industry);
        _productionDelegated = new CheckButton { Name = "IndustryMinistry", Text = Tr(ministry.Off),
            CustomMinimumSize = new Vector2(0, StaffHeight), SizeFlagsHorizontal = SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _productionDelegated.TooltipText = Ui.Tip(Tr(ministry.Tooltip));
        _productionDelegated.Toggled += delegated =>
        {
            if (!ObserverUiRules.IsObserving(_campaign, _observerMode)) DelegatePortfolio(Delegation.Industry, delegated);
        };
        ministryRow.AddChild(_productionDelegated);
        _productionCalculation = ActionButton("Show calculation", ToggleProductionCalculation, 0, StaffHeight);
        _productionCalculation.Name = "ProductionCalculationToggle";
        ministryRow.AddChild(_productionCalculation);
        // Keep the text immediately below its touch target and give translations the full width.
        _productionMinistryNote = ProductionNote(body, "IndustryMinistryNote", "text.accent_dim");
        _productionExplanation = ProductionNote(body, "ProductionCalculation", "text.body_soft");
    }

    private Label ProductionNote(VBoxContainer parent, string name, string colour)
    {
        var label = ProductionLabel("", 13, colour);
        label.Name = name;
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        label.Visible = false;
        parent.AddChild(label);
        return label;
    }

    private void ToggleProductionCalculation()
    {
        if (InspectedProductionNation() is not { } nation) return;
        var open = !_productionExplanation.Visible;
        if (open)
        {
            var allocation = ProductionProgramme.Allocate(_campaign, nation);
            var shortages = IndustryReport.Shortages(_campaign, nation);
            _productionExplanation.Text = IndustryReport.Details(nation, allocation, IndustryReport.Outside(shortages));
        }
        _productionExplanation.Visible = open;
        var key = open ? "Hide calculation" : "Show calculation";
        _productionCalculation.Text = Tr(key);
        _productionCalculation.SetMeta(LocSourceMeta, key);
        _productionCalculation.SetMeta(LocAppliedMeta, _productionCalculation.Text);
        StyleButton(_productionCalculation, open);
    }

    private StyleBoxFlat ProductionStyle(string fill, string edge, int padding = 5)
    {
        var key = fill + edge + padding;
        if (_productionStyles.TryGetValue(key, out var cached)) return cached;
        var style = new StyleBoxFlat { BgColor = Ui.Colour(fill), BorderColor = Ui.Colour(edge),
            BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 2,
            CornerRadiusTopLeft = 2, CornerRadiusTopRight = 2, CornerRadiusBottomLeft = 2, CornerRadiusBottomRight = 2 };
        style.SetContentMarginAll(padding);
        _productionStyles[key] = style;
        return style;
    }

    private ProgressBar ProductionBar(string colour, int height)
    {
        var bar = new ProgressBar { ShowPercentage = false, CustomMinimumSize = new Vector2(0, height), MouseFilter = MouseFilterEnum.Ignore };
        bar.AddThemeStyleboxOverride("background", ProductionStyle("production.inset", "production.inset", 0));
        bar.AddThemeStyleboxOverride("fill", ProductionStyle(colour, colour, 0));
        return bar;
    }

    private Texture2D ProductionFactoryIcon(ProductionPool pool)
    {
        var sprite = pool == ProductionPool.Civilian ? "production_civilian" : "production_military";
        if (SpriteCatalog.Has(sprite)) return Art(sprite, "");
        var atlasPath = SpriteCatalog.TextureOf("production_capacity_atlas", "res://game/gfx/interface/icons/production_capacity_atlas.png");
        var key = sprite + atlasPath;
        if (_productionFactoryIcons.TryGetValue(key, out var cached)) return cached;
        if (ResourceLoader.Exists(atlasPath))
        {
            var atlas = GD.Load<Texture2D>(atlasPath);
            var image = atlas.GetImage();
            var half = new Rect2I(pool == ProductionPool.Civilian ? 0 : image.GetWidth() / 2, 0, image.GetWidth() / 2, image.GetHeight());
            // Each half is one icon. Trim transparent padding in the texture region only;
            // the generated source is preserved intact and mods can override either sprite.
            var used = image.GetRegion(half).GetUsedRect();
            var texture = new AtlasTexture { Atlas = atlas,
                Region = new Rect2(half.Position.X + used.Position.X, used.Position.Y, used.Size.X, used.Size.Y) };
            _productionFactoryIcons[key] = texture;
            return texture;
        }
        var fallback = pool == ProductionPool.Civilian ? "icon_building_civilianindustry" : "icon_building_armsindustry";
        return Art(sprite, $"res://game/gfx/interface/icons/{fallback}.png");
    }

    private void BuildProductionPool(HBoxContainer parent, ProductionPool pool)
    {
        var colour = pool == ProductionPool.Civilian ? "production.civilian" : "production.military";
        var plate = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true };
        plate.AddThemeStyleboxOverride("panel", ProductionStyle("production.card", "production.border", 10));
        AtlasSurfaceSkin.Attach(plate, AtlasSurfaceSkin.Level.Raised, "production.card");
        parent.AddChild(plate);
        var rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        plate.AddChild(rows);
        var heading = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddChild(heading);
        heading.AddChild(new TextureRect { Texture = ProductionFactoryIcon(pool), Modulate = Ui.Colour(colour),
            CustomMinimumSize = new Vector2(28, 28), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = MouseFilterEnum.Ignore });
        var headingLabel = ProductionLabel(pool == ProductionPool.Civilian ? "CIVILIAN INDUSTRY" : "MILITARY INDUSTRY", 13, colour);
        headingLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        headingLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        heading.AddChild(headingLabel);
        var card = new ProductionPoolCard();
        var counts = new HBoxContainer();
        rows.AddChild(counts);
        card.Count = ProductionLabel("", 25, "text.bright");
        card.Count.Name = pool == ProductionPool.Civilian ? "CivilianCapacity" : "MilitaryCapacity";
        card.Count.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        card.Count.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        card.Count.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        counts.AddChild(card.Count);
        card.Free = ProductionLabel("", 13, colour);
        card.Free.Name = pool == ProductionPool.Civilian ? "CivilianSplit" : "MilitarySplit";
        card.Free.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        card.Free.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        card.Free.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        card.Free.HorizontalAlignment = HorizontalAlignment.Right;
        counts.AddChild(card.Free);
        // The pool colour covers common capacity. The remaining band is
        // reserved for priorities. Neither segment measures actual output.
        card.Usage = ProductionBar(colour, 4);
        card.Usage.AddThemeStyleboxOverride("background", ProductionStyle("production.focus", "production.focus", 0));
        rows.AddChild(card.Usage);
        card.Factories = ProductionLabel("", 11, "text.caption");
        card.Factories.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        card.Factories.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        rows.AddChild(card.Factories);
        _productionPoolCards[pool] = card;
    }

    private void OpenProductionScreen()
    {
        if (InspectedProductionNation() is null) return;
        // Built on first open: 404 ms of pools and rows that a campaign start does not need.
        EnsureScreen("production", BuildProductionScreen);
        _openScreen = "Production";
        _sidePanel.Visible = false;
        RaiseWorkspaceLayer(_productionLayer);
        RefreshProductionScreen();
        UpdateScreenButtons();
    }

    private void CloseProductionScreen()
    {
        // Built on first opening: closing a screen nobody opened yet is nothing to do, not a crash.
        if (_productionLayer is null) return;
        _productionLayer.Visible = false;
        if (_openScreen == "Production") _openScreen = "";
        UpdateScreenButtons();
    }


    private void RefreshProductionScreen()
    {
        if (_productionLayer is null || !_productionLayer.Visible) return;
        if (InspectedProductionNation() is not { } player) { CloseProductionScreen(); return; }
        var observing = ObserverUiRules.IsObserving(_campaign, _observerMode);
        _productionAllocation = ProductionProgramme.Allocate(_campaign, player);
        var a = _productionAllocation;
        foreach (var (step, button) in _productionConversionButtons)
            button.Disabled = observing || (step < 0 ? a.Converted == 0 : a.Converted >= a.RawCivilian);
        _productionSummary.Text = "";
        _productionSummary.Visible = false;
        var held = Delegation.Holds(player, Delegation.Industry);
        var ministry = StaffPortfolio(Delegation.Industry);
        _productionDelegated.Disabled = observing || !ReferenceEquals(player, _campaign.Player) || !Delegation.MayChange(_campaign);
        _productionDelegated.SetPressedNoSignal(held);
        _productionDelegated.Text = StaffSwitchCaption(_campaign, held, ministry);
        _productionMinistryNote.Text = MinistryReports.Industry(player, _campaign);
        _productionMinistryNote.Visible = _productionMinistryNote.Text.Length > 0;
        foreach (var (pool, card) in _productionPoolCards)
        {
            var capacity = a.Capacity(pool);
            card.Count.Text = Simulation.Loc.Format("production.pool.total", capacity);
            card.Free.Text = IndustryReport.Split(a, pool);
            card.Usage.Visible = capacity > 0;
            card.Usage.Value = 100.0 * a.Free(pool) / Math.Max(1, capacity);
            card.Factories.Text = capacity <= 0 ? ProductionEmptyPool(a, pool) : IndustryReport.Source(a, pool);
            card.Factories.TooltipText = card.Factories.Text;
        }
        _productionFocusReadout.Text = Simulation.Loc.Format("Conversion: {0} civilian → {1} military units · efficiency {2:P0}",
            a.Converted, a.ConvertedMilitary, ProductionProgramme.ConversionEfficiency);
        _productionCapacityLabel.Text = Tr("1 cell = 1 unit");
        RenderProductionLines(player, a);
        RefreshProductionLinePicker();
        RefreshProductionShortages();
        RefreshProductionOutlets();
        ShellEconomyProductionMethods.Refresh(ChromeKit, _productionMethodsRows, _campaign, player, RefreshProductionScreen);
    }

    private List<ProductionLine> CopyProductionLines()
    {
        var nation = InspectedProductionNation();
        if (nation is null) return new List<ProductionLine>();
        var a = ProductionProgramme.Allocate(_campaign, nation);
        return nation.ProductionLines.Where(l => l is not null && ProductionProgramme.IsLineable(l.Good))
            .Select(l => new ProductionLine { Good = l.Good, Units = l.Units < 0 ? a.Assigned(l.Good) : l.Units }).ToList();
    }
    private void ChangeProductionConversion(int delta)
    {
        if (ObserverUiRules.IsObserving(_campaign, _observerMode) || _campaign?.Player is null) return;
        var a = ProductionProgramme.Allocate(_campaign, _campaign.Player);
        CommitProductionProgramme(Math.Clamp(a.Converted + delta, 0, a.RawCivilian), CopyProductionLines());
    }
    private void SetProductionUnits(ProductionLineRow row, int units)
    {
        if (ObserverUiRules.IsObserving(_campaign, _observerMode) || _campaign?.Player is null) return;
        var a = ProductionProgramme.Allocate(_campaign, _campaign.Player);
        var lines = CopyProductionLines();
        var line = lines.Find(l => l.Good == row.Good);
        if (line is null) return;
        line.Units = Math.Clamp(units, 0, a.Assigned(row.Good) + a.Free(ProductionProgramme.PoolOf(row.Good)));
        CommitProductionProgramme(a.Converted, lines);
    }
    private void StepProductionUnits(ProductionLineRow row, int delta)
    {
        if (ObserverUiRules.IsObserving(_campaign, _observerMode) || _campaign?.Player is null) return;
        SetProductionUnits(row, ProductionProgramme.Allocate(_campaign, _campaign.Player).Assigned(row.Good) + delta);
    }

    private ProductionLineRow BuildProductionLine()
    {
        var line = new ProductionLineRow();
        line.Root = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        line.Root.AddThemeStyleboxOverride("panel", ProductionStyle("production.card", "production.border", 10));
        AtlasSurfaceSkin.Attach(line.Root, AtlasSurfaceSkin.Level.Inset, "production.card");
        _productionLineRows.AddChild(line.Root);
        var rows = new VBoxContainer();
        rows.AddThemeConstantOverride("separation", 8);
        line.Root.AddChild(rows);
        var top = new HBoxContainer();
        rows.AddChild(top);
        line.Priority = new OptionButton { Name = "Priority", CustomMinimumSize = new Vector2(58, 26),
            TooltipText = Ui.Tip("Line priority. Earlier lines receive capacity first when factories are lost.") };
        line.Priority.ItemSelected += position => { if (!line.Updating) MoveProductionLineTo(line, (int)position); };
        top.AddChild(line.Priority);
        line.Name = ProductionLabel("", 15, "text.bright");
        line.Name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        line.Name.ClipText = true;
        top.AddChild(line.Name);
        line.Pool = ProductionLabel("", 11, "text.caption");
        top.AddChild(line.Pool);
        var clear = ActionButton("Release", () => SetProductionUnits(line, 0), 68, 26);
        clear.Name = "ReleaseUnits";
        clear.TooltipText = Tr("Release all units; keep the line.");
        top.AddChild(clear);
        var close = ActionButton("×", () => CloseProductionLine(line), 30, 26);
        close.Name = "CloseLine";
        close.TooltipText = Tr("Close this production line.");
        top.AddChild(close);

        var body = new HBoxContainer();
        body.AddThemeConstantOverride("separation", 12);
        rows.AddChild(body);
        var portrait = new PanelContainer { CustomMinimumSize = new Vector2(76, 76), SizeFlagsVertical = SizeFlags.ShrinkCenter };
        portrait.AddThemeStyleboxOverride("panel", ProductionStyle("production.inset", "production.border", 12));
        line.Icon = new TextureRect { Name = "CommodityIcon", CustomMinimumSize = new Vector2(48, 48),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = MouseFilterEnum.Ignore };
        portrait.AddChild(line.Icon);
        body.AddChild(portrait);
        var allocation = new VBoxContainer();
        allocation.AddThemeConstantOverride("separation", 5);
        body.AddChild(allocation);
        var cells = new GridContainer { Name = "FactoryCells", Columns = ProductionColumns };
        cells.AddThemeConstantOverride("h_separation", 3);
        cells.AddThemeConstantOverride("v_separation", 3);
        allocation.AddChild(cells);
        var cellSize = (int)Math.Clamp(InterfaceSkin.Metric("production.cell_size", 28), 24, 36);
        for (var i = 0; i < ProductionCells; i++)
        {
            var index = i;
            var cell = ActionButton("", () =>
            {
                var target = line.Page * ProductionCells + index + 1;
                var assigned = ProductionProgramme.Allocate(_campaign, _campaign.Player).Assigned(line.Good);
                SetProductionUnits(line, target == assigned ? target - 1 : target);
            }, cellSize, cellSize);
            cell.ExpandIcon = true;
            cell.IconAlignment = HorizontalAlignment.Center;
            cell.AddThemeConstantOverride("icon_max_width", cellSize - 8);
            cell.AddThemeStyleboxOverride("hover", ProductionStyle("production.hover", "production.focus", 3));
            cell.AddThemeStyleboxOverride("pressed", ProductionStyle("production.hover", "production.focus", 3));
            var focus = new StyleBoxFlat { DrawCenter = false, BorderColor = Ui.Colour("production.focus") };
            focus.SetBorderWidthAll(1);
            cell.AddThemeStyleboxOverride("focus", focus);
            cells.AddChild(cell); line.Cells.Add(cell);
        }
        var page = new HBoxContainer();
        allocation.AddChild(page);
        line.Range = ProductionLabel("", 10, "text.caption");
        line.Range.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        line.Range.ClipText = true;
        line.Range.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        page.AddChild(line.Range);
        page.AddChild(ProductionLabel("Page", 10, "text.caption"));
        line.PagePicker = new SpinBox { Name = "CapacityPage", MinValue = 1, MaxValue = 1, Step = 1, CustomMinimumSize = new Vector2(62, 24) };
        line.PagePicker.AddThemeFontSizeOverride("font_size", Ui.Text((int)Ui.Metric("ui.font.button_small", 11)));
        line.PagePicker.ValueChanged += value => { if (!line.Updating) { line.Page = (int)value - 1; RefreshProductionLines(); } };
        page.AddChild(line.PagePicker);
        var controlRows = new VBoxContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        body.AddChild(controlRows);
        controlRows.AddChild(ProductionLabel("Assigned units", 11, "text.caption"));
        line.Amount = new SpinBox { Name = "AssignedUnits", MinValue = 0, MaxValue = 1, Step = 1, CustomMinimumSize = new Vector2(102, 32) };
        line.Amount.ValueChanged += value => { if (!line.Updating) SetProductionUnits(line, (int)value); };
        controlRows.AddChild(line.Amount);
        var steps = new HBoxContainer();
        controlRows.AddChild(steps);
        line.MinusTen = ActionButton("−10", () => StepProductionUnits(line, -10), 48, 24);
        line.PlusTen = ActionButton("+10", () => StepProductionUnits(line, 10), 48, 24);
        line.MinusTen.Name = "MinusTen"; line.PlusTen.Name = "PlusTen";
        steps.AddChild(line.MinusTen); steps.AddChild(line.PlusTen);
        var report = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        body.AddChild(report);
        line.Reading = ProductionLabel("", 12, "text.caption");
        line.Reading.ClipText = true;
        report.AddChild(line.Reading);
        line.Output = ProductionLabel("", 12, "text.bright");
        line.Output.ClipText = true;
        report.AddChild(line.Output);
        line.Supply = ProductionBar("production.civilian", 4);
        report.AddChild(line.Supply);
        return line;
    }
    private void RefreshProductionLines()
    {
        // The country the rest of the screen shows: an observer reading another country's pools
        // used to see the player's lines under them.
        if (InspectedProductionNation() is not { } player) return;
        _productionAllocation = ProductionProgramme.Allocate(_campaign, player);
        RenderProductionLines(player, _productionAllocation);
    }

    private void RenderProductionLines(Nation player, ProductionAllocation a)
    {
        var lines = player.ProductionLines;
        _productionEmpty.Visible = lines.Count == 0;
        while (_productionLineControls.Count > lines.Count)
        {
            var last = _productionLineControls[^1]; _productionLineControls.RemoveAt(_productionLineControls.Count - 1);
            _productionLineRows.RemoveChild(last.Root); last.Root.QueueFree();
        }
        while (_productionLineControls.Count < lines.Count) _productionLineControls.Add(BuildProductionLine());
        for (var i = 0; i < lines.Count; i++)
        {
            var entry = lines[i]; var row = _productionLineControls[i];
            row.Updating = true;
            var assigned = a.Assigned(entry.Good);
            var pool = ProductionProgramme.PoolOf(entry.Good);
            var capacity = a.Capacity(pool);
            if (!row.Bound || row.Good != entry.Good)
                row.Page = Math.Max(0, assigned - 1) / ProductionCells;
            row.Bound = true; row.Good = entry.Good;
            // Stable positional name avoids Godot's automatic renaming on priority swaps.
            row.Root.Name = "ProductionLine" + i;
            row.Root.SetMeta("production_good", entry.Good.ToString());
            row.Page = Math.Clamp(row.Page, 0, Math.Max(0, capacity - 1) / ProductionCells);
            row.Name.Text = Tr(CommodityCatalog.Get(entry.Good).Name);
            var colour = pool == ProductionPool.Civilian ? "production.civilian" : "production.military";
            row.Pool.Text = Tr(pool == ProductionPool.Civilian ? "CIVILIAN" : "MILITARY");
            row.Pool.AddThemeColorOverride("font_color", Ui.Colour(colour));
            row.Reading.Text = OutletReading(player, entry.Good) is { Length: > 0 } why ? why : Tr("National output / tick");
            if (entry.Units > assigned) row.Reading.Text = Simulation.Loc.Format("{0} units suspended", entry.Units - assigned);
            row.Icon.Texture = Art("icon_" + GoodIcon(entry.Good), $"res://game/gfx/interface/icons/icon_{GoodIcon(entry.Good)}.png");
            row.Icon.Modulate = ArtColour("icon_" + GoodIcon(entry.Good), "icon.commodity");
            row.Root.TooltipText = Ui.Tip(CommodityCatalog.Get(entry.Good).Description);
            if (row.Priority.ItemCount != lines.Count)
            {
                row.Priority.Clear();
                for (var priority = 1; priority <= lines.Count; priority++) row.Priority.AddItem($"#{priority}");
            }
            row.Priority.Select(i);
            row.MinusTen.Disabled = assigned == 0;
            row.PlusTen.Disabled = a.Free(pool) == 0;
            row.Amount.MaxValue = assigned + a.Free(pool);
            if (!row.Amount.GetLineEdit().HasFocus()) row.Amount.SetValueNoSignal(assigned);
            row.Amount.Editable = capacity > 0;
            row.PagePicker.MaxValue = Math.Max(1, (capacity + ProductionCells - 1) / ProductionCells);
            if (!row.PagePicker.GetLineEdit().HasFocus()) row.PagePicker.SetValueNoSignal(row.Page + 1);
            row.PagePicker.Editable = capacity > ProductionCells;
            var factoryIcon = ProductionFactoryIcon(pool);
            for (var j = 0; j < row.Cells.Count; j++)
            {
                var unit = row.Page * ProductionCells + j + 1;
                var cell = row.Cells[j];
                cell.Name = "Cell" + j;
                cell.SetMeta("production_unit", unit);
                cell.Icon = factoryIcon;
                var filled = unit <= assigned;
                cell.Disabled = unit > assigned + a.Free(pool) || unit > capacity;
                var fill = filled ? (pool == ProductionPool.Civilian ? "production.civilian_fill" : "production.military_fill") : "production.inset";
                cell.AddThemeStyleboxOverride("normal", ProductionStyle(fill, filled ? colour : "production.empty_border", 3));
                cell.AddThemeStyleboxOverride("disabled", ProductionStyle("production.inset", "production.border", 3));
                cell.AddThemeColorOverride("icon_normal_color", Ui.Colour(filled ? colour : "production.empty_icon"));
                cell.AddThemeColorOverride("icon_hover_color", Ui.Colour("production.focus"));
                cell.AddThemeColorOverride("icon_pressed_color", Ui.Colour("production.focus"));
                cell.AddThemeColorOverride("icon_disabled_color", unit > capacity ? Colors.Transparent : Ui.Colour("production.blocked"));
                cell.TooltipText = Ui.Tip(unit > capacity ? Tr("No factories in this pool") : cell.Disabled
                    ? Tr("These units are reserved by other lines. Release them there first.")
                    : unit == assigned ? Simulation.Loc.Format("Release unit {0}; keep {1} assigned.", unit, unit - 1)
                    : Simulation.Loc.Format("Assign {0} units to this line.", unit));
            }
            row.Range.Text = capacity == 0 ? Tr("No factories in this pool") :
                Simulation.Loc.Format("Units {0}–{1} / {2}", row.Page * ProductionCells + 1,
                    Math.Min(capacity, (row.Page + 1) * ProductionCells), capacity);
            var settled = _campaign.ElapsedDays >= _campaign.Defines.EconomyTickDays;
            if (settled && player.Market.TryGetValue(entry.Good, out var quote))
            {
                row.Output.Text = Simulation.Loc.Format("{0:0.0} made / {1:0.0} wanted", quote.Made, quote.Demand);
                row.Supply.Visible = true;
                row.Supply.Value = quote.Satisfaction * 100;
                row.Output.TooltipText = Simulation.Loc.Format("Supplied: {0:P0}. Includes all national producers and imports.", quote.Satisfaction);
            }
            else
            {
                row.Output.Text = Tr("Awaiting calculation");
                row.Supply.Visible = false;
            }
            row.Updating = false;
        }
    }
    private void MoveProductionLineTo(ProductionLineRow row, int next)
    {
        var lines = CopyProductionLines(); var index = lines.FindIndex(l => l.Good == row.Good);
        if (index < 0 || next < 0 || next >= lines.Count) return;
        var moved = lines[index]; lines.RemoveAt(index); lines.Insert(next, moved);
        CommitProductionProgramme(_productionAllocation.Converted, lines);
    }
    private void CloseProductionLine(ProductionLineRow row) =>
        CommitProductionProgramme(_productionAllocation.Converted, CopyProductionLines().Where(l => l.Good != row.Good).ToList());

    private void OnProductionAddLine()
    {
        if (_productionLinePicker.Selected < 0) return;
        var good = (Commodity)_productionLinePicker.GetItemMetadata(_productionLinePicker.Selected).AsInt32();
        var lines = CopyProductionLines();
        if (lines.Any(l => l.Good == good)) return;
        var a = ProductionProgramme.Allocate(_campaign, _campaign.Player);
        var pool = ProductionProgramme.PoolOf(good);
        // An empty pool: a line now would hold nothing, and says nothing about why the pool is
        // empty. Say that instead.
        if (a.Capacity(pool) <= 0)
        {
            _productionSummary.Text = ProductionEmptyPool(a, pool);
            _productionSummary.Visible = true;
            return;
        }
        lines.Add(new ProductionLine { Good = good, Units = Math.Min(1, a.Free(pool)) });
        CommitProductionProgramme(a.Converted, lines);
    }

    /// <summary>
    /// Why a pool is empty. Civilian capacity is what conversion leaves, so a country that converted
    /// every civilian unit to military has factories and an empty pool: telling it to build more would
    /// send it to the wrong screen - the fix is converting units back.
    /// </summary>
    private string ProductionEmptyPool(ProductionAllocation a, ProductionPool pool) =>
        pool == ProductionPool.Civilian && a.RawCivilian > 0
            ? Simulation.Loc.Format("All {0} civilian units are converted to military. Convert some back to open a civilian line.", a.RawCivilian)
            : ProductionNoFactories(pool);

    private Nation InspectedProductionNation() =>
        ObserverUiRules.ResolveInspectedNation(_campaign, _selectedNation, preferLanded: true);

    /// <summary>Where a pool's factories come from and how long one takes here, for a pool with no factories.</summary>
    private string ProductionNoFactories(ProductionPool pool)
    {
        var kind = pool == ProductionPool.Civilian ? BuildingKind.CivilianIndustry : BuildingKind.ArmsIndustry;
        var nation = InspectedProductionNation();
        return Simulation.Loc.Format("No factories yet. Build {0} on the Economy screen: about {1} days each here, longer behind other sites.",
            Simulation.Loc.Get(BuildingCatalog.Get(kind).Name), ConstructionCost.ExpectedDays(_campaign, nation, kind));
    }
    private void RefreshProductionLinePicker()
    {
        var selected = _productionLinePicker.Selected >= 0
            ? _productionLinePicker.GetItemMetadata(_productionLinePicker.Selected).AsInt32() : -1;
        _productionLinePicker.Clear();
        var nation = InspectedProductionNation();
        if (nation is null) return;
        var observing = ObserverUiRules.IsObserving(_campaign, _observerMode);
        foreach (var good in ProductionProgramme.Lineable)
        {
            if (nation.ProductionLines.Any(l => l.Good == good)) continue;
            var index = _productionLinePicker.ItemCount;
            _productionLinePicker.AddItem(Tr(CommodityCatalog.Get(good).Name) + " · " +
                Tr(ProductionProgramme.PoolOf(good) == ProductionPool.Civilian ? "Civilian units" : "Military units"));
            _productionLinePicker.SetItemMetadata(index, (int)good);
            if ((int)good == selected) _productionLinePicker.Select(index);
        }
        _productionAddLineButton.Disabled = observing || _productionLinePicker.ItemCount == 0;
        _productionLinePicker.Disabled = observing || _productionLinePicker.ItemCount == 0;
        if (_productionLinePicker.ItemCount == 0) _productionLinePicker.Text = Tr("All production lines are open");
    }

    private void RefreshProductionShortages()
    {
        if (InspectedProductionNation() is not { } player) return;
        foreach (var child in _productionShortageRows.GetChildren())
        {
            _productionShortageRows.RemoveChild(child);
            child.QueueFree();
        }

        var shortages = IndustryReport.Shortages(_campaign, player);
        var outside = IndustryReport.Outside(shortages);
        _productionOutside.Text = IndustryReport.Supply(outside);
        _productionOutside.Visible = _productionOutside.Text.Length > 0;
        if (_productionExplanation.Visible)
            _productionExplanation.Text = IndustryReport.Details(player, _productionAllocation, outside);
        if (shortages is null) return;
        if (shortages.Length == 0)
        {
            var calm = Title("Nothing the economy is short of this week.", 13, Ui.Colour("state.positive"));
            _productionShortageRows.AddChild(calm);
            return;
        }
        foreach (var quote in shortages.Take(3))
        {
            var definition = CommodityCatalog.Get(quote.Commodity);
            var row = Title(IndustryReport.Quote(quote), 13,
                quote.Satisfaction < 0.7f ? Ui.Colour("state.negative") : Ui.Colour("state.warning"));
            row.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            row.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.TooltipText = Ui.Tip(definition.Description);
            _productionShortageRows.AddChild(row);
        }
    }


    /// <summary>
    /// Why the plants of the goods the country makes most of run as they do this week: for home
    /// demand, for export, into the stock, or slowed because the price no longer covers the inputs
    /// or the stock is full (ProductionOutlet). One clipped row each, so the block fits a phone.
    /// </summary>
    private void RefreshProductionOutlets()
    {
        if (_productionOutletRows is null || InspectedProductionNation() is not { } nation) return;
        foreach (var child in _productionOutletRows.GetChildren())
        {
            _productionOutletRows.RemoveChild(child);
            child.QueueFree();
        }
        var settled = _campaign.ElapsedDays >= _campaign.Defines.EconomyTickDays;
        if (!settled || !_campaign.Defines.OutletEnabled) return;

        var goods = ProductionProgramme.Lineable
            .Where(good => nation.Market.TryGetValue(good, out var q) && q.Made > 0.001f)
            .OrderByDescending(good => nation.Market[good].Made * CommodityCatalog.Get(good).BasePrice)
            .Take((int)Math.Clamp(InterfaceSkin.Metric("production.outlet_rows", 4), 1, 8))
            .ToArray();
        if (goods.Length == 0) return;
        var heading = Title(Simulation.Loc.Get("What your plants do once the home market is covered"), 13, Ui.Colour("text.caption"));
        heading.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        heading.TooltipText = Ui.Tip(Simulation.Loc.Format(
            "Your plants work at full rating while it pays and the world wants more: the surplus goes abroad. What the home market leaves goes into the stock, up to {0:0} weeks of home use. They slow down only when the price does not cover the inputs, or when the stock is full and nobody abroad wants more.",
            _campaign.Defines.OutletStockWeeks));
        _productionOutletRows.AddChild(heading);
        foreach (var good in goods)
        {
            var quote = nation.Market[good];
            var reason = ProductionOutlet.Why(_campaign, nation, good);
            var name = Simulation.Loc.Get(CommodityCatalog.Get(good).Name);
            var rating = ProductionChains.SupplyResponse(nation, quote, _campaign.Defines);
            var text = reason switch
            {
                OutletReason.Export => Simulation.Loc.Format("{0}: for export · {1:P0} of rating", name, rating),
                OutletReason.Stock => Simulation.Loc.Format("{0}: into stock, {2:0.0} weeks held · {1:P0} of rating", name, rating,
                    ProductionOutlet.StockWeeks(nation, good)),
                OutletReason.NoMargin => Simulation.Loc.Format("{0}: slowed, the price does not cover the inputs · {1:P0} of rating", name, rating),
                OutletReason.StockFull => Simulation.Loc.Format("{0}: slowed, the stock is full · {1:P0} of rating", name, rating),
                _ => Simulation.Loc.Format("{0}: for home demand · {1:P0} of rating", name, rating)
            };
            var slowed = reason is OutletReason.NoMargin or OutletReason.StockFull;
            var row = Title(text, 13, slowed ? Ui.Colour("state.warning") : Ui.Colour("text.body"));
            // Wrapped, not clipped: on a phone a clipped row loses its reason, and the body scrolls.
            row.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            row.TooltipText = Ui.Tip(text + "\n" + Simulation.Loc.Format("Made {0:0.0}, used at home {1:0.0}, exported {2:0.0}, in stock {3:0.0}.",
                quote.Made, quote.Demand, quote.Exports, quote.Stock));
            _productionOutletRows.AddChild(row);
        }
    }

    /// <summary>The short reason for a line row, or empty while the outlet rule is off or unsettled.</summary>
    private string OutletReading(Nation nation, Commodity good)
    {
        if (_campaign.ElapsedDays < _campaign.Defines.EconomyTickDays) return "";
        return ProductionOutlet.Why(_campaign, nation, good) switch
        {
            OutletReason.Home => Simulation.Loc.Get("Runs for home demand"),
            OutletReason.Export => Simulation.Loc.Get("Runs for export"),
            OutletReason.Stock => Simulation.Loc.Get("Runs into stock"),
            OutletReason.NoMargin => Simulation.Loc.Get("Slowed: no margin"),
            OutletReason.StockFull => Simulation.Loc.Get("Slowed: stock full"),
            _ => ""
        };
    }

    private void CommitProductionProgramme(int converted, List<ProductionLine> lines)
    {
        if (ObserverUiRules.IsObserving(_campaign, _observerMode) || _campaign?.Player is null) return;
        _campaign.Commands.Enqueue(new SetProductionProgrammeCommand
        {
            IssuerId = _campaign.Player.Id, ConvertedCivilianUnits = converted, Lines = lines
        });
        _campaign.Commands.ApplyAll(_campaign);
        RefreshProductionScreen();
    }
}
