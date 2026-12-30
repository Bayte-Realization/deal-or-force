// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using DealOrForce.Simulation;

internal static class RuralHouseholdsTests
{
    [TestSuite("--rural-households-only", IncludeInDefaultRun = false,
        Description = "Historical household purchases keep their budget, respect actual surplus and fade across eras.")]
    public static void Run()
    {
        Transition();
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
        var nation = c.Nations.First(n => n.Market.ContainsKey(Commodity.ConsumerGoods));
        var rng = c.Random.State;
        Check(ProductionChains.RuralPurchasesEnabled(c), "early world opt-in");
        Check(!ProductionChains.RuralPurchasesEnabled(new Campaign(42, new Defines())), "old rules remain opt-out");
        TestAllocation(c, nation);
        Check(c.Random.State == rng, "purchases never use randomness");
        RulesAndSave(c);
        try { Mod(c, nation); }
        finally { ProductionChains.ResetCatalog(); }
    }

    private static void Transition()
    {
        var ids = new[] { "confessional", "absolutism", "revolutions", "industrial", "imperialism", "total_war", "cold_war" };
        float last = 1;
        foreach (var id in ids)
        {
            Check(RuralHouseholds.EraShare(id, 0) == last, "no jump on entering " + id);
            float middle = RuralHouseholds.EraShare(id, .5f);
            float end = RuralHouseholds.EraShare(id, 1);
            Check(last >= middle && middle >= end, "monotone transition " + id);
            last = end;
        }
        Check(last == 0 && RuralHouseholds.EraShare("custom", .1f) == 0, "modern and custom worlds");
    }

    private static void TestAllocation(Campaign c, Nation n)
    {
        var rural = Moved(c, n, 0, 100);
        var half = Moved(c, n, .5f, 100);
        Check(rural > half && half > 0 && Moved(c, n, 1, 100) == 0, "town residents keep the original basket");
        Check(Moved(c, n, 0, 0) == 0 && Moved(c, n, 0, 1) == 0, "no new order without a real surplus");
        Check(Moved(c, n, 0, 1.01f) < rural, "small surpluses limit orders");
        ExistingOrders(c, n);
    }

    private static void ExistingOrders(Campaign c, Nation n)
    {
        var s = new ScenarioState { Population = 1_000_000, Urbanization = 0f, StandardOfLiving = .4f };
        var goods = n.Market[Commodity.ConsumerGoods];
        var wood = n.Market[Commodity.Timber];
        var cloth = n.Market[Commodity.Textiles];
        wood.Production = cloth.Production = 10;
        wood.Demand = cloth.Demand = 1;
        wood.Exports = cloth.Exports = 9;
        goods.Demand = 10;
        ProductionChains.ReallocateHouseholdPurchases(c, n, new[] { s });
        Check(goods.Demand == 10 && wood.Exports == 9 && cloth.Exports == 9, "no diversion from export orders");
        wood.Exports = cloth.Exports = 0;
        goods.Imports = 10;
        ProductionChains.ReallocateHouseholdPurchases(c, n, new[] { s });
        Check(goods.Demand == 10 && goods.Imports == 10, "a filled order is final");
    }

    private static float Moved(Campaign c, Nation n, float town, float supply)
    {
        var s = new ScenarioState { Population = 1_000_000, Urbanization = town, StandardOfLiving = .4f };
        n.IncomeFactor = 1f;
        var goods = n.Market[Commodity.ConsumerGoods];
        var wood = n.Market[Commodity.Timber];
        var cloth = n.Market[Commodity.Textiles];
        goods.Demand = 10;
        goods.Imports = goods.Exports = goods.Production = 0;
        wood.Imports = wood.Exports = cloth.Imports = cloth.Exports = 0;
        wood.Demand = cloth.Demand = 1;
        wood.Production = cloth.Production = supply;
        var before = Cost(goods) + Cost(wood) + Cost(cloth);
        ProductionChains.ReallocateHouseholdPurchases(c, n, new[] { s });
        Check(Cost(goods) + Cost(wood) + Cost(cloth) <= before + 1e-12, "catalogue cost cannot rise");
        Check(wood.Production == supply && cloth.Production == supply, "no automatic production");
        var ceiling = 1 + Math.Max(0, supply - 1) * .5;
        Check(wood.Demand <= ceiling && cloth.Demand <= ceiling, "reserve half of domestic surplus");
        return 10 - goods.Demand;
    }

    private static double Cost(MarketQuote q) => q.Demand * (double)CommodityCatalog.Get(q.Commodity).BasePrice;

    private static void Mod(Campaign c, Nation n)
    {
        var errors = new List<string>();
        ProductionChains.Merge("""{"consumer_goods_manufacture":{"good":"ConsumerGoods","demand":{"population*income":2}}}""", errors);
        Check(errors.Count == 0 && Math.Abs(Moved(c, n, 0, 100) - .6f) < .00001f, "actual mod weights");
        ProductionChains.Merge("""{"consumer_goods_manufacture":{"good":"ConsumerGoods","demand":{"CivilianIndustry":2}}}""", errors);
        Check(errors.Count == 0 && Moved(c, n, 0, 100) == 0, "industrial inputs stay untouched");
    }

    private static void RulesAndSave(Campaign c)
    {
        var before = CampaignFingerprint.Of(c);
        c.Defines.RuralHouseholdTextileShare = .6f;
        Check(before != CampaignFingerprint.Of(c), "rules identify the market on peers");
        using var buffer = new MemoryStream();
        SaveSystem.WriteBinary(buffer, SaveSystem.CampaignSave.Capture(c, ""), null, SaveContainer.BrotliCodec, 1);
        buffer.Position = 0;
        var after = SaveSystem.ReadBinary(buffer).Restore();
        Check(after.Defines.RuralHouseholdTextileShare == .6f, "rule survives a scenario save");
    }

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException(reason);
    }
}
