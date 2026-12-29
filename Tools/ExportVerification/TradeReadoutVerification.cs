// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    internal bool VerificationTradeReadout(out string report)
    {
        var faults = new List<string>();
        var nation = InspectedTradeNation();
        var settled = _campaign.ElapsedDays >= _campaign.Defines.EconomyTickDays;
        if (_tradeScreenSummary.Text != TradeReading.Summary(nation, settled) ||
            _tradeBudgetNote.Visible != settled || settled && _tradeBudgetNote.Text != TradeReading.BudgetNote(_campaign.Defines))
            faults.Add("weekly summary");
        var headings = _tradeHeadings.GetChildren().OfType<Label>().ToArray();
        if (headings.Length != 8) faults.Add("column count");
        foreach (var heading in headings) CheckSingle(heading);
        foreach (var label in _tradeCoverLines.Concat(new[] { _tradeScreenSummary, _tradeBudgetNote,
                     _tradeQuantityNote, _tradeOrdersNote, _tradeGoodBalance, _tradeGoodFlow }))
        {
            if (!label.Visible || label.Text.Length == 0) continue;
            if (label.ClipText || label.GetVisibleLineCount() < label.GetLineCount()) faults.Add($"cut {label.Name}");
        }

        int visible = 0;
        var viewport = _tradeMatrixScroll.GetGlobalRect().Grow(1f);
        foreach (var row in _tradeScreenRows)
        {
            if (!row.Figures.IsVisibleInTree() || !viewport.Encloses(row.Select.GetGlobalRect())) continue;
            visible++;
            Control[] columns = { row.NameSlot, row.Made, row.Wanted, row.Bought, row.Sold, row.Net, row.Price, row.SupplyReading };
            CheckTradeName(row, faults);
            for (int i = 0; i < Math.Min(columns.Length, headings.Length); i++)
            {
                var cell = columns[i].GetGlobalRect();
                var header = headings[i].GetGlobalRect();
                if (Math.Abs(cell.Position.X - header.Position.X) > 2 || Math.Abs(cell.End.X - header.End.X) > 2)
                    faults.Add($"column {i} header={header} cell={cell}");
                if (i > 0 && columns[i] is Label amount) CheckSingle(amount);
            }
            CheckSingle(row.Supply);
            if (nation.Market.TryGetValue(row.Good, out var quote))
            {
                var net = TradeReading.DisplayedNet(quote.Net);
                if (row.Net.Text != TradeReading.NetText(net) ||
                    !row.Net.GetThemeColor("font_color").IsEqualApprox(Ui.Colour(TradeReading.NetColour(net))))
                    faults.Add($"net {row.Good}");
            }
        }
        if (visible < Math.Min(3, _tradeGoods.Length)) faults.Add("too few complete rows");
        report = $"TRADE_READING language={Loc.Language} canvas={GetViewportRect().Size} " +
            $"matrix={_tradeMatrixScroll.Size} complete={visible} settled={settled} " +
            $"errors={faults.Count} {string.Join(" | ", faults.Take(3))}";
        GD.Print(report);
        return faults.Count == 0;

        void CheckSingle(Label label)
        {
            var width = label.GetThemeFont("font").GetStringSize(label.Text, fontSize: label.GetThemeFontSize("font_size")).X;
            if (width > label.Size.X + 1) faults.Add($"{label.Text} needs {width} in {label.Size.X}");
        }
    }

    private void CheckTradeName(TradeScreenRow row, List<string> faults)
    {
        var label = row.Name;
        var text = label.GetThemeFont("font").GetStringSize(label.Text, fontSize: label.GetThemeFontSize("font_size"));
        if (row.Select.AccessibilityName != label.Text || label.GetVisibleLineCount() < 1)
            faults.Add($"missing commodity name {row.Good}");
        if (!_tradeStacked) return;
        if (text.X > label.Size.X + 1 || !row.Select.GetGlobalRect().Grow(1).Encloses(label.GetGlobalRect()))
            faults.Add($"cut narrow commodity name {row.Good}");
        if (label.GetGlobalRect().End.Y > row.Made.GetGlobalRect().Position.Y + 1)
            faults.Add($"overlapping commodity and quantity {row.Good}");
    }
}
