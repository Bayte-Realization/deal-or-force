using System;
using System.IO;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class EyaletMapTests
{
    private static readonly string[] EarlierClients =
        { "CRK", "TRA", "MOL", "WAL", "EGY", "TUN", "DZA", "TRP", "HDJ", "RAG" };

    // Independent day-zero expectations, in each raster's native province IDs.
    // The first province in each new polity contains the authored capital city.
    private sealed record MapCase(string Id, int Count, int[] Basra, int[] Manid, int[] Bitlis,
        int[] Mazandaran, int[] WestCaspian, int Pskov, int VelikiyeLuki, int Vyazma, int Bryansk, int Smolensk);

    private static readonly MapCase[] Maps =
    {
        new(MapCatalog.StandardId, 34140,
            [23240, 23155, 23396, 23429], [22135, 22393], [20425],
            [21209, 21210],
            [20648, 20902, 20985, 21026, 21249, 21441, 21540,
             20185, 20249, 20383, 20476, 20647, 20883,
             20382, 20426, 20458, 20617, 20646, 20710, 20808, 20832, 20853, 20881, 20882, 21095,
             21074, 21096, 21097, 21440],
            11230, 12028, 12792, 13870, 13104),
        new(MapCatalog.CompactId, 10370,
            [6788], [6372], [5767],
            [6047], [5819, 5996, 6061, 5630, 5923, 5712, 5743, 5803, 5838, 5902, 5985, 5995, 6121],
            2916, 2916, 3198, 3486, 3226),
        new(MapCatalog.TacticalId, 18493,
            [12542, 12394, 12558], [11835], [10517],
            [11059, 11060], [10678, 11041, 11090, 11110, 11242, 10352, 10541, 10665,
             10483, 10540, 10647, 10664, 10788, 10789, 10869, 10969, 10979, 11126],
            5211, 5445, 5797, 6511, 5982)
    };

    [TestSuite("--eyalets-only", Order = 3217, IncludeInDefaultRun = false,
        Description = "Ottoman clients, Caspian ownership and the Russo-Polish frontier on all three maps")]
    public static void Run()
    {
        var previous = MapCatalog.ActiveMapId;
        try
        {
            foreach (var map in Maps)
            {
                Require(MapCatalog.SetActiveMap(map.Id), "Unavailable map " + map.Id);
                ProvinceOwnership.ResetCatalog();
                // Load the other two starts immediately after 1619, without a manual history reset.
                CheckStart(map, "1619");
                CheckStart(map, "1854");
                CheckStart(map, "2024");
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

    private static void CheckStart(MapCase m, string year)
    {
        var context = $"{year}/{m.Id}";
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
        new ModLoader().ApplyCampaignData(c);
        Require(c.HistoryFolder == year && c.ScenarioId == year, $"{context} wrong world {c.ScenarioId}/{c.HistoryFolder}");
        Require(ScenarioWorldCheck.AttachMap(c, out var reason), $"{context} cannot attach map: {reason}");
        var map = c.ProvinceMap;
        Require(MapCatalog.ActiveMapId == m.Id && map.ProvinceCount == m.Count,
            $"{context} got {MapCatalog.ActiveMapId}, {map.ProvinceCount} provinces");
        var rng = c.Random.State;
        Nation Country(string tag) => c.NationByTag(tag) ?? throw new InvalidDataException($"{context} missing {tag}");

        void Holds(string tag, int[] provinces)
        {
            int expected = tag == "UNORG" ? 0 : Country(tag).MapIndex;
            foreach (var p in provinces)
                Require(!map.IsWater(p) && map.ProvinceToNation[p] == expected && c.ProvinceController[p] == expected,
                    $"{context} province {p} expected {tag} ({expected}) owner and controller, got " +
                    $"{map.ProvinceToNation[p]}/{c.ProvinceController[p]}");
        }

        void Client(string tag)
        {
            var n = Country(tag);
            Require(n.AnswersTo(Country("OTT").Id) && n.SubjectType == "client",
                $"{context} {tag} expected OTT client, got overlord={n.OverlordId} type={n.SubjectType}");
        }

        void NewClient(string tag, int[] provinces, string city, string modern)
        {
            if (year != "1619")
            {
                Require(c.NationByTag(tag) == null, $"{context} inherited {tag} from 1619");
                Holds(year == "1854" ? "OTT" : modern, provinces);
                return;
            }

            Client(tag);
            var n = Country(tag);
            Holds(tag, provinces);
            var owned = Enumerable.Range(1, map.ProvinceCount)
                .Where(p => !map.IsWater(p) && map.ProvinceToNation[p] == n.MapIndex).ToArray();
            Require(owned.SequenceEqual(provinces.Order()), $"{context} {tag} wrong extent: {string.Join(",", owned)}");
            Require(n.Movement == null && c.HasOwnedLand(n) && CapitalCore.HasSeat(c, n) &&
                n.CapitalCityId == city && n.CapitalProvinceId == provinces[0],
                $"{context} {tag} expected seat {city}/{provinces[0]}, got {n.CapitalCityId}/{n.CapitalProvinceId}");
        }

        NewClient("BSR", m.Basra, "basra_irq", "IRQ");
        NewClient("MNN", m.Manid, "beirut_lbn", "LBN");
        NewClient("BTL", m.Bitlis, "bitlis_tur", "TUR");
        if (year == "1619")
        {
            foreach (var tag in EarlierClients) Client(tag);
        }
        Holds(year == "1854" ? "UNORG" : "IRN", m.Mazandaran);
        Holds("IRN", m.WestCaspian);
        // Compact represents Pskov and Velikiye Luki with the same province.
        Holds("RUS", [m.Pskov, m.VelikiyeLuki, m.Vyazma, m.Bryansk]);
        Holds(year == "1619" ? "PLC" : "RUS", [m.Smolensk]);
        Require(rng == c.Random.State, $"{context} read checks advanced RNG");
        Console.WriteLine($"PASS {context} provinces={map.ProvinceCount} clients={(year == "1619" ? "10+3" : "no 1619 additions")} " +
            $"Caspian={m.Mazandaran.Length + m.WestCaspian.Length} Smolensk={(year == "1619" ? "PLC" : "RUS")} owner, control and RNG");
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidDataException("Eyalet map: " + detail);
    }
}
