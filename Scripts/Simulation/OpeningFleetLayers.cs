// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>Validate a replacement before the fleet reader removes any existing ships.</summary>
internal sealed class OpeningFleetLayers
{
    private readonly List<JsonElement> _tables = new();

    internal void Add(JsonElement document, string name, List<string> errors)
    {
        if (!document.TryGetProperty("fleets", out var table)) return;
        if (Valid(table)) _tables.Add(document.Clone());
        else errors.Add($"history/units/{name}: invalid fleets table");
    }

    private static bool Valid(JsonElement table)
    {
        if (table.ValueKind != JsonValueKind.Object) return false;
        foreach (var entry in table.EnumerateObject())
            if (!ValidList(entry.Value)) return false;
        return true;
    }

    private static bool ValidList(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array) return false;
        foreach (var row in value.EnumerateArray())
            if (!ValidFleet(row)) return false;
        // An explicitly empty array is the supported way to remove a navy.
        return true;
    }

    private static bool ValidFleet(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("hulls", out var size)) return false;
        if (size.ValueKind != JsonValueKind.Number || !size.TryGetInt32(out _)) return false;
        return Coordinate(row, "latitude") && Coordinate(row, "longitude");
    }

    private static bool Coordinate(JsonElement row, string key)
    {
        if (!row.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.Number) return false;
        return value.TryGetSingle(out var number) && float.IsFinite(number);
    }

    internal void Apply(Campaign campaign)
    {
        foreach (var document in ScenarioHistory.Documents("units"))
            using (document)
                FleetHistory.ReadFleets(campaign, document.RootElement);
        foreach (var row in _tables) FleetHistory.ReadFleets(campaign, row);
        FleetHistory.AssignHomePorts(campaign);
    }
}
