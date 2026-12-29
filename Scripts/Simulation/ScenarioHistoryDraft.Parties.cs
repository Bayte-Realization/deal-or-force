// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using FactionSource = (System.Text.Json.Nodes.JsonObject Row, string Path, int Index);

namespace DealOrForce.Simulation;

public sealed partial class ScenarioHistoryDraft
{
    internal sealed record Party(string Tag, string Name)
    {
        public string Parent { get; init; } = "";
        public string Stance { get; init; } = "";
        public string Path { get; init; } = "";
        public string Overlord { get; init; } = "";
        public int Index { get; init; } = -1;
        public JsonObject Row { get; init; }

        internal int TruceDays => Row?["truce_days"] is JsonValue value && value.TryGetValue<int>(out var days)
            ? Math.Max(1, days) : 365;
        internal IEnumerable<string> Patrons => Row?["patrons"] is JsonArray list
            ? list.Select(Value).Where(tag => tag.Length > 0) : [];
    }

    // Do not add these to Countries. They are founded only once the map exists.
    // The border painter and country figures must still use the original roster.
    internal IEnumerable<Party> AdditionalParties()
    {
        var seen = Countries.Select(item => item.Tag).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, party) in OpeningFactions(seen))
        {
            present.Add(id);
            yield return party;
        }
        foreach (var item in MovementCatalog.All)
        {
            if (!IncludeMovement(item)) continue;
            yield return new Party(item.Tag, item.Name);
        }

        bool IncludeMovement(MovementDefinition item)
        {
            if (item is { StartActive: false } or { Template: true }) return false;
            if (string.IsNullOrWhiteSpace(item.Tag)) return false;
            if (item.Worlds.Count > 0 && !item.Worlds.Contains(IdentityFolder, StringComparer.OrdinalIgnoreCase)) return false;
            return !present.Contains(item.TerritorialFaction) && seen.Add(item.Tag);
        }
    }

    private IEnumerable<(string Id, Party Actor)> OpeningFactions(HashSet<string> seen = null,
        FactionSource? proposed = null)
    {
        if (!_source.Flags.GetValueOrDefault(ScenarioWorld.SeedsFactions, true)) yield break;
        var start = OpeningDate;
        foreach (var (id, source) in FactionRows())
        {
            if (AtOpening(source) is { } party) yield return (id, party);
        }

        Party AtOpening(FactionSource source)
        {
            // Only the effective row can change the opening. Its ID and tag are locked by the form.
            var row = proposed is { } edit && (edit.Path, edit.Index) == (source.Path, source.Index)
                ? edit.Row : source.Row;
            var tag = Value(row["tag"]).ToUpperInvariant();
            if (tag.Length == 0) return null;
            if (!ActiveOn(row, start)) return null;
            if (seen?.Add(tag) == false) return null;
            return new Party(tag, Value(row["name"]))
            {
                Parent = Value(row["parent"]).ToUpperInvariant(),
                Stance = OpeningStance(row),
                Path = source.Path,
                Overlord = Value(row["overlord"]).ToUpperInvariant(),
                Index = source.Index,
                Row = row
            };
        }
    }

    private static bool ActiveOn(JsonObject row, HistoricalDate start) =>
        !HistoricalDate.TryParse(Value(row["date"]), out var appear) || appear.DayNumber <= start.DayNumber;

    private static string OpeningStance(JsonObject row)
    {
        if (row["co_belligerent_against"] is JsonArray { Count: > 0 }) return "ally";
        return row["relation"] is null ? "war" : Value(row["relation"]).ToLowerInvariant();
    }

    // A later file replaces the whole definition, including its activation date.
    private Dictionary<string, FactionSource> FactionRows()
    {
        var rows = new Dictionary<string, FactionSource>(StringComparer.Ordinal);
        foreach (var path in OrderedFiles("factions"))
            if (ReadDocument(path)["factions"] is JsonArray list) AddRows(path, list);
        return rows;

        void AddRows(string path, JsonArray list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] is not JsonObject row) continue;
                var key = Value(row["id"]);
                rows[key.Length > 0 ? key : Value(row["tag"]).ToLowerInvariant()] = (row, path, i);
            }
        }
    }

    private string PartnerTag(string input)
    {
        var tag = input?.Trim();
        return Countries.FirstOrDefault(c => Same(c.Tag, tag)).Tag
            ?? AdditionalParties().FirstOrDefault(p => Same(p.Tag, tag))?.Tag
            ?? throw new InvalidDataException(Loc.Get("scenario.sheet.unknown"));
    }

    internal Party ParentTie(string a, string b) => ParentTie(a, b, null);

    private Party ParentTie(string a, string b, FactionSource? proposed) =>
        OpeningFactions(proposed: proposed).FirstOrDefault(pair =>
            Same(a, pair.Actor.Tag) && Same(b, pair.Actor.Parent) ||
            Same(b, pair.Actor.Tag) && Same(a, pair.Actor.Parent)).Actor;

    internal static bool SetByFaction(Party pair, LinkKind kind) => pair is not null && kind switch
    {
        LinkKind.War or LinkKind.Truce => true,
        LinkKind.Alliance => pair.Stance != "peace",
        _ => pair.Stance == "war" && PeaceOnly(kind)
    };
}
