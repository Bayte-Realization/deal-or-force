using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

/// <summary>
/// Edits the same history the generator reads. Stock details are lazy templates
/// until changed. An untouched template never becomes a private scenario file.
/// </summary>
public sealed partial class ScenarioHistoryDraft
{
    private readonly string _root;
    private readonly string _manifestPath;
    private readonly Dictionary<string, string> _baseline = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _documents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _templates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _originals = new(StringComparer.Ordinal);
    private string _manifest;
    private string _savedName;
    private string _savedPlayer;
    private bool _savedNeutral;
    private ScenarioManifest _source;
    private string _tableRoot;

    public string Id { get; }
    public bool NeutralStart { get; set; }
    public string PlayerCountry { get; private set; }
    public string HistoryFolder => _source.EffectiveHistoryFolder;
    internal string IdentityFolder => _source.HistoryInherits.GetValueOrDefault("identities", HistoryFolder);
    public bool HasSavedVersion => _baseline.ContainsKey(_manifestPath);
    public bool Dirty => !HasSavedVersion || TextsChanged || NeutralStart != _savedNeutral ||
        PlayerCountry != _savedPlayer || _documents.Any(pair => pair.Value != _baseline.GetValueOrDefault(pair.Key));
    public IReadOnlyCollection<string> Paths => _documents.Keys;
    public IEnumerable<string> BrowsePaths => _documents.Keys.Union(_templates.Keys, StringComparer.OrdinalIgnoreCase);
    public bool IsInherited(string path) => _templates.ContainsKey(path) && !_documents.ContainsKey(path);

    private ScenarioHistoryDraft(string root, string id)
    {
        _root = Normalized(root);
        Id = ScenarioHistorySource.Id(id);
        _manifestPath = $"scenarios/{Id}/scenario.json";
    }

    private static InvalidDataException UnknownFile() =>
        new(Loc.Get("Choose a history file from this scenario."));

    public string Text(string path)
    {
        if (_documents.TryGetValue(path, out var raw)) return raw;
        if (_originals.TryGetValue(path, out raw)) return raw;
        if (!_templates.TryGetValue(path, out var source)) throw UnknownFile();
        ContentWorkbench.RejectLinks(source);
        return _originals[path] = File.ReadAllText(source);
    }

    public void SetText(string path, string text)
    {
        if (Text(path) == text) return;
        if (ScenarioHistorySource.IsTable(path)) ClearBorders();
        if (path.StartsWith("history/states/", StringComparison.Ordinal) ||
            path.StartsWith("history/capitals/", StringComparison.Ordinal)) ClearSteps();
        if (_originals.TryGetValue(path, out var original) && text == original && !_baseline.ContainsKey(path))
            _documents.Remove(path);
        else _documents[path] = text ?? "";
    }

    public void ValidateDocument(string path) => ValidateText(path, Text(path));

    private string ManifestText()
    {
        if (string.IsNullOrWhiteSpace(Name)) throw new InvalidDataException(Loc.Get("scenario.source.need_name"));
        var edits = new JsonObject();
        SetCaptionKeys(edits);
        if (NeutralStart != _savedNeutral) edits["neutral_start"] = NeutralStart;
        if (PlayerCountry != _savedPlayer) edits["player_country"] = PlayerCountry;
        var text = edits.Count == 0 ? _manifest : ScenarioJsonFields.Set(_manifest, edits);
        text = RequireEditedFiles(text);
        if (!ScenarioManifestLoader.TryParseJson(text, _manifestPath, out var parsed, out var errors) || parsed.Id != Id)
            throw new InvalidDataException(_manifestPath + " · " + string.Join(" ", errors));
        parsed.WorkshopHistory?.ValidateStock(parsed);
        return text;
    }

    private string RequireEditedFiles(string text)
    {
        var marker = ScenarioHistorySource.Marker;
        if (ScenarioJsonFields.Object(text)[marker]?["files"] is not JsonArray list) return text;
        var required = list.Select(p => p!.GetValue<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = _documents.Keys.Where(p => !_baseline.ContainsKey(p))
            .Select(Key).Where(key => !required.Contains(key)).Order(StringComparer.Ordinal).ToArray();
        if (added.Length == 0) return text;
        return ScenarioJsonFields.EditObject(text, marker, profile =>
            ScenarioJsonFields.Append(profile, "files", added.Select(key => JsonSerializer.SerializeToNode(key))));
    }

    private static string Key(string relative)
    {
        var parts = relative.Split('/');
        return parts[1] + "/" + string.Join('/', parts[3..]);
    }

    private void CheckTarget(string target)
    {
        var found = ScenarioHistorySource.Enumerate(_root, Id).Keys
            .Select(key => ScenarioHistorySource.Relative(Id, key)).ToHashSet(StringComparer.Ordinal);
        var folder = Path.GetDirectoryName(target)!;
        if (!HasSavedVersion)
        {
            if (found.Count != 0 || Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
                throw new InvalidDataException(Loc.Get("scenario.source.exists"));
            return;
        }
        if (!found.SetEquals(_baseline.Keys.Where(k => _documents.ContainsKey(k))))
            throw new InvalidDataException(Loc.Get("scenario.source.external"));
    }

    private void CheckBaselines()
    {
        foreach (var (path, baseline) in _baseline)
            CheckVersion(ScenarioHistorySource.PathIn(_root, path), path, baseline);
        foreach (var (path, original) in _originals)
            if (_documents.ContainsKey(path) && !_baseline.ContainsKey(path))
                CheckVersion(_templates[path], path, original);
    }

    private static void CheckVersion(string file, string display, string expected)
    {
        ContentWorkbench.RejectLinks(file);
        if (!File.Exists(file) || File.ReadAllText(file) != expected)
            throw new InvalidDataException(display + " · " + Loc.Get("scenario.source.external"));
    }

    private Dictionary<string, string> Changes(string manifest)
    {
        var changes = new Dictionary<string, string>(StringComparer.Ordinal);
        var seen = new HashSet<(string Key, string A, string B)>();
        foreach (var (path, text) in _documents)
        {
            ValidateText(path, text, seen);
            if (text != _baseline.GetValueOrDefault(path)) changes.Add(path, text);
        }
        StageCaptions(changes);
        StageNative(changes);
        if (manifest != _baseline.GetValueOrDefault(_manifestPath)) changes.Add(_manifestPath, manifest);
        return changes;
    }

    public string Save()
    {
        var manifest = ManifestText();
        var target = ScenarioHistorySource.PathIn(_root, _manifestPath);
        CheckTarget(target);
        CheckBaselines();
        var changes = Changes(manifest);
        if (changes.Count != 0)
        {
            ContentWorkbench.EnsureMod(_root);
            ContentWorkbench.WriteBatch(_root, changes, changes.Keys.ToDictionary(k => k, k => _baseline.GetValueOrDefault(k)));
            foreach (var (key, value) in changes) _baseline[key] = value;
            AcceptNative(changes);
        }
        _manifest = manifest;
        AcceptCaptions();
        ClearSteps();
        _borders.Clear();
        _borderCursor = 0;
        _savedName = Name = Name.Trim();
        _savedNeutral = NeutralStart;
        _savedPlayer = PlayerCountry;
        ScenarioHistory.RegisterScenario(Id, Path.GetDirectoryName(target)!);
        return target;
    }
}
