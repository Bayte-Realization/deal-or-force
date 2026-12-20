using System;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal static class TradeStockReport
{
    [SimBenchReport("--trade-stock", SimBenchPhase.PostOpening, Order = 9383,
        Description = "Verify physical trade volumes and desk instructions on an isolated uranium market")]
    public static int Run(SimBenchContext ctx)
    {
        var c = ctx.Campaign;
        const Commodity good = Commodity.Uranium;
        var seller = c.NationByTag("USA");
        var buyer = c.NationByTag("JPN");
        if (seller is null || buyer is null) return 2;
        var offer = seller.Market[good];
        var order = buyer.Market[good];
        var relation = CampaignDiplomacy.Get(c, seller.Id, buyer.Id);
        var failures = 0;
        void Check(bool condition, string label)
        {
            Console.WriteLine((condition ? "[ ok ] " : "[FAIL] ") + label);
            if (!condition) failures++;
        }
        void Equal(float actual, float expected, string label) =>
            Check(MathF.Abs(actual - expected) < .0001f, $"{label} (actual {actual:G7}, expected {expected:G7})");
        void Set(Nation n, string key, float amount) =>
            TradeDesk.Set(n, TradeDesk.GoodKey(good, key), key, amount);
        float Sales()
        {
            TradeNetwork.Route(c);
            var shipments = c.TradeRoutes.Where(r => r.Commodity == good).ToArray();
            var paid = shipments.Sum(r => r.Volume);
            Equal(offer.Exports, paid, "physical sales agree with the routes");
            Equal(shipments.Sum(r => r.Value), paid * offer.Price, "the whole delivery is priced");
            return paid;
        }

        // Run the actual clearing on one live lane. Deliberately give it high
        // reach so both the import and export multipliers can exceed one.
        foreach (var n in c.Nations)
            if (n.Market.TryGetValue(good, out var q)) q.Production = q.Demand = q.Drawn = 0f;
        seller.TradePolicy = buyer.TradePolicy = TradePolicy.OpenMarkets;
        relation.TradeAgreement = false;
        c.Defines.ImportReachReference = .05f;
        c.Defines.WorldMarketAccess = 1f;
        offer.Production = 10;
        offer.Demand = 2;
        order.Demand = 20;
        Equal(TradeTermsCatalog.Spare(seller, good), 8, "a treaty cannot promise domestic consumption");
        Equal(Sales(), 8, "open trade cannot manufacture an export");

        seller.TradePolicy = TradePolicy.Protectionism;
        Set(seller, TradeDesk.ExportReserve, .25f);
        Equal(Sales(), 6, "a quarter of the surplus stays at home");
        relation.TradeAgreement = true;
        relation.Trade = new TradeTerms
        {
            GuarantorId = seller.Id, GuaranteeGood = CommodityCatalog.IdOf(good), GuaranteeShare = .5f
        };
        Equal(Sales(), 6, "a guarantee and the ordinary queue share one reserve");
        var lanes = c.TradeRoutes.Where(r => r.Commodity == good).ToArray();
        Check(lanes.Length == 2 && MathF.Abs(lanes[0].Volume - 3f) < .0001f,
            "the first half of the actual surplus is guaranteed");

        order.Demand = 2;
        Set(buyer, TradeDesk.ImportCeiling, .5f);
        Equal(Sales(), 1, "a guarantee respects the buyer's limit");
        Equal(order.Imports, 1, "the promised unit is not ordered twice");
        relation.TradeAgreement = false;
        Equal(Sales(), 1, "the ordinary queue honours the same limit");
        Set(buyer, TradeDesk.ImportCeiling, 1);
        Equal(Sales(), 2, "orders stop at the shortfall");
        buyer.TradePolicy = TradePolicy.StrategicAutarky;
        Equal(Sales(), 2 * TradePolicyRules.ImportAccess(buyer.TradePolicy) * 1.05f,
            "restricted access still constrains the buyer");
        Set(buyer, TradeDesk.ImportCeiling, 0);
        Set(seller, TradeDesk.ExportReserve, 1);
        Equal(Sales(), 0, "full reserve removes the last offer");
        Equal(order.Imports, 0, "an empty market cannot bypass a zero import ceiling");

        buyer.TradePolicy = TradePolicy.OpenMarkets;
        Set(buyer, TradeDesk.ImportCeiling, .5f);
        c.Defines.WorldMarketAccess = 10f;
        Sales();
        Equal(order.Imports, 1, "even generous grey market access cannot exceed the order");
        c.Defines.WorldMarketAccess = 1f;
        return failures == 0 ? 0 : 1;
    }
}
