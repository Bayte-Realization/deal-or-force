// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;
using Draft = DealOrForce.Simulation.ScenarioMapDraft;

internal static class SnapshotMissionTests
{
    private static void Check(bool yes, string detail)
    {
        if (!yes) throw new InvalidOperationException("FAIL snapshot missions: " + detail);
        Console.WriteLine("PASS snapshot missions: " + detail);
    }

    private static void Reject(Action action, string detail)
    {
        try { action(); }
        catch (InvalidDataException) { Check(true, detail); return; }
        Check(false, detail);
    }

    [TestSuite("--snapshot-missions-only", IncludeInDefaultRun = false,
        Description = "Edit directional assignments in a snapshot and enforce the real payment and influence rules after reload.")]
    public static void Run()
    {
        var world = World();
        var a = world.NationByTag("AAA");
        var b = world.NationByTag("BBB");
        var pair = CampaignDiplomacy.Get(world, a.Id, b.Id);
        CheckStarting(world);
        CheckUnfundedOpening();
        CheckHostilities();
        Check(DiplomaticOutreach.Set(world, a.Id, b.Id, true), "first sender starts a real mission");
        Tick(world, pair, 7);
        Tick(world, pair, 14);
        Check(DiplomaticOutreach.Set(world, b.Id, a.Id, true), "opposite sender starts two weeks later");
        Tick(world, pair, 16);
        var fingerprint = CampaignFingerprint.Of(world);
        var source = ScenarioJsonFields.Object(SaveSystem.ExportScenarioJson(world, "mission_copy"));
        var entry = source["Relations"].AsObject().Single(item => item.Value["MissionByB"] is JsonObject).Value;
        entry["MissionByB"]["mod"] = ScenarioJsonFields.Object("""{"note":"keep","steps":[1,2],"x":1.230000}""");
        entry["MissionByA"]["extension"] = "untouched";
        var draft = new Draft(source.ToJsonString(), world.ProvinceMap.ProvinceCount, "mission_copy");
        var before = draft.ReadSnapshotPair("BBB", "AAA");
        var saved = draft.ReadSnapshotMissions(before);
        Check(saved.Today == 16 && saved.First is { PaidWeeks: 0, StartedDay: 14 } &&
            saved.Second is { PaidWeeks: 2, LastPaidDay: 14 }, "opposite directions have distinct clocks");
        CheckInvalid(draft, before);
        var changed = new Draft.MissionEdit(true, 33, 3, .025f, 2.75f, 32);
        draft.EditSnapshotPair(before, before.Terms, null, new(changed, null));
        var after = draft.ReadSnapshotPair("BBB", "AAA");
        var expected = ScenarioJsonFields.Object(before.Json);
        var edited = expected["MissionByB"];
        edited["EndsDay"] = 49;
        edited["WeeklyPoliticalCost"] = 3;
        edited["WeeklyCash"] = .025f;
        edited["WeeklyOpinion"] = 2.75f;
        edited["OpinionCap"] = 32;
        Check(JsonNode.DeepEquals(expected, ScenarioJsonFields.Object(after.Json)),
            "only five fields change, preserving paid weeks, history, extensions and the other mission");
        Reject(() => draft.EditSnapshotPair(before, before.Terms, null, new(new(false), null)), "a stale window cannot recall a revised mission");
        draft.Undo();
        Check(!draft.Dirty && draft.ReadSnapshotPair("BBB", "AAA") == before, "undo recovers the exact original");
        draft.Redo();
        Check(draft.ReadSnapshotPair("BBB", "AAA") == after, "redo recovers the exact revision");
        VerifyReload(draft, after);
        Check(CampaignFingerprint.Of(world) == fingerprint, "the running campaign and its accounts remain unchanged");
    }

    private static Campaign World()
    {
        var c = new Campaign(281);
        foreach (var tag in new[] { "AAA", "BBB" })
        {
            var id = tag == "AAA" ? 1 : 2;
            var n = c.AddNation(new Nation { Tag = tag, Name = tag, Color = "#245678", MapIndex = 500 + id, Population = 1_000_000,
                Gdp = 100, Treasury = 100, PoliticalPoints = 100, Ideology = "liberalism", OutputScale = 1 });
            c.States.Add(new ScenarioState { Id = "mission_" + id, Name = tag, MapIndex = 1000 + id, NationId = tag,
                NationMapIndex = n.MapIndex, Population = n.Population });
        }
        c.InvalidateStateIndex();
        c.AttachProvinceTopology(ProvinceTopology.Build([1001, 1002, 1001, 1002], [501, 502, 501, 502], 2, 2, _ => false));
        c.SetPlayer(c.NationByTag("AAA").Id);
        SovereignFinance.NormalizeAccounts(c);
        EconomySystem.Explain(c);
        return c;
    }

    private static void Tick(Campaign c, DiplomaticRelation pair, int day)
    {
        DomesticCrisesTests.Day(c, day);
        DiplomaticOutreach.Tick(c, pair);
    }

    private static void CheckStarting(Campaign source)
    {
        var draft = new Draft(SaveSystem.ExportScenarioJson(source, "mission_new"), source.ProvinceMap.ProvinceCount, "mission_new");
        var before = draft.ReadSnapshotPair("BBB", "AAA");
        var live = draft.PreviewWorld();
        draft.EditSnapshotPair(before, before.Terms, null, new(null, null));
        Check(!draft.Dirty && draft.ReadSnapshotPair("AAA", "BBB").Terms == before.Terms, "an untouched form is a no-op");
        var a = live.NationByTag("AAA");
        var b = live.NationByTag("BBB");
        var cash = a.Treasury;
        var political = a.PoliticalPoints;
        Check(DiplomaticOutreach.Set(live, a.Id, b.Id, true), "canonical campaign quote available");
        var expected = DiplomaticOutreach.Of(CampaignDiplomacy.Peek(live, a.Id, b.Id), a.Id);
        Reject(() => draft.EditSnapshotPair(before, before.Terms, null, new(new(true), new(true, Cash: -1))),
            "a rejected second assignment rolls back both directions");
        Check(!draft.Dirty && before == draft.ReadSnapshotPair("BBB", "AAA"), "failed start leaves no changed relationship");
        var trade = new Draft.TradeEdit(2, new(.25f, ["Oil"]), new(.75f, []));
        draft.EditSnapshotPair(before, before.Terms with { Trade = true }, trade, new(new(true, DaysLeft: 28), new(true)));
        var next = draft.PreviewWorld();
        var pair = CampaignDiplomacy.Peek(next, a.Id, b.Id);
        Check(JsonNode.DeepEquals(SaveSystem.BlankScenarioNode(expected), SaveSystem.BlankScenarioNode(pair.MissionByA)) &&
            pair.MissionByB.EndsDay == 28 && pair.TradeAgreement, "new assignments match campaign prices and coexist with custom trade");
        Check(next.NationById(a.Id).Treasury == cash && next.NationById(a.Id).PoliticalPoints == political &&
            pair.LastActionDay == ScenarioJsonFields.Object(before.Json)["LastActionDay"].GetValue<int>(),
            "authoring starting conditions does not spend the opening budget or cooldown");
        draft.Undo();
        Check(!draft.Dirty && before == draft.ReadSnapshotPair("BBB", "AAA"), "trade and both missions undo together");
    }

    private static void CheckUnfundedOpening()
    {
        var source = World();
        var first = source.NationByTag("AAA");
        var second = source.NationByTag("BBB");
        var order = new ImproveRelationsCommand { IssuerId = first.Id, TargetId = second.Id };
        first.PoliticalPoints = 0;
        order.Apply(source);
        Check(!order.Changed && order.Refusal.Length > 0, "a live dispatch still needs political credit");
        first.PoliticalPoints = 100;
        first.Treasury = 0;
        order.Apply(source);
        Check(!order.Changed && order.Refusal.Length > 0, "a live dispatch still needs cash");
        var original = CampaignDiplomacy.Get(source, first.Id, second.Id);
        original.LastActionDay = source.ElapsedDays;
        first.Treasury = 100;
        order.Apply(source);
        Check(!order.Changed && order.Refusal.Length > 0, "a live dispatch still observes the cooldown");
        first.Treasury = second.Treasury = first.PoliticalPoints = second.PoliticalPoints = 0;
        var draft = new Draft(SaveSystem.ExportScenarioJson(source, "mission_empty"),
            source.ProvinceMap.ProvinceCount, "mission_empty");
        var before = draft.ReadSnapshotPair("AAA", "BBB");
        draft.EditSnapshotPair(before, before.Terms, null, new(new(true, 56, 3, .01f, 2, 25), new(true, 35)));
        var saved = draft.ReadSnapshotMissions(draft.ReadSnapshotPair("BBB", "AAA"));
        Check(saved.First is { EndsDay: 35, PaidWeeks: 0 } &&
            saved.Second is { EndsDay: 56, PaidWeeks: 0, WeeklyCash: .01f, WeeklyPoliticalCost: 3, WeeklyOpinion: 2, OpinionCap: 25 },
            "two missions on an empty budget keep their actual issuers");
        var world = draft.PreviewWorld();
        var a = world.NationById(first.Id);
        var b = world.NationById(second.Id);
        var pair = CampaignDiplomacy.Peek(world, a.Id, b.Id);
        Check(a.Treasury == 0 && b.Treasury == 0 && a.PoliticalPoints == 0 && b.PoliticalPoints == 0 &&
            pair.LastActionDay == original.LastActionDay, "authoring needs no deposit or free cooldown");
        Tick(world, pair, 6);
        Check(pair.MissionByA != null && pair.MissionByB != null, "neither sender pays before day seven");
        a.PoliticalPoints = 3;
        a.Treasury = .01f;
        Tick(world, pair, 7);
        Check(pair.MissionByA?.PaidWeeks == 1 && pair.MissionByB == null && a.PoliticalPoints == 0 &&
            a.Treasury == 0 && b.PoliticalPoints == 0 && b.Treasury == 0,
            "weekly review charges only the funded sender and retires the other mission");
        draft.Undo();
        Check(!draft.Dirty && draft.ReadSnapshotPair("AAA", "BBB") == before, "one undo restores the prior pair");
    }

    private static void CheckHostilities()
    {
        var war = World();
        war.Wars.Add(new StrategicWar { Id = 41, AttackerId = war.NationByTag("AAA").Id, DefenderId = war.NationByTag("BBB").Id });
        var draft = new Draft(SaveSystem.ExportScenarioJson(war, "mission_war"), war.ProvinceMap.ProvinceCount, "mission_war");
        var pair = draft.ReadSnapshotPair("AAA", "BBB");
        Reject(() => draft.EditSnapshotPair(pair, pair.Terms, null, new(new(true), null)), "a live war blocks mission creation");
        Check(!draft.Dirty && draft.ReadSnapshotPair("AAA", "BBB") == pair, "a rejected wartime opening creates no record");
    }

    private static void CheckInvalid(Draft draft, Draft.SavedPair source)
    {
        void Invalid(Draft.MissionEdit edit, string detail) =>
            Reject(() => draft.EditSnapshotPair(source, source.Terms, null, new(edit, null)), detail);
        Invalid(new(true, DaysLeft: 1), "duration is measured from the actual dispatch day");
        Invalid(new(true, DaysLeft: 730), "a mission cannot run for more than 730 days in total");
        Invalid(new(true, Political: -1), "negative weekly political cost");
        Invalid(new(true, Cash: float.NaN), "non-finite weekly treasury cost");
        Invalid(new(true, Goodwill: -1), "negative weekly gain");
        Invalid(new(true, Cap: 51), "limit above 50");
        var embargo = source.Terms with { First = source.Terms.First with { Embargo = true } };
        Reject(() => draft.EditSnapshotPair(source, embargo), "sender embargo cannot silently end a mission");
        var raw = ScenarioJsonFields.Object(source.Json);
        raw["MissionByB"]["PaidWeeks"] = 200;
        Reject(() => draft.EditSnapshotPair(source, raw.ToJsonString()), "JSON cannot fabricate impossible payment history");
        raw = ScenarioJsonFields.Object(source.Json);
        raw["MissionByA"]["WeeklyCash"] = -1;
        Reject(() => draft.EditSnapshotPair(source, raw.ToJsonString()), "JSON cannot create a negative payment");
        draft.SetNeutralStart(true);
        Invalid(new(false), "neutral start protects stored missions");
        draft.Undo();
        Check(source == draft.ReadSnapshotPair("BBB", "AAA") && !draft.Dirty, "invalid edits remain atomic");
    }

    private static void VerifyReload(Draft draft, Draft.SavedPair after)
    {
        var path = Path.Combine(Path.GetTempPath(), "dof-mission-" + Guid.NewGuid().ToString("N"));
        try
        {
            draft.Save(path, "Mission test");
            var entry = ScenarioLibrary.Discover([], Path.Combine(path, "scenarios")).Single(s => s.Id == draft.Id);
            var copy = Draft.OpenForEditing(entry, draft.ProvinceCount, path, "unused");
            Check(copy.ReadSnapshotPair("BBB", "AAA") == after, "exact pair data survives disk save and reopening");
            var reversed = copy.ReadSnapshotPair("AAA", "BBB");
            var values = copy.ReadSnapshotMissions(reversed);
            Check(values.First.PaidWeeks == 2 && values.Second is { EndsDay: 49, WeeklyPoliticalCost: 3, PaidWeeks: 0 },
                "swapping the picker swaps the two mission records");
            CheckPayment(ScenarioLibrary.Create(entry, 281, draft.ProvinceCount));
            var changed = reversed.Terms with { First = reversed.Terms.First with { Embargo = true } };
            copy.EditSnapshotPair(reversed, changed, null, new(new(false), null));
            var recalled = copy.ReadSnapshotPair("AAA", "BBB");
            Check(JsonNode.DeepEquals(ScenarioJsonFields.Object(recalled.Json)["MissionByB"],
                ScenarioJsonFields.Object(reversed.Json)["MissionByB"]), "recall leaves the other mission and its extension intact");
            copy.Save(path);
            var again = Draft.OpenForEditing(entry, draft.ProvinceCount, path, "unused");
            Check(again.ReadSnapshotPair("AAA", "BBB") == recalled, "the second save preserves a one-way mission");
            CheckInfluence(ScenarioLibrary.Create(entry, 282, draft.ProvinceCount));
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    private static void CheckPayment(Campaign c)
    {
        var a = c.NationByTag("AAA");
        var b = c.NationByTag("BBB");
        var pair = CampaignDiplomacy.Peek(c, a.Id, b.Id);
        var cash = b.Treasury;
        var points = b.PoliticalPoints;
        var expectedA = a.PoliticalPoints - pair.MissionByA.WeeklyPoliticalCost;
        Check(DiplomaticOutreach.Forecast(c, b, a) is { Remaining: 33, NextPaymentIn: 5, Limit: 32 },
            "the live forecast retains the deadline and next payment");
        Tick(c, pair, 20);
        Check(b.Treasury == cash && b.PoliticalPoints == points, "no early payment or repeat signing cost");
        Tick(c, pair, 21);
        Check(Math.Abs(b.Treasury - (cash - .025f)) < .00001f && b.PoliticalPoints == points - 3 &&
            pair.MissionByB is { PaidWeeks: 1, LastPaidDay: 21 }, "the revised sender pays exactly the revised weekly bill");
        Check(a.PoliticalPoints == expectedA && pair.MissionByA.PaidWeeks == 3, "the other sender keeps its original bill");
        var fingerprint = CampaignFingerprint.Of(c);
        Tick(c, pair, 21);
        Check(CampaignFingerprint.Of(c) == fingerprint, "repeated review on the payment day cannot charge again");
    }

    private static void CheckInfluence(Campaign c)
    {
        var a = c.NationByTag("AAA");
        var b = c.NationByTag("BBB");
        var pair = CampaignDiplomacy.Peek(c, a.Id, b.Id);
        float Mission(Nation target, Nation actor)
        {
            var parts = new float[ForeignSway.SourceCount];
            ForeignSway.PassiveParts(c, target, actor, parts);
            return parts[(int)SwaySource.Mission];
        }
        Check(Mission(a, b) > 0 && Mission(b, a) == 0, "only the remaining mission contributes to the correct direction of influence");
        Check(OpinionSystem.Has(pair, "diplomatic_outreach"), "a recall preserves the earned goodwill");
        var points = a.PoliticalPoints;
        Tick(c, pair, 21);
        Check(pair.MissionByA is null && a.PoliticalPoints == points && pair.MissionByB.PaidWeeks == 1,
            "a recipient embargo permits the incoming mission and stops its own bill");
        var remaining = b.PoliticalPoints;
        Tick(c, pair, 49);
        Check(pair.MissionByB is null && Mission(a, b) == 0 && b.PoliticalPoints == remaining,
            "no additional payment or influence after the deadline");
    }
}
