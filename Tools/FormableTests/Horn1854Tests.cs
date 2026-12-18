using System;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class Horn1854Tests
{
    [TestSuite("--horn-1854-only", Order = 3562, IncludeInDefaultRun = false,
        Description = "1854 Egyptian Sudan, Darfur and Ethiopian highlands on all three campaign maps")]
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
        if (!MapCatalog.SetActiveMap(mapId)) throw new InvalidOperationException(mapId);
        ProvinceOwnership.ResetCatalog();
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1854"), 42);
        new ModLoader().ApplyCampaignData(c);
        if (ScenarioCatalog.LastWorldErrors.Count != 0)
            throw new InvalidOperationException(mapId + " " + string.Join("; ", ScenarioCatalog.LastWorldErrors.Take(4)));
        if (!ScenarioWorldCheck.AttachMap(c, out var error)) throw new InvalidOperationException(mapId + " " + error);
        var map = c.ProvinceMap;
        void Owns(int p, string tag, string place)
        {
            var owner = c.NationByTag(tag) ?? throw new InvalidOperationException("Missing " + tag);
            if (p <= 0 || p > map.ProvinceCount || map.IsWater(p) ||
                map.ProvinceToNation[p] != owner.MapIndex || c.ProvinceController[p] != owner.MapIndex)
                throw new InvalidOperationException($"1854 {mapId} {place} province {p} must belong to and be controlled by {tag}");
        }
        void At(float lon, float lat, string tag, string place)
        {
            var x = (int)((lon + 180f) / 360f * map.Width);
            var y = (int)((90f - lat) / 180f * map.Height);
            Owns(map.CellToProvince[y * map.Width + x], tag, place);
        }
        At(31.248f, 30.0519f, "EGY", "Cairo");
        At(30.48f, 19.18f, "EGY", "Dongola");
        At(33.98f, 18.02f, "EGY", "Berber");
        At(32.5322f, 15.59f, "EGY", "Khartoum");
        At(36.39f, 15.46f, "EGY", "Kassala");
        At(35.39f, 14.04f, "EGY", "Al Qadarif");
        At(33.61f, 13.55f, "EGY", "Sennar");
        At(30.21f, 13.18f, "EGY", "El Obeid");
        At(34.76f, 11.27f, "EGY", "Fazogli");
        At(37.332f, 19.108f, "OTT", "Suakin");
        At(25.35f, 13.63f, "DFR", "El Fasher");
        At(24.88f, 12.05f, "DFR", "Nyala");
        At(37.46f, 12.61f, "ETH", "Gondar");
        At(39.47f, 13.5f, "TIG", "Mekele");
        At(38.941f, 15.33f, "TIG", "Asmara highlands");
        At(37.73f, 10.33f, "GJM", "Gojjam");
        At(38.76f, 9.03f, "SHW", "Shewa");
        At(42.12f, 9.31f, "HAR", "Harar");
        At(20.83f, 13.83f, "WAD", "Abeche");
        if (mapId == MapCatalog.TacticalId)
        {
            Owns(15952, "EGY", "Al Qadarif border");
            // Only here does the Massawa coastal cell separate from Asmara.
            Owns(15712, "OTT", "Massawa coast");
        }
        Console.WriteLine($"PASS 1854 Nile and Horn {mapId}");
    }
}
