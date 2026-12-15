using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

namespace DealOrForce;

// Keep the scenario table within this view. Merging it into Loc would leave text
// behind when a subsequent game has a different set of eras or a mod overrides it.
internal sealed class ResearchHistoricalText
{
    private IReadOnlyList<string> _folders;
    private int _catalogRevision = -1, _languageRevision = -1;
    private readonly Dictionary<string, string> _prose = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TechnologyDefinition> _fallback = new(StringComparer.Ordinal);
    private readonly Dictionary<TechnologyDefinition, string> _facts = new();

    public void Refresh()
    {
        if (_catalogRevision == TechnologyCatalog.Revision && _languageRevision == Loc.Revision &&
            ReferenceEquals(_folders, ScenarioContent.Folders)) return;
        _prose.Clear();
        _facts.Clear();
        _fallback.Clear();
        _folders = ScenarioContent.Folders;
        if (_folders.Count != 0)
        {
            // Only suppress an English paragraph declared in the historical pack.
            // Literal text supplied by an unrelated mod stays visible.
            var known = new HashSet<string>(StringComparer.Ordinal);
            foreach (var folder in _folders)
            {
                ReadTable(folder, Loc.DefaultLanguage, (key, text) => known.Add(key));
                if (Loc.Language != Loc.DefaultLanguage && MechanicFeatures.ValidId(Loc.Language))
                    ReadTable(folder, Loc.Language, (key, text) => _prose[key] = text);
            }
            foreach (var tech in TechnologyCatalog.All)
            {
                string key = tech.Description;
                if (string.IsNullOrEmpty(key) || !known.Contains(key) || _prose.ContainsKey(key) ||
                    Loc.IsTranslated(key)) continue;
                _fallback[key] = tech;
            }
        }
        _catalogRevision = TechnologyCatalog.Revision;
        _languageRevision = Loc.Revision;
    }

    private static void ReadTable(string folder, string language, Action<string, string> item)
    {
        string path = Path.Combine(folder, "localization", language, "90_era_technologies.json");
        if (!File.Exists(path)) return;
        try
        {
            using var file = File.OpenRead(path);
            using var doc = JsonDocument.Parse(file, GameDataLoader.ForgivingJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
            foreach (var row in doc.RootElement.EnumerateObject())
                if (row.Value.ValueKind == JsonValueKind.String && row.Value.GetString() is { Length: > 0 } text)
                    item(row.Name, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Godot.GD.PushWarning($"[research] {path} — {ex.Message}");
        }
    }

    // Both full panels already show the effect list and clickable requirements.
    // Use just the era in their prose slot when a translation is missing.
    public string Body(TechnologyDefinition tech) => _fallback.ContainsKey(tech.Description)
        ? EraSets.NameOf(tech.Era) : Translate(tech.Description);

    public string Translate(string key)
    {
        if (string.IsNullOrEmpty(key)) return "";
        if (Loc.IsTranslated(key)) return Loc.Get(key);
        if (_prose.TryGetValue(key, out string text)) return text;
        if (!_fallback.TryGetValue(key, out var tech)) return Loc.Get(key);
        if (_facts.TryGetValue(tech, out var cached)) return cached;
        string prerequisites = tech.Requires.Count == 0 ? Loc.Get("None") :
            string.Join(", ", tech.Requires.Select(id => Loc.Get(TechnologyCatalog.Of(id)?.Name ?? id)));
        var lines = new List<string>
        {
            EraSets.NameOf(tech.Era),
            Loc.Format("Requires: {0}", prerequisites)
        };
        lines.AddRange(NationalModifiers.Lines(tech.Effects));
        return _facts[tech] = string.Join("\n", lines);
    }
}
