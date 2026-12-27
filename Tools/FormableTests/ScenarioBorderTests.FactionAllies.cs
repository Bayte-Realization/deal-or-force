// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;
using Draft = DealOrForce.Simulation.ScenarioHistoryDraft;

static partial class ScenarioBorderTests
{
    [TestSuite("--faction-allies-only", IncludeInDefaultRun = false,
        Description = "Edit both coalitions and their expeditionary forces in native 1986 faction history.")]
    public static void FactionAllies() => WithTables(root =>
    {
        var stock = ScenarioLibrary.Discover([], null, includeUnlisted: true).Single(s => s.Id == "1986");
        var draft = Draft.Open(stock, root, "native_allies", nativeCopy: true);
        var path = draft.Paths.Single(p => p.EndsWith("/00_factions.json", StringComparison.Ordinal));
        var book = draft.FactionRecords(path);
        var table = book.Tables.Single();
        var choice = book.Rows(table).Single(r => r.Title.StartsWith("UNI / AGO", StringComparison.Ordinal));
        Check(choice.Search.Contains("CUB") && choice.Search.Contains("ZAF") && choice.Search.Contains("USA"),
            "factions can be found by a contingent, an ally or a patron");
        var index = choice.Index;
        var entry = book.Read(table, index);
        var data = ScenarioJsonFields.Object(entry.Json);
        var original = draft.Text(path);
        Check(data["allies"][0].ToString() == "ZAF" && data["parent_allies"][0]["fighters"].GetValue<int>() == 35000,
            "1986 contains a bare tag and an expeditionary force on opposite sides");
        book.Update(entry, entry.Json);
        Check(draft.Text(path) == original, "opening a faction leaves native shorthand and comments untouched");
        Check(table.Fields.Any(f => f.Key == "allies") && table.Fields.Any(f => f.Key == "parent_allies"),
            "the faction form exposes both coalitions");
        Check(ScenarioTieAllies.Display(data["allies"]) == "ZAF" &&
            ScenarioTieAllies.Display(data["parent_allies"]) == "CUB=35000", "the form shows both native spellings");
        CheckAllyInput();
        CheckInvalidAllies(book, entry);
        Check(draft.Text(path) == original, "invalid coalition edits leave the native source unchanged");

        var edited = EditCoalitions(draft, path, index, table);
        draft.Save();
        var saved = Find(root, draft.Id);
        var reopened = Draft.Open(saved, root, "unused");
        var text = File.ReadAllText(Path.Combine(root, path));
        var row = ScenarioJsonFields.Object(text)["factions"][index];
        Check(reopened.Text(path) == text && JsonNode.DeepEquals(row["allies"], edited["allies"]) &&
            JsonNode.DeepEquals(row["parent_allies"], edited["parent_allies"]), "both native array forms survive save and reopen");
        CheckAlliesInPlay(saved);
    });

    private static void CheckInvalidAllies(ScenarioRecordBook book, ScenarioRecord entry)
    {
        var data = ScenarioJsonFields.Object(entry.Json);
        void Invalid(JsonNode allies, string reason)
        {
            var changed = data.DeepClone().AsObject();
            changed["allies"] = allies;
            Reject(() => book.Update(entry, changed.ToJsonString()), reason);
        }
        Invalid(new JsonArray("UNI"), "a faction cannot join its own coalition twice");
        Invalid(new JsonArray("AGO"), "a parent cannot join its opponent");
        Invalid(new JsonArray("cub"), "a country cannot fight on both sides");
        Invalid(new JsonArray("ZAF", "zaf"), "duplicate belligerents are refused");
        Invalid(new JsonArray("UNKNOWN"), "a non-existent country cannot join");
        Invalid(new JsonArray(new JsonObject { ["fighters"] = 100 }), "a contingent needs a tag");
        Invalid(new JsonArray(new JsonObject { ["tag"] = "ZAF", ["fighters"] = -1 }), "negative force size is refused");
        Invalid(new JsonArray(new JsonObject { ["tag"] = "ZAF", ["fighters"] = 1.5 }), "force size must be an integer");
        Invalid(new JsonArray(new JsonObject { ["tag"] = "ZAF", ["fighters"] = "1200" }), "text cannot silently mean zero troops");
        Invalid("SWE=2500", "form notation is not a native JSON list");
        data["relation"] = "peace";
        Invalid(new JsonArray("SWE"), "a new war ally cannot silently join a peaceful pair");
    }

    private static JsonObject EditCoalitions(Draft draft, string path, int index, ScenarioRecordTable table)
    {
        var original = draft.Text(path);
        var source = ScenarioJsonFields.RowText(original, "factions", index).Row;
        const string extra = """/* field note */ "mod":{"precise":1.23000000000,"ids":[1,2]}""";
        var modded = ScenarioJsonFields.ReplaceItem(source, "parent_allies", 0,
            """{"tag":"CUB","fighters":35000,""" + extra + "}");
        draft.SetText(path, ScenarioJsonFields.ReplaceItem(original, "factions", index, modded));
        var book = draft.FactionRecords(path);
        var entry = book.Read(table, index);
        var data = ScenarioJsonFields.Object(entry.Json);
        data["war_name"] = "Workshop test conflict";
        book.Update(entry, data.ToJsonString());
        var renamed = ScenarioJsonFields.RowText(draft.Text(path), "factions", index).Row;
        Check(renamed == modded.Replace("Angolan Civil War", "Workshop test conflict"),
            "an unrelated edit leaves comments and both original lists byte-for-byte intact");
        entry = book.Read(table, index);
        data = ScenarioJsonFields.Object(entry.Json);
        var roster = ScenarioTieAllies.Roster(data);
        data["parent_allies"] = ScenarioTieAllies.Parse("cub=22000", roster);
        data["allies"] = ScenarioTieAllies.Parse("ZAF, SWE=2500, ANC", roster);
        book.Update(entry, data.ToJsonString());
        Check(draft.Text(path).Contains(extra), "changing fighters preserves inline notes and exact mod data");
        Check(book.Rows(table)[index].Search.Contains("ANC"), "the search index includes a newly added movement");
        var changed = draft.Text(path);
        var fresh = book.Read(table, index);
        var remove = ScenarioJsonFields.Object(fresh.Json);
        remove["parent_allies"] = new JsonArray();
        Reject(() => book.Update(fresh, remove.ToJsonString()), "structural edits cannot silently erase a source comment");
        Check(draft.Text(path) == changed, "a refused change leaves both groups intact");
        return data;
    }

    private static void CheckAlliesInPlay(ScenarioEntry saved)
    {
        var world = ScenarioLibrary.Create(saved, 841);
        world.AttachProvinceTopology(Topology());
        var faction = world.NationByTag("UNI");
        var definition = Factions.Of(faction);
        Check(definition.ParentAllies.Single() == ("CUB", 22000) &&
            definition.Allies.SequenceEqual(new[] { ("ZAF", 0), ("SWE", 2500), ("ANC", 0) }),
            "the game reads both contingents, a country and a movement in written order");
        var government = world.NationByTag("AGO");
        var war = world.Wars.Single(w => !w.Ended && w.Opposes(government.Id, faction.Id));
        Check(war.Opposes(world.NationByTag("CUB").Id, faction.Id) &&
            war.Opposes(world.NationByTag("SWE").Id, government.Id) &&
            war.Opposes(world.NationByTag("ANC").Id, government.Id), "both countries and the movement join on the chosen sides");
    }

    private static void CheckAllyInput()
    {
        var row = ScenarioJsonFields.Object("""
            {"allies":["ZAF",{"tag":"SWE","flag":true}],"parent_allies":[{"tag":"CUB","fighters":100,"extra":[7,8]}]}
            """);
        var old = ScenarioTieAllies.Roster(row);
        foreach (var bad in new[] { "CUB=", "CUB=-1", "CUB=1.5", "=10", "CUB=100000001", "CUB,,SWE" })
            Reject(() => ScenarioTieAllies.Parse(bad, old), "invalid contingent " + bad);
        var switched = ScenarioTieAllies.Parse("SWE, CUB=200, ZAF", old);
        Check(switched[0]["flag"].GetValue<bool>() && switched[0]["fighters"] is null &&
            switched[1]["fighters"].GetValue<int>() == 200 && switched[1]["extra"][1].GetValue<int>() == 8 &&
            switched[2].GetValue<string>() == "ZAF" && row["parent_allies"][0]["fighters"].GetValue<int>() == 100,
            "reordering and changing sides preserve custom fields, shape and the original draft");
        Check(ScenarioTieAllies.Parse("", old).Count == 0 &&
            ScenarioTieAllies.Parse("CUB", old)[0]["fighters"].GetValue<int>() == 0,
            "the author can remove an ally or keep it without its contingent");
    }
}
