// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>Optional crop and mineral potential for a newly partitioned historical map.
/// The history keys identify the original region. Splitting it never multiplies a field.</summary>
internal static class HistoricalResourceGround
{
    internal static void Seed(Campaign world, IReadOnlyDictionary<int, HistoryDataLoader.RegionFigures> written)
    {
        var profiles = ReadProfiles();
        if (profiles.Count == 0) return;
        foreach (var family in world.States.GroupBy(Root))
        {
            var id = world.StateByMapIndex(family.Key)?.Id;
            if (string.IsNullOrEmpty(id) || !profiles.TryGetValue(id, out var fields)) continue;
            if (Authored(written, family.Key)) continue;
            Distribute(family, fields, written);
        }
    }

    private static int Root(ScenarioState region) =>
        region.ParentMapIndex == 0 ? region.MapIndex : region.ParentMapIndex;

    private static bool Authored(IReadOnlyDictionary<int, HistoryDataLoader.RegionFigures> written, int index) =>
        written.GetValueOrDefault(index)?.Resources is not null;

    // A mod's explicit resources table (including an empty table) wins. Its
    // share stays unassigned rather than raising the neighbours' potential.
    internal static void Distribute(IEnumerable<ScenarioState> family, Dictionary<Commodity, float> fields,
        IReadOnlyDictionary<int, HistoryDataLoader.RegionFigures> written)
    {
        var regions = family.Where(s => s.Population > 0 && !s.Unclaimed).ToArray();
        var people = regions.Sum(s => (double)s.Population);
        if (people <= 0) return;
        var recipients = regions.Where(r => !Authored(written, r.MapIndex)).ToArray();
        foreach (var (good, amount) in fields)
        {
            if (amount <= 0f || regions.Any(s => s.ResourceDeposits.ContainsKey(good))) continue;
            Allocate(recipients, good, amount, people);
        }
    }

    private static void Allocate(ScenarioState[] recipients, Commodity good, float amount, double people)
    {
        foreach (var state in recipients)
            state.ResourceDeposits.Add(good, (float)(amount * (state.Population / people)));
    }

    private static Dictionary<string, Dictionary<Commodity, float>> ReadProfiles()
    {
        var profiles = new Dictionary<string, Dictionary<Commodity, float>>(StringComparer.OrdinalIgnoreCase);
        foreach (var document in ScenarioHistory.Documents("deposits"))
            using (document) ReadDocument(profiles, document.RootElement);
        return profiles;
    }

    private static void ReadDocument(Dictionary<string, Dictionary<Commodity, float>> profiles, JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        if (!root.TryGetProperty("regional_potential", out var table)) return;
        if (table.ValueKind != JsonValueKind.Object) return;
        foreach (var row in table.EnumerateObject()) Merge(profiles, row);
    }

    private static void Merge(Dictionary<string, Dictionary<Commodity, float>> profiles, JsonProperty row)
    {
        if (row.Value.ValueKind != JsonValueKind.Object) return;
        var fields = Region(profiles, row.Name);
        foreach (var entry in row.Value.EnumerateObject())
            if (CommodityCatalog.TryParse(entry.Name, out var good) && Potential(entry.Value, out var amount))
                fields[good] = amount;
    }

    private static Dictionary<Commodity, float> Region(Dictionary<string, Dictionary<Commodity, float>> profiles, string id)
    {
        if (!profiles.TryGetValue(id, out var fields))
            profiles[id] = fields = new Dictionary<Commodity, float>();
        return fields;
    }

    private static bool Potential(JsonElement value, out float amount)
    {
        amount = 0f;
        return value.ValueKind == JsonValueKind.Number && value.TryGetSingle(out amount) &&
            amount is >= 0f and <= float.MaxValue;
    }
}
