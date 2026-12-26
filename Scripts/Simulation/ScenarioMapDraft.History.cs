using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioMapDraft
{
    // The text editor exposes only the lists it owns. Extra properties at the file root
    // stay in the original document, just as when using the relation picker.
    public IReadOnlyDictionary<string, string> OpeningDocuments()
    {
        var docs = new Dictionary<string, string>();
        foreach (var (path, keys) in ScenarioStartingHistory.Files(Id))
        {
            var doc = new JsonObject();
            foreach (var key in keys)
                doc[key] = _manifest[ScenarioStartingHistory.ManifestKey(key)]?.DeepClone() ?? new JsonArray();
            docs.Add(path, doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        return docs;
    }

    /// <summary>Validate all tabs before adding a single undo step. No files are touched here.</summary>
    public void ApplyOpeningDocuments(IReadOnlyDictionary<string, string> documents)
    {
        var files = ScenarioStartingHistory.Files(Id).ToArray();
        if (documents.Keys.Except(files.Select(f => f.Path), StringComparer.Ordinal).Any())
            throw new InvalidDataException(Loc.Get("Choose a history file from this scenario."));
        var tags = Countries.Select(c => c.Tag).ToHashSet(StringComparer.OrdinalIgnoreCase);
        ChangeManifest(manifest =>
        {
            foreach (var (path, keys) in files)
            {
                if (!documents.TryGetValue(path, out var text)) continue;
                var doc = JsonNode.Parse(text, documentOptions: GameDataLoader.ForgivingJson) as JsonObject;
                if (doc is null || doc.Count != keys.Length || !keys.All(doc.ContainsKey))
                    throw new InvalidDataException(Loc.Format("Expected lists in {0}: {1}", path, string.Join(", ", keys)));
                foreach (var key in keys)
                {
                    if (doc[key] is not JsonArray list) throw new InvalidDataException(Loc.Format("Expected a list in {0}.", key));
                    for (int i = 0; i < list.Count; i++)
                        if (!ValidOpeningRow(key, list[i], tags))
                            throw new InvalidDataException(Loc.Format("Check countries and terms in {0}, row {1}.", key, i + 1));
                    var name = ScenarioStartingHistory.ManifestKey(key);
                    if (list.Count == 0 && !manifest.ContainsKey(name)) continue;
                    if (list.Count == 0) manifest.Remove(name);
                    else manifest[name] = list.DeepClone();
                }
            }
        });
    }

    private static bool ValidOpeningRow(string key, JsonNode row, HashSet<string> tags)
    {
        static string Text(JsonNode node) => node is JsonValue value && value.TryGetValue<string>(out var s) ? s : "";
        bool DistinctCountries(IEnumerable<JsonNode> nodes, int min, int max = int.MaxValue)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in nodes)
            {
                var tag = Text(node);
                if (!tags.Contains(tag) || !seen.Add(tag)) return false;
            }
            return seen.Count >= min && seen.Count <= max;
        }

        if (key == "pacts") return row is JsonArray pair && DistinctCountries(pair, 2, 2);
        if (row is not JsonObject obj) return false;
        return key switch
        {
            "opening_wars" => DistinctCountries(new[] { obj["attacker"], obj["defender"] }, 2),
            "alliances" => obj["members"] is JsonArray members && DistinctCountries(members, 2),
            "truces" => obj["between"] is JsonArray sides && DistinctCountries(sides, 2, 2) &&
                (!obj.ContainsKey("days") || obj["days"] is JsonValue days && days.TryGetValue<int>(out var n) && n > 0),
            "guarantees" => obj["to"] is JsonArray targets && DistinctCountries(targets.Prepend(obj["by"]), 2),
            "subjects" => DistinctCountries(new[] { obj["overlord"], obj["subject"] }, 2) &&
                SubjectCatalog.Knows(Text(obj["type"])),
            _ => false
        };
    }
}
