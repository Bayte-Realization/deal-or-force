// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>One initial site follows its town through map partitions. An authored
/// buildings table still controls the entire region. Nothing is rebuilt on load.</summary>
internal static class HistoricalWorkshops
{
    internal static void Seed(Campaign world, ProvinceTopology map,
        IReadOnlyDictionary<int, HistoryDataLoader.RegionFigures> written)
    {
        foreach (var (city, site) in ReadSites())
        {
            var region = RegionAt(world, map, city);
            if (region is null || !Matches(world, region, site.Region)) continue;
            Install(region, site.Level, written);
        }
    }

    private static ScenarioState RegionAt(Campaign world, ProvinceTopology map, string id)
    {
        var city = CityCatalog.Find(id);
        if (city is null) return null;
        int province = CityCatalog.AnchorOnLand(map, city.Latitude, city.Longitude).ProvinceId;
        if (province <= 0 || map.ProvinceToNation[province] == 0) return null;
        return world.StateByMapIndex(map.ProvinceToState[province]);
    }

    private static bool Matches(Campaign world, ScenarioState region, string id)
    {
        var root = region.ParentMapIndex == 0 ? region : world.StateByMapIndex(region.ParentMapIndex);
        return string.Equals(root?.Id, id, StringComparison.OrdinalIgnoreCase);
    }

    internal static void Install(ScenarioState region, int level,
        IReadOnlyDictionary<int, HistoryDataLoader.RegionFigures> written)
    {
        if (level <= 0) return;
        if (region.Unclaimed || region.Population <= 0) return;
        if (Authored(written, region.MapIndex) || Authored(written, region.ParentMapIndex)) return;
        region.Buildings.TryAdd(BuildingKind.ArmsIndustry, level);
    }

    private static bool Authored(IReadOnlyDictionary<int, HistoryDataLoader.RegionFigures> written, int index) =>
        written.GetValueOrDefault(index)?.Buildings is not null;

    private readonly record struct Site(string Region, int Level);

    private static Dictionary<string, Site> ReadSites()
    {
        var sites = new Dictionary<string, Site>(StringComparer.OrdinalIgnoreCase);
        foreach (var document in ScenarioHistory.Documents("states"))
            using (document) ReadDocument(sites, document.RootElement);
        return sites;
    }

    private static void ReadDocument(Dictionary<string, Site> sites, JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        foreach (var region in root.EnumerateObject())
        {
            if (region.Value.ValueKind != JsonValueKind.Object) continue;
            if (region.Value.TryGetProperty("arsenals", out var table))
                Merge(sites, region.Name, table);
        }
    }

    private static void Merge(Dictionary<string, Site> sites, string region, JsonElement table)
    {
        if (table.ValueKind != JsonValueKind.Object) return;
        foreach (var city in table.EnumerateObject())
        {
            if (city.Value.ValueKind != JsonValueKind.Number) continue;
            if (city.Value.TryGetInt32(out int level)) AddSite(sites, region, city.Name, level);
        }
    }

    private static void AddSite(Dictionary<string, Site> sites, string region, string city, int level)
    {
        if (level >= 0) sites[city] = new Site(region, level);
    }
}
