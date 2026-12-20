using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal static class ExportMineReport
{
    [SimBenchReport("--export-mine-check", SimBenchPhase.PostOpening, Order = 9379,
        Description = "Check export mine choices on a controlled coal lane in the 2024 market")]
    public static int Run(SimBenchContext ctx)
    {
        var c = ctx.Campaign;
        var seller = c.NationByTag("USA");
        var buyer = c.NationByTag("JPN");
        if (seller is null || buyer is null)
        {
            Console.Error.WriteLine("Use the 2024 roster for --export-mine-check.");
            return 2;
        }
        var initial = c.Defines.AiBuildExportMines;
        try { return TestLane(c, seller, buyer); }
        finally { c.Defines.AiBuildExportMines = initial; }
    }

    private static int TestLane(Campaign c, Nation seller, Nation buyer)
    {
        const Commodity good = Commodity.Coal;
        const BuildingKind mine = BuildingKind.ExtractionIndustry;
        int failures = 0;
        void Check(bool condition, string label)
        {
            Console.WriteLine((condition ? "[ ok ] " : "[FAIL] ") + label);
            if (!condition) failures++;
        }

        // Standalone fixture. Keep the actual deposits, staffing, production
        // chains and costs. Isolate one settled lane and one shortage.
        foreach (var q in seller.Market.Values) q.Satisfaction = 1f;
        var offer = seller.Market[good];
        var order = buyer.Market[good];
        seller.TradePolicy = buyer.TradePolicy = TradePolicy.BalancedTrade;
        var surplus = offer.Made - offer.Demand;
        if (!(surplus > 0f)) return 2;
        offer.Exports = surplus * TradePolicyRules.ExportAccess(seller.TradePolicy);
        seller.ExportValue = offer.Exports * offer.Price;
        var lane = new TradeRoute
        {
            SellerId = seller.Id, BuyerId = buyer.Id, Commodity = good,
            Volume = offer.Exports, Value = seller.ExportValue
        };
        order.Imports = lane.Volume;
        order.Demand = order.Production + c.Nations.Sum(n => n.Market.TryGetValue(good, out var q) ? q.Production : 0f);
        order.Satisfaction = (order.Production + order.Imports) / order.Demand;
        var relation = CampaignDiplomacy.Get(c, seller.Id, buyer.Id);
        var states = c.StatesOf(seller);
        var pending = new AiBuilder.Pipeline();
        c.TradeRoutes.Clear();
        c.TradeRoutesDay = c.ElapsedDays;
        TradeNetwork.FileLoadedRoutes(c);
        ScenarioState Pick(float best = 0f) => AiBuilder.ExportMine(c, seller, states, pending, best);
        float Room() => TradeNetwork.AdditionalImportRoom(c, buyer, order);
        void Set(Nation n, string key, float value) => TradeDesk.Set(n, TradeDesk.GoodKey(good, key), key, value);

        Check(Pick() is null, "a hypothetical customer does not justify a mine");
        c.TradeRoutes.Add(lane);
        TradeNetwork.FileLoadedRoutes(c);
        c.Defines.AiBuildExportMines = false;
        Check(!AiBuilder.Choose(c, seller, states, out _, out _), "disabled export planning leaves a supplied country idle");
        c.Defines.AiBuildExportMines = true;
        var before = CampaignFingerprint.Of(c);
        var site = Pick();
        Check(site is not null && site.ResourceDeposits.GetValueOrDefault(good) >= c.Defines.AiMineDeposit,
            "a paying buyer and a real deposit support a mine outside a cabinet tick");
        Check(CampaignFingerprint.Of(c) == before, "reading the order does not change the campaign");
        Check(AiBuilder.Choose(c, seller, states, out var selected, out var chosen) &&
            selected == mine && chosen == site, "the cabinet selects the profitable site");
        if (site is null) return 1;
        var gain = ProductionChains.ShortageRelief(c, seller, site, mine, good);
        var pressure = MathF.Min(Room(), order.Demand * (1 - order.Satisfaction)) *
            lane.Volume / MathF.Max(lane.Volume, order.Imports);
        Check(gain > 0 && gain <= pressure * c.Defines.AiBuildWorldGlut, "the new output fits the reachable market");
        Check(Pick(pressure * (lane.Value / lane.Volume)) is null, "a domestic order wins a tie");
        pending.Add(new ConstructionProject { NationId = seller.Id, StateMapIndex = site.MapIndex, Building = mine });
        Check(Pick() is null, "an outstanding mine prevents a duplicate project");
        pending.Reset();
        Set(seller, TradeDesk.ExportReserve, 1);
        Check(Pick() is null, "an export reserve closes the outlet");
        Set(seller, TradeDesk.ExportReserve, 0);
        var key = TradeDesk.PartnerKey(seller.Tag, good, TradeDesk.Forbid);
        TradeDesk.Set(buyer, key, TradeDesk.Forbid, 1);
        Check(Pick() is null, "a buyer can refuse this seller");
        TradeDesk.Set(buyer, key, TradeDesk.Forbid, 0);
        var stance = relation.Stance;
        relation.Stance = DiplomaticStance.AtWar;
        Check(Pick() is null, "war closes the lane");
        relation.Stance = stance;
        relation.EmbargoByA = true;
        Check(Pick() is null, "an embargo closes the lane");
        relation.EmbargoByA = false;

        // With the transport ceiling at its maximum, imports already received
        // must be subtracted after applying policy and the per-good ceiling.
        c.Defines.WorldMarketAccess = 10f;
        c.Defines.ImportReachReference = 1f;
        float missing = order.Demand - order.Production;
        buyer.TradePolicy = TradePolicy.StrategicAutarky;
        Set(buyer, TradeDesk.ImportCeiling, .5f);
        var expected = MathF.Max(0f, missing * TradePolicyRules.ImportAccess(buyer.TradePolicy) *
            1.05f * .5f - order.Imports);
        Check(MathF.Abs(Room() - expected) < .0001f, "access, transport, the desk limit and settled imports bound the order");
        Set(buyer, TradeDesk.ImportCeiling, 0);
        Check(Room() == 0f && Pick() is null, "a deliberate import stop is not unmet business");
        buyer.TradePolicy = TradePolicy.BalancedTrade;
        // At full reach the desk caps a share of the actual shortage.
        // Leave a small positive order once the existing imports are deducted.
        Set(buyer, TradeDesk.ImportCeiling, (order.Imports + .01f) / missing);
        Check(MathF.Abs(Room() - .01f) < .0001f, "the buyer has exactly one hundredth left to order");
        Check(Room() > 0 && Room() * c.Defines.AiBuildWorldGlut < gain && Pick() is null,
            "a residual order too small for the site does not justify a whole mine");
        Set(buyer, TradeDesk.ImportCeiling, 1);
        var paid = lane.Value;
        lane.Value = .00001f;
        Check(Pick() is null, "a real sale below input and upkeep cost does not fund expansion");
        lane.Value = paid;
        Check(Pick() == site, "restoring profitable trade restores the choice");
        return failures == 0 ? 0 : 1;
    }
}
