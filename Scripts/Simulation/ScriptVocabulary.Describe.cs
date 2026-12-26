#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

/// <summary>
/// Conditions and effects read out in words: "Stability at least 40%", "At war", "Aviation switched on".
/// The event window always read effects this way (<see cref="ScriptedEffects.Lines"/>); a condition was
/// shown to nobody, so an author had to read min_ and max_ keys to know when an event fires.
/// </summary>
public static partial class ScriptVocabulary
{
    /// <summary>A mechanic's name: its translated name when the tables have one, its id in words otherwise.</summary>
    public static string FeatureName(string id)
    {
        var key = "feature." + id + ".name";
        return Loc.Has(key) ? Loc.Get(key) : Humanize(id);
    }

    public static string GrandProjectName(string id) =>
        GrandProjectCatalog.All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) is { } project
            ? Loc.Get(project.NameKey) : Humanize(id);

    // Keep an inactive mod's original id visible and editable in the picker.
    public static string GovernmentName(string id) =>
        GovernmentCatalog.Knows(id) ? Loc.Get(GovernmentCatalog.Of(id).Name) : id;

    public static string ModifierName(string id) =>
        ModifierCatalog.All.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)) is { Name.Length: > 0 } modifier
            ? Loc.Get(modifier.Name) : Humanize(id);

    public static string Humanize(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return "";
        var words = id.Replace('_', ' ').Replace('.', ' ').Trim();
        return char.ToUpper(words[0], CultureInfo.InvariantCulture) + words[1..];
    }

    /// <summary>A number as a player reads it, in the term's unit.</summary>
    public static string ShowNumber(ScriptTerm term, double value)
    {
        return term.Unit switch
        {
            ScriptUnit.Share => (value * 100).ToString("0.##", Loc.Culture) + "%",
            ScriptUnit.Money => "$" + value.ToString("0.##", Loc.Culture) + " " + Loc.Get("bn"),
            ScriptUnit.People => value.ToString("N0", Loc.Culture),
            _ => value.ToString("0.##", Loc.Culture)
        };
    }

    private static IEnumerable<string> Names(JsonNode? node) => node switch
    {
        JsonValue v when v.TryGetValue<string>(out var one) => new[] { one },
        JsonArray list => list.Select(item => item is JsonValue x && x.TryGetValue<string>(out var s) ? s : "").Where(s => s.Length > 0),
        _ => Array.Empty<string>()
    };

    /// <summary>One line per condition of a trigger block, in the order written. Unknown keys are shown as written.</summary>
    public static IReadOnlyList<string> DescribeConditions(JsonObject? trigger)
    {
        var lines = new List<string>();
        if (trigger is null) return lines;
        foreach (var (key, value) in trigger)
        {
            if (key.StartsWith("//", StringComparison.Ordinal)) continue;
            lines.Add(DescribeCondition(key, value));
        }
        return lines;
    }

    public static string DescribeCondition(string key, JsonNode? value)
    {
        if (!TryReadConditionKey(key, out var term, out var atLeast))
            return key.Equals("use", StringComparison.OrdinalIgnoreCase)
                ? Loc.Format("Shared conditions: {0}", string.Join(", ", Names(value)))
                : Loc.Format("{0}: {1} (as written in the file)", key, value?.ToJsonString() ?? "");
        bool Yes() => value is JsonValue v && v.TryGetValue<bool>(out var b) ? b : true;
        string List(Func<string, string> name) => string.Join(", ", Names(value).Select(name));
        switch (term.Kind)
        {
            case ScriptTermKind.YesNo:
                return term.Key == "at_war"
                    ? Loc.Get(Yes() ? "At war" : "Not at war")
                    : Loc.Get(Yes() ? "A movement without a state" : "Not a movement");
            case ScriptTermKind.Countries: return Loc.Format("Only: {0}", List(tag => tag.ToUpperInvariant()));
            case ScriptTermKind.Governments: return term.Label + " · " + List(GovernmentName);
            case ScriptTermKind.Features:
                return Loc.Format(term.Key == "has_feature" ? "Switched on: {0}" : "Switched off: {0}", List(FeatureName));
            case ScriptTermKind.GrandProjects:
                return Loc.Format(term.Key == "has_grand_project" ? "Building: {0}" : "Has finished: {0}", List(GrandProjectName));
            case ScriptTermKind.Goods: return Loc.Format("A chokepoint squeezed for: {0}", List(g => Loc.Get(g)));
            case ScriptTermKind.NuclearDoctrines: return Loc.Format("Nuclear doctrine: {0}", List(d => Loc.Get(Humanize(d))));
        }
        var number = value is JsonValue n && n.TryGetValue<double>(out var x) ? x : 0;
        return Loc.Format(atLeast ? "{0} at least {1}" : "{0} at most {1}", term.Label, ShowNumber(term, number));
    }

    /// <summary>The event window's own lines for an effects block, or the reason it cannot be read.</summary>
    public static IReadOnlyList<string> DescribeEffects(JsonObject? effects, out IReadOnlyList<string> errors)
    {
        var found = new List<string>();
        errors = found;
        if (effects is null || effects.Count == 0) return Array.Empty<string>();
        using var document = JsonDocument.Parse(effects.ToJsonString());
        var effect = ScriptedEffects.Parse(document.RootElement, "effects", found);
        return ScriptedEffects.Lines(effect);
    }

    /// <summary>The same check the game runs on a trigger block, its complaints as written.</summary>
    public static IReadOnlyList<string> CheckConditions(JsonObject? trigger)
    {
        var errors = new List<string>();
        if (trigger is null || trigger.Count == 0) return errors;
        using var document = JsonDocument.Parse(trigger.ToJsonString());
        ScriptedTrigger.Parse(document.RootElement, "trigger", errors);
        return errors;
    }
}
