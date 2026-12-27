// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioMapDraft
{
    internal sealed record StoredRow(ScenarioRecordTable Table, int Index, string Json, long Revision, int Day);
    internal readonly record struct RowLabel(int Index, string Title, string Search);

    internal int RecordCount(ScenarioRecordTable table) => (_world[table.Key] as JsonArray)?.Count ?? 0;

    // Index just the selected list. Typing in the filter never serializes a
    // record or builds a second campaign, even on a map with thousands of routes.
    internal RowLabel[] SnapshotRows(ScenarioRecordTable table)
    {
        if (_world[table.Key] is not JsonArray list) return [];
        var nations = _world["Nations"].AsArray().ToDictionary(n => n["Id"].GetValue<int>());
        var result = new RowLabel[list.Count];
        for (var i = 0; i < list.Count; ++i)
            result[i] = DescribeRecord(table, i, list[i].AsObject(), nations);
        return result;
    }

    private static RowLabel DescribeRecord(ScenarioRecordTable table, int index, JsonObject row, Dictionary<int, JsonNode> nations)
    {
        var actors = table.Countries.Select(key => row[key]?.GetValue<int>() ?? -1)
            .Select(id => nations.GetValueOrDefault(id)).Where(n => n is not null).ToArray();
        var sides = string.Join(" / ", actors.Select(n => n["Tag"]?.ToString()));
        var names = string.Join(" ", actors.Select(n => Loc.Get(n["Name"]?.ToString() ?? "")));
        var title = row["Name"] ?? row["TemplateId"] ?? row["TypeId"] ?? row["Kind"];
        var id = row["Id"]?.ToString() ?? (index + 1).ToString(Loc.Culture);
        var label = id + "  " + sides;
        if (title is not null) label += "  ·  " + Loc.Get(title.ToString());
        if (row["WarId"] is JsonNode war) label += "  ·  " + Loc.Get("scenario.record.table.Wars") + " " + war;
        if (row["Commodity"] is JsonNode good) label += "  ·  " + Loc.Get(((Commodity)good.GetValue<int>()).ToString());
        if (row["Building"] is JsonNode building) label += "  ·  " + Loc.Get(((BuildingKind)building.GetValue<int>()).ToString());
        return new(index, label, label + " " + names + " " + title);
    }

    internal StoredRow ReadRecord(ScenarioRecordTable table, int index)
    {
        if (!ScenarioRecordTable.All.Contains(table) || (uint)index >= (uint)RecordCount(table))
            throw new InvalidDataException(Loc.Get("scenario.record.stale"));
        var current = _world[table.Key][index].AsObject();
        return new(table, index, current.ToJsonString(PairFormat), _revision, SnapshotDay);
    }

    internal void UpdateRecord(StoredRow source, string text)
    {
        EndStroke();
        var (table, index, _, _, _) = source;
        if (ReadRecord(table, index) != source) throw new InvalidDataException(Loc.Get("scenario.record.stale"));
        var list = _world[table.Key].AsArray();
        var before = list[index].AsObject();
        var request = ScenarioJsonFields.Object(text);
        if (JsonNode.DeepEquals(before, request)) return;
        // References cannot change here. Export still verifies the complete
        // campaign, without doing that work on every press of Apply.
        var next = table.CheckedEdit(before, request, SnapshotDay);
        RecordChange(table.Key, before, next, index);
        list[index] = next;
    }
}
