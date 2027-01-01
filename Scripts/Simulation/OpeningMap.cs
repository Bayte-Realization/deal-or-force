// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>A stock bookmark can split or unite provinces of the base format.
/// An existing world keeps its exact grid.</summary>
public static class OpeningMap
{
    internal const string Compact1619 = "world_compact_1619";
    internal const string Tactical1619 = "world_tactical_1619";
    internal const string Compact1986 = "world_compact_1986";
    internal const string Standard2024 = "world_standard_2024";
    internal const string Tactical2024 = "world_tactical_2024";
    internal const string Compact2024 = "world_compact_2024";
    internal const string Geographic2024 = "world_geographic_2024";

    internal readonly record struct Grid(string Family, string Year, string Id);
    internal static IReadOnlyList<Grid> Editions { get; } = Array.AsReadOnly(new[]
    {
        new Grid(MapCatalog.CompactId, "1619", Compact1619),
        new Grid(MapCatalog.TacticalId, "1619", Tactical1619),
        new Grid(MapCatalog.CompactId, "1986", Compact1986),
        new Grid(MapCatalog.StandardId, "2024", Standard2024),
        new Grid(MapCatalog.TacticalId, "2024", Tactical2024),
        new Grid(MapCatalog.CompactId, "2024", Compact2024),
        new Grid(MapCatalog.GeographicId, "2024", Geographic2024)
    });

    internal static bool Accepts(Grid grid, MapPackEntry parent, MapPackEntry? pack) =>
        pack is { IsPlayable: true } && pack.Id == grid.Id &&
        (IsCoastal(grid.Id) ? CoastalGrid.Matches(parent, pack)
                            : pack.CompiledProvinceCount > parent.CompiledProvinceCount);

    public static bool IsCoastal(string id) =>
        id is Standard2024 or Tactical2024 or Compact2024 or Geographic2024;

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
        if (year == "2024_neutral") year = "2024";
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
        // The ordinary picker supplies installed roots and no scenario. Tools that
        // do not select a bookmark keep the public family and its original IDs.
        if (entry is null) return roots == null ? family : CoastalGrid.ForNewGame(family, roots);
        if (IsStockModern(entry))
            return CoastalGrid.ForNewGame(family, roots ?? MapCatalog.LoadedModRoots());
        return HistoricalGrid(family, entry, roots);
    }

    private static string HistoricalGrid(string family, ScenarioEntry entry, IEnumerable<string>? roots)
    {
        if (entry.Id is "2024" or "2024_neutral") return family;
        var edition = Edition(family, entry.Id);
        if (edition is null || !OriginalBookmark(entry)) return family;
        if (Replaced(entry, roots)) return family;
        if (!MapCatalog.IsShippedWorld(family) || !MapCatalog.IsAvailable(edition)) return family;
        return edition;
    }

    public static bool IsStockModern(ScenarioEntry? entry)
    {
        if (entry is not { Id: "2024" or "2024_neutral", Manifest.TotalConversion: false }) return false;
        if (entry.Manifest.Worlds is { Count: > 0 } || !string.IsNullOrEmpty(entry.WorldFile)) return false;
        return OriginalFile(entry);
    }

    private static bool OriginalFile(ScenarioEntry entry)
    {
        if (string.IsNullOrEmpty(entry.ManifestFile) || !Path.IsPathFullyQualified(entry.ManifestFile)) return false;
        if (GameDataLoader.DataFolder() is not { } root) return false;
        var original = Path.Combine(root, "scenarios", entry.Id, "scenario.json");
        return File.Exists(original) && Path.GetFullPath(original) == Path.GetFullPath(entry.ManifestFile);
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
