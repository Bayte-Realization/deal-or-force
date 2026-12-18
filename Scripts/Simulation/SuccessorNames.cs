using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DealOrForce.Simulation;

public sealed partial class LateModernEra
{
    internal string PreviousOfficeEra => Ladder[Math.Max(0, Clock.Index - 1)].Id;

    // A list of candidates keeps one draw for its whole cohort. Opening the list
    // later in the same transition must not reroll a slot the player already saw.
    internal float OfficeBlendAt(Campaign c, int? cohortYear)
    {
        if (cohortYear is not int year || Clock.EnteredDay < 0) return Transition;
        var sinceJanuary = new HistoricalDate(c.Date.Year, c.Date.Month, c.Date.Day).DayNumber -
                           new HistoricalDate(year, 1, 1).DayNumber;
        var day = Math.Clamp(c.ElapsedDays - sinceJanuary, 0, c.ElapsedDays);
        return (float)Clock.Blend(day - day % 7, Ladder);
    }
}

internal enum NewOffice { State, Government, Candidate }

/// <summary>Data for a newly generated officeholder only. No campaign RNG or saved identity is readjusted.</summary>
internal static class SuccessorNames
{
    private readonly record struct Roles(string State, string Government, string Candidate, string OnlyGovernment);
    private static readonly Dictionary<string, string> Scenarios = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Dictionary<string, float>> Profiles = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Roles> Offices = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Roles> Institutions = new(StringComparer.OrdinalIgnoreCase);

    internal static void Reset()
    {
        Scenarios.Clear();
        Profiles.Clear();
        Offices.Clear();
        Institutions.Clear();
    }

    internal static void Merge(JsonElement root, List<string> errors)
    {
        if (!root.TryGetProperty("successor_names", out var data)) return;
        if (data.ValueKind != JsonValueKind.Object)
        {
            errors?.Add("common/rulers: successor_names must be an object.");
            return;
        }
        if (GameDataLoader.IsRemoved(data)) { Reset(); return; }
        if (data.TryGetProperty("scenarios", out var scenarios) && scenarios.ValueKind == JsonValueKind.Object)
            foreach (var item in scenarios.EnumerateObject())
            {
                if (GameDataLoader.IsRemoved(item.Value)) Scenarios.Remove(item.Name);
                else if (item.Value.ValueKind == JsonValueKind.String) Scenarios[item.Name] = item.Value.GetString() ?? "";
                else errors?.Add($"successor_names.scenarios.{item.Name}: expected clock or an era id.");
            }
        if (data.TryGetProperty("profiles", out var profiles) && profiles.ValueKind == JsonValueKind.Object)
            foreach (var item in profiles.EnumerateObject())
            {
                if (GameDataLoader.IsRemoved(item.Value)) { Profiles.Remove(item.Name); continue; }
                if (item.Value.ValueKind != JsonValueKind.Object)
                {
                    errors?.Add($"successor_names.profiles.{item.Name}: expected era weights.");
                    continue;
                }
                if (!Profiles.TryGetValue(item.Name, out var weights))
                    Profiles[item.Name] = weights = new(StringComparer.OrdinalIgnoreCase);
                foreach (var cell in item.Value.EnumerateObject())
                {
                    if (GameDataLoader.IsRemoved(cell.Value)) { weights.Remove(cell.Name); continue; }
                    if (cell.Value.ValueKind == JsonValueKind.Number && cell.Value.TryGetSingle(out var chance) &&
                        float.IsFinite(chance) && chance is >= 0f and <= 1f)
                        weights[cell.Name] = chance;
                    else errors?.Add($"successor_names.profiles.{item.Name}.{cell.Name}: expected a probability in [0,1].");
                }
            }

        MergeRoles("offices", Offices);
        MergeRoles("institutions", Institutions);
        void MergeRoles(string key, Dictionary<string, Roles> into)
        {
            if (!data.TryGetProperty(key, out var entries) || entries.ValueKind != JsonValueKind.Object) return;
            foreach (var item in entries.EnumerateObject())
            {
                if (GameDataLoader.IsRemoved(item.Value)) { into.Remove(item.Name); continue; }
                if (item.Value.ValueKind != JsonValueKind.Object)
                {
                    errors?.Add($"successor_names.{key}.{item.Name}: expected a role map.");
                    continue;
                }
                into.TryGetValue(item.Name, out var prior);
                string Get(string role, string fallback) =>
                    item.Value.TryGetProperty(role, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : fallback;
                into[item.Name] = new Roles(Get("head_of_state", prior.State), Get("head_of_government", prior.Government),
                    Get("candidate", prior.Candidate), Get("only_government", prior.OnlyGovernment));
            }
        }
    }

    // Missing scenario, office, profile or current era preserves the original name rule.
    internal static float? Weight(Campaign c, Nation nation, NewOffice role, int? cohortYear = null)
    {
        if (c is null || nation is null || !Scenarios.TryGetValue(c.ScenarioId ?? "", out var era)) return null;
        var government = nation.Government ?? "";
        if (!Institutions.TryGetValue(nation.Tag ?? "", out var row) ||
            !string.Equals(row.OnlyGovernment, government, StringComparison.OrdinalIgnoreCase))
            if (!Offices.TryGetValue(government, out row)) return null;
        var key = role switch { NewOffice.State => row.State, NewOffice.Government => row.Government, _ => row.Candidate };
        if (string.IsNullOrEmpty(key) || !Profiles.TryGetValue(key, out var weights)) return null;
        var clock = era == "clock" ? c.HistoricalEra : null;
        if (era == "clock" && clock is null) return null;
        if (!weights.TryGetValue(clock?.Id ?? era, out var current)) return null;
        if (clock is null || clock.Clock.EnteredDay < 0 || !weights.TryGetValue(clock.PreviousOfficeEra, out var prior)) return current;
        var blend = clock.OfficeBlendAt(c, cohortYear);
        return blend <= 0f ? prior : blend >= 1f ? current : prior + (current - prior) * blend;
    }

    // Separate from the name-pool draw. A changed weight only moves the cutoff.
    internal static bool Draw(Campaign c, Nation n, int generation, NewOffice role, float weight) =>
        Escalation.Roll(c.Seed, Rulers.StableHash(n.Tag, 0x4e414d45), generation, (int)role, 0x534558) < weight;
}
