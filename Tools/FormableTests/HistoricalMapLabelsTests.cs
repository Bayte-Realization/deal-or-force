using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static partial class HistoricalMapLabelsTests
{
    [TestSuite("--historical-map-labels-only", Order = 3398, IncludeInDefaultRun = false,
        Description = "Historical map text follows the live era, calendar, owners, language and divided territory.")]
    public static void Run()
    {
        var language = Loc.Language;
        var oldMap = MapCatalog.ActiveMapId;
        try
        {
            Check(MapCatalog.SetActiveMap(MapCatalog.StandardId), "standard map selected");
            ProvinceOwnership.ResetCatalog();
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
            new ModLoader().ApplyCampaignData(c);
            if (!ScenarioWorldCheck.AttachMap(c, out var error)) throw new Exception(error);
            var fingerprint = CampaignFingerprint.Of(c);
            var rng = c.Random.State;
            var lettering = new HistoricalMapLettering();
            var cities = CityCatalog.All;
            var anchors = new CityCatalog.MapAnchor[cities.Count];
            int index = CityCatalog.IndexOf("volgograd_rus");
            foreach (var id in new[] { "volgograd_rus", "samara_rus", "tver_rus" })
            {
                var i = CityCatalog.IndexOf(id);
                anchors[i] = CityCatalog.AnchorOnLand(c.ProvinceMap, cities[i].Latitude, cities[i].Longitude);
            }
            Loc.Language = "english";
            Check(lettering.Refresh(c, cities, anchors) && lettering.Caption(index) == "Tsaritsyn",
                "the 1619 map reads the bounded city rule");
            Check(!lettering.Refresh(c, cities, anchors), "an unchanged view needs no new layout");
            Loc.Language = "russian";
            Check(lettering.Refresh(c, cities, anchors) && lettering.Caption(index) == "Царицын",
                "the same view changes language while paused");
            CheckSlovakTowns(c, lettering, cities, anchors);
            CheckBaltic(c, lettering, cities, anchors);
            CheckBalticRegion(c, lettering, cities, anchors);
            var mod = cities.ToArray();
            mod[index] = new CityDefinition { Id = cities[index].Id, Name = "My own town" };
            Check(lettering.Refresh(c, mod, anchors) && lettering.Caption(index) == null,
                "a replacement city keeps the mod's name");

            var divided = new HashSet<int>();
            HistoricalMapLettering.CollectDivided(c, divided);
            var parent = c.States.First(s => s.Id == "ru_sta");
            var parts = c.States.Where(s => s.ParentMapIndex == parent.MapIndex).ToArray();
            Check(parts.Any(p => p.NationMapIndex != parent.NationMapIndex) && divided.Contains(parent.MapIndex),
                $"the original Stavropol caption spans different owners ({parts.Length + 1} live regions)");

            // The picker counts only the 100 unclaimed provinces. The original Saudi
            // raster shape spans another nine provinces under Ottoman ownership.
            var eastern = c.States.First(s => s.Id == "sa_04");
            var ottoman = c.NationByTag("OTT");
            var easternParts = c.States.Where(s => s.ParentMapIndex == eastern.MapIndex).ToArray();
            int held = easternParts.Where(p => p.NationMapIndex == ottoman.MapIndex)
                .Sum(p => c.ProvinceMap.ProvincesOfState(p.MapIndex).Length);
            Check(ColonisationCore.IsUnclaimed(eastern) && ColonisationCore.Provinces(c, eastern) == 100 &&
                  held == 9 && divided.Contains(eastern.MapIndex),
                $"Eastern Province keeps 100 selectable provinces and {held} Ottoman provinces outside its live selection");
            var medina = c.States.First(s => s.Id == "sa_03");
            Check(c.ProvinceMap.ProvincesOfState(medina.MapIndex).Length == 25 &&
                  !c.States.Any(s => s.ParentMapIndex == medina.MapIndex) && !divided.Contains(medina.MapIndex),
                "the intact 25-province Al Madinah retains its background caption");
            Check(CampaignFingerprint.Of(c) == fingerprint && c.Random.State == rng,
                "reading the map leaves the campaign and RNG untouched");

            var ladder = EraSets.LadderOf(EraSets.DefaultSetId);
            Check(!HistoricalMapLettering.TryRule("volgograd_rus,Test,until_era=cold_war", out _) &&
                  !HistoricalMapLettering.TryRule("volgograd_rus,Test,year_after=1588;year_before=1925;unknown=x", out _),
                "incomplete dates and unrecognised restrictions cannot activate a row");
            Check(HistoricalMapLettering.TryRule("samara_rus,Test,year_after=1934;year_before=1991;from_era=cold_war;until_era=globalisation;owner_ideology=communism", out var r) &&
                  r.Matches(1955, "cold_war", ladder, "communism") &&
                  !r.Matches(1955, "total_war", ladder, "communism") &&
                  !r.Matches(1955, "cold_war", ladder, "liberalism") &&
                  !r.Matches(1991, "late_cold_war", ladder, "communism"),
                "owner, date and current era must all match");

            foreach (var part in parts) part.NationMapIndex = parent.NationMapIndex;
            HistoricalMapLettering.CollectDivided(c, divided);
            Check(!divided.Contains(parent.MapIndex), "reunification restores the background name");
            DomesticCrisesTests.Day(c, 7);
            c.Date = new GameDate(1955, 1, 1);
            c.HistoricalEra = LateModernEra.Restore(c, new EraClock(6, 7, 7, 0, 0));
            foreach (var id in new[] { "volgograd_rus", "samara_rus", "tver_rus" })
            {
                var province = anchors[CityCatalog.IndexOf(id)].ProvinceId;
                var owner = c.NationByMapIndex(c.ProvinceMap.ProvinceToNation[province]);
                if (owner == null) throw new Exception("No owner of " + id);
                owner.Ideology = "communism";
            }
            lettering.Refresh(c, cities, anchors);
            Check(lettering.Caption(index) == "Сталинград" &&
                  lettering.Caption(CityCatalog.IndexOf("samara_rus")) == "Куйбышев" &&
                  lettering.Caption(CityCatalog.IndexOf("tver_rus")) == "Калинин",
                "the same campaign resolves three bounded names after an era change");
            Check(CityCatalog.DisplayName(c, cities[index]) == "Сталинград",
                "a menu honours owner ideology without a globe anchor array");
            c.Date = new GameDate(1962, 1, 1);
            lettering.Refresh(c, cities, anchors);
            Check(lettering.Caption(index) == null, "the calendar closes a rule even inside the same era");
            var industrial = ScenarioLibrary.Create(ScenarioLibrary.Find("1854"), 42);
            CheckSlovakTowns(industrial, lettering, cities, anchors);
            CheckBaltic(industrial, lettering, cities, anchors);
            CheckBalticRegion(industrial, lettering, cities, anchors);
            CheckBalticOverrides(industrial, lettering, cities, anchors);
            var modern = new Campaign(42);
            lettering.Refresh(modern, cities, anchors);
            Check(CityCatalog.DisplayName(modern, CityCatalog.Find("kaliningrad_rus")) == "Калининград",
                "a modern campaign ignores the last menu snapshot");
            Check(lettering.Caption(CityCatalog.IndexOf("samara_rus")) == null,
                "switching to a game without the era clock discards old text");
        }
        finally
        {
            Loc.Language = language;
            MapCatalog.SetActiveMap(oldMap);
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
        }
    }

    private static void CheckSlovakTowns(Campaign c, HistoricalMapLettering lettering,
        IReadOnlyList<CityDefinition> cities, CityCatalog.MapAnchor[] anchors)
    {
        int west = CityCatalog.IndexOf("bratislava_svk");
        int kosice = CityCatalog.IndexOf("kosice_svk");
        int presov = CityCatalog.IndexOf("presov_svk");
        Check(DemographyCatalog.DenominationsOf("catholic", "sk_pv", "SVK", "slovak").Single() == ("catholic", 1f),
            "an early Slovakia would still use the unsplit Catholic family");
        var date = c.Date;
        Loc.Language = "english";
        lettering.Refresh(c, cities, anchors);
        Check(lettering.Caption(west) == "Pressburg" && lettering.Caption(kosice) == "Kassa" &&
              lettering.Caption(presov) == "Eperjes", "three dated names in the " + c.Date.Year + " bookmark");
        Loc.Language = "russian";
        lettering.Refresh(c, cities, anchors);
        Check(lettering.Caption(west) == "Пресбург" && lettering.Caption(kosice) == "Кашша" &&
              lettering.Caption(presov) == "Эперьеш", "Russian city names while paused");
        c.Date = new GameDate(1918, 1, 1);
        lettering.Refresh(c, cities, anchors);
        Check(lettering.Caption(west) == "Пресбург" && lettering.Caption(kosice) == null &&
              lettering.Caption(presov) == null, "eastern labels stop before the 1918 transition");
        c.Date = new GameDate(1919, 1, 1);
        lettering.Refresh(c, cities, anchors);
        Check(lettering.Caption(west) == null, "Bratislava reverts to the regular city name in 1919");
        c.Date = date;
        lettering.Refresh(c, cities, anchors);
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Historical map labels: " + detail);
        Console.WriteLine("PASS historical map labels: " + detail);
    }
}
