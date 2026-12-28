// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;
using Draft = DealOrForce.Simulation.ScenarioHistoryDraft;
using Kind = DealOrForce.Simulation.ScenarioHistoryDraft.LinkKind;

static partial class ScenarioBorderTests
{
    [TestSuite("--historical-ties-only", IncludeInDefaultRun = false,
        Description = "Dated truces, archives, opening wars and historical groups in the native 1619 and 1854 editor.")]
    public static void HistoricalTies() => WithTables(root =>
    {
        var stock = ScenarioLibrary.Discover([], null, includeUnlisted: true);
        var early = Draft.Open(stock.Single(s => s.Id == "1619"), root, "terms_1619", nativeCopy: true);
        CheckEarlyTies(early, root);
        var late = Draft.Open(stock.Single(s => s.Id == "1854"), root, "terms_1854", nativeCopy: true);
        CheckLateTies(late, root);
        CheckSubjectEdits(late, root);
        CheckFactionSubjects(Draft.Open(stock.Single(s => s.Id == "2024"), root, "terms_2024", nativeCopy: true));
    });

    private static void CheckEarlyTies(Draft draft, string root)
    {
        var truce = draft.Links("NLD", "ESP").Single(link => link.Kind == Kind.Truce);
        var pact = draft.Links("NLD", "ESP").Single(link => link.Kind == Kind.Pact);
        Check(truce.Path.EndsWith("/00_wars.json") && pact.Path.EndsWith("/00_blocs.json"),
            "one live file supplies the 1619 truce and a different file supplies the pact");
        var wars = ScenarioJsonFields.Object(draft.Text(truce.Path));
        var end = new HistoricalDate(1621, 4, 9);
        Check(truce.TruceDays == end.DayNumber - new HistoricalDate(1619, 1, 1).DayNumber,
            "the editor shows actual days left on the opening date");
        draft.DeleteLink(pact);
        Reject(() => draft.AddLink("ESP", "NLD", Kind.War), "a signed truce still protects the pair after removing its pact");
        var old = draft.LinkText("NLD", "ESP", Kind.Truce, truce);
        draft.SetText(truce.Path, draft.Text(truce.Path).Replace(old, old.Replace("1621-04-09", "1621-02-29")));
        var damaged = draft.Links("NLD", "ESP").Single(link => link.Kind == Kind.Truce);
        Check(damaged.TruceDays is null && draft.Links("BOH", "HAB").Any(link => link.Kind == Kind.War),
            "a malformed foreign date remains repairable and does not hide unrelated links");
        draft.WriteLink("NLD", "ESP", Kind.Truce, old, damaged);
        truce = draft.Links("NLD", "ESP").Single(link => link.Kind == Kind.Truce);
        var edit = new ScenarioTieForm(old, Kind.Truce, "NLD", "ESP");
        var expired = edit.Edit(new Dictionary<string, string> { ["end_date"] = "1619-01-01" }, false);
        draft.WriteLink("NLD", "ESP", Kind.Truce, expired, truce);
        var archived = draft.Links("NLD", "ESP").Single(link => link.Kind == Kind.Truce);
        Check(archived.TruceDays == 0 && !draft.HistoryOnlyTruce("ESP", "NLD"),
            "the end date is exclusive and no longer blocks new terms");
        draft.AddLink("ESP", "NLD", Kind.War, "War after the truce");
        Check(draft.HistoryOnlyTruce("NLD", "ESP"), "a live war still permits editing the historical record");
        var before = draft.Text(truce.Path);
        var current = draft.Links("ESP", "NLD").Single(link => link.Kind == Kind.Truce);
        Reject(() => draft.WriteLink("NLD", "ESP", Kind.Truce, old, current), "cannot reactivate a truce over the opening war");
        Check(draft.Text(truce.Path) == before, "conflict rejection leaves the archive intact");
        draft.Save();
        var entry = Find(root, draft.Id);
        var reopened = Draft.Open(entry, root, "unused");
        var next = ScenarioJsonFields.Object(reopened.Text(truce.Path));
        Check(JsonNode.DeepEquals(wars["wars"], next["wars"]) && next["truces"][0]["id"].ToString() == "twelve_years_truce" &&
            reopened.Links("ESP", "NLD").Any(l => l.Kind == Kind.Truce && l.TruceDays == 0),
            "reopening retains the original id, historical wars and inactive truce");
        var world = ScenarioLibrary.Create(entry, 619);
        var a = world.NationByTag("ESP").Id;
        var b = world.NationByTag("NLD").Id;
        var relation = CampaignDiplomacy.Peek(world, a, b);
        Check(world.Wars.Any(w => !w.Ended && w.Name == "War after the truce" && w.Opposes(a, b)) &&
            relation is { Stance: DiplomaticStance.AtWar, NonAggressionPact: false, TruceUntil: <= 0 },
            "1619 starts at war without reviving the old pact or the expired settlement");
    }

    private static void CheckLateTies(Draft draft, string root)
    {
        CheckCrimeanGroup(draft);
        var text = draft.LinkText("GBR", "PRU", Kind.Truce);
        var form = new ScenarioTieForm(text, Kind.Truce, "GBR", "PRU", creating: true);
        Check(form.Fields.Contains("start_date") && form.Fields.Contains("end_date") && form.Fields.Contains("days"),
            "new truces accept calendar dates as well as a duration");
        var shortForm = ScenarioJsonFields.Object(form.Edit(new Dictionary<string, string> { ["days"] = "12" }, false));
        Check(shortForm["between"] is JsonArray && shortForm["days"].GetValue<int>() == 12 && !shortForm.ContainsKey("parties"),
            "duration mode still uses between and days");
        string Treaty(string name, string start, string end) => form.Edit(new Dictionary<string, string>
        {
            ["name"] = name, ["start_date"] = start, ["end_date"] = end
        }, false);
        Reject(() => Treaty("invalid", "1854-02-29", "1854-03-02"), "calendar rejects invalid dates");
        Reject(() => Treaty("invalid", "1854-01-02", "1854-01-02"), "an empty interval cannot become a truce");
        Reject(() => form.Edit(new Dictionary<string, string>
        {
            ["days"] = "21", ["start_date"] = "1854-01-01", ["end_date"] = "1854-01-03"
        }, false), "a custom duration and two dates cannot silently override one another");
        var previous = Treaty("Earlier truce", "1853-09-01", "1854-01-01");
        var active = Treaty("Current truce", "1854-01-01", "1854-01-03");
        draft.WriteLink("GBR", "PRU", Kind.Truce, previous);
        var file = draft.WriteLink("PRU", "GBR", Kind.Truce, active);
        Check(draft.HistoryOnlyTruce("GBR", "PRU"), "a live interval permits only historical additions");
        draft.WriteLink("PRU", "GBR", Kind.Truce, Treaty("Later truce", "1854-02-01", "1854-03-01"));
        var current = ScenarioJsonFields.Object(active);
        Check(file.EndsWith("/00_wars.json") && current["parties"][0].ToString() == "GBR" &&
            !current.ContainsKey("between") && !current.ContainsKey("days"),
            "dated truces retain the authored party order and native historical format");
        Reject(() => draft.WriteLink("PRU", "GBR", Kind.Truce, active), "two live truces cannot silently replace one another");
        Reject(() => draft.RemoveLink("GBR", "PRU", Kind.Truce), "removal with multiple periods needs the exact row");
        draft.Save();
        var entry = Find(root, draft.Id);
        var copy = Draft.Open(entry, root, "unused");
        var truce = copy.Links("PRU", "GBR").Where(l => l.Kind == Kind.Truce).ToArray();
        Check(truce.Select(l => l.TruceDays).SequenceEqual(new int?[] { 0, 2, 0 }),
            "past, current and future treaties reopen in the same order with one active interval");
        var world = ScenarioLibrary.Create(entry, 854);
        var pair = CampaignDiplomacy.Peek(world, world.NationByTag("GBR").Id, world.NationByTag("PRU").Id);
        Check(pair?.TruceUntil == 2, "the 1854 campaign enforces exactly two days");
        var british = world.NationByTag("GBR").Id;
        var french = world.NationByTag("FRA").Id;
        var russian = world.NationByTag("RUS").Id;
        var ottoman = world.NationByTag("OTT").Id;
        var friends = CampaignDiplomacy.Peek(world, british, french);
        Check(friends?.NonAggressionPact == true && OpinionSystem.Has(friends, "historic_friendship") &&
            world.Wars.Any(w => !w.Ended && w.Opposes(russian, ottoman)), "the pact, friendship and existing war still reach play");
        var group = world.Organizations.Single(o => o.Name == "Crimean coalition");
        Check(group.Members.Contains(british) && group.Members.Contains(french) && group.Members.Contains(ottoman) &&
            !group.Members.Contains(russian), "the renamed alliance retains its sides in the campaign");
    }

    private static void CheckCrimeanGroup(Draft draft)
    {
        var initial = draft.Links("FRA", "GBR").ToArray();
        Check(initial.Any(l => l.Kind == Kind.Friendship) && initial.Any(l => l.Kind == Kind.Pact) &&
            initial.Any(l => l.Kind == Kind.Alliance), "the same partners show a pact, a friendship and an alliance");
        var alliance = initial.Single(l => l.Kind == Kind.Alliance);
        var text = draft.LinkText("FRA", "GBR", Kind.Alliance, alliance);
        var form = new ScenarioTieForm(text, Kind.Alliance, "FRA", "GBR");
        string Change(string key, string value) => form.Edit(new Dictionary<string, string> { [key] = value }, false);
        var original = draft.Text(alliance.Path);
        RefusePair(() => draft.WriteLink("FRA", "GBR", Kind.Alliance, Change("members", "GBR, FRA, OTT, RUS"), alliance),
            "OTT", "RUS");
        Check(draft.Text(alliance.Path) == original, "a refused group change does not touch the other treaties");
        draft.WriteLink("FRA", "GBR", Kind.Alliance, Change("name", "Crimean coalition"), alliance);
        Check(draft.Text(alliance.Path) == original.Replace("Anglo-French Crimean Alignment", "Crimean coalition"),
            "a legitimate rename only changes the selected alliance");
    }

    private static void RefusePair(Action action, string first, string second)
    {
        try { action(); }
        catch (InvalidDataException ex)
        {
            Check(ex.Message.Contains(first) && ex.Message.Contains(second), $"conflict names {first} and {second}");
            return;
        }
        Check(false, $"conflict expected for {first} and {second}");
    }

    private static void CheckSubjectEdits(Draft draft, string root)
    {
        var incumbent = draft.Links("GBR", "CAN").Single(l => l.Kind == Kind.Subject);
        var original = draft.Text(incumbent.Path);
        RefusePair(() => draft.AddLink("FRA", "CAN", Kind.Subject), "GBR → CAN", "FRA → CAN");
        var old = draft.Links("EIC", "OUD").Single(l => l.Kind == Kind.Subject);
        var form = new ScenarioTieForm(draft.LinkText("EIC", "OUD", Kind.Subject, old), Kind.Subject, "EIC", "OUD");
        var reversed = form.Edit(new Dictionary<string, string>(), reverse: true);
        RefusePair(() => draft.WriteLink("EIC", "OUD", Kind.Subject, reversed, old), "GBR → EIC", "OUD → EIC");
        Check(draft.Text(incumbent.Path) == original, "adding or reversing cannot silently replace an overlord");

        // A pre-existing mod with conflicting rows must still open for repair.
        var foreign = ScenarioJsonFields.Object("""{"overlord":"FRA","subject":"CAN","type":"associated_state","mod":[7,8]}""");
        draft.SetText(incumbent.Path, ScenarioJsonFields.Append(original, "subjects", [foreign]));
        var alliance = draft.Links("GBR", "FRA").Single(l => l.Kind == Kind.Alliance);
        var file = draft.Text(alliance.Path);
        var text = ScenarioJsonFields.RowText(file, "alliances", alliance.Index).Row;
        var mixed = ScenarioJsonFields.Append(text, "members", [JsonValue.Create("RUS")]);
        draft.SetText(alliance.Path, ScenarioJsonFields.ReplaceItem(file, "alliances", alliance.Index, mixed));
        draft.Save();
        var copy = Draft.Open(Find(root, draft.Id), root, "unused");
        var selected = copy.Links("CAN", "FRA").Single(l => l.Kind == Kind.Subject);
        var warning = copy.OverlordWarning("FRA", "CAN", selected);
        Check(warning.Contains("GBR → CAN") && warning.Contains("FRA → CAN"), "an imported conflict stays visible and editable");
        copy.RemoveMember(copy.Links("GBR", "FRA").Single(l => l.Kind == Kind.Alliance), "RUS");
        copy.RemoveLink("CAN", "GBR", Kind.Subject);
        Check(copy.LinksFor("CAN").Single(l => l.Kind == Kind.Subject).Row["mod"][1].GetValue<int>() == 8,
            "removing the unwanted row preserves the other author’s extension fields");
        copy.Save();
        var world = ScenarioLibrary.Create(Find(root, copy.Id), 1854);
        Check(world.NationByTag("CAN").OverlordId == world.NationByTag("FRA").Id &&
            !world.Organizations.Single(o => o.Name == "Crimean coalition").Members.Contains(world.NationByTag("RUS").Id),
            "the repaired mod starts with one chosen overlord and the corrected alliance");
    }

    private static void CheckFactionSubjects(Draft draft)
    {
        RefusePair(() => draft.WriteLink("FRA", "CAN", Kind.Alliance,
            """{"name":"Mixed group","members":["FRA","CAN","ISR","GZA"]}"""), "GZA", "ISR");
        RefusePair(() => draft.AddLink("FRA", "SIG", Kind.Subject), "TUR → SIG", "FRA → SIG");
        draft.AddLink("FRA", "GZA", Kind.Subject);
        var path = draft.Paths.Single(p => p.EndsWith("/00_factions.json", StringComparison.Ordinal));
        var book = draft.FactionRecords(path);
        var table = book.Tables.Single();
        var record = book.Read(table, book.Rows(table).Single(r => r.Title.StartsWith("GZA / ISR", StringComparison.Ordinal)).Index);
        var row = ScenarioJsonFields.Object(record.Json);
        row["overlord"] = "EGY";
        row["subject_type"] = "associated_state";
        RefusePair(() => book.Update(record, row.ToJsonString()), "FRA → GZA", "EGY → GZA");
        draft.RemoveLink("GZA", "FRA", Kind.Subject);
        book.Update(record, row.ToJsonString());
        Check(draft.AdditionalParties().Single(p => p.Tag == "GZA").Overlord == "EGY",
            "a faction accepts a new overlord after the old relation is removed");
    }
}
