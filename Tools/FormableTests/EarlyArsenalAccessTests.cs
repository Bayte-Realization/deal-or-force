// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;
using DealOrForce.Simulation.Kernels;

internal static class EarlyArsenalAccessTests
{
    private static readonly string[] Future = { "Tanks", "Drones", "CombatAircraft", "Missiles" };

    [TestSuite("--early-arsenal-access-only", IncludeInDefaultRun = false,
        Description = "Physical historical depots, dormant old stock, trade and battle in both update paths")]
    public static void Run()
    {
        var old = (NativeKernelsLoader.EnableStockpiles, NativeKernelsLoader.StockpilesAllSizes,
            StrategicStockpiles.CheckNativeStockpiles, StrategicStockpiles.CheckedStockpileRows);
        try
        {
            StrategicStockpiles.CheckedStockpileRows = 0;
            foreach (var year in new[] { "1619", "1854" })
                Check(Battle(year, false) == Battle(year, true), year + " identical final ledger");
            foreach (var year in new[] { "1986", "2024" }) Modern(Create(year));
            var checkedRows = StrategicStockpiles.CheckedStockpileRows;
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                Check(checkedRows > 0, "native rows required");
            Console.WriteLine("PASS early arsenal access, native rows checked " + checkedRows);
        }
        finally
        {
            (NativeKernelsLoader.EnableStockpiles, NativeKernelsLoader.StockpilesAllSizes,
                StrategicStockpiles.CheckNativeStockpiles, StrategicStockpiles.CheckedStockpileRows) = old;
            ScenarioHistory.UseBase();
        }
    }

    private static Campaign Create(string year) =>
        ScenarioLibrary.Create(ScenarioLibrary.Find(year) ?? throw new Exception(year), 42);

    private static string Battle(string year, bool native)
    {
        NativeKernelsLoader.EnableStockpiles = NativeKernelsLoader.StockpilesAllSizes = native;
        StrategicStockpiles.CheckNativeStockpiles = native;
        var c = Create(year);
        var pair = c.ActiveNations.Where(n => n.Population > 0 && n.Movement is null).Take(2).ToArray();
        var n = pair[0];
        c.Defines.StrategicStockpilesEnabled = true;
        c.Defines.EquipmentReplenishmentEnabled = false;
        c.Armies.Clear();
        c.Armies.Add(new Army { Id = 1, NationId = n.Id, Divisions = 2, Personnel = 5000, BattleId = 4 });
        Fresh(c, n);
        Dormant(c, n, pair[1]);
        StrategicStockpiles.TickDay(c);
        StrategicStockpiles.TickDay(c);
        Check(n.DailyStockpileBurn["Artillery"] > 0f, "a live supply line remains");
        foreach (var id in Future)
        {
            Check(n.Stockpiles[id] == 3.25f, id + " preserved across daily updates");
            Check(!n.StockpileCoverage.ContainsKey(id), id + " inactive shortage cleared");
            Check(!n.DailyStockpileBurn.ContainsKey(id) && !n.DailyStockpileGain.ContainsKey(id), id + " no flow");
        }
        var result = CampaignFingerprint.Of(c).ToString("X16");
        Transitions(c, n);
        return result;
    }

    private static void Fresh(Campaign c, Nation n)
    {
        n.Stockpiles.Clear();
        n.StockpilesSeeded = false;
        Check(StrategicStockpiles.Peek(c, n, "drones") == 0f && !n.StockpilesSeeded, "non-mutating alias");
        StrategicStockpiles.EnsureSeeded(c, n);
        foreach (var id in Future)
            Check(n.Stockpiles[id] == 0f && !StrategicStockpiles.DepotAvailable(c, id), "no opening " + id);
        Check(n.Stockpiles["Artillery"] > 0f && StrategicStockpiles.DepotAvailable(c, "Artillery"), "guns open");
    }

    private static void Dormant(Campaign c, Nation n, Nation recipient)
    {
        foreach (var id in Future)
        {
            n.Stockpiles[id] = 3.25f;
            n.StockpileCoverage[id] = 0f;
            Check(StrategicStockpiles.Get(c, n, id) == 0f, id + " inaccessible");
        }
        Check(StrategicStockpiles.ArsenalFactor(c, n) == 1f, "a stale shortage cannot penalise combat");
        var bill = new Dictionary<string, float> { ["Drones"] = 1f };
        Check(StrategicStockpiles.SurchargeForMissingStockpile(c, n, bill, out var missing) == 0f &&
            missing.Count == 0, "no emergency import for dormant stock");
        StrategicStockpiles.ConsumeBill(c, n, bill);
        foreach (var id in new[] { "Ammunition", "Arms", "Artillery" }) n.Stockpiles[id] = 0f;
        n.StockpileCoverage.Clear();
        Check(StrategicStockpiles.Ship(c, n, recipient, 1f, 7) == 0f, "no early drone delivery");
        Check(StrategicStockpiles.Capacity(c, recipient, "Drones") == 0f, "no early shipment space");
        n.StockpileCoverage["Drones"] = 0f;
    }

    private static void Transitions(Campaign c, Nation n)
    {
        foreach (var (stage, id) in new[] { (5, "Tanks"), (5, "CombatAircraft"), (6, "Missiles"), (7, "Drones") })
        {
            foreach (var day in new[] { 0, 7, 364, 1092 })
            {
                c.RestoreRuntimeState(c.Date, day, true, c.Random.State, n.Id, null, 0, 1, 0, true,
                    null, null, null, null);
                c.HistoricalEra = LateModernEra.Restore(c, new EraClock(stage, 0, day, 0, 0));
                var expected = day > 0;
                Check(StrategicStockpiles.DepotAvailable(c, id) == expected, id + " era step " + day);
                Check(StrategicStockpiles.Peek(c, n, id) == (expected ? 3.25f : 0f), id + " dormant balance");
                StrategicStockpiles.EnsureSeeded(c, n);
                Check(n.Stockpiles[id] == 3.25f, id + " repeated opening leaves the saved balance alone");
            }
        }
    }

    private static void Modern(Campaign c)
    {
        var n = new Nation { Id = -1, Population = 1000000, Gdp = 1f };
        StrategicStockpiles.EnsureSeeded(c, n);
        foreach (var id in Future)
            Check(StrategicStockpiles.DepotAvailable(c, id) && StrategicStockpiles.Peek(c, n, id) > 0f,
                c.ScenarioId + " retains " + id);
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("Arsenal " + label);
    }
}
