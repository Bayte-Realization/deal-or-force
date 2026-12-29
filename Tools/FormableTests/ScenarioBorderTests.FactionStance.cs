// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;
using Draft = DealOrForce.Simulation.ScenarioHistoryDraft;
using Kind = DealOrForce.Simulation.ScenarioHistoryDraft.LinkKind;

static partial class ScenarioBorderTests
{
    [TestSuite("--faction-stance-only", IncludeInDefaultRun = false,
        Description = "Change founding wars, joint action and activation dates without silently rewriting agreements.")]
    public static void CheckFactionStance()
    {
        WithFactionCopy("1986", "war_exit", CheckWarExit);
        WithFactionCopy("1986", "custom_contingent", CheckContingentFields);
        WithFactionCopy("2024", "joint_action", CheckJointAction);
        WithFactionCopy("2024", "date_change", CheckActivationDate);
        WithFactionCopy("2024", "activation_treaty", CheckActivationTreaty);
        WithFactionCopy("2024", "imported_pair", CheckImportedStance);
    }

    // Keep the source position even while the party is absent from the opening.
    private static void EditFoundingRow(Draft draft, Draft.Party party, Action<JsonObject> edit)
    {
        var book = draft.FactionRecords(party.Path);
        var source = book.Read(book.Tables.Single(), party.Index);
        var row = ScenarioJsonFields.Object(source.Json);
        edit(row);
        book.Update(source, row.ToJsonString());
    }

    private static void RefuseFoundingRow(Draft draft, Draft.Party party, Action<JsonObject> edit, string expected)
    {
        var original = draft.Text(party.Path);
        try { EditFoundingRow(draft, party, edit); }
        catch (InvalidDataException ex)
        {
            Check(ex.Message == expected, "refusal explains the repair via " + expected);
            Check(draft.Text(party.Path) == original, "the rejected edit leaves the entire file untouched");
            return;
        }
        Check(false, "expected refusal with message " + expected);
    }

    private static void WithFactionCopy(string start, string id, Action<Draft, Func<Draft>> check)
    {
        WithTables(root =>
        {
            var scenario = ScenarioLibrary.Discover([], null, includeUnlisted: true).Single(s => s.Id == start);
            var draft = Draft.Open(scenario, root, id, nativeCopy: true);
            check(draft, Reopen);

            Draft Reopen()
            {
                draft.Save();
                return Draft.Open(Find(root, draft.Id), root, "unused");
            }
        });
    }

    private static void CheckWarExit(Draft draft, Func<Draft> reopen)
    {
        var party = draft.ParentTie("UNI", "AGO");
        const string extra = """/* workshop */ "extra":{"size":1.2300000,"tags":[2,1]},""";
        var text = draft.Text(party.Path);
        var source = ScenarioJsonFields.RowText(text, "factions", party.Index).Row;
        var contingent = ScenarioJsonFields.RowText(source, "parent_allies", 0).Row;
        draft.SetText(party.Path, ScenarioJsonFields.ReplaceItem(text, "factions", party.Index, source.Insert(1, extra)));
        var reason = Loc.Get("scenario.faction.allies_war");
        RefuseFoundingRow(draft, party, row => row["relation"] = "peace", reason);
        RefuseFoundingRow(draft, party, row => row["relation"] = "truce", reason);
        EditFoundingRow(draft, party, row => row["allies"] = new JsonArray());
        Check(draft.Text(party.Path).Contains(contingent), "clearing one side leaves the other contingent byte-for-byte intact");
        RefuseFoundingRow(draft, party, row => row["relation"] = "peace", reason);
        EditFoundingRow(draft, party, row => row["allies"] = new JsonArray("ZAF"));
        EditFoundingRow(draft, party, row =>
        {
            row["allies"] = new JsonArray();
            row["parent_allies"] = new JsonArray();
            row["relation"] = "peace";
        });
        var reopened = reopen();
        Check(reopened.Text(party.Path).Contains(extra), "the mod's own fields, precision and comments survive peace");
        var saved = reopened.ParentTie("UNI", "AGO");
        Check(saved.Stance == "peace" && ScenarioTieAllies.Roster(saved.Row).Count == 0,
            "explicit removal of both contingents and peace survive reopening");
    }

    private static void CheckContingentFields(Draft draft, Func<Draft> reopen)
    {
        var party = draft.ParentTie("UNI", "AGO");
        var text = draft.Text(party.Path);
        var source = ScenarioJsonFields.RowText(text, "factions", party.Index).Row;
        const string extra = """ "equipment":{"size":1.2300000,"tags":[2,1]},""";
        var contingent = ScenarioJsonFields.RowText(source, "parent_allies", 0).Row.Insert(1, extra);
        var marked = ScenarioJsonFields.ReplaceItem(source, "parent_allies", 0, contingent);
        draft.SetText(party.Path, ScenarioJsonFields.ReplaceItem(text, "factions", party.Index, marked));
        var message = Loc.Format("scenario.faction.custom_contingent", "CUB", "equipment", Path.GetFileName(party.Path));
        RefuseFoundingRow(draft, party, data =>
        {
            data["allies"] = new JsonArray();
            data["parent_allies"] = new JsonArray();
            data["relation"] = "peace";
        }, message);
        RefuseFoundingRow(draft, party, data => data["parent_allies"] = new JsonArray("CUB"), message);
        EditFoundingRow(draft, party, data =>
        {
            data["allies"] = ScenarioTieAllies.Parse("ZAF, CUB=22000", ScenarioTieAllies.Roster(data));
            data["parent_allies"] = new JsonArray();
        });
        var restored = reopen().ParentTie("UNI", "AGO");
        var moved = restored.Row["allies"][1];
        Check(moved["fighters"].GetValue<int>() == 22000 &&
            JsonNode.DeepEquals(moved["equipment"], ScenarioJsonFields.Object(contingent)["equipment"]),
            "a transfer with a new troop count keeps the participant's mod data");
    }

    private static void CheckJointAction(Draft draft, Func<Draft> reopen)
    {
        var party = draft.ParentTie("GZA", "ISR");
        EditFoundingRow(draft, party, row => row["relation"] = "peace");
        var path = draft.AddLink("GZA", "ISR", Kind.Alliance);
        var original = draft.Text(path);
        static void Join(JsonObject row) => row["co_belligerent_against"] = new JsonArray("EGY");
        RefuseFoundingRow(draft, party, Join, Loc.Format("scenario.faction.pair_conflict",
            "GZA", "ISR", Loc.Get("scenario.sheet.alliance"), Path.GetFileName(path)));
        Check(draft.Text(path) == original, "the existing alliance was not removed");
        draft.RemoveLink("GZA", "ISR", Kind.Alliance);
        EditFoundingRow(draft, party, Join);
        var saved = reopen();
        Check(saved.ParentTie("GZA", "ISR").Stance == "ally", "joint action survives removing the explicit alliance");
        Reject(() => saved.AddLink("ISR", "GZA", Kind.Alliance), "the opposite edit order also rejects a duplicate alliance");
    }

    private static void CheckActivationDate(Draft draft, Func<Draft> reopen)
    {
        var party = draft.ParentTie("GZA", "ISR");
        EditFoundingRow(draft, party, row => row["relation"] = "peace");
        var path = draft.AddLink("GZA", "ISR", Kind.Pact);
        EditFoundingRow(draft, party, row =>
        {
            row["date"] = "2028-01-01";
            row["relation"] = "war";
        });
        Check(draft.ParentTie("GZA", "ISR") is null, "future war does not own the opening");
        RefuseFoundingRow(draft, party, row => row["date"] = "", Loc.Format("scenario.faction.activate_conflict",
            "GZA", "ISR", Loc.Get("scenario.sheet.pact"), Path.GetFileName(path)));
        EditFoundingRow(draft, party, row =>
        {
            row["date"] = "";
            row["relation"] = "peace";
        });
        var saved = reopen();
        Check(saved.ParentTie("GZA", "ISR").Stance == "peace" && saved.Links("GZA", "ISR").Any(l => l.Kind == Kind.Pact),
            "reactivating the peaceful pair preserves the author's pact");
        saved.RemoveLink("GZA", "ISR", Kind.Pact);
        EditFoundingRow(saved, party, row => row["relation"] = "war");
        Check(saved.ParentTie("GZA", "ISR").Stance == "war", "the suggested repair allows the intended war");
    }

    private static void CheckActivationTreaty(Draft draft, Func<Draft> reopen)
    {
        var party = draft.ParentTie("GZA", "ISR");
        EditFoundingRow(draft, party, row => row["date"] = "2028-01-01");
        var path = draft.Paths.Single(p => p.EndsWith("/00_pacts.json", StringComparison.Ordinal));
        var original = draft.Text(path);
        var truce = new JsonObject { ["between"] = new JsonArray("GZA", "ISR"), ["days"] = 20 };
        draft.SetText(path, ScenarioJsonFields.Append(original, "truces", [truce]));
        RefuseFoundingRow(draft, party, row => row["date"] = "", Loc.Format("scenario.faction.activate_source",
            "GZA", "ISR", Loc.Get("scenario.sheet.truce"), Path.GetFileName(path)));
        var expired = new JsonObject { ["parties"] = new JsonArray("GZA", "ISR"),
            ["start_date"] = "2019-01-01", ["end_date"] = "2019-02-01" };
        draft.SetText(path, ScenarioJsonFields.Append(original, "truces", [expired]));
        EditFoundingRow(draft, party, row => row["date"] = "");
        var saved = reopen();
        Check(saved.ParentTie("GZA", "ISR").Stance == "war" && saved.Links("GZA", "ISR").Any(l => l.TruceDays == 0),
            "an expired treaty stays in the file without blocking activation");
    }

    private static void CheckImportedStance(Draft draft, Func<Draft> reopen)
    {
        var party = draft.ParentTie("GZA", "ISR");
        EditFoundingRow(draft, party, row => row["relation"] = "peace");
        draft.AddLink("GZA", "ISR", Kind.Pact);
        var text = draft.Text(party.Path);
        var row = ScenarioJsonFields.RowText(text, "factions", party.Index).Row;
        var war = ScenarioJsonFields.Set(row, new() { ["relation"] = "war" });
        draft.SetText(party.Path, ScenarioJsonFields.ReplaceItem(text, "factions", party.Index, war));
        var loaded = reopen();
        EditFoundingRow(loaded, party, data => data["war_name"] = "Imported war");
        var replacement = loaded.ParentTie("GZA", "ISR").Row.DeepClone().AsObject();
        replacement["relation"] = "peace";
        loaded.SetText(party.Path, ScenarioJsonFields.Append(loaded.Text(party.Path), "factions", [replacement]));
        EditFoundingRow(loaded, party, data => data["date"] = "2028-01-01");
        EditFoundingRow(loaded, party, data => data["date"] = "");
        Check(loaded.ParentTie("GZA", "ISR").Stance == "peace", "an overridden row cannot change the active agreement");
    }
}
