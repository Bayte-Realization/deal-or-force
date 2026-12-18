using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static class EvolutionCatalogTests
{
    [TestSuite("--evolution-catalog-only", Order = 4703, IncludeInDefaultRun = false,
        Description = "State evolution JSON and YAML, partial overrides, atomic rejection and invalidation")]
    public static void Run()
    {
        static void Check(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException("Evolution catalogue: " + detail);
        }
        static List<string> Merge(string text, string format = "json")
        {
            using var doc = StructuredData.ParseDocument("evolution." + format, text);
            var errors = new List<string>();
            EvolutionCatalog.Merge(doc.RootElement, errors);
            return errors;
        }

        EvolutionCatalog.ResetCatalog();
        try
        {
            Check(Merge("""{"rules":{"bad_style":{"style":"a b"},"bad_image":{"style":"republic","flag":"../bad.png"}}}""").Count == 2 &&
                EvolutionCatalog.Find("bad_style") is null && EvolutionCatalog.Find("bad_image") is null,
                "invalid style and sprite ids are rejected");
            var revision = EvolutionCatalog.Revision;
            var stamp = CountryNames.SpellingStamp;
            var errors = Merge("""
                rules:
                  probe_z:
                    style: union
                    tags: [pol, FRA]
                    min_stability: 0.6
                    min_prestige: 125
                    priority: 2
                  probe_a: {style: federation, priority: 2}
                  probe_b: {style: realm, priority: 10}
                """, "yaml");
            Check(errors.Count == 0, string.Join(" / ", errors));
            Check(EvolutionCatalog.Revision != revision && CountryNames.SpellingStamp != stamp, "publish and invalidate");
            var rules = EvolutionCatalog.Rules;
            Check(ReferenceEquals(rules, EvolutionCatalog.Rules), "readers reuse a sorted snapshot");
            Check(rules.Where(r => r.Id is "probe_z" or "probe_a" or "probe_b").Select(r => r.Id)
                .SequenceEqual(new[] { "probe_b", "probe_a", "probe_z" }), "priority then ordinal id");
            var initial = EvolutionCatalog.Find("probe_z");
            Check(initial is { Reason: "institutions", Condition: "always", Sovereignty: "any", Enabled: true,
                GreatPower: false, HoldDays: 0, MinStates: 0, MinPrestige: 125f } &&
                initial.Tags.SequenceEqual(new[] { "POL", "FRA" }), "defaults and tag parsing");

            revision = EvolutionCatalog.Revision;
            stamp = CountryNames.SpellingStamp;
            errors = Merge("""
                {"rules":{
                  "probe_z":{"priority":88,"hold_days":-1,"min_prestige":1001,"min_literacy":1.2,
                             "min_stability":-0.1,"reason":"powr","sovereignty":"ruler","condition":"all",
                             "great_power":"true","tags":["POL",null],"min_technolgies":1,"min_states":1.5},
                  "probe_missing":{"enabled":false},
                  "probe_bad":{"style":" "},
                  "probe_a":{"remove":true},
                  "probe_a":{"style":"duplicate"}
                }}
                """);
            foreach (var key in new[] { "hold_days", "min_prestige", "min_literacy", "min_stability", "reason",
                "sovereignty", "condition", "great_power", "tags", "min_technolgies", "min_states", "probe_missing",
                "probe_bad", "probe_a" })
                Check(errors.Any(e => e.Contains(key, StringComparison.Ordinal)), "diagnostic for " + key);
            Check(EvolutionCatalog.Revision == revision && CountryNames.SpellingStamp == stamp &&
                ReferenceEquals(initial, EvolutionCatalog.Find("probe_z")) && EvolutionCatalog.Find("probe_a") is not null &&
                EvolutionCatalog.Find("probe_missing") is null && EvolutionCatalog.Find("probe_bad") is null,
                "invalid document kept prior values and caches");

            errors = Merge("""
                {"rules":{
                  "probe_z":{"great_power":true,"sovereignty":"independent","reason":"power","condition":"expansion",
                             "enabled":false,"tags":[],"hold_days":30,"min_growth":5},
                  "probe_b":{"min_states":-1},
                  "probe_a":{"remove":true}
                }}
                """);
            var updated = EvolutionCatalog.Find("probe_z");
            Check(errors.Count == 1 && errors[0].Contains("probe_b", StringComparison.Ordinal) &&
                EvolutionCatalog.Find("probe_b").MinStates == 0 && EvolutionCatalog.Find("probe_a") is null,
                "a rejected rule does not block valid siblings");
            Check(updated is { Style: "union", Enabled: false, GreatPower: true, Sovereignty: "independent",
                Reason: "power", Condition: "expansion", HoldDays: 30, MinGrowth: 5, MinStability: .6f,
                MinPrestige: 125f } && updated.Tags.Length == 0 && initial.Tags.Length == 2,
                "omitted fields survive and an explicit empty filter clears the previous one");
            Check(Merge("""{"rules":{"probe_z":{"enabled":true,"tags":["MUG"]}}}""").Count == 0 &&
                  EvolutionCatalog.Find("probe_z").Enabled, "later overlays can reactivate disabled rules");
            Check(Merge("""{"ruless":{}}""").Count > 0 && Merge("""{"rules":[]}""").Count > 0, "root diagnostics");
        }
        finally { EvolutionCatalog.ResetCatalog(); }
        Check(EvolutionCatalog.Find("probe_z") is null, "reset dropped overlays");
    }
}
