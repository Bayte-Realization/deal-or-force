using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class Nation
{
    // Old saves enter with no baseline. Never infer past conquest from today's borders.
    public EvolutionMemory Evolution;
}

// Only facts and stable ids belong in a save. Text and artwork are resolved on the reader's machine.
public sealed class EvolutionMemory
{
    public int HomeStates, HomeSubjects, HomeTechs;
    public bool WasSubject;
    public string OpeningEra = "", Founding = "";
    public string Rule = "", Pending = "";
    public int Since, BelowSince = -1;
    public string Government = "", Ideology = "", Era = "";
    public bool Subject, Great;
    public int States, Subjects;
}

/// <summary>One assessment after the day's transfers. No edits to tags, treaties or the political AI.</summary>
internal static class StateEvolution
{
    private static bool Accepts(string[] options, string value)
    {
        foreach (var option in options)
            if (string.Equals(option, value, StringComparison.OrdinalIgnoreCase)) return true;
        return options.Length == 0;
    }

    private static bool ConstitutionalFit(EvolutionRule r, Nation n, EvolutionMemory e)
    {
        if (!r.Enabled || !Accepts(r.Governments, n.Government) ||
            !Accepts(r.Ideologies, n.Ideology) || !Accepts(r.Eras, e.Era) ||
            r.Sovereignty == "independent" && n.IsSubject || r.Sovereignty == "subject" && !n.IsSubject)
            return false;
        if (r.Tags.Length != 0 && (FlagCatalog.UsesAllocatedFlagTag(n) || !Accepts(r.Tags, n.Tag))) return false;
        if (r.Cultures.Length != 0 && !Accepts(r.Cultures, string.IsNullOrEmpty(n.DeclaredCulture)
            ? DemographyCatalog.PrimaryCulture(n.Tag) : n.DeclaredCulture)) return false;
        return r.Condition switch
        {
            "changed_government" => !string.IsNullOrEmpty(n.StartGovernment) && n.Government != n.StartGovernment,
            "changed_ideology" => !string.IsNullOrEmpty(n.StartIdeology) && n.Ideology != n.StartIdeology,
            "gained_independence" => e.WasSubject && !n.IsSubject,
            "lost_independence" => !e.WasSubject && n.IsSubject,
            "new_era" => e.Era.Length > 0 && e.Era != e.OpeningEra,
            "new_institutions" => (n.Technologies?.Count ?? 0) > e.HomeTechs,
            "expansion" => e.States > e.HomeStates || e.Subjects > e.HomeSubjects,
            "always" => true,
            _ => false
        };
    }

    private static bool Qualifies(EvolutionRule r, Nation n, EvolutionMemory e)
    {
        if (r.GreatPower && !e.Great || r.MinStates > e.States ||
            r.MinGrowth > 0 && e.States - e.HomeStates < r.MinGrowth ||
            r.MinSubjects > e.Subjects || r.MinTechnologies > (n.Technologies?.Count ?? 0) ||
            r.MinPrestige > 0 && !(n.Prestige >= r.MinPrestige) ||
            r.MinStability > 0 && !(n.Stability >= r.MinStability) ||
            r.MinLiteracy > 0 && !(n.Literacy >= r.MinLiteracy) || !ConstitutionalFit(r, n, e)) return false;
        foreach (var technology in r.Technologies)
            if (!n.HasTechnology(technology)) return false;
        return true;
    }

    // A real reform and its read-only preview get the same immediate rule. Neither
    // can backdate a delayed title. An existing title needs continuing political support.
    internal static EvolutionRule Current(Nation n)
    {
        if (n?.Evolution is not { } e || n.Movement is not null || e.Founding != (n.FormedNationId ?? "")) return null;
        var active = string.IsNullOrEmpty(e.Rule) ? null : EvolutionCatalog.Find(e.Rule);
        if (e.Government == n.Government && e.Ideology == n.Ideology && e.Subject == n.IsSubject)
            return active is { Enabled: true } ? active : null;
        foreach (var r in EvolutionCatalog.Rules)
            if ((r.HoldDays == 0 || r.Id == e.Rule) && Qualifies(r, n, e)) return r;
        return null;
    }

    internal static string Style(Nation n) => Current(n)?.Style ?? "";
    internal static string Flag(Nation n) => Current(n)?.Flag ?? "";
    internal static string Key(Nation n) => Current(n)?.Id ?? "";

    internal static void Tick(Campaign c)
    {
        var rules = EvolutionCatalog.Rules;
        var countries = c.ActiveNations;
        var era = c.HistoricalEra?.Id ?? "";
        var subjects = new Dictionary<int, int>();
        foreach (var n in countries)
            if (n.IsSubject && n.Movement is null && n.Population > 0)
                subjects[n.OverlordId] = subjects.GetValueOrDefault(n.OverlordId) + 1;
        HashSet<int> powers = null;
        foreach (var rule in rules)
            if (rule.Enabled && rule.GreatPower) { powers = AllianceSystem.GreatPowers(c); break; }
        foreach (var n in countries)
        {
            if (n.Movement is not null || n.Population <= 0 || string.IsNullOrEmpty(n.Tag))
            { n.Evolution = null; continue; }
            var count = c.StatesOf(n).Length;
            if (count < 1) { n.Evolution = null; continue; }
            Assess(n, c.ElapsedDays, era, count, subjects.GetValueOrDefault(n.Id), powers?.Contains(n.Id) == true);
        }
    }

    internal static void Assess(Nation n, int day, string era, int states, int subjects, bool great)
    {
        var e = n.Evolution;
        if (e is null || e.Founding != (n.FormedNationId ?? ""))
            e = n.Evolution = new EvolutionMemory
            {
                OpeningEra = era, HomeStates = states, HomeSubjects = subjects,
                HomeTechs = n.Technologies?.Count ?? 0, WasSubject = n.IsSubject, Founding = n.FormedNationId ?? ""
            };
        e.Era = era;
        e.States = states;
        e.Subjects = subjects;
        e.Great = great;
        e.Government = n.Government;
        e.Ideology = n.Ideology;
        e.Subject = n.IsSubject;

        EvolutionRule winner = null, immediate = null;
        foreach (var r in EvolutionCatalog.Rules)
        {
            if (!Qualifies(r, n, e)) continue;
            winner ??= r;
            if (r.HoldDays == 0) { immediate = r; break; }
            if (r.Id == e.Rule) break;
        }

        // Political changes take effect immediately. Temporary falls in prestige or
        // stability should not make a long-earned title flicker every market week.
        var old = string.IsNullOrEmpty(e.Rule) ? null : EvolutionCatalog.Find(e.Rule);
        if (old is not null && old.HoldDays > 0 && ConstitutionalFit(old, n, e) &&
            (winner is null || winner.Priority <= old.Priority) && winner != old && !Qualifies(old, n, e))
        {
            if (e.BelowSince < 0) e.BelowSince = day;
            if (day - e.BelowSince < Math.Min(90, old.HoldDays)) { e.Pending = ""; return; }
        }
        else e.BelowSince = -1;

        if (winner is not null && winner.HoldDays > 0 && e.Rule != winner.Id)
        {
            if (e.Pending != winner.Id || day < e.Since) { e.Pending = winner.Id; e.Since = day; }
            if (day - e.Since < winner.HoldDays)
            {
                if (old is null || !Qualifies(old, n, e)) e.Rule = immediate?.Id ?? "";
                return;
            }
        }
        e.Rule = winner?.Id ?? "";
        e.Pending = "";
        e.Since = 0;
        e.BelowSince = -1;
    }

    internal static string Summary(Campaign c, Nation n)
    {
        if (c is null || n?.Evolution is not { } e || n.Movement is not null ||
            !string.IsNullOrWhiteSpace(n.CustomName) || e.Founding != (n.FormedNationId ?? "")) return "";
        if (EvolutionCatalog.Find(e.Pending) is { Enabled: true } next && Qualifies(next, n, e))
        {
            var name = CountryNames.Evolved(n, next);
            if (name.Length > 0 && name != n.DisplayName)
                return Loc.Format("state.evolution.pending", name, Math.Max(0, next.HoldDays - (c.ElapsedDays - e.Since)));
        }
        if (Current(n) is not { } active) return "";
        return Loc.Format("state.evolution.current", n.DisplayName, Loc.Get("state.evolution.reason." + active.Reason));
    }
}
