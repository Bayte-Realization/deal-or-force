// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class SupplyPassageTests
{
    // Three seas, an island in the middle and two launch ports on one road.
    // 1 is closer to the island than 2. Interior province 5 has no waterfront.
    private static void PassageData()
    {
        // Keep the installed Earth canals from adding seas to this synthetic raster.
        using var terrain = JsonDocument.Parse(JsonSerializer.Serialize(SeaPassageCatalog.All
            .ToDictionary(gate => gate.Id, _ => new { open = false })));
        SeaPassageCatalog.Merge(terrain.RootElement);
        using var gates = JsonDocument.Parse("""
        {
          "s14_east": { "closes_to_enemies":true, "points":[[-17.5,-5],[-17.5,28]], "holder":[-7.5,12.5] },
          "s14_west": { "closes_to_enemies":true, "points":[[-17.5,-65],[-17.5,-40]], "holder":[-7.5,-55] }
        }
        """);
        SeaPassageCatalog.Merge(gates.RootElement);
    }

    private static Campaign World(bool landing)
    {
        const int width = 720, height = 360;
        var states = new ushort[width * height];
        var owners = new ushort[states.Length];
        var pixels = new byte[states.Length * 3];
        var colours = new Dictionary<int, int>();
        var c = new Campaign(370) { ScenarioId = "s14", MapId = MapCatalog.ActiveMapId };
        c.Defines.ForwardDepotHeldShare = 2;  // A landing has no local depot.
        c.Defines.SeaSupplyHops = 4;
        for (int i = 0; i < 4; i++)
            c.Nations.Add(new Nation
            {
                Id = i, Tag = $"X{i}", Name = $"State {i}", MapIndex = 100 + i,
                Population = 1_000_000, Gdp = 100, Treasury = 20, MilitarySpending = .06f,
                StockpilesSeeded = true, CapitalProvinceId = i == 0 ? 3 : i + 5,
                CapitalStateMapIndex = i == 0 ? 1003 : 1005 + i
            });

        void Paint(int left, int top, int right, int bottom, int p, int owner)
        {
            int region = p == 5 ? 4 : p;
            for (int y = top; y < bottom; y++)
            for (int x = left; x < right; x++)
            {
                int cell = y * width + x;
                states[cell] = (ushort)(p == 0 ? 0 : 1000 + region);
                owners[cell] = (ushort)(p == 0 ? 0 : owner);
                pixels[cell * 3 + 2] = (byte)p;
            }
            if (p == 0) return;
            colours[p] = p;
            if (p != 5)
                c.States.Add(new ScenarioState
                {
                    Id = $"port{p}", Name = $"Region {p}", MapIndex = 1000 + region,
                    NationId = $"X{owner - 100}", NationMapIndex = owner, Population = 100000
                });
        }

        Paint(0, 0, width, height, 8, 103);
        Paint(140, 181, 240, 260, 0, 0);
        Paint(266, 181, 370, 260, 0, 0);
        Paint(400, 181, 500, 260, 0, 0);
        Paint(208, 150, 220, 181, 1, 100);
        Paint(440, 150, 452, 181, 2, 100);
        Paint(208, 140, 452, 150, 3, 100);
        Paint(281, 204, 296, 219, 4, landing ? 103 : 100);
        Paint(285, 208, 292, 215, 5, landing ? 103 : 100);
        Paint(245, 190, 256, 201, 6, 101);
        Paint(380, 190, 391, 201, 7, 102);

        var map = ProvinceTopology.FromColorRaster(states, owners, width, height,
            new RgbDataMap(width, height, pixels), colours);
        c.AttachProvinceTopology(map);
        c.Armies.Clear();
        c.Fleets.Clear();
        if (landing)
        {
            c.SetProvinceController(4, 100);
            c.SetProvinceController(5, 100);
        }
        var capital = map.CenterOf(3);
        c.Nations[0].CapitalLatitude = capital.Latitude;
        c.Nations[0].CapitalLongitude = capital.Longitude;
        foreach (int p in new[] { 3, 4, 5 })
            c.Armies.Add(new Army
            {
                Id = p, NationId = 0, ProvinceId = p, StateMapIndex = map.ProvinceToState[p],
                TemplateId = "line_infantry", Divisions = 1, Personnel = 10000, MaxPersonnel = 10000,
                Strength = 1, SupplyLevel = 1, Organisation = .8f
            });
        c.Nations[0].Stockpiles["Ammunition"] = 35;
        Require(Waterfront.OfProvince(map, 4) == WaterAccess.Sea &&
                Waterfront.OfProvince(map, 5) == WaterAccess.None, "island coastline");
        return c;
    }

    private static void War(Campaign c, int other, bool live, bool reverse = false)
    {
        var war = c.Wars.FirstOrDefault(w => w.Id == other);
        if (war is null)
        {
            war = new StrategicWar { Id = other, AttackerId = reverse ? other : 0, DefenderId = reverse ? 0 : other };
            c.Wars.Add(war);
        }
        war.Ended = !live;
        CampaignDiplomacy.Get(c, 0, other).Stance = live ? DiplomaticStance.AtWar : DiplomaticStance.Neutral;
        c.MarkWarsChanged();
    }

    private static bool Plan(Campaign c, int start, int end)
    {
        var map = c.ProvinceMap;
        if (!SeaLanes.TryHarbourPoint(map, start, out float latA, out float lonA) ||
            !SeaLanes.TryHarbourPoint(map, end, out float latB, out float lonB))
            throw new InvalidOperationException("Missing test port");
        return SeaLanes.Plan(c, 0, latA, lonA, latB, lonB, new List<float>(), out _);
    }

    [TestSuite("--supply-passages-only", IncludeInDefaultRun = false,
        Description = "Sea supply under political closures, alternate ports, restoration and land routes")]
    internal static void Run()
    {
        bool graph = NativeKernelsLoader.EnableLogisticsTrace;
        bool coasts = NativeKernelsLoader.EnableLogisticsCoasts;
        bool sea = NativeKernelsLoader.EnableSeaGraph;
        bool harbours = NativeKernelsLoader.EnableHarbours;
        string language = Loc.Language;
        try
        {
            Loc.Language = "english";
            ulong? reference = null;
            foreach (bool native in new[] { false, true })
            {
                NativeKernelsLoader.EnableLogisticsTrace = NativeKernelsLoader.EnableLogisticsCoasts = native;
                NativeKernelsLoader.EnableSeaGraph = NativeKernelsLoader.EnableHarbours = native;
                SeaPassageCatalog.ResetCatalog();
                PassageData();
                Campaign home = World(false);
                var landing = World(true);
                foreach (var c in new[] { home, landing })
                {
                    bool occupied = c == landing;
                    Check(c, 0, true, true, occupied);
                    War(c, 1, true);
                    Check(c, 3, false, true, occupied);
                    War(c, 2, true, true);
                    Check(c, 6, false, false, occupied);
                    c.SetProvinceController(6, 103);
                    Check(c, 9, true, false, occupied);
                    c.SetProvinceController(6, 101);
                    War(c, 2, false);
                    Check(c, 12, false, true, occupied);
                }
                OpenRoad(home);
                var hash = CampaignFingerprint.Of(landing);
                Require(reference is null || reference == hash, "managed and native supply diverged");
                reference = hash;
                RoundTrip(landing);

                using var rule = JsonDocument.Parse("""{"s14_east":{"closes_to_belligerents":true}}""");
                SeaPassageCatalog.Merge(rule.RootElement);
                Check(landing, 15, false, false, true);
                landing.Wars[0].AttackerAllies.Add(2);
                landing.MarkWarsChanged();
                Check(landing, 18, false, true, true);

                // Moving these same gates beyond bit 62 must not turn a closed passage into a route.
                using var extras = JsonDocument.Parse(JsonSerializer.Serialize(Enumerable.Range(0, 64)
                    .ToDictionary(i => $"aaa_{i}", _ => new { points = new[] { new[] { -49, -140 }, new[] { -49, -139 } } })));
                SeaPassageCatalog.Merge(extras.RootElement);
                Check(landing, 21, false, true, true);
                using var closed = JsonDocument.Parse("""{"s14_east":{"open":false}}""");
                SeaPassageCatalog.Merge(closed.RootElement);
                Check(landing, 24, false, false, true);
            }
            Console.WriteLine("PASS supply passages, open ports, land, diplomacy, mods and reload");
        }
        finally
        {
            NativeKernelsLoader.EnableLogisticsTrace = graph;
            NativeKernelsLoader.EnableLogisticsCoasts = coasts;
            NativeKernelsLoader.EnableSeaGraph = sea;
            NativeKernelsLoader.EnableHarbours = harbours;
            SeaPassageCatalog.ResetCatalog();
            Loc.Language = language;
        }
    }

    private static void Check(Campaign c, int day, bool west, bool east, bool landing)
    {
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);
        Require(Plan(c, 1, 4) == west && Plan(c, 4, 1) == west &&
                Plan(c, 2, 4) == east && Plan(c, 4, 2) == east, $"ship routes on day {day}");
        var rng = c.Random.State;
        float stores = c.Nations[0].Stockpiles["Ammunition"];
        LogisticsSystem.Tick(c);
        Require(rng == c.Random.State && stores == c.Nations[0].Stockpiles["Ammunition"], "stock or RNG changed");
        var road = c.Armies.Single(a => a.Id == 3);
        Require(!road.CutOff && road.SupplySourceStateMapIndex == 1003 && road.SupplyDistance == 0,
            "a sea rule disturbed the mainland");
        var coast = c.Armies.Single(a => a.Id == 4);
        bool open = west || east;
        Require(coast.CutOff != open, $"coast on day {day}");
        var interior = c.Armies.Single(a => a.Id == 5);
        Require(interior.CutOff == (landing || !open), $"inland on day {day}");
        Require(LogisticsSystem.DescribeSupply(c, interior).Contains("A closed passage blocks sea supply.") ==
            (!landing && !open), "no sea explanation for a unit without any depot even on an open sea");
        if (landing && open)
            Require(coast.SupplySourceStateMapIndex == (west ? 1001 : 1002) &&
                coast.SupplyDistance == c.Defines.SeaSupplyHops, $"wrong landing port on day {day}");
        if (open) Require(coast.DaysCutOff == 0, "relief did not reset the cutoff");
        var fp = CampaignFingerprint.Of(c);
        var tip = LogisticsSystem.DescribeSupply(c, coast);
        Require(tip.Contains("A closed passage blocks sea supply.") == !open, $"passage explanation on day {day}");
        if (!open)
        {
            Loc.Language = "russian";
            Require(LogisticsSystem.DescribeSupply(c, coast).Contains("Пролив или канал закрыт"), "Russian sea route");
            Loc.Language = "english";
        }
        Require(CampaignFingerprint.Of(c) == fp, "supply explanation changed the world");
    }

    private static void OpenRoad(Campaign c)
    {
        War(c, 2, true, true);
        c.ProvinceMap.AttachCrossings(new[] { new ResolvedCrossing { Id = "road", From = 3, To = 5 } });
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, 15 * 24L);
        Require(!Plan(c, 1, 4) && !Plan(c, 2, 4), "road test needs two closed passages");
        LogisticsSystem.Tick(c);
        Require(c.Armies.All(a => !a.CutOff && a.SupplyDistance >= 0),
            "an ordinary road stays open when both sea routes close");
    }

    private static void RoundTrip(Campaign c)
    {
        c.SetPlayer(0);
        const string label = "supply-passages";
        var restored = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, label), label);
        Require(restored.Success, restored.Warning);
        var copy = restored.Campaign;
        if (copy.ProvinceMap is null) copy.AttachProvinceTopology(c.ProvinceMap.CloneForOverrides());
        Check(copy, 15, false, true, true);
        War(copy, 2, true, true);
        Check(copy, 18, false, false, true);
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Supply by sea " + detail);
    }
}
