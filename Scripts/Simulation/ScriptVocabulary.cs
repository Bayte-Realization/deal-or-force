#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>How a term is entered: a number, yes or no, or a list of ids picked from a catalogue.</summary>
public enum ScriptTermKind { Number, YesNo, Features, GrandProjects, Countries, Modifiers, Goods, NuclearDoctrines, IncomePenalty, Governments }

/// <summary>What a number means, so the editor shows and takes it the way a player reads it.</summary>
public enum ScriptUnit { Plain, Share, Money, People, Points }

/// <summary>What a number effect does to the value: add, change by a share of it, multiply, or set.</summary>
public enum ScriptOperation { Add, Percent, Mult, Set }

/// <summary>One word of the scripted language: an effect an event can have, or a condition it can ask.</summary>
public sealed record ScriptTerm(string Key, string Group, ScriptTermKind Kind, ScriptUnit Unit, float Min, float Max, string Help, bool AddOnly = false)
{
    /// <summary>What a player calls it, in the running language.</summary>
    public string Label => ScriptVocabulary.LabelOf(Key);
}

/// <summary>
/// Every effect and condition the scripted layer understands, as one catalogue the editors pick from, built
/// from the engine's own tables (<see cref="ScriptedEffects"/>, <see cref="ScriptedValues"/>) so it cannot
/// promise a word the parser refuses or leave out one it takes. Until 2 December the only way to write an
/// event's consequences beyond a handful of fixed fields was JSON by hand, from a list in a code comment.
/// </summary>
public static partial class ScriptVocabulary
{
    private static IReadOnlyList<ScriptTerm>? _effects, _conditions;

    /// <summary>The groups, in the order the picker shows them.</summary>
    public static readonly string[] Groups =
    {
        "Economy", "Politics", "Society", "Military", "Regions", "Divisions", "Fleets", "Stockpiles", "Movements",
        "Mechanics", "Diplomacy and war", "Spirits and modifiers", "World", "Other"
    };

    public static IReadOnlyList<ScriptTerm> Effects => _effects ??= BuildEffects();
    public static IReadOnlyList<ScriptTerm> Conditions => _conditions ??= BuildConditions();

    /// <summary>Rebuild after a mod changes what is tracked (goods, features): the lists read the catalogues.</summary>
    public static void Reset() { _effects = null; _conditions = null; }

    public static ScriptTerm? Effect(string key) => Effects.FirstOrDefault(t => string.Equals(t.Key, key, StringComparison.OrdinalIgnoreCase));
    public static ScriptTerm? Condition(string key) => Conditions.FirstOrDefault(t => string.Equals(t.Key, key, StringComparison.OrdinalIgnoreCase));

    private static readonly Dictionary<string, string> GroupOf = new(StringComparer.OrdinalIgnoreCase)
    {
        ["treasury"] = "Economy", ["public_debt"] = "Economy", ["credit_confidence"] = "Economy", ["debt_arrears"] = "Economy",
        ["payment_arrears"] = "Economy", ["gdp"] = "Economy", ["productivity"] = "Economy", ["inflation"] = "Economy",
        ["key_rate"] = "Economy", ["government_sets_key_rate"] = "Economy", ["construction_capacity"] = "Economy",
        ["market_access"] = "Economy", ["research"] = "Economy", ["income_share"] = "Economy", ["gdp_share"] = "Economy",
        ["income_penalty"] = "Economy", ["grand_project_progress"] = "Economy", ["weekly_balance"] = "Economy",
        ["tax_rate"] = "Economy", ["military_spending"] = "Economy", ["welfare_spending"] = "Economy", ["education_spending"] = "Economy",
        ["unemployment"] = "Economy", ["debt_ratio"] = "Economy", ["urbanisation"] = "Society",
        ["war_lost_recent"] = "Diplomacy and war", ["occupied_share"] = "Diplomacy and war",
        ["stability"] = "Politics", ["war_support"] = "Politics", ["political_points"] = "Politics", ["prestige"] = "Politics",
        ["governments"] = "Politics", ["days_to_contested_election"] = "Politics", ["political_careers"] = "Politics",
        ["notoriety"] = "Politics", ["union_cohesion"] = "Politics", ["imperial_overstretch"] = "Politics",
        ["standard_of_living"] = "Society", ["literacy"] = "Society", ["brain_drain"] = "Society", ["population"] = "Society",
        ["army_experience"] = "Military", ["air_experience"] = "Military", ["naval_experience"] = "Military", ["manpower"] = "Military",
        ["nuclear_posture"] = "Military", ["nuclear_tier"] = "Military", ["deterrence_tier"] = "Military", ["defcon"] = "Military",
        ["available_air_formations"] = "Military", ["available_fleet_hulls"] = "Military", ["nuclear_doctrine"] = "Military",
        ["worst_war_damage"] = "Regions",
        ["at_war"] = "Diplomacy and war", ["active_wars"] = "Diplomacy and war", ["ally_count"] = "Diplomacy and war",
        ["organization_count"] = "Diplomacy and war", ["subject_count"] = "Diplomacy and war", ["is_subject"] = "Diplomacy and war",
        ["tags"] = "Diplomacy and war", ["mainland_reclamation_pending"] = "Diplomacy and war",
        ["mainland_reclamation_war"] = "Diplomacy and war", ["facing_mainland_reclamation"] = "Diplomacy and war",
        ["is_movement"] = "Movements", ["active_movements"] = "Movements",
        ["unlock_feature"] = "Mechanics", ["restrict_feature"] = "Mechanics", ["has_feature"] = "Mechanics", ["missing_feature"] = "Mechanics",
        ["add_modifier"] = "Spirits and modifiers", ["remove_modifier"] = "Spirits and modifiers",
        ["has_grand_project"] = "World", ["completed_grand_project"] = "World", ["active_grand_projects"] = "World",
        ["completed_grand_projects"] = "World", ["squeezed_chokepoint"] = "World", ["squeezed_chokepoints"] = "World",
        ["chokepoint_exposures"] = "World", ["healthy_supply_anchors"] = "World", ["year"] = "World"
    };

    private static string Group(string key)
    {
        if (GroupOf.TryGetValue(key, out var group)) return group;
        if (key.StartsWith("state.", StringComparison.OrdinalIgnoreCase)) return "Regions";
        if (key.StartsWith("army.", StringComparison.OrdinalIgnoreCase)) return "Divisions";
        if (key.StartsWith("fleet.", StringComparison.OrdinalIgnoreCase)) return "Fleets";
        if (key.StartsWith("stockpile", StringComparison.OrdinalIgnoreCase)) return "Stockpiles";
        if (key.StartsWith("movement.", StringComparison.OrdinalIgnoreCase)) return "Movements";
        if (key.StartsWith("social.", StringComparison.OrdinalIgnoreCase)) return "Society";
        return "Other";
    }

    private static ScriptUnit UnitOf(string key)
    {
        if (ScriptedEffects.IsShare(key)) return ScriptUnit.Share;
        if (key is "treasury" or "public_debt" or "debt_arrears" or "payment_arrears" or "gdp" or "weekly_balance") return ScriptUnit.Money;
        if (key is "population" or "manpower" or "state.population") return ScriptUnit.People;
        if (key is "political_points" or "army_experience" or "air_experience" or "naval_experience" or "research") return ScriptUnit.Points;
        return ScriptUnit.Plain;
    }

    private static IReadOnlyList<ScriptTerm> BuildEffects()
    {
        var terms = new List<ScriptTerm>();
        foreach (var field in ScriptedEffects.FieldCatalogue)
            terms.Add(new ScriptTerm(field.Key, Group(field.Key), ScriptTermKind.Number, UnitOf(field.Key), field.Min, field.Max, field.Help));
        foreach (var good in StrategicStockpiles.TrackedGoods)
            terms.Add(new ScriptTerm("stockpile." + good, "Stockpiles", ScriptTermKind.Number, ScriptUnit.Plain, 0f, float.PositiveInfinity,
                "Strategic depot reserve of this commodity."));
        foreach (var (key, help) in ScriptedEffects.Vocabulary)
        {
            if (terms.Any(t => string.Equals(t.Key, key, StringComparison.OrdinalIgnoreCase)) || key.Contains('.') && key.Contains("GOOD", StringComparison.Ordinal)) continue;
            var kind = key switch
            {
                "unlock_feature" or "restrict_feature" => ScriptTermKind.Features,
                "income_penalty" => ScriptTermKind.IncomePenalty,
                _ => ScriptTermKind.Number
            };
            // reputation.* is a family of audiences, written as text; the editor keeps such keys as they are.
            if (key.StartsWith("reputation.", StringComparison.OrdinalIgnoreCase)) continue;
            // income_share, gdp_share and grand_project_progress are amounts to add: no _percent, _mult or _set.
            terms.Add(new ScriptTerm(key, Group(key), kind, kind == ScriptTermKind.Number ? UnitOf(key) : ScriptUnit.Plain,
                float.NegativeInfinity, float.PositiveInfinity, help, AddOnly: kind == ScriptTermKind.Number));
        }
        terms.Add(new ScriptTerm("add_modifier", "Spirits and modifiers", ScriptTermKind.Modifiers, ScriptUnit.Plain, 0, 0,
            "Grant national spirits or modifiers from common/modifiers, each for a number of days (0: until removed)."));
        terms.Add(new ScriptTerm("remove_modifier", "Spirits and modifiers", ScriptTermKind.Modifiers, ScriptUnit.Plain, 0, 0,
            "Take national spirits or modifiers away."));
        return Order(terms);
    }

    private static IReadOnlyList<ScriptTerm> BuildConditions()
    {
        var terms = new List<ScriptTerm>
        {
            new("at_war", "Diplomacy and war", ScriptTermKind.YesNo, ScriptUnit.Plain, 0, 1, "Whether the country is at war."),
            new("is_movement", "Movements", ScriptTermKind.YesNo, ScriptUnit.Plain, 0, 1, "Whether the country is a movement without a state of its own."),
            new("tags", "Diplomacy and war", ScriptTermKind.Countries, ScriptUnit.Plain, 0, 0, "Only these countries."),
            new("governments", "Politics", ScriptTermKind.Governments, ScriptUnit.Plain, 0, 0, "story_filter.forms_help"),
            new("has_feature", "Mechanics", ScriptTermKind.Features, ScriptUnit.Plain, 0, 0, "These mechanics are switched on in the world."),
            new("missing_feature", "Mechanics", ScriptTermKind.Features, ScriptUnit.Plain, 0, 0, "These mechanics are switched off in the world."),
            new("has_grand_project", "World", ScriptTermKind.GrandProjects, ScriptUnit.Plain, 0, 0, "The country is building one of these grand projects."),
            new("completed_grand_project", "World", ScriptTermKind.GrandProjects, ScriptUnit.Plain, 0, 0, "The country has finished one of these grand projects."),
            new("squeezed_chokepoint", "World", ScriptTermKind.Goods, ScriptUnit.Plain, 0, 0, "A chokepoint for one of these goods is being squeezed."),
            new("nuclear_doctrine", "Military", ScriptTermKind.NuclearDoctrines, ScriptUnit.Plain, 0, 0, "The country holds one of these nuclear doctrines.")
        };
        // Every number the world can be asked about, read with "at least" (min_) or "at most" (max_).
        var numbers = ScriptedValues.ReadOnlyKeys
            .Concat(ScriptedEffects.FieldCatalogue.Select(f => f.Key))
            .Concat(StrategicStockpiles.TrackedGoods.Select(g => "stockpile." + g))
            .Append("year")
            .Where(key => key is not "nuclear_doctrine")
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var fields = ScriptedEffects.FieldCatalogue.ToDictionary(f => f.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var key in numbers)
        {
            var known = fields.TryGetValue(key, out var field);
            var help = key switch
            {
                "political_careers" => "story_filter.careers_help",
                "days_to_contested_election" => "story_filter.contest_help",
                _ => known ? field.Help : ""
            };
            terms.Add(new ScriptTerm(key, Group(key), ScriptTermKind.Number, UnitOf(key),
                known ? field.Min : float.NegativeInfinity, known ? field.Max : float.PositiveInfinity, help));
        }
        return Order(terms);
    }

    private static IReadOnlyList<ScriptTerm> Order(List<ScriptTerm> terms) =>
        terms.OrderBy(t => Array.IndexOf(Groups, t.Group) is var i && i >= 0 ? i : Groups.Length)
            .ThenBy(t => t.Label, StringComparer.CurrentCultureIgnoreCase).ToArray();

    // ---- what a player reads -------------------------------------------------------------

    private static readonly Dictionary<string, string> ConditionLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["at_war"] = "At war", ["is_movement"] = "A movement", ["tags"] = "Countries",
        ["governments"] = "Form of government", ["days_to_contested_election"] = "story_filter.contest",
        ["political_careers"] = "story_filter.careers",
        ["has_feature"] = "Mechanic switched on", ["missing_feature"] = "Mechanic switched off",
        ["has_grand_project"] = "Building a grand project", ["completed_grand_project"] = "Finished a grand project",
        ["squeezed_chokepoint"] = "Chokepoint squeezed", ["nuclear_doctrine"] = "Nuclear doctrine",
        ["unlock_feature"] = "Switch mechanics on", ["restrict_feature"] = "Switch mechanics off",
        ["add_modifier"] = "Grant spirits", ["remove_modifier"] = "Remove spirits",
        ["income_penalty"] = "Cut to revenue for a time", ["income_share"] = "Treasury, as a share of a year's revenue",
        ["gdp_share"] = "Treasury, as a share of GDP", ["grand_project_progress"] = "Progress of grand projects (days)",
        ["worst_war_damage"] = "War damage in the worst-hit region", ["available_air_formations"] = "Air wings ready",
        ["available_fleet_hulls"] = "Warships ready", ["nuclear_tier"] = "Nuclear tier", ["deterrence_tier"] = "Deterrence tier",
        ["defcon"] = "DEFCON", ["active_grand_projects"] = "Grand projects under way", ["completed_grand_projects"] = "Grand projects finished",
        ["squeezed_chokepoints"] = "Chokepoints squeezed", ["chokepoint_exposures"] = "Chokepoints it depends on",
        ["healthy_supply_anchors"] = "Healthy supply hubs", ["ally_count"] = "Allies", ["active_wars"] = "Wars",
        ["organization_count"] = "Organisations it belongs to", ["subject_count"] = "Subjects", ["is_subject"] = "Is a subject",
        ["active_movements"] = "Movements inside it", ["weekly_balance"] = "Weekly balance",
        ["mainland_reclamation_pending"] = "Reclaiming the mainland (pending)", ["mainland_reclamation_war"] = "War to reclaim the mainland",
        ["facing_mainland_reclamation"] = "Facing a claim to its mainland", ["year"] = "Year",
        ["social.expected_living"] = "Expected standard of living", ["social.domestic_incident"] = "Domestic incident"
    };

    /// <summary>The name of a term on screen. Numbers use the effect labels the event window already shows.</summary>
    public static string LabelOf(string key)
    {
        if (ConditionLabels.TryGetValue(key, out var label)) return Loc.Get(label);
        return ScriptedEffects.LabelOf(key);
    }

    public static string GroupLabel(string group) => Loc.Get(group);

    /// <summary>The help line of a term, in the running language when it has been translated.</summary>
    public static string HelpOf(ScriptTerm term) => term.Help.Length == 0 ? "" : Loc.Get(term.Help);

    // ---- reading and writing the file's keys -----------------------------------------------

    private static readonly (string Suffix, ScriptOperation Operation)[] Suffixes =
        { ("_percent", ScriptOperation.Percent), ("_mult", ScriptOperation.Mult), ("_set", ScriptOperation.Set) };

    /// <summary>The key an effect is written under: <c>stability</c>, <c>stability_percent</c>, <c>gdp_mult</c>, <c>inflation_set</c>.</summary>
    public static string EffectKey(string term, ScriptOperation operation) => operation switch
    {
        ScriptOperation.Percent => term + "_percent",
        ScriptOperation.Mult => term + "_mult",
        ScriptOperation.Set => term + "_set",
        _ => term
    };

    /// <summary>The term and operation of an effect key, when the catalogue has the term.</summary>
    public static bool TryReadEffectKey(string key, out ScriptTerm term, out ScriptOperation operation)
    {
        operation = ScriptOperation.Add;
        if (Effect(key) is { } plain) { term = plain; return true; }
        foreach (var (suffix, op) in Suffixes)
            if (key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && Effect(key[..^suffix.Length]) is { Kind: ScriptTermKind.Number, AddOnly: false } found)
            {
                term = found;
                operation = op;
                return true;
            }
        term = null!;
        return false;
    }

    /// <summary>The key a number condition is written under: <c>min_stability</c> for at least, <c>max_stability</c> for at most.</summary>
    public static string ConditionKey(string term, bool atLeast) => (atLeast ? "min_" : "max_") + term;

    /// <summary>The term of a condition key, and for a number whether it asks for at least or at most.</summary>
    public static bool TryReadConditionKey(string key, out ScriptTerm term, out bool atLeast)
    {
        atLeast = true;
        if (Condition(key) is { Kind: not ScriptTermKind.Number } listed) { term = listed; return true; }
        var normal = key.Trim().Replace('-', '_');
        foreach (var (prefix, least) in new[] { ("min_", true), ("max_", false) })
            if (normal.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                Condition(normal[prefix.Length..]) is { Kind: ScriptTermKind.Number } number)
            {
                term = number;
                atLeast = least;
                return true;
            }
        term = null!;
        return false;
    }

    /// <summary>
    /// A number as a player types it: a share as percent (3 for 0.03), money in billions, people and points
    /// as they are. Multipliers are written as they are stored (1.1 for ten percent more).
    /// </summary>
    public static double ToShown(ScriptTerm term, ScriptOperation operation, double stored) =>
        operation is ScriptOperation.Percent || term.Unit == ScriptUnit.Share && operation is ScriptOperation.Add or ScriptOperation.Set
            ? stored * 100.0 : stored;

    public static double FromShown(ScriptTerm term, ScriptOperation operation, double shown) =>
        operation is ScriptOperation.Percent || term.Unit == ScriptUnit.Share && operation is ScriptOperation.Add or ScriptOperation.Set
            ? shown / 100.0 : shown;

    /// <summary>The unit beside the number field: "%", "bn", or nothing.</summary>
    public static string UnitText(ScriptTerm term, ScriptOperation operation) =>
        operation == ScriptOperation.Mult ? "×"
        : operation == ScriptOperation.Percent || term.Unit == ScriptUnit.Share ? "%"
        : term.Unit == ScriptUnit.Money ? Loc.Get("bn")
        : "";

    internal static string Invariant(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
