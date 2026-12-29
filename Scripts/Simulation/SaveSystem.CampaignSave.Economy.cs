// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using ZLinq;

namespace DealOrForce.Simulation;

public static partial class SaveSystem
{
    internal sealed partial class CampaignSave
    {
        private void RestoreEconomy(Campaign campaign)
        {
            foreach (var nation in campaign.Nations) RemoveEmptyQuotes(nation.Market);
            RemapContent(campaign);
            if (!RegionalJobsSaved) MarketSystem.ReconcileLegacyEmployment(campaign);
            if (!ProductionUnitsSaved)
                foreach (var nation in campaign.Nations)
                    ProductionProgramme.MigrateLegacy(nation, ProductionProgramme.Allocate(campaign, nation));

            if (campaign.Nations.AsValueEnumerable().Any(static nation => nation.OutputScale <= 0f))
                EconomySystem.CalibrateOutput(campaign);

            if (campaign.Nations.AsValueEnumerable().All(static nation => nation.Budget.Title.Length == 0 &&
                nation.StabilityDrivers.Title.Length == 0))
                EconomySystem.Explain(campaign, restoring: true);
        }

        // A JSON null has no history. Preserve the order of an omitted key on
        // reload too: a hole left by Remove would be reused by the next good.
        private static void RemoveEmptyQuotes(Dictionary<Commodity, MarketQuote> market)
        {
            if (!market.ContainsValue(null)) return;
            var rows = new List<KeyValuePair<Commodity, MarketQuote>>(market);
            market.Clear();
            foreach (var (good, quote) in rows)
                if (quote is not null) market.Add(good, quote);
        }

        private static Dictionary<string, int> CommodityIdTable()
        {
            var table = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var commodity in CommodityCatalog.All)
                table[CommodityCatalog.IdOf(commodity)] = (int)commodity;
            return table;
        }

        private static Dictionary<string, int> BuildingIdTable()
        {
            var table = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var kind in BuildingCatalog.All)
                table[BuildingCatalog.IdOf(kind)] = (int)kind;
            return table;
        }

        private void RemapContent(Campaign campaign)
        {
            var goods = Moved(GoodIds, id => CommodityCatalog.TryParse(id, out var now) ? (int)now : -1);
            var buildings = Moved(BuildingIds, id => BuildingCatalog.TryParse(id, out var now) ? (int)now : -1);
            if (goods.Count == 0 && buildings.Count == 0) return;

            DiagnosticLogs.Write("system", $"SAVE_REMAP goods={goods.Count} buildings={buildings.Count}");
            if (goods.Count > 0) RemapGoods(campaign, goods);
            foreach (var state in campaign.States)
            {
                Rekey(state.Buildings, buildings, key => (BuildingKind)key);
                Rekey(state.ResourceDeposits, goods, key => (Commodity)key);
            }
            if (buildings.Count == 0) return;
            foreach (var project in campaign.Construction)
                if (buildings.TryGetValue((int)project.Building, out var moved))
                    project.Building = (BuildingKind)moved;
        }

        private static void RemapGoods(Campaign campaign, Dictionary<int, int> goods)
        {
            foreach (var nation in campaign.Nations) RemapMarket(nation, goods);
            foreach (var route in campaign.TradeRoutes)
                if (goods.TryGetValue((int)route.Commodity, out var moved))
                    route.Commodity = (Commodity)moved;
        }

        private static void RemapMarket(Nation nation, Dictionary<int, int> goods)
        {
            Rekey(nation.Market, goods, static key => (Commodity)key);
            foreach (var line in nation.ProductionLines)
                if (line is not null && goods.TryGetValue((int)line.Good, out var lineGood))
                    line.Good = (Commodity)lineGood;
            foreach (var quote in nation.Market.Values)
                if (goods.TryGetValue((int)quote.Commodity, out var moved))
                    quote.Commodity = (Commodity)moved;
        }

        private static Dictionary<int, int> Moved(Dictionary<string, int> saved, Func<string, int> now)
        {
            var moved = new Dictionary<int, int>();
            if (saved is null) return moved;
            foreach (var entry in saved)
            {
                var current = now(entry.Key);
                if (current >= 0 && current != entry.Value) moved[entry.Value] = current;
            }
            return moved;
        }

        private static void Rekey<TKey, TValue>(Dictionary<TKey, TValue> table,
            Dictionary<int, int> moved, Func<int, TKey> asKey) where TKey : struct, Enum
        {
            if (moved.Count == 0 || table.Count == 0) return;
            var rebuilt = new List<KeyValuePair<TKey, TValue>>(table.Count);
            foreach (var entry in table)
            {
                var number = Convert.ToInt32(entry.Key);
                rebuilt.Add(moved.TryGetValue(number, out var to)
                    ? new KeyValuePair<TKey, TValue>(asKey(to), entry.Value)
                    : entry);
            }
            table.Clear();
            foreach (var entry in rebuilt) table[entry.Key] = entry.Value;
        }
    }
}
