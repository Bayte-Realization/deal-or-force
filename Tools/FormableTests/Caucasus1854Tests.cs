using System;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class Caucasus1854Tests
{
    [TestSuite("--caucasus-1854-only", Order = 3466, IncludeInDefaultRun = false,
        Description = "1854 Transcaucasus and Caspian opening owners, controllers and border controls on all maps")]
    public static void Run()
    {
        var previous = MapCatalog.ActiveMapId;
        try
        {
            foreach (var id in new[] { MapCatalog.StandardId, MapCatalog.TacticalId, MapCatalog.CompactId })
            {
                Require(MapCatalog.SetActiveMap(id), id + " selected");
                ProvinceOwnership.ResetCatalog();
                var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1854"), 42);
                new ModLoader().ApplyCampaignData(c);
                Require(ScenarioWorldCheck.AttachMap(c, out var error), id + " map " + error);
                var map = c.ProvinceMap;

                void Province(int p, string tag, string location)
                {
                    var nation = c.NationByTag(tag) ?? throw new Exception("Missing " + tag);
                    Require(p > 0 && !map.IsWater(p) && map.ProvinceToNation[p] == nation.MapIndex &&
                        c.ProvinceController[p] == nation.MapIndex, $"{id} {location} #{p} expected owner and controller {tag}");
                }

                void At(float lon, float lat, string tag, string location)
                {
                    int x = (int)((lon + 180f) / 360f * map.Width);
                    int y = (int)((90f - lat) / 180f * map.Height);
                    Province(map.CellToProvince[y * map.Width + x], tag, location);
                }

                At(48.98f, 39.59f, "RUS", "Salyan on the Kura");
                At(48.005f, 39.863f, "RUS", "inland Mugan plain");
                if (id == MapCatalog.TacticalId) Province(10251, "RUS", "reported Salyan region");
                At(49.8603f, 40.3972f, "RUS", "Baku");
                At(44.7888f, 41.727f, "RUS", "Tiflis");
                At(44.5116f, 40.1831f, "RUS", "Erivan");
                At(48.2774f, 42.0578f, "RUS", "Derbent");
                At(45.40f, 39.21f, "RUS", "Nakhchivan");
                At(48.8511f, 38.754f, "RUS", "Lankaran");
                At(46.36f, 40.68f, "RUS", "Elisavetpol");
                At(46.748f, 39.758f, "RUS", "Shusha");
                At(42.98f, 41.64f, "RUS", "Akhaltsikhe");
                At(43.96f, 42.23f, "RUS", "Tskhinvali");
                At(43.10f, 40.60f, "OTT", "Kars");
                At(46.65f, 42.45f, "IMA", "mountain Dagestan");
                At(46.28f, 38.08f, "IRN", "Tabriz");
                At(48.29f, 38.25f, "IRN", "Ardabil");
                At(44.965f, 38.55f, "IRN", "Khoy");
                Console.WriteLine("PASS 1854 Transcaucasus " + id + " opening owners and controllers");
            }
        }
        finally
        {
            MapCatalog.SetActiveMap(previous);
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
        }
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("1854 Caucasus: " + detail);
    }
}
