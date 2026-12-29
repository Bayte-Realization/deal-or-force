// SPDX-License-Identifier: GPL-3.0-only
using System;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // Header and recycled rows share minimums, stretch ratios, icon slot and gutters.
    private const int TradeGutter = 4, TradeInset = 5, TradeGlyph = 16;
    private readonly record struct TradeColumn(string Label, int Minimum, float Weight);
    private static readonly TradeColumn TradeName = new("trade.column.good", 88, 4.35f);
    private static readonly TradeColumn TradeLocal = new("trade.column.local", 48, 1f);
    private static readonly TradeColumn TradeDemand = new("trade.column.demand", 48, 1f);
    private static readonly TradeColumn TradeIn = new("trade.column.imports", 48, 1f);
    private static readonly TradeColumn TradeOut = new("trade.column.exports", 48, 1f);
    private static readonly TradeColumn TradeNet = new("trade.column.net", 56, 1.12f);
    private static readonly TradeColumn TradePrice = new("trade.column.price", 68, 1.5f);
    private static readonly TradeColumn TradeCover = new("trade.column.cover", 80, 1.8f);
    private HBoxContainer _tradeHeadings;
    private Label _tradeBudgetNote, _tradeQuantityNote, _tradeOrdersNote;

    private void FitTradeColumns(VBoxContainer rows, HBoxContainer body, VBoxContainer market)
    {
        var width = GetViewportRect().Size.X;
        var narrow = width < 1200;
        var margin = rows.GetParent<MarginContainer>();
        var inset = narrow ? 7 : InterfaceScale.CompactCanvas ? 15 : 22;
        margin.AddThemeConstantOverride("margin_left", inset);
        margin.AddThemeConstantOverride("margin_right", inset);
        body.AddThemeConstantOverride("separation", narrow ? 6 : 14);
        market.CustomMinimumSize = new Vector2(width >= 1280 ? 716 : 0, 0);
        _tradeInstructionScroll.CustomMinimumSize = new Vector2(narrow ? 288 : 320, 0);
    }

    // A translated commodity can be longer than the entire first column. On a
    // short row the name then owns its own line. Keep the eight column stops
    // shared with the header and the virtual list's stride equal for all goods.
    private void ReflowTradeRows()
    {
        var width = _tradeMatrixScroll.Size.X;
        if (width > 0) SetTradeRowSize(width < 695);
        QueueTradeWindow();
    }

    private void SetTradeRowSize(bool stacked)
    {
        var height = stacked ? Math.Max(48, 2 * Ui.Text(13) + 18) : 28;
        if (_tradeRowHeight == height) return;
        var scroll = _tradeMatrixScroll;
        float top = scroll.ScrollVertical / (float)TradeStride;
        _tradeRowHeight = height;
        _tradeStacked = stacked;
        foreach (var button in _tradeGoodButtons)
            button.CustomMinimumSize = new Vector2(0, height);
        foreach (var row in _tradeScreenRows) PlaceTradeName(row);
        if (top > 0) Callable.From(() => RestoreTradeRow(scroll, height, top)).CallDeferred();
    }

    private void RestoreTradeRow(ScrollContainer scroll, int height, float top)
    {
        if (_tradeRowHeight != height || scroll != _tradeMatrixScroll) return;
        if (IsInstanceValid(scroll)) scroll.ScrollVertical = Mathf.RoundToInt(top * TradeStride);
    }

    private void PlaceTradeName(TradeScreenRow row)
    {
        var slot = _tradeStacked ? row.Figures : row.NameSlot;
        if (row.Name.GetParent() != slot) row.Name.Reparent(slot, false);
        row.Name.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        if (!_tradeStacked)
        {
            row.Cells.OffsetTop = 3;
            return;
        }
        // The icon and numbers stay on the same baseline below the full name.
        var split = _tradeRowHeight / 2;
        row.Cells.OffsetTop = split;
        row.Name.AnchorBottom = 0;
        row.Name.OffsetLeft = TradeInset;
        row.Name.OffsetRight = -TradeInset;
        row.Name.OffsetTop = 2;
        row.Name.OffsetBottom = split;
    }

    private static T InTradeColumn<T>(T cell, TradeColumn column) where T : Control
    {
        cell.CustomMinimumSize = new Vector2(column.Minimum, 0);
        cell.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        cell.SizeFlagsStretchRatio = column.Weight;
        cell.MouseFilter = MouseFilterEnum.Ignore;
        return cell;
    }

    private static Label TradeNote(VBoxContainer parent, string key, string name)
    {
        var label = Title(key, 12, Ui.Colour("text.body_soft"));
        label.Name = name;
        label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        parent.AddChild(label);
        return label;
    }

    private MarginContainer TradeHeader(VBoxContainer market)
    {
        var margin = new MarginContainer();
        margin.AddThemeConstantOverride("margin_left", TradeInset);
        margin.AddThemeConstantOverride("margin_right", TradeInset);
        market.AddChild(margin);
        _tradeHeadings = new HBoxContainer { Name = "TradeHeadings" };
        _tradeHeadings.AddThemeConstantOverride("separation", TradeGutter);
        margin.AddChild(_tradeHeadings);
        _tradeHeadings.AddChild(new Control { CustomMinimumSize = new Vector2(TradeGlyph, 0) });
        foreach (var column in new[] { TradeName, TradeLocal, TradeDemand, TradeIn, TradeOut, TradeNet, TradePrice, TradeCover })
        {
            var label = Fixed(Title(column.Label, 12, Ui.Colour("text.caption")));
            label.HorizontalAlignment = column == TradeName ? HorizontalAlignment.Left :
                column == TradeCover ? HorizontalAlignment.Center : HorizontalAlignment.Right;
            _tradeHeadings.AddChild(InTradeColumn(label, column));
        }
        return margin;
    }

    private void AlignTradeHeader(MarginContainer margin)
    {
        // A scrollbar can appear when a mod adds goods. Use its actual footprint.
        void Align()
        {
            var gap = (int)MathF.Round(_tradeMatrixScroll.Size.X - _tradeGoodRows.Size.X);
            if (gap < 0 || gap > _tradeMatrixScroll.GetVScrollBar().Size.X + TradeGutter || _tradeGoodRows.Size.X <= 0 ||
                margin.GetThemeConstant("margin_right") == TradeInset + gap) return;
            margin.AddThemeConstantOverride("margin_right", TradeInset + gap);
        }
        _tradeGoodRows.Resized += Align;
        _tradeMatrixScroll.Resized += Align;
    }
}
