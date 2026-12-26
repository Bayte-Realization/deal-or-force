using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

/// <summary>
/// Author the opening with the same files the generator consumes. The map
/// editor's already deployed world snapshot is a separate workflow.
/// </summary>
public sealed class ScenarioHistoryDraft
{
    private readonly string _root;
    private readonly string _manifestPath;
    private readonly Dictionary<string, string> _baseline = new(StringComparer.Ordinal);
    private string _manifest;
    private string _savedName;
    private bool _savedNeutral;
    private readonly Dictionary<string, string> _documents = new(StringComparer.Ordinal);

    public string Id { get; }
    public string Name { get; set; }
    public bool NeutralStart { get; set; }
    public bool HasSavedVersion => _baseline.ContainsKey(_manifestPath);
    public bool Dirty => !HasSavedVersion || Name != _savedName || NeutralStart != _savedNeutral ||
        _documents.Any(pair => pair.Value != _baseline.GetValueOrDefault(pair.Key));
    public IReadOnlyCollection<string> Paths => _documents.Keys;
    public string Text(string path) => _documents[path];

    public void SetText(string path, string text)
    {
        if (!_documents.ContainsKey(path)) throw new InvalidDataException(Loc.Get("Choose a history file from this scenario."));
        _documents[path] = text ?? "";
    }

    private ScenarioHistoryDraft(string root, string id)
    {
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        Id = ScenarioHistorySource.Id(id);
        _manifestPath = $"scenarios/{Id}/scenario.json";
    }

    public static bool CanOpen(ScenarioEntry entry, string modRoot = null)
    {
        if (entry?.Manifest is not { } m || !string.IsNullOrEmpty(entry.WorldFile) ||
            string.IsNullOrWhiteSpace(entry.ManifestFile) || m.Worlds.Count != 0 ||
            m.StartingWars.Count > 0 || m.StartingAlliances.Count > 0 || m.StartingTruces.Count > 0 ||
            !string.IsNullOrWhiteSpace(m.StartingDiplomacyJson)) return false;
        if (m.WorkshopHistory is not null) return true;
        if (!m.IsGenerated && m.Id != ScenarioHistory.BaseScenarioId) return false;
        try
        {
            var file = Path.GetFullPath(entry.ManifestFile);
            var comparison = ScenarioHistorySource.FileComparison;
            if (string.Equals(file, ScenarioHistorySource.StockFile(entry.Id), comparison)) return true;
            // A hand-authored package without a stock reference can be edited in
            // place only. It may rely on a roster and content only it provides.
            return m.IsGenerated && m.EffectiveHistoryFolder == m.Id && !string.IsNullOrWhiteSpace(modRoot) &&
                string.Equals(ScenarioHistorySource.Package(file, m.Id),
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(modRoot)), comparison);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static ScenarioHistoryDraft Open(ScenarioEntry entry, string modRoot, string copyId)
    {
        if (!CanOpen(entry, modRoot) || string.IsNullOrWhiteSpace(modRoot))
            throw new InvalidDataException(Loc.Get("scenario.source.unsupported"));
        var file = Path.GetFullPath(entry.ManifestFile);
        var sourceRoot = ScenarioHistorySource.Package(file, entry.Id);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modRoot));
        ContentWorkbench.RejectLinks(root);
        var comparison = ScenarioHistorySource.FileComparison;
        var installed = ScenarioHistorySource.StockFile(entry.Id);
        var stock = string.Equals(file, installed, comparison);
        var local = !stock && string.Equals(root, sourceRoot, comparison);
        var stockRoot = Path.TrimEndingDirectorySeparator(ScenarioWorld.PackageOf(Path.GetDirectoryName(installed)));
        if (string.Equals(root, stockRoot, comparison) || root.StartsWith(stockRoot + Path.DirectorySeparatorChar, comparison))
            throw new InvalidDataException(Loc.Get("scenario.source.unsupported"));

        var raw = File.ReadAllText(file);
        var metadata = ScenarioJsonFields.Object(raw);
        if (!ScenarioManifestLoader.TryParseJson(raw, file, out var source, out var errors) ||
            source.Id != entry.Id || source.World.Length != 0 || source.Worlds.Count != 0 ||
            source.StartingWars.Count > 0 || source.StartingAlliances.Count > 0 || source.StartingTruces.Count > 0 ||
            !string.IsNullOrWhiteSpace(source.StartingDiplomacyJson) || ScenarioStartingHistory.Enabled(metadata))
            throw new InvalidDataException(Loc.Get("scenario.source.unsupported") + " " + string.Join(" ", errors));
        if (source.WorkshopHistory is { } profile) profile.Bind(source, file);
        else if (!stock && (!local || !source.IsGenerated || source.EffectiveHistoryFolder != source.Id))
            throw new InvalidDataException(Loc.Get("scenario.source.unsupported"));

        var id = local ? entry.Id : copyId;
        var draft = new ScenarioHistoryDraft(root, id);
        var sourceFolder = stock ? source.EffectiveHistoryFolder : entry.Id;
        if (stock && source.Id == ScenarioHistory.BaseScenarioId) sourceFolder = ScenarioHistory.BaseFolder;
        var originals = ScenarioHistorySource.Enumerate(sourceRoot, sourceFolder);
        if (originals.Count == 0) throw new InvalidDataException(Loc.Get("scenario.source.unsupported"));
        foreach (var category in ScenarioHistorySource.Categories)
        foreach (var (key, path) in originals.Where(pair => pair.Key.StartsWith(category + "/", StringComparison.Ordinal)))
        {
            var relative = ScenarioHistorySource.Relative(id, key);
            var text = File.ReadAllText(path);
            draft._documents[relative] = text;
            if (local) draft._baseline[relative] = text;
        }

        draft.Name = draft._savedName = source.Name;
        draft.NeutralStart = draft._savedNeutral = source.NeutralStart;
        draft._manifest = raw;
        if (local) draft._baseline[draft._manifestPath] = raw;
        else
        {
            if (File.Exists(ScenarioHistorySource.StockFile(id)))
                throw new InvalidDataException(Loc.Get("scenario.source.exists"));
            var fields = new JsonObject { ["id"] = id };
            if (stock)
            {
                fields["generated_world"] = true;
                fields["history"] = sourceFolder;
                fields[ScenarioHistorySource.Marker] = new JsonObject
                {
                    ["stock"] = source.Id,
                    ["files"] = JsonSerializer.SerializeToNode(originals.Keys)
                };
            }
            draft._manifest = ScenarioJsonFields.Set(raw, fields);
            draft.Name = Loc.Format("scenario.source.copy_fmt", Loc.Get(source.Name));
        }
        return draft;
    }

    public void ValidateDocument(string path)
    {
        if (!_documents.TryGetValue(path, out var raw))
            throw new InvalidDataException(Loc.Get("Choose a history file from this scenario."));
        ValidateText(path, raw);
    }

    internal static void ValidateText(string path, string raw, HashSet<(string Key, string A, string B)> seen = null)
    {
        try
        {
            var json = StructuredData.ToJson(path, raw);
            var obj = ScenarioJsonFields.Object(json);
            seen ??= new();
            foreach (var (key, node) in obj)
            {
                if (key is not ("pacts" or "alliances" or "guarantees" or "subjects" or "organizations" or
                    "rivalries" or "friendships" or "arrangements" or "factions" or "tensions" or "sponsorships" or "opening_wars"))
                    continue;
                if (node is not JsonArray list) throw new InvalidDataException(Loc.Format("Expected a list in {0}.", key));
                for (var i = 0; i < list.Count; i++)
                {
                    if (!ValidRow(key, list[i]))
                        throw new InvalidDataException(Loc.Format("Check countries and terms in {0}, row {1}.", key, i + 1));
                    // The native opening-war reader deploys every row. Do not
                    // let a copied file seed a second war between the same pair.
                    if (key is not ("pacts" or "opening_wars")) continue;
                    var row = list[i]!;
                    var a = (key == "pacts" ? row[0] : row["attacker"])!.GetValue<string>().Trim().ToUpperInvariant();
                    var b = (key == "pacts" ? row[1] : row["defender"])!.GetValue<string>().Trim().ToUpperInvariant();
                    if (string.CompareOrdinal(a, b) > 0) (a, b) = (b, a);
                    if (!seen.Add((key, a, b)))
                        throw new InvalidDataException(Loc.Format("scenario.source.duplicate_fmt", key, i + 1, a, b));
                }
            }
            if (obj.ContainsKey("factions"))
            {
                var errors = new List<string>();
                Factions.Merge(new List<FactionDefinition>(), json, errors);
                if (errors.Count != 0) throw new InvalidDataException(errors[0]);
            }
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

    private static bool ValidRow(string key, JsonNode row)
    {
        static string Text(JsonNode node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text.Trim() : "";
        static bool Tags(JsonNode node, int minimum, int maximum = int.MaxValue) =>
            node is JsonArray array && array.Count >= minimum && array.Count <= maximum &&
            array.All(v => Text(v).Length != 0);
        static bool Pair(JsonNode a, JsonNode b) => Text(a).Length != 0 && Text(b).Length != 0 &&
            !string.Equals(Text(a), Text(b), StringComparison.OrdinalIgnoreCase);
        static bool PairList(JsonNode node) => node is JsonArray { Count: 2 } pair && Pair(pair[0], pair[1]);
        if (key == "pacts") return PairList(row);
        if (row is not JsonObject record) return false;
        return key switch
        {
            "alliances" => Tags(record["members"], 2),
            "organizations" => Text(record["name"]).Length != 0 && Tags(record["members"], 1),
            "subjects" => Pair(record["overlord"], record["subject"]) && Text(record["type"]).Length > 0,
            "guarantees" => Text(record["by"]).Length != 0 && Tags(record["to"], 1),
            "rivalries" or "friendships" or "tensions" => PairList(record["between"]),
            "arrangements" => Pair(record["owner"], record["holder"]) &&
                (Text(record["region"]).Length > 0 || Tags(record["regions"], 1)),
            "sponsorships" => Pair(record["sponsor"], record["client"]) && PairList(record["war"]),
            "opening_wars" => Pair(record["attacker"], record["defender"]),
            "factions" => Pair(record["tag"], record["parent"]),
            _ => true
        };
    }

    private string ManifestText()
    {
        if (string.IsNullOrWhiteSpace(Name)) throw new InvalidDataException(Loc.Get("scenario.source.need_name"));
        var edits = new JsonObject();
        if (Name != _savedName) edits["name"] = Name.Trim();
        if (NeutralStart != _savedNeutral) edits["neutral_start"] = NeutralStart;
        var text = edits.Count == 0 ? _manifest : ScenarioJsonFields.Set(_manifest, edits);
        if (!ScenarioManifestLoader.TryParseJson(text, _manifestPath, out var parsed, out var errors) || parsed.Id != Id)
            throw new InvalidDataException(_manifestPath + " · " + string.Join(" ", errors));
        parsed.WorkshopHistory?.ValidateStock(parsed);
        return text;
    }

    public string Save()
    {
        var manifest = ManifestText();
        var target = ScenarioHistorySource.PathIn(_root, _manifestPath);
        var found = ScenarioHistorySource.Enumerate(_root, Id).Keys
            .Select(key => ScenarioHistorySource.Relative(Id, key)).ToHashSet(StringComparer.Ordinal);
        var folder = Path.GetDirectoryName(target)!;
        if (!HasSavedVersion && (found.Count != 0 || Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()))
            throw new InvalidDataException(Loc.Get("scenario.source.exists"));
        if (HasSavedVersion && !found.SetEquals(_documents.Keys))
            throw new InvalidDataException(Loc.Get("scenario.source.external"));

        // Check the whole opened set, but leave untouched files, their original
        // encoding and existing .bak files alone. WriteBatch rechecks each write.
        foreach (var (path, baseline) in _baseline)
        {
            var current = ScenarioHistorySource.PathIn(_root, path);
            if (!File.Exists(current) || File.ReadAllText(current) != baseline)
                throw new InvalidDataException(path + " · " + Loc.Get("scenario.source.external"));
        }
        var changes = new Dictionary<string, string>(StringComparer.Ordinal);
        var seen = new HashSet<(string Key, string A, string B)>();
        foreach (var (path, text) in _documents)
        {
            ValidateText(path, text, seen);
            if (text != _baseline.GetValueOrDefault(path)) changes.Add(path, text);
        }
        if (manifest != _baseline.GetValueOrDefault(_manifestPath)) changes.Add(_manifestPath, manifest);
        if (changes.Count != 0)
        {
            ContentWorkbench.EnsureMod(_root);
            ContentWorkbench.WriteBatch(_root, changes, changes.Keys.ToDictionary(k => k, k => _baseline.GetValueOrDefault(k)));
            foreach (var (key, value) in changes) _baseline[key] = value;
        }
        _manifest = manifest;
        _savedName = Name = Name.Trim();
        _savedNeutral = NeutralStart;
        ScenarioHistory.RegisterScenario(Id, Path.GetDirectoryName(target)!);
        return target;
    }
}
