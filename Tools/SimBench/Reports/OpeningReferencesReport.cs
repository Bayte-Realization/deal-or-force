using System;
using System.Collections.Generic;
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
            failures += Check("dormant movements retain their own identity through statehood in every shipped language",
                MovementIdentities(c, english));
            failures += Check("a local movement requires its actual people, homeland and typed identity",
                LocalMovementOrigin(english));
        }
        finally { Loc.Language = language; }
        Console.WriteLine($"OPENING_REFERENCES failures={failures}");
        return failures == 0 ? 0 : 1;
    }

    private static string LocalMovementOrigin(Dictionary<string, string> english)
    {
        var fixture = new Campaign(16);
        fixture.States.Add(new ScenarioState { Id = "charter_home", Name = "Founding district", MapIndex = 3201 });
        var actor = fixture.AddNation(new Nation
        {
            Tag = "E42", Iso = "E42", Name = "Stored snapshot", MapIndex = Movements.FirstMapIndex,
            FoundNameKind = "culture", FoundNameId = "english", FoundNameForm = "republic",
            Movement = new MovementState { Id = "e42" }
        });
        actor.FoundedCultures.Add("english");
        actor.Movement.Peoples.Add("english");
        actor.Movement.Homeland.Add("charter_home");
        bool Valid() => GeneratedNameResolves(fixture, actor, english);
        if (!Valid()) return "the home, people and founding identity did not resolve";
        actor.Movement.Homeland[0] = "unknown";
        if (Valid()) return "an invented homeland passed";
        actor.Movement.Homeland[0] = "charter_home";
        actor.Movement.Peoples[0] = "french";
        if (Valid()) return "a different founding people passed";
        actor.Movement.Peoples[0] = "english";
        actor.FoundNameKind = "";
        if (Valid()) return "a snapshot without a recipe passed";
        actor.FoundNameKind = "culture";
        actor.GraduatedMovementId = actor.Movement.Id;
        actor.Movement = null;
        if (Valid()) return "graduation without a remembered homeland passed";
        fixture.Homelands[actor.Id] = new List<int> { 3201 };
        if (!Valid()) return "the recorded post-graduation identity did not resolve";
        actor.GraduatedMovementId = "";
        return Valid() ? "a matching temporary tag passed without a founding record" : "";
    }

    private static string MovementIdentities(Campaign c, Dictionary<string, string> english)
    {
        var dormant = MovementCatalog.All.Where(d => !d.Template && !d.StartActive && d.CanEmerge &&
            d.BelongsTo(c) && !english.ContainsKey($"country.{d.Tag}.name") &&
            !english.ContainsKey($"country.{d.Tag}.map")).ToArray();
        if (dormant.Length < 6) return $"only {dormant.Length} unreserved movement tags remain";
        foreach (var language in Loc.Languages.ToArray())
        {
            Loc.Language = language;
            foreach (var source in dormant)
            {
                var name = Loc.TextIn(language, $"movement.{source.Id}.name");
                var state = Loc.TextIn(language, $"movement.{source.Id}.state_name");
                var actor = new Nation
                {
                    Tag = source.Tag, Name = source.Name, MapIndex = Movements.FirstMapIndex,
                    Movement = new MovementState { Id = source.Id }
                };
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(state) || name == state ||
                    !AuthoredMovementResolves(actor, english) || actor.DisplayName != name)
                    return $"{language} {source.Id}: civic identity {actor.DisplayName} / {name}";
                actor.Movement = null;
                actor.Name = source.StateName;
                actor.GraduatedMovementId = source.Id;
                if (!AuthoredMovementResolves(actor, english) || CountryNames.Resolve(actor, true) != state)
                    return $"{language} {source.Id}: state identity {actor.DisplayName} / {state}";
                actor.GraduatedMovementId = "";
                if (AuthoredMovementResolves(actor, english) || CountryNames.TryMovementName(actor, out _, out _))
                    return $"{language} {source.Id}: unrelated reuse of {source.Tag} inherited the movement's name";
            }
        }

        Loc.Language = "russian";
        var definition = MovementCatalog.Of("kasai_constitutional_front");
        Movements.Activate(c, definition);
        var movement = c.NationByTag(definition.Tag);
        if (movement?.Movement?.Id != definition.Id || !AuthoredMovementResolves(movement, english))
            return "the movement was not identified on actual emergence";
        var incomplete = new Dictionary<string, string>(english);
        incomplete.Remove($"movement.{definition.Id}.state_name");
        if (AuthoredMovementResolves(movement, incomplete)) return "a missing state-name key was accepted";
        var seat = Movements.StateById(c, definition.Headquarters);
        var owner = c.NationByMapIndex(seat.NationMapIndex);
        if (!MovementRules.TakeRegion(c, movement, seat, owner, settle: false))
            return "the movement did not acquire its seat";
        MovementRules.GraduateToStatehood(c, movement);
        if (movement.Movement is not null || movement.GraduatedMovementId != definition.Id ||
            !AuthoredMovementResolves(movement, english) || CountryNames.Resolve(movement, true) != Loc.Get(definition.StateName))
            return "statehood lost the stable movement id or its title";
        var saved = movement.Name;
        movement.Name = "An unrelated English snapshot";
        bool rejected = !AuthoredMovementResolves(movement, english);
        movement.Name = saved;
        return rejected ? "" : "a stale movement id was accepted after an unrelated rename";
    }
}
