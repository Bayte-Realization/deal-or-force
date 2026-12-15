using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class EarlyBookmarkTests
{
    [TestSuite("--early-bookmarks-only", Order = 3184, IncludeInDefaultRun = false,
        Description = "Check populated historical starts, the era clock and campaign reloads.")]
    public static void Run()
    {
        foreach (var year in new[] { "1619", "1854" })
        {
            var entry = ScenarioLibrary.Find(year);
            var c = ScenarioLibrary.Create(entry, 42);
            var before = c.Nations.ToDictionary(n=>n.Id,n=>n.Population);
            Check(ScenarioCatalog.LastWorldErrors.Count == 0, year + " clean generation");
            Check(ScenarioWorldCheck.AttachMap(c, out _), year + " map attached");
            Check(c.Nations.Where(n=>n.Movement is not null).All(n=>n.Movement.Id.EndsWith("_" + year)),
                year + " modern organisations excluded");
            var roster = c.Nations.Where(n=>before.ContainsKey(n.Id)).ToList();
            Check(roster.All(n=>c.HasOwnedLand(n) && c.StatesOf(n).Length > 0),
                year + " every country in roster is present on the standard map");
            Check(roster.All(n=>before[n.Id] == n.Population && c.StatesOf(n).Sum(s=>s.Population)==n.Population),
                year + " population distributed exactly on historical borders");
            Check(c.States.All(s=>s.NationMapIndex==0 || s.Population==0 || s.PopulationGroups.Sum(g=>g.Size)==s.Population),
                year + " population groups agree with region totals");
            Check(c.HistoricalEra is { Continuous: true } && c.EraNorms.Active, year + " evolving norms");
            Check(c.HistoricalEra.Id == (year == "1619" ? "confessional" : "industrial"),
                year + " starts on the correct step of the ladder");
            Check(c.NationByTag("KOR").SubjectSinceDay == 0, year + " no preloaded decade of annexation credit");
            Check(!Availability.Allowed(c,c.Player,TechnologyCatalog.Of("world_wide_web")), year + " distant knowledge gated");
            Check(BuildingRules.Refusal(c,c.Player,BuildingKind.ElectronicsPlant).Length > 0,
                year + " electronics factory requires progress");
            var ruler = c.Player;
            Check(ruler.Market[Commodity.Electronics].Demand == 0 &&
                ruler.Market[Commodity.Electronics].Production == 0 &&
                !ruler.Market[Commodity.Electronics].IsShortage, year + " no phantom electronics on opening");
            Check(ruler.Market[Commodity.Food].Demand > 0, year + " staples still in demand");
            if (year == "1619")
            {
                Check(!ruler.HasTechnology("railways") &&
                    BuildingRules.Refusal(c,ruler,BuildingKind.RailNetwork).Length > 0,
                    "railways cannot be built in 1619");
            }
            else
            {
                Check(ruler.Tag == "PRU" && ruler.HasTechnology("railways") &&
                    BuildingRules.Refusal(c,ruler,BuildingKind.RailNetwork).Length == 0,
                    "industrial Prussia opens rail construction");
                Check(c.HasOwnedLand(c.NationByTag("HEH")) && c.HasOwnedLand(c.NationByTag("HES")),
                    "both Hessian states survive a shared capital cell");
            }

            var failure = ScenarioWorldCheck.Run(c, 14);
            Check(failure is null, year + " two weeks without simulation fault: " + failure);
            Check(c.HasOwnedLand(c.NationByTag("KOR")), year + " Joseon survives the opening reviews");
            var original = CampaignFingerprint.Of(c);
            var save = SaveSystem.ExportNetworkSnapshot(c, "");
            var result = SaveSystem.ImportNetworkSnapshot(save, "");
            Check(result.Success, year + " reload succeeds: " + result.Warning);
            var restored = result.Campaign;
            Check(ScenarioWorldCheck.AttachMap(restored, out _), year + " reload map");
            Check(restored.HistoricalEra.Clock == c.HistoricalEra.Clock &&
                restored.NationByTag(ruler.Tag).Population == ruler.Population, year + " calendar and residents restored");
            Check(original == CampaignFingerprint.Of(restored), year + " loaded fingerprint " + original);

            var know = ruler.Technologies.ToArray();
            var step = c.HistoricalEra.NextId;
            c.Date = new GameDate(year == "1619" ? 1720 : 1905, 1, 1);
            typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, 24L * 21);
            LateModernEra.Tick(c);
            var clock = c.HistoricalEra.Clock;
            LateModernEra.Tick(c);
            Check(c.HistoricalEra.Id == step && c.HistoricalEra.Clock == clock && c.HistoricalEra.Transition == 0,
                year + " one smooth transition, no duplicate ticks");
            Check(know.SequenceEqual(ruler.Technologies), year + " no free technology at transition");
        }
        var standard = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"),42);
        Check(standard.HistoricalEra is null && !standard.EraNorms.Active, "normal game after a historical campaign");
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
        Console.WriteLine("PASS early start " + message);
    }
}
