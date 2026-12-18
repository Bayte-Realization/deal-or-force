using System;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class Caucasus1619Tests
{
    [TestSuite("--caucasus-1619-only", Order = 3394, IncludeInDefaultRun = false,
        Description = "1619 North Caucasus ownership, seats, founding identities, neighbours and remaining frontier on all maps")]
    public static void Run()
    {
        var old = MapCatalog.ActiveMapId;
        try
        {
            foreach (var map in new[] { MapCatalog.StandardId, MapCatalog.CompactId, MapCatalog.TacticalId })
                Start(map);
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
        Check(MapCatalog.SetActiveMap(mapId), mapId + " selected");
        ProvinceOwnership.ResetCatalog();
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
        new ModLoader().ApplyCampaignData(c);
        Check(ScenarioCatalog.LastWorldErrors.Count == 0,
            mapId + " generation " + string.Join("; ", ScenarioCatalog.LastWorldErrors.Take(4)));
        Check(ScenarioWorldCheck.AttachMap(c, out var error), mapId + " attach " + error);
        var map = c.ProvinceMap;
        int At(float lon, float lat)
        {
            var col = (int)((lon + 180f) / 360f * map.Width);
            var row = (int)((90f - lat) / 180f * map.Height);
            return map.CellToProvince[row * map.Width + col];
        }
        void Country(string tag, float lon, float lat, string city, string name, string culture, string leader)
        {
            var n = c.NationByTag(tag) ?? throw new Exception("Missing " + tag);
            int p = At(lon, lat);
            Check(p > 0 && !map.IsWater(p) && map.ProvinceToNation[p] == n.MapIndex &&
                c.ProvinceController[p] == n.MapIndex, $"{mapId} {tag} owns and controls province {p}");
            Check(n.CapitalCityId == city && CapitalCore.OwnName(n) == name && n.CapitalProvinceId == p,
                $"{mapId} {tag} campaign seat {n.CapitalCityId}/{n.CapitalName} in {n.CapitalProvinceId}");
            Check(n.Population > 0 && n.Gdp > 0 && c.StatesOf(n).Any(s => !s.Unclaimed && s.Population > 0),
                $"{mapId} {tag} has a populated home");
            Check(DemographyCatalog.IsPrimary(tag, culture) && n.HeadOfStateName == leader,
                $"{mapId} {tag} {culture} and {n.HeadOfStateName}");
        }
        Country("KZY", 41.98f, 45.05f, "stavropol_rus", "Kazy Ulus encampment", "nogai", "Mirzas of the Kazy Ulus");
        Country("KBT", 44.6544f, 43.7543f, "mozdok_rus", "Middle Terek", "kabardian", "Mudar Alkasov");
        Country("MCH", 45.6987f, 43.3187f, "grozny_rus", "Michik valley", "chechen", "Elders of the Michik valley");
        Check(map.ProvinceToNation[At(43.6179f, 43.4981f)] == c.NationByTag("CIR").MapIndex &&
              map.ProvinceToNation[At(46.655f, 43.163f)] == c.NationByTag("SHM").MapIndex,
              mapId + " existing Circassian and Tarki centres retained");
        var frontier = At(40.8f, 45.8f);
        Check(frontier > 0 && !map.IsWater(frontier) && map.ProvinceToNation[frontier] == 0 &&
              ColonisationCore.IsUnclaimed(c.StateByMapIndex(map.ProvinceToState[frontier])),
              mapId + " an unrelated Kuban frontier remains unclaimed");
        bool Relation(string a, string b, string reason) =>
            CampaignDiplomacy.Peek(c, c.NationByTag(a).Id, c.NationByTag(b).Id)?.Reasons
                .Any(r => r.Id == reason) == true;
        Check(Relation("KBT", "CIR", "historic_friendship") && Relation("KBT", "NOG", "historic_rivalry") &&
              Relation("MCH", "RUS", "historic_rivalry"), mapId + " historical relations");
        Console.WriteLine($"CAUCASUS_COUNTS map={mapId} people={c.States.Sum(s => (long)s.Population)} " +
            $"unclaimed={c.States.Where(s => s.Unclaimed).Sum(s => (long)s.Population)} " +
            string.Join(" ", new[] { "KZY", "KBT", "MCH", "CIR", "NOG", "SHM" }
                .Select(tag => $"{tag}={c.NationByTag(tag).Population}")));
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("1619 Caucasus: " + detail);
        Console.WriteLine("PASS 1619 Caucasus: " + detail);
    }
}
