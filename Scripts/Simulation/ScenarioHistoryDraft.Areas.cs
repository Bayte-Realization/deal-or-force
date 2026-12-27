using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioHistoryDraft
{
    public readonly record struct Region(string Id, string Name);
    public readonly record struct Residents(long? Population, float? Literacy, float? Urbanization);
    public readonly record struct Buildings(int Infrastructure, int CivilianIndustry);
    public readonly record struct Capital(string Name, float Latitude, float Longitude);
    public readonly record struct Area(Residents Residents, Buildings Buildings, Capital? Capital);
    public readonly record struct Location(string Tag, string State);

    // In earlier centuries the generator redistributes inherited populations
    // and a roster may supply the capital. Keep those data in the file editor.
    public bool CanEditRegions => (HistoryFolder == ScenarioHistory.BaseFolder || HistoryFolder == Id) &&
        string.IsNullOrEmpty(_source.Roster) && !_source.Flags.GetValueOrDefault(ScenarioWorld.InheritPopulationWeights);

    private Dictionary<string, Region> _stateNames;

    private static Dictionary<string, Region> StateNames()
    {
        var names = new Dictionary<string, Region>(StringComparer.OrdinalIgnoreCase);
        var aliases = new Dictionary<string, Region>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in WorldMapTables.StateRows)
        {
            var fields = row.Split('|');
            if (fields.Length < 4 || fields[3].Length < 4) continue;
            var id = ScenarioCatalog.Slug(fields[3]);
            if (names.ContainsKey(id)) id += "_" + fields[0];
            var region = new Region(id, fields[1]);
            names[id] = region;
            aliases.TryAdd(fields[3], region);
        }
        // HistoryDataLoader.RegionLookup gives ids priority over ISO aliases.
        foreach (var alias in aliases) names.TryAdd(alias.Key, alias.Value);
        return names;
    }

    public IReadOnlyList<Region> Regions(string country)
    {
        var tag = Tag(country);
        if (!CanEditRegions) return Array.Empty<Region>();
        _stateNames ??= StateNames();
        var rows = new List<Region>();
        foreach (var path in OrderedFiles("states").Where(path => IsGroup(path, tag)))
        foreach (var (key, node) in ReadDocument(path))
        {
            if (node is not JsonObject record || !record.ContainsKey("population")) continue;
            if (!_stateNames.TryGetValue(key, out var region)) continue;
            // Keep the author's exact key even when a mod names a state by ISO
            // rather than by the generated id. Only the displayed name is derived.
            rows.Add(new(key, region.Name));
        }
        return rows.DistinctBy(r => _stateNames[r.Id].Id).ToArray();
    }

    private static bool IsGroup(string path, string tag) =>
        string.Equals(Path.GetFileNameWithoutExtension(path), tag, StringComparison.OrdinalIgnoreCase);

    private void CheckLocation(Location place)
    {
        if (!CanEditRegions || Tag(place.Tag) != place.Tag) throw new InvalidDataException(Loc.Get("scenario.sheet.unknown"));
        if (!Regions(place.Tag).Any(item => item.Id == place.State))
            throw new InvalidDataException(Loc.Get("scenario.area.unknown"));
    }

    public Area ReadArea(Location place)
    {
        CheckLocation(place);
        var people = new Residents();
        var buildings = new Buildings();
        foreach (var path in StateLayers(place.Tag))
        foreach (var (key, node) in ReadDocument(path))
        {
            if (!MatchesState(key, place.State) || node is not JsonObject state) continue;
            people = ReadResidents(state, people);
            if (state["buildings"] is JsonObject levels) buildings = ReadBuildings(levels, buildings);
        }
        return new(people, buildings, ReadCapital(place.Tag));
    }

    private bool MatchesState(string key, string selected) =>
        _stateNames.TryGetValue(key, out var region) && region.Id == _stateNames[selected].Id;

    // Only the chosen country's stock document, the shared numbered tables
    // and authored overrides can contribute. A country's other 244 templates
    // stay on disk on mobile instead of being decoded on every selection.
    private IEnumerable<string> StateLayers(string tag) => OrderedFiles("states").Where(path =>
        IsGroup(path, tag) || _documents.ContainsKey(path) || char.IsDigit(Path.GetFileName(path)[0]));

    internal string RegionFile(Location place, bool capital)
    {
        var files = capital ? OrderedFiles("capitals") : StateLayers(place.Tag);
        return files.LastOrDefault(file => ReadDocument(file).Any(pair => pair.Value is JsonObject row &&
            (capital ? pair.Key.Equals(place.Tag, StringComparison.OrdinalIgnoreCase) :
                MatchesState(pair.Key, place.State) && (row.Count != 1 || !row.ContainsKey("resources")))));
    }

    private static Residents ReadResidents(JsonObject state, Residents prior)
    {
        var population = prior.Population;
        if (state["population"] is JsonValue count && count.TryGetValue<long>(out var people)) population = people;
        return new(population, Number(state["literacy"]) ?? prior.Literacy,
            Number(state["urbanization"]) ?? prior.Urbanization);
    }

    private static Buildings ReadBuildings(JsonObject source, Buildings prior)
    {
        var roads = prior.Infrastructure;
        var industry = prior.CivilianIndustry;
        foreach (var (key, field) in source)
        {
            if (field is not JsonValue data || !data.TryGetValue<int>(out var level)) continue;
            if (key.Equals("Infrastructure", StringComparison.OrdinalIgnoreCase)) roads = level;
            else if (key.Equals("CivilianIndustry", StringComparison.OrdinalIgnoreCase)) industry = level;
        }
        return new(roads, industry);
    }

    private Capital? ReadCapital(string tag)
    {
        Capital? current = null;
        foreach (var path in OrderedFiles("capitals"))
        foreach (var (key, node) in ReadDocument(path))
        {
            if (!key.Equals(tag, StringComparison.OrdinalIgnoreCase) || node is not JsonObject data) continue;
            if (data["remove"] is JsonValue flag && flag.TryGetValue<bool>(out var removed) && removed) { current = null; continue; }
            var name = Value(data["name"]);
            if (name.Length > 0 && Number(data["latitude"]) is { } y && Number(data["longitude"]) is { } x)
                current = new(name, y, x);
        }
        return current;
    }
}
