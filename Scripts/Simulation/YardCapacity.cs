// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>Capacity available to one navy, including smaller coastal builders before industrial yards.</summary>
internal static class YardCapacity
{
    internal static float Read(Campaign c, Nation n, MobilisationMode mode, int arriving = 0)
    {
        var cache = c.Caches.ShipbuildingSlipways;
        lock (cache.Gate)
        {
            if (cache.Day != c.ElapsedDays || !SameCoast(c, cache)) Rebuild(c, cache);
            var fixedYards = cache.ByNation.GetValueOrDefault(n.Id);
            fixedYards += arriving * c.Defines.SlipwaysPerEstablishedHull;
            var (capacity, multiplier) = Mobilisation(c, mode);
            return MathF.Max(cache.HomeCoasts.Contains(n.MapIndex) ? capacity : 0f, fixedYards * multiplier);
        }
    }

    private static bool SameCoast(Campaign c, CampaignCaches.ShipbuildingSlipwaysCache cache) =>
        cache.Revision == c.MapRevision && cache.Map == c.ProvinceMap;

    private static (float Requisition, float Multiplier) Mobilisation(Campaign c, MobilisationMode mode) => mode switch
    {
        MobilisationMode.RapidCallUp => (2f, 1.4f),
        MobilisationMode.TotalMobilisation => (4f, 2.2f),
        _ => (MerchantSlip(c), 1f)
    };

    private static float MerchantSlip(Campaign c)
    {
        var hired = MathF.Max(0f, c.Defines.ContractSlipways);
        if (!c.Defines.HistoricalShipbuilding) return hired;
        var year = c.Date.Year > 0 ? c.Date.Year : c.Defines.StartYear;
        if (year is <= 0 or >= 1914) return hired;
        var amount = MathF.Max(0f, c.Defines.CoastalSlipways);
        return M.Lerp(amount, hired, (year - 1854f) / 60f);
    }

    private static void Rebuild(Campaign c, CampaignCaches.ShipbuildingSlipwaysCache cache)
    {
        using var scope = SimProfiler.Measure("  ship:slipways-rebuild");
        var table = cache.ByNation;
        table.Clear();
        foreach (var fleet in c.Fleets)
        {
            Credit(table, fleet.NationId, Established(fleet) * c.Defines.SlipwaysPerEstablishedHull);
        }
        AddBuildings(c, table);
        GatherCoasts(c, cache);
        cache.Day = c.ElapsedDays;
    }

    // Ordering ships cannot create docks for free. Losing a hull leaves its yard intact.
    private static long Established(Fleet fleet) =>
        Math.Min(fleet.Establishment, (long)fleet.Hulls + fleet.HullsLost);

    private static void Credit(Dictionary<int, float> table, int nation, float slots) =>
        table[nation] = table.GetValueOrDefault(nation) + slots;

    private static void GatherCoasts(Campaign c, CampaignCaches.ShipbuildingSlipwaysCache cache)
    {
        if (SameCoast(c, cache)) return;
        var control = c.ProvinceController;
        cache.HomeCoasts.Clear();
        if (c.ProvinceMap != null && control != null)
            foreach (var p in SeaLanes.CoastalProvinces(c.ProvinceMap))
                if (control[p] == c.ProvinceMap.ProvinceToNation[p])
                    cache.HomeCoasts.Add(control[p]);
        cache.Map = c.ProvinceMap;
        cache.Revision = c.MapRevision;
    }

    private static void AddBuildings(Campaign c, Dictionary<int, float> table)
    {
        var needsWater = Waterfront.NeedsWater(BuildingKind.Shipyard);
        foreach (var state in c.States)
        {
            var yards = state.Buildings.GetValueOrDefault(BuildingKind.Shipyard);
            var ports = state.Buildings.GetValueOrDefault(BuildingKind.Port);
            if (Math.Max(yards, ports) <= 0) continue;
            var owner = c.NationByMapIndex(state.NationMapIndex);
            if (owner == null) continue;
            var output = needsWater ? MathF.Max(0f, Waterfront.Yield(c, Waterfront.OfRegion(c, state.MapIndex))) : 1f;
            Credit(table, owner.Id, yards * output * c.Defines.SlipwaysPerShipyard);
            Credit(table, owner.Id, ports * output * Shipbuilding.SlipwaysPerPort);
        }
    }
}
