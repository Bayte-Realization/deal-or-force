// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioMapDraft
{
    // Null edits leave that direction alone. Blank fields on a new mission use
    // the real campaign quote, including the sender's price for weekly upkeep.
    internal sealed record MissionEdit(bool Active, int? DaysLeft = null, float? Political = null,
        float? Cash = null, float? Goodwill = null, float? Cap = null);
    internal sealed record MissionEdits(MissionEdit First, MissionEdit Second);
    internal sealed record SavedMissions(int Today, DiplomaticMission First, DiplomaticMission Second);

    internal SavedMissions ReadSnapshotMissions(SavedPair source)
    {
        var pair = SaveSystem.ScenarioPair(ScenarioJsonFields.Object(source.Json));
        var first = SnapshotCountry(source.First);
        return new(SnapshotDay, DiplomaticOutreach.Of(pair, first), DiplomaticOutreach.Of(pair, pair.Other(first)));
    }

    private static void ApplyMissions(Campaign world, DiplomaticRelation pair, int first, JsonObject row, MissionEdits edits)
    {
        RequireUniqueFields(row);
        if (edits.First is not null) ApplyMission(world, pair, first, row, edits.First);
        if (edits.Second is not null) ApplyMission(world, pair, pair.Other(first), row, edits.Second);
    }

    private static void ApplyMission(Campaign world, DiplomaticRelation pair, int issuer, JsonObject row, MissionEdit edit)
    {
        var key = StoredName(row, issuer == pair.A ? "MissionByA" : "MissionByB");
        var mission = DiplomaticOutreach.Of(pair, issuer);
        if (!edit.Active)
        {
            if (mission is null) throw new InvalidDataException(Loc.Get("There is no diplomatic mission to recall."));
            row[key] = null;
            return;
        }
        var prior = mission is null ? null : SaveSystem.BlankScenarioNode(mission).AsObject();
        mission ??= StartMission(world, pair, issuer);
        if (edit.DaysLeft is int days)
        {
            if (days < 1 || (long)world.ElapsedDays + days > int.MaxValue) throw InvalidPeriod();
            mission.EndsDay = world.ElapsedDays + days;
        }
        mission.WeeklyPoliticalCost = edit.Political ?? mission.WeeklyPoliticalCost;
        mission.WeeklyCash = edit.Cash ?? mission.WeeklyCash;
        mission.WeeklyOpinion = edit.Goodwill ?? mission.WeeklyOpinion;
        mission.OpinionCap = edit.Cap ?? mission.OpinionCap;
        CheckPrices(mission);
        var updated = SaveSystem.BlankScenarioNode(mission).AsObject();
        if (prior is not null && row[key] is JsonObject original) CopyPairChanges(original, prior, updated);
        else row[key] = updated;
    }

    private static DiplomaticMission StartMission(Campaign world, DiplomaticRelation pair, int issuer)
    {
        if (!world.Defines.DiplomaticMissionsEnabled) throw new InvalidDataException(Loc.Get("scenario.pair.mission_off"));
        var target = pair.Other(issuer);
        var action = pair.LastActionDay;
        // The command runs only on CommitPair's isolated preview. Copy just the assignment,
        // keeping the snapshot's accounts and the other sender's cooldown intact.
        var send = new ImproveRelationsCommand { IssuerId = issuer, TargetId = target };
        send.Apply(world);
        if (!send.Changed)
            throw new InvalidDataException(send.Refusal.Length > 0 ? send.Refusal : Loc.Get("scenario.pair.mission_off"));
        pair.LastActionDay = action;
        return DiplomaticOutreach.Of(pair, issuer);
    }

    private static InvalidDataException InvalidPeriod() => new(Loc.Get("scenario.pair.mission_period"));

    private static void CheckPrices(DiplomaticMission mission)
    {
        static bool Valid(float n) => float.IsFinite(n) && n >= 0;
        if (!Valid(mission.WeeklyPoliticalCost) || !Valid(mission.WeeklyCash) || !Valid(mission.WeeklyOpinion) ||
            !Valid(mission.OpinionCap) || mission.OpinionCap > 50)
            throw new InvalidDataException(Loc.Get("scenario.pair.mission_prices"));
    }

    // Both the form and JSON pass here before the single undo record is created.
    // Imported data in an untouched direction remains available for repair.
    private static void CheckMissions(Campaign world, JsonObject before, JsonObject after)
    {
        DiplomaticRelation pair = null;
        void Check(string suffix)
        {
            var key = "MissionBy" + suffix;
            if (after[StoredName(after, key)] is not JsonObject saved) return;
            var prior = before is null ? null : before[StoredName(before, key)] as JsonObject;
            if (JsonNode.DeepEquals(prior, saved) && SameField(before, after, "EmbargoBy" + suffix)) return;
            RequireUniqueFields(saved);
            pair ??= SaveSystem.ScenarioPair(after);
            var issuer = suffix == "A" ? pair.A : pair.B;
            var mission = DiplomaticOutreach.Of(pair, issuer);
            var retimed = !SameField(prior, saved, "EndsDay") || !SameField(prior, saved, "StartedDay");
            CheckMandate(world, pair, issuer, mission, retimed);
        }
        Check("A");
        Check("B");
    }

    private static bool SameField(JsonObject old, JsonObject next, string name) =>
        old is not null && JsonNode.DeepEquals(old[StoredName(old, name)], next[StoredName(next, name)]);

    private static void CheckMandate(Campaign world, DiplomaticRelation pair, int issuer, DiplomaticMission mission, bool retimed)
    {
        var target = pair.Other(issuer);
        if (!world.Defines.DiplomaticMissionsEnabled) throw new InvalidDataException(Loc.Get("scenario.pair.mission_off"));
        if (pair.Dormant || world.Fallen.Contains(issuer) || world.Fallen.Contains(target) ||
            world.NationById(issuer) is not { Population: > 0 } || world.NationById(target) is not { Population: > 0 })
            throw new InvalidDataException(Loc.Get("Choose an existing foreign country."));
        if (CampaignDiplomacy.AtWar(world, issuer, target))
            throw new InvalidDataException(Loc.Get("End the war before sending a goodwill mission."));
        if (pair.EmbargoBy(issuer))
            throw new InvalidDataException(Loc.Format("scenario.pair.mission_embargo", world.NationById(issuer).Tag));
        if (DiplomaticOutreach.Of(CampaignDiplomacy.Peek(world, issuer, target), issuer) is null &&
            new DiplomaticOutreach.OfferScan(world, issuer).Count(world, issuer) >= Math.Clamp(world.Defines.DiplomaticMissionLimit, 1, 12))
            throw new InvalidDataException(Loc.Get("Recall a diplomatic mission before opening another."));
        CheckPrices(mission);
        var total = (long)mission.EndsDay - mission.StartedDay;
        var paidSpan = (long)mission.LastPaidDay - mission.StartedDay;
        if (mission.EndsDay <= world.ElapsedDays || mission.LastPaidDay > world.ElapsedDays || paidSpan < 0 ||
            mission.PaidWeeks < 0 || mission.PaidWeeks > paidSpan / 7 || retimed && (total is < 14 or > 730))
            throw InvalidPeriod();
    }
}
