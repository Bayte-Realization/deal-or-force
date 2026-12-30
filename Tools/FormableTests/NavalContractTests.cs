// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class NavalContractTests
{
    [TestSuite("--naval-contracts-only", IncludeInDefaultRun = false,
        Description = "Budget, yards, cancellation and commissioning from sail to the present.")]
    public static void Run()
    {
        foreach (var year in new[] {1619, 1622, 1854, 1914, 1945, 1986, 2024})
        foreach (var mode in Enum.GetValues<MobilisationMode>())
            PayForLaunch(year, mode);
        CalendarAndPayment();
        LongContract();
        OldHarbour();
        CoastalCapacity();
        OrdinaryShore();
        NoMoney();
        TwoQueues();
        SmallSquadrons();
        Prices();
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Shipyards: " + detail);
    }

    private static Campaign Coast(int year)
    {
        var c = ExclaveSupplyTests.Rack();
        c.ConfigureSinglePlayer(0);
        c.Date = new GameDate(year, 1, 1);
        c.Defines.AiNavalAmbition = 0;
        c.Nations[0].Treasury = 10f;
        c.States[0].Buildings[BuildingKind.Shipyard] = 2;
        c.Caches.ShipbuildingSlipways.Day = -1;
        return c;
    }

    private static CommissionNewFleetCommand Request(MobilisationMode mode) =>
        new() { IssuerId = 0, Hulls = 5, ProvinceId = -1, Mode = mode };

    private static void PayForLaunch(int year, MobilisationMode mode)
    {
        var c = Coast(year);
        var n = c.Nations[0];
        var order = Request(mode);
        var quote = FleetQuote.For(c, n, order);
        Check(quote.Harbour > 0, "test shore has a navigable harbour");
        Check(quote.Rate.Slipways > 0, "test shore has working slips");
        n.Treasury = quote.Total * 2;
        var before = n.Treasury;
        var debit = FleetQuote.For(c, n, order).CashNow;
        var stability = n.Stability;
        c.Commands.Enqueue(order);
        c.Commands.ApplyAll(c);
        Check(order.Refusal == "" && c.Fleets.Count == 1, "accept commission");
        var fleet = c.Fleets.Single();
        Check(fleet.Hulls == quote.Ready && fleet.HullsOrdered == quote.Ordered, "commissioned and on order");
        Check(n.Treasury == before - debit, "first payment");
        Check(n.Treasury + n.YardPrepaid == (double)before - quote.Advance, "charter price after change");
        Check(n.Stability == MathF.Max(0, stability - quote.StabilityCost), "stability");
        var (paid, day, deadline) = Settle(c, fleet, quote);
        Check(fleet.Hulls == 5 && fleet.HullsOrdered == 0 && fleet.HullProgress == 0f, "complete programme");
        Check(Math.Abs(paid - quote.Total) < 0.00005 * quote.Total, "same quoted total at fixed rates");
        var refund = Demobilisation.Decommission(c, n, fleet);
        Check(refund >= 0 && refund < paid && c.Fleets.Count == 0, "no modern refund for a historic vessel");
        Console.WriteLine($"NAVAL_QUOTE {year} {mode} paid={paid:R} days={day - 1} first={deadline} refund={refund:R}");
    }

    private static (double Paid, int Day, int Deadline) Settle(Campaign c, Fleet fleet, FleetQuote quote)
    {
        var n = c.Nations[0];
        var deadline = Shipbuilding.DaysToNextHull(c, fleet);
        Check(deadline > 0, "first completion forecast");
        int day = 0;
        double paid = quote.Advance + n.YardPrepaid;
        while (day++ < 2500 && fleet.HullsOrdered > 0)
        {
            var cash = n.Treasury;
            var daily = Shipbuilding.DailyCost(c, n);
            Shipbuilding.Tick(c);
            paid += daily;
            Check(n.Treasury == cash - daily, "today's quote matches the actual debit");
            if (day < deadline) Check(fleet.Hulls == quote.Ready, "no early hulls");
            if (day >= deadline) Check(fleet.Hulls > quote.Ready, "first hull arrives on schedule");
        }
        return (paid - n.YardPrepaid, day, deadline);
    }

    private static void CalendarAndPayment()
    {
        foreach (var (year, days, cash) in new[] { (1619, 270, .0023f), (1854, 360, .0728f), (2024, 1543, 67.1f) })
        {
            var c = Coast(year);
            c.States[0].Buildings.Clear();
            var n = c.Nations[0];
            n.Treasury = cash;
            var order = Request(MobilisationMode.Standard);
            var quote = FleetQuote.For(c, n, order);
            order.Apply(c);
            var fleet = c.Fleets.Single();
            Check(fleet is { Hulls: 1, HullsOrdered: 4 }, "one charter and four future deliveries");
            PayToEve(c, fleet, days);
            double change = year == 1854 ? CheckFinalDebit(c, fleet, quote) : 0;
            Shipbuilding.Tick(c);
            Check(fleet is { Hulls: 2, HullsOrdered: 3 }, $"first delivery on day {days} in {year}");
            if (year == 1854) Check(n.Treasury + n.YardPrepaid == change && fleet.HullProgress == 0, "paid the exact remaining work");
        }
    }

    private static void PayToEve(Campaign c, Fleet fleet, int days)
    {
        var n = c.Nations[0];
        for (int day = 0; day < days - 1; day++)
        {
            if (day % 30 == 0) Check(Shipbuilding.DaysToNextHull(c, fleet) == days - day, "monthly countdown");
            var expected = n.Treasury - Shipbuilding.DailyCost(c, n);
            Shipbuilding.Tick(c);
            Check(fleet.Hulls == 1 && n.Treasury == expected, "daily charge and no early delivery");
        }
        Check(Shipbuilding.DaysToNextHull(c, fleet) == 1, "one more paid day");
    }

    private static double CheckFinalDebit(Campaign c, Fleet fleet, FleetQuote quote)
    {
        var n = c.Nations[0];
        var built = fleet.HullProgress;
        var price = YardShift.Forecast(c, n, c.Fleets).Cost;
        Check(price > quote.DailyLimit() && price == (1d - built) * quote.Rate.UnitCost, "the rounding remainder costs money");
        double prepaid = n.YardPrepaid;
        float due = YardSettlement.Funds(price - prepaid);
        n.Treasury = MathF.BitDecrement(due);
        Shipbuilding.Tick(c);
        Check(n.Treasury == MathF.BitDecrement(due) && fleet.HullProgress == built && fleet.Hulls == 1, "no free credit");
        Check(n.YardPrepaid == prepaid, "no change consumed while paused");
        n.Treasury = due;
        return due + prepaid - price;
    }

    private static void LongContract()
    {
        const float slow = .0001f;
        const float almost = .9998996f;
        Check(YardCompletion.BillableWork(almost, slow) == slow, "no acceleration beyond the daily limit");
        Check(YardCompletion.Days(almost, slow) == 2, "slow mod retains its last payment");
        Check(YardCompletion.BillableWork(.99499f, .005f) == .005f, "a real shortfall remains");
        Check(YardCompletion.Days(.99499f, .005f) == 2, "no whole-hull shortcut");
        const float batch = 79.99999f;
        Check(YardCompletion.BillableWork(.0000031f, batch) == batch, "a large batch cannot round beyond the cap");
        Check(YardCompletion.Days(.5f, 0) < 0, "idle shipyard");
    }

    private static void OldHarbour()
    {
        var c = Coast(1622);
        var n = c.Nations[0];
        n.Treasury = .000804487f;
        n.Gdp = .044378225f;
        var order = Request(MobilisationMode.Standard);
        var quote = FleetQuote.For(c, n, order);
        Check(quote.Total < n.Treasury && quote.Total > quote.Advance, "small state can fund a five-ship programme");
        order.Apply(c);
        Check(c.Fleets.Count == 1 && n.Treasury > 0f, "small country can enter the water");
        var bill = StrategicStockpiles.HullMaterialBill(5, order.Mode, c);
        Check(!bill.ContainsKey("Electronics") && !bill.ContainsKey("Oil") && !bill.ContainsKey("Steel"), "age of sail materials");
        var lostPort = new CommissionNewFleetCommand { IssuerId = 0, ProvinceId = 4, Hulls = 5 };
        var before = n.Treasury;
        lostPort.Apply(c);
        Check(lostPort.Refusal.Length > 0 && c.Fleets.Count == 1 && n.Treasury == before, "a lost port is not silently replaced");
    }

    private static void CoastalCapacity()
    {
        var c = Coast(1619);
        var n = c.Nations[0];
        c.States[0].Buildings.Clear();
        Check(Shipbuilding.Slipways(c, n) == 1f, "a domestic coast provides one shared slip");
        c.Date = new GameDate(1884, 1, 1);
        Check(MathF.Abs(Shipbuilding.Slipways(c, n) - .675f) < .000001f, "specialist transition");
        c.Date = new GameDate(1914, 1, 1);
        Check(Shipbuilding.Slipways(c, n) == .35f, "modern coast can contract one quay");
        c.Date = new GameDate(1619, 1, 1);
        foreach (var port in FleetQuote.Harbours(c, n).ToArray())
            c.SetProvinceController(port, 101);
        Check(Shipbuilding.Slipways(c, n) == 0f, "occupied coast lends no civilian yards");
        var order = Request(MobilisationMode.RapidCallUp);
        order.Apply(c);
        Check(c.Fleets.Count == 0 && order.Refusal.Length > 0, "cannot charter under occupation");
    }

    private static void OrdinaryShore()
    {
        foreach (var year in new[] {1619, 1854, 1986, 2024})
        foreach (var mode in Enum.GetValues<MobilisationMode>())
        {
            var c = Coast(year);
            c.States[0].Buildings.Clear();
            var n = c.Nations[0];
            var order = Request(mode);
            var quote = FleetQuote.For(c, n, order);
            order.Apply(c);
            var fleet = c.Fleets.Single();
            Check(quote.Rate.Slipways == Shipbuilding.Slipways(c, n, mode), "no surprise after the advance");
            Check(quote.DailyLimit() == (float)YardShift.Forecast(c, n, c.Fleets).Cost, "first day rate matches the offer");
            Check(Shipbuilding.DaysToNextHull(c, fleet) > 0, "yard is working");
        }
    }

    private static void NoMoney()
    {
        var c = Coast(1854);
        var n = c.Nations[0];
        var order = Request(MobilisationMode.Standard);
        var quote = FleetQuote.For(c, n, order);
        n.Treasury = MathF.BitDecrement(quote.Advance);
        var before = n.Treasury;
        order.Apply(c);
        Check(n.Treasury == before && c.Fleets.Count == 0 && order.Refusal == quote.Refusal(n), "one cent short");
        n.Treasury = quote.Advance;
        order.Apply(c);
        var f = c.Fleets.Single();
        Shipbuilding.Tick(c);
        Check(f.HullProgress == 0 && n.Treasury == 0, "work pauses without credit");
        n.Treasury = quote.Total;
        Shipbuilding.Tick(c);
        Check(f.HullProgress > 0 && n.Treasury < quote.Total, "work resumes");
        var cancel = new OrderHullsCommand { IssuerId = n.Id, FleetId = f.Id, Count = -4 };
        cancel.Apply(c);
        Check(f.HullsOrdered == 0 && f.HullProgress == 0 && Shipbuilding.DailyCost(c, n) == 0f, "cancel unfinished work only");
    }

    private static void TwoQueues()
    {
        var c = Coast(1854);
        var n = c.Nations[0];
        Request(MobilisationMode.Standard).Apply(c);
        var first = c.Fleets.Single();
        var expected = Shipbuilding.DaysToNextHull(c, first);
        Request(MobilisationMode.TotalMobilisation).Apply(c);
        Check(Shipbuilding.DaysToNextHull(c, first) == expected, "new rush order does not accelerate the entire navy");
        var cost = Shipbuilding.DailyCost(c, n);
        var treasury = n.Treasury;
        Shipbuilding.Tick(c);
        Check(n.Treasury == treasury - cost && first.HullProgress > 0, "mixed queues share one yard");
    }

    private static void SmallSquadrons()
    {
        for (var size = 1; size < 4; size++)
            Check(Shipbuilding.SquadronOrder(17, size) == 1, $"single-ship squadron at {size}");
        Check(Shipbuilding.SquadronOrder(1, 4) == 2, "smallest two-ship order");
        Check(Shipbuilding.SquadronOrder(1, 40) == 2, "minimum conventional order");
        Check(Shipbuilding.SquadronOrder(9, 40) == 9, "ordinary growth");
        Check(Shipbuilding.SquadronOrder(99, 40) == 20, "maximum conventional order");
        Check(Shipbuilding.SquadronOrder(9999, int.MaxValue) == 2000, "queue limit");
    }

    private static void Prices()
    {
        var c = Coast(1619);
        var previous = 0f;
        for (int year = 1619; year <= 2025; year++)
        {
            c.Date = new GameDate(year, 1, 1);
            var rate = YardRate.Today(c, c.Nations[0], MobilisationMode.Standard);
            Check(rate.UnitCost >= previous && rate.UnitCost <= c.Defines.HullCost, "price curve");
            previous = rate.UnitCost;
        }
        Check(previous == c.Defines.HullCost, "modern baseline");
        c.Defines.HistoricalShipbuilding = false;
        c.Date = new GameDate(1619, 1, 1);
        Check(YardRate.Today(c, c.Nations[0], MobilisationMode.Standard).UnitCost == previous, "mod can keep its own fixed price");
    }
}
