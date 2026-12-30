// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static partial class EraBuildingPresentationTests
{
    private static void CheckInitialMarket(Campaign c, Nation n, string year)
    {
        if (!n.Market.ContainsKey(Commodity.Electronics)) MarketSystem.Seed(c);
        bool expected = year is "1986" or "2024";
        Check(HasBuyers(c, "Cobalt") == expected, year + " cobalt demand");
        Check(HasBuyers(c, "Silica") == expected, year + " silica demand");
    }

    private static bool HasBuyers(Campaign c, string id)
    {
        Check(CommodityCatalog.TryParse(id, out var good), "catalogue " + id);
        return c.Nations.Any(n => n.Market.TryGetValue(good, out var quote) && quote.Demand > 0f);
    }

    private static void MineralOpening(LateModernEra era, string id, float share)
    {
        Check(CommodityCatalog.TryParse(id, out var good), "opening " + id);
        var earlier = Commodity.IndustrialMaterials;
        var buyer = new Nation();
        var quote = new MarketQuote { Commodity = good, Demand = 8f, Production = 2f, Imports = 1f, Exports = .5f };
        buyer.Market[good] = quote;
        buyer.Market[earlier] = new MarketQuote { Commodity = earlier, Demand = 5f };
        var uses = new List<(Commodity Good, float Amount)> { (good, 8f), (earlier, 5f) };
        HistoricalMarkets.Project(era, buyer, 0f, new(), uses, new(), unfiltered: true);
        HistoricalMarkets.Apply(era, new[] { buyer }, 0, 1, CommodityCatalog.Snapshot);
        var cost = 8f * (1f - era.Transition) * share * CommodityCatalog.Get(good).BasePrice;
        var added = (buyer.Market[earlier].Demand - 5f) * CommodityCatalog.Get(earlier).BasePrice;
        Check(MathF.Abs(added - cost) < 1e-6f, id + " earlier material bill at base prices");
        Check(uses[1].Amount == buyer.Market[earlier].Demand, id + " projected material bill");
        Check(quote.Demand == 8f * era.Transition, id + " market demand follows the opening");
        Check(uses[0].Amount == quote.Demand, id + " current input and preview agree");
        Check(quote.Production == 2f * era.Transition, id + " has no artificial early surplus");
        Check(quote.Imports == 1f, id + " keeps recorded imports");
        Check(quote.Exports == .5f, id + " keeps recorded exports");
    }
}
