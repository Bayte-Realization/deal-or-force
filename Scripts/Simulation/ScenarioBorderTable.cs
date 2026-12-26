using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Entry = DealOrForce.Simulation.ProvinceOwnership.Entry;
using Position = DealOrForce.Simulation.ScenarioBorderMap.Position;

namespace DealOrForce.Simulation;

/// <summary>Lexical patches for the editor's one sparse file per map.</summary>
internal static class ScenarioBorderTable
{
    internal const string Name = "zz_workshop.csv";
    private const string Header = "province;owner;controller\n";

    internal static IReadOnlyList<Entry> Entries(string text)
    {
        if (string.IsNullOrEmpty(text)) return Array.Empty<Entry>();
        var rows = new List<Entry>();
        var seen = new HashSet<int>();
        // Points are valid in independent native layers. In the file we would
        // change, a point or a second row may silently override a number.
        ProvinceOwnership.ParseRows(text, Name, null, row =>
        {
            if (!seen.Add(row.Province)) throw Ambiguous();
            rows.Add(row);
        }, _ => throw Ambiguous(), strict: true);
        return rows;
    }

    private static InvalidDataException Ambiguous() =>
        new(Loc.Format("scenario.border.manual_fmt", Name));

    internal static string Patch(string original, IReadOnlyDictionary<int, Position> changes)
    {
        _ = Entries(original);
        var text = original ?? Header;
        var lines = text.Split('\n');
        var pending = new SortedDictionary<int, Position>();
        foreach (var (id, value) in changes) pending.Add(id, value);
        for (var index = 0; index < lines.Length && pending.Count != 0; index++)
        {
            var raw = lines[index];
            var split = raw.IndexOf(';');
            if (split < 0 || !int.TryParse(raw.AsSpan(0, split), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var province)) continue;
            if (pending.Remove(province, out var next))
                lines[index] = Edit(raw, next);
        }

        var result = string.Join('\n', lines);
        if (pending.Count == 0) return result;
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        if (result.Length > 0 && !result.EndsWith('\n')) result += newline;
        return result + string.Join(newline, pending.Select(row => row.Key.ToString(CultureInfo.InvariantCulture) + ";" +
            row.Value.Owner + ";" + row.Value.Controller)) + newline;
    }

    private static string Edit(string raw, Position next)
    {
        var newline = raw.EndsWith('\r') ? "\r" : "";
        var parts = raw.TrimEnd('\r').Split(';');
        parts[1] = Replace(parts[1], next.Owner);
        var separate = !string.Equals(next.Owner, next.Controller, StringComparison.OrdinalIgnoreCase);
        if (parts.Length == 2 && separate) return string.Join(';', parts) + ";" + next.Controller + newline;
        if (parts.Length > 2 && (separate || !string.IsNullOrWhiteSpace(parts[2])))
            parts[2] = Replace(parts[2], next.Controller);
        return string.Join(';', parts) + newline;
    }

    private static string Replace(string original, string value)
    {
        if (string.Equals(original.Trim(), value, StringComparison.OrdinalIgnoreCase)) return original;
        if (string.IsNullOrWhiteSpace(original)) return original + value;
        return original[..(original.Length - original.TrimStart().Length)] + value + original[original.TrimEnd().Length..];
    }
}
