using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

public static partial class FlagCatalog
{
    private sealed record ContextRule(Dictionary<string,string[]> Requires, string Otherwise);
    private static readonly Dictionary<string,ContextRule> ContextRules = new(StringComparer.OrdinalIgnoreCase);

    private static void MergeContextRules(JsonElement root, List<string> errors)
    {
        if (!root.TryGetProperty("flag_context",out var declarations) || declarations.ValueKind != JsonValueKind.Object) return;
        foreach (var declaration in declarations.EnumerateObject())
        {
            var body = declaration.Value;
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("requires",out var requires) || requires.ValueKind != JsonValueKind.Object)
            { errors?.Add($"common/flags: {declaration.Name} needs a requires object."); continue; }
            var conditions = new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase);
            var valid = true;
            foreach (var term in requires.EnumerateObject())
            {
                if (!IsKnownSource(term.Name))
                { errors?.Add($"common/flags: unknown context source {term.Name}."); valid = false; continue; }
                if (term.Value.ValueKind == JsonValueKind.String) conditions[term.Name] = new[]{Slug(term.Value.GetString())};
                else if (term.Value.ValueKind == JsonValueKind.Array && term.Value.EnumerateArray().All(x=>x.ValueKind==JsonValueKind.String))
                    conditions[term.Name] = term.Value.EnumerateArray().Select(x=>Slug(x.GetString())).ToArray();
                else { errors?.Add($"common/flags: invalid context values for {declaration.Name}/{term.Name}."); valid = false; }
            }
            if (!valid) continue;
            if (conditions.Count == 0) { ContextRules.Remove(declaration.Name); continue; }
            var fallback = body.TryGetProperty("otherwise",out var alternate) && alternate.ValueKind == JsonValueKind.String
                ? Slug(alternate.GetString()) : "";
            ContextRules[declaration.Name] = new(conditions,fallback);
        }
    }

    // Positions refer to the unfiltered list. A generated candidate can come
    // from a former identity or a parent, so matching the country's tag alone
    // misses workshop art. Preserve the actual choice and declared rule slots.
    private struct CandidateSources
    {
        public int SelectedCount, ParentStart, ParentEnd;
        public List<RegimeFlag> ProclaimedRules;

        public readonly bool Retired(int index, string sprite, Nation nation, string tag)
        {
            if (index < SelectedCount || (index >= ParentStart && index < ParentEnd)) return false;
            // A context redirect may cross from a political series to a cultural
            // one. Check the effective sprite after the final redirection.
            if (LegacyTemplatePolicy(sprite) is not true) return false;
            if (ProclaimedRules is not null)
                foreach (var rule in ProclaimedRules)
                    if (rule.Sprite == sprite) return false;
            // Existing mods may deliberately enable a movement's own political
            // series. That option never opts into a parent or formable series.
            var movementOptIn = !PreferMovementBase && nation.Movement is { Exile: false } &&
                string.IsNullOrEmpty(nation.FormedNationId) && IsRegimeVariantId(sprite) &&
                sprite.StartsWith("flag_" + tag + "_", StringComparison.Ordinal);
            return !movementOptIn;
        }
    }

    private static List<string> ApplyContextRules(Campaign c, Nation n, List<string> names,
        string tag, CandidateSources sources)
    {
        var culture = ValueOf("culture", c, n);
        bool stable = PreferCountryBase && KeepsNationalIdentity(n);
        string home = stable ? "flag_" + tag : "";
        string form = stable ? Slug(n.FormedNationId) : "";
        string shared = stable ? "flag_formable_" + form : "";
        string local = stable ? home + "_" + form : "";
        // Iterate backwards so original candidate positions remain valid while
        // applying the existing culture/tag constraints before redirection.
        for (var i = names.Count-1; i >= 0; i--)
        {
            var name = names[i];
            if ((GenericCultures.TryGetValue(name, out var cultures) && cultures.Length > 0 &&
                 !cultures.Contains(culture, StringComparer.OrdinalIgnoreCase)) ||
                (GenericTags.TryGetValue(name, out var tags) && tags.Length > 0 &&
                 !tags.Contains(tag, StringComparer.OrdinalIgnoreCase)))
            {
                names.RemoveAt(i);
                continue;
            }
            var stableIdentity = stable && (name == home || name == shared || name == local);
            var resolved = false;
            // Bounded even for a mod that accidentally creates a fallback cycle.
            for (var depth = 0; depth < 16; depth++)
            {
                if (!ContextRules.TryGetValue(name,out var rule) || rule.Requires.All(pair =>
                    (stableIdentity && pair.Key is "ideology" or "government") ||
                    pair.Value.Contains(ValueOf(pair.Key,c,n),StringComparer.OrdinalIgnoreCase)))
                { resolved = true; break; }
                name = rule.Otherwise;
                if (name.Length == 0) break;
            }
            if (!resolved || name.Length == 0 || sources.Retired(i, name, n, tag))
                names.RemoveAt(i);
            else names[i] = name;
        }
        return names;
    }
}
