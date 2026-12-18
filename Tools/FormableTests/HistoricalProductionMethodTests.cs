using System;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class HistoricalProductionMethodTests
{
    [TestSuite("--historical-production-methods-only", Order = 4777, IncludeInDefaultRun = false,
        Description = "Eight modern production options on the continuous ladder, plus clean scenario switches")]
    public static void Run()
    {
        try
        {
            foreach (var year in new[] { "1619", "1986", "1854", "2024" })
            {
                var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
                new ModLoader().ApplyCampaignData(c);
                var historical = year is "1619" or "1854";
                var table = Availability.ProductionMethods;
                Check(Availability.CountOf(table) == (historical ? 8 : 0), year + " table scope");
                var n = c.NationByTag(year == "1619" ? "ENG" : "GBR");
                n.Literacy = 1f;
                n.Productivity = 1.5f;
                Check(ProductionMethods.CanUse(c, n, ProductionMethods.Find("pm_civilian_automated"), out _) ==
                    !historical, year + " opening eligibility");
                if (!historical) continue;
                Check(!Availability.Problems().Any(x => x.StartsWith("availability/production_methods/")),
                    year + " references");
                var opening = c.HistoricalEra;
                var fp = CampaignFingerprint.Of(c);
                foreach (var id in Availability.IdsOf(table))
                {
                    var rule = Availability.RuleOf(table, id);
                    var method = ProductionMethods.Find(id);
                    Check(method is { IsDefault: false } && rule.RequiresTechnologies.Length > 0, id + " method");
                    var before = n.Technologies.ToArray();
                    var ladder = EraSets.LadderOf(c.ScenarioMeta.EraSet);
                    var stage = EraSets.IndexOf(ladder, rule.FromEra);
                    Check(stage > 0, id + " historical gate");
                    n.Technologies.Clear();
                    n.Technologies.AddRange(rule.RequiresTechnologies);
                    c.HistoricalEra = stage - 1 == opening.Clock.Index ? opening :
                        LateModernEra.Restore(c, new EraClock(stage - 1, 0, 0, 0, 0));
                    Check(!ProductionMethods.CanUse(c, n, method, out _), id + " before opening");
                    c.HistoricalEra = LateModernEra.Restore(c, new EraClock(stage, 0, 0, 0, 0));
                    Check(ProductionMethods.CanUse(c, n, method, out _), id + " on opening");
                    n.Technologies.RemoveAt(0);
                    Check(!ProductionMethods.CanUse(c, n, method, out _), id + " needs every technology");
                    n.Technologies.Clear();
                    n.Technologies.AddRange(before);
                    c.HistoricalEra = opening;
                }
                Check(CampaignFingerprint.Of(c) == fp, "inspection mutated " + year);
            }
            Console.WriteLine("PASS historical production method rules");
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ScenarioContent.Clear();
            Availability.ResetCatalog();
        }
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Historical methods: " + detail);
    }
}
