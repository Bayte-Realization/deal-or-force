using System;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class Coast1854Tests
{
    [TestSuite("--coast-1854-only", Order = 3469, IncludeInDefaultRun = false,
        Description = "1854 Nagasaki, Japanese islands, Qing coast, Taiwan and neighbouring owners on all maps")]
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
        int At(float lon, float lat)
        {
            var col = (int)((lon + 180f) / 360f * map.Width);
            var row = (int)((90f - lat) / 180f * map.Height);
            return map.CellToProvince[row * map.Width + col];
        }
        void Owner(float lon, float lat, string tag, string location)
        {
            int p = At(lon, lat);
            var n = c.NationByTag(tag) ?? throw new Exception("Missing " + tag);
            Require(p > 0 && !map.IsWater(p) && map.ProvinceToNation[p] == n.MapIndex &&
                c.ProvinceController[p] == n.MapIndex, $"{mapId} {location} #{p} expected owner and controller {tag}");
        }
        void Frontier(float lon, float lat, string location)
        {
            int p = At(lon, lat);
            Require(p > 0 && !map.IsWater(p) && map.ProvinceToNation[p] == 0 &&
                ColonisationCore.IsUnclaimed(c.StateByMapIndex(map.ProvinceToState[p])),
                $"{mapId} {location} #{p} outside direct administration");
        }

        // The obsolete Dutch override in standard was on top of a correct numeric row.
        // On tactical, the incorrect numeric row is on a different part of the coast.
        Owner(129.84f, 32.78f, "JPN", "Nagasaki harbour");
        Owner(129.70f, 32.95f, "JPN", "Nishisonogi");
        Owner(129.715f, 33.18f, "JPN", "Sasebo");
        if (mapId == MapCatalog.StandardId)
            Require(At(129.84f, 32.78f) == 22379, "standard Nagasaki province");
        if (mapId == MapCatalog.TacticalId)
            Require(At(129.70f, 32.95f) == 11908, "tactical Nagasaki coast");
        Owner(132.765f, 33.84f, "JPN", "Matsuyama");
        Owner(129.31f, 34.40f, "JPN", "Tsushima");
        Owner(129.72f, 33.78f, "JPN", "Iki");
        Owner(128.76f, 32.70f, "JPN", "Goto");
        Owner(130.52f, 30.34f, "JPN", "Yakushima");
        Owner(130.97f, 30.57f, "JPN", "Tanegashima");
        Owner(133.31f, 36.22f, "JPN", "Oki Dogo");
        Owner(133.07f, 36.07f, "JPN", "Oki Dozen");
        Owner(138.40f, 38.04f, "JPN", "Sado");
        Owner(140.67f, 40.79f, "JPN", "Aomori on Honshu");

        Owner(118.36f, 34.37f, "QIN", "Xinyi");
        Owner(119.09f, 34.62f, "QIN", "Haizhou coast");
        Owner(120.87f, 32.01f, "QIN", "Nantong");
        Owner(121.40f, 31.75f, "QIN", "Chongming");
        Owner(121.55f, 29.88f, "QIN", "Ningbo");
        Owner(121.74f, 29.51f, "QIN", "Xiangshan coast");
        Owner(122.156f, 30.05f, "QIN", "Zhoushan");
        Owner(118.32f, 24.45f, "QIN", "Kinmen");
        Owner(119.568f, 23.57f, "QIN", "Penghu");
        Owner(121.44f, 25.17f, "QIN", "Tamsui");
        Owner(121.75f, 24.75f, "QIN", "Kavalan");
        Owner(120.54f, 24.07f, "QIN", "Changhua");
        Owner(120.45f, 23.48f, "QIN", "Chiayi");
        Owner(120.21f, 22.99f, "QIN", "Taiwan-fu");
        Owner(120.36f, 22.62f, "QIN", "Fengshan");
        if (mapId == MapCatalog.StandardId)
            Frontier(120.886f, 23.109f, "southern central range");
        Frontier(121.53f, 22.03f, "Orchid Island");

        Owner(118.80f, 32.06f, "TPG", "Taiping Nanjing");
        Owner(114.17f, 22.285f, "GBR", "Hong Kong");
        Owner(113.545f, 22.196f, "PRT", "Macao");
        Owner(127.69f, 26.23f, "RYU", "Naha");
        Console.WriteLine("PASS 1854 Nagasaki, Japanese islands, Qing coast, Taiwan and controls " + mapId);
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("1854 coast: " + detail);
    }
}
