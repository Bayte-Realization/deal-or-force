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
        StaleWarning(c, n, "Cobalt", expected);
        StaleWarning(c, n, "Silica", expected);
        StaleWarning(c, n, "Cotton", true);
    }

    private static void StaleWarning(Campaign c, Nation n, string id, bool expected)
    {
        Check(CommodityCatalog.TryParse(id, out var good), "historical quote " + id);
        var saved = n.Market.GetValueOrDefault(good);
        var old = new MarketQuote { Commodity = good, Demand = 8f, Satisfaction = -.01f };
        try
        {
            n.Market[good] = old;
            bool shown = SituationReport.Read(c, n).Any(item => item.Good == good);
            Check(shown == expected, c.Date.Year + " restored market " + id);
            var listed = OpportunityAtlas.Read(c, n).Shortages.Any(row => row.Good == good);
            Check(listed == expected, c.Date.Year + " restored atlas " + id);
            Check(HistoricalMarkets.Quotes(c, n).Contains(old) == expected, c.Date.Year + " market desk " + id);
            Check(old.Demand == 8f && old.Satisfaction == -.01f, "reading the report leaves the market alone");
        }
        finally
        {
            if (saved == null) n.Market.Remove(good);
            else n.Market[good] = saved;
        }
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
