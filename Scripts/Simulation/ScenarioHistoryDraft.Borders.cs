using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static DealOrForce.Simulation.ScenarioHistorySource;
using Position = DealOrForce.Simulation.ScenarioBorderMap.Position;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioHistoryDraft
{
    private sealed record BorderStep(string Map, int Province, FileEdit File);
    private readonly List<BorderStep> _borders = new();
    private int _borderCursor;
    private int _borderRevision;
    internal bool CanUndoBorder => _borderCursor > 0;
    internal bool CanRedoBorder => _borderCursor < _borders.Count;
    internal bool CanEditBorders => CanEditRegions && string.IsNullOrWhiteSpace(_source.Ownership);

    // Copy inputs on the UI thread. A detached map can be built later without
    // touching a mutable draft, activating a scenario or changing map settings.
    internal ScenarioBorderMap.Input BorderInput(string mapId, IEnumerable<string> enabledPackages)
    {
        if (!CanEditBorders || !MapCatalog.TryGet(mapId, out var map) || !map.IsPlayable || map.Id != mapId)
            throw new InvalidDataException(Loc.Get("scenario.border.no_table"));
        if (MapCatalog.AvailableMaps.Any(item => item.Id.Equals(Id, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException(Loc.Get("scenario.border.map_conflict"));
        var prefix = "provinces/" + ScenarioHistorySource.Id(mapId) + "/";
        var key = prefix + ScenarioBorderTable.Name;
        var files = _documents.Where(pair => IsTable(pair.Key)).ToDictionary(pair => Key(pair.Key), pair => pair.Value);
        var target = files.Keys.FirstOrDefault(name => name.Equals(key, StringComparison.OrdinalIgnoreCase)) ?? key;
        if (!target.StartsWith(prefix, StringComparison.Ordinal)) throw BorderStale();
        var layers = Tables(files, mapId).Where(file => file.Key != target).ToArray();
        foreach (var layer in layers)
        {
            ValidateText(layer.Key, layer.Value);
            if (!layer.Standard && StringComparer.OrdinalIgnoreCase.Compare(layer.Key, target) > 0)
                throw new InvalidDataException(Loc.Format("scenario.sheet.later_file_fmt", layer.Key));
        }
        return new(Id, mapId, _borderRevision, enabledPackages.ToArray(), layers, Relative(Id, target), files.GetValueOrDefault(target));
    }

    private static InvalidDataException BorderStale() => new(Loc.Get("scenario.border.stale"));

    private void CheckMap(ScenarioBorderMap map)
    {
        if (map.Scenario != Id || map.Revision != _borderRevision ||
            map.ManagedText != _documents.GetValueOrDefault(map.ManagedPath)) throw BorderStale();
    }

    internal bool EditBorder(ScenarioBorderMap map, int province, Position before, Position requested)
    {
        CheckMap(map);
        if (map.Read(province) != before) throw BorderStale();
        var row = new Position(Tag(requested.Owner), Tag(requested.Controller));
        if (SameBorder(before, row)) return false;
        var update = ScenarioBorderTable.Patch(map.ManagedText, new Dictionary<int, Position> { [province] = row });
        var file = new FileEdit(map.ManagedPath, map.ManagedText, update);
        map.Apply(update);
        PushBorder(new(map.MapId, province, file));
        return true;
    }

    internal static bool SameBorder(Position a, Position b) =>
        string.Equals(a.Owner, b.Owner, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.Controller, b.Controller, StringComparison.OrdinalIgnoreCase);

    private void ClearBorders()
    {
        _borders.Clear();
        _borderCursor = 0;
        _borderRevision++;
    }

    private void PushBorder(BorderStep step)
    {
        if (CanRedoBorder) _borders.RemoveRange(_borderCursor, _borders.Count - _borderCursor);
        _borders.Add(step);
        if (_borders.Count > 64) _borders.RemoveAt(0);
        _borderCursor = _borders.Count;
        _documents[step.File.Path] = step.File.Updated;
    }

    internal (string Map, int Province) StepBorder(ScenarioBorderMap current, bool forward)
    {
        CheckMap(current);
        if (forward ? !CanRedoBorder : !CanUndoBorder)
            throw new InvalidOperationException(Loc.Get("scenario.area.no_change"));
        var step = _borders[forward ? _borderCursor : _borderCursor - 1];
        var file = step.File;
        var expected = forward ? file.Previous : file.Updated;
        if (_documents.GetValueOrDefault(file.Path) != expected) throw BorderStale();
        var next = forward ? file.Updated : file.Previous;
        if (file.Path == current.ManagedPath) current.Apply(next);
        if (next is null) _documents.Remove(file.Path);
        else _documents[file.Path] = next;
        _borderCursor += forward ? 1 : -1;
        return (step.Map, step.Province);
    }
}
