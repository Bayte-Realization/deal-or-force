using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>Presentation only. Map and menu readers never modify the city or language catalogues.</summary>
internal sealed class HistoricalMapLettering
{
    internal readonly record struct Rule(int City, string Key, int After, int Before, string Era,
        string From, string Until, string Ideology)
    {
        internal string Region { get; init; }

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
        var target = parts[0];
        if (target.StartsWith("region:", StringComparison.Ordinal))
        {
            // A region may be divided. Do not silently drop a city-only owner test.
            var id = target["region:".Length..];
            if (ideology != null || !MechanicFeatures.ValidId(id)) return false;
            rule = new(-1, parts[1], after.Value, before.Value, era, from, until, null) { Region = id };
            return true;
        }
        int index = CityCatalog.IndexOf(target);
        if (index < 0) return false;
        rule = new(index, parts[1], after.Value, before.Value, era, from, until, ideology);
        return true;
    }

    private readonly Dictionary<string, string> _translations = new(StringComparer.Ordinal);
    private readonly List<Rule> _rules = new();
    private readonly List<(Rule Rule, string Name)> _localized = new();
    private readonly Dictionary<int, string> _captions = new();
    private readonly Dictionary<int, string> _pending = new();
    private readonly Dictionary<string, string> _regions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _nextRegions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _baseNames = new(StringComparer.Ordinal);
    private IReadOnlyList<string> _folders;
    private IReadOnlyList<CityDefinition> _cities;
    private int _revision = -1;
    private string _language;
    private string _historyKey;
    private string _modSignature;

    internal string Caption(int index) => _captions.GetValueOrDefault(index);

    internal string RegionName(ScenarioState state)
    {
        if (state.Id == null || !_regions.TryGetValue(state.Id, out var label)) return state.DisplayName;
        return _baseNames.TryGetValue(state.Id, out var original) && original != state.Name
            ? state.DisplayName : label;
    }

    // A menu can open before the globe exists. Reuse its rule files on this thread,
    // but re-evaluate the live date and ownership even when the game is paused.
    [ThreadStatic] private static HistoricalMapLettering _menu;

    // The short Cold War clock also has a ladder. Each pack opts in separately
    // through its dated rows and translations, including custom scenarios.
    internal static HistoricalMapLettering ForMenu(Campaign c)
    {
        if (c?.HistoricalEra is null || c.ScenarioMeta?.TotalConversion == true)
            return null;
        var names = _menu ??= new HistoricalMapLettering();
        names.Refresh(c, CityCatalog.All, null);
        return names;
    }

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

    private void AddTranslation(Rule rule, string prefix)
    {
        // A specific historical form beats the mod's general name, which beats the era pack.
        // Do not look up unqualified keys such as "Kuybyshev" in the global table (a reservoir).
        var text = Loc.TextIn(_language, $"{prefix}.historical.{rule.Key}");
        if (text == null && Loc.TryNameOverride($"{prefix}.name", out _)) return;
        text ??= _translations.GetValueOrDefault(rule.Key);
        if (!string.IsNullOrWhiteSpace(text)) _localized.Add((rule, text));
    }

    private void Localize(Rule rule)
    {
        if (rule.Region is { } id)
        {
            if (Loc.TextIn("english", $"region.{id}.name") is { } original) _baseNames[id] = original;
            AddTranslation(rule, $"region.{id}");
            return;
        }
        if ((uint)rule.City >= (uint)_cities.Count) return;
        var city = _cities[rule.City];
        // A replacement in map_data/cities keeps the mod's name.
        if (Loc.TextIn("english", $"city.{city.Id}.name") is { } canonical && canonical != city.Name) return;
        AddTranslation(rule, $"city.{city.Id}");
    }

    private void ReadCatalog(IReadOnlyList<CityDefinition> cities)
    {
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
            _baseNames.Clear();
            foreach (var rule in _rules) Localize(rule);
            _revision = Loc.Revision;
            _historyKey = ScenarioHistory.Key;
            _modSignature = ModOverlayPolicy.ContentSignature;
        }
    }

    private string OwnerIdeology(Campaign c, int index, CityCatalog.MapAnchor[] anchors)
    {
        if (c.ProvinceMap is not { } map) return null;
        var city = _cities[index];
        int p = anchors is null
            ? CityCatalog.AnchorOnLand(map, city.Latitude, city.Longitude).ProvinceId
            : anchors[index].ProvinceId;
        if (p <= 0 || p >= map.ProvinceToNation.Length || map.ProvinceToNation[p] <= 0) return null;
        return c.NationByMapIndex(map.ProvinceToNation[p])?.Ideology;
    }

    // Only a few bounded rules are active. Ownership and ideology can change
    // without advancing the calendar, so read those at the fenced city refresh.
    internal bool Refresh(Campaign c, IReadOnlyList<CityDefinition> cities, CityCatalog.MapAnchor[] anchors)
    {
        if (c?.HistoricalEra is not { } era || c.ScenarioMeta?.TotalConversion == true)
        {
            bool hadNames = _captions.Count != 0 || _regions.Count != 0;
            _regions.Clear();
            _captions.Clear();
            return hadNames;
        }
        ReadCatalog(cities);
        var ladder = EraSets.LadderOf(c.ScenarioMeta?.EraSet);
        _pending.Clear();
        _nextRegions.Clear();
        foreach (var (rule, text) in _localized)
        {
            if (rule.Region is { } region)
            {
                if (rule.Matches(c.Date.Year, era.Id, ladder, null)) _nextRegions[region] = text;
                continue;
            }
            if (anchors != null && rule.City >= anchors.Length) continue;
            var ideology = rule.Ideology == null ? null : OwnerIdeology(c, rule.City, anchors);
            if (rule.Matches(c.Date.Year, era.Id, ladder, ideology)) _pending[rule.City] = text;
        }
        // Both views must be updated, even if the first one changed.
        bool changed = Publish(_captions, _pending);
        return Publish(_regions, _nextRegions) || changed;
    }

    private static bool Publish<TKey>(Dictionary<TKey, string> current, Dictionary<TKey, string> next)
    {
        bool changed = current.Count != next.Count;
        foreach (var (index, value) in next)
            if (current.GetValueOrDefault(index) != value) changed = true;
        if (!changed) return false;
        current.Clear();
        foreach (var (index, value) in next) current.Add(index, value);
        return true;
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
