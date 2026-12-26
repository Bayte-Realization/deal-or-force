using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The trade screen: the country's whole week of trade, at a glance.
///
/// Trade policy used to sit at the bottom of State Affairs and the instructions under it
/// in the same column as twelve tax sliders, which made the country's dealings with the
/// world a sub-paragraph of its dealings with itself. And nothing anywhere answered the
/// questions anybody opens a trade screen with: what are we short of, what do we make of
/// it, who is it crossing the border with, and what is any of it worth.
///
/// So this screen is the market the way Hearts of Iron shows it, which is the shape every
/// player of these games already knows:
///
///   - a MATRIX of the goods: made, wanted, bought in, sold, net, price, and how well
///     supplied the country actually is, one row per good, deficits lit;
///   - the PARTNERS: who the trade actually crosses the border with, what it is worth,
///     and which way it flows - the same named routes an embargo cuts;
///   - the POLICY, and the instructions that were the old screen, moved here whole: they
///     are the controls, and the matrix and the partners are what the controls are for.
/// </summary>
public partial class DealOrForceGame
{
    private Control _tradeScreenLayer = null!;
    private Label _tradeScreenSummary = null!;
    private Label _tradePolicyFeedback = null!;
    private VBoxContainer _tradeGoodRows = null!;
    private VBoxContainer _tradePartnerRows = null!;
    private Label _tradePartnersShown = null!;
    private readonly Dictionary<TradePolicy, Button> _tradePolicyButtons = new();
    private (TradePolicy Policy, bool Observing, int Style)? _tradePolicyPaint;

    private readonly record struct TradeFigures(float Made, float Wanted, float Bought, float Sold,
        float Net, float Price, float Supply, bool Settled);

    /// <summary>One good's row in the matrix, kept open so the week can move under it.</summary>
    private sealed class TradeScreenRow
    {
        public Button Select;
        public HBoxContainer Figures;
        public TextureRect Icon;
        public Label Name;
        public Label Made;
        public Label Wanted;
        public Label Bought;
        public Label Sold;
        public Label Net;
        public Label Price;
        public ColorRect SupplyFill;
        public Label Supply;
        public Commodity Good;
        public TradeFigures? Painted;
        public WorkspaceAppearance Appearance;
        public string Cause;
    }

    /// <summary>One partner's row, and which way the trade flows through them.</summary>
    private sealed class TradePartnerRow
    {
        public Button Select;
        public Control Flag;
        public Label Name;
        public Label Sold;
        public Label Bought;
        public Label Value;
        public Nation Nation;
    }

    // The partner list's columns, shared by its captions and its rows so that each figure
    // stands under its heading: the heading row and the rows used to be laid out differently,
    // and "SOLD TO THEM" stood over a signed total with the two flows off to the right.
    private const int PartnerSoldWidth = 110;
    private const int PartnerBoughtWidth = 130;
    private const int PartnerBalanceWidth = 100;

    private Button _tradeShortages;
    private ScrollContainer _tradeInstructionScroll;
    private ColorRect _tradeSelection;
    private readonly List<(float Supply, int Index)> _shortages = new();
    private int _shortageCursor;
    private Nation _shortageNation;
    private Commodity[] _shortageCatalog;
    private const float ShortageThreshold = .985f;
    private Label[] _tradeCoverLines = Array.Empty<Label>();
    private readonly List<TradeScreenRow> _tradeScreenRows = new();
    private readonly List<TradePartnerRow> _tradePartnerRowList = new();
    private Commodity[] _tradeGoods;
    private ScrollContainer _tradeMatrixScroll;
    private readonly List<Button> _tradeGoodButtons = new();
    private readonly Dictionary<Commodity, (string Path, Texture2D Texture)> _tradeIcons = new();
    private bool _preparingTrade;
    private bool _tradeScrollPending;
    private bool _tradePartnersPending;
    private const int TradeRowHeight = 28;
    private const int TradeRowGap = 2;
    private const int TradeStride = TradeRowHeight + TradeRowGap;
    private const int TradeMargin = 3;

    private void BuildTradeScreen()
    {
        _tradeScreenLayer = FullLayer("Trade");
        _tradeScreenLayer.VisibilityChanged += () =>
        {
            if (!_tradeScreenLayer.Visible) CancelWorkspaceNavigation(_tradeScreenLayer);
        };
        _tradeScreenLayer.Visible = false;
        _hudLayer.AddChild(_tradeScreenLayer);

        var shade = new ColorRect
        {
            Color = Ui.Colour("surface.background", 0.72f),
            MouseFilter = MouseFilterEnum.Stop
        };
        shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _tradeScreenLayer.AddChild(shade);

        var panel = TexturedPanel(_tradeScreenLayer);
        Ui.Place(panel, "modal.trade");

        var rows = PanelRows(panel, 22, 16, 9);

        var toEconomy = ActionButton("Economy", () => { CloseTradeScreen(); OpenScreen("Economy"); }, 0, 32,
            iconPath: "res://game/gfx/interface/icons/icon_economy.png");
        var toProduction = ActionButton("Production", () => { CloseTradeScreen(); OpenProductionScreen(); }, 0, 32,
            iconPath: "res://game/gfx/interface/icons/icon_industry.png");
        ScreenHeader(rows, "Trade",
            "What the country buys, what it sells, and what it cannot make for itself.",
            false, toEconomy, toProduction, HandbookButton("trade"), ActionButton("×", CloseTradeScreen, 38, 32));

        _tradeScreenSummary = Title("", 13, Ui.Colour("text.body_soft"));
        _tradeScreenSummary.CustomMinimumSize = new Vector2(0, 22);
        rows.AddChild(_tradeScreenSummary);

        // Three strategic goods already on the market and in the depot. Fixed lines: a wrapping
        // label with no width would stretch this modal to the screen. The whole sentence is
        // also the tooltip, so a clipped tail is still readable.
        var cover = new VBoxContainer();
        cover.AddThemeConstantOverride("separation", 1);
        rows.AddChild(cover);
        _tradeCoverLines = new Label[CommodityLeverage.ReportedGoods.Length];
        for (var index = 0; index < _tradeCoverLines.Length; index++)
        {
            var label = Fixed(Title("", 12, Ui.Colour("text.body")));
            label.Name = "StrategicCover_" + CommodityLeverage.ReportedGoods[index];
            label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            label.CustomMinimumSize = new Vector2(0, 18);
            label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            cover.AddChild(label);
            _tradeCoverLines[index] = label;
        }

        // ------------------------------------------------------------------ the policy
        // The same three stances, moved here from State Affairs: they are trade, and a
        // player looking for them should not have to open the tax screen to find them.
        var policyRow = new HBoxContainer();
        policyRow.AddThemeConstantOverride("separation", 7);
        rows.AddChild(policyRow);
        var policyCaption = Title("TRADE POLICY", 12, Ui.Colour("text.caption"));
        policyCaption.AutowrapMode = TextServer.AutowrapMode.Off;
        policyCaption.CustomMinimumSize = new Vector2(98, 0);
        policyCaption.VerticalAlignment = VerticalAlignment.Center;
        policyRow.AddChild(policyCaption);
        foreach (var policy in Simulation.TradePolicyCatalog.All)
        {
            var captured = policy;
            var button = ActionButton(TradePolicyRules.Name(captured), () => SetStateTradePolicy(captured), 114, 30,
                captured == TradePolicy.BalancedTrade);
            button.SetMeta("atlas_tab_button", true);
            StyleButton(button, captured == TradePolicy.BalancedTrade);
            button.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            button.TooltipText = Ui.Tip(TradePolicyRules.Description(captured));
            policyRow.AddChild(button);
            _tradePolicyButtons[captured] = button;
        }
        _tradePolicyFeedback = Title("", 11, Ui.Colour("text.accent_dim"));
        _tradePolicyFeedback.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _tradePolicyFeedback.VerticalAlignment = VerticalAlignment.Center;
        policyRow.AddChild(_tradePolicyFeedback);

        // ------------------------------------------------------------------ the body
        var body = new HBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        body.AddThemeConstantOverride("separation", 14);
        rows.AddChild(body);

        // ---- the matrix and the partners, stacked on the left.
        var market = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        market.AddThemeConstantOverride("separation", 6);
        body.AddChild(market);

        StateSection(market, "THE GOODS",
            "One row per good, the week that has just closed. A deficit is what the country is " +
            "short of; the price is what the world market paid; the supply bar is how much of the " +
            "want the country actually met, imports included. Click a row to open its instructions.");

        var captions = new HBoxContainer();
        captions.AddThemeConstantOverride("separation", 8);
        market.AddChild(captions);
        Label Caption(string text, float width, HorizontalAlignment alignment = HorizontalAlignment.Left)
        {
            var label = RowLabel(text, 11, Ui.Colour("text.caption"), width);
            label.HorizontalAlignment = alignment;
            return label;
        }
        captions.AddChild(Caption(Tr("GOOD"), 190));
        captions.AddChild(Caption(Tr("MADE"), 74, HorizontalAlignment.Right));
        captions.AddChild(Caption(Tr("WANTED"), 74, HorizontalAlignment.Right));
        captions.AddChild(Caption(Tr("BOUGHT IN"), 76, HorizontalAlignment.Right));
        captions.AddChild(Caption(Tr("SOLD"), 70, HorizontalAlignment.Right));
        captions.AddChild(Caption(Tr("NET"), 74, HorizontalAlignment.Right));
        captions.AddChild(Caption(Tr("PRICE"), 78, HorizontalAlignment.Right));
        captions.AddChild(Caption(Tr("SUPPLY"), 0));
        (captions.GetChild(captions.GetChildCount() - 1) as Control).SizeFlagsHorizontal = SizeFlags.ExpandFill;

        var matrixScroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto
        };
        market.AddChild(matrixScroll);
        _tradeGoodRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _tradeGoodRows.AddThemeConstantOverride("separation", TradeRowGap);
        _tradeMatrixScroll = matrixScroll;
        matrixScroll.Name = "TradeMatrixScroll";
        matrixScroll.GetVScrollBar().ValueChanged += _ => QueueTradeWindow();
        matrixScroll.Resized += QueueTradeWindow;
        // The goods, and on a short canvas the partners under them, in one scroll (FitTradeCompact).
        var matrixColumn = new VBoxContainer { Name = "TradeMatrixColumn", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        matrixColumn.AddThemeConstantOverride("separation", 10);
        matrixScroll.AddChild(matrixColumn);
        matrixColumn.AddChild(_tradeGoodRows);

        // ---- the partners, under the matrix: the trade the goods travel in.
        var partners = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            // Shares the height with the goods table instead of holding 230 pixels of its own: the
            // fixed height made the window taller than a phone's workspace.
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 0.7f,
            CustomMinimumSize = new Vector2(0, 140)
        };
        partners.AddThemeConstantOverride("separation", 5);
        market.AddChild(partners);
        StateSection(partners, "THE PARTNERS",
            "Who the week's trade actually crossed the border with, and what it was worth. These " +
            "are the same named routes an embargo cuts and a blockade interrupts.");
        var partnerCaptions = new HBoxContainer();
        partnerCaptions.AddThemeConstantOverride("separation", 8);
        partners.AddChild(partnerCaptions);
        var whoCaption = RowLabel(Tr("COUNTRY"), 11, Ui.Colour("text.caption"), 0);
        whoCaption.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        partnerCaptions.AddChild(whoCaption);
        foreach (var (caption, width) in new[]
                 {
                     ("SOLD TO THEM", PartnerSoldWidth), ("BOUGHT FROM THEM", PartnerBoughtWidth),
                     ("BALANCE", PartnerBalanceWidth)
                 })
        {
            var label = RowLabel(Tr(caption), 11, Ui.Colour("text.caption"), width);
            label.HorizontalAlignment = HorizontalAlignment.Right;
            partnerCaptions.AddChild(label);
        }
        // The rows are inset by their own padding and by the list's scroll bar.
        partnerCaptions.AddChild(new Control { CustomMinimumSize = new Vector2(21, 0) });
        var partnerScroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto
        };
        partners.AddChild(partnerScroll);
        _tradePartnerRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _tradePartnerRows.AddThemeConstantOverride("separation", 2);
        partnerScroll.AddChild(_tradePartnerRows);
        _tradePartnersShown = RowLabel("", 11, Ui.Colour("text.caption"), 0);
        _tradePartnersShown.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        partners.AddChild(_tradePartnersShown);

        // ---- the instructions, whole, on the right: they are the controls this screen reads.
        // A share of the width, not a fixed 560: beside the goods table's 680 the fixed column made the
        // window 1360 wide, wider than a 16:9 phone's workspace, and the head's buttons and the column
        // stood past the screen's edge (fit pass, 5 December 2026). 320 at least, about a third.
        var instructionsScroll = new ScrollContainer
        {
            CustomMinimumSize = new Vector2(320, 0),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 0.55f,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto
        };
        // The shortcut remains reachable while the detailed instructions scroll.
        var desk = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = instructionsScroll.SizeFlagsStretchRatio,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        body.AddChild(desk);
        _tradeShortages = ActionButton("", JumpToShortage, 0,
            Platform.PlatformProfile.Current?.IsTouchPrimary == true ? 46 : 34);
        _tradeShortages.Name = "TradeNextShortage";
        _tradeShortages.ClipText = true;
        _tradeShortages.Alignment = HorizontalAlignment.Center;
        desk.AddChild(_tradeShortages);
        _tradeInstructionScroll = instructionsScroll;
        _tradeInstructionScroll.Name = "TradeInstructionScroll";
        desk.AddChild(instructionsScroll);
        var instructionRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        instructionRows.AddThemeConstantOverride("separation", 9);
        instructionsScroll.AddChild(instructionRows);
        BuildTradeInstructions(instructionRows);

        // On a short canvas the three strategic goods head the instructions column, which scrolls,
        // instead of taking three lines of the window's height from the goods table.
        // And the partners go under the goods, in the goods' scroll: two lists sharing a phone's
        // height were 119 and 58 pixels tall, neither of them readable (fit pass, 5 December 2026).
        var coverIndex = cover.GetIndex();
        void FitTradeCompact()
        {
            if (!IsInstanceValid(cover) || !IsInstanceValid(instructionRows) || !IsInstanceValid(rows) ||
                !IsInstanceValid(partners) || !IsInstanceValid(matrixColumn)) return;
            var compact = InterfaceScale.CompactCanvas;
            Node coverHome = compact ? instructionRows : rows;
            if (cover.GetParent() != coverHome)
            {
                cover.Reparent(coverHome, false);
                if (compact) instructionRows.MoveChild(cover, 0);
                else rows.MoveChild(cover, Math.Min(coverIndex, rows.GetChildCount() - 1));
            }
            Node partnersHome = compact ? matrixColumn : market;
            if (partners.GetParent() == partnersHome) return;
            partners.Reparent(partnersHome, false);
            partners.SizeFlagsVertical = compact ? SizeFlags.ShrinkBegin : SizeFlags.ExpandFill;
            partnerScroll.VerticalScrollMode = compact ? ScrollContainer.ScrollMode.Disabled : ScrollContainer.ScrollMode.Auto;
            partnerScroll.SizeFlagsVertical = compact ? SizeFlags.ShrinkBegin : SizeFlags.ExpandFill;
        }
        FitTradeCompact();
        InterfaceScale.Changed += FitTradeCompact;
        _tradeScreenLayer.TreeExiting += () => InterfaceScale.Changed -= FitTradeCompact;
    }

    private Nation InspectedTradeNation() =>
        ObserverUiRules.ResolveInspectedNation(_campaign, _selectedNation, preferLanded: true);

    private void OpenTradeScreen()
    {
        if (InspectedTradeNation() is not { } player) return;
        EnsureScreen("trade", BuildTradeScreen);
        _openScreen = "Trade";
        _sidePanel.Visible = false;
        RaiseWorkspaceLayer(_tradeScreenLayer);
        BindTradeScreen(player);
        UpdateScreenButtons();
    }

    private void CloseTradeScreen()
    {
        if (_tradeScreenLayer is null) return;
        _tradeScreenLayer.Visible = false;
        if (_openScreen == "Trade") _openScreen = "";
        UpdateScreenButtons();
    }

    private void RefreshTradeScreen()
    {
        if (_preparingTrade || _tradeScreenLayer is null || !_tradeScreenLayer.Visible) return;
        if (InspectedTradeNation() is not { } player) { CloseTradeScreen(); return; }
        BindTradeScreen(player);
    }

    private void BindTradeScreen(Nation player)
    {
        var observing = ObserverUiRules.IsObserving(_campaign, _observerMode);
        var settled = _campaign.ElapsedDays >= _campaign.Defines.EconomyTickDays;

        _tradeScreenSummary.Text = Simulation.Loc.Format("{0} · {1}", player.DisplayName,
            Tr(TradePolicyRules.Name(player.TradePolicy))) +
            (settled
                ? " · " + Simulation.Loc.Format("bought in {0} · sold {1} · balance {2} · market access {3:P0}",
                    Fmt.Money(player.ImportValue), Fmt.Money(player.ExportValue),
                    player.WeeklyTradeBalance >= 0 ? "+" + Fmt.Money(player.WeeklyTradeBalance) : "−" + Fmt.Money(-player.WeeklyTradeBalance),
                    player.MarketAccess)
                : " · " + Tr("The first economic week has not closed yet."));

        RefreshStrategicCover(player);

        var policyPaint = (player.TradePolicy, observing, _workspaceStyleRevision);
        if (_tradePolicyPaint is not { } previous || previous != policyPaint)
        {
            foreach (var (policy, button) in _tradePolicyButtons)
            {
                button.Disabled = observing;
                ApplyLedgerButtonState(button, policy == player.TradePolicy);
            }
            _tradePolicyPaint = policyPaint;
        }

        RefreshTradeMatrix(player, settled);
        UpdateTradeShortages(player);
        // On a phone the partners follow all goods in the same scroll. Reserve their
        // height now, then bind routes and flags as the last goods approach the viewport.
        _tradePartnersPending = !TradePartnersInRange();
        if (_tradePartnersPending)
        {
            foreach (var row in _tradePartnerRowList) row.Select.Visible = false;
            _tradePartnerRows.CustomMinimumSize = new Vector2(0, Math.Max(0, Math.Min(10, player.TradePartners.Count) * 28 - 2));
            _tradePartnersShown.Text = "";
        }
        else RefreshTradePartners(player);
        BindTradeInstructions(player, observing);
    }

    private void RefreshStrategicCover(Nation player)
    {
        if (_tradeCoverLines is null || _tradeCoverLines.Length == 0 || player is null) return;
        var lines = CommodityLeverage.CoverLines(_campaign, player);
        for (var index = 0; index < _tradeCoverLines.Length; index++)
        {
            var text = index < lines.Length ? lines[index] : "";
            _tradeCoverLines[index].Text = text;
            _tradeCoverLines[index].TooltipText = text.Length == 0 ? "" : Ui.Tip(text);
        }
    }

    // ------------------------------------------------------------------ the matrix

    private int TradeWindowSize() =>
        Math.Max(12, (int)Math.Ceiling(_tradeMatrixScroll.Size.Y / TradeStride) + 2 * TradeMargin + 1);

    // Let the containers settle at the actual canvas size behind the loading screen.
    // A paused preview can exercise the same layout without opening the workspace.
    // The real open always binds the current country again.
    private IEnumerable<int> PrepareTradeOpening()
    {
        var goods = CommodityCatalog.Snapshot.AllGoods;
        if (goods.Length > 128 || _tradeScreenLayer.Visible || !_isLoading) yield break;
        var savedGood = _tradeGoodPicker.Selected;
        var savedPartner = SelectedTradePartner();
        _preparingTrade = true;
        try
        {
            FillGoodPicker();
            _tradeScreenLayer.Show();
            yield return 0;
            if (_campaign is { IsPaused: true, Player: { } player } && InspectedTradeNation() == player)
            {
                BindTradeScreen(player);
                yield return 0;
            }
        }
        finally
        {
            _preparingTrade = false;
            if (IsInstanceValid(_tradeScreenLayer))
            {
                _tradeScreenLayer.Hide();
                _tradeGoodPicker.Selected = savedGood;
                _tradePartnerPicker.Selected = _tradePartnerOrder.IndexOf(savedPartner);
            }
        }
    }

    // Optional work, after the first page of every priority workspace.
    private IEnumerable<int> PrepareTradeScrollIcons()
    {
        var goods = CommodityCatalog.Snapshot.AllGoods;
        var count = _tradeScreenRows.Count;
        if (goods.Length > 128 || !ReferenceEquals(_tradeGoods, goods)) yield break;
        for (var index = count; index < Math.Min(count * 2, goods.Length); index++)
        {
            TradeIcon(goods[index]);
            if ((index - count) % 4 == 3) yield return 0;
        }
    }

    private Texture2D TradeIcon(Commodity good)
    {
        var sprite = "icon_" + GoodIcon(good);
        var shipped = $"res://game/gfx/interface/icons/{sprite}.png";
        var path = SpriteCatalog.TextureOf(sprite, shipped);
        if (_tradeIcons.TryGetValue(good, out var cached) && cached.Path == path) return cached.Texture;
        var texture = Art(sprite, shipped);
        _tradeIcons[good] = (path, texture);
        return texture;
    }

    // Keep a real button per good for focus, hit testing and the exact scroll extent.
    // Only the visible buttons and a small margin need a dozen child controls each.
    private void PrepareTradeRows(int count)
    {
        var goods = CommodityCatalog.Snapshot.AllGoods;
        if (!ReferenceEquals(_tradeGoods, goods))
        {
            _tradeSelection = null; // the previous button owns its marker
            foreach (var old in _tradeGoodButtons)
            {
                _tradeGoodRows.RemoveChild(old);
                old.QueueFree();
            }
            _tradeGoodButtons.Clear();
            _tradeScreenRows.Clear();
            _tradeIcons.Clear();
            _tradeGoods = goods;
            var normal = ShellRowStyle(false);
            var active = ShellRowStyle(true);
            foreach (var good in goods)
            {
                var button = new Button { SizeFlagsHorizontal = SizeFlags.ExpandFill,
                    CustomMinimumSize = new Vector2(0, TradeRowHeight) };
                button.AddThemeStyleboxOverride("normal", normal);
                button.AddThemeStyleboxOverride("hover", active);
                button.AddThemeStyleboxOverride("pressed", active);
                button.AddThemeStyleboxOverride("focus", normal);
                button.Pressed += () => SelectTradeGood(good);
                _tradeGoodButtons.Add(button);
                _tradeGoodRows.AddChild(button);
            }
        }
        while (_tradeScreenRows.Count < Math.Min(count, goods.Length))
        {
            var slot = _tradeScreenRows.Count;
            _tradeScreenRows.Add(BuildTradeMatrixRow(goods[slot], _tradeGoodButtons[slot]));
        }
    }

    private void QueueTradeWindow()
    {
        if (_preparingTrade || _tradeScrollPending || _tradeScreenLayer is not { Visible: true }) return;
        _tradeScrollPending = true;
        GetTree().ProcessFrame += UpdateTradeWindow;
    }

    private void UpdateTradeWindow()
    {
        GetTree().ProcessFrame -= UpdateTradeWindow;
        _tradeScrollPending = false;
        if (_preparingTrade || _tradeScreenLayer is not { Visible: true } || _campaign is null) return;
        if (!_campaign.TryEnterRead(0, true))
        {
            QueueTradeWindow();
            return;
        }
        try
        {
            if (InspectedTradeNation() is not { } player) return;
            RefreshTradeMatrix(player, _campaign.ElapsedDays >= _campaign.Defines.EconomyTickDays, scrolling: true);
            if (_tradePartnersPending && TradePartnersInRange())
                RefreshTradePartners(player);
        }
        finally { _campaign.ExitRead(); }
    }

    private void RefreshTradeMatrix(Nation player, bool settled, bool scrolling = false)
    {
        var appearance = CurrentWorkspaceAppearance;
        var count = TradeWindowSize();
        var previousCount = ReferenceEquals(_tradeGoods, CommodityCatalog.Snapshot.AllGoods) ? _tradeScreenRows.Count : 0;
        PrepareTradeRows(count);
        var capacity = _tradeScreenRows.Count;
        var first = Math.Clamp(_tradeMatrixScroll.ScrollVertical / TradeStride - TradeMargin, 0, _tradeGoods.Length - capacity);
        for (var index = first; index < first + capacity; index++)
        {
            // Moving one line reuses only the row that left the window.
            var slot = index % capacity;
            var row = _tradeScreenRows[slot];
            var button = _tradeGoodButtons[index];
            if (row.Select != button)
            {
                row.Select = button;
                row.Good = _tradeGoods[index];
                row.Figures.Reparent(button, false);
                row.Painted = null;
            }
            else if (scrolling && slot < previousCount && row.Appearance == appearance) continue;
            if (!player.Market.TryGetValue(row.Good, out var quote))
            {
                row.Painted = null;
                row.Figures.Visible = false;
                button.TooltipText = "";
                continue;
            }
            var supplied = TradeSupply(quote);
            var next = new TradeFigures(quote.Production, quote.Demand, quote.Imports, quote.Exports,
                quote.Net, quote.Price, supplied, settled);
            var before = row.Painted.GetValueOrDefault();
            var repaint = !row.Painted.HasValue || row.Appearance != appearance;
            if (repaint)
            {
                row.Figures.Visible = true;
                row.Icon.Texture = TradeIcon(row.Good);
                row.Icon.Modulate = ArtColour("icon_" + GoodIcon(row.Good), "icon.commodity");
                row.Name.Text = Loc.Get(CommodityCatalog.Get(row.Good).Name);
            }
            if (repaint || before.Made != next.Made) row.Made.Text = next.Made.ToString("0.0");
            if (repaint || before.Wanted != next.Wanted) row.Wanted.Text = next.Wanted.ToString("0.0");
            if (repaint || before.Bought != next.Bought) row.Bought.Text = next.Bought.ToString("0.0");
            if (repaint || before.Sold != next.Sold) row.Sold.Text = next.Sold.ToString("0.0");
            if (repaint || before.Net != next.Net)
                row.Net.Text = (next.Net >= 0 ? "+" : "") + next.Net.ToString("0.0");
            if (repaint || (before.Net >= 0) != (next.Net >= 0))
                row.Net.AddThemeColorOverride("font_color", next.Net >= 0 ? Ui.Colour("state.positive") : Ui.Colour("state.negative"));
            // The opening price is a real quote - the instructions beside the table read it -
            // so before the first week clears it is shown dimmed, not as a dash that made the
            // table contradict the panel next to it.
            if (repaint || before.Price != next.Price) row.Price.Text = Fmt.Money(next.Price);
            if (repaint || before.Settled != settled)
                row.Price.Modulate = settled ? Colors.White : new Color(1, 1, 1, .55f);
            if (repaint || before.Supply != supplied)
            {
                row.SupplyFill.AnchorRight = supplied;
                row.SupplyFill.Color = Ui.Colour(supplied >= ShortageThreshold ? "state.positive" :
                    supplied > 0.8f ? "state.warning" : "state.negative");
                row.Supply.Text = supplied.ToString("P0");
            }
            // Routes can change without moving any displayed total.
            var cause = EconomicExposure.Cause(_campaign, player, row.Good);
            if (repaint || row.Cause != cause)
            {
                var description = Loc.Get(CommodityCatalog.Get(row.Good).Description);
                row.Select.TooltipText = Ui.Tip(cause.Length == 0 ? description : description + "\n" + cause);
                row.Cause = cause;
            }
            if (repaint || (before.Supply < ShortageThreshold) != (supplied < ShortageThreshold))
            {
                // Highlight only the background, leaving commodity art untinted.
                row.Select.Modulate = Colors.White;
                row.Select.SelfModulate = supplied < ShortageThreshold ? new Color(1.25f, 0.85f, 0.85f) : Colors.White;
                row.Name.AddThemeColorOverride("font_color", Ui.Colour(supplied < ShortageThreshold ? "state.warning" : "text.body"));
            }
            row.Painted = next;
            row.Appearance = appearance;
        }
    }

    private TradeScreenRow BuildTradeMatrixRow(Commodity good, Button button)
    {
        var inner = new HBoxContainer();
        var row = new TradeScreenRow { Good = good, Select = button, Figures = inner };
        inner.AddThemeConstantOverride("separation", 8);
        inner.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        inner.OffsetLeft = 9;
        inner.OffsetRight = -9;
        inner.OffsetTop = 3;
        inner.OffsetBottom = -3;
        row.Select.AddChild(inner);

        row.Icon = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            CustomMinimumSize = new Vector2(16, 16),
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            MouseFilter = MouseFilterEnum.Ignore,
            Modulate = ArtColour("icon_" + GoodIcon(good), "icon.commodity")
        };
        row.Icon.Texture = TradeIcon(good);
        inner.AddChild(row.Icon);

        Label Figure(float width)
        {
            var label = Title("", 12, Ui.Colour("text.body_soft"));
            Fixed(label, width);
            label.HorizontalAlignment = HorizontalAlignment.Right;
            return label;
        }

        row.Name = Title("", 13, Ui.Colour("text.body"));
        Fixed(row.Name, 174);
        inner.AddChild(row.Name);
        row.Made = Figure(74);
        inner.AddChild(row.Made);
        row.Wanted = Figure(74);
        inner.AddChild(row.Wanted);
        row.Bought = Figure(76);
        inner.AddChild(row.Bought);
        row.Sold = Figure(70);
        inner.AddChild(row.Sold);
        row.Net = Figure(74);
        inner.AddChild(row.Net);
        row.Price = Figure(78);
        inner.AddChild(row.Price);

        var supplyBox = new Control
        {
            CustomMinimumSize = new Vector2(90, 10),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            MouseFilter = MouseFilterEnum.Ignore
        };
        var back = new ColorRect { Color = Ui.Colour("surface.inset"), MouseFilter = MouseFilterEnum.Ignore };
        back.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        supplyBox.AddChild(back);
        row.SupplyFill = new ColorRect
        {
            MouseFilter = MouseFilterEnum.Ignore,
            Color = Ui.Colour("state.positive")
        };
        row.SupplyFill.SetAnchorsPreset(LayoutPreset.LeftWide);
        supplyBox.AddChild(row.SupplyFill);
        inner.AddChild(supplyBox);
        row.Supply = Figure(44);
        inner.AddChild(row.Supply);

        return row;
    }

    private static float TradeSupply(MarketQuote quote) => quote.Demand <= .001f ? 1f : quote.Satisfaction;

    // Follow the same measure as the table. Net imports can be large while
    // demand is fully met. A tie keeps the goods in the mod's catalogue order.
    private void UpdateTradeShortages(Nation player)
    {
        if (!ReferenceEquals(player, _shortageNation) || !ReferenceEquals(_tradeGoods, _shortageCatalog))
        {
            _shortageCursor = 0;
            _shortageNation = player;
            _shortageCatalog = _tradeGoods;
        }
        _shortages.Clear();
        for (var index = 0; index < _tradeGoods.Length; index++)
        {
            if (!player.Market.TryGetValue(_tradeGoods[index], out var quote)) continue;
            var supply = TradeSupply(quote);
            if (supply < ShortageThreshold) _shortages.Add((supply, index));
        }
        _shortages.Sort();
        ShowShortageTarget();
    }

    private void ShowShortageTarget()
    {
        var count = _shortages.Count;
        _tradeShortages.Visible = count > 0;
        if (count == 0) { _shortageCursor = 0; return; }
        _shortageCursor %= count;
        var (supply, index) = _shortages[_shortageCursor];
        var name = Loc.Get(CommodityCatalog.Get(_tradeGoods[index]).Name);
        _tradeShortages.Text = Loc.Format("trade.shortage.jump", _shortageCursor + 1, count, name,
            supply.ToString("P0", Loc.Culture));
        _tradeShortages.TooltipText = Ui.Tip(Loc.Get("trade.shortage.tip"));
    }

    private void JumpToShortage()
    {
        if (_shortages.Count == 0) return;
        var goods = _shortageCatalog;
        var nation = _shortageNation;
        var (_, index) = _shortages[_shortageCursor];
        NavigateWorkspace(_tradeScreenLayer, () =>
        {
            if (InspectedTradeNation() is not { } player) return;
            if (player != nation || !ReferenceEquals(CommodityCatalog.Snapshot.AllGoods, goods))
            {
                BindTradeScreen(player);
                return;
            }
            ShowTradeGood(index);
            _shortageCursor++;
            ShowShortageTarget();
        });
    }

    // The trade desk has already opened normally. A stale report must leave that
    // choice alone, even if a simulation step delayed navigation to another frame.
    private void RevealHouseholdShortage(int nationId, Commodity good)
    {
        if (_openScreen != "Trade" || _tradeGoods is not { } goods) return;
        NavigateWorkspace(_tradeScreenLayer, () =>
        {
            if (_openScreen != "Trade" || InspectedTradeNation() is not { } player) return;
            if (player != _shortageNation || !ReferenceEquals(CommodityCatalog.Snapshot.AllGoods, goods))
            {
                BindTradeScreen(player);
                return;
            }
            if (player.Id != nationId || !ReferenceEquals(_tradeGoods, goods) ||
                HouseholdReading.Read(_campaign, player).MainShortage != good) return;
            int index = Array.IndexOf(goods, good);
            if (index >= 0 && _tradeGoodOrder.Contains(good)) ShowTradeGood(index);
        });
    }

    private void ShowTradeGood(int index)
    {
        SelectTradeGood(_tradeGoods[index]);
        _tradeMatrixScroll.ScrollVertical = Math.Max(0, index * TradeStride - TradeStride);
        _tradeInstructionScroll.EnsureControlVisible(_tradeGoodFlow);
        _tradeInstructionScroll.EnsureControlVisible(_tradeGoodPicker);
    }

    private void MarkSelectedTradeGood(Commodity good)
    {
        if (_tradeGoods is null) return;
        var index = Array.IndexOf(_tradeGoods, good);
        if (index < 0 || index >= _tradeGoodButtons.Count) return;
        var button = _tradeGoodButtons[index];
        if (_tradeSelection is null)
        {
            _tradeSelection = new ColorRect { Name = "TradeSelectedGood", MouseFilter = MouseFilterEnum.Ignore };
            button.AddChild(_tradeSelection);
            _tradeSelection.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.LeftWide);
            _tradeSelection.OffsetLeft = 2;
            _tradeSelection.OffsetRight = 5;
            _tradeSelection.OffsetTop = 3;
            _tradeSelection.OffsetBottom = -3;
        }
        else if (_tradeSelection.GetParent() != button) _tradeSelection.Reparent(button, false);
        _tradeSelection.Color = Ui.Colour("text.accent");
    }

    private void SelectTradeGood(Commodity good)
    {
        CancelWorkspaceNavigation(_tradeScreenLayer);
        var index = _tradeGoodOrder.IndexOf(good);
        if (index >= 0) _tradeGoodPicker.Selected = index;
        RefreshTradeInstructions();
    }

    // ------------------------------------------------------------------ the partners

    private bool TradePartnersInRange() => !InterfaceScale.CompactCanvas ||
        _tradeMatrixScroll.ScrollVertical + _tradeMatrixScroll.Size.Y + TradeMargin * TradeStride >= _tradeGoodButtons.Count * TradeStride;

    private void RefreshTradePartners(Nation player)
    {
        _tradePartnersPending = false;
        _tradePartnerRows.CustomMinimumSize = Vector2.Zero;
        // A fresh start has neither named routes nor saved totals. Avoid creating
        // a route index, three dictionaries and sorted sequences for an empty list.
        if (_campaign.TradeRoutes.Count == 0 && player.TradePartners.Count == 0)
        {
            foreach (var row in _tradePartnerRowList) row.Select.Visible = false;
            ShowTradePartnerCount(0, 0, fromTotals: true);
            return;
        }
        // What flowed each way with each partner. The market week already filed this
        // country's routes; the page reads that list instead of every route in the world.
        var soldTo = new Dictionary<int, float>();
        var boughtFrom = new Dictionary<int, float>();
        var byGood = new Dictionary<int, List<TradeRoute>>();
        foreach (var route in TradeNetwork.RoutesTouching(_campaign, player.Id))
        {
            if (route.SellerId == player.Id)
            {
                soldTo[route.BuyerId] = soldTo.GetValueOrDefault(route.BuyerId) + route.Value;
                AddPartnerRoute(byGood, route.BuyerId, route);
            }
            else if (route.BuyerId == player.Id)
            {
                boughtFrom[route.SellerId] = boughtFrom.GetValueOrDefault(route.SellerId) + route.Value;
                AddPartnerRoute(byGood, route.SellerId, route);
            }
        }

        var partnerIds = soldTo.Keys.Union(boughtFrom.Keys)
            .OrderByDescending(id => soldTo.GetValueOrDefault(id) + boughtFrom.GetValueOrDefault(id))
            .Take(10)
            .ToArray();
        // Named routes are a consequence of the week - they are not saved, so a campaign
        // straight out of a save has none of them until the market next closes. The totals
        // each partner is worth ARE saved, so rather than an empty page the list falls
        // back on those, marked as what they are.
        var fromTotals = partnerIds.Length == 0;
        if (fromTotals)
            partnerIds = player.TradePartners
                .Where(entry => entry.Value > 0f)
                .OrderByDescending(entry => entry.Value)
                .Select(entry => entry.Key).Take(10).ToArray();

        for (var index = partnerIds.Length; index < _tradePartnerRowList.Count; index++)
            _tradePartnerRowList[index].Select.Visible = false;
        for (var index = 0; index < partnerIds.Length; index++)
        {
            if (index >= _tradePartnerRowList.Count) _tradePartnerRowList.Add(BuildTradePartnerRow());
            var row = _tradePartnerRowList[index];
            var partner = _campaign.NationById(partnerIds[index]);
            row.Select.Visible = partner is not null;
            if (partner is null) continue;
            row.Nation = partner;
            SetFlag(row.Flag, partner.Tag, 16);
            row.Name.Text = partner.DisplayName;
            var sold = soldTo.GetValueOrDefault(partner.Id);
            var bought = boughtFrom.GetValueOrDefault(partner.Id);
            if (fromTotals)
            {
                // Only the week's total is saved, not which way it went.
                var saved = player.TradePartners.GetValueOrDefault(partner.Id);
                row.Sold.Text = "";
                row.Bought.Text = "";
                row.Value.Text = Fmt.Money(saved);
                row.Value.AddThemeColorOverride("font_color", Ui.Colour("text.body_soft"));
            }
            else
            {
                // What went each way, and what that comes to: the balance was the larger of the
                // two flows with a sign on it, which for Germany read -$584M on a week of $47M
                // sold and $584M bought.
                row.Sold.Text = Fmt.Money(sold);
                row.Bought.Text = Fmt.Money(bought);
                var balance = sold - bought;
                row.Value.Text = MathF.Abs(balance) < 0.0000005f ? "—"
                    : balance > 0f ? "+" + Fmt.Money(balance) : Fmt.Money(balance);
                row.Value.AddThemeColorOverride("font_color",
                    balance >= 0f ? Ui.Colour("state.positive") : Ui.Colour("state.negative"));
            }
            var routes = byGood.GetValueOrDefault(partner.Id);
            row.Select.TooltipText = Ui.Tip(routes is null || routes.Count == 0
                ? partner.DisplayName
                : partner.DisplayName + "\n" + string.Join("\n", routes
                    .GroupBy(route => route.Commodity)
                    .Select(group => (Commodity: group.Key, Value: group.Sum(route => route.Value)))
                    .OrderByDescending(entry => entry.Value)
                    .Take(4)
                    .Select(entry => Simulation.Loc.Format("{0} · {1}", Simulation.Loc.Get(CommodityCatalog.Get(entry.Commodity).Name), Fmt.Money(entry.Value)))));
        }

        ShowTradePartnerCount(partnerIds.Length, player.TradePartners.Count, fromTotals);
    }

    private void ShowTradePartnerCount(int shown, int total, bool fromTotals)
    {
        _tradePartnersShown.Text = Simulation.Loc.Format("{0:N0} of {1:N0} partners shown", (float)shown, (float)total) +
                                   (fromTotals ? " · " + Tr("totals of the last closed week") : "");
    }

    private static void AddPartnerRoute(Dictionary<int, List<TradeRoute>> table, int partnerId, TradeRoute route)
    {
        if (!table.TryGetValue(partnerId, out var routes))
            table[partnerId] = routes = new List<TradeRoute>();
        routes.Add(route);
    }

    private TradePartnerRow BuildTradePartnerRow()
    {
        var row = new TradePartnerRow();
        // A Button is not a container: a child laid out inside it goes by its anchors, and
        // a child with no anchors goes nowhere - it sits at the top-left corner at its own
        // minimum size, so the row reads as a one-pixel smear. Anchor the inner box to the
        // full rectangle, inset by the row style's own padding, and give the button the
        // height the row needs, which a plain Button does not take from its children.
        row.Select = new Button { SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 26) };
        row.Select.AddThemeStyleboxOverride("normal", ShellRowStyle(true));
        row.Select.AddThemeStyleboxOverride("hover", ShellRowStyle(false));
        row.Select.AddThemeStyleboxOverride("pressed", ShellRowStyle(false));
        row.Select.AddThemeStyleboxOverride("focus", ShellRowStyle(true));

        var inner = new HBoxContainer();
        inner.AddThemeConstantOverride("separation", 8);
        inner.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        inner.OffsetLeft = 9;
        inner.OffsetRight = -9;
        inner.OffsetTop = 3;
        inner.OffsetBottom = -3;
        row.Select.AddChild(inner);

        row.Flag = FlagBadge("", 16);
        inner.AddChild(row.Flag);
        row.Name = Title("", 12, Ui.Colour("text.body"));
        Fixed(row.Name, 0);
        row.Name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.Name.ClipText = true;
        row.Name.AutowrapMode = TextServer.AutowrapMode.Off;
        inner.AddChild(row.Name);
        row.Sold = Title("", 12, Ui.Colour("text.body"));
        Fixed(row.Sold, PartnerSoldWidth);
        row.Sold.HorizontalAlignment = HorizontalAlignment.Right;
        inner.AddChild(row.Sold);
        row.Bought = Title("", 12, Ui.Colour("text.body"));
        Fixed(row.Bought, PartnerBoughtWidth);
        row.Bought.HorizontalAlignment = HorizontalAlignment.Right;
        inner.AddChild(row.Bought);
        row.Value = Title("", 12, Ui.Colour("text.bright"));
        Fixed(row.Value, PartnerBalanceWidth);
        row.Value.HorizontalAlignment = HorizontalAlignment.Right;
        inner.AddChild(row.Value);

        // Attached once, at construction: the list repaints its figures on every refresh,
        // and a handler re-attached per repaint is a handler that fires twice, then three
        // times, for one click.
        row.Select.Pressed += () =>
        {
            if (row.Nation is null) return;
            _globe.SetMapModeSubject(row.Nation);
            _globe.FocusOn(row.Nation.CapitalLatitude, row.Nation.CapitalLongitude, 6.8f);
        };
        _tradePartnerRows.AddChild(row.Select);
        return row;
    }
}
