using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>
/// A private entry written at a handover. Historical facts only, like the rest of the
/// chronicle. This never governs a country, and is intentionally outside the gameplay
/// fingerprint. Two readings at most keep a modded programme from filling the journal.
/// </summary>
internal sealed record SuccessionBrief(
    int Owner, string Previous, string Incoming, string Cause, bool Cabinet, string EraKey, string RegionId,
    string RegionName, string Decision, string Programme, int Began, int Expires, SuccessionEffect First, SuccessionEffect Second)
{
    internal const string Kind = "decision_handover";

    internal static SuccessionBrief Before(Campaign c, Nation nation, bool cabinet, string cause)
    {
        if (string.IsNullOrEmpty(cause) || nation.Movement is not null || nation.Modifiers.Count == 0 ||
            nation.DecisionAvailableDay.Count == 0 || !GovernmentCatalog.Knows(nation.Government)) return null;

        var province = CapitalCore.EffectiveProvinceId(c, nation);
        if (province <= 0 || c.StateByMapIndex(c.ProvinceMap.ProvinceToState[province]) is not { } region ||
            region.NationMapIndex != nation.MapIndex) return null;

        // A cooldown alone is neither a history of a vote nor the duration of a policy.
        // Look back through this administration's recorded decisions, newest first. A
        // revoked, refreshed, expired or no longer identifiable grant cannot stand in for one.
        int since = cabinet ? nation.HeadOfGovernmentSinceDay : nation.HeadOfStateSinceDay;
        var rows = c.Chronicle.Entries;
        for (int i = rows.Count - 1; i >= 0; --i)
        {
            var row = rows[i];
            if (row.Day < since) break;
            if (row.Kind != "decision_taken" || row.ActorId != nation.Id || row.Day > c.ElapsedDays) continue;
            if (Policy(c, nation, row) is not { } policy) continue;
            var previous = cabinet ? Rulers.HeadOfGovernment(c, nation) : Rulers.HeadOfState(c, nation);
            if (string.IsNullOrWhiteSpace(previous.Name)) return null;
            SuccessionEffect first = null, second = null;
            foreach (var key in NationalModifiers.Keys)
            {
                if (!policy.Definition.Modifiers.TryGetValue(key.Id, out var value) ||
                    !float.IsFinite(value) || value == 0f) continue;
                if (first is null) first = new(key.Id, value);
                else { second = new(key.Id, value); break; }
            }
            return new(nation.Id, previous.Name, "", cause, cabinet, Setting(c), region.Id, region.Name,
                row.Subject, policy.Definition.Name, row.Day, policy.Active.ExpiresDay, first, second);
        }
        return null;
    }

    // The fixed 2024 world has no progression ladder. Its bookmark is the historical
    // context, even when another scenario's era catalogue happens to be loaded.
    private static string Setting(Campaign c)
    {
        string era = c.HistoricalEra?.Id ?? c.ScenarioMeta?.Era;
        if (!string.IsNullOrEmpty(era)) return "era." + era;
        if (!string.IsNullOrEmpty(c.ScenarioMeta?.EraName)) return c.ScenarioMeta.EraName;
        if (!string.IsNullOrEmpty(c.ScenarioMeta?.ScenarioName)) return c.ScenarioMeta.ScenarioName;
        return c.ScenarioId == ScenarioHistory.BaseScenarioId ? "The world in 2024" : c.ScenarioId;
    }

    private static (ModifierDefinition Definition, ActiveModifier Active)? Policy(Campaign c, Nation nation,
        ChronicleEntry row)
    {
        foreach (var decision in DecisionCatalog.All)
        {
            if (decision.Name != row.Subject || decision.Effect is null ||
                !nation.DecisionAvailableDay.TryGetValue(decision.Id, out var ready) ||
                (long)ready - decision.CooldownDays != row.Day) continue;
            foreach (var grant in decision.Effect.Grants)
            {
                var definition = ModifierCatalog.Get(grant.Id);
                if (definition is null) continue;
                int duration = grant.Days > 0 ? grant.Days : definition.Days;
                long end = (long)row.Day + duration;
                if (duration <= 0 || end <= c.ElapsedDays) continue;
                foreach (var active in nation.Modifiers)
                    if (active.GrantedDay == row.Day && active.ExpiresDay == end &&
                        string.Equals(active.Id, grant.Id, StringComparison.OrdinalIgnoreCase))
                        return (definition, active);
            }
        }
        return null;
    }

    internal void Record(Campaign c, Nation nation, string incoming)
    {
        if (string.IsNullOrWhiteSpace(incoming) || incoming == Previous) return;
        c.Chronicle.RecordHandover(c, nation, this with { Incoming = incoming });
    }

    internal string Describe(Campaign c, ChronicleEntry entry)
    {
        var regionKey = "region." + RegionId + ".name";
        var location = Loc.Has(regionKey) ? Loc.Get(regionKey) : Loc.Get(RegionName);
        var era = EraKey?.StartsWith("era.", StringComparison.Ordinal) == true && !Loc.Has(EraKey)
            ? EraKey[4..].Replace('_', ' ') : Loc.Get(EraKey);
        string reason = Cause switch
        {
            "ruler_died" => "succession.death",
            "election_transfer" => "succession.election",
            "appointment" => "succession.appointment",
            _ => "succession.change"
        };
        var firstDay = Loc.Format("succession.first",
            entry.Date.Display(c.Calendar), era, location);
        var transition = Loc.Format(reason, Previous, Incoming,
            Loc.Get(Cabinet ? "succession.cabinet" : "succession.state"));
        var policy = Loc.Format("succession.policy", Loc.Get(Decision),
            DateText(c, entry, Began), DateText(c, entry, Expires));
        var lines = new List<string> { firstDay, transition, policy };
        var effects = new Dictionary<string, float>(2);
        if (First is { Id.Length: > 0 }) effects[First.Id] = First.Value;
        if (Second is { Id.Length: > 0 }) effects[Second.Id] = Second.Value;
        var detail = string.Join(" · ", NationalModifiers.Lines(effects));
        if (Programme != Decision && !string.IsNullOrWhiteSpace(Programme))
            detail = detail.Length > 0 ? Loc.Get(Programme) + " · " + detail : Loc.Get(Programme);
        if (detail.Length > 0) lines.Add(detail);
        return string.Join("\n", lines);
    }

    private static string DateText(Campaign c, ChronicleEntry entry, int day)
    {
        var date = entry.Date;
        if (date.Year is >= -9999 and <= 9999)
        {
            var original = new HistoricalDate(date.Year, date.Month, date.Day);
            long number = original.DayNumber + (long)day - entry.Day;
            if (number >= new HistoricalDate(-9999, 1, 1).DayNumber &&
                number <= new HistoricalDate(9999, 12, 31).DayNumber)
            {
                var value = HistoricalDate.FromDayNumber((int)number);
                return new GameDate(value.Year, value.Month, value.Day).Display(c.Calendar);
            }
        }
        return Loc.Format("succession.day", day);
    }
}

internal sealed record SuccessionEffect(string Id, float Value);

public sealed partial class WorldChronicle
{
    internal void RecordHandover(Campaign c, Nation nation, SuccessionBrief brief) =>
        Push(new ChronicleEntry(_next++, c.ElapsedDays, c.Date, SuccessionBrief.Kind, nation.Id, -1,
            nation.Name, "", "", "", false) { Handover = brief });

    // Frozen v2 stream readers consume exactly fourteen values in each chronicle row.
    // Only the private rows still present in the bounded ring need extra presentation facts.
    internal static Dictionary<long, SuccessionBrief> CaptureHandovers(List<ChronicleEntry> rows)
    {
        Dictionary<long, SuccessionBrief> details = null;
        foreach (var row in rows)
            if (row is { Public: false, Kind: SuccessionBrief.Kind, Handover: { } note })
                (details ??= new())[row.Sequence] = note;
        return details;
    }
}
