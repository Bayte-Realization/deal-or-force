// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Mode = DealOrForce.Simulation.MobilisationMode;

internal static class NavalReplenishmentTests
{
    [TestSuite("--naval-replenishment-only", IncludeInDefaultRun = false,
        Description = "Manual, delegated and computer-controlled navies pay for the same additional hulls.")]
    public static void Run()
    {
        foreach (var control in Enum.GetValues<Control>())
        {
            foreach (int year in new[] { 1619, 1854, 1986, 2024 })
                Compare(new Order(year, 5, 10), control);
            Compare(new Order(2024, 1, 6), control);
            Compare(new Order(2024, 5, 10), control, scarce: true);
            Compare(new Order(2024, 2000, 3000), control);
            Blocked(control, NoSlips);
            Blocked(control, DisabledCommand);
            Blocked(control, c => { }, Mode.RapidCallUp);
            Blocked(control, c => { }, Mode.TotalMobilisation);
        }
        CancelExcess();
    }

    private enum Control { Computer, Delegated }

    private readonly record struct Order(int Year, int Size, int Target)
    {
        public int Extra => Math.Min(Target - Size, Shipbuilding.OrderLimit - Size + 1);
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException("Naval replenishment: " + message);
    }

    private static Campaign Coast(Order plan, Mode mode = Mode.Standard)
    {
        var c = ExclaveSupplyTests.Rack();
        c.ConfigureSinglePlayer(0);
        c.Date = new GameDate(plan.Year, 1, 1);
        c.Defines.AiNavalReviewDays = 1;
        c.Defines.AiNavalAmbition = 0;
        var n = c.Nations[0];
        n.Treasury = 100;
        n.Stability = .8f;
        n.MilitarySpending = c.Defines.BaselineMilitarySpending;
        foreach (var key in StrategicStockpiles.HullMaterialBill(1, mode, c).Keys) n.Stockpiles[key] = 10000;
        new CommissionNewFleetCommand { IssuerId = n.Id, ProvinceId = 1, Hulls = plan.Size, Mode = mode }.Apply(c);
        var f = c.Fleets.Single();
        f.Establishment = plan.Target;
        Check(Shipbuilding.TargetHulls(c, n, f) == plan.Target, "controlled target");
        Shipbuilding.Tick(c);
        Check(f.Hulls + f.HullsOrdered == plan.Size, "manual navy waits for an order");
        return c;
    }

    private static void HandOver(Campaign c, Control control)
    {
        if (control == Control.Delegated) c.Nations[0].Delegated.Add(Delegation.Navy);
        else c.ConfigureSinglePlayer(1);
        Check(Delegation.ComputerRuns(c.Nations[0], Delegation.Navy), "automatic review is enabled");
    }

    private static KeyValuePair<string, float>[] Stocks(Campaign c) =>
        c.Nations[0].Stockpiles.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray();

    private static void Compare(Order plan, Control control, bool scarce = false)
    {
        var auto = Coast(plan);
        var manual = Coast(plan);
        HandOver(auto, control);
        if (scarce) auto.Nations[0].Stockpiles["Steel"] = manual.Nations[0].Stockpiles["Steel"] = 1;
        var initial = Stocks(manual);
        Check(initial.SequenceEqual(Stocks(auto)), "identical opening stocks");
        var progress = manual.Fleets.Single().HullProgress;
        Extend(manual, plan.Extra, Mode.Standard);
        Shipbuilding.Tick(manual);
        Shipbuilding.Tick(auto);
        Check(!initial.SequenceEqual(Stocks(manual)), "the manual order takes materials");
        Check(Stocks(manual).SequenceEqual(Stocks(auto)), "same materials for the extra hulls");
        EqualOrders(manual, auto, plan, progress);
        if (scarce) Check(auto.Nations[0].Stockpiles["Steel"] == 0, "use the available part of the bill");
        var paid = Stocks(auto);
        Shipbuilding.Tick(auto);
        Check(paid.SequenceEqual(Stocks(auto)), "no duplicate payment on the next review");
    }

    private static void EqualOrders(Campaign manual, Campaign auto, Order plan, float progress)
    {
        var left = manual.Fleets.Single();
        var right = auto.Fleets.Single();
        Check(right.HullsOrdered == plan.Size - 1 + plan.Extra, "only extra hulls that fit");
        Check(right.HullProgress > progress, "keep work already paid for");
        Check((left.HullOrderMode, left.HullProgress, left.HullsOrdered) ==
              (right.HullOrderMode, right.HullProgress, right.HullsOrdered), "same terms and progress");
        var a = manual.Nations[0];
        var b = auto.Nations[0];
        Check((a.Treasury, a.YardPrepaid, a.Stability, a.CharteredHulls) ==
              (b.Treasury, b.YardPrepaid, b.Stability, b.CharteredHulls), "same price and charter reserve");
        Check(a.LedgerWeek.SequenceEqual(b.LedgerWeek), "same cash ledger");
    }

    private static void Extend(Campaign c, int extra, Mode mode)
    {
        var f = c.Fleets.Single();
        int before = f.HullsOrdered;
        var cmd = new OrderHullsCommand { IssuerId = f.NationId, FleetId = f.Id, Count = extra, Mode = mode };
        cmd.Apply(c);
        Check(cmd.Refusal == "" && f.HullsOrdered == before + extra, "same-mode manual extension");
    }

    private static void NoSlips(Campaign c)
    {
        c.Defines.SlipwaysPerEstablishedHull = 0;
        c.Defines.ContractSlipways = 0;
        c.Caches.ShipbuildingSlipways.Day = -1;
        Check(Shipbuilding.Slipways(c, c.Nations[0]) == 0, "no working slips");
    }

    private static void DisabledCommand(Campaign c)
    {
        c.Defines.FeatureCommands[nameof(OrderHullsCommand)] = "extensions_disabled";
        c.SetFeature("extensions_disabled", false);
    }

    private static void Blocked(Control control, Action<Campaign> setup, Mode mode = Mode.Standard)
    {
        var c = Coast(new Order(2024, 5, 10), mode);
        HandOver(c, control);
        setup(c);
        var n = c.Nations[0];
        n.Treasury = 0;
        var f = c.Fleets.Single();
        var before = (f.HullsOrdered, f.HullOrderMode, f.HullProgress, n.YardPrepaid, n.Stability);
        var initial = Stocks(c);
        Shipbuilding.Tick(c);
        Check(before == (f.HullsOrdered, f.HullOrderMode, f.HullProgress, n.YardPrepaid, n.Stability), "protected queue");
        Check(initial.SequenceEqual(Stocks(c)), "no debit for a blocked order");
        if (mode == Mode.Standard) return;
        c.ConfigureSinglePlayer(n.Id);
        n.Delegated.Remove(Delegation.Navy);
        float expected = n.Stability - NavalMobilisation.Cost(mode, 1);
        Extend(c, 1, mode);
        Check(n.Stability == expected && !initial.SequenceEqual(Stocks(c)), "a manual rush extension pays its own bill");
    }

    private static void CancelExcess()
    {
        var c = Coast(new Order(2024, 5, 2));
        HandOver(c, Control.Delegated);
        c.Nations[0].Treasury = 0;
        var paid = Stocks(c);
        Shipbuilding.Tick(c);
        Check(c.Fleets.Single().HullsOrdered == 1 && paid.SequenceEqual(Stocks(c)), "trimming consumes no materials");
    }
}
