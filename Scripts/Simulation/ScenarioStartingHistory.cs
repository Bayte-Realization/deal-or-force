using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

/// <summary>Opening diplomacy uses the game's history keys and a scenario-specific folder.
/// The application path is the same as for legacy inline starting_* lists, including their order.</summary>
internal sealed class ScenarioStartingHistory
{
    internal const string Switch = "starting_history";
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    private static readonly string[] Diplomacy = { "alliances", "truces", "pacts", "guarantees", "subjects" };
    private static readonly string[] Wars = { "opening_wars" };
    private readonly Dictionary<string, string> _sources = new(StringComparer.Ordinal);

    internal static IEnumerable<(string Path, string[] Keys)> Files(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 96 ||
            id.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_' && c != '-'))
            throw new InvalidDataException("Invalid scenario history folder.");
        yield return ($"history/diplomacy/{id}/00_pacts.json", Diplomacy);
        yield return ($"history/conflicts/{id}/05_opening_wars.json", Wars);
    }

    internal static string ManifestKey(string key) => key == "opening_wars" ? "starting_wars" : "starting_" + key;
    internal static bool Enabled(JsonObject manifest) =>
        manifest[Switch] is JsonValue value && value.TryGetValue<bool>(out var on) && on;

    internal static string Expand(string json, string file)
    {
        if (!json.Contains(Switch, StringComparison.Ordinal)) return json;
        var metadata = JsonNode.Parse(json, documentOptions: GameDataLoader.ForgivingJson) as JsonObject;
        if (metadata is null || !Enabled(metadata)) return json;
        Read(metadata, file);
        return metadata.ToJsonString();
    }

    internal static ScenarioStartingHistory Read(JsonObject metadata, string file)
    {
        if (!Enabled(metadata)) return null;
        var id = metadata["id"]?.GetValue<string>();
        var dir = new FileInfo(file).Directory;
        if (dir?.Parent?.Parent is null || !string.Equals(dir.Name, id, StringComparison.Ordinal) ||
            !string.Equals(dir.Parent.Name, "scenarios", StringComparison.Ordinal))
            throw new InvalidDataException("Split history requires scenarios/<id>/scenario.json.");
        var history = new ScenarioStartingHistory();
        foreach (var (relative, keys) in Files(id))
        {
            var path = ScenarioLibrary.SafePath(dir.Parent.Parent.FullName, relative);
            ContentWorkbench.RejectLinks(path);
            var text = File.ReadAllText(path);
            var doc = Parse(text, relative);
            history._sources.Add(relative, text);
            foreach (var key in keys)
            {
                var name = ManifestKey(key);
                if (metadata.ContainsKey(name))
                    throw new InvalidDataException($"Ambiguous opening data. Move {name} into {relative}.");
                if (!doc.TryGetPropertyValue(key, out var array)) continue;
                if (array is not JsonArray) throw new InvalidDataException($"{relative}: expected an array for {key}.");
                if (array.AsArray().Count > 0) metadata[name] = array.DeepClone();
            }
        }
        return history;
    }

    private static JsonObject Parse(string text, string path)
    {
        try
        {
            return ScenarioJsonFields.Object(text);
        }
        catch (JsonException ex) { throw new InvalidDataException($"{path}: {ex.Message}", ex); }
    }

    // Stage a new baseline. Until the entire batch has committed, the editor must
    // compare against the original files, including on a second attempt after an error.
    internal static ScenarioStartingHistory Stage(string id, JsonObject manifest, ScenarioStartingHistory prior,
        Dictionary<string, string> writes, Dictionary<string, string> expected, bool detached = false)
    {
        var next = new ScenarioStartingHistory();
        manifest[Switch] = true;
        foreach (var (path, keys) in Files(id))
        {
            var baseline = detached ? null : prior?._sources.GetValueOrDefault(path);
            var source = baseline ?? prior?._sources.FirstOrDefault(pair =>
                Path.GetFileName(pair.Key) == Path.GetFileName(path)).Value;
            var doc = source is null ? new JsonObject() : Parse(source, path);
            var edits = new JsonObject();
            foreach (var key in keys)
            {
                var name = ManifestKey(key);
                var values = manifest[name] as JsonArray ?? new JsonArray();
                if (source is null || doc.ContainsKey(key) || values.Count > 0)
                    edits[key] = values.DeepClone();
                manifest.Remove(name);
            }
            // A change elsewhere in the draft does not strip comments, spacing or
            // extension properties from a hand-edited history document.
            writes[path] = source is null ? edits.ToJsonString(Pretty) : ScenarioJsonFields.Set(source, edits);
            expected[path] = baseline;
            next._sources[path] = writes[path];
        }
        return next;
    }
}
