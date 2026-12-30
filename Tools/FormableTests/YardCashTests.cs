// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Text.Json;
using DealOrForce.Simulation;
using Mode = DealOrForce.Simulation.MobilisationMode;

internal static class YardCashTests
{
    [TestSuite("--yard-cash-only", IncludeInDefaultRun = false,
        Description = "Cash paid, change, funding thresholds and restoration for naval orders.")]
    public static void Run()
    {
        foreach (var (year, days) in new[] { (1619, 1080), (1854, 1440), (2024, 6172) })
        {
            FullPrice(year, days);
            LargeTreasury(year, days);
        }
        NoAdvance();
        ChangeCanPay();
        Repricing();
        SaveChange();
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Yard cash: " + detail);
    }

    private static Campaign Coast(int year)
    {
        var c = ExclaveSupplyTests.Rack();
        c.ConfigureSinglePlayer(0);
        c.Date = new GameDate(year, 1, 1);
        c.Defines.AiNavalAmbition = 0;
        return c;
    }

    private static CommissionNewFleetCommand Request(int count = 5) =>
        new() { IssuerId = 0, ProvinceId = -1, Hulls = count, Mode = Mode.Standard };

    private static Fleet Order(Campaign c, CommissionNewFleetCommand order)
    {
        order.Apply(c);
        Check(order.Refusal.Length == 0, order.Refusal);
        return c.Fleets[^1];
    }

    private static void FullPrice(int year, int days)
    {
        var c = Coast(year);
        var n = c.Nations[0];
        var order = Request();
        var offer = FleetQuote.For(c, n, order);
        n.Treasury = MathF.BitDecrement(offer.Total);
        var f = Order(c, order);
        for (int day = 1; day < days; day++) Shipbuilding.Tick(c);
        Check(f.Hulls == 4 && f.HullsOrdered == 1, "one delivery left");
        var before = (n.Treasury, n.YardPrepaid, f.HullProgress);
        Check(n.Treasury < Shipbuilding.DailyCost(c, n), "insufficient funds forecast");
        Shipbuilding.Tick(c);
        Check(before == (n.Treasury, n.YardPrepaid, f.HullProgress), "one float below the full price must pause");
        n.Treasury += offer.Total - MathF.BitDecrement(offer.Total);
        Shipbuilding.Tick(c);
        Check(f.Hulls == 5 && f.HullsOrdered == 0, "funding up to the exact quote completes all five");
        CheckPrice(offer, n, offer.Total);
    }

    private static void CheckPrice(FleetQuote offer, Nation n, float opening)
    {
        double gross = offer.Advance + (double)offer.Ordered * offer.Rate.UnitCost;
        Check(n.Treasury + n.YardPrepaid == opening - gross, "price and unused change reconcile");
        Check(n.Treasury >= 0 && n.YardPrepaid >= 0, "no unposted debt");
    }

    private static void LargeTreasury(int year, int days)
    {
        var c = Coast(year);
        var n = c.Nations[0];
        n.Treasury = 32768f;
        MoneyLedger.Close(c, n);
        var order = Request();
        var offer = FleetQuote.For(c, n, order);
        var f = Order(c, order);
        double paid = 0;
        for (int day = 1; day <= days; day++)
        {
            var cash = n.Treasury;
            var debit = Shipbuilding.DailyCost(c, n);
            Shipbuilding.Tick(c);
            Check(cash - n.Treasury == debit, "displayed withdrawal matches the treasury");
            if (day % 7 == 0 || day == days) paid += Close(c, n);
        }
        Check(f.Hulls == 5 && paid > 0 && paid == 32768d - n.Treasury, "actual payments through the military ledger");
        CheckPrice(offer, n, 32768f);
        double change = n.YardPrepaid;
        Demobilisation.Decommission(c, n, f);
        Check(n.YardPrepaid == change && n.Treasury + change < 32768d, "scrapping cannot create money");
    }

    private static float Close(Campaign c, Nation n)
    {
        MoneyLedger.Close(c, n);
        Check(MoneyLedger.LastWeek(n, MoneyFlow.Other) == 0, "no unexplained cash movement");
        return -MoneyLedger.LastOut(n, MoneyFlow.Military);
    }

    private static void NoAdvance()
    {
        var c = Coast(1619);
        var n = c.Nations[0];
        Order(c, Request(1));
        Order(c, Request(1));
        n.Treasury = 32f;
        double funds = n.Treasury + n.YardPrepaid;
        var f = Order(c, Request(1));
        Check(f.Hulls == 0 && n.Treasury == 32f, "waiting for the first hull");
        for (int day = 0; day < 270; day++) Shipbuilding.Tick(c);
        Check(n.Treasury < 32f && f.Hulls == 1, "tiny payments cannot disappear");
        Check(n.Treasury + n.YardPrepaid == funds - ShipPrices.HullCost(c), "one full hull paid");
        Demobilisation.Decommission(c, n, f);
        Check(n.Treasury + n.YardPrepaid < funds, "no first-hull refund loop");
    }

    private static void ChangeCanPay()
    {
        var c = Coast(1619);
        var n = c.Nations[0];
        n.Treasury = 32768f;
        var offer = FleetQuote.For(c, n, Request(1));
        Order(c, Request(1));
        Check(32768f - n.Treasury == offer.CashNow, "show the full withdrawal before confirming");
        var next = FleetQuote.For(c, n, Request(1));
        Check(next.CashNow == 0 && next.Funding(n) == 0, "paid change covers a second charter");
        Check(!offer.SameTerms(next), "the quoted cash amount changed");
        double change = n.YardPrepaid;
        n.Treasury = 0;
        Order(c, Request(1));
        Check(n.Treasury == 0 && n.YardPrepaid == change - next.Advance, "spend previously paid change once");
    }

    private static void Repricing()
    {
        var c = Coast(1619);
        var n = c.Nations[0];
        var f = Order(c, Request(2));
        Shipbuilding.Tick(c);
        var work = f.HullProgress;
        var funds = n.Treasury + n.YardPrepaid;
        c.Date = new GameDate(1854, 1, 1);
        Shipbuilding.Tick(c);
        var bill = ((double)f.HullProgress - work) * ShipPrices.HullCost(c);
        Check(bill > 0 && n.Treasury + n.YardPrepaid == funds - bill, "only new work uses the new price");
        var before = (n.Treasury, n.YardPrepaid);
        new OrderHullsCommand { IssuerId = n.Id, FleetId = f.Id, Count = -1 }.Apply(c);
        Check(f.HullsOrdered == 0 && before == (n.Treasury, n.YardPrepaid), "cancellation cannot cash out change");
    }

    private static void SaveChange()
    {
        var c = Coast(1619);
        var n = c.Nations[0];
        var options = new JsonSerializerOptions { IncludeFields = true };
        var legacy = JsonSerializer.Deserialize<Nation>("{}", options);
        Check(legacy.YardPrepaid == 0, "old saves owe nothing");
        Check(!JsonSerializer.Serialize(legacy, options).Contains(nameof(Nation.YardPrepaid)), "no empty fields");
        Order(c, Request());
        Shipbuilding.Tick(c);
        var copy = JsonSerializer.Deserialize<Nation>(JsonSerializer.Serialize(n, options), options);
        Check(copy.YardPrepaid > 0 && copy.YardPrepaid == n.YardPrepaid, "preserve prepaid change");
        var stamp = CampaignFingerprint.Of(c);
        n.YardPrepaid = Math.BitIncrement(n.YardPrepaid);
        Check(CampaignFingerprint.Of(c) != stamp, "all bits affect synchronisation");
    }
}
