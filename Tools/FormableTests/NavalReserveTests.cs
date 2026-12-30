// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;
using Mode = DealOrForce.Simulation.MobilisationMode;

internal static class NavalReserveTests
{
    [TestSuite("--naval-reserve-only", IncludeInDefaultRun = false,
        Description = "A port can order ships when all immediately available hulls have been chartered.")]
    public static void Run()
    {
        EmptyPool();
        PendingLaunch();
        Groups();
        Cycle();
        Persistence();
    }

    private static Campaign Coast()
    {
        var c = ExclaveSupplyTests.Rack();
        c.ConfigureSinglePlayer(0);
        c.Date = new GameDate(1619, 1, 1);
        c.Defines.AiNavalAmbition = 0;
        c.Defines.HullBuildDays = 14;
        c.Nations[0].Treasury = 40;
        return c;
    }

    private static CommissionNewFleetCommand Request(int hulls = 1, int port = 1, Mode mode = Mode.Standard) =>
        new() { IssuerId = 0, ProvinceId = port, Hulls = hulls, Mode = mode };

    private static Fleet Charter(Campaign c, CommissionNewFleetCommand order)
    {
        var n = c.Nations[0];
        var quote = FleetQuote.For(c, n, order);
        var cash = n.Treasury;
        var debit = quote.CashNow;
        var funds = cash + n.YardPrepaid;
        order.Apply(c);
        Require(order.Refusal == "" && n.Treasury == cash - debit, "first payment");
        Require(n.Treasury + n.YardPrepaid == funds - quote.Advance, "charter price after change");
        var f = c.Fleets[^1];
        Require(f.Hulls == quote.Ready && f.HullsOrdered == quote.Ordered, "terms honoured");
        return f;
    }

    private static void EmptyPool()
    {
        var c = Coast();
        var n = c.Nations[0];
        var f = Charter(c, Request(30, 1, Mode.TotalMobilisation));
        Require(f.Hulls == 2 && f.HullsOrdered == 28, "emergency and standard draw from one pool");
        Cancel(c, f);
        var spent = n.CharteredHulls;
        var order = Request(2, 5);
        var quote = FleetQuote.For(c, n, order);
        Require(quote.Ready == 0 && quote.Advance == 0 && quote.Remaining > 0, "paid later, even in a new port");
        var pending = Charter(c, order);
        Request().Apply(c);
        Require(c.Fleets.Count == 2, "one squadron may await its first ship");
        Cancel(c, pending);
        Require(c.Fleets.Single() == f && n.CharteredHulls == spent, "no empty record or restored charters");
    }

    private static void Cancel(Campaign c, Fleet fleet)
    {
        var cmd = new OrderHullsCommand { IssuerId = 0, FleetId = fleet.Id, Count = -fleet.HullsOrdered };
        var cash = c.Nations[0].Treasury;
        cmd.Apply(c);
        Require(cmd.Refusal == "" && c.Nations[0].Treasury == cash, "cancel without refund");
    }

    private static void PendingLaunch()
    {
        var c = Coast();
        var n = c.Nations[0];
        Charter(c, Request());
        Charter(c, Request());
        var f = Charter(c, Request());
        Require(f is { Hulls: 0, HullsOrdered: 1, BerthProvinceId: -1 }, "queued, not at sea");
        Require(FleetRebuilding.Retain(c, f), "survives cleanup");
        var ports = FleetQuote.Harbours(c, n).ToArray();
        foreach (var p in ports) c.SetProvinceController(p, 101);
        Shipbuilding.Tick(c);
        Require(f.HullProgress == 0 && Shipbuilding.DailyCost(c, n) == 0, "cannot launch from occupied territory");
        c.SetProvinceController(5, 100);
        Complete(c, f);
        Require(f is { Hulls: 1, HullsOrdered: 0, BerthProvinceId: 5 }, "launch in a controlled port");
    }

    private static void Complete(Campaign c, Fleet f)
    {
        var n = c.Nations[0];
        for (int day = 0; day < 40 && f.Hulls == 0; day++)
        {
            var daily = Shipbuilding.DailyCost(c, n);
            var cash = n.Treasury;
            Shipbuilding.Tick(c);
            Require(daily > 0 && n.Treasury == cash - daily, "pay for the first hull like any other");
        }
    }

    private static void Groups()
    {
        var c = Coast();
        var n = c.Nations[0];
        var a = Charter(c, Request());
        var b = Charter(c, Request());
        var spent = n.CharteredHulls;
        Require(FleetGroups.Merge(c, a, new[] { b, b }) == 1 && a.Hulls == 2, "merge counts once");
        var detached = FleetGroups.Split(c, a);
        Require(detached?.Hulls == 1 && a.Hulls == 1, "split preserves ships");
        Demobilisation.Decommission(c, n, detached);
        Require(n.CharteredHulls == spent && FleetQuote.For(c, n, Request()).Ready == 0, "scrapping cannot refill");
    }

    private static void Cycle()
    {
        var c = Coast();
        var n = c.Nations[0];
        c.Defines.SlipwaysPerEstablishedHull = 2;
        Charter(c, Request());
        Charter(c, Request());
        var empty = FleetQuote.For(c, n, Request());
        Require(empty.Ready == 0 && empty.ReserveWaitDays > 0, "hired ships cannot supply themselves");
        SetDay(c, empty.ReserveWaitDays - 1);
        Require(empty.SameTerms(FleetQuote.For(c, n, Request())), "countdown alone cannot invalidate an offer");
        SetDay(c, empty.ReserveWaitDays);
        var one = FleetQuote.For(c, n, Request());
        Require(!empty.SameTerms(one) && one.ReadyInReserve == 1, "one replenishment, new offer");
        Charter(c, Request());
        Require(FleetQuote.For(c, n, Request()).Ready == 0, "no duplicate replenishment");
    }

    private static void Persistence()
    {
        var c = Coast();
        var n = c.Nations[0];
        var options = new JsonSerializerOptions { IncludeFields = true };
        var old = JsonSerializer.Deserialize<Nation>("{}", options);
        Require(old.CharteredHulls == default, "legacy world");
        Require(!JsonSerializer.Serialize(old, options).Contains(nameof(Nation.CharteredHulls)), "omit empty entries");
        Charter(c, Request());
        var copy = JsonSerializer.Deserialize<Nation>(JsonSerializer.Serialize(n, options), options);
        Require(copy.CharteredHulls == n.CharteredHulls, "restore timing and availability");
        var stamp = CampaignFingerprint.Of(c);
        n.CharteredHulls = default;
        Require(stamp != CampaignFingerprint.Of(c), "charters affect synchronisation");
    }

    private static void SetDay(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(c, day * 24L);

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new Exception("Ship reserve: " + detail);
    }
}
