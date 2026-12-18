using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class FrontierPorts1854Tests
{
    [TestSuite("--frontier-ports-only", Order = 3511, IncludeInDefaultRun = false,
        Description = "1854 Gulf, Caspian coast, Galicia and Anadyr after loading all three province maps")]
    public static void Run()
    {
        var saved = MapCatalog.ActiveMapId;
        try
        {
            foreach (var id in new[] { MapCatalog.StandardId, MapCatalog.TacticalId, MapCatalog.CompactId })
                Verify(id);
        }
        finally
        {
            MapCatalog.SetActiveMap(saved);
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
        }
    }

    private static void Verify(string id)
    {
        void Require(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException($"1854 ports {id} {detail}");
        }
        Require(MapCatalog.SetActiveMap(id), "map unavailable");
        ProvinceOwnership.ResetCatalog();
        var world = ScenarioLibrary.Create(ScenarioLibrary.Find("1854"), 42);
        new ModLoader().ApplyCampaignData(world);
        Require(ScenarioWorldCheck.AttachMap(world, out var error), "attach " + error);
        var map = world.ProvinceMap;
        int At(float lon, float lat) => map.CellToProvince[
            (int)((90f - lat) / 180f * map.Height) * map.Width + (int)((lon + 180f) / 360f * map.Width)];
        int Own(string tag, string place, float lon, float lat)
        {
            var nation = world.NationByTag(tag) ?? throw new InvalidOperationException("Missing " + tag);
            var p = At(lon, lat);
            Require(p > 0 && !map.IsWater(p) && map.ProvinceToNation[p] == nation.MapIndex &&
                world.ProvinceController[p] == nation.MapIndex, $"{tag} must hold {place} at province {p}");
            return p;
        }

        var dubai = Own("TRM", "Dubai", 55.27f, 25.2f);
        Own("TRM", "Abu Dhabi", 54.37f, 24.47f);
        Own("TRM", "Sharjah", 55.39f, 25.35f);
        Own("BHR", "Manama", 50.59f, 26.23f);
        Own("SAU", "Hofuf", 49.57f, 25.38f);
        Own("OMN", "Ibri", 56.5f, 23.22f);
        Own("IRN", "south Caspian coast", 50.83f, 36.61f);
        Own("RUS", "Anadyr estuary", 177.475f, 64.737f);
        Own("AUT", "Krakow", 19.94f, 50.06f);
        Own("AUT", "Lviv", 24.03f, 49.84f);
        Own("PRU", "Katowice", 19.02f, 50.26f);
        var trm = world.NationByTag("TRM");
        Require(trm.CapitalProvinceId == dubai, $"seat {trm.CapitalCityId}/{trm.CapitalProvinceId} instead of Dubai {dubai}");
        if (id == MapCatalog.TacticalId)
        {
            Require(map.ProvinceToNation[14196] == world.NationByTag("SAU").MapIndex, "14196 desert");
            Require(map.ProvinceToNation[14253] == world.NationByTag("SAU").MapIndex, "14253 desert");
        }
        Console.WriteLine($"PASS 1854 Gulf, Caspian, Galicia and Chukotka {id}");
    }
}
