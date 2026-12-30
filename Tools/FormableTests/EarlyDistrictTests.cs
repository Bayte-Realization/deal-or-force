// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static class EarlyDistrictTests
{
    private static readonly string[] Shared =
    {
        "Fish", "Grain", "Oilseeds", "Sugar", "CashCrops", "Copper",
        "ZincLead", "Tin", "Gold", "Diamonds", "Sulfur"
    };

    private static readonly string[] Industrial =
    {
        "Manganese", "Nickel", "Chromium", "Phosphates", "Rubber", "Potash"
    };

    [TestSuite("--early-districts-only", IncludeInDefaultRun = false,
        Description = "Regional food and ore supply, real suppliers and timing of industrial demand")]
    public static void Run()
    {
        try
        {
            foreach (var year in new[] { "1619", "1854", "1986", "2024" })
            {
                var world = ScenarioLibrary.Create(ScenarioLibrary.Find(year) ?? throw new Exception(year), 42);
                if (year is "1619" or "1854")
                {
                    Check(ScenarioWorldCheck.AttachMap(world, out var error), "map " + error);
                    Opening(world, year == "1854");
                }
                else Later(world);
            }
        }
        finally { ScenarioHistory.UseBase(); }
        Console.WriteLine("PASS early resource districts");
    }

    internal static void Opening(Campaign world, bool industrial)
    {
        MergedFields(world);
        MarketSystem.Prime(world);
        foreach (var id in Shared) Supplied(world, id);
        foreach (var id in Industrial)
            if (industrial) Supplied(world, id);
            else Closed(world, id);
        Closed(world, "PlatinumMetals");
        var fish = Good("Fish");
        foreach (var region in world.States.Where(r => r.ResourceDeposits.GetValueOrDefault(fish) > 0))
            Check(Waterfront.OfRegion(world, region) == WaterAccess.Sea, "inland fish " + region.Id);
        var recorded = world.States.Sum(r => (double)r.ResourceDeposits.GetValueOrDefault(fish));
        HistoricalResourceGround.Seed(world, HistoryDataLoader.StatedRegions(world));
        Check(world.States.Sum(r => (double)r.ResourceDeposits.GetValueOrDefault(fish)) == recorded, "repeat");
    }

    private static void MergedFields(Campaign world)
    {
        var district = world.States.First(r => r.Id == "cn_sd");
        var before = district.ResourceDeposits;
        foreach (var id in new[] { "Cotton", "Grain", "Fish", "Oilseeds", "Food" })
            Check(before.GetValueOrDefault(Good(id)) > 0, id + " overwritten in Shandong");
    }

    private static void Supplied(Campaign world, string id)
    {
        var good = Good(id);
        Check(world.States.Any(r => r.ResourceDeposits.GetValueOrDefault(good) > 0), id + " missing district");
        Check(world.Nations.Any(n => n.Market.TryGetValue(good, out var q) && q.Production > 0f), id + " no output");
        Check(world.TradeRoutes.Any(r => r.Commodity == good && r.Volume > 0f && r.BuyerId != r.SellerId),
            id + " no bilateral sale");
    }

    private static void Closed(Campaign world, string id)
    {
        var good = Good(id);
        Check(!HistoricalMarkets.Traded(world.HistoricalEra, good), id + " premature trading");
        Check(world.Nations.All(n => !n.Market.TryGetValue(good, out var q) || q.Demand == 0f), id + " demand");
    }

    internal static void Later(Campaign world)
    {
        foreach (var id in new[] { "Potash", "PlatinumMetals" })
            Check(HistoricalMarkets.Traded(world.HistoricalEra, Good(id)), world.ScenarioId + " " + id);
        var names = ScenarioHistory.Files("deposits").Select(path => System.IO.Path.GetFileName(path));
        Check(!names.Any(name => name is "11_harvests.json" or "12_ores.json" or "13_industry.json"), "later profile");
    }

    private static Commodity Good(string id) =>
        CommodityCatalog.TryParse(id, out var good) ? good : throw new Exception(id);

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("District " + label);
    }
}
