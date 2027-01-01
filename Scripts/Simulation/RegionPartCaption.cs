// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Globalization;

namespace DealOrForce.Simulation;

/// <summary>Render the exact names produced by StatePartition without changing a saved name.</summary>
internal static class RegionPartCaption
{
    internal static string For(Campaign c, ScenarioState part, HistoricalMapLettering lettering = null)
    {
        if (part is not { ParentMapIndex: > 0, Name.Length: > 0 }) return null;
        if (c is null or { ScenarioMeta.TotalConversion: true }) return null;
        var source = c.StateByMapIndex(part.ParentMapIndex);
        if (source is not { ParentMapIndex: 0, Name.Length: > 0 }) return null;
        if (!GeneratedId(source, part)) return null;
        if (Loc.Has(part.NameLookupKey) || Loc.Has(part.Name)) return null;
        // A search reads many parts from one refreshed set of map captions.
        var title = lettering?.RegionName(source) ?? RegionNames.DisplayName(c, source);
        return Caption(part.Name, source.Name, title);
    }

    private static bool GeneratedId(ScenarioState source, ScenarioState part)
    {
        if (string.IsNullOrEmpty(source.Id) || string.IsNullOrEmpty(part.Id)) return false;
        if (!part.Id.StartsWith(source.Id + "_", StringComparison.Ordinal)) return false;
        // A second cut retains the original parent but appends another index.
        var suffix = part.Id.AsSpan(source.Id.Length + 1);
        int last = 0;
        foreach (var piece in suffix.Split('_'))
            if (!int.TryParse(suffix[piece], NumberStyles.None, CultureInfo.InvariantCulture, out last)) return false;
        return last == part.MapIndex;
    }

    private static string Side(string text)
    {
        if (text.StartsWith("Northern ", StringComparison.Ordinal)) return "atlas.direction.north";
        if (text.StartsWith("Southern ", StringComparison.Ordinal)) return "atlas.direction.south";
        if (text.StartsWith("Eastern ", StringComparison.Ordinal)) return "atlas.direction.east";
        return text.StartsWith("Western ", StringComparison.Ordinal) ? "atlas.direction.west" : null;
    }

    private static string Caption(string name, string root, string translated)
    {
        if (string.IsNullOrEmpty(translated)) return null;
        var stem = Side(root) == null ? root : root[(root.IndexOf(' ') + 1)..];
        if (Side(name) is not { } direction) return Numbered(name, stem, translated);
        var place = name.AsSpan(name.IndexOf(' ') + 1);
        if (!place.StartsWith(stem, StringComparison.Ordinal)) return null;
        var tail = place[stem.Length..];
        if (!tail.IsEmpty && !Ordinal(tail)) return null;
        return Loc.Has(direction) ? Loc.Format(direction, translated) + tail.ToString() : null;
    }

    private static string Numbered(string name, string stem, string translated)
    {
        if (!name.StartsWith(stem + " (", StringComparison.Ordinal)) return null;
        int end = name.IndexOf(')', stem.Length + 2);
        if (end < 0 || !int.TryParse(name.AsSpan(stem.Length + 2, end - stem.Length - 2),
                NumberStyles.None, CultureInfo.InvariantCulture, out _)) return null;
        if (end + 1 != name.Length && !Ordinal(name.AsSpan(end + 1))) return null;
        return translated + name[stem.Length..];
    }

    private static bool Ordinal(ReadOnlySpan<char> tail) =>
        tail[0] == ' ' && int.TryParse(tail[1..], NumberStyles.None, CultureInfo.InvariantCulture, out int n)
            && n is >= 2 and <= 99;
}
