using System;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class Italy1854Tests
{
    [TestSuite("--italy-1854-only", Order = 3474, IncludeInDefaultRun = false,
        Description = "1854 mainland Italy, papal legations, Abruzzi, Sardinia and surviving ducal seats on all maps")]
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
        Require(MapCatalog.SetActiveMap(mapId), mapId + " selected");
        ProvinceOwnership.ResetCatalog();
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1854"), 42);
        new ModLoader().ApplyCampaignData(c);
        Require(ScenarioWorldCheck.AttachMap(c, out var error), mapId + " attach " + error);
        var map = c.ProvinceMap;
        var compact = mapId == MapCatalog.CompactId;

        Nation NationOf(string tag) => c.NationByTag(tag) ?? throw new Exception("Missing " + tag);
        void Province(int p, string tag, string location)
        {
            var n = NationOf(tag);
            Require(p > 0 && p <= map.ProvinceCount && !map.IsWater(p) &&
                map.ProvinceToNation[p] == n.MapIndex && c.ProvinceController[p] == n.MapIndex,
                $"{mapId} {location} #{p} expected owner and controller {tag}");
        }
        void At(float lon, float lat, string tag, string name) =>
            Province(CityCatalog.ProvinceUnder(map, lat, lon), tag, name);
        int City(string key, string tag)
        {
            var city = CityCatalog.Find(key) ?? throw new Exception("Missing " + key);
            // Venice and Genoa lie on water pixels. Use the same coastal correction as the city catalogue.
            int p = CityCatalog.AnchorOnLand(map, city.Latitude, city.Longitude).ProvinceId;
            Province(p, tag, key);
            return p;
        }

        City("bologna_ita", "PAP");
        City("ferrara_ita", "PAP");
        City("ravenna_ita", "PAP");
        City("rome_ita", "PAP");
        City("perugia_ita", "PAP");
        City("ancona_ita", "PAP");
        City("civitavecchia_ita", "PAP");
        At(12.10f, 42.42f, "PAP", "Viterbo");
        At(12.57f, 44.06f, "PAP", "Rimini");
        int enclave = City("san_marino_smr", "SMR");
        Require(map.LandNeighbors[enclave].Length > 0, mapId + " San Marino borders land");
        foreach (var neighbor in map.LandNeighbors[enclave])
            Province(neighbor, "PAP", "land around San Marino");

        City("l_aquila_ita", "TSI");
        City("pescara_ita", "TSI");
        City("naples_ita", "TSI");
        At(13.70f, 42.664f, "TSI", "Teramo");
        At(14.17f, 42.35f, "TSI", "Chieti");
        City("florence_ita", "TUS");
        City("pisa_ita", "TUS");
        City("livorno_ita", "TUS");
        City("siena_ita", "TUS");
        At(10.50f, 43.84f, "TUS", "Lucca");
        At(11.12f, 42.76f, "TUS", "Grosseto");

        City("milan_ita", "AUT");
        City("como_ita", "AUT");
        City("verona_ita", "AUT");
        At(10.79f, 45.16f, "AUT", "Mantua");
        City("venice_ita", "AUT");
        City("turin_ita", "SAR");
        City("asti_ita", "SAR");
        City("aosta_ita", "SAR");
        City("olbia_ita", "SAR");
        At(5.92f, 45.56f, "SAR", "Chambery");
        At(7.546f, 44.39f, "SAR", "Cuneo");
        City("monaco_mco", "MCO");
        if (!compact)
        {
            City("genoa_ita", "SAR");
            City("nice_fra", "SAR");
            At(9.384f, 44.769f, "SAR", "Bobbio");
            At(10.06f, 44.867f, "PRM", "Borgo San Donnino");
        }
        if (mapId == MapCatalog.StandardId)
        {
            Province(18022, "PAP", "reported Bologna area");
            City("parma_ita", "PRM");
            At(10.14f, 44.04f, "MOD", "Massa");
            At(10.826f, 44.334f, "MOD", "Pavullo");
        }
        if (mapId == MapCatalog.TacticalId)
        {
            City("novara_ita", "SAR");
            At(10.63f, 44.70f, "MOD", "Reggio");
        }

        // Even when a cell spans two historic cities, both duchies must retain a real seat.
        foreach (var tag in new[] { "SAR", "PRM", "MOD", "PAP", "SMR", "TUS", "TSI" })
        {
            var n = NationOf(tag);
            Province(n.CapitalProvinceId, tag, "seat " + n.CapitalCityId);
            Require(n.Population > 0, mapId + " inhabited " + tag);
        }
        Console.WriteLine($"PASS 1854 Italy {mapId}, Parma={NationOf("PRM").CapitalCityId}, Modena={NationOf("MOD").CapitalCityId}");
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("1854 Italy: " + detail);
    }
}
