using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>
/// A private entry written at a handover. Historical facts only, like the rest of the
/// chronicle. This never governs a country, and is intentionally outside the gameplay
/// fingerprint. Two readings at most keep a modded programme from filling the journal.
/// </summary>
internal sealed record SuccessionBrief
{
    internal const string Kind = "decision_handover";

    // Keep the names and declaration order of the v2 private handover table.
    public int Owner { get; init; }
    public string Previous { get; init; }
    public string Incoming { get; init; }
    public string Cause { get; init; }
    public bool Cabinet { get; init; }
    public string EraKey { get; init; }
    public string RegionId { get; init; }
    public string RegionName { get; init; }
    public string Decision { get; init; }
    public string Programme { get; init; }
    public int Began { get; init; }
    public int Expires { get; init; }
    public SuccessionEffect First { get; init; }
    public SuccessionEffect Second { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PortHandover Port { get; init; }

    // The v2 reader populates the optional fields above in their existing order.
    public SuccessionBrief() { }

    private readonly record struct Change(Campaign World, Nation Country, bool Cabinet, string Cause);

    private SuccessionBrief(Change change, string previous, PortHandover port)
    {
        Owner = change.Country.Id;
        Previous = previous;
        Incoming = "";
        Cause = change.Cause;
        Cabinet = change.Cabinet;
        EraKey = Setting(change.World);
        Port = port;
    }

    internal static SuccessionBrief Before(Campaign c, Nation nation, bool cabinet, string cause)
    {
        if (string.IsNullOrEmpty(cause) || nation.Movement is not null) return null;
        var port = c.DeferredDecisions.InheritedPort(c, nation, cabinet);
        bool hasGrants = nation.Modifiers.Count > 0 && nation.DecisionAvailableDay.Count > 0;
        if (!hasGrants && port is null) return null;
        if (!GovernmentCatalog.Knows(nation.Government)) return null;
        return Inheritance(new(c, nation, cabinet, cause), port, hasGrants ? Seat(c, nation) : null);
    }

    private static SuccessionBrief Inheritance(Change change, PortHandover port, ScenarioState seat)
    {
        var (world, country, cabinet, _) = change;
        var policy = seat is null ? null : LatestPolicy(change);
        if (policy is null && port is null) return null;
        var previous = cabinet ? Rulers.HeadOfGovernment(world, country) : Rulers.HeadOfState(world, country);
        if (string.IsNullOrWhiteSpace(previous.Name)) return null;
        if (policy is not { } grant) return PortOnly(change, previous.Name, port);

        // A live programme keeps its own seat even with a court at another port.
        var (first, second) = VisibleEffects(grant.Definition);
        return new SuccessionBrief(change, previous.Name, port)
        {
            RegionId = seat.Id, RegionName = seat.Name,
            Decision = grant.Row.Subject, Programme = grant.Definition.Name,
            Began = grant.Row.Day, Expires = grant.Expires, First = first, Second = second
        };
    }

    private static SuccessionBrief PortOnly(Change change, string previous, PortHandover port) =>
        new(change, previous, port)
        {
            RegionId = port.RegionId, RegionName = port.RegionName,
            Decision = port.Question, Began = port.Day,
            Expires = port.End < 0 ? int.MaxValue : port.End
        };

    private static ScenarioState Seat(Campaign c, Nation nation)
    {
        int province = CapitalCore.EffectiveProvinceId(c, nation);
        if (province <= 0) return null;
        var region = c.StateByMapIndex(c.ProvinceMap.ProvinceToState[province]);
        return region?.NationMapIndex == nation.MapIndex ? region : null;
    }

    private static (SuccessionEffect First, SuccessionEffect Second) VisibleEffects(ModifierDefinition definition)
    {
        SuccessionEffect first = null;
        foreach (var key in NationalModifiers.Keys)
        {
            if (!definition.Modifiers.TryGetValue(key.Id, out float value)) continue;
            if (!float.IsFinite(value) || value == 0f) continue;
            if (first is not null) return (first, new SuccessionEffect(key.Id, value));
            first = new SuccessionEffect(key.Id, value);
        }
        return (first, null);
    }

    private readonly record struct Policy(ChronicleEntry Row, ModifierDefinition Definition, int Expires);

    // Check entries newest first. A cooldown alone cannot establish
    // either a vote or the duration of a surviving grant.
    private static Policy? LatestPolicy(Change change)
    {
        var (c, nation, cabinet, _) = change;
        int since = cabinet ? nation.HeadOfGovernmentSinceDay : nation.HeadOfStateSinceDay;
        var rows = c.Chronicle.Entries;
        for (int i = rows.Count - 1; i >= 0; --i)
        {
            var row = rows[i];
            if (row.Day < since) break;
            if (row.ActorId != nation.Id || row.Day > c.ElapsedDays) continue;
            // An outgoing ruler can sign a programme and leave on the same day.
            // Only later decisions belong to the incoming holder of that office.
            if (row.Day == since && row.Handover?.Cabinet == cabinet) break;
            if (row.Kind == "decision_taken" && FindGrant(c, nation, row) is { } policy) return policy;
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

    private static Policy? FindGrant(Campaign c, Nation nation, ChronicleEntry row)
    {
        foreach (var decision in DecisionCatalog.All)
        {
            if (!MatchesDecision(nation, row, decision)) continue;
            if (SurvivingGrant(c, nation, row, decision.Effect.Grants) is { } policy) return policy;
        }
        return null;
    }

    private static bool MatchesDecision(Nation nation, ChronicleEntry row, in DecisionDefinition decision) =>
        decision.Name == row.Subject && decision.Effect is not null &&
        nation.DecisionAvailableDay.TryGetValue(decision.Id, out int ready) &&
        (long)ready - decision.CooldownDays == row.Day;

    private static Policy? SurvivingGrant(Campaign c, Nation nation, ChronicleEntry row,
        IReadOnlyList<(string Id, int Days)> grants)
    {
        foreach (var grant in grants)
            if (ActiveGrant(c, nation, row, grant) is { } policy) return policy;
        return null;
    }

    private static bool SameGrant(ActiveModifier active, string id, int day, long end) =>
        active.GrantedDay == day && active.ExpiresDay == end &&
        string.Equals(active.Id, id, StringComparison.OrdinalIgnoreCase);

    private static Policy? ActiveGrant(Campaign c, Nation nation, ChronicleEntry row, (string Id, int Days) grant)
    {
        var definition = ModifierCatalog.Get(grant.Id);
        if (definition is null) return null;
        int duration = grant.Days > 0 ? grant.Days : definition.Days;
        long end = (long)row.Day + duration;
        if (duration <= 0 || end <= c.ElapsedDays) return null;
        foreach (var active in nation.Modifiers)
            if (SameGrant(active, grant.Id, row.Day, end))
                return new Policy(row, definition, active.ExpiresDay);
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
        string date = entry.Date.Display(c.Calendar);
        if (Port is not null && Programme is null)
            return Loc.Format("succession.port.day", date, era) + "\n" + Transition() + "\n" + Port.Describe(c, entry);
        var firstDay = Loc.Format("succession.first", date, era, location);
        var policy = Loc.Format("succession.policy", Loc.Get(Decision),
            DateText(c, entry, Began), DateText(c, entry, Expires));
        string summary = firstDay + "\n" + Transition() + "\n" + policy;
        var detail = ProgrammeDetail();
        if (detail.Length > 0) summary += "\n" + detail;
        return Port is null ? summary : summary + "\n" + Port.Describe(c, entry);
    }

    private string Transition()
    {
        string reason = Cause switch
        {
            "ruler_died" => "succession.death",
            "election_transfer" => "succession.election",
            "appointment" => "succession.appointment",
            _ => "succession.change"
        };
        string office = Cabinet ? "succession.cabinet" : "succession.state";
        if (Port is not null)
            return Loc.Format(reason + ".handover", Loc.Get(Previous), Loc.Get(Incoming), Loc.Get(office));
        return Loc.Format(reason, Previous, Incoming, Loc.Get(office));
    }

    private string ProgrammeDetail()
    {
        var effects = new Dictionary<string, float>(2);
        if (First is { Id.Length: > 0 }) effects[First.Id] = First.Value;
        if (Second is { Id.Length: > 0 }) effects[Second.Id] = Second.Value;
        var detail = string.Join(" · ", NationalModifiers.Lines(effects));
        if (Programme == Decision || string.IsNullOrWhiteSpace(Programme)) return detail;
        return detail.Length > 0 ? Loc.Get(Programme) + " · " + detail : Loc.Get(Programme);
    }

    internal static string DateText(Campaign c, ChronicleEntry entry, int day)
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

    // Port referrals belong to the same local desk as DeferredDecisions.
    // Keep an unrelated national programme when preparing a LAN snapshot.
    internal static void OmitPrivatePorts(Dictionary<long, SuccessionBrief> details)
    {
        if (details is null) return;
        foreach (var (sequence, note) in details)
        {
            if (note.Port is null) continue;
            if (note.Programme is null) details.Remove(sequence);
            else details[sequence] = note with { Port = null };
        }
    }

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
