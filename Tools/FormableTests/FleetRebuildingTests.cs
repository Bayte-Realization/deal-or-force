// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class FleetRebuildingTests
{
    [TestSuite("--fleet-rebuilding-only", IncludeInDefaultRun = false,
        Description = "A sunk squadron retains only its paid or delegated replacement programme.")]
    public static void Run()
    {
        PaidWork();
        NoOrder();
        Automatic(false);
        Automatic(true);
        Cancel();
        Retire();
    }

    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("Rebuilding: " + detail);
        Console.WriteLine("PASS rebuilding: " + detail);
    }

    private static Campaign Coast(int count = 5)
    {
        var c = ExclaveSupplyTests.Rack();
        c.ConfigureSinglePlayer(0);
        c.Date = new GameDate(2024, 1, 1);
        c.Defines.AiNavalAmbition = 0;
        c.Defines.AiNavalReviewDays = 1;
        var n = c.Nations[0];
        foreach (var key in StrategicStockpiles.HullMaterialBill(1, MobilisationMode.Standard, c).Keys)
            n.Stockpiles[key] = 10000;
        new CommissionNewFleetCommand { IssuerId = n.Id, ProvinceId = 1, Hulls = count,
            Mode = MobilisationMode.Standard }.Apply(c);
        return c;
    }

    // Equivalent to the loss recorded by Withdraw with a total-loss rule or an older save.
    private static Fleet Lost(Campaign c)
    {
        var f = c.Fleets.Single();
        f.HullsLost += f.Hulls;
        f.Hulls = 0;
        f.Strength = 0;
        f.HasOrder = f.Routed = true;
        f.Mission = FleetMission.Invasion;
        f.Waypoints.AddRange(new[] { 1f, 2f });
        f.TargetProvinceId = 4;
        return f;
    }

    private static void PaidWork()
    {
        var c = Coast();
        var n = c.Nations[0];
        Shipbuilding.Tick(c);
        var f = Lost(c);
        var progress = f.HullProgress;
        var steel = n.Stockpiles["Steel"];
        f.Carried.Add(c.Armies.Single().Id);
        NavalOperations.Tick(c);
        Check(c.Fleets.Contains(f) && f.HullsOrdered == 4 && progress > 0, "paid work survives the last loss");
        Check((f.Hulls, f.Carried.Count, c.Armies.Count, f.Waypoints.Count) == (0, 0, 0, 0),
            "no ship, cargo, carried soldiers or route survives");
        Check(!f.HasOrder && !f.InPort && f.TargetProvinceId < 0, "no phantom fleet in action");
        var cash = n.Treasury;
        n.Treasury = 0;
        Shipbuilding.Tick(c);
        Check(f.HullProgress == progress && n.Treasury == 0, "empty treasury preserves the fraction");
        n.Treasury = cash;
        Occupied(c, f);
        c.SetProvinceController(5, 100);
        Launch(c, f);
        Check(n.Stockpiles["Steel"] == steel, "no second depot charge for an existing order");
    }

    private static void Occupied(Campaign c, Fleet f)
    {
        var n = c.Nations[0];
        foreach (int port in new[] { 1, 2, 5 }) c.SetProvinceController(port, 101);
        c.SetProvinceController(4, 100);
        var before = (n.Treasury, n.Stability, n.Stockpiles["Steel"], f.HullProgress, f.HullsOrdered);
        var order = new OrderHullsCommand { IssuerId = 0, FleetId = f.Id, Count = 2,
            Mode = MobilisationMode.RapidCallUp };
        order.Apply(c);
        Shipbuilding.Tick(c);
        Check(order.Refusal.Length > 0 && Shipbuilding.DaysToNextHull(c, f) < 0, "foreign or occupied ports do not qualify");
        Check(Shipbuilding.DailyCost(c, n) == 0 && before ==
            (n.Treasury, n.Stability, n.Stockpiles["Steel"], f.HullProgress, f.HullsOrdered),
            "no money, stock, progress or stability lost without a berth");
    }

    private static void Launch(Campaign c, Fleet f)
    {
        var n = c.Nations[0];
        var estimate = Shipbuilding.DaysToNextHull(c, f);
        int days = 0;
        while (days < 2000 && f.Hulls == 0)
        {
            float cost = Shipbuilding.DailyCost(c, n);
            float before = n.Treasury;
            Shipbuilding.Tick(c);
            if (cost <= 0 || n.Treasury != before - cost) throw new InvalidOperationException("Daily bill mismatch");
            days++;
        }
        Check(estimate > 0 && Math.Abs(days - estimate) <= 1, "forecast matches the first launch");
        Check((f.Hulls, f.HullsOrdered, f.HomeProvinceId, f.BerthProvinceId) == (1, 3, 5, 5),
            "the first paid hull launches at the remaining home port");
        Check(f.InPort && SeaLanes.TryHarbourPoint(c.ProvinceMap, 5, out var lat, out var lon)
            && (f.Latitude, f.Longitude) == (lat, lon), "the new ship is at the berth, never at the wreck");
    }

    private static void NoOrder()
    {
        var c = Coast(1);
        Lost(c);
        NavalOperations.Tick(c);
        Check(c.Fleets.Count == 0, "no automatic replacement for a manual navy");
    }

    private static void Automatic(bool delegated)
    {
        var c = Coast(1);
        var n = c.Nations[0];
        if (delegated) n.Delegated.Add(Delegation.Navy);
        else c.ConfigureSinglePlayer(1);
        var f = Lost(c);
        f.Establishment = 4000;
        NavalOperations.Tick(c);
        float steel = n.Stockpiles["Steel"];
        float charge = StrategicStockpiles.HullMaterialBill(2000, MobilisationMode.Standard, c)["Steel"];
        Shipbuilding.Tick(c);
        Check(f.Hulls == 0 && f.HullProgress > 0 && f.HullsOrdered == 2000, "delegated orders use the ordinary ceiling");
        Check(MathF.Abs(steel - n.Stockpiles["Steel"] - charge) < .002f, "a new order pays the ordinary material bill");
        float remaining = n.Stockpiles["Steel"];
        Shipbuilding.Tick(c);
        Check(n.Stockpiles["Steel"] == remaining, "the next review cannot charge twice");
    }

    private static void Cancel()
    {
        var c = Coast();
        var f = Lost(c);
        var n = c.Nations[0];
        var before = (n.Treasury, n.Stockpiles["Steel"]);
        new OrderHullsCommand { IssuerId = n.Id, FleetId = f.Id, Count = -4 }.Apply(c);
        NavalOperations.Tick(c);
        Check(!c.Fleets.Contains(f) && before == (n.Treasury, n.Stockpiles["Steel"]), "cancellation gives no refund");
    }

    private static void Retire()
    {
        var c = Coast();
        var f = Lost(c);
        var scrap = new DecommissionFleetCommand { IssuerId = 0, FleetId = f.Id };
        scrap.Apply(c);
        Check(scrap.Refund == 0 && c.Fleets.Count == 0, "scrapping an empty order refunds no hulls");
        c = Coast();
        Lost(c);
        c.Fallen.Add(0);
        NavalOperations.Tick(c);
        Check(c.Fleets.Count == 0, "no yard record for an eliminated owner");
    }
}
