// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;

internal static class MarketQuoteRecoveryTests
{
    [TestSuite("--market-quote-recovery-only", IncludeInDefaultRun = false,
        Description = "An empty market row behaves like a missing good on load and at the weekly balance.")]
    public static void Run()
    {
        var prior = Campaign.StageOverdueOverride;
        try
        {
            Campaign.StageOverdueOverride = static () => true;
            foreach (var enabled in new[] { false, true })
            {
                CompareWeek(enabled, suspended: false);
                CompareWeek(enabled, suspended: true);
            }
            CompareScenario(remap: false);
            CompareScenario(remap: true);
            LoadTextSave();
            Console.WriteLine("PASS empty market quotes match absent keys in a live, saved and imported world");
        }
        finally { Campaign.StageOverdueOverride = prior; }
    }

    private static Campaign World()
    {
        var world = ExclaveSupplyTests.Rack();
        MarketSystem.Seed(world);
        // A legacy output recalibration primes the whole market and would hide the defect.
        foreach (var nation in world.Nations) nation.OutputScale = 1f;
        world.Nations[0].Market[Commodity.Oil].Stock = 23.75f;
        // Industrial materials can cover domestic needs and use energy as an input.
        var product = world.Nations[0].Market[Commodity.IndustrialMaterials];
        product.Production = 1f;
        product.Demand = 0f;
        return world;
    }

    private static void StartWeek(Campaign world, bool enabled)
    {
        world.Defines.OutletEnabled = enabled;
        world.Defines.EconomyTickDays = 7;
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(world, 7L * 24);
    }

    private static void CompareWeek(bool enabled, bool suspended)
    {
        var missing = World();
        var empty = World();
        StartWeek(missing, enabled);
        StartWeek(empty, enabled);
        using var first = MarketSystem.TickStages(missing).GetEnumerator();
        using var second = MarketSystem.TickStages(empty).GetEnumerator();
        if (suspended)
            Check(first.MoveNext() && second.MoveNext(), "expected a pause before national balances");

        var kept = empty.Nations[0].Market[Commodity.IndustrialMaterials];
        missing.Nations[0].Market.Remove(Commodity.Energy);
        missing.Nations[1].Market.Remove(Commodity.Oil);
        empty.Nations[0].Market[Commodity.Energy] = null;
        empty.Nations[1].Market[Commodity.Oil] = null;
        if (enabled && suspended)
            Check(ProductionOutlet.Why(empty, empty.Nations[0], Commodity.IndustrialMaterials) ==
                  ProductionOutlet.Why(missing, missing.Nations[0], Commodity.IndustrialMaterials),
                "a missing input changed the outlet margin");
        while (first.MoveNext()) { }
        while (second.MoveNext()) { }
        Check(ReferenceEquals(kept, empty.Nations[0].Market[Commodity.IndustrialMaterials]),
            "a valid quote was replaced");
        Check(empty.Nations[1].Market[Commodity.Oil]?.Commodity == Commodity.Oil, "second market was not repaired");
        EqualMarkets(missing, empty);
    }

    private static void CompareScenario(bool remap)
    {
        var source = World();
        var count = source.ProvinceMap.ProvinceCount;
        var doc = JsonNode.Parse(SaveSystem.ExportScenarioJson(source, "market_rows"));
        var market = doc["Nations"][0]["Market"].AsObject();
        if (remap)
        {
            // A changed mod load order also touches the other quotes of this country.
            var oil = market["Oil"].DeepClone().AsArray();
            oil[0] = 9001;
            market.Remove("Oil");
            market["9001"] = oil;
            doc["GoodIds"][CommodityCatalog.IdOf(Commodity.Oil)] = 9001;
        }
        market["Energy"] = null;
        var empty = SaveSystem.ImportScenarioJson(doc.ToJsonString(), "market_rows", count);
        market.Remove("Energy");
        var missing = SaveSystem.ImportScenarioJson(doc.ToJsonString(), "market_rows", count);
        Check(!empty.Nations[0].Market.ContainsKey(Commodity.Energy), "a null scenario row survived restoration");
        Check(empty.Nations[0].Market[Commodity.Oil].Stock == 23.75f, "a saved stock was lost during remapping");
        StartWeek(missing, true);
        StartWeek(empty, true);
        MarketSystem.Tick(missing);
        MarketSystem.Tick(empty);
        EqualMarkets(missing, empty);
    }

    private static void LoadTextSave()
    {
        using var fixture = new SaveFixtureDirectory("quote-row");
        var source = World();
        source.Defines.SaveTextFormat = true;
        SaveSystem.Save(fixture.Folder, "market", source, "");
        var path = Path.Combine(fixture.Folder, "market" + SaveSystem.Extension);
        var doc = JsonNode.Parse(File.ReadAllText(path));
        doc["Nations"][0]["Market"]["Energy"] = null;
        File.WriteAllText(path, doc.ToJsonString());
        var loaded = SaveSystem.Load(fixture.Folder, "market", "", source.ProvinceMap.ProvinceCount);
        Check(loaded.Success, loaded.Warning);
        var market = loaded.Campaign.Nations[0].Market;
        Check(!market.ContainsKey(Commodity.Energy), "a null save row survived restoration");
        StartWeek(loaded.Campaign, true);
        MarketSystem.Tick(loaded.Campaign);
        Check(market[Commodity.Energy]?.Commodity == Commodity.Energy, "missing good not restored from the catalogue");
        fixture.Passed();
    }

    private static void EqualMarkets(Campaign missing, Campaign empty)
    {
        var market = empty.Nations[0].Market;
        Check(market[Commodity.Energy]?.Commodity == Commodity.Energy, "wrong replacement good");
        Check(missing.Nations[0].Market.Keys.SequenceEqual(market.Keys), "different quote summation order");
        Check(CampaignFingerprint.Of(missing) == CampaignFingerprint.Of(empty), "different weekly result");
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("market restoration: " + detail);
    }
}
