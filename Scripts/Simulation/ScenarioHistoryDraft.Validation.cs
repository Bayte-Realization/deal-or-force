using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioHistoryDraft
{
    private static readonly Dictionary<string, Func<JsonObject, bool>> RowRules = new()
    {
        ["truces"] = row => OpeningTreaties.Valid("truces", row),
        ["trade_agreements"] = row => OpeningTreaties.Valid("trade_agreements", row),
        ["military_access"] = row => OpeningTreaties.Valid("military_access", row),
        ["embargoes"] = row => OpeningTreaties.Valid("embargoes", row),
        ["alliances"] = row => Tags(row["members"], 2),
        ["organizations"] = row => Filled(row["name"]) && Tags(row["members"], 1),
        ["subjects"] = row => Pair(row["overlord"], row["subject"]) && Filled(row["type"]),
        ["guarantees"] = row => Filled(row["by"]) && Tags(row["to"], 1),
        ["rivalries"] = row => PairList(row["between"]),
        ["friendships"] = row => PairList(row["between"]),
        ["tensions"] = row => PairList(row["between"]),
        ["arrangements"] = row => Pair(row["owner"], row["holder"]) &&
            (Filled(row["region"]) || Tags(row["regions"], 1)),
        ["sponsorships"] = row => Pair(row["sponsor"], row["client"]) && PairList(row["war"]),
        ["opening_wars"] = row => Pair(row["attacker"], row["defender"]),
        ["factions"] = row => Pair(row["tag"], row["parent"])
    };

    internal static void ValidateText(string path, string raw, HashSet<(string Key, string A, string B)> seen = null)
    {
        try
        {
            if (ScenarioHistorySource.IsTable(path))
            {
                ProvinceOwnership.ValidateTable(raw);
                return;
            }
            var json = StructuredData.ToJson(path, raw);
            var obj = ScenarioJsonFields.Object(json);
            var parts = path.Split('/');
            var category = parts.Length == 2 ? parts[0] : parts[1];
            if (ScenarioHistorySource.Details.Contains(category)) return;
            ValidateRows(obj, seen ?? new());
            if (obj.ContainsKey("factions")) ValidateFactions(json);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(path + " · " + Loc.Format("scenario.source.line_fmt", (ex.LineNumber ?? 0) + 1), ex);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw new InvalidDataException(path + " · " + ex.Message, ex);
        }
    }

    private static void ValidateFactions(string json)
    {
        var errors = new List<string>();
        Factions.Merge(new List<FactionDefinition>(), json, errors);
        if (errors.Count != 0) throw new InvalidDataException(errors[0]);
    }

    private static void ValidateRows(JsonObject obj, HashSet<(string Key, string A, string B)> seen)
    {
        foreach (var (key, node) in obj)
        {
            if (key != "pacts" && !RowRules.ContainsKey(key)) continue;
            if (node is not JsonArray list) throw new InvalidDataException(Loc.Format("Expected a list in {0}.", key));
            for (var i = 0; i < list.Count; i++)
            {
                if (!ValidRow(key, list[i]))
                    throw new InvalidDataException(Loc.Format("Check countries and terms in {0}, row {1}.", key, i + 1));
                if (key is "pacts" or "opening_wars") AddPair(key, list[i]!, i + 1, seen);
            }
        }
    }

    private static void AddPair(string key, JsonNode row, int number, HashSet<(string Key, string A, string B)> seen)
    {
        var a = Value(key == "pacts" ? row[0] : row["attacker"]).ToUpperInvariant();
        var b = Value(key == "pacts" ? row[1] : row["defender"]).ToUpperInvariant();
        if (string.CompareOrdinal(a, b) > 0) (a, b) = (b, a);
        if (!seen.Add((key, a, b)))
            throw new InvalidDataException(Loc.Format("scenario.source.duplicate_fmt", key, number, a, b));
    }

    private static bool ValidRow(string key, JsonNode row) =>
        key == "pacts" ? PairList(row) : row is JsonObject record && RowRules[key](record);

    private static string Value(JsonNode node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text.Trim() : "";
    private static bool Filled(JsonNode node) => Value(node).Length > 0;
    private static bool Tags(JsonNode node, int minimum) =>
        node is JsonArray array && array.Count >= minimum && array.All(Filled);
    private static bool Pair(JsonNode a, JsonNode b) => Filled(a) && Filled(b) &&
        !string.Equals(Value(a), Value(b), StringComparison.OrdinalIgnoreCase);
    private static bool PairList(JsonNode node) => node is JsonArray { Count: 2 } pair && Pair(pair[0], pair[1]);
}
