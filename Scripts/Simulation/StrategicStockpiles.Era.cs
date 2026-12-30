// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class StrategicStockpiles
{
    // Match the first positive market share, including a partial transition.
    // The older fleet and transport bills have their own rules. Only the
    // combat arsenal is gated here. Ordinary starts retain the original path.
    public static bool DepotAvailable(Campaign campaign, string id)
    {
        if (!HistoricalMarkets.UsesHistoricalUnits(campaign)) return true;
        if (!CommodityCatalog.TryParse(id, out var item)) return !ArsenalKey(id);
        if (!ArsenalKey(CommodityCatalog.IdOf(item))) return true;
        return HistoricalMarkets.Traded(campaign.HistoricalEra, item);
    }

    private static bool ArsenalKey(string id)
    {
        foreach (var (name, _) in Arsenal)
            if (string.Equals(name, id, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    // Daily gain and burn were already cleared. Unavailable entries carry
    // no shortfall. In particular a dormant balance in an old save is kept.
    private static bool Frozen(Nation nation, string id, bool closed)
    {
        if (!closed) return false;
        nation.StockpileCoverage.Remove(id);
        return true;
    }

    private static void SeedArsenal(Campaign c, Nation n, float scale)
    {
        // Preserve the packed order. A zero marks an unopened depot so the
        // first transition never grants a second set of starting stocks.
        Seed("Tanks");
        Seed("Artillery");
        Seed("Drones");
        Seed("CombatAircraft");
        Seed("Missiles");

        void Seed(string id) =>
            SetIfMissing(n, id, DepotAvailable(c, id) ? scale * OpeningFactors[id] : 0f);
    }

    private static float OnHand(Nation n, string key) =>
        MathF.Max(0f, n.Stockpiles.GetValueOrDefault(key));
}
