using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// Where each country is governed from on the first morning of its world, by tag: a name and a point.
///
/// The lookup is keyed by the three-letter tag so that country boundaries, display names and mod
/// translations cannot move a capital by accident. It is history, read per world: the base world's
/// table is <c>history/capitals/2024</c> (it was a table in this file until step E2b of
/// docs/ERAS_AND_CHARACTERS_DESIGN_RU.md moved what only 2024 knows into history/&lt;category&gt;/2024),
/// a scenario with a history of its own writes <c>history/capitals/&lt;folder&gt;</c> or inherits 2024's
/// (<c>"history_inherits": {"capitals": "2024"}</c>), and a roster's capital column names a city over it.
///
/// This table is what a country the definitions say nothing about gets. Mods and the shipped world
/// change a capital in <c>common/countries</c>: <c>"capital_name": "Kyiv"</c> renames one,
/// <c>"capital_latitude"</c> and <c>"capital_longitude"</c> move it, and the coordinates come from here
/// when a mod gives a capital a name and no point.
/// </summary>
public static class CapitalCatalog
{
    public readonly record struct Location(string Name, float Latitude, float Longitude);

    /// <summary>One world's table and the history it was read for, swapped whole so a reader never sees half of one.</summary>
    private sealed record Table(string Key, Dictionary<string, Location> Locations);

    private static Table _table;

    public static void ResetCatalog() => _table = null;

    public static bool TryGet(string iso, out Location location)
    {
        if (string.IsNullOrWhiteSpace(iso))
        {
            location = default;
            return false;
        }
        return Current().Locations.TryGetValue(iso, out location);
    }

    /// <summary>Every capital the active world's history writes, by tag.</summary>
    public static IReadOnlyDictionary<string, Location> All => Current().Locations;

    private static Table Current()
    {
        var table = _table;
        var key = ScenarioHistory.Key;
        if (table is not null && (ReferenceEquals(table.Key, key) || table.Key == key)) return table;
        var locations = new Dictionary<string, Location>(StringComparer.OrdinalIgnoreCase);
        foreach (var document in ScenarioHistory.Documents("capitals"))
            using (document)
                Merge(document.RootElement, locations, null);
        table = new Table(key, locations);
        _table = table;
        return table;
    }

    /// <summary>
    /// Lay one document over a table: <c>"TAG": {"name": "...", "latitude": 0.0, "longitude": 0.0}</c>, a row
    /// <c>{"remove": true}</c> taking a capital off. The numbers are read from their text as a float literal
    /// is, so the table gives exactly the points it gave as code.
    /// </summary>
    public static void Merge(JsonElement root, Dictionary<string, Location> locations, List<string> errors)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        foreach (var row in root.EnumerateObject())
        {
            if (row.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            if (GameDataLoader.IsRemoved(row.Value, $"history/capitals:{row.Name}"))
            {
                locations.Remove(row.Name);
                continue;
            }
            if (row.Value.ValueKind != JsonValueKind.Object ||
                !row.Value.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String ||
                !Number(row.Value, "latitude", out var latitude) || !Number(row.Value, "longitude", out var longitude))
            {
                errors?.Add($"history/capitals: {row.Name} needs a name, a latitude and a longitude");
                continue;
            }
            locations[row.Name] = new Location(name.GetString() ?? "", latitude, longitude);
        }
    }

    private static bool Number(JsonElement row, string field, out float value)
    {
        value = 0f;
        return row.TryGetProperty(field, out var element) && element.ValueKind == JsonValueKind.Number &&
               float.TryParse(element.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
               float.IsFinite(value);
    }
}
