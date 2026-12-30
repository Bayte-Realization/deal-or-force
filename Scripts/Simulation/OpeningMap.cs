// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>A stock bookmark may separate governments that share a single province
/// in the base format. An existing world keeps its exact grid.</summary>
public static class OpeningMap
{
    internal const string Compact1619 = "world_compact_1619";
    internal const string Tactical1619 = "world_tactical_1619";
    internal const string Compact1986 = "world_compact_1986";

    internal readonly record struct Grid(string Family, string Year, string Id);
    internal static IReadOnlyList<Grid> Editions { get; } = Array.AsReadOnly(new[]
    {
        new Grid(MapCatalog.CompactId, "1619", Compact1619),
        new Grid(MapCatalog.TacticalId, "1619", Tactical1619),
        new Grid(MapCatalog.CompactId, "1986", Compact1986)
    });

    internal static bool Accepts(Grid grid, MapPackEntry parent, MapPackEntry? pack) =>
        pack is { IsPlayable: true } && pack.Id == grid.Id &&
        pack.CompiledProvinceCount > parent.CompiledProvinceCount;

    public static string Family(string id)
    {
        foreach (var grid in Editions)
            if (grid.Id == id) return grid.Family;
        return id;
    }

    internal static bool IsEdition(string id) => Family(id) != id;

    internal static IEnumerable<string> Layers(string map)
    {
        if (IsEdition(map)) yield return Family(map);
        yield return map;
    }

    internal static string? Edition(string family, string? year = "1619")
    {
        foreach (var grid in Editions)
            if (grid.Family == family && grid.Year == year) return grid.Id;
        return null;
    }

    /// <summary>The caller owns a ScenarioCatalogScope so a failed load
    /// restores the old pack. Saved games always use their own pack ID.</summary>
    public static void Select(ScenarioEntry? entry, IEnumerable<string>? roots = null)
    {
        MapCatalog.RequireActiveMap(ForNewGame(MapCatalog.ActiveMapId, entry, roots));
    }

    internal static string ForNewGame(string selected, ScenarioEntry? entry, IEnumerable<string>? roots)
    {
        var family = Family(selected);
        if (entry is null) return family;
        var edition = Edition(family, entry.Id);
        if (edition is null || !OriginalBookmark(entry)) return family;
        if (Replaced(entry, roots)) return family;
        if (!MapCatalog.IsShippedWorld(family) || !MapCatalog.IsAvailable(edition)) return family;
        return edition;
    }

    private static bool OriginalBookmark(ScenarioEntry entry)
    {
        if (entry.Manifest is not { IsGenerated: true, TotalConversion: false }) return false;
        if (!string.IsNullOrEmpty(entry.WorldFile) || string.IsNullOrEmpty(entry.ManifestFile)) return false;
        var original = GameDataLoader.FindDataFile("scenarios", entry.Id, "scenario.json");
        return original is not null && Path.GetFullPath(original) == Path.GetFullPath(entry.ManifestFile);
    }

    private static bool Replaced(ScenarioEntry entry, IEnumerable<string>? roots)
    {
        if (ModOverlayPolicy.ReplacesHistoricalMap(entry.Id)) return true;
        if (roots is null) return false;
        return roots.Any(root =>
            Directory.Exists(Path.Combine(root, "history", "provinces", entry.Id)) ||
            (entry.Id == "1986" && Directory.Exists(Path.Combine(root, "history", "factions", entry.Id))) ||
            File.Exists(Path.Combine(root, "scenarios", entry.Id, "scenario.json")) ||
            Directory.Exists(Path.Combine(root, "map_data")));
    }
}
