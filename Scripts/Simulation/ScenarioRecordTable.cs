// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

internal sealed record ScenarioRecord(ScenarioRecordTable Table, int Index, string Json, long Revision, int Day);
internal readonly record struct ScenarioRecordLabel(int Index, string Title, string Search);
internal sealed record ScenarioRecordBook(
    IReadOnlyList<ScenarioRecordTable> Tables, bool NeutralStart,
    Func<ScenarioRecordTable, int> Count, Func<ScenarioRecordTable, ScenarioRecordLabel[]> Rows,
    Func<ScenarioRecordTable, int, ScenarioRecord> Read, Action<ScenarioRecord, string> Update);

/// <summary>Fields that can change within one saved record without rebuilding
/// the world graph. References and derived values stay with their owning system.</summary>
internal sealed record ScenarioRecordField(string Key, ScenarioRecordField.Format Kind, double Min = 0, double Max = 0)
{
    internal enum Format { Text, Count, Fraction, Amount, Optional, Relation, Tags, Belligerents }
    internal static readonly string[] Relations = ["war", "truce", "peace"];

    internal string Title => Loc.Get($"scenario.record.field.{Key}");

    internal void Validate(JsonNode node)
    {
        switch (Kind)
        {
            case Format.Belligerents:
                // FactionPage validates the combined roster after both sides have been edited.
                if (node is not JsonArray) throw new InvalidDataException(Loc.Get("scenario.faction.contingent"));
                break;
            case Format.Tags:
                if (node is not JsonArray list || !list.All(IsTag))
                    throw new InvalidDataException(Loc.Get("scenario.faction.tags"));
                break;
            case Format.Relation:
                if (!Relations.Contains(StringValue(node)))
                    throw new InvalidDataException(Loc.Get("scenario.faction.stance"));
                break;
            case Format.Text:
            case Format.Optional:
                var text = StringValue(node);
                if (text.Any(char.IsControl) || (Kind == Format.Text && string.IsNullOrWhiteSpace(text)))
                    throw new InvalidDataException(Loc.Get("scenario.record.text"));
                break;
            default:
                ValidateNumber(node);
                break;
        }
    }

    private static bool IsTag(JsonNode item) => item is JsonValue tag && tag.TryGetValue<string>(out _);

    private static string StringValue(JsonNode node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text
            : throw new InvalidDataException(Loc.Get("scenario.record.text"));

    private void ValidateNumber(JsonNode node)
    {
        if (node is not JsonValue value || !value.TryGetValue<double>(out var number)) throw Invalid();
        if (!double.IsFinite(number) || number < Min || number > Max) throw Invalid();
        if (Kind == Format.Count && !value.TryGetValue<int>(out _)) throw Invalid();
    }

    private InvalidDataException Invalid() => new(Loc.Format("scenario.record.range", Title, Min, Max));
}

internal sealed record ScenarioRecordTable(string Key, string[] Countries, ScenarioRecordField[] Fields)
{
    internal string Title => Loc.Get($"scenario.record.table.{Key}");
    private static ScenarioRecordField Text(string key) => new(key, ScenarioRecordField.Format.Text);
    private static ScenarioRecordField Rate(string key) => new(key, ScenarioRecordField.Format.Fraction, 0, 1);
    private static ScenarioRecordField Amount(string key) => new(key, ScenarioRecordField.Format.Amount, 0, 1e12);
    private static ScenarioRecordField Count(string key, int min = 0, int max = 10_000_000) =>
        new(key, ScenarioRecordField.Format.Count, min, max);
    private static ScenarioRecordField Day(string key) => Count(key, -3_650_000, 3_650_000);

    private static readonly ScenarioRecordField[] Training =
        [Count("DurationDays", 1), Count("TrainedDays"), Amount("PaidCost")];

    internal static readonly IReadOnlyList<ScenarioRecordTable> All = new ScenarioRecordTable[]
    {
        new("Wars", ["AttackerId", "DefenderId"],
            [Text("Name"), Rate("AttackerWarSupport"), Rate("DefenderWarSupport"), Count("Intensity", 0, 2),
             Day("StartedDay"), Day("AiNegotiationUnlockDay"), Day("LimitedUntilDay")]),
        new("Organizations", ["FounderId"],
            [Text("Name"), Amount("Budget"), Rate("Cohesion"), Day("FoundedDay")]),
        new("LandArrangements", ["OwnerId", "HolderId"],
            [Amount("RentPerYear"), Day("StartDay"), Day("EndDay"), Count("UnpaidWeeks")]),
        new("Sponsorships", ["SponsorId", "ClientId"],
            [Count("Level", 1, 3), Day("StartedDay"), Day("CommittedUntilDay"), Count("UnpaidWeeks")]),
        new("Armies", ["NationId"],
            [Text("Name"), Count("Personnel"), Count("MaxPersonnel", 1), Rate("Organisation"), Rate("Strength"),
             Rate("Equipment"), Rate("Experience"), Rate("Cohesion"), Rate("Planning"), Rate("Entrenchment"),
             Rate("SupplyLevel"), Rate("Recon"), Rate("Engineers"), Rate("Artillery"), Day("ReadyDay")]),
        new("ArmyGroups", ["NationId"],
            [Text("Name"), Text("Commander"), Rate("StaffSkill"), Count("Victories"), Count("Defeats"), Day("CommanderSinceDay")]),
        new("SupportFormations", ["NationId"], [Rate("Strength"), Rate("Experience"), Count("DeployDaysLeft")]),
        new("Fleets", ["NationId"],
            [Text("Name"), Rate("Strength"), Rate("Experience"), Rate("Organisation"), Rate("Supply"), Rate("Readiness"),
             Count("Hulls", 1), Count("Establishment", 1), Day("ReadyDay")]),
        new("Recruitment", ["NationId"], Training),
        new("SupportOrders", ["NationId"], Training),
        new("Construction", ["NationId"],
            [Amount("Cost"), Amount("Paid"), Count("DurationDays", 1), Amount("ProgressDays")]),
        new("TradeRoutes", ["SellerId", "BuyerId"], [Amount("Volume"), Amount("Value")]),
        new("DealOffers", ["FromId", "ToId"], [Day("CreatedDay"), Day("ExpiresDay")]),
        new("UltimatumPapers", ["FromId", "ToId"], [Day("CreatedDay"), Day("ExpiresDay"), Amount("Reparations")])
    };

    internal JsonObject CheckedEdit(JsonObject before, JsonObject next, int today)
    {
        if (next.Count != before.Count) throw Locked(Key);
        var changed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, original) in before)
        {
            if (!next.TryGetPropertyValue(key, out var value)) throw Locked(key);
            if (JsonNode.DeepEquals(original, value)) continue;
            var field = Fields.FirstOrDefault(x => x.Key == key) ?? throw Locked(key);
            field.Validate(value);
            changed.Add(key);
        }
        ValidateDates(changed, next, today);
        CheckTotals(changed, next);
        // Even equivalent spellings of protected fields must keep their native
        // JSON type. Copy only explicitly validated scalar changes.
        var result = before.DeepClone().AsObject();
        foreach (var key in changed) result[key] = next[key]?.DeepClone();
        return result;
    }

    private static InvalidDataException Locked(string key) =>
        new(Loc.Format("scenario.record.locked", key));

    private static void ValidateDates(HashSet<string> changed, JsonObject row, int today)
    {
        foreach (var key in new[] { "FoundedDay", "StartedDay", "StartDay", "CreatedDay", "CommanderSinceDay" })
            if (changed.Contains(key) && row[key].GetValue<int>() > today)
                throw new InvalidDataException(Loc.Format("scenario.record.future", key, today));
        if (changed.Contains("LimitedUntilDay") && row["Limited"]?.GetValue<bool>() != true)
            throw Locked("LimitedUntilDay");
    }

    private static void CheckTotals(HashSet<string> changed, JsonObject row)
    {
        void Ordered(string left, string right)
        {
            if (!changed.Contains(left) && !changed.Contains(right)) return;
            if (row[left] is null || row[right] is null) return;
            if (row[left].GetValue<double>() <= row[right].GetValue<double>()) return;
            throw new InvalidDataException(Loc.Format("scenario.record.order",
                Loc.Get("scenario.record.field." + left), Loc.Get("scenario.record.field." + right)));
        }
        Ordered("Personnel", "MaxPersonnel");
        Ordered("Hulls", "Establishment");
        Ordered("ProgressDays", "DurationDays");
        Ordered("TrainedDays", "DurationDays");
        Ordered("Paid", "Cost");
        Ordered("CreatedDay", "ExpiresDay");
        if (row["EndDay"]?.GetValue<int>() >= 0) Ordered("StartDay", "EndDay");
    }
}
