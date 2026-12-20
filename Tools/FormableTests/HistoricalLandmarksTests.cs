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
                void Landmark(string name, float lon, float lat, string owner, string controller = "")
                {
                    var x = (int)((lon + 180f) / 360f * grid.Width);
                    var y = (int)((90f - lat) / 180f * grid.Height);
                    var id = grid.CellToProvince[y * grid.Width + x];
                    if (controller.Length == 0) controller = owner;
                    if (id <= 0 || grid.IsWater(id) || grid.ProvinceToNation[id] != world.NationByTag(owner)?.MapIndex ||
                        world.ProvinceController[id] != world.NationByTag(controller)?.MapIndex)
                        throw new InvalidOperationException($"{year} {map} {name} #{id} expected {owner}/{controller}");
                    ++count;
                }
                foreach (var r in rows.Where(row => row[0] == year))
                    Landmark(r[1], float.Parse(r[2], CultureInfo.InvariantCulture),
                        float.Parse(r[3], CultureInfo.InvariantCulture), r[4], r[5]);
                void Seat(string tag, string city)
                {
                    var country = world.NationByTag(tag);
                    if (country?.CapitalCityId != city || country.CapitalProvinceId <= 0 ||
                        grid.ProvinceToNation[country.CapitalProvinceId] != country.MapIndex)
                        throw new InvalidOperationException($"{year} {map} {tag} expected {city}, got {country?.CapitalCityId}");
                }
                if (year == "1619")
                {
                    Seat("CRK", "bakhchysarai_crk");
                    Seat("MUG", "agra_ind");
                    Seat("TRA", "alba_lulia_rou");
                    Seat("PAL", "heidelberg_deu");
                    Seat("SAX", "dresden_deu");
                    Seat("NUR", "nurnberg_deu");
                    CheckFuldaSeat(world, map);
                    Landmark("Nyiregyhaza", 21.72f, 47.95f, "HAB");
                    Landmark("Heidelberg", 8.69f, 49.40f, "PAL");
                    Landmark("Dresden", 13.74f, 51.05f, "SAX");
                    Landmark("Nuremberg", 11.08f, 49.45f, "NUR");
                    Landmark("Ceske Budejovice (South Bohemia)", 14.46f, 48.98f, "BOH");
                    Landmark("Western Plzen (Bohemia)", 12.74f, 49.74f, "BOH");
                    Landmark("Plzen", 13.38f, 49.75f, "BOH");
                    Landmark("Champagne (France, no HRE enclave)", 5.32f, 48.45f, "FRA");
                    Landmark("Friesland (Netherlands, no HRE enclave)", 6.08f, 53.14f, "NLD");
                    Landmark("Gdansk", 18.65f, 54.35f, "PLC");
                    Landmark("Malbork", 19.03f, 54.04f, "PLC");
                    Landmark("Elblag", 19.40f, 54.16f, "PLC");
                    Landmark("Frombork", 19.68f, 54.36f, "PLC");
                    Landmark("Konigsberg", 20.51f, 54.71f, "BRG");
                    Landmark("Corte (Corsica)", 9.15f, 42.30f, "GEN");
                    Landmark("San Ignacio Mini", -55.53f, -27.26f, "GUA");
                    // Compact combines these places with land across the frontier.
                    // Do not turn that loss of detail into a historical assertion.
                    if (map != MapCatalog.CompactId)
                    {
                        Landmark("Debrecen", 21.63f, 47.53f, "TRA");
                        Landmark("Arad", 21.32f, 46.18f, "OTT");
                        Landmark("Baia Mare", 23.58f, 47.66f, "HAB");
                        Landmark("Rovinj", 13.64f, 45.08f, "VNC");
                        Landmark("Olsztyn", 20.49f, 53.78f, "PLC");
                        Landmark("Lidzbark", 20.58f, 54.12f, "PLC");
                    }
                    if (map == MapCatalog.TacticalId)
                        Landmark("Klaipeda", 21.14f, 55.71f, "BRG");
                }
                if (year == "1854")
                {
                    Seat("RUS", "st_petersburg_rus");
                    Landmark("Benin City", 5.62f, 6.34f, "BNI");
                    Landmark("Basutoland", 27.84f, -30.00f, "BAS");
                }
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

    private static void CheckFuldaSeat(Campaign world, string map)
    {
        var abbey = world.NationByTag("FUL") ?? throw new InvalidOperationException($"{map}: missing FUL");
        var grid = world.ProvinceMap;
        var home = abbey.CapitalProvinceId;
        var seat = CapitalCore.EffectiveProvinceId(world, abbey);
        var name = CountryNames.Capital(abbey, world);
        var fulda = Loc.Get("capital.Fulda");
        if (home <= 0 || home != seat || grid.ProvinceToNation[home] != abbey.MapIndex ||
            world.ProvinceController[home] != abbey.MapIndex ||
            !world.ScenarioTerritories.TryGetValue("FUL", out var original) || !original.Contains(home))
            throw new InvalidOperationException($"{map}: FUL has no usable opening seat on its own land (#{home}, #{seat})");

        // On Compact FUL now sits in Hesse (Main-Fulda) rather than displaced in Plzeň.
        if (map == MapCatalog.CompactId)
        {
            if (string.IsNullOrWhiteSpace(name) ||
                CapitalCore.SeatCity(world, abbey) is { } city && name != city.DisplayName)
                throw new InvalidOperationException($"{map}: FUL mislabels its Hesse seat #{seat} as {name}");
        }
        else
        {
            // The nearest owned cell to the abbey is the same on both grids.
            // This is a government seat, not a city or a transfer of the actual town.
            var anchor = CityCatalog.AnchorNear(grid, 50.554f, 9.672f, 3, p => grid.ProvinceToNation[p] == abbey.MapIndex);
            if (anchor.ProvinceId != home || !string.IsNullOrEmpty(abbey.CapitalCityId) ||
                name != fulda || abbey.CapitalName != "Fulda" ||
                Math.Abs(abbey.CapitalLatitude - anchor.Latitude) > .0001f ||
                Math.Abs(abbey.CapitalLongitude - anchor.Longitude) > .0001f)
                throw new InvalidOperationException($"{map}: FUL expected Fulda, got {name} ({abbey.CapitalCityId}) in #{seat}");
        }
        var x = (int)((CapitalCore.EffectiveLongitude(world, abbey) + 180f) / 360f * grid.Width);
        var y = (int)((90f - CapitalCore.EffectiveLatitude(world, abbey)) / 180f * grid.Height);
        if (grid.CellToProvince[y * grid.Width + x] != seat)
            throw new InvalidOperationException($"{map}: FUL marker falls outside its own seat #{seat}");
        Console.WriteLine($"PASS 1619 {map} FUL seat #{seat} {name} ({abbey.CapitalCityId})");
    }
}
