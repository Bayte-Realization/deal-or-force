using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>Presentation only. Local to one map, never merged into the city or language catalogues.</summary>
internal sealed class HistoricalMapLettering
{
    internal readonly record struct Rule(int City, string Key, int After, int Before, string Era,
        string From, string Until, string Ideology)
    {
        internal bool Matches(int year, string era, IReadOnlyList<string> ladder, string ideology)
        {
            if (year <= After || year >= Before || (Era != null && era != Era) ||
                (Ideology != null && ideology != Ideology)) return false;
            int current = EraSets.IndexOf(ladder, era);
            int start = From == null ? 0 : EraSets.IndexOf(ladder, From);
            int end = Until == null ? ladder?.Count ?? -1 : EraSets.IndexOf(ladder, Until);
            return start >= 0 && current >= start && current < end;
        }
    }

    // An upper era bound alone would put industrial cities on a 1619 map.
    // Only audited rows with both calendar bounds can change a label. Reject
    // unknown conditions rather than silently dropping a mod's restriction.
    internal static bool TryRule(string line, out Rule rule)
    {
        rule = default;
        if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) return false;
        var parts = line.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 3 || parts[1].Length == 0) return false;
        int? after = null, before = null;
        string era = null, from = null, until = null, ideology = null;
        foreach (var clause in parts[2].Split(';', StringSplitOptions.TrimEntries))
        {
            int split = clause.IndexOf('=');
            if (split <= 0 || split == clause.Length - 1) return false;
            var value = clause[(split + 1)..];
            switch (clause[..split])
            {
                case "year_after" when after is null && int.TryParse(value, out var low): after = low; break;
                case "year_before" when before is null && int.TryParse(value, out var high): before = high; break;
                case "era" when era == null: era = value; break;
                case "from_era" when from == null: from = value; break;
                case "until_era" when until == null: until = value; break;
                case "owner_ideology" when ideology == null: ideology = value; break;
                default: return false;
            }
        }
        if (!after.HasValue || !before.HasValue || after.Value >= before.Value) return false;
        int index = CityCatalog.IndexOf(parts[0]);
        if (index < 0) return false;
        rule = new(index, parts[1], after.Value, before.Value, era, from, until, ideology);
        return true;
    }

    private readonly Dictionary<string, string> _translations = new(StringComparer.Ordinal);
    private readonly List<Rule> _rules = new();
    private readonly List<(Rule Rule, string Name)> _localized = new();
    private readonly Dictionary<int, string> _captions = new();
    private readonly Dictionary<int, string> _pending = new();
    private IReadOnlyList<string> _folders;
    private IReadOnlyList<CityDefinition> _cities;
    private int _revision = -1;
    private string _language;
    private string _historyKey;
    private string _modSignature;

    internal string Caption(int index) => _captions.GetValueOrDefault(index);

    private void ReadPack(string folder)
    {
        if (!MechanicFeatures.ValidId(_language)) return;
        var file = Path.Combine(folder, "localization", _language, "91_historical_city_names.json");
        if (!File.Exists(file)) return;
        try
        {
            using var stream = File.OpenRead(file);
            using var document = JsonDocument.Parse(stream, GameDataLoader.ForgivingJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return;
            foreach (var entry in document.RootElement.EnumerateObject())
                if (entry.Value.ValueKind == JsonValueKind.String && entry.Value.GetString() is { Length: > 0 } text)
                    _translations[entry.Name] = text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { System.Diagnostics.Debug.WriteLine(ex.Message); }
    }

    private void ReadRules(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        try
        {
            foreach (var line in File.ReadLines(path))
                if (TryRule(line, out var rule)) _rules.Add(rule);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { System.Diagnostics.Debug.WriteLine(ex.Message); }
    }

    // Only a few bounded rules are active. Ownership and ideology can change
    // without advancing the calendar, so read those at the fenced city refresh.
    internal bool Refresh(Campaign c, IReadOnlyList<CityDefinition> cities, CityCatalog.MapAnchor[] anchors)
    {
        if (c?.HistoricalEra is not { Continuous: true } era || c.ScenarioMeta?.TotalConversion == true)
        {
            bool hadNames = _captions.Count != 0;
            _captions.Clear();
            return hadNames;
        }
        if (!ReferenceEquals(_folders, ScenarioContent.Folders) || !ReferenceEquals(_cities, cities) ||
            _revision != Loc.Revision || _language != Loc.Language ||
            _historyKey != ScenarioHistory.Key || _modSignature != ModOverlayPolicy.ContentSignature)
        {
            _folders = ScenarioContent.Folders;
            _cities = cities;
            _language = Loc.Language;
            _rules.Clear();
            _translations.Clear();
            ReadRules(GameDataLoader.FindDataFile("history", "cities", "names.csv"));
            foreach (var folder in _folders)
            {
                ReadRules(Path.Combine(folder, "history", "cities", "names.csv"));
                ReadPack(folder);
            }
            if (!string.IsNullOrEmpty(ScenarioHistory.Root))
                ReadRules(Path.Combine(ScenarioHistory.Root, "history", "cities", "names.csv"));
            _localized.Clear();
            foreach (var rule in _rules)
            {
                if ((uint)rule.City >= (uint)cities.Count) continue;
                var city = cities[rule.City];
                // A mod that gave the city its own name has precedence over the base game's spelling.
                if (Loc.TextIn("english", $"city.{city.Id}.name") is { } canonical && canonical != city.Name) continue;
                // The unqualified "Kuybyshev" is a reservoir in the regular localization table.
                // Mods can override this city only, without changing either the reservoir or the era pack.
                var text = Loc.TextIn(_language, $"city.{city.Id}.historical.{rule.Key}") ??
                           _translations.GetValueOrDefault(rule.Key);
                if (!string.IsNullOrWhiteSpace(text)) _localized.Add((rule, text));
            }
            _revision = Loc.Revision;
            _historyKey = ScenarioHistory.Key;
            _modSignature = ModOverlayPolicy.ContentSignature;
        }
        var ladder = EraSets.LadderOf(c.ScenarioMeta?.EraSet);
        _pending.Clear();
        foreach (var (rule, text) in _localized)
        {
            if (rule.City >= anchors.Length) continue;
            string ideology = null;
            if (rule.Ideology != null && c.ProvinceMap is { } map)
            {
                var p = anchors[rule.City].ProvinceId;
                if (p > 0 && p < map.ProvinceToNation.Length && map.ProvinceToNation[p] > 0)
                    ideology = c.NationByMapIndex(map.ProvinceToNation[p])?.Ideology;
            }
            if (rule.Matches(c.Date.Year, era.Id, ladder, ideology)) _pending[rule.City] = text;
        }
        bool changed = _captions.Count != _pending.Count;
        foreach (var (index, value) in _pending)
            if (_captions.GetValueOrDefault(index) != value) changed = true;
        if (changed)
        {
            _captions.Clear();
            foreach (var (index, value) in _pending) _captions.Add(index, value);
        }
        return changed;
    }

    internal static void CollectDivided(Campaign c, HashSet<int> divided)
    {
        divided.Clear();
        if (c?.HistoricalEra is not { Continuous: true, Id: "confessional" or "absolutism" or "revolutions" } ||
            c.ScenarioMeta?.TotalConversion == true) return;
        foreach (var part in c.States)
            if (part.ParentMapIndex > 0 && c.StateByMapIndex(part.ParentMapIndex) is { } parent &&
                parent.NationMapIndex != part.NationMapIndex)
                divided.Add(part.ParentMapIndex);
    }
}
