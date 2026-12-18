using System;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class Korea1854Tests
{
    [TestSuite("--korea-1854-only", Order = 3407, IncludeInDefaultRun = false,
        Description = "Joseon and Qing on the Yalu and lower Tumen before the 1858 and 1860 treaties")]
    public static void Run()
    {
        var old = MapCatalog.ActiveMapId;
        try
        {
            CheckMap(MapCatalog.StandardId, 39);
            CheckMap(MapCatalog.TacticalId, 24);
            CheckMap(MapCatalog.CompactId, 12);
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

    private static void CheckMap(string mapId, int coastalProvinces)
    {
        void Require(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException($"1854 {mapId} {detail}");
        }

        Require(MapCatalog.SetActiveMap(mapId), "cannot select map");
        ProvinceOwnership.ResetCatalog();
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1854"), 42);
        new ModLoader().ApplyCampaignData(c);
        Require(ScenarioCatalog.LastWorldErrors.Count == 0,
            "generation " + string.Join(", ", ScenarioCatalog.LastWorldErrors.Take(4)));
        Require(ScenarioWorldCheck.AttachMap(c, out var error), "attach " + error);
        var map = c.ProvinceMap;
        int At(string label, float lon, float lat, string tag)
        {
            var p = CityCatalog.ProvinceUnder(map, lat, lon);
            var n = c.NationByTag(tag) ?? throw new Exception("Missing " + tag);
            Require(p > 0 && !map.IsWater(p) && map.ProvinceToNation[p] == n.MapIndex &&
                c.ProvinceController[p] == n.MapIndex, $"{label} province {p} must belong to {tag}");
            return p;
        }

        // Samsu was a Joseon district. The six garrisons guarded the southern bank of the Tumen.
        // https://encykorea.aks.ac.kr/Article/E0026686
        // https://encykorea.aks.ac.kr/Article/E0042168
        var samsu = At("Samsu", 127.70f, 41.32f, "KOR");
        var rason = At("Rason", 130.4027f, 42.3377f, "KOR");
        At("Kapsan", 128.293f, 41.092f, "KOR");
        At("Pyongyang", 125.7527f, 39.0214f, "KOR");
        At("Hunchun", 130.35f, 42.86f, "QIN");
        At("Yanji", 129.51f, 42.90f, "QIN");

        // The coastal belt between the Ussuri and the sea. Coordinates identify places
        // on today's raster without assuming the later Russian towns existed in 1854.
        // https://www.prlib.ru/history/619270
        var estuary = At("north of the lower Tumen", 130.93f, 42.73f, "QIN");
        var coast = At("Golden Horn Bay", 131.91f, 43.13f, "QIN");
        At("Ussuri valley", 131.95f, 43.8f, "QIN");
        At("Sikhote-Alin", 136.60f, 45.05f, "QIN");
        var qing = c.NationByTag("QIN")!;
        var region = map.ProvinceToState[coast];
        var provinces = Enumerable.Range(1, map.ProvinceCount)
            .Where(p => map.ProvinceToState[p] == region).ToArray();
        Require(provinces.Length == coastalProvinces && provinces.Contains(estuary) &&
            provinces.All(p => map.ProvinceToNation[p] == qing.MapIndex && c.ProvinceController[p] == qing.MapIndex),
            $"coastal region {region} has {provinces.Length} provinces, expected {coastalProvinces} under Qing");

        foreach (var tag in new[] { "KOR", "QIN", "RUS", "JPN" })
        {
            var n = c.NationByTag(tag) ?? throw new Exception("Missing " + tag);
            int p = n.CapitalProvinceId;
            Require(p > 0 && map.ProvinceToNation[p] == n.MapIndex && c.ProvinceController[p] == n.MapIndex &&
                CapitalCore.SeatCity(c, n)?.Id == n.CapitalCityId && !string.IsNullOrEmpty(n.CapitalCityId),
                $"capital lost for {tag} in province {p}");
        }
        Console.WriteLine($"PASS 1854 {mapId} Samsu={samsu} Rason={rason} estuary={estuary} coast={coast} Qing={provinces.Length}");
    }
}
