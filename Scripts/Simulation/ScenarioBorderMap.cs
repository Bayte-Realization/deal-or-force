using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static DealOrForce.Simulation.ScenarioHistorySource;
using Country = DealOrForce.Simulation.ScenarioMapDraft.Country;
using Entry = DealOrForce.Simulation.ProvinceOwnership.Entry;

namespace DealOrForce.Simulation;

/// <summary>
/// A detached view of the opening political tables. No campaign, worker,
/// active-map switch or global ProvinceOwnership.Merge is involved.
/// </summary>
internal sealed class ScenarioBorderMap
{
    internal readonly record struct Position(string Owner, string Controller);
    internal sealed record Input(string Scenario, string Map, int Revision, string[] Packages,
        ProvinceTable[] Layers, string ManagedPath, string ManagedText,
        ScenarioWorldBuilder.RosterRow[] Roster = null, bool Authoritative = false, string Period = "");

    private readonly Dictionary<string, int> _indices = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<int> _authored = new();
    private readonly Position[] _original;
    private readonly Position[] _rows;
    private readonly int[] _owner;
    private readonly int[] _controller;
    internal string Scenario { get; }
    internal int Revision { get; }
    internal string MapId => Surface.MapId;
    internal string ManagedPath { get; }
    internal string ManagedText { get; private set; }
    internal ScenarioMapSurface Surface { get; }
    internal Country[] Countries { get; }
    internal int OwnerAt(int province, bool control = false) => (control ? _controller : _owner)[province];
    internal bool IsLand(int province) => province > 0 && province < _rows.Length && !Surface.WaterByProvince[province];
    internal bool IsAuthored(int province) => _authored.Contains(province);
    internal Position Read(int province) => IsLand(province) ? _rows[province] :
        throw new InvalidDataException(Loc.Get("scenario.border.pick_land"));

    internal ScenarioBorderMap(Input input)
    {
        Scenario = input.Scenario;
        Revision = input.Revision;
        ManagedPath = input.ManagedPath;
        Surface = ScenarioMapSurface.FromGrid(MapProvinceGrid.Load(input.Map));
        Countries = input.Roster is null ? Palette().ToArray() : HistoricalPalette(input.Roster);
        foreach (var country in Countries) _indices.TryAdd(country.Tag, country.MapIndex);
        _original = new Position[Surface.ProvinceCount + 1];
        _rows = new Position[_original.Length];
        _owner = new int[_original.Length];
        _controller = new int[_original.Length];
        ReadBase(input);
        if (input.Roster is not null) RemapBase(input);
        foreach (var layer in input.Layers) ReadLayer(layer, IsOriginalHistory(input, layer));
        if (!_original.Any(row => row.Owner is not null))
            throw new InvalidDataException(Loc.Get("scenario.border.no_table"));
        Apply(input.ManagedText);
    }

    private static Country[] HistoricalPalette(ScenarioWorldBuilder.RosterRow[] roster) =>
        roster.Select((row, i) => new Country(i + 1, row.Tag, row.Name,
            row.Color.Length > 0 ? row.Color : "#808080")).ToArray();

    private void RemapBase(Input input)
    {
        var fallback = input.Authoritative ? "UNORG" : CountryMerges.Nobody;
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var country in input.Roster)
        {
            tags[country.Tag] = country.Tag;
            foreach (var old in country.Merges) tags[old] = country.Tag;
        }
        for (var p = 1; p < _original.Length; ++p)
        {
            if (!IsLand(p)) continue;
            var old = _original[p];
            var owner = tags.GetValueOrDefault(old.Owner, fallback);
            var held = owner == fallback ? owner : tags.GetValueOrDefault(old.Controller, owner);
            _original[p] = new(owner, held);
        }
    }

    // The distributed historical baseline can be covered by a transferred
    // brush stroke. Keep the protection for every file the author changed.
    private static string InstalledTable(Input input, string key)
    {
        var installed = GameDataLoader.DataFolder("history", "provinces");
        return PathIn(installed, ScenarioHistorySource.Id(input.Period) + "/" + key["provinces/".Length..]);
    }

    private static bool IsOriginalHistory(Input input, ProvinceTable layer)
    {
        if (input.Roster is null || string.IsNullOrEmpty(input.Period)) return false;
        var file = InstalledTable(input, layer.Key);
        return File.Exists(file) && File.ReadAllText(file) == layer.Value;
    }

    private static IEnumerable<Country> Palette()
    {
        var merged = CountryMerges.GroundByMapIndex();
        foreach (var row in WorldMapTables.CountryRows)
        {
            var fields = row.Split('|');
            if (fields.Length < 10 || !int.TryParse(fields[0], out var index) || merged.ContainsKey(index)) continue;
            var tag = ScenarioCatalog.CountryTag(fields);
            _ = int.TryParse(fields[7], out var hue);
            var palette = WorldMapTables.MapPalette[Math.Clamp(hue, 0, WorldMapTables.MapPalette.Length - 1)];
            yield return new(index, tag, fields[2], palette[index % palette.Length]);
        }
    }

    private IEnumerable<string> BaseFiles()
    {
        if (MapId == MapCatalog.StandardId)
        {
            var folder = GameDataLoader.DataFolder("history", "provinces");
            return Folder(folder);
        }
        if (!MapCatalog.TryGet(MapId, out var map) || !map.IsPlayable)
            throw new InvalidDataException(Loc.Get("scenario.border.no_table"));
        var path = map.OwnershipPath;
        if (!File.Exists(path)) path = Path.Combine(map.Directory, "ownership.csv");
        if (!File.Exists(path)) throw new InvalidDataException(Loc.Get("scenario.border.no_table"));
        return new[] { path };
    }

    private static IEnumerable<string> Folder(string path)
    {
        if (!Directory.Exists(path)) return Array.Empty<string>();
        ContentWorkbench.RejectLinks(path);
        return Directory.EnumerateFiles(path, "*.csv").Order(StringComparer.OrdinalIgnoreCase);
    }

    private void ReadBase(Input input)
    {
        var points = new List<Entry>();
        void Read(string file)
        {
            ContentWorkbench.RejectLinks(file);
            ProvinceOwnership.ParseRows(File.ReadAllText(file), Path.GetFileName(file), null, PlaceBase,
                point => points.Add(Point(point)));
        }
        foreach (var file in BaseFiles()) Read(file);
        IncludeHistoricalLand(input);
        // The stock political table omits sea provinces. A mod's number alone
        // cannot turn one of them into editable ground.
        for (var p = 1; p < _original.Length; p++)
            if (_original[p].Owner is null) Surface.WaterByProvince[p] = true;
        foreach (var root in input.Packages)
        {
            var directory = ScenarioHistorySource.PathIn(root, "history/provinces");
            foreach (var file in Folder(directory)) Read(file);
            foreach (var file in Folder(Path.Combine(directory, MapId))) Read(file);
        }
        // As in ProvinceOwnership.Apply, point corrections follow numeric rows.
        foreach (var correction in points) PlaceBase(correction);
    }

    // State 841 includes land absent from the present-day ownership CSV.
    // Only an installed format table can extend the physical land mask.
    private void IncludeHistoricalLand(Input input)
    {
        if (!input.Authoritative || MapId == MapCatalog.StandardId) return;
        var file = InstalledTable(input, $"provinces/{MapId}/10_historical.csv");
        if (!File.Exists(file)) return;
        foreach (var row in ProvinceOwnership.ParseTable(File.ReadAllText(file)))
            if (IsLand(row.Province) && _original[row.Province].Owner is null)
                _original[row.Province] = new("UNORG", "UNORG");
    }

    private void PlaceBase(Entry row)
    {
        if (!IsLand(row.Province)) return;
        var owner = CountryMerges.OwnerOf(row.Owner);
        var held = CountryMerges.OwnerOf(row.Controller);
        _original[row.Province] = new(owner, held);
    }

    private Entry Point((float Longitude, float Latitude, string Owner, string Controller) point)
    {
        var width = Surface.Width;
        var x = (int)((point.Longitude + 180f) / 360f * width);
        var y = (int)((90f - point.Latitude) / 180f * Surface.Height);
        var cell = Math.Clamp(y, 0, Surface.Height - 1) * width + (x % width + width) % width;
        return new(Surface.CellToProvince[cell], point.Owner, point.Controller);
    }

    private void ReadLayer(ProvinceTable source, bool baseline)
    {
        var rows = new List<Entry>();
        var points = new List<Entry>();
        ProvinceOwnership.ParseRows(source.Value, source.Key, null, rows.Add, value => points.Add(Point(value)), strict: true);
        var numeric = source.Standard
            ? ProvinceOwnership.OnMap(rows, MapCatalog.StandardId, MapId, Surface.ProvinceCount, p => !IsLand(p))
            : rows;
        foreach (var entry in numeric.Concat(points))
        {
            if (!IsLand(entry.Province)) continue;
            if (!baseline) _authored.Add(entry.Province);
            _original[entry.Province] = new(entry.Owner, entry.Controller);
        }
    }

    internal void Apply(string text)
    {
        var updates = ScenarioBorderTable.Entries(text);
        foreach (var row in updates)
            if (!IsLand(row.Province))
                throw new InvalidDataException(Loc.Format("scenario.border.bad_id_fmt", row.Province));
        _original.CopyTo(_rows, 0);
        foreach (var row in updates) _rows[row.Province] = new(row.Owner, row.Controller);
        for (var p = 1; p < _rows.Length; p++)
        {
            if (!IsLand(p)) continue;
            _owner[p] = _indices.GetValueOrDefault(_rows[p].Owner);
            _controller[p] = _indices.GetValueOrDefault(_rows[p].Controller, _owner[p]);
        }
        ManagedText = text;
    }
}
