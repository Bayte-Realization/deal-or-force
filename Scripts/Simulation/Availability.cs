using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// The sets of eras (<c>common/eras/*.json</c>, key <c>"sets"</c>): an id to the ladder, the eras from the
/// oldest to the newest. Only the ladders are read here; the eras' own state is step R2's.
/// 2024 has none of this file: its world is "in the last era of the base set" (docs/ERAS_AND_CHARACTERS_DESIGN_RU.md, 3.3).
/// </summary>
public static class EraSets
{
    private static readonly Dictionary<string, string[]> Sets = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The set an era id is looked up in by a world that names none.</summary>
    public const string DefaultSetId = "modern_history";

    static EraSets() => ResetCatalog();

    public static int Count => Sets.Count;

    public static void ResetCatalog(List<string> errors = null)
    {
        Sets.Clear();
        HistoricalMarkets.Clear();
        foreach (var document in GameDataLoader.DataDocuments("common", "eras"))
            using (document)
                Merge(document.RootElement, errors);
    }

    public static void Merge(JsonElement root, List<string> errors = null)
    {
        HistoricalMarkets.Merge(root, errors);
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("sets", out var sets)) return;
        if (sets.ValueKind != JsonValueKind.Object) { errors?.Add("eras: \"sets\" must be an object of set ids to lists of era ids."); return; }
        foreach (var entry in sets.EnumerateObject())
        {
            if (entry.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            if (GameDataLoader.IsRemoved(entry.Value, $"common/eras:sets/{entry.Name}")) { Sets.Remove(entry.Name); continue; }
            var ladder = new List<string>();
            if (entry.Value.ValueKind == JsonValueKind.Array)
                foreach (var item in entry.Value.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                        ladder.Add(item.GetString().Trim().ToLowerInvariant());
            var distinct = ladder.Distinct(StringComparer.Ordinal).Count() == ladder.Count;
            if (ladder.Count == 0 || !distinct)
            {
                errors?.Add($"eras: set '{entry.Name}' must be a list of different era ids.");
                continue;
            }
            Sets[entry.Name] = ladder.ToArray();
        }
    }

    /// <summary>The ladder of a set, oldest first, or null for a set not loaded.</summary>
    public static IReadOnlyList<string> LadderOf(string setId) =>
        !string.IsNullOrEmpty(setId) && Sets.TryGetValue(setId, out var ladder) ? ladder : null;

    public static IEnumerable<IReadOnlyList<string>> AllLadders() => Sets.Values;

    /// <summary>The ladder a world with no set of its own stands on: <see cref="DefaultSetId"/>, else the first set by id, else null.</summary>
    public static IReadOnlyList<string> DefaultLadder()
    {
        if (Sets.Count == 0) return null;
        if (Sets.TryGetValue(DefaultSetId, out var ladder)) return ladder;
        string first = null;
        foreach (var id in Sets.Keys) if (first is null || string.CompareOrdinal(id, first) < 0) first = id;
        return Sets[first];
    }

    /// <summary>Index of an era in a ladder, or -1.</summary>
    public static int IndexOf(IReadOnlyList<string> ladder, string eraId)
    {
        if (ladder is null || string.IsNullOrEmpty(eraId)) return -1;
        for (var i = 0; i < ladder.Count; i++)
            if (string.Equals(ladder[i], eraId, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    /// <summary>An era for the player: its translation when the game has one, else the id read as words.</summary>
    public static string NameOf(string eraId)
    {
        var key = "era." + eraId;
        if (Loc.IsTranslated(key)) return Loc.Get(key);
        return string.IsNullOrEmpty(eraId) ? "" : eraId.Replace('_', ' ');
    }
}

/// <summary>
/// One rule of what may be had: the era window, dates, technologies and a trigger of a unit, a building, a
/// technology, a law and the rest. Read by one parser whether it stands in a central table
/// (<c>common/availability</c>) or in an entry's own <c>"available"</c> block. An absent field asks nothing.
/// </summary>
public sealed class AvailabilityRule
{
    /// <summary>The first era it is open in (inclusive); empty for no lower bound.</summary>
    public string FromEra = "";
    /// <summary>The era it is closed from (exclusive); empty for no upper bound.</summary>
    public string UntilEra = "";
    public HistoricalDate? From;
    public HistoricalDate? Until;
    public string[] RequiresTechnologies = Array.Empty<string>();
    public ScriptedTrigger Trigger;
    /// <summary><c>false</c>: shut for everyone, by a scenario or a mod.</summary>
    public bool Enabled = true;
    /// <summary>What replaces it when it is out of date (units, step R7); read and kept, not acted on here.</summary>
    public string UpgradesTo = "";

    /// <summary>True when the rule says nothing at all.</summary>
    public bool IsEmpty =>
        Enabled && FromEra.Length == 0 && UntilEra.Length == 0 && From is null && Until is null &&
        RequiresTechnologies.Length == 0 && Trigger is null;

    /// <summary>
    /// Reads the fields <paramref name="value"/> names into this rule and leaves the rest as they were, the way
    /// every layered file does; a null clears a field. A field of the wrong kind is reported and keeps its value.
    /// </summary>
    public void Apply(JsonElement value, string context, List<string> errors)
    {
        if (value.ValueKind != JsonValueKind.Object) { errors?.Add($"{context}: must be an object."); return; }
        foreach (var property in value.EnumerateObject())
        {
            var name = property.Name;
            var item = property.Value;
            var isNull = item.ValueKind == JsonValueKind.Null;
            if (name.StartsWith("//", StringComparison.Ordinal) || name.Equals("remove", StringComparison.OrdinalIgnoreCase)) continue;
            switch (name)
            {
                case "from_era": FromEra = Text(item, isNull, FromEra); break;
                case "until_era": UntilEra = Text(item, isNull, UntilEra); break;
                case "upgrades_to": UpgradesTo = Text(item, isNull, UpgradesTo); break;
                case "from": From = Date(item, isNull, From); break;
                case "until": Until = Date(item, isNull, Until); break;
                case "enabled":
                    if (item.ValueKind is JsonValueKind.True or JsonValueKind.False) Enabled = item.GetBoolean();
                    else errors?.Add($"{context}: enabled must be true or false.");
                    break;
                case "requires_technologies":
                    if (isNull) { RequiresTechnologies = Array.Empty<string>(); break; }
                    if (item.ValueKind != JsonValueKind.Array) { errors?.Add($"{context}: requires_technologies must be a list of technology ids."); break; }
                    var list = new List<string>();
                    foreach (var tech in item.EnumerateArray())
                        if (tech.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(tech.GetString())) list.Add(tech.GetString().Trim());
                        else errors?.Add($"{context}: requires_technologies holds a technology id as a string.");
                    RequiresTechnologies = list.ToArray();
                    break;
                case "trigger":
                    if (isNull) Trigger = null;
                    else if (item.ValueKind != JsonValueKind.Object) errors?.Add($"{context}: trigger must be an object.");
                    else
                    {
                        var parsed = ScriptedTrigger.Parse(item, context + "/trigger", errors);
                        Trigger = parsed.IsEmpty ? null : parsed;
                    }
                    break;
                default:
                    errors?.Add($"{context}: '{name}' is not a field of an availability rule.");
                    break;
            }
        }

        string Text(JsonElement element, bool cleared, string previous)
        {
            if (cleared) return "";
            if (element.ValueKind == JsonValueKind.String) return (element.GetString() ?? "").Trim().ToLowerInvariant();
            errors?.Add($"{context}: a field that names an era or a unit must be a string.");
            return previous;
        }

        HistoricalDate? Date(JsonElement element, bool cleared, HistoricalDate? previous)
        {
            if (cleared) return null;
            if (element.ValueKind == JsonValueKind.String && HistoricalDate.TryParse(element.GetString(), out var parsed)) return parsed;
            errors?.Add($"{context}: a date is written YYYY-MM-DD.");
            return previous;
        }
    }

    public AvailabilityRule Clone() => (AvailabilityRule)MemberwiseClone();
}

/// <summary>Why a rule shuts something to a country; <see cref="None"/> means it is open.</summary>
public enum AvailabilityVerdict : byte { None, Disabled, NotYetEra, PastEra, NotYetDate, PastDate, NeedsTechnology, NotMet }

/// <summary>
/// Step R1 (docs/ERAS_AND_CHARACTERS_DESIGN_RU.md, 3.3): what a country may have, in one place.
/// <code>
/// Allowed(n, e) = WorldOpen[e] and n has every required technology and (e.trigger is absent or matches n)
/// WorldOpen[e]  = era(from_era) &lt;= the world's era &lt; era(until_era), and from &lt;= today &lt;= until where they are given
/// </code>
/// The rules of old content are the central tables <c>common/availability/*.json</c>
/// (<c>{ "units": { "pike_and_shot": { "until_era": "absolutism" } }, "buildings": { ... } }</c>), merged by key
/// layer on layer; a new entry may carry the same fields in an <c>"available"</c> block of its own. The player's
/// <c>Refusal()</c>, the interface's lists and the computer's candidates ask the same function, so what one may
/// have the other may. A world with no table, which is 2024, answers yes at once with no work.
/// </summary>
public static class Availability
{
    public const string Technologies = "technologies";
    public const string Units = "units";
    public const string Buildings = "buildings";
    public const string ProductionMethods = "production_methods";
    public const string GrandProjects = "grand_projects";
    public const string Governments = "governments";
    public const string Ideologies = "ideologies";
    public const string Features = "features";
    public const string Laws = "laws";
    public const string Charters = "charters";
    public const string Colonisation = "colonisation";

    /// <summary>The kinds a table may name; any other key of a table file is reported.</summary>
    public static readonly IReadOnlyList<string> Kinds = new[]
    {
        Technologies, Units, Buildings, ProductionMethods, GrandProjects, Governments, Ideologies, Laws, Charters, Colonisation, Features
    };

    private static readonly Dictionary<string, Dictionary<string, AvailabilityRule>> Tables = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, AvailabilityRule> _technologyTable;

    /// <summary>What the last reset or merge found wrong; the files named by the content, not the game, are to blame.</summary>
    public static readonly List<string> LoadProblems = new();

    /// <summary>
    /// The era the world is in now, as an id of its ladder. The era code (step R2) sets this to its state; until it does,
    /// the world is in the era it opened in, which a save keeps (<see cref="ScenarioMetadata.Era"/>).
    /// </summary>
    public static Func<Campaign, string> EraSource { get; set; }

    static Availability() => ResetCatalog();

    public static bool HasRules => Tables.Count != 0;

    public static void ResetCatalog()
    {
        Tables.Clear();
        _technologyTable = null;
        LoadProblems.Clear();
        foreach (var document in GameDataLoader.DataDocuments("common", "availability"))
            using (document)
                Merge(document.RootElement, LoadProblems);
    }

    public static void Merge(JsonElement root, List<string> errors = null)
    {
        if (root.ValueKind != JsonValueKind.Object) { errors?.Add("availability: a table is an object of kinds."); return; }
        foreach (var kind in root.EnumerateObject())
        {
            if (kind.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            if (!Kinds.Contains(kind.Name, StringComparer.OrdinalIgnoreCase))
            {
                errors?.Add($"availability: '{kind.Name}' is not a kind of content ({string.Join(", ", Kinds)}).");
                continue;
            }
            if (kind.Value.ValueKind != JsonValueKind.Object) { errors?.Add($"availability/{kind.Name}: must be an object of ids."); continue; }
            if (!Tables.TryGetValue(kind.Name, out var table))
                Tables[kind.Name] = table = new Dictionary<string, AvailabilityRule>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in kind.Value.EnumerateObject())
            {
                if (entry.Name.StartsWith("//", StringComparison.Ordinal)) continue;
                var context = $"availability/{kind.Name}/{entry.Name}";
                if (GameDataLoader.IsRemoved(entry.Value, context)) { table.Remove(entry.Name); continue; }
                var rule = table.TryGetValue(entry.Name, out var earlier) ? earlier.Clone() : new AvailabilityRule();
                var problems = errors is null ? null : new List<string>();
                rule.Apply(entry.Value, context, problems);
                if (problems is { Count: > 0 }) { errors.AddRange(problems); continue; }
                table[entry.Name] = rule;
            }
            if (table.Count == 0) Tables.Remove(kind.Name);
        }
        _technologyTable = null;
    }

    /// <summary>The central rule of one id, or null.</summary>
    public static AvailabilityRule RuleOf(string kind, string id) =>
        id is not null && Tables.TryGetValue(kind, out var table) && table.TryGetValue(id, out var rule) ? rule : null;

    /// <summary>How many ids a kind has a central rule for.</summary>
    public static int CountOf(string kind) => Tables.TryGetValue(kind, out var table) ? table.Count : 0;

    // Inspect the merged rules once per new campaign, without sorting IDs or copying countries.
    internal static bool HasTriggers(string kind)
    {
        if (Tables.TryGetValue(kind, out var table))
            foreach (var entry in table)
                if (entry.Value.Trigger is not null) return true;
        return false;
    }

    public static IEnumerable<string> IdsOf(string kind) =>
        Tables.TryGetValue(kind, out var table) ? table.Keys.OrderBy(id => id, StringComparer.Ordinal) : Enumerable.Empty<string>();

    // ---- the world's era --------------------------------------------------------------------------

    /// <summary>
    /// The ladder the world stands on and the index it is at. A world with a set is at its era (the first
    /// when it names none); one with none is at the last era of the default set. Null ladder: no set is
    /// loaded, so no rule about an era can be read.
    /// </summary>
    public static int WorldEra(Campaign campaign, out IReadOnlyList<string> ladder)
    {
        var meta = campaign?.ScenarioMeta;
        if (meta is not null && !string.IsNullOrEmpty(meta.EraSet) && EraSets.LadderOf(meta.EraSet) is { } own)
        {
            ladder = own;
            var era = EraSource?.Invoke(campaign);
            if (string.IsNullOrEmpty(era)) era = campaign.HistoricalEra?.Id ?? meta.Era;
            return Math.Max(0, EraSets.IndexOf(own, era));
        }
        ladder = EraSets.DefaultLadder();
        return ladder is null ? -1 : ladder.Count - 1;
    }

    // ---- the question -----------------------------------------------------------------------------

    /// <summary>Whether <paramref name="nation"/> may have <paramref name="id"/> of <paramref name="kind"/>. Nothing allocates.</summary>
    public static bool Allowed(Campaign campaign, Nation nation, string kind, string id) =>
        Verdict(campaign, nation, kind, id, out _) == AvailabilityVerdict.None;

    /// <summary>A technology: its own <c>"available"</c> block and the central table's rule both have to hold.</summary>
    public static bool Allowed(Campaign campaign, Nation nation, TechnologyDefinition technology) =>
        Verdict(campaign, nation, technology, out _) == AvailabilityVerdict.None;

    public static AvailabilityVerdict Verdict(Campaign campaign, Nation nation, string kind, string id, out string detail)
    {
        detail = null;
        if (Tables.Count == 0) return AvailabilityVerdict.None;
        var rule = RuleOf(kind, id);
        return rule is null ? AvailabilityVerdict.None : Verdict(campaign, nation, rule, out detail);
    }

    public static AvailabilityVerdict Verdict(Campaign campaign, Nation nation, TechnologyDefinition technology, out string detail)
    {
        detail = null;
        if (technology is null) return AvailabilityVerdict.None;
        if (campaign?.HistoricalEra is { Continuous: true } era && era.ResearchOpens(technology) is { } opens)
        {
            detail = opens;
            return AvailabilityVerdict.NotYetEra;
        }
        if (technology.Gate is { } own)
        {
            var verdict = Verdict(campaign, nation, own, out detail);
            if (verdict != AvailabilityVerdict.None) return verdict;
        }
        if (Tables.Count == 0) return AvailabilityVerdict.None;
        var table = _technologyTable ??= Tables.TryGetValue(Technologies, out var found) ? found : EmptyTable;
        return table.Count != 0 && table.TryGetValue(technology.Id, out var rule)
            ? Verdict(campaign, nation, rule, out detail)
            : AvailabilityVerdict.None;
    }

    private static readonly Dictionary<string, AvailabilityRule> EmptyTable = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Checks one rule. <paramref name="detail"/> is the era, the technology or the date that shut it.</summary>
    public static AvailabilityVerdict Verdict(Campaign campaign, Nation nation, AvailabilityRule rule, out string detail)
    {
        detail = null;
        if (rule is null) return AvailabilityVerdict.None;
        if (!rule.Enabled) return AvailabilityVerdict.Disabled;

        if (campaign is not null && (rule.FromEra.Length != 0 || rule.UntilEra.Length != 0))
        {
            var now = WorldEra(campaign, out var ladder);
            if (ladder is not null)
            {
                // An era the world's ladder does not have is no rule of this world: a table written for one set stays quiet in another.
                var from = rule.FromEra.Length != 0 ? EraSets.IndexOf(ladder, rule.FromEra) : -1;
                if (from >= 0 && now < from) { detail = rule.FromEra; return AvailabilityVerdict.NotYetEra; }
                var until = rule.UntilEra.Length != 0 ? EraSets.IndexOf(ladder, rule.UntilEra) : -1;
                if (until >= 0 && now >= until) { detail = rule.UntilEra; return AvailabilityVerdict.PastEra; }
            }
        }

        if (campaign is not null && (rule.From is not null || rule.Until is not null))
        {
            var today = new HistoricalDate(campaign.Date.Year, campaign.Date.Month, campaign.Date.Day);
            if (rule.From is { } from && today.DayNumber < from.DayNumber) { detail = from.ToString(); return AvailabilityVerdict.NotYetDate; }
            if (rule.Until is { } until && today.DayNumber > until.DayNumber) { detail = until.ToString(); return AvailabilityVerdict.PastDate; }
        }

        if (nation is not null)
        {
            var needs = rule.RequiresTechnologies;
            for (var i = 0; i < needs.Length; i++)
                if (!nation.HasTechnology(needs[i])) { detail = needs[i]; return AvailabilityVerdict.NeedsTechnology; }
            if (rule.Trigger is not null && campaign is not null && !rule.Trigger.Matches(campaign, nation))
                return AvailabilityVerdict.NotMet;
        }
        return AvailabilityVerdict.None;
    }

    /// <summary>The words a refusal says, or "" when it is allowed.</summary>
    public static string Refusal(Campaign campaign, Nation nation, string kind, string id) =>
        Describe(Verdict(campaign, nation, kind, id, out var detail), detail);

    public static string Refusal(Campaign campaign, Nation nation, TechnologyDefinition technology) =>
        Describe(Verdict(campaign, nation, technology, out var detail), detail);

    public static string Describe(AvailabilityVerdict verdict, string detail) => verdict switch
    {
        AvailabilityVerdict.None => "",
        AvailabilityVerdict.Disabled => Loc.Get("This is disabled by the scenario."),
        AvailabilityVerdict.NotYetEra => Loc.Format("Opens in the era: {0}.", EraSets.NameOf(detail)),
        AvailabilityVerdict.PastEra => Loc.Format("Closed from the era: {0}.", EraSets.NameOf(detail)),
        AvailabilityVerdict.NotYetDate => Loc.Format("Available from {0}.", DisplayDate(detail)),
        AvailabilityVerdict.PastDate => Loc.Format("Available only until {0}.", DisplayDate(detail)),
        AvailabilityVerdict.NeedsTechnology => Loc.Format("Requires technology: {0}.", Loc.Get(TechnologyCatalog.Of(detail)?.Name ?? detail)),
        _ => Loc.Get("The conditions for this are not met.")
    };

    private static string DisplayDate(string text) =>
        HistoricalDate.TryParse(text, out var date) ? new GameDate(date.Year, date.Month, date.Day).Display() : text;

    // ---- the lint ---------------------------------------------------------------------------------

    /// <summary>
    /// What is wrong with the tables: a technology or an era that does not exist, an entry that has both a table
    /// rule and its own block (the design asks for one or the other).
    /// </summary>
    public static IReadOnlyList<string> Problems()
    {
        var problems = new List<string>(LoadProblems);
        var ladders = EraSets.AllLadders().ToList();
        bool KnownEra(string era) => ladders.Count == 0 || ladders.Any(l => EraSets.IndexOf(l, era) >= 0);
        foreach (var (kind, table) in Tables.OrderBy(p => p.Key, StringComparer.Ordinal))
        foreach (var (id, rule) in table.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var where = $"availability/{kind}/{id}";
            if (rule.FromEra.Length != 0 && !KnownEra(rule.FromEra)) problems.Add($"{where}: from_era '{rule.FromEra}' is in no set of eras");
            if (rule.UntilEra.Length != 0 && !KnownEra(rule.UntilEra)) problems.Add($"{where}: until_era '{rule.UntilEra}' is in no set of eras");
            foreach (var tech in rule.RequiresTechnologies)
                if (TechnologyCatalog.Of(tech) is null) problems.Add($"{where}: requires technology '{tech}', which does not exist");
            if (rule.From is { } from && rule.Until is { } until && from.DayNumber > until.DayNumber)
                problems.Add($"{where}: opens after it closes");
            if (kind.Equals(Technologies, StringComparison.OrdinalIgnoreCase))
            {
                var technology = TechnologyCatalog.Of(id);
                if (technology is null) problems.Add($"{where}: not a technology");
                else if (technology.Gate is not null) problems.Add($"{where}: the technology has an \"available\" block of its own as well as this rule");
            }
        }
        foreach (var technology in TechnologyCatalog.All)
        {
            if (technology.Gate is null) continue;
            foreach (var tech in technology.Gate.RequiresTechnologies)
                if (TechnologyCatalog.Of(tech) is null) problems.Add($"technologies/{technology.Id}/available: requires technology '{tech}', which does not exist");
            foreach (var era in new[] { technology.Gate.FromEra, technology.Gate.UntilEra })
                if (era.Length != 0 && !KnownEra(era)) problems.Add($"technologies/{technology.Id}/available: era '{era}' is in no set of eras");
        }
        return problems;
    }
}
