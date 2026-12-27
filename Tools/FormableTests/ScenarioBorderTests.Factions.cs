// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;
using Draft = DealOrForce.Simulation.ScenarioHistoryDraft;

static partial class ScenarioBorderTests
{
    [TestSuite("--faction-workshop-only", IncludeInDefaultRun = false,
        Description = "Editable opening faction stance, ceasefire, tags and patrons in ordinary history files.")]
    public static void FactionWorkshop() => WithTables(root =>
    {
        var stock = ScenarioLibrary.Find("2024");
        var draft = Draft.Open(stock, root, "native_factions", nativeCopy: true);
        var path = draft.Paths.Single(p => p.EndsWith("/00_factions.json", StringComparison.Ordinal));
        var book = draft.FactionRecords(path);
        var table = book.Tables.Single();
        var index = book.Rows(table).Single(r => r.Title.StartsWith("GZA / ISR", StringComparison.Ordinal)).Index;
        var entry = book.Read(table, index);
        var data = ScenarioJsonFields.Object(entry.Json);
        Check(data["relation"].ToString() == "war" && book.Count(table) > 10, "reads the existing parent war and the other parties");
        string Changed(string key, JsonNode value)
        {
            var next = data.DeepClone().AsObject();
            next[key] = value;
            return next.ToJsonString();
        }
        var original = draft.Text(path);
        Reject(() => book.Update(entry, Changed("tag", "ZZ1")), "party identity cannot be redirected");
        Reject(() => book.Update(entry, Changed("relation", "none")), "a bad status cannot silently mean peace");
        Reject(() => book.Update(entry, Changed("patrons", new JsonArray("NO_TAG"))), "an unknown patron is rejected");
        Reject(() => book.Update(entry, Changed("patrons", new JsonArray("EGY", "egy"))), "repeated patrons are rejected");
        Reject(() => book.Update(entry, Changed("overlord", "EGY")), "a dependency needs a type");
        Reject(() => book.Update(entry, Changed("co_belligerent_against", new JsonArray("EGY"))), "joint action needs peace");
        Reject(() => book.Update(entry, Changed("militia", 1.5)), "formations use whole numbers");
        Reject(() => book.Update(entry, Changed("war_support", 1.01)), "war support above 100% is rejected");
        Reject(() => book.Update(entry, Changed("date", "2024-02-31")), "an invalid activation date is rejected");
        Check(draft.Text(path) == original, "invalid edits preserve the original file");
        data["relation"] = "truce";
        data["truce_days"] = 135;
        data["stability"] = .57;
        data["war_support"] = .62;
        data["patrons"] = new JsonArray("QAT", "EGY");
        book.Update(entry, data.ToJsonString());
        Reject(() => book.Update(entry, entry.Json), "a stale faction form cannot overwrite a newer row");
        Check(draft.Text(path).Contains("// About $2.5 billion") &&
            draft.Text(path).Contains("Syrian Civil War"), "in-row comments and unrelated wars are preserved");
        draft.Save();
        var saved = Find(root, draft.Id);
        var world = ScenarioLibrary.Create(saved, 841);
        world.AttachProvinceTopology(Topology());
        var a = world.NationByTag("GZA");
        var b = world.NationByTag("ISR");
        var pair = CampaignDiplomacy.Peek(world, a.Id, b.Id);
        Check(pair is { Stance: DiplomaticStance.Truce, TruceUntil: 135 } &&
            !world.Wars.Any(w => !w.Ended && w.Opposes(a.Id, b.Id)) && world.Wars.Count > 10,
            $"a targeted change leaves the rest of the world in play ({pair?.Stance}/{pair?.TruceUntil})");
        Check(Factions.Of(a).Patrons.SequenceEqual(new[]{"QAT", "EGY"}) && Factions.Of(a).WarSupport == .62f,
            "edited supporters and war support load from the native JSON");
        world.IsPaused = false;
        world.TickDay();
        Check(world.ElapsedDays == 1 && world.SimulationFault.Length == 0, "a new world plays a full day");
        var reopened = Draft.Open(saved, root, "unused");
        var restored = reopened.FactionRecords(path);
        var old = restored.Read(table, index);
        data = ScenarioJsonFields.Object(old.Json);
        data["relation"] = "peace";
        Reject(() => restored.Update(old, Changed("co_belligerent_against", new JsonArray("ISR"))),
            "a joint target cannot be the parent");
        data["overlord"] = "EGY";
        data["subject_type"] = "associated_state";
        restored.Update(old, data.ToJsonString());
        var current = ScenarioHistory.Key;
        reopened.Save();
        Check(ScenarioHistory.Key == current && Factions.Of(a).Relation == "truce",
            "a write does not replace the active campaign's catalogue");
        var peace = ScenarioLibrary.Create(Find(root, draft.Id), 841);
        peace.AttachProvinceTopology(Topology());
        Check(ScenarioHistory.Key != current && Factions.Of(peace.NationByTag("GZA")).Relation == "peace",
            "the next campaign reads the changed file at the same path");
        Check(Factions.Of(peace.NationByTag("GZA")).Overlord == "EGY", "the named overlord survives a second edit");
        var status = CampaignDiplomacy.Peek(peace, peace.NationByTag("GZA").Id, peace.NationByTag("ISR").Id);
        Check(status?.Stance is not (DiplomaticStance.AtWar or DiplomaticStance.Truce), "reopening the same mod can replace the truce with peace");
        var baseGame = ScenarioLibrary.Create(stock, 841);
        baseGame.AttachProvinceTopology(Topology());
        Check(baseGame.Wars.Any(w => !w.Ended && w.Opposes(baseGame.NationByTag("GZA").Id, baseGame.NationByTag("ISR").Id)),
            "the installed scenario still starts at war");
    });
}
