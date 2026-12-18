using System;
using System.Globalization;
using System.IO;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class HistoricalLandmarksTests
{
    [TestSuite("--historical-landmarks-only", Order = 3597, IncludeInDefaultRun = false,
        Description = "Resolve historical owner and controller in the live province graph and check opening seats")]
    public static void Run()
    {
        var old = MapCatalog.ActiveMapId;
        var rows = File.ReadLines(Path.Combine("Tools", "MapHistory", "landmarks.csv"))
            .Skip(1).Where(s => s.Length > 0).Select(s => s.Split(',')).ToArray();
        try
        {
            foreach (var map in new[] { MapCatalog.StandardId, MapCatalog.TacticalId, MapCatalog.CompactId })
            foreach (var year in new[] { "1619", "1854", "1986", "2024" })
            {
                if (!MapCatalog.SetActiveMap(map)) throw new InvalidOperationException(map);
                ProvinceOwnership.ResetCatalog();
                var world = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
                new ModLoader().ApplyCampaignData(world);
                if (!ScenarioWorldCheck.AttachMap(world, out var error)) throw new InvalidOperationException(error);
                var grid = world.ProvinceMap;
                int count = 0;
                foreach (var r in rows.Where(row => row[0] == year))
                {
                    var x = (int)((float.Parse(r[2], CultureInfo.InvariantCulture) + 180f) / 360f * grid.Width);
                    var y = (int)((90f - float.Parse(r[3], CultureInfo.InvariantCulture)) / 180f * grid.Height);
                    var id = grid.CellToProvince[y * grid.Width + x];
                    var controller = r[5].Length > 0 ? r[5] : r[4];
                    if (id <= 0 || grid.IsWater(id) || grid.ProvinceToNation[id] != world.NationByTag(r[4])?.MapIndex ||
                        world.ProvinceController[id] != world.NationByTag(controller)?.MapIndex)
                        throw new InvalidOperationException($"{year} {map} {r[1]} #{id} expected {r[4]}/{controller}");
                    ++count;
                }
                void Seat(string tag, string city)
                {
                    var country = world.NationByTag(tag);
                    if (country?.CapitalCityId != city || country.CapitalProvinceId <= 0 ||
                        grid.ProvinceToNation[country.CapitalProvinceId] != country.MapIndex)
                        throw new InvalidOperationException($"{year} {map} {tag} expected {city}, got {country?.CapitalCityId}");
                }
                if (year == "1619") { Seat("CRK", "bakhchysarai_crk"); Seat("MUG", "agra_ind"); }
                if (year == "1854") Seat("RUS", "st_petersburg_rus");
                if (year == "1986") Seat("SOV", "moscow_rus");
                if (year == "2024") { Seat("RUS", "moscow_rus"); Seat("UKR", "kyiv_ukr"); }
                Console.WriteLine($"PASS {year} {map} seats and {count} historical landmarks");
            }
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
}
