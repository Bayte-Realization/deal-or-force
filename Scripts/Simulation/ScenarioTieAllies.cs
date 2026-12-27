// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

/// <summary>Faction wars accept both a tag and an object with a troop count.
/// The short notation is only used by the form. The JSON tab and files stay native.</summary>
internal static class ScenarioTieAllies
{
    private const int MaxFighters = 100_000_000;

    internal static string Display(JsonNode node) => node is JsonArray list
        ? string.Join(", ", list.Select(Describe)) : node.ToJsonString();

    private static string Describe(JsonNode item) => item switch
    {
        JsonObject obj when obj["tag"] is JsonNode tag =>
            obj["fighters"] is JsonNode count ? $"{tag}={count}" : tag.ToString(),
        _ => item?.ToString() ?? "null"
    };

    private static InvalidDataException Invalid() => new(Loc.Get("scenario.faction.contingent"));

    private static string Tag(JsonNode item)
    {
        var node = item is JsonObject entry ? entry["tag"] : item;
        if (node is not JsonValue id || !id.TryGetValue<string>(out var tag) ||
            string.IsNullOrWhiteSpace(tag) || tag != tag.Trim()) throw Invalid();
        if (item is JsonObject row && row.TryGetPropertyValue("fighters", out var value) &&
            (value is not JsonValue number || !number.TryGetValue<int>(out var n) || n is < 0 or > MaxFighters))
            throw Invalid();
        return tag;
    }

    // Keep an author's extra fields with the participant, even on a transfer between sides.
    internal static Dictionary<string, JsonNode> Roster(JsonObject row)
    {
        var roster = new Dictionary<string, JsonNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in new[] { "allies", "parent_allies" })
        {
            if (row[key] is not JsonArray list) throw Invalid();
            foreach (var item in list)
                if (!roster.TryAdd(Tag(item), item))
                    throw new InvalidDataException(Loc.Get("scenario.faction.duplicate_ally"));
        }
        return roster;
    }

    internal static JsonArray Parse(string input, IReadOnlyDictionary<string, JsonNode> original)
    {
        var list = new JsonArray();
        if (string.IsNullOrWhiteSpace(input)) return list;
        foreach (var item in input.Split([',', ';'], StringSplitOptions.TrimEntries))
        {
            var terms = item.Split('=', 2, StringSplitOptions.TrimEntries);
            var tag = terms[0].ToUpperInvariant();
            int count = 0;
            if (tag.Length == 0 || (terms.Length == 2 &&
                (!int.TryParse(terms[1], NumberStyles.None, CultureInfo.InvariantCulture, out count) || count > MaxFighters)))
                throw Invalid();
            var prior = original.GetValueOrDefault(tag);
            if (prior is not JsonObject && terms.Length == 1)
            {
                list.Add(prior?.DeepClone() ?? JsonValue.Create(tag));
                continue;
            }
            var row = prior is JsonObject detail ? detail.DeepClone().AsObject() :
                new JsonObject { ["tag"] = prior?.DeepClone() ?? JsonValue.Create(tag) };
            if (terms.Length == 2 || row.ContainsKey("fighters")) row["fighters"] = count;
            list.Add(row);
        }
        return list;
    }

    // Keep inline notes and untouched numeric tokens when only a contingent changes.
    // Structural edits use the regular writer, which refuses to discard comments.
    internal static string Apply(string raw, JsonObject before, JsonObject changes)
    {
        foreach (var key in new[] { "allies", "parent_allies" })
        {
            if (changes[key] is not JsonArray next || before[key] is not JsonArray prior ||
                prior.Count != next.Count || !prior.Zip(next, CanEditInPlace).All(ok => ok)) continue;
            for (var i = 0; i < next.Count; i++)
            {
                if (JsonNode.DeepEquals(prior[i], next[i])) continue;
                var original = ScenarioJsonFields.RowText(raw, key, i).Row;
                var updated = ScenarioJsonFields.Set(original, next[i].AsObject());
                raw = ScenarioJsonFields.ReplaceItem(raw, key, i, updated);
            }
            changes.Remove(key);
        }
        return changes.Count == 0 ? raw : ScenarioJsonFields.Set(raw, changes);
    }

    private static bool CanEditInPlace(JsonNode old, JsonNode next) =>
        JsonNode.DeepEquals(old, next) || old is JsonObject entry && next is JsonObject updated &&
        JsonNode.DeepEquals(entry["tag"], updated["tag"]) && entry.All(pair => updated.ContainsKey(pair.Key));
}
