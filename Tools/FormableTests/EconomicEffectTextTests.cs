using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class EconomicEffectTextTests
{
    [TestSuite("--economic-effect-text-only", IncludeInDefaultRun = false,
        Description = "Scripted economic choices distinguish raw productivity, lender confidence points and relative percentages.")]
    public static void Run()
    {
        var world = ExclaveSupplyTests.Rack();
        var nation = world.Nations[0];
        var previous = Loc.Language;
        try
        {
            foreach (var language in new[] { "english", "russian" })
            {
                Loc.Language = language;
                var ru = language == "russian";
                nation.Productivity = 1;
                nation.CreditConfidence = .5f;
                var stamp = CampaignFingerprint.Of(world);
                string Compact(string key, float value) =>
                    ScriptedEffects.InlineSummary(world, nation, ScriptedEffects.From((key, value)));
                string Listed(string key, float value) =>
                    ScriptedEffects.Lines(ScriptedEffects.From((key, value))).Single();
                string Preview(string key, float value) =>
                    ScriptedEffects.PreviewForNation(world, nation, ScriptedEffects.From((key, value))).Single();
                string Decimal(decimal value) => value.ToString(Loc.Culture);
                string Points(decimal value) => Loc.Format("fmt.points", "−" + Decimal(value));
                void Check(bool success, string reason)
                {
                    if (!success) throw new InvalidOperationException($"Economic effects {language} {reason}");
                    Console.WriteLine($"PASS economic effects {language} {reason}");
                }

                var prod = ru ? "Производительность" : "Productivity";
                var confidence = ru ? "Доверие кредиторов" : "Lender confidence";
                var flat = "+" + Decimal(.005m);
                var actual = Compact("productivity", .005f);
                Check(actual == prod + " " + flat && Listed("productivity", .005f).EndsWith(flat) &&
                    Preview("productivity", .005f).Contains(Decimal(1.005m)), "raw output multiplier " + actual);
                var points = Points(.8m);
                actual = Compact("credit_confidence", -.008f);
                Check(actual == confidence + " " + points && Listed("credit_confidence", -.008f).EndsWith(points) &&
                    Preview("credit_confidence", -.008f).Contains(points), "confidence points " + actual);
                actual = Compact("credit_confidence_percent", -.008f);
                Check(actual.EndsWith("−" + Decimal(.8m) + "%") &&
                    Preview("credit_confidence_percent", -.008f).Contains(Points(.4m)),
                    "a relative loss at 50% is half as many points " + actual);
                Check(Compact("productivity_set", 1.005f).EndsWith("= " + Decimal(1.005m)) &&
                    Listed("productivity_set", 1.005f).EndsWith("= " + Decimal(1.005m)) &&
                    Compact("productivity_mult", 1.005f).EndsWith("×" + Decimal(1.005m)) &&
                    Compact("productivity_percent", .005f).EndsWith("+" + Decimal(.5m) + "%") &&
                    Compact("credit_confidence_set", .505f).EndsWith("= " + Decimal(50.5m) + "%"),
                    "setting a fractional multiplier, multiplying it and applying a relative gain");
                var names = ScriptedEffects.InlineSummary(world, nation, ScriptedEffects.From(
                    ("political_points", -2f), ("standard_of_living", .01f), ("construction_capacity", 1f)));
                Check(names.Contains(ru ? "Политический вес" : "Political credit") &&
                    names.Contains(ru ? "Уровень жизни" : "Standard of living") &&
                    names.Contains(ru ? "Строительные мощности" : "Construction capacity") &&
                    Compact("political_points", 1234).EndsWith(1234.ToString("N0", Loc.Culture)),
                    "full labels and local grouping " + names);
                Check(CampaignFingerprint.Of(world) == stamp, "reading does not apply the change");
                nation.CreditConfidence = .003f;
                Check(Preview("credit_confidence", -.008f).Contains(Points(.3m)),
                    "the live preview reports the actual loss at the lower bound");
            }
        }
        finally { Loc.Language = previous; }
    }
}
