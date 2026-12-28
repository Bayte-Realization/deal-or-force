// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Format = DealOrForce.Simulation.ScenarioRecordField.Format;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioHistoryDraft
{
    internal ScenarioRecordBook FactionRecords(string path)
    {
        if (!_documents.ContainsKey(path) || !path.StartsWith("history/factions/", StringComparison.Ordinal) ||
            StructuredData.IsYaml(path)) throw UnknownFile();
        ValidateDocument(path);
        var page = new FactionPage(this, path);
        return new([FactionPage.Table], NeutralStart, _ => page.Count, _ => page.Labels(), page.Read, page.Update);
    }

    private sealed class FactionPage(ScenarioHistoryDraft draft, string path)
    {
        private static readonly JsonSerializerOptions Display = new() { WriteIndented = true };
        internal static readonly ScenarioRecordTable Table = new("Factions", [],
        [
            new("name", Format.Text), new("relation", Format.Relation), new("truce_days", Format.Count, 1, 365000),
            new("war_name", Format.Optional), new("patrons", Format.Tags), new("listed_by", Format.Tags),
            new("allies", Format.Belligerents), new("parent_allies", Format.Belligerents),
            new("co_belligerent_against", Format.Tags), new("overlord", Format.Optional), new("subject_type", Format.Optional),
            new("stability", Format.Fraction, 0, 1), new("war_support", Format.Fraction, 0, 1),
            new("army_share", Format.Fraction, 0, 1), new("militia", Format.Count, 0, 1000),
            new("fighters", Format.Count, 0, 100000000), new("parent_fighters", Format.Count, 0, 100000000),
            new("capital", Format.Optional), new("population", Format.Count, 0, int.MaxValue),
            new("gdp", Format.Amount, .01, 1e12), new("date", Format.Optional), new("takes_state_on", Format.Optional)
        ]);

        private string _source = draft.Text(path);
        private long _version;
        private JsonArray Rows => draft.ReadDocument(path)["factions"] as JsonArray ?? [];
        internal int Count => Rows.Count;

        internal ScenarioRecordLabel[] Labels()
        {
            var rows = Rows;
            var result = new ScenarioRecordLabel[rows.Count];
            for (var i = 0; i < rows.Count; ++i)
            {
                var row = rows[i].AsObject();
                var tag = Value(row["tag"]);
                var parent = Value(row["parent"]);
                var title = $"{tag} / {parent}  ·  {Loc.Get(Value(row["name"]))}";
                result[i] = new(i, title, title + " " + Value(row["name"]) + " " + Value(row["id"]) + " " + Contacts(row));
            }
            return result;
        }

        private static string Contacts(JsonObject row)
        {
            var groups = new[] { row["allies"], row["parent_allies"], row["patrons"], row["listed_by"], row["co_belligerent_against"] };
            var tags = groups.OfType<JsonArray>().SelectMany(list => list)
                .Select(item => Value(item is JsonObject entry ? entry["tag"] : item));
            return string.Join(" ", tags.Append(Value(row["overlord"])).Append(Value(row["war_name"])));
        }

        // Show implicit defaults without inserting absent keys into the author's file.
        internal ScenarioRecord Read(ScenarioRecordTable table, int index)
        {
            if (table != Table || draft.Text(path) != _source || (uint)index >= (uint)Count)
                throw StaleLink();
            var row = Rows[index].DeepClone().AsObject();
            return new(table, index, ShowDefaults(row).ToJsonString(Display), _version, 0);
        }

        private static JsonObject ShowDefaults(JsonObject row)
        {
            row["relation"] ??= "war";
            row["truce_days"] ??= 365;
            row["war_name"] ??= "";
            row["allies"] ??= new JsonArray();
            row["parent_allies"] ??= new JsonArray();
            row["patrons"] ??= new JsonArray();
            row["listed_by"] ??= new JsonArray();
            row["co_belligerent_against"] ??= new JsonArray();
            row["overlord"] ??= "";
            row["subject_type"] ??= "";
            row["stability"] ??= .45f;
            row["war_support"] ??= .75f;
            row["army_share"] ??= 0;
            row["militia"] ??= 0;
            row["fighters"] ??= 0;
            row["parent_fighters"] ??= 0;
            row["capital"] ??= "";
            row["population"] ??= 0;
            row["date"] ??= "";
            row["takes_state_on"] ??= "";
            return row;
        }

        internal void Update(ScenarioRecord source, string json)
        {
            if (Read(source.Table, source.Index) != source) throw StaleLink();
            var original = ScenarioJsonFields.Object(source.Json);
            var proposed = Table.CheckedEdit(original, ScenarioJsonFields.Object(json), 0);
            var fields = new JsonObject();
            foreach (var field in Table.Fields)
                if (!JsonNode.DeepEquals(original[field.Key], proposed[field.Key]))
                    fields[field.Key] = proposed[field.Key]?.DeepClone();
            if (fields.Count == 0) return;
            CheckContacts(proposed, fields);
            CheckOpeningPair(proposed, fields, source.Index);
            var row = ScenarioJsonFields.RowText(_source, "factions", source.Index).Row;
            var replacement = ScenarioTieAllies.Apply(row, original, fields);
            var next = ScenarioJsonFields.ReplaceItem(_source, "factions", source.Index, replacement);
            ValidateText(path, next);
            draft.SetText(path, next);
            _source = next;
            _version++;
        }

        // The treaty form already checks the faction's opening stance. Check the
        // other direction too, before a later pact and a civil war can both load.
        // Leave old conflicts accessible for repair and unrelated edits.
        private void CheckOpeningPair(JsonObject row, JsonObject changes, int index)
        {
            var stance = Value(row["relation"]);
            if (!changes.ContainsKey("relation") && !changes.ContainsKey("co_belligerent_against") &&
                !(stance == "truce" && changes.ContainsKey("truce_days"))) return;
            if (HistoricalDate.TryParse(Value(row["date"]), out var appear) && appear.DayNumber > draft.OpeningDate.DayNumber) return;
            var tag = Value(row["tag"]);
            var parent = Value(row["parent"]);
            var current = draft.ParentTie(tag, parent);
            if (current?.Path != path || current.Index != index) return;
            foreach (var link in draft.Links(tag, parent))
            {
                if (link.TruceDays == 0) continue;
                if (link.Kind is not (LinkKind.War or LinkKind.Truce) &&
                    !(stance == "war" && Incompatible(LinkKind.War, link.Kind)) &&
                    !(stance == "truce" && link.Kind == LinkKind.Alliance)) continue;
                var name = Loc.Get("scenario.sheet." + link.Kind.ToString().ToLowerInvariant());
                throw new InvalidDataException(Loc.Format("scenario.faction.pair_conflict", tag, parent, name,
                    Path.GetFileName(link.Path)));
            }
        }

        private void CheckContacts(JsonObject row, JsonObject changes)
        {
            var tag = Value(row["tag"]);
            if (changes.ContainsKey("allies") || changes.ContainsKey("parent_allies")) CheckAllies(row, tag);
            CheckTags(changes["patrons"], tag);
            CheckTags(changes["listed_by"], tag);
            CheckTags(changes["co_belligerent_against"], tag, Value(row["parent"]));
            if (changes.ContainsKey("overlord") || changes.ContainsKey("subject_type")) CheckSubject(row, tag);
            if (Value(changes["overlord"]) is { Length: > 0 } owner) draft.CheckOverlord(owner, tag, fromFaction: true);
            if (!changes.ContainsKey("relation") && !changes.ContainsKey("co_belligerent_against")) return;
            if (Value(row["relation"]) != "peace" && row["co_belligerent_against"]?.AsArray().Count > 0)
                throw new InvalidDataException(Loc.Get("scenario.faction.joint"));
        }

        private void CheckAllies(JsonObject row, string tag)
        {
            var roster = ScenarioTieAllies.Roster(row);
            if (roster.Count > 0 && Value(row["relation"]) != "war")
                throw new InvalidDataException(Loc.Get("scenario.faction.allies_war"));
            foreach (var participant in roster.Keys)
            {
                var ally = draft.PartnerTag(participant);
                if (Same(ally, tag) || Same(ally, Value(row["parent"])))
                    throw new InvalidDataException(Loc.Get("scenario.faction.duplicate_ally"));
            }
        }

        private void CheckTags(JsonNode changes, params string[] excluded)
        {
            if (changes is not JsonArray list) return;
            var unique = new HashSet<string>(excluded, StringComparer.OrdinalIgnoreCase);
            foreach (var item in list)
                if (!unique.Add(draft.Tag(Value(item)))) throw new InvalidDataException(Loc.Get("scenario.faction.tags"));
        }

        private void CheckSubject(JsonObject row, string tag)
        {
            var overlord = Value(row["overlord"]);
            var type = Value(row["subject_type"]);
            if (overlord.Length == 0 && type.Length == 0) return;
            if (overlord.Length == 0 || !SubjectCatalog.Knows(type) || Same(tag, draft.Tag(overlord)))
                throw new InvalidDataException(Loc.Get("scenario.faction.subject"));
        }
    }
}
