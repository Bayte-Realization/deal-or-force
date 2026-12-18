using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class Arabia1854Tests
{
    [TestSuite("--arabia-1854-only", Order = 3396, IncludeInDefaultRun = false,
        Description = "1854 Yemen, Asir, Hijaz and Aden after loading all three province maps")]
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
            if (!ok) throw new InvalidOperationException($"1854 Arabia {id} {detail}");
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
        void Connected(int home, params int[] targets)
        {
            var owner = map.ProvinceToNation[home];
            var seen = new HashSet<int> { home };
            var queue = new Queue<int>();
            queue.Enqueue(home);
            while (queue.TryDequeue(out var p))
                foreach (var next in map.LandNeighbors[p])
                    if (map.ProvinceToNation[next] == owner && seen.Add(next)) queue.Enqueue(next);
            Require(targets.All(seen.Contains), $"land route lost from province {home}");
        }

        var sanaa = Own("ZAY", "Sanaa", 44.2046f, 15.3567f);
        var taiz = Own("ZAY", "Taiz", 44.0375f, 13.6064f);
        Connected(sanaa, taiz, Own("ZAY", "Saada", 43.8498f, 16.9398f),
            Own("ZAY", "Dhamar", 44.3875f, 14.5575f), Own("ZAY", "Marib", 45.334f, 15.421f));
        Connected(Own("ASL", "Abha", 42.5001f, 18.2301f),
            Own("ASL", "Al Birk coast", 41.55f, 18.22f), Own("ASL", "Al Baha", 41.47f, 20.01f));
        Own("OTT", "Medina", 39.5781f, 24.5019f);
        Own("OTT", "Mecca", 39.8181f, 21.432f);
        Own("OTT", "Jeddah", 39.2173f, 21.5188f);
        Own("OTT", "Hodeida", 42.951f, 14.7999f);
        Own("OTT", "Jizan hinterland", 42.62f, 16.9f);
        Own("LAJ", "Lahej territory", 45.55f, 13.38f);
        Own("HDR", "Mukalla", 49.1259f, 14.5412f);
        Own("MHR", "Al Ghaydah", 52.1638f, 16.2394f);
        // On the compact raster Taiz, Lahij and Aden occupy one indivisible province.
        if (id != MapCatalog.CompactId || At(45.0095f, 12.7797f) != taiz)
            Own("EIC", "Aden", 45.0095f, 12.7797f);
        Console.WriteLine($"PASS 1854 Arabia {id}, Sanaa {sanaa}, Taiz {taiz}, Aden {At(45.0095f, 12.7797f)}");
    }
}
