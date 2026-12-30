// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static class EarlyFibreTests
{
    [TestSuite("--early-fibre-only", IncludeInDefaultRun = false,
        Description = "Regional cotton potential at the first historical settlement and real bilateral trade")]
    public static void Run()
    {
        try
        {
            foreach (var year in new[] { "1619", "1854", "1986", "2024" })
            {
                var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year) ?? throw new Exception(year), 42);
                Check(ScenarioWorldCheck.AttachMap(c, out _), year + " map");
                Check(CommodityCatalog.TryParse("Cotton", out var cotton), year + " catalogue");
                if (year is "1619" or "1854")
                {
                    Partition(cotton);
                    Opening(c, cotton);
                }
                else Check(!ScenarioHistory.Files("deposits").Any(f => f.EndsWith("10_fields.json", StringComparison.Ordinal)),
                    year + " has no early overlay");
            }
        }
        finally { ScenarioHistory.UseBase(); }
        Console.WriteLine("PASS regional cotton and historical trade");
    }

    internal static void Partition(Commodity fibre)
    {
        var a = new ScenarioState { Id = "test", MapIndex = 41, Population = 100 };
        var b = new ScenarioState { Id = "test_7", MapIndex = 7, ParentMapIndex = 41, Population = 300 };
        var empty = new ScenarioState { Id = "test_8", MapIndex = 8, ParentMapIndex = 41, Population = 0 };
        var fields = new Dictionary<Commodity, float> { [fibre] = 4f };
        var written = new Dictionary<int, HistoryDataLoader.RegionFigures>();
        var regions = new[] { b, empty, a };
        a.ResourceDeposits[Commodity.Food] = 2f;
        HistoricalResourceGround.Distribute(regions, fields, written);
        Check(a.ResourceDeposits[fibre] == 1f && b.ResourceDeposits[fibre] == 3f &&
              !empty.ResourceDeposits.ContainsKey(fibre), "a partition conserves the original potential");
        HistoricalResourceGround.Distribute(regions.Reverse(), fields, written);
        Check(a.ResourceDeposits[Commodity.Food] == 2f && b.ResourceDeposits[fibre] == 3f,
            "repeat preserves the generated field and existing fibre");
        a.ResourceDeposits.Remove(fibre);
        b.ResourceDeposits.Remove(fibre);
        written[b.MapIndex] = new HistoryDataLoader.RegionFigures { Resources = new() };
        HistoricalResourceGround.Distribute(regions, fields, written);
        Check(a.ResourceDeposits[fibre] == 1f && !b.ResourceDeposits.ContainsKey(fibre), "empty mod table wins");
        a.ResourceDeposits[fibre] = 0f;
        written.Clear();
        HistoricalResourceGround.Distribute(regions, fields, written);
        Check(a.ResourceDeposits[fibre] == 0f && !b.ResourceDeposits.ContainsKey(fibre), "authored zero wins");
    }

    internal static void Opening(Campaign c, Commodity fibre)
    {
        var locations = c.States.Where(s => s.ResourceDeposits.GetValueOrDefault(fibre) > 0).ToArray();
        Check(locations.Length > 0 && locations.Any(s => s.ResourceDeposits.ContainsKey(Commodity.Food)),
            "existing regional deposits survive the supplement");
        var amount = locations.Sum(s => (double)s.ResourceDeposits[fibre]);
        HistoricalResourceGround.Seed(c, HistoryDataLoader.StatedRegions(c));
        Check(c.States.Sum(s => (double)s.ResourceDeposits.GetValueOrDefault(fibre)) == amount, "same allocation once");
        MarketSystem.Prime(c);
        Check(c.TradeRoutes.Any(r => r.Commodity == fibre && r.Volume > 0 && r.BuyerId != r.SellerId),
            "at least one actual seller supplies a foreign buyer");
        foreach (var id in new[] { "Cobalt", "Silica" })
        {
            Check(CommodityCatalog.TryParse(id, out var later), id);
            Check(c.Nations.All(n => !n.Market.TryGetValue(later, out var q) || q.Demand == 0), id + " stays closed");
        }
        foreach (var region in locations) region.ResourceDeposits.Remove(fibre);
        MarketSystem.Prime(c);
        Check(c.States.All(s => !s.ResourceDeposits.ContainsKey(fibre)), "weekly market cannot reseed a removed field");
        Check(!c.TradeRoutes.Any(r => r.Commodity == fibre && r.Volume > 0), "no exports from an empty world");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("Fibre " + label);
    }
}
