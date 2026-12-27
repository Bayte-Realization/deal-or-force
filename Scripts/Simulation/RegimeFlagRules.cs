using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

public static partial class FlagCatalog
{
    private sealed record RegimeFlag(string Sprite, Dictionary<string, string[]> Requires);
    private static readonly Dictionary<string, List<RegimeFlag>> RegimeFlags = new(StringComparer.OrdinalIgnoreCase);

    // Explicit authored exceptions, not the old blanket ideology-first fallback. An empty
    // per-country list removes inherited rules. A custom flag retains its identity. A state that
    // has proclaimed itself a formable keeps that formable's flag unless rules are written for the
    // formable itself, under "formable_<id>"; previews use the same resolver as actual countries.
    private static void MergeRegimeFlags(JsonElement root, List<string> errors)
    {
        if (!root.TryGetProperty("regime_flags", out var table) || table.ValueKind != JsonValueKind.Object) return;
        foreach (var country in table.EnumerateObject())
        {
            if (country.Value.ValueKind != JsonValueKind.Array)
            { errors?.Add($"regime_flags/{country.Name}: expected a list."); continue; }
            var entries = new List<RegimeFlag>(); var valid = true;
            foreach (var entry in country.Value.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("sprite", out var sprite) ||
                    sprite.ValueKind != JsonValueKind.String || !(sprite.GetString() ?? "").StartsWith("flag_", StringComparison.Ordinal) ||
                    !entry.TryGetProperty("requires", out var requires) || requires.ValueKind != JsonValueKind.Object)
                { errors?.Add($"regime_flags/{country.Name}: sprite and requires object are required."); valid = false; continue; }
                var conditions = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
                foreach (var term in requires.EnumerateObject())
                {
                    var values = term.Value.ValueKind == JsonValueKind.String ? new[] { Slug(term.Value.GetString()) } :
                        term.Value.ValueKind == JsonValueKind.Array && term.Value.EnumerateArray().All(v => v.ValueKind == JsonValueKind.String)
                            ? term.Value.EnumerateArray().Select(v => Slug(v.GetString())).ToArray() : Array.Empty<string>();
                    if (!IsKnownSource(term.Name) || values.Length == 0 || values.Any(v => v.Length == 0))
                    { errors?.Add($"regime_flags/{country.Name}: invalid condition {term.Name}."); valid = false; continue; }
                    conditions[term.Name] = values;
                }
                if (conditions.Count == 0)
                { errors?.Add($"regime_flags/{country.Name}: unconditional overrides belong in gfx sprites."); valid = false; continue; }
                entries.Add(new RegimeFlag(Slug(sprite.GetString()), conditions));
            }
            if (valid) RegimeFlags[Slug(country.Name)] = entries;
        }
    }

    private static void AddRegimeFlags(Campaign c, Nation n, List<string> names)
    {
        if (!KeepsNationalIdentity(n) || !RegimeFlags.TryGetValue(
                string.IsNullOrEmpty(n.FormedNationId) ? Slug(n.Tag) : FormableKey(n.FormedNationId), out var rules)) return;
        foreach (var rule in rules)
            if (rule.Requires.All(term => term.Value.Contains(ValueOf(term.Key, c, n), StringComparer.OrdinalIgnoreCase)))
                names.Add(rule.Sprite);
    }

    private static string FormableKey(string formable) => "formable_" + Slug(formable);

    /// <summary>
    /// The flags a nationwide rising against a proclaimed state may fly: that state's own, in the
    /// form the rebels' politics give them, never the one the government is flying. Rebels against
    /// the Union State marched under the Russian tricolour - the flag of a country that no longer
    /// existed - because only the parent's tag was asked (the owner, 30 November 2026).
    /// </summary>
    private static void AddFormedRebelFlags(Campaign c, Nation rebel, string parentTag, List<string> names,
        out List<RegimeFlag> rules)
    {
        rules = null;
        if (c is null) return;
        Nation parent = null;
        foreach (var candidate in c.Nations)
            if (!string.IsNullOrEmpty(candidate.FormedNationId) && candidate.Id != rebel.Id &&
                string.Equals(Slug(candidate.Tag), parentTag, StringComparison.OrdinalIgnoreCase)) { parent = candidate; break; }
        // A restored country flies its old flag again, which the ordinary rules already know.
        if (parent is null || FormableRestorations.RestoredTag(parent.FormedNationId) is not null) return;
        var key = FormableKey(parent.FormedNationId);
        var stem = "flag_" + key;
        var governing = new List<string>();
        AddRegimeFlags(c, parent, governing);
        var flown = governing.FirstOrDefault(SpriteCatalog.Has) ?? stem;

        var offered = new List<string>();
        AddRegimeFlagsForTag(c, rebel, key, offered);
        foreach (var source in new[] { "ideology", "government" })
            foreach (var value in Chain(source, ValueOf(source, c, rebel)))
                if (value.Length > 0) offered.Add(stem + "_" + value);
        // Nothing answers to their politics but what the government flies: another of the same
        // state's flags, a different one for each rising.
        if (RegimeFlags.TryGetValue(key, out rules) && rules.Count > 0)
            for (var i = 0; i < rules.Count; i++)
                offered.Add(rules[(rebel.Id + i) % rules.Count].Sprite);
        foreach (var name in offered)
            if (!string.Equals(name, flown, StringComparison.OrdinalIgnoreCase)) names.Add(name);
        names.Add(stem);
    }

    /// <summary>
    /// Resolve authored <c>regime_flags</c> of a parent country tag for a nationwide civil-war rebel
    /// faction according to the rebel's own ideology and government.
    /// </summary>
    private static void AddRegimeFlagsForTag(Campaign c, Nation n, string parentTag, List<string> names)
    {
        if (string.IsNullOrWhiteSpace(parentTag) || !RegimeFlags.TryGetValue(Slug(parentTag), out var rules)) return;
        foreach (var rule in rules)
            if (rule.Requires.All(term => term.Value.Contains(ValueOf(term.Key, c, n), StringComparer.OrdinalIgnoreCase)))
                names.Add(rule.Sprite);
    }
}
