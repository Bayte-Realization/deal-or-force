using System;
using System.Linq;
using DealOrForce.Simulation;
using static DealOrForce.Tools.BenchChecks;

namespace DealOrForce.Tools;

internal static class OpeningReferencesReport
{
    [SimBenchReport("--opening-references-only", SimBenchPhase.PreWarm,
        Description = "2024 map corrections, fixed and generated identities, journal captions")]
    public static int Run(SimBenchContext ctx)
    {
        var c = ctx.Campaign;
        if (c.ProvinceMap is null || c.ElapsedDays != 0 || c.ScenarioId != "2024")
            throw new InvalidOperationException("Run the opening references probe on a fresh mapped 2024 campaign.");
        var failures = Check("every authored region correction has land and the expected population", AuthoredRegionsExist(c));
        failures += Check("opening names use stable keys", CountriesAreNamedByTag(c, ctx.BookmarkTags));
        failures += Check("visible captions have English entries", TheEnglishTableIsAnIndex());

        var reef = c.States.Single(s => s.Id == "mx_alc");
        var source = HistoryDataLoader.StatedRegions(c)[reef.MapIndex];
        var provinces = c.ProvinceMap.ProvincesOfState(reef.MapIndex).ToArray();
        failures += Check("the reef has Mexican land and no permanent residents",
            source.Population == 0 && reef.Population == 0 && provinces.Length > 0 &&
            provinces.All(p => !c.ProvinceMap.IsWater(p) &&
                c.NationByMapIndex(c.ProvinceMap.ProvinceToNation[p])?.Tag == "MEX" &&
                c.NationByMapIndex(c.ProvinceController[p])?.Tag == "MEX")
                ? "" : "reef history, provinces or sovereignty changed");
        var inhabited = new HistoryDataLoader.RegionFigures { Population = 100 };
        var weight = new HistoryDataLoader.RegionFigures { Population = 0, IsWeight = true };
        failures += Check("an explicit zero is distinct from a missing figure, a weight and lost inhabitants",
            AuthoredPopulationProblem(0, source, false, true).Length == 0 &&
            AuthoredPopulationProblem(0, inhabited, false, true).Length > 0 &&
            AuthoredPopulationProblem(0, null, false, true).Length > 0 &&
            AuthoredPopulationProblem(0, weight, false, true).Length > 0 &&
            AuthoredPopulationProblem(-1, source, false, true).Length > 0 &&
            AuthoredPopulationProblem(1, source, false, true).Length > 0 &&
            AuthoredPopulationProblem(1, source, false, false).Length == 0
                ? "" : "incorrect opening population rule");

        var language = Loc.Language;
        var english = ReadLocalizationTable("english");
        try
        {
            foreach (var name in new[] { "english", "russian" })
            {
                Loc.Language = name;
                var movement = new Nation
                {
                    Tag = "DRZ", Name = "Renamed in the catalogue",
                    Movement = new MovementState { Id = "suwayda_druze_assembly" }
                };
                var civic = CountryNames.ForDisplay(movement);
                movement.Movement.Landless = false;
                var state = CountryNames.Resolve(movement, true);
                failures += Check("movement and state have different stable identities in " + name,
                    civic == Loc.Get("Suwayda Druze Assembly") && state == Loc.Get("Jabal al-Arab") &&
                    civic != state ? "" : $"{civic} / {state}");

                var allocated = new Nation
                {
                    Tag = "T02", Name = "Stored English snapshot", MapIndex = SecessionEvents.FirstDynamicMapIndex,
                    SecededFromId = c.NationByTag("TUR").Id, FoundNameKind = "tag", FoundNameId = "TUR"
                };
                var founded = GeneratedNameResolves(c, allocated, english);
                allocated.FoundNameKind = "";
                var literal = GeneratedNameResolves(c, allocated, english);
                allocated.Name = "rising:regional_salvation_front@ye_mr@Al Mahrah:YEM:Yemen";
                var uprising = GeneratedNameResolves(c, allocated, english);
                allocated.Name = "rising:missing_template:YEM:Yemen";
                var broken = GeneratedNameResolves(c, allocated, english);
                failures += Check("campaign-only names require a valid founding or uprising recipe in " + name,
                    founded && uprising && !literal && !broken ? "" : $"founding={founded}, uprising={uprising}, literal={literal}, unknown={broken}");
            }
        }
        finally { Loc.Language = language; }
        Console.WriteLine($"OPENING_REFERENCES failures={failures}");
        return failures == 0 ? 0 : 1;
    }
}
