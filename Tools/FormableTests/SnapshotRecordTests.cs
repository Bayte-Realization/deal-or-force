// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;

internal static class SnapshotRecordTests
{
    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("FAIL snapshot records " + label);
        Console.WriteLine("PASS snapshot records " + label);
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { Check(true, reason); return; }
        throw new InvalidOperationException("FAIL accepted " + reason);
    }

    [TestSuite("--snapshot-records-only", IncludeInDefaultRun = false,
        Description = "Edit active world records through a detached scenario snapshot, undo and replay.")]
    public static void Run()
    {
        var world = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 42);
        if (!ScenarioWorldCheck.AttachMap(world, out var warning)) throw new InvalidOperationException(warning);
        var original = CampaignFingerprint.Of(world);
        var draft = new ScenarioMapDraft(SaveSystem.ExportScenarioJson(world, "rows"), world.ProvinceMap.ProvinceCount, "rows");
        foreach (var table in ScenarioRecordTable.All)
        {
            var names = draft.SnapshotRows(table);
            Check(names.Length == draft.RecordCount(table) && names.Select(x => x.Index).Distinct().Count() == names.Length,
                $"{table.Key} searchable labels {names.Length}");
            if (names.Length == 0) continue;
            var first = draft.ReadRecord(table, 0);
            draft.UpdateRecord(first, first.Json);
            Check(!draft.Dirty, table.Key + " read is clean");
        }
        var wars = ScenarioRecordTable.All.Single(t => t.Key == "Wars");
        var pair = draft.SnapshotRows(wars).Single(r => r.Title.Contains("RUS / UKR"));
        var source = draft.ReadRecord(wars, pair.Index);
        Reject(() => draft.UpdateRecord(source, Change(source, "Id", 236)), "war id");
        Reject(() => draft.UpdateRecord(source, Change(source, "AttackerId", 237)), "moving a war to an unrelated state");
        Reject(() => draft.UpdateRecord(source, Change(source, "Intensity", 3)), "unknown escalation level");
        Reject(() => draft.UpdateRecord(source, Change(source, "AttackerWarSupport", 1.01)), "war support above 100%");
        Reject(() => draft.UpdateRecord(source, Change(source, "StartedDay", 5)), "future start of an active war");
        Reject(() => draft.UpdateRecord(source, Change(source, "Ended", true)), "bypassing the settlement");
        var army = Row(draft, "Armies");
        Reject(() => draft.UpdateRecord(army, Change(army, "Personnel", 5000000)), "overfilled division");
        Check(!draft.Dirty && source == draft.ReadRecord(wars, pair.Index), "invalid edits leave the source untouched");

        var updated = ScenarioJsonFields.Object(source.Json);
        updated["Name"] = "Workshop test";
        updated["AttackerWarSupport"] = .57;
        updated["DefenderWarSupport"] = .62;
        updated["AiNegotiationUnlockDay"] = 120;
        draft.UpdateRecord(source, updated.ToJsonString());
        Check(draft.Dirty, "multi-field change is one operation");
        Reject(() => draft.UpdateRecord(source, source.Json), "stale window");
        draft.Undo();
        Check(!draft.Dirty && source == draft.ReadRecord(wars, pair.Index), "undo restores the exact record");
        draft.Redo();
        ChangeFirst(draft, "Organizations", "Budget", 1.75);
        ChangeFirst(draft, "Armies", "Experience", .68);
        ChangeFirst(draft, "Fleets", "Readiness", .81);
        ChangeFirst(draft, "SupportFormations", "Experience", .23);
        ChangeFirst(draft, "ArmyGroups", "Commander", "Trial");
        ChangeFirst(draft, "Sponsorships", "Level", 1);
        ChangeFirst(draft, "LandArrangements", "RentPerYear", .375);
        ChangeFirst(draft, "TradeRoutes", "Volume", 2.25);
        var saved = draft.Export();
        var loaded = SaveSystem.ImportScenarioJson(saved, draft.Id, draft.ProvinceCount);
        var war = loaded.Wars.Single(w => w.Name == "Workshop test");
        Check(war.AttackerWarSupport == .57f && war.DefenderWarSupport == .62f &&
            war.AiNegotiationUnlockDay == 120 && !war.Ended, "a live conflict survives in the snapshot");
        Check(loaded.Organizations.First().Budget == 1.75f && loaded.LandArrangements.First().RentPerYear == .375f &&
            loaded.Sponsorships.First().Level == 1, "organization, lease and sponsorship values persist");
        Check(loaded.Armies.First().Experience == .68f && loaded.SupportFormations.First().Experience == .23f &&
            loaded.ArmyGroups.First().Commander == "Trial" && loaded.Fleets.First().Readiness == .81f,
            "force records reach play");
        Check(loaded.TradeRoutes.First().Volume == 2.25f, "opening trade route reaches play");
        Check(CampaignFingerprint.Of(world) == original, "the running world did not change");
        if (!ScenarioWorldCheck.AttachMap(loaded, out warning)) throw new InvalidOperationException(warning);
        loaded.IsPaused = false;
        loaded.TickDay();
        Check(loaded.ElapsedDays == 1 && loaded.SimulationFault.Length == 0, "the edited campaign plays a day");
    }

    private static ScenarioMapDraft.StoredRow Row(ScenarioMapDraft draft, string key) =>
        draft.ReadRecord(ScenarioRecordTable.All.Single(t => t.Key == key), 0);

    private static void ChangeFirst(ScenarioMapDraft draft, string table, string key, JsonNode value)
    {
        var source = Row(draft, table);
        draft.UpdateRecord(source, Change(source, key, value));
    }

    private static string Change(ScenarioMapDraft.StoredRow source, string key, JsonNode value)
    {
        var next = ScenarioJsonFields.Object(source.Json);
        next[key] = value;
        return next.ToJsonString();
    }
}
