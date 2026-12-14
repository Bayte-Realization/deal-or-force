using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Renders a crisp, tabular "Income &amp; Expenses" breakdown card alongside fiscal charts
/// in <see cref="ShellEconomyWorkspaceView"/> and <see cref="DealOrForceGame"/> (Ledger Economy tab).
/// Uses Ui.Colour tokens and PresentationFonts.Tabular() with zero raw Color literals.
/// </summary>
internal static class ShellEconomyBreakdownCard
{
    public sealed class CardNodes
    {
        public PanelContainer Root;
        public VBoxContainer RevenueRows;
        public VBoxContainer ExpenseRows;
        public Label TotalRevLabel;
        public Label TotalExpLabel;
        public Label NetBalanceLabel;
        public Label SettledNoteLabel;
    }

    public static CardNodes Build(ShellContext ctx, VBoxContainer parent, string name = "ShellEconomyBreakdownCard")
    {
        var card = new PanelContainer
        {
            Name = name,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            ClipContents = true
        };
        card.AddThemeStyleboxOverride("panel",
            ctx?.BorderedBox("shell.well", "shell.engrave", 1, 2, 10, 8, 10, 8)
            ?? AtlasSurfaceSkin.Section("surface.inset"));
        parent.AddChild(card);

        var col = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        col.AddThemeConstantOverride("separation", 6);
        card.AddChild(col);

        var cols = new GridContainer { Columns = 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        cols.AddThemeConstantOverride("h_separation", 16);
        cols.AddThemeConstantOverride("v_separation", 4);
        col.AddChild(cols);

        var revBox = BuildColumn(ctx, cols, Loc.Get("REVENUE"), "shell.state.positive", out var revRows, out var totalRev);
        var expBox = BuildColumn(ctx, cols, Loc.Get("SPENDING"), "shell.state.negative_text", out var expRows, out var totalExp);
        _ = revBox;
        _ = expBox;

        var rule = ShellContext.CreateRuledLine(71, "shell.rule", 1.2f, 2f);
        col.AddChild(rule);

        var netRow = new HBoxContainer { ClipContents = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        netRow.AddThemeConstantOverride("separation", 8);
        col.AddChild(netRow);

        var netTitle = new Label
        {
            Text = Loc.Get("ui.eco.net_weekly_balance"),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        netTitle.AddThemeFontOverride("font", ctx?.Font("shell.serif_semibold") ?? PresentationFonts.For("ui.default"));
        netTitle.AddThemeFontSizeOverride("font_size", Ui.Text(12));
        netTitle.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        netRow.AddChild(netTitle);

        var netVal = new Label
        {
            Text = "—",
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        netVal.AddThemeFontOverride("font", PresentationFonts.Tabular());
        netVal.AddThemeFontSizeOverride("font_size", Ui.Text(14));
        netRow.AddChild(netVal);

        var note = new Label
        {
            Visible = false,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        note.AddThemeFontOverride("font", ctx?.Font("shell.sans") ?? PresentationFonts.For("ui.default"));
        note.AddThemeFontSizeOverride("font_size", Ui.Text(10));
        note.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
        col.AddChild(note);

        return new CardNodes
        {
            Root = card,
            RevenueRows = revRows,
            ExpenseRows = expRows,
            TotalRevLabel = totalRev,
            TotalExpLabel = totalExp,
            NetBalanceLabel = netVal,
            SettledNoteLabel = note
        };
    }

    private static VBoxContainer BuildColumn(
        ShellContext ctx, GridContainer cols, string heading, string totalColorTok,
        out VBoxContainer rows, out Label totalVal)
    {
        var box = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        box.AddThemeConstantOverride("separation", 3);
        cols.AddChild(box);

        var hdr = new Label { Text = heading, ClipText = true };
        hdr.AddThemeFontOverride("font", ctx?.Font("shell.sans") ?? PresentationFonts.For("ui.default"));
        hdr.AddThemeFontSizeOverride("font_size", Ui.Text(10));
        hdr.AddThemeColorOverride("font_color", Ui.Colour("shell.brass_hi"));
        box.AddChild(hdr);

        rows = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        rows.AddThemeConstantOverride("separation", 2);
        box.AddChild(rows);

        var totalRow = new HBoxContainer { ClipContents = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        totalRow.AddThemeConstantOverride("separation", 6);
        box.AddChild(totalRow);

        var totalLbl = new Label
        {
            Text = Loc.Get(totalColorTok == "shell.state.positive" ? "ui.eco.total_revenue" : "ui.eco.total_expenses"),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        totalLbl.AddThemeFontOverride("font", ctx?.Font("shell.serif_semibold") ?? PresentationFonts.For("ui.default"));
        totalLbl.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        totalLbl.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        totalRow.AddChild(totalLbl);

        totalVal = new Label { Text = "—", HorizontalAlignment = HorizontalAlignment.Right };
        totalVal.AddThemeFontOverride("font", PresentationFonts.Tabular());
        totalVal.AddThemeFontSizeOverride("font_size", Ui.Text(12));
        totalVal.AddThemeColorOverride("font_color", Ui.Colour(totalColorTok));
        totalRow.AddChild(totalVal);
        return box;
    }

    public static void Refresh(ShellContext ctx, CardNodes nodes, Campaign world, Nation nation, bool compact = false)
    {
        if (nodes?.Root is null || world is null || nation is null) return;
        if (nodes.Root.GetParent() is { } && nodes.RevenueRows.GetParent().GetParent() is GridContainer grid)
            grid.Columns = compact ? 1 : 2;

        var data = BudgetBreakdownAdapter.ReadBreakdown(world, nation);
        PopulateRows(ctx, nodes.RevenueRows, data.Revenues, positiveSide: true);
        PopulateRows(ctx, nodes.ExpenseRows, data.Expenses, positiveSide: false);

        nodes.TotalRevLabel.Text = Fmt.MoneyExact(data.PlannedDiffers ? data.PlannedRevenue : data.SettledRevenue);
        nodes.TotalExpLabel.Text = Fmt.MoneyExact(data.PlannedDiffers ? data.PlannedExpenses : data.SettledExpenses);

        var shownBal = data.PlannedDiffers ? data.PlannedBalance : data.SettledBalance;
        nodes.NetBalanceLabel.Text = Fmt.MoneyDelta(shownBal) + "/" + Loc.Get("week");
        nodes.NetBalanceLabel.AddThemeColorOverride("font_color",
            Ui.Colour(shownBal >= -0.0005f ? "shell.state.positive" : "shell.state.negative_text"));

        if (data.PlannedDiffers)
        {
            nodes.SettledNoteLabel.Visible = true;
            nodes.SettledNoteLabel.Text = Loc.Format("ui.eco.settled_vs_planned_fmt",
                Fmt.MoneyDelta(data.SettledBalance), Fmt.MoneyDelta(data.PlannedBalance));
        }
        else
        {
            nodes.SettledNoteLabel.Visible = false;
        }
    }

    private static void PopulateRows(
        ShellContext ctx, VBoxContainer container, IReadOnlyList<BudgetBreakdownAdapter.BreakdownLine> lines, bool positiveSide)
    {
        foreach (var ch in container.GetChildren())
        {
            container.RemoveChild(ch);
            ch.QueueFree();
        }
        foreach (var item in lines)
        {
            var row = new HBoxContainer { ClipContents = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            row.AddThemeConstantOverride("separation", 6);
            container.AddChild(row);

            var nameText = Loc.Get(item.LabelKey);
            if (item.Rate > 0.0001f)
                nameText = $"{nameText} ({item.Rate:P1})";

            var nameLbl = new Label
            {
                Text = nameText,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
            };
            nameLbl.AddThemeFontOverride("font", ctx?.Font("shell.sans") ?? PresentationFonts.For("ui.default"));
            nameLbl.AddThemeFontSizeOverride("font_size", Ui.Text(11));
            nameLbl.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_muted"));
            row.AddChild(nameLbl);

            var signedAmt = positiveSide ? item.WeeklyAmount : -MathF.Abs(item.WeeklyAmount);
            var valLbl = new Label
            {
                Text = Fmt.MoneyDelta(signedAmt),
                HorizontalAlignment = HorizontalAlignment.Right
            };
            valLbl.AddThemeFontOverride("font", PresentationFonts.Tabular());
            valLbl.AddThemeFontSizeOverride("font_size", Ui.Text(11));
            var tone = positiveSide
                ? (item.WeeklyAmount >= 0f ? "shell.state.positive" : "shell.state.negative_text")
                : "shell.state.negative_text";
            valLbl.AddThemeColorOverride("font_color", Ui.Colour(tone));
            row.AddChild(valLbl);
        }
    }
}
