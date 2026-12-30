// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class OpeningResidencesTests
{
    [TestSuite("--opening-residences-only", IncludeInDefaultRun = false,
        Description = "Check historical capitals, seats of government, supply origins and Canadian place names.")]
    public static void Run()
    {
        var oldMap = MapCatalog.ActiveMapId;
        var language = Loc.Language;
        try
        {
            foreach (var map in MapCatalog.WorldIds)
            foreach (var year in new[] { "1619", "1854" })
            {
                if (!MapCatalog.SetActiveMap(map)) throw new InvalidOperationException(map);
                ProvinceOwnership.ResetCatalog();
                var world = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
                new ModLoader().ApplyCampaignData(world);
                if (!ScenarioWorldCheck.AttachMap(world, out var error)) throw new InvalidOperationException(error);
                CheckStart(world);
                Console.WriteLine($"PASS {year} {map} historical residences");
            }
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

    private static void CheckStart(Campaign c)
    {
        Loc.Language = "english";
        if (c.Date.Year == 1619)
        {
            Seat(c, "THA", "ayutthaya_tha", "Ayutthaya");
            Seat(c, "NLD", "the_hague_nld", "The Hague");
            Seat(c, "FUN", "sennar_sdn", "Sennar");
            return;
        }

        var opening = c.Date;
        Seat(c, "CAN", "quebec_can", "Québec");
        Canada(c, ("Bytown", "Canada East", "Canada West"));
        Loc.Language = "russian";
        Seat(c, "CAN", "quebec_can", "Квебек");
        Canada(c, ("Байтаун", "Восточная Канада", "Западная Канада"));
        c.Date = new GameDate(1855, 1, 1);
        Canada(c, ("Оттава", "Восточная Канада", "Западная Канада"));
        c.Date = new GameDate(1867, 1, 1);
        Canada(c, ("Оттава", "Квебек", "Онтарио"));
        Seat(c, "CAN", "quebec_can", "Квебек");
        c.Date = opening;
    }

    private static void Canada(Campaign c, (string City, string East, string West) names)
    {
        string Region(string id) => RegionNames.DisplayName(c, c.States.First(s => s.Id == id));
        var town = CityCatalog.DisplayName(c, CityCatalog.Find("ottawa_can"));
        var actual = (town, Region("ca_qc"), Region("ca_on"));
        if (actual != names)
            throw new InvalidOperationException($"{c.MapId} {c.Date.Year} expected {names}, got {actual}");
    }

    private static void Seat(Campaign c, string tag, string id, string label)
    {
        var n = c.NationByTag(tag) ?? throw new InvalidOperationException(tag);
        var city = CityCatalog.Find(id) ?? throw new InvalidOperationException(id);
        var point = CityCatalog.AnchorOnLand(c.ProvinceMap, city.Latitude, city.Longitude);
        string context = $"{c.MapId} {tag} {id} #{point.ProvinceId}";
        void Equal<T>(T actual, T expected)
        {
            if (!Equals(actual, expected))
                throw new InvalidOperationException($"{context} expected {expected}, got {actual}");
        }

        int p = point.ProvinceId;
        if (p <= 0) throw new InvalidOperationException(context);
        Equal(((int)c.ProvinceMap.ProvinceToNation[p], (int)c.ProvinceController[p]), (n.MapIndex, n.MapIndex));
        Equal(n.CapitalStateMapIndex, (int)c.ProvinceMap.ProvinceToState[p]);
        Equal((n.CapitalProvinceId, CapitalCore.SupplyOriginProvinceId(c, n)), (p, p));
        Equal((n.CapitalCityId, CapitalCore.SeatCity(c, n)?.Id), (id, id));
        Equal((CapitalCore.EffectiveLatitude(c, n), CapitalCore.EffectiveLongitude(c, n)),
            (point.Latitude, point.Longitude));
        Equal((CapitalCore.EffectiveName(c, n), CountryNames.Capital(n, c)), (label, label));
    }
}
