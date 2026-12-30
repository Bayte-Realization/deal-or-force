// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;
using Mode = DealOrForce.Simulation.MobilisationMode;

internal static class HullOrderModeTests
{
    [TestSuite("--naval-order-mode-only", IncludeInDefaultRun = false,
        Description = "An extra hull cannot reprice or accelerate a different order.")]
    public static void Run()
    {
        Delegated();
        foreach (var original in Enum.GetValues<Mode>())
        foreach (var next in Enum.GetValues<Mode>())
            if (next != original) TrySwitch(original, next);
    }

    private static void Delegated()
    {
        var c = ExclaveSupplyTests.Rack();
        c.ConfigureSinglePlayer(0);
        c.Nations[0].Delegated.Add(Delegation.Navy);
        c.Defines.AiNavalReviewDays = 1;
        c.Defines.AiNavalAmbition = 0;
        var cmd = new CommissionNewFleetCommand { IssuerId = 0, Hulls = 5, Mode = Mode.TotalMobilisation };
        cmd.Apply(c);
        var fleet = c.Fleets.Single();
        fleet.Establishment = 50;
        int ordered = fleet.HullsOrdered;
        Shipbuilding.Tick(c);
        Require(fleet.HullsOrdered == ordered && fleet.HullProgress > 0, "AI cannot extend a paid rush for free");
        Require(Submit(c, fleet, -ordered, Mode.Standard), "cancel before returning to routine procurement");
        Shipbuilding.Tick(c);
        Require(fleet.HullsOrdered > 0 && fleet.HullOrderMode == Mode.Standard, "routine automatic replacement");
    }

    private static void TrySwitch(Mode original, Mode next)
    {
        var c = ExclaveSupplyTests.Rack();
        c.ConfigureSinglePlayer(0);
        var n = c.Nations[0];
        n.Treasury = 100;
        foreach (var good in StrategicStockpiles.HullMaterialBill(1, next, c).Keys) n.Stockpiles[good] = 100;
        var order = new CommissionNewFleetCommand { IssuerId = 0, ProvinceId = -1, Hulls = 5, Mode = original };
        order.Apply(c);
        var fleet = c.Fleets.Single();
        Require(fleet.HullsOrdered > 0 && fleet.HullOrderMode == original, "initial queue");
        CheckRefusal(c, n, fleet, next);
        Require(Submit(c, fleet, 1, original), "extension in the original mode");
        Require(Submit(c, fleet, -fleet.HullsOrdered, next), "cancellation in any mode");
        Require(fleet.HullsOrdered == 0 && fleet.HullOrderMode == Mode.Standard, "reset after cancellation");
        Require(Submit(c, fleet, 1, next), "new contract after full cancellation");
        Require(fleet.HullsOrdered == 1 && fleet.HullOrderMode == next, "new queue uses the requested mode");
    }

    private static void CheckRefusal(Campaign c, Nation n, Fleet f, Mode next)
    {
        var before = (n.Treasury, n.Stability, f.HullsOrdered, f.HullOrderMode, f.HullProgress);
        var stocks = n.Stockpiles.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray();
        var eta = Shipbuilding.DaysToNextHull(c, f);
        var daily = Shipbuilding.DailyCost(c, n);
        Require(!Submit(c, f, 1, next), "different mode rejected");
        Require(before == (n.Treasury, n.Stability, f.HullsOrdered, f.HullOrderMode, f.HullProgress), "terms intact");
        Require(n.Stockpiles.OrderBy(p => p.Key, StringComparer.Ordinal).SequenceEqual(stocks), "stock intact");
        Require(eta == Shipbuilding.DaysToNextHull(c, f) && daily == Shipbuilding.DailyCost(c, n), "schedule intact");
    }

    private static bool Submit(Campaign c, Fleet f, int count, Mode mode)
    {
        var command = new OrderHullsCommand { IssuerId = f.NationId, FleetId = f.Id, Count = count, Mode = mode };
        command.Apply(c);
        return command.Refusal.Length == 0;
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new Exception("Shipbuilding mode: " + detail);
    }
}
