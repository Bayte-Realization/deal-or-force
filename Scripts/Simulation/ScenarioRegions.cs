using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// Regions a world of its own names for itself: <c>history/provinces/&lt;folder&gt;/10_regions.json</c>,
/// <c>{"regions": [{"id": "de_be_west", "name": "West Berlin", "province": 34139}]}</c>. The province
/// is made a region of that name on the first morning - cut out of the region it lies in, with its share
/// of the people - and is a region in its own right, never absorbed back as a split piece is. 1986's
/// two Berlins; 2024 writes none.
/// </summary>
public static class ScenarioRegions
{
    public static void Apply(Campaign campaign)
    {
        var map = campaign?.ProvinceMap;
        if (map is null || !campaign.OwnWorld) return;
        // The scenario's own file, from its package: history/provinces/<folder>/10_regions.json.
        var file = ScenarioWorld.Locate(campaign.ScenarioId)?.PackagePath($"history/provinces/{campaign.HistoryFolder}/10_regions.json");
        if (file is null) return;
        using var document = JsonDocument.Parse(File.ReadAllText(file), GameDataLoader.ForgivingJson);
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("regions", out var rows) || rows.ValueKind != JsonValueKind.Array) return;
        // The provinces written here are the standard map's. On another format a row stands where the province
        // it names is still the main ground of its counterpart; a province that map does not cut out
        // (the two Berlins are one province on Tactical and Compact) is no region there.
        var walk = string.Equals(MapCatalog.ActiveMapId, MapCatalog.StandardId, StringComparison.Ordinal)
            ? null
            : ProvinceCrosswalk.Between(MapCatalog.StandardId, MapCatalog.ActiveMapId);
        foreach (var row in rows.EnumerateArray())
        {
            var id = row.TryGetProperty("id", out var i) ? i.GetString() : null;
            var name = row.TryGetProperty("name", out var n) ? n.GetString() : null;
            var province = row.TryGetProperty("province", out var p) && p.TryGetInt32(out var number) ? number : 0;
            if (walk is not null && province > 0)
            {
                var target = walk.ToTarget(province);
                if (target == 0 || walk.FromSource(target) != province) continue;
                province = target;
            }
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name) || province <= 0 || province > map.ProvinceCount ||
                map.IsWater(province) || campaign.States.Any(s => s.Id == id))
            {
                DiagnosticLogs.Write("errors", $"SCENARIO_REGION {campaign.ScenarioId}: '{id}' is not a new region of a land province");
                continue;
            }
            StatePartition.NameProvince(campaign, province, id, name);
        }
    }
}
