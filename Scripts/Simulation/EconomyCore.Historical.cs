using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class EconomySystem
{
    // Called only when generating a new scenario, never by restore, seat
    // changes or the weekly economy. The first prime on the final ground
    // will record output per head using the actual regions and staffing.
    internal static void DiscardProvisionalIncome(Campaign c)
    {
        if (!HistoricalMarkets.UsesHistoricalUnits(c) || c.ProvinceMap is not null) return;
        foreach (var n in c.Nations)
        {
            if (n.Movement is not null || n.Population <= 0) continue;
            n.IncomeBaseline = 0f;
            n.IncomeFactor = 1f;
        }
    }

    // At bootstrap only the modern administrative mesh exists. A full historical
    // partition can move every single region of a country. Its population belongs
    // to the final borders, so perform the allocation once those borders exist.
    internal static void SettleHistoricalGround(Campaign c, ProvinceTopology map, long[] partitionTowns = null)
    {
        var written = HistoryDataLoader.StatedRegions(c);
        var towns = partitionTowns ?? StatePartition.Townspeople(map);
        var profiles = DemographyCatalog.OpeningProfiles(c);
        foreach (var n in c.Nations)
        {
            if (n.Movement is not null || n.Population <= 0) continue;
            var regions = c.StatesOf(n);
            if (regions.Length == 0) continue;
            var counts = HistoricalCounts(n, regions, written, map, towns);
            n.OpeningFaith = profiles?.GetValueOrDefault(n.Tag);
            try { SeedRegionalEconomy(c, n, regions, counts, written); }
            finally { n.OpeningFaith = null; }
        }

        SeedHistoricalResources(c, written);

        // Re-import after the split, including new slots for the small principalities.
        c.Population.BindAndImportFromStates(c.States);
        SettleHistoricalWorkshops(c, map, written);
        CalibrateOutput(c);
        Explain(c);
    }

    private static void SeedHistoricalResources(Campaign c, IReadOnlyDictionary<int, HistoryDataLoader.RegionFigures> written)
    {
        if (HistoricalMarkets.UsesHistoricalUnits(c)) HistoricalResourceGround.Seed(c, written);
        if (c.HistoricalEra is { } era) era.Districts ??= HistoricalResourceGround.Prepare(c, era, written);
    }

    private static long[] HistoricalCounts(Nation nation, ScenarioState[] regions,
        IReadOnlyDictionary<int, HistoryDataLoader.RegionFigures> written, ProvinceTopology map, long[] towns)
    {
        // The province table supplies relative density, never the number of people.
        // Use the country's own urban share to combine the rural and urban weights.
        var counts = new long[regions.Length];
        var weights = new (int Land, long Town)[regions.Length];
        long rural = 0, urban = 0, fixedPeople = 0;
        for (int i = 0; i < regions.Length; ++i)
        {
            var id = regions[i].MapIndex;
            if (written.TryGetValue(id, out var f) && !f.IsWeight && f.Population is { } exact)
            {
                counts[i] = Math.Max(0, exact);
                fixedPeople += counts[i];
                continue;
            }

            var provinces = map.ProvincesOfState(id);
            long city = 0;
            foreach (var p in provinces) city += towns[p];
            weights[i] = (Math.Max(1, provinces.Length), city);
            rural += weights[i].Land;
            urban += city;
        }
        if (rural == 0) return counts;
        long remaining = Math.Max(0L, nation.Population - fixedPeople);
        long inTowns = urban == 0 ? 0 : (long)(remaining * (double)NationalUrbanisation(nation));
        long fields = 0, cities = 0, assigned = 0;
        for (int i = 0; i < regions.Length; ++i)
        {
            var weight = weights[i];
            if (weight.Land == 0) continue;
            fields += weight.Land;
            cities += weight.Town;
            long through = (long)((Int128)(remaining - inTowns) * fields / rural);
            if (urban > 0) through += (long)((Int128)inTowns * cities / urban);
            counts[i] = through - assigned;
            assigned = through;
        }
        return counts;
    }

    private static void SettleHistoricalWorkshops(Campaign c, ProvinceTopology map,
        IReadOnlyDictionary<int, HistoryDataLoader.RegionFigures> written)
    {
        if (HistoricalMarkets.UsesHistoricalUnits(c)) HistoricalWorkshops.Seed(c, map, written);
    }
}
