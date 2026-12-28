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
                CheckWeek(code == "russian");
                CheckQuantities(code == "russian");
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

    private static void CheckQuantities(bool ru)
    {
        foreach (float raw in new[] { -.049f, -1e-6f, -0f, 0f, .049f })
        {
            float shown = TradeReading.DisplayedNet(raw);
            Require(TradeReading.NetText(shown) == (ru ? "0,0" : "0.0") &&
                TradeReading.NetColour(shown) == "text.body_soft", "neutral rounded zero");
        }
        foreach (int sign in new[] { -1, 1 })
        {
            float shown = TradeReading.DisplayedNet(sign * .05f);
            Require(TradeReading.NetText(shown) == (sign < 0 ? "−" : "+") + (ru ? "0,1" : "0.1") &&
                TradeReading.NetColour(shown) == (sign < 0 ? "state.negative" : "state.positive"), "rounding boundary");
        }
        var q = new MarketQuote { Production = 12f, Drawn = 2f, Imports = 3f, Exports = 1f, Demand = 14.001f,
            Price = .001f, Satisfaction = .95f };
        Require(TradeReading.Domestic(q).Contains(Fmt.Number(10f)) && TradeReading.Domestic(q).Contains(Fmt.Number(2f)),
            "domestic output and stock are separate");
        Require(TradeReading.Foreign(q).Contains(Fmt.Money(q.Price)), "unit price");
        Require(TradeReading.DisplayedNet(q.Net) == 0f && q.Net < 0f && q.IsShortage, "visual rounding leaves supply intact");
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Trade reading: " + detail);
    }
}
