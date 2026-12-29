// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Format = DealOrForce.Simulation.ScenarioRecordField.Format;
using OverlordSource = (string Prior, string Path);

namespace DealOrForce.Simulation;

public sealed partial class ScenarioHistoryDraft
{
    internal ScenarioRecordBook FactionRecords(string path)
    {
        if (!_documents.ContainsKey(path)) throw UnknownFile();
        if (!path.StartsWith("history/factions/", StringComparison.Ordinal) || StructuredData.IsYaml(path))
            throw UnknownFile();
        ValidateDocument(path);
        var page = new FactionPage(this, path);
        return new([FactionPage.Table], NeutralStart, _ => page.Count, _ => page.Labels(), page.Read, page.Update);
    }

    // Keep imported histories readable and repairable. Only a new assignment or a
    // reversal can add a contested subject. Checking on file load would lock it in.
    private void CheckOverlord(string overlord, string subject, Link original = null, bool fromFaction = false)
    {
        if (original?.Row is JsonObject old && Same(Value(old["subject"]), subject)) return;
        var warning = OverlordWarning(overlord, subject, original, fromFaction);
        if (warning.Length > 0) throw new InvalidDataException(warning);
    }

    internal string OverlordWarning(string overlord, string subject, Link exclude, bool fromFaction = false)
    {
        var source = FromTreaty() ?? (fromFaction ? null : FromOpeningFaction());
        if (source is not { } found) return "";
        var (prior, path) = found;
        return $"{prior} → {subject} · {overlord} → {subject}. " +
            Loc.Format("scenario.tie.overlord_conflict", Path.GetFileName(path));

        OverlordSource? FromTreaty()
        {
            foreach (var link in LinkRows())
            {
                if (link == exclude || link is not { Kind: LinkKind.Subject, Row: JsonObject row }) continue;
                if (Same(Value(row["subject"]), subject)) return (Value(row["overlord"]), link.Path);
            }
            return null;
        }

        OverlordSource? FromOpeningFaction()
        {
            foreach (var (_, actor) in OpeningFactions())
                if (actor.Overlord.Length > 0 && Same(actor.Tag, subject)) return (actor.Overlord, actor.Path);
            return null;
        }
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
            if (table != Table || draft.Text(path) != _source) throw StaleLink();
            var rows = Rows;
            if ((uint)index >= (uint)rows.Count) throw StaleLink();
            var row = rows[index].DeepClone().AsObject();
            return new(table, index, ShowDefaults(row).ToJsonString(Display), _version, 0);
        }

        private static readonly JsonObject Defaults = new()
        {
            ["relation"] = "war", ["truce_days"] = 365, ["war_name"] = "",
            ["allies"] = new JsonArray(), ["parent_allies"] = new JsonArray(),
            ["patrons"] = new JsonArray(), ["listed_by"] = new JsonArray(),
            ["co_belligerent_against"] = new JsonArray(),
            ["overlord"] = "", ["subject_type"] = "",
            ["stability"] = .45f, ["war_support"] = .75f,
            ["army_share"] = 0, ["militia"] = 0, ["fighters"] = 0, ["parent_fighters"] = 0,
            ["capital"] = "", ["population"] = 0, ["date"] = "", ["takes_state_on"] = ""
        };

        private static JsonObject ShowDefaults(JsonObject row)
        {
            foreach (var (key, value) in Defaults) row[key] ??= value.DeepClone();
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
            CheckContacts(original, proposed, fields);
            CheckOpeningPair(original, proposed, fields, source.Index);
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
        private void CheckOpeningPair(JsonObject original, JsonObject row, JsonObject changes, int index)
        {
            if (!AffectsOpening(original, row, changes)) return;
            var tag = Value(row["tag"]);
            var parent = Value(row["parent"]);
            var proposed = draft.ParentTie(tag, parent, (row, path, index));
            if (proposed?.Path != path || proposed.Index != index) return;
            foreach (var link in draft.Links(tag, parent))
            {
                if (link.TruceDays == 0 || !SetByFaction(proposed, link.Kind)) continue;
                var name = Loc.Get("scenario.sheet." + link.Kind.ToString().ToLowerInvariant());
                throw new InvalidDataException(Loc.Format(ConflictHint(original, proposed, link), tag, parent, name,
                    Path.GetFileName(link.Path)));
            }
        }

        private string ConflictHint(JsonObject original, Party proposed, Link link)
        {
            if (ActiveOn(original, draft.OpeningDate)) return "scenario.faction.pair_conflict";
            // A future party is hidden from the relationship picker. Only suggest
            // activating in peace when that works without clearing other records.
            var fileOnly = !link.Editable || link.Group || link.Kind is LinkKind.War or LinkKind.Truce;
            var hasAllies = proposed.Stance == "ally" || proposed.Row["allies"] is JsonArray { Count: > 0 } ||
                proposed.Row["parent_allies"] is JsonArray { Count: > 0 };
            return fileOnly || hasAllies ? "scenario.faction.activate_source" : "scenario.faction.activate_conflict";
        }

        private static bool ChangesStance(JsonObject changes) =>
            changes.ContainsKey("relation") || changes.ContainsKey("co_belligerent_against");

        private bool AffectsOpening(JsonObject original, JsonObject row, JsonObject changes)
        {
            var durationChanged = changes.ContainsKey("truce_days") && Value(row["relation"]) == "truce";
            if (!ChangesStance(changes) && !durationChanged)
            {
                if (!changes.ContainsKey("date") || ActiveOn(original, draft.OpeningDate)) return false;
            }
            return ActiveOn(row, draft.OpeningDate);
        }

        private void CheckContacts(JsonObject original, JsonObject row, JsonObject changes)
        {
            var tag = Value(row["tag"]);
            var changedAllies = changes.ContainsKey("allies") || changes.ContainsKey("parent_allies");
            if (changedAllies || changes.ContainsKey("relation")) CheckAllies(original, row, tag);
            CheckTags(changes["patrons"], tag);
            CheckTags(changes["listed_by"], tag);
            CheckTags(changes["co_belligerent_against"], tag, Value(row["parent"]));
            if (changes.ContainsKey("overlord") || changes.ContainsKey("subject_type")) CheckSubject(row, changes, tag);
            if (ChangesStance(changes)) CheckJointAction(row);
        }

        private static void CheckJointAction(JsonObject row)
        {
            if (Value(row["relation"]) != "peace" && row["co_belligerent_against"]?.AsArray().Count > 0)
                throw new InvalidDataException(Loc.Get("scenario.faction.joint"));
        }

        private void CheckAllies(JsonObject original, JsonObject row, string tag)
        {
            var roster = ScenarioTieAllies.Roster(row);
            if (roster.Count > 0 && Value(row["relation"]) != "war")
                throw new InvalidDataException(Loc.Get("scenario.faction.allies_war"));
            CheckCustomFields(original["allies"], roster);
            CheckCustomFields(original["parent_allies"], roster);
            foreach (var participant in roster.Keys)
            {
                var ally = draft.PartnerTag(participant);
                if (Same(ally, tag) || Same(ally, Value(row["parent"])))
                    throw new InvalidDataException(Loc.Get("scenario.faction.duplicate_ally"));
            }
        }

        // The text fields only show tags and fighters. Look on both sides before
        // rejecting a removal, since a contingent can change sides in one edit.
        private void CheckCustomFields(JsonNode original, IReadOnlyDictionary<string, JsonNode> roster)
        {
            if (original is not JsonArray { Count: > 0 } list) return;
            foreach (var entry in list.OfType<JsonObject>())
            {
                var tag = Value(entry["tag"]);
                var retained = roster.GetValueOrDefault(tag) as JsonObject;
                foreach (var (field, _) in entry)
                    if (field is not ("tag" or "fighters") && retained?.ContainsKey(field) != true)
                        throw new InvalidDataException(Loc.Format("scenario.faction.custom_contingent",
                            tag, field, Path.GetFileName(path)));
            }
        }

        private void CheckTags(JsonNode changes, params string[] excluded)
        {
            if (changes is not JsonArray list) return;
            var unique = new HashSet<string>(excluded, StringComparer.OrdinalIgnoreCase);
            foreach (var item in list)
                if (!unique.Add(draft.Tag(Value(item)))) throw new InvalidDataException(Loc.Get("scenario.faction.tags"));
        }

        private void CheckSubject(JsonObject row, JsonObject changes, string tag)
        {
            var overlord = Value(row["overlord"]);
            var type = Value(row["subject_type"]);
            if (overlord.Length == 0 && type.Length == 0) return;
            bool known = overlord.Length > 0 && SubjectCatalog.Knows(type);
            if (!known || Same(tag, draft.Tag(overlord)))
                throw new InvalidDataException(Loc.Get("scenario.faction.subject"));
            if (Value(changes["overlord"]) is { Length: > 0 } owner) draft.CheckOverlord(owner, tag, fromFaction: true);
        }
    }
}
