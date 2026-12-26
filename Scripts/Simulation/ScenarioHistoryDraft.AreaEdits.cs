using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioHistoryDraft
{
    private sealed record FileEdit(string Path, string Previous, string Updated);
    private sealed record RegionStep(Location Where, FileEdit[] Files);
    private readonly List<RegionStep> _steps = new();
    private int _cursor;
    public bool CanUndoRegion => _cursor > 0;
    public bool CanRedoRegion => _cursor < _steps.Count;

    public bool EditArea(Location where, Area expected, Area requested)
    {
        if (ReadArea(where) != expected) throw new InvalidDataException(Loc.Get("scenario.area.stale"));
        if (expected == requested) return false;
        ValidateArea(requested);
        var staged = new Dictionary<string, string>(StringComparer.Ordinal);
        if (expected.Residents != requested.Residents || expected.Buildings != requested.Buildings)
            EditFigures("states", staged, raw =>
            {
                var name = ExistingKey(ScenarioJsonFields.Object(raw), where.State, MatchesState);
                return ScenarioJsonFields.EditObject(raw, name, record => EditState(record, expected, requested));
            });
        if (expected.Capital != requested.Capital)
            EditCapital(where.Tag, requested.Capital, staged);
        var files = staged.Select(p => new FileEdit(p.Key, _documents.GetValueOrDefault(p.Key), p.Value)).ToArray();
        PushStep(new(where, files));
        return true;
    }

    private static void ValidateArea(Area requested)
    {
        if (requested.Residents.Population < 0) throw new InvalidDataException(Loc.Get("scenario.area.population_error"));
        if (!Share(requested.Residents.Literacy) || !Share(requested.Residents.Urbanization))
            throw new InvalidDataException(Loc.Get("scenario.area.percent_error"));
        if (requested.Buildings.Infrastructure < 0 || requested.Buildings.CivilianIndustry < 0)
            throw new InvalidDataException(Loc.Get("scenario.area.level_error"));
    }

    private static bool Share(float? value) => value is null or >= 0 and <= 1;

    private static string EditState(string original, Area before, Area after)
    {
        var old = before.Residents;
        var residents = after.Residents;
        var fields = new JsonObject();
        if (residents.Population != old.Population)
            fields["population"] = residents.Population ?? throw new InvalidDataException(Loc.Get("scenario.area.population_error"));
        if (residents.Literacy != old.Literacy)
            fields["literacy"] = residents.Literacy ?? throw new InvalidDataException(Loc.Get("scenario.area.percent_error"));
        if (residents.Urbanization != old.Urbanization)
            fields["urbanization"] = residents.Urbanization ?? throw new InvalidDataException(Loc.Get("scenario.area.percent_error"));
        var result = fields.Count == 0 ? original : ScenarioJsonFields.Set(original, fields);
        return before.Buildings == after.Buildings ? result :
            ScenarioJsonFields.EditObject(result, "buildings", raw => EditBuildings(raw, before.Buildings, after.Buildings));
    }

    private static string EditBuildings(string raw, Buildings before, Buildings after)
    {
        var levels = ScenarioJsonFields.Object(raw);
        var fields = new JsonObject();
        if (before.Infrastructure != after.Infrastructure)
            fields[ExistingKey(levels, "Infrastructure")] = after.Infrastructure;
        if (before.CivilianIndustry != after.CivilianIndustry)
            fields[ExistingKey(levels, "CivilianIndustry")] = after.CivilianIndustry;
        return ScenarioJsonFields.Set(raw, fields);
    }

    private static string ExistingKey(JsonObject source, string key, Func<string, string, bool> match = null)
    {
        match ??= StringComparer.OrdinalIgnoreCase.Equals;
        var matches = source.Select(p => p.Key).Where(k => match(k, key)).ToArray();
        if (matches.Length > 1) throw new InvalidDataException(Loc.Get("scenario.source.ambiguous"));
        return matches.FirstOrDefault() ?? key;
    }

    private void EditCapital(string tag, Capital? value, Dictionary<string, string> staged)
    {
        if (value is not { } seat || string.IsNullOrWhiteSpace(seat.Name))
            throw new InvalidDataException(Loc.Get("scenario.area.capital_error"));
        if (seat.Latitude is not (>= -90 and <= 90) || seat.Longitude is not (>= -180 and <= 180))
            throw new InvalidDataException(Loc.Get("scenario.area.coordinates_error"));
        var fields = new JsonObject
        {
            ["name"] = seat.Name.Trim(), ["latitude"] = seat.Latitude, ["longitude"] = seat.Longitude
        };
        EditFigures("capitals", staged, raw => ScenarioJsonFields.EditObject(raw,
            ExistingKey(ScenarioJsonFields.Object(raw), tag), body =>
        {
            if (ScenarioJsonFields.Object(body).ContainsKey("remove")) fields["remove"] = false;
            return ScenarioJsonFields.Set(body, fields);
        }));
    }

    private void PushStep(RegionStep step)
    {
        if (CanRedoRegion) _steps.RemoveRange(_cursor, _steps.Count - _cursor);
        _steps.Add(step);
        if (_steps.Count > 32) _steps.RemoveAt(0);
        _cursor = _steps.Count;
        Restore(step, forward: true);
    }

    private void ClearSteps()
    {
        _steps.Clear();
        _cursor = 0;
    }

    public Location UndoRegion()
    {
        if (!CanUndoRegion) throw new InvalidOperationException(Loc.Get("scenario.area.no_change"));
        return Restore(_steps[--_cursor], forward: false);
    }

    public Location RedoRegion()
    {
        if (!CanRedoRegion) throw new InvalidOperationException(Loc.Get("scenario.area.no_change"));
        return Restore(_steps[_cursor++], forward: true);
    }

    private Location Restore(RegionStep step, bool forward)
    {
        foreach (var file in step.Files)
        {
            var text = forward ? file.Updated : file.Previous;
            if (text is null) _documents.Remove(file.Path);
            else _documents[file.Path] = text;
            _parsed.Remove(file.Path);
        }
        return step.Where;
    }
}
