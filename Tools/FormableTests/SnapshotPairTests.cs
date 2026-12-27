// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;

internal static class SnapshotPairTests
{
    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception("stored pair " + message);
        Console.WriteLine("PASS stored pair " + message);
    }

    private static void Refuses(Action act, string message)
    {
        try { act(); }
        catch (InvalidDataException) { Check(true, message); return; }
        throw new Exception("accepted " + message);
    }

    public static void Run(ScenarioMapDraft draft)
    {
        var before = draft.ReadSnapshotPair("PAK", "IND");
        Check(before.Exists && draft.StoredPartners("IND").Contains("PAK"), "an actual opening rivalry can be found from either end");
        var edited = before.Terms with
        {
            Stance = DiplomaticStance.Friendly, Opinion = 44, Tension = 12.25f, Structural = 9,
            Trade = false, Pact = true, TruceDays = 30,
            First = new(23, true, false, false), Second = new(7, false, true, true)
        };
        draft.EditSnapshotPair(before, edited);
        Check(draft.Dirty, "one change covers all terms");
        var restored = SaveSystem.ImportScenarioJson(draft.Export(), draft.Id, draft.ProvinceCount);
        var first = restored.NationByTag("PAK").Id;
        var second = restored.NationByTag("IND").Id;
        var pair = CampaignDiplomacy.Peek(restored, first, second);
        OpinionSystem.Settle(restored, pair);
        Check(Math.Abs(pair.Opinion - 44) < .055f && pair.Reasons.Any(r => r.Id == "historic_rivalry") &&
            pair.Reasons.Any(r => r.Id == "opening_goodwill"), "requested score survives recalculation without deleting past events");
        Check(pair.GrievanceOf(first) == 23 && pair.GrievanceOf(second) == 7 &&
            pair.GuaranteedBy(first) && !pair.GuaranteedBy(second) &&
            !pair.GrantsMilitaryAccess(first) && pair.GrantsMilitaryAccess(second) &&
            !pair.EmbargoBy(first) && pair.EmbargoBy(second) && !pair.TradeAgreement &&
            pair.TruceUntil == restored.ElapsedDays + 30 && pair.NonAggressionPact && pair.Tension == 12.25f,
            "both directions, tension, truce and pact survive world.json");
        var swapped = draft.ReadSnapshotPair("IND", "PAK");
        Check(swapped.Terms.Second == edited.First && swapped.Terms.First == edited.Second, "country order preserves direction");
        Refuses(() => draft.EditSnapshotPair(before, edited), "stale editor cannot overwrite another change");
        Refuses(() => draft.EditSnapshotPair(swapped, swapped.Terms with { Trade = true }), "a new trade deal cannot coexist with an embargo");
        Refuses(() => draft.EditSnapshotPair(swapped, swapped.Terms with { Stance = DiplomaticStance.AtWar }), "a stance alone cannot fabricate a war");
        Refuses(() => draft.EditSnapshotPair(swapped, swapped.Terms with { Structural = float.NaN }), "a nonfinite field is rejected");
        var patch = JsonNode.Parse(swapped.Json);
        patch["A"] = 900;
        Refuses(() => draft.EditSnapshotPair(swapped, patch.ToJsonString()), "pair identity is protected");
        patch = JsonNode.Parse(swapped.Json);
        patch["LastActionDay"] = -45;
        patch["custom_notes"] = "untouched";
        draft.EditSnapshotPair(swapped, patch.ToJsonString());
        var changed = draft.ReadSnapshotPair("IND", "PAK");
        draft.EditSnapshotPair(changed, changed.Terms with { Opinion = -23 });
        var after = JsonNode.Parse(draft.ReadSnapshotPair("PAK", "IND").Json);
        Check(after["custom_notes"].ToString() == "untouched" && (int)after["LastActionDay"] == -45 &&
            Math.Abs((float)after["Opinion"] + 23) < .051f, "a guided correction preserves advanced settings and extensions");
        draft.Undo(); draft.Undo(); draft.Undo();
        Check(before == draft.ReadSnapshotPair("PAK","IND") && !draft.Dirty, "undo restores the exact source");
        draft.Redo();
        Check(swapped == draft.ReadSnapshotPair("IND","PAK"), "redo restores the edited pair");
        draft.Undo();
        var unknown = draft.ReadSnapshotPair("CPV", "URY");
        Check(!unknown.Exists, "inspecting two strangers does not create an entry");
        draft.EditSnapshotPair(unknown, unknown.Terms with { Stance = DiplomaticStance.Allied, Trade = true, Opinion = 12 });
        Check(draft.StoredPartners("CPV").Contains("URY") && draft.ReadSnapshotPair("URY","CPV").Terms.Trade,
            "new relations have typed terms");
        draft.Undo();
        Check(!draft.ReadSnapshotPair("CPV","URY").Exists, "undo for a new relation removes the record");
        draft.SetNeutralStart(true);
        Refuses(() => draft.EditSnapshotPair(before, edited), "neutral reset cannot silently mask edits");
        draft.Undo();
    }
}
