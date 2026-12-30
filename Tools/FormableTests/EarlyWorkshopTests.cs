// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static class EarlyWorkshopTests
{
    [TestSuite("--early-workshops-only", IncludeInDefaultRun = false,
        Description = "Historical workshop sites, ordinary production and trade after final partition")]
    public static void Run()
    {
        try
        {
            foreach (var year in new[] { "1619", "1854" })
            {
                var world = ScenarioLibrary.Create(ScenarioLibrary.Find(year) ?? throw new Exception(year), 42);
                Check(ScenarioWorldCheck.AttachMap(world, out _), year + " map");
                Overrides();
                Opening(world);
            }
        }
        finally { ScenarioHistory.UseBase(); }
        Console.WriteLine("PASS historical workshops");
    }

    internal static void Overrides()
    {
        var region = new ScenarioState { Id = "x_21", MapIndex = 21, ParentMapIndex = 2, Population = 100 };
        var written = new Dictionary<int, HistoryDataLoader.RegionFigures>();
        var levels = region.Buildings;
        var kind = BuildingKind.ArmsIndustry;
        levels[BuildingKind.Agriculture] = 3;
        written[2] = new HistoryDataLoader.RegionFigures { Buildings = new() };
        HistoricalWorkshops.Install(region, 1, written);
        Check(!levels.ContainsKey(kind), "explicit parent inventory wins");
        written.Clear();
        written[21] = new HistoryDataLoader.RegionFigures { Buildings = new() };
        HistoricalWorkshops.Install(region, 1, written);
        Check(!levels.ContainsKey(kind), "explicit child inventory wins");
        written.Clear();
        HistoricalWorkshops.Install(region, 0, written);
        Check(!levels.ContainsKey(kind), "disabled site stays absent");
        HistoricalWorkshops.Install(region, 1, written);
        HistoricalWorkshops.Install(region, 2, written);
        Check(levels[kind] == 1 && levels[BuildingKind.Agriculture] == 3, "no duplication or erased farming");
    }

    internal static void Opening(Campaign world)
    {
        var kind = BuildingKind.ArmsIndustry;
        var hosts = world.States.Where(s => s.Buildings.GetValueOrDefault(kind) > 0).ToArray();
        Check(hosts.Length >= 2 && hosts.All(s => s.Population > 0 && !s.Unclaimed), "inhabited centres");
        var total = hosts.Sum(s => s.Buildings[kind]);
        HistoricalWorkshops.Seed(world, world.ProvinceMap, HistoryDataLoader.StatedRegions(world));
        Check(world.States.Sum(s => s.Buildings.GetValueOrDefault(kind)) == total, "repeat cannot multiply sites");
        MarketSystem.Prime(world);
        foreach (var id in new[] { "Ammunition", "Artillery" })
        {
            Check(CommodityCatalog.TryParse(id, out var item), id + " registered");
            Check(world.TradeRoutes.Any(r => r.Commodity == item && r.Volume > 0 && r.BuyerId != r.SellerId),
                id + " reaches an actual foreign buyer");
        }
        ClosedLines(world);
        foreach (var site in hosts) site.Buildings.Remove(kind);
        MarketSystem.Prime(world);
        Check(world.States.All(s => s.Buildings.GetValueOrDefault(kind) == 0), "the market cannot rebuild a site");
    }

    private static void ClosedLines(Campaign world)
    {
        foreach (var id in new[] { "Tanks", "Missiles", "CombatAircraft", "Drones" })
        {
            Check(CommodityCatalog.TryParse(id, out var item), id);
            Check(world.Nations.All(n => !n.Market.TryGetValue(item, out var q) || q.Production == 0f),
                id + " remains closed");
        }
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("Workshops " + label);
    }
}
