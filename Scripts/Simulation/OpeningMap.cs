// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>The smaller grids merge some 1619 states into neighbouring territories.
/// A new 1619 game can use a finer map while a saved world keeps its exact grid.</summary>
public static class OpeningMap
{
    internal const string Compact1619 = "world_compact_1619";
    internal const string Tactical1619 = "world_tactical_1619";

    public static string Family(string id) => id switch
    {
        Compact1619 => MapCatalog.CompactId,
        Tactical1619 => MapCatalog.TacticalId,
        _ => id
    };

    internal static bool IsEdition(string id) => id is Compact1619 or Tactical1619;

    internal static IEnumerable<string> Layers(string map)
    {
        if (IsEdition(map)) yield return Family(map);
        yield return map;
    }

    internal static string? Edition(string family) => family switch
    {
        MapCatalog.CompactId => Compact1619,
        MapCatalog.TacticalId => Tactical1619,
        _ => null
    };

    /// <summary>The caller owns a ScenarioCatalogScope so a failed load
    /// restores the old pack. Saved games always use their own pack ID.</summary>
    public static void Select(ScenarioEntry? entry, IEnumerable<string>? roots = null)
    {
        MapCatalog.RequireActiveMap(ForNewGame(MapCatalog.ActiveMapId, entry, roots));
    }

    internal static string ForNewGame(string selected, ScenarioEntry? entry, IEnumerable<string>? roots)
    {
        var family = Family(selected);
        var edition = Edition(family);
        if (edition is null || !OriginalBookmark(entry)) return family;
        if (ModOverlayPolicy.ReplacesHistoricalMap || roots?.Any(OverridesBorders) == true)
            return family;
        if (!MapCatalog.IsShippedWorld(family) || !MapCatalog.IsAvailable(edition)) return family;
        return edition;
    }

    private static bool OriginalBookmark(ScenarioEntry? entry)
    {
        if (entry?.Id != "1619" || entry.Manifest is not { IsGenerated: true, TotalConversion: false }) return false;
        if (!string.IsNullOrEmpty(entry.WorldFile) || string.IsNullOrEmpty(entry.ManifestFile)) return false;
        var original = GameDataLoader.FindDataFile("scenarios", "1619", "scenario.json");
        return original is not null && Path.GetFullPath(original) == Path.GetFullPath(entry.ManifestFile);
    }

    private static bool OverridesBorders(string root) =>
        Directory.Exists(Path.Combine(root, "history", "provinces", "1619")) ||
        File.Exists(Path.Combine(root, "scenarios", "1619", "scenario.json")) ||
        Directory.Exists(Path.Combine(root, "map_data"));
}
