// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce;
using DealOrForce.Simulation;

internal static class TradeReadingTests
{
    [TestSuite("--trade-reading-only", IncludeInDefaultRun = false,
        Description = "Route totals, fiscal basis, available stock and rounded net quantities in English and Russian")]
    internal static void Run()
    {
        var language = Loc.Language;
        try
        {
            foreach (var code in new[] { "english", "russian" })
            {
                Loc.Language = code;
                bool ru = code == "russian";
                CheckWeek(ru);
                char separator = ru ? ',' : '.';
                CheckNetBoundaries(separator);
                CheckStockAndPrice();
                CheckSmallOrders(separator);
                CheckQuantityLimits(separator);
                Console.WriteLine($"PASS trade reading {code}");
            }
        }
        finally { Loc.Language = language; }
    }

    private static void CheckWeek(bool ru)
    {
        var c = new Campaign(338);
        var n = new Nation { Name = "Example", Tag = "ZZ1", MapIndex = 1, Population = 1000000,
            ImportValue = 2.17f, ExportValue = 3.07f, WeeklyTradeBalance = .0095f, MarketAccess = .96f };
        c.AddNation(n);
        var fp = CampaignFingerprint.Of(c);
        string text = TradeReading.Summary(n, true);
        Require(text.Contains(ru ? "Сальдо +$900" : "Balance +$900M") &&
            text.Contains(ru ? "База бюджета +$9,5" : "Budget base +$9.5M"), "two different weekly figures: " + text);
        Require(text.Contains(Fmt.Money(n.ImportValue)) && text.Contains(Fmt.Money(n.ExportValue)) &&
            !text.Contains('{'), "gross flows are unchanged");
        Require(!TradeReading.Summary(n, false).Contains("$"), "no fabricated week at opening");
        Require(fp == CampaignFingerprint.Of(c), "reading does not alter the campaign");
        n.WeeklyTradeBalance = -.0008f;
        n.ExportValue = .10f;
        text = TradeReading.Summary(n, true);
        Require(text.Contains(ru ? "Сальдо −$2,07" : "Balance −$2.07B") &&
            text.Contains(ru ? "База бюджета −$800" : "Budget base −$800k"), "small negative basis: " + text);
        n.WeeklyTradeBalance = 0;
        n.ImportValue = n.ExportValue;
        Require(!TradeReading.Summary(n, true).Contains("+$0"), "empty signed balance");
        c.Defines.MarketTreasuryTradeShare = .125f;
        Require(TradeReading.BudgetNote(c.Defines).Contains(ru ? "12,5" : "12.5"), "active rules drive the note");
    }

    private static void CheckNetBoundaries(char separator)
    {
        foreach (float raw in new[] { -.000049f, -1e-6f, -0f, 0f, .000049f })
        {
            float shown = TradeReading.DisplayedNet(raw);
            Require(TradeReading.NetText(shown) == $"0{separator}0", "neutral rounded zero");
            Require(TradeReading.NetColour(shown) == "text.body_soft", "neutral colour");
        }
        foreach (var (raw, expected, colour) in new[]
        {
            (-.00005f, $"−0{separator}0001", "state.negative"), (.00005f, $"+0{separator}0001", "state.positive"),
            (-.049f, $"−0{separator}049", "state.negative"), (.049f, $"+0{separator}049", "state.positive"),
            (-.05f, $"−0{separator}05", "state.negative"), (.05f, $"+0{separator}05", "state.positive")
        })
        {
            float shown = TradeReading.DisplayedNet(raw);
            Require(TradeReading.NetText(shown) == expected, "rounding boundary");
            Require(TradeReading.NetColour(shown) == colour, "signed colour");
        }
    }

    private static void CheckStockAndPrice()
    {
        var q = new MarketQuote { Production = 12f, Drawn = 2f, Imports = 3f, Exports = 1f, Demand = 14.001f,
            Price = .001f, Satisfaction = .95f };
        Require(TradeReading.Domestic(q).Contains(Fmt.Number(10f)) && TradeReading.Domestic(q).Contains(Fmt.Number(2f)),
            "domestic output and stock are separate");
        Require(TradeReading.Foreign(q).Contains(Fmt.Money(q.Price)), "unit price");
        Require(TradeReading.DisplayedNet(q.Net) == -.001f && q.Net < 0f && q.IsShortage, "visual rounding leaves supply intact");
    }

    private static void CheckSmallOrders(char separator)
    {
        // Observed fuel order, 2024 scenario, seed 42, day 35.
        var q = new MarketQuote { Demand = .012446911f, Imports = .011824565f, Satisfaction = .95f };
        string demand = $"0{separator}0124";
        string imports = $"0{separator}0118";
        Require(TradeReading.Quantity(q.Demand) == demand, "positive demand in table");
        Require(TradeReading.Domestic(q).Contains(demand), "positive demand in details");
        Require(TradeReading.Quantity(q.Imports) == imports, "partial imports in table");
        Require(TradeReading.Foreign(q).Contains(imports), "partial imports in details");
        float net = TradeReading.DisplayedNet(q.Net);
        Require(TradeReading.NetText(net) == $"−0{separator}0006", "visible shortfall");
        Require(TradeReading.NetColour(net) == "state.negative", "small shortfall colour");
        Require(q.Net < 0 && q.IsShortage, "formatting does not change the shortfall");
        q.Drawn = .0003f;
        q.Production = .0005f;
        string local = TradeReading.Domestic(q);
        Require(local.Contains($"0{separator}0002"), "small local output excludes stock");
        Require(local.Contains($"0{separator}0003"), "small stock draw");
    }

    private static void CheckQuantityLimits(char separator)
    {
        Require(TradeReading.Quantity(-0f) == $"0{separator}0", "real zero stays neutral");
        Require(TradeReading.Quantity(.1f) == $"0{separator}1", "ordinary precision");
        Require(TradeReading.Quantity(.0001f) == $"0{separator}0001", "smallest decimal");
        Require(TradeReading.Quantity(.000012f) == $"1{separator}2E-5", "trace quantity");
        Require(TradeReading.Quantity(float.MaxValue) == $"3{separator}4E38", "bounded large order");
        Require(TradeReading.NetText(-12500f) == $"−1{separator}25E4", "large signed balance");
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Trade reading: " + detail);
    }
}
