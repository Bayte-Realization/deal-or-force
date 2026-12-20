// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>Consider an export mine when current customers still lack raw materials.</summary>
    public bool AiBuildExportMines { get; set; }
}

public static partial class AiBuilder
{
    [ThreadStatic] private static Dictionary<Commodity, (float Need, float Value)> _exportDemand;

    // A supplier can have plenty at home and still be the only one able to
    // relieve its customers. Divide each buyer's unfilled demand between its
    // actual suppliers. No prospective buyers or future prices are assumed.
    internal static ScenarioState ExportMine(Campaign c, Nation n, ScenarioState[] states,
        Pipeline pending, float bestValue)
    {
        const BuildingKind mine = BuildingKind.ExtractionIndustry;
        if (n.ExportValue <= 0f || pending.Has(mine) || BuildingRules.Refusal(c, n, mine).Length != 0)
            return null;
        float access = M.Clamp01(TradePolicyRules.ExportAccess(n.TradePolicy));
        if (access <= 0f) return null;
        var routes = TradeNetwork.RoutesTouching(c, n.Id);
        if (routes.Count == 0) return null;
        var producers = Producers(c);
        var d = c.Defines;
        var eligible = _exportDemand ??= new();
        eligible.Clear();
        for (int i = 0; i < routes.Count; i++)
        {
            var lane = routes[i];
            var k = lane.Commodity;
            if (lane.SellerId != n.Id || lane.Volume <= 0f ||
                !producers.TryGetValue(k, out var sellers) ||
                !sellers.Exists(static p => p.Kind == BuildingKind.ExtractionIndustry) ||
                !n.Market.TryGetValue(k, out var offer) || offer.Made <= offer.Demand ||
                offer.Exports < (offer.Made - offer.Demand) * access * d.AiBuildShortage)
                continue;

            var buyer = c.NationById(lane.BuyerId);
            if (buyer is null || !buyer.Market.TryGetValue(k, out var q) || q.Satisfaction >= d.AiBuildShortage)
                continue;
            if (TradeDesk.ForGood(n, k, TradeDesk.ExportReserve) > 0f || TradeDesk.Forbidden(buyer, n, k) ||
                !TradeDesk.PriceIsAcceptable(buyer, n, k, offer.Price))
                continue;
            var relation = CampaignDiplomacy.Peek(c, n.Id, buyer.Id);
            if (relation is not null && (relation.Stance == DiplomaticStance.AtWar ||
                relation.EmbargoByA || relation.EmbargoByB)) continue;
            if (WorldRatio(c, k) >= d.AiBuildShortage) continue;

            float room = TradeNetwork.AdditionalImportRoom(c, buyer, q);
            float need = MathF.Min(room, q.Demand * (1f - q.Satisfaction)) *
                lane.Volume / MathF.Max(lane.Volume, q.Imports);
            float value = need * (lane.Value / lane.Volume);
            if (!(value > 0f) || !float.IsFinite(value)) continue;
            var sold = eligible.GetValueOrDefault(k);
            eligible[k] = (sold.Need + need, sold.Value + value);
        }

        // Domestic orders win a tie. Equal export bids retain route order.
        float customerNeed = 0f, price = 0f;
        Commodity good = default;
        foreach (var (k, order) in eligible)
        {
            if (order.Value <= bestValue) continue;
            good = k;
            bestValue = order.Value;
            customerNeed = order.Need;
            price = order.Value / order.Need;
        }
        if (!(customerNeed > 0f)) return null;

        var site = RichestFor(c, states, good, pending);
        if (site is null) return null;
        double extra = ProductionChains.ShortageRelief(c, n, site, mine, good);
        if (!(extra > 0d) || extra > d.AiBuildWorldGlut * customerNeed) return null;
        var market = AiStatecraft.TryGetWorldRatio(c, good, out _)
            ? c.AiStatecraftTables.WorldRatioProdScratch.GetValueOrDefault(good)
            : SumMarket(c, good);
        if (market.Prod + extra > d.AiBuildWorldGlut * market.Dem) return null;

        // Compare weekly quantities. Only the output the buyers can actually
        // import can pay for intermediate goods and the added site's upkeep.
        var factor = MarketSystem.RegionOutputFactor(c, n, site);
        var burn = ProductionChains.MarginalIntermediateBurn(n, site, mine, factor, ProductionChains.Secondary(c));
        int count = site.Buildings.GetValueOrDefault(mine);
        var upkeep = EconomyValueAdded.BuildingWeeklyUpkeepOutputUnits(c, n, site, mine, count + 1) -
            EconomyValueAdded.BuildingWeeklyUpkeepOutputUnits(c, n, site, mine, count);
        var revenue = Math.Min(extra * access, customerNeed) * price * (1 - M.Clamp01(d.OutletExportCost));
        return revenue > burn + upkeep ? site : null;
    }
}
