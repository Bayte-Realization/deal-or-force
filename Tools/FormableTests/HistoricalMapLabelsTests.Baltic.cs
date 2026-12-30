using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static partial class HistoricalMapLabelsTests
{
    private static void CheckBaltic(Campaign c, HistoricalMapLettering lettering,
        IReadOnlyList<CityDefinition> cities, CityCatalog.MapAnchor[] anchors)
    {
        var date = c.Date;
        var industrial = date.Year == 1854;
        int west = CityCatalog.IndexOf("gdansk_pol");
        int east = CityCatalog.IndexOf("kaliningrad_rus");
        void Names(string language, string port, string seat)
        {
            Loc.Language = language;
            lettering.Refresh(c, cities, anchors);
            Check((lettering.Caption(west) ?? cities[west].DisplayName) == port &&
                  (lettering.Caption(east) ?? cities[east].DisplayName) == seat,
                $"Baltic map labels in {language}, {c.Date.Year}");
            Check(CityCatalog.DisplayName(c, CityCatalog.Find("gdansk_pol")) == port &&
                  CityCatalog.DisplayName(c, CityCatalog.Find("kaliningrad_rus")) == seat,
                $"Baltic menu labels in {language}, {c.Date.Year}");
        }
        Names("english", industrial ? "Danzig" : "Gdańsk", "Königsberg");
        Names("german", "Danzig", "Königsberg");
        Names("russian", industrial ? "Данциг" : "Гданьск", "Кёнигсберг");
        Check(CityCatalog.DisplayName(c, CityCatalog.Find("tokyo_jpn")) == "Эдо" &&
              CityCatalog.DisplayName(c, CityCatalog.Find("seoul_kor")) == "Хансон",
            "the eastern seats use their opening names");
        Check(CityCatalog.DisplayName(c, CityCatalog.Find("st_petersburg_rus")) ==
              (industrial ? "Санкт-Петербург" : "Устье Невы"), "a site before the foundation of the city");
        Check(CityCatalog.DisplayName(c, CityCatalog.Find("sitka_usa")) ==
              (industrial ? "Ново-Архангельск" : "Ситка"), "the 1854 port name stays in its own bookmark");
        c.Date = new GameDate(1868, 1, 1);
        Check(CityCatalog.DisplayName(c, CityCatalog.Find("tokyo_jpn")) == "Токио",
            "the year closes the Edo rule");
        c.Date = date;
        Check(CityCatalog.DisplayName(c, null) == null, "an unnamed harbour keeps its fallback");
        var replacement = new CityDefinition { Id = cities[east].Id, Name = "Alternative" };
        Check(CityCatalog.DisplayName(c, replacement) == replacement.DisplayName,
            "a stale or custom city is not identified by a matching id alone");
        c.Date = new GameDate(1945, 1, 1);
        Names("russian", "Гданьск", "Кёнигсберг");
        c.Date = new GameDate(1946, 1, 1);
        Names("russian", "Гданьск", "Калининград");
        c.Date = date;
        lettering.Refresh(c, cities, anchors);
    }

    private static void CheckBalticRegion(Campaign c, HistoricalMapLettering lettering,
        IReadOnlyList<CityDefinition> cities, CityCatalog.MapAnchor[] anchors)
    {
        var date = c.Date;
        var state = c.States.First(s => s.Id == "ru_kgd");
        void Label(int year, string expected)
        {
            c.Date = new GameDate(year, 1, 1);
            lettering.Refresh(c, cities, anchors);
            Check(lettering.RegionName(state) == expected && RegionNames.DisplayName(c, state) == expected,
                $"Baltic map and menu region in {year}");
        }
        Loc.Language = "russian";
        Label(date.Year, date.Year == 1619 ? "Кёнигсберг" : "Восточная Пруссия");
        CheckPrussianCoast(c, lettering);
        if (date.Year == 1619) Label(1773, "Восточная Пруссия");
        Loc.Language = "english";
        Label(1854, "East Prussia");
        var replacement = new ScenarioState { Id = state.Id, Name = "Alternative" };
        Check(lettering.RegionName(replacement) == replacement.DisplayName, "a renamed region keeps its mod label");
        Check(!HistoricalMapLettering.TryRule(
            "region:ru_kgd,Test,year_after=1618;year_before=1946;owner_ideology=x", out _),
            "a region cannot silently ignore an unsupported owner restriction");
        Loc.Language = "russian";
        Label(1946, state.DisplayName);
        c.Date = date;
        lettering.Refresh(c, cities, anchors);
    }

    private static void CheckPrussianCoast(Campaign c, HistoricalMapLettering lettering)
    {
        var west = c.States.First(s => s.Id == "pl_pm");
        var expected = c.Date.Year == 1619 ? "Королевская Пруссия" : "Западная Пруссия";
        Check(lettering.RegionName(west) == expected && RegionNames.DisplayName(c, west) == expected,
            $"region around the Vistula estuary in {c.Date.Year}");
        if (c.Date.Year != 1854) return;
        var coast = c.States.First(s => s.Id == "pl_zp");
        Check(lettering.RegionName(coast) == "Померания", "Pomerania in 1854");
        foreach (var (id, name) in new[] { ("szczecin_pol", "Штеттин"), ("koszalin_pol", "Кёслин"),
                     ("gdynia_pol", "Гдинген"), ("chernyakhovsk_rus", "Инстербург") })
            Check(lettering.Caption(CityCatalog.IndexOf(id)) == name &&
                  CityCatalog.DisplayName(c, CityCatalog.Find(id)) == name, $"1854 coast {id}");
    }

    private static void CheckBalticOverrides(Campaign c, HistoricalMapLettering lettering,
        IReadOnlyList<CityDefinition> cities, CityCatalog.MapAnchor[] anchors)
    {
        int east = CityCatalog.IndexOf("kaliningrad_rus");
        try
        {
            Loc.Language = "russian";
            var state = c.States.First(s => s.Id == "ru_kgd");
            Loc.Merge("russian", """{"region.ru_kgd.name":"Край мода"}""", null);
            lettering.Refresh(c, cities, anchors);
            Check(lettering.RegionName(state) == "Край мода" && RegionNames.DisplayName(c, state) == "Край мода",
                "a mod's region title takes precedence on both surfaces");
            Loc.Merge("russian", """{"city.kaliningrad_rus.name":"Город мода"}""", null);
            lettering.Refresh(c, cities, anchors);
            Check(lettering.Caption(east) == null &&
                  CityCatalog.DisplayName(c, CityCatalog.Find("kaliningrad_rus")) == "Город мода",
                "a localized mod rename takes precedence on both surfaces");
            Loc.Merge("russian", """{"city.kaliningrad_rus.historical.Königsberg":"Старый город"}""", null);
            lettering.Refresh(c, cities, anchors);
            Check(lettering.Caption(east) == "Старый город" &&
                  CityCatalog.DisplayName(c, CityCatalog.Find("kaliningrad_rus")) == "Старый город",
                "a specific historical localization takes precedence over the mod's general label");
        }
        finally
        {
            Loc.ResetCatalog();
            Loc.Language = "russian";
        }
        Check(CityCatalog.DisplayName(c, CityCatalog.Find("kaliningrad_rus")) == "Кёнигсберг",
            "clearing overlays restores the era pack");
    }
}
