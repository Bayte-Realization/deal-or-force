using System;
using System.Collections.Generic;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class Isles1854Tests
{
    [TestSuite("--isles-1854-only", Order = 3473, IncludeInDefaultRun = false,
        Description = "Mediterranean islands, the Ionian protectorate, the Cyclades and both sides of the Aegean in 1854")]
    public static void Run()
    {
        var old = MapCatalog.ActiveMapId;
        try
        {
            foreach (var mapId in new[] { MapCatalog.StandardId, MapCatalog.TacticalId, MapCatalog.CompactId })
                Start(mapId);
        }
        finally
        {
            MapCatalog.SetActiveMap(old);
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
        }
    }

    private static void Start(string mapId)
    {
        void Require(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException($"1854 {mapId} {detail}");
        }
        Require(MapCatalog.SetActiveMap(mapId), "cannot select map");
        ProvinceOwnership.ResetCatalog();
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1854"), 42);
        new ModLoader().ApplyCampaignData(c);
        Require(ScenarioWorldCheck.AttachMap(c, out var error), "attach " + error);
        var map = c.ProvinceMap;
        var seen = new HashSet<int>();

        void Owner(int p, string tag, string location)
        {
            var n = c.NationByTag(tag) ?? throw new Exception("Missing " + tag);
            Require(p > 0 && !map.IsWater(p) && map.ProvinceToNation[p] == n.MapIndex &&
                c.ProvinceController[p] == n.MapIndex, $"{location} province {p} must belong to {tag}");
        }
        void Islands(string tag, string group, params (float Lon, float Lat)[] points)
        {
            foreach (var (lon, lat) in points)
            {
                var p = CityCatalog.ProvinceUnder(map, lat, lon);
                Owner(p, tag, $"{group} ({lon}, {lat})");
                Require(seen.Add(p), $"{group} duplicate island province {p}");
            }
        }

        // Interior raster samples are shared between the three maps. Province numbers differ.
        Islands("ESP", "Balearics",
            (2.969f, 39.594f), (4.094f, 39.969f), (1.406f, 38.969f), (1.406f, 38.719f),
            (1.531f, 38.656f), (2.969f, 39.156f));
        Islands("AUT", "Dalmatian islands",
            (14.781f, 44.344f), (14.594f, 44.344f), (15.031f, 44.031f), (15.406f, 43.781f),
            (15.656f, 43.656f), (16.281f, 43.406f), (16.094f, 43.031f), (16.906f, 42.969f),
            (16.844f, 42.781f), (17.406f, 42.781f));
        Islands("SAR", "Capraia and San Pietro",
            (9.844f, 43.031f), (8.281f, 39.156f));
        Islands("TUS", "Tuscan islands",
            (10.344f, 42.781f), (10.094f, 42.594f), (10.281f, 42.344f), (10.906f, 42.344f));
        Islands("TSI", "Ischia, Aeolian and western Sicilian islands",
            (13.906f, 40.719f), (15.219f, 38.781f), (14.969f, 38.469f), (12.031f, 37.969f),
            (11.969f, 36.781f));
        Islands("TUN", "Kerkennah",
            (11.219f, 34.781f), (11.031f, 34.656f));
        Islands("GBR", "Ionian protectorate",
            (19.781f, 39.656f), (20.031f, 39.406f), (20.156f, 39.219f), (20.906f, 38.594f),
            (20.594f, 38.281f), (20.781f, 37.781f), (22.969f, 36.281f), (23.344f, 35.844f));
        Islands("GRC", "Northern Sporades and Skyros",
            (23.906f, 39.219f), (23.406f, 39.156f), (23.656f, 39.156f), (24.531f, 38.844f),
            (24.094f, 39.344f));
        Islands("GRC", "Saronic and nearby islands",
            (23.469f, 37.719f), (23.469f, 37.344f), (23.094f, 37.281f), (23.469f, 36.906f));
        Islands("GRC", "Cyclades",
            (24.906f, 37.781f), (24.281f, 37.594f), (24.406f, 37.406f), (24.906f, 37.469f),
            (25.344f, 37.469f), (24.469f, 37.156f), (25.469f, 37.094f), (25.156f, 37.031f),
            (24.719f, 36.969f), (25.656f, 36.906f), (25.969f, 36.906f), (24.531f, 36.781f),
            (24.656f, 36.781f), (25.281f, 36.719f), (25.781f, 36.781f), (25.156f, 36.719f),
            (25.469f, 36.406f), (24.719f, 37.594f), (25.469f, 36.844f), (24.344f, 36.719f),
            (24.844f, 36.656f));
        Islands("OTT", "Thasos, Samothrace, Imbros, Lemnos and Agios Efstratios",
            (24.656f, 40.719f), (25.594f, 40.469f), (25.844f, 40.156f), (25.281f, 39.906f),
            (25.031f, 39.531f));
        Islands("OTT", "Lesbos, Psara, Chios, Samos and Ikaria",
            (26.281f, 39.156f), (25.531f, 38.594f), (26.031f, 38.406f), (26.781f, 37.719f),
            (26.156f, 37.594f));
        Islands("OTT", "Dodecanese",
            (26.531f, 37.344f), (26.969f, 36.969f), (27.094f, 36.844f), (26.344f, 36.531f),
            (27.156f, 36.594f), (27.844f, 36.594f), (27.344f, 36.469f), (27.969f, 36.219f),
            (27.531f, 36.219f), (27.156f, 35.594f), (26.906f, 35.406f), (26.844f, 37.156f));
        Islands("OTT", "Cyprus",
            (34.531f, 35.656f), (33.906f, 35.094f));
        Islands("OTT", "Gavdos",
            (24.094f, 34.844f));
        Require(seen.Count == 92, $"expected 92 distinct island provinces, found {seen.Count}");

        // Some authored city points round to a sea pixel. Use the same coastal correction as the map.
        void City(string id, string tag, bool fixedIsland)
        {
            var city = CityCatalog.Find(id) ?? throw new Exception("Missing city " + id);
            var p = CityCatalog.AnchorOnLand(map, city.Latitude, city.Longitude).ProvinceId;
            Owner(p, tag, id);
            Require(seen.Contains(p) == fixedIsland, $"{id} matched unexpected province {p}");
        }
        City("palma_esp", "ESP", true);
        City("hios_grc", "OTT", true);
        City("mitilini_grc", "OTT", true);
        City("rodos_grc", "OTT", true);
        City("chalkida_grc", "GRC", false);
        City("nicosia_cyp", "OTT", false);
        Owner(CityCatalog.ProvinceUnder(map, 38.52f, 24.05f), "GRC", "Euboea");
        Owner(CityCatalog.ProvinceUnder(map, 35.28f, 25.12f), "OTT", "Crete");
        Owner(CityCatalog.ProvinceUnder(map, 35.88f, 14.48f), "GBR", "Malta");
        Owner(CityCatalog.ProvinceUnder(map, 42.152f, 9.106f), "FRA", "Corsica");
        Owner(CityCatalog.ProvinceUnder(map, 40.101f, 9.029f), "SAR", "Sardinia");
        Owner(CityCatalog.ProvinceUnder(map, 37.594f, 14.146f), "TSI", "Sicily");
        Console.WriteLine($"PASS 1854 {mapId} Mediterranean islands={seen.Count}, city anchors and neighbouring islands");
    }
}
