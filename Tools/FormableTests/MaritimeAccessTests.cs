// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class MaritimeAccessTests
{
    [TestSuite("--maritime-access-only", Order = 3399, IncludeInDefaultRun = false,
        Description = "Permanent ocean coasts, enclosed shipping, blocked straits and overseas settlement")]
    public static void Run()
    {
        var restore = MapCatalog.ActiveMapId;
        try
        {
            Require(MapCatalog.SetActiveMap(MapCatalog.StandardId), "standard map");
            Geography(World("2024"));
            Settlers(World("1854"), "tg_p", "ARG", "BUE", "ar_e");
            Settlers(World("1619"), "mf_x00", "IRO", "ENG", "us_ny_4391");
            Require(MapCatalog.SetActiveMap(MapCatalog.GeographicId), "geographic map");
            Geography(World("2024"));
        }
        finally
        {
            SeaLanes.Invalidate();
            MapCatalog.SetActiveMap(restore);
            ScenarioHistory.UseBase();
            ProvinceOwnership.ResetCatalog();
            SeaPassageCatalog.ResetCatalog();
        }
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Maritime access: " + detail);
    }

    private static Campaign World(string scenario)
    {
        var world = ScenarioLibrary.Create(ScenarioLibrary.Find(scenario), 42);
        Require(ScenarioWorldCheck.AttachMap(world, out var error), "attach " + error);
        return world;
    }

    private static void Geography(Campaign c)
    {
        var m = c.ProvinceMap;
        ScenarioState Region(string id) => c.States.Single(s => s.Id == id);
        WaterAccess Access(string id) => Waterfront.OfRegion(c, Region(id));
        float Port(string id) => Waterfront.Yield(c, Region(id).MapIndex, BuildingKind.Port);
        SeaLanes.Invalidate();
        var lastGraph = typeof(SeaLanes).GetField("_map", BindingFlags.Static | BindingFlags.NonPublic);
        var clone = m.CloneForOverrides();
        foreach (var p in clone.ProvincesOfState(Region("us_pa").MapIndex))
            Require(Waterfront.OfProvince(clone, p) != WaterAccess.Sea, "false ocean on clone");
        Require(lastGraph is not null && lastGraph.GetValue(null) is null, "coast lookup built a shipping graph");
        foreach (var id in new[] { "tr_59", "ro_cl", "ru_ros", "fr_26", "gb_dby" })
            Require(Access(id) == WaterAccess.Sea && Port(id) == 1f, "open seaport " + id);
        foreach (var id in new[] { "ru_da", "us_mi", "us_pa", "ar_e" })
            Require(Access(id) == WaterAccess.Inland && Port(id) == c.Defines.InlandWaterworksYield &&
                    Waterfront.Refusal(c, Region(id).MapIndex, BuildingKind.Shipyard).Length == 0,
                "enclosed shipping or river " + id);
        Require(Access("gy_pm") == WaterAccess.None && Port("gy_pm") == 0 &&
                Waterfront.Refusal(c, Region("gy_pm").MapIndex, BuildingKind.Port).Length != 0, "dry gap");
        // Preserve the rules of an unmarked custom world even on a full-size raster.
        var idBefore = c.MapId;
        c.MapId = "unmarked_custom";
        Require(Access("us_pa") == WaterAccess.Sea, "custom map compatibility");
        c.MapId = idBefore;
        Require(Access("us_pa") == WaterAccess.Inland, "cache after map switch");
        var ice = c.Defines.SeaLaneIceLatitude;
        try
        {
            c.Defines.SeaLaneIceLatitude = 25f;
            Require(Access("ro_cl") == WaterAccess.Inland, "ice rule did not invalidate the coast");
        }
        finally { c.Defines.SeaLaneIceLatitude = ice; }
        Require(Port("ro_cl") == 1f && lastGraph.GetValue(null) is null, "coast switch built a graph");

        // A temporary closure stops a fleet. It cannot change a permanent building's geography.
        var romania = c.NationByTag("ROU");
        var yard = Region("ro_cl").Buildings;
        yard[BuildingKind.Shipyard] = yard.GetValueOrDefault(BuildingKind.Shipyard) + 1;
        float Slipways()
        {
            c.Caches.ShipbuildingSlipways.Day = -1; // Force a real survey under each closure.
            return Shipbuilding.Slipways(c, romania);
        }
        float capacity = Slipways();
        var coast = c.Caches.WaterfrontRegions.Access;
        var points = new List<float>();
        bool Cross() => SeaLanes.Plan(c, romania.Id, 40.65f, 28.2f, 43f, 30f, points, out _);
        Require(Cross(), "Bosphorus before war");
        var war = new StrategicWar { Id = c.Wars.Select(w => w.Id).DefaultIfEmpty().Max() + 1, AttackerId = romania.Id,
            DefenderId = c.NationByTag("TUR").Id };
        c.Wars.Add(war);
        c.MarkWarsChanged();
        Require(!Cross() && SeaLanes.ShutMask(c, romania.Id) != 0, "wartime closure");
        Require(Port("ro_cl") == 1f && Port("ru_ros") == 1f && Slipways() == capacity &&
            ReferenceEquals(c.Caches.WaterfrontRegions.Access, coast), "war changed an installed yard");
        c.Wars.Remove(war);
        c.MarkWarsChanged();
        Require(Cross() && Port("ro_cl") == 1f, "reopened strait");

        // A map author can instead seal a channel in the physical geography.
        try
        {
            using var cut = JsonDocument.Parse("{\"bosporus\":{\"open\":false}}");
            SeaPassageCatalog.Merge(cut.RootElement);
            Require(!Cross() && Access("ro_cl") == WaterAccess.Inland && Access("ru_ros") == WaterAccess.Inland &&
                Access("tr_59") == WaterAccess.Sea && Access("tr_54") == WaterAccess.Inland && Slipways() < capacity,
                "permanent passage revision and nearest harbour on a double coast");
        }
        finally { SeaPassageCatalog.ResetCatalog(); }
        Require(Cross() && Port("ro_cl") == 1f && Slipways() == capacity, "restored geography");
        Console.WriteLine("PASS maritime geography: lazy graph, Marmara, Black Sea, Azov, Caspian, lakes, custom maps, war and physical closure");
    }

    private static void Settlers(Campaign c, string destination, string trapped, string ocean, string inland)
    {
        var m = c.ProvinceMap;
        var target = c.States.Single(s => s.Id == destination);
        var inlandHome = c.States.Single(s => s.Id == inland);
        var old = Waterfront.LegacyClassification(m);
        Require(ColonisationCore.IsUnclaimed(target) && Waterfront.OfRegion(c, target) == WaterAccess.Sea,
            "overseas target " + destination);
        Require(inlandHome.NationMapIndex == c.NationByTag(trapped).MapIndex &&
            m.ProvincesOfState(inlandHome.MapIndex).ToArray().Any(p => old[p] == WaterAccess.Sea) &&
            Waterfront.OfRegion(c, inlandHome) == WaterAccess.Inland, "old gap " + inland);
        bool Adjacent(Nation n, ScenarioState s) => m.ProvincesOfState(s.MapIndex).ToArray().Any(p =>
            m.Neighbors[p].Any(q => m.ProvinceToNation[q] == n.MapIndex));
        foreach (var tag in new[] { trapped, "KHI", ocean })
        {
            var n = c.NationByTag(tag);
            var allowed = tag == ocean;
            Require(!Adjacent(n, target), "land shortcut " + tag);
            if (tag == "KHI")
                Require(c.StatesOf(n).Any(s => m.ProvincesOfState(s.MapIndex).ToArray()
                    .Any(p => SeaLanes.HarbourBasin(m, p) >= 0)), "Caspian ships");
            if (tag == "BUE")
                Require(c.StatesOf(n).Any(s => s.Id == "ar_b" && Waterfront.OfRegion(c, s) == WaterAccess.Sea),
                    "Buenos Aires is a separate maritime state");
            if (tag == trapped)
            {
                var neighbour = c.States.First(s => s.NationMapIndex != n.MapIndex && Adjacent(n, s));
                Require(ColonisationCore.Reaches(c, n, neighbour), "land access " + tag);
            }
            if (allowed)
            {
                var closed = c.States.Single(s => s.Id == "tm_b");
                Require(Waterfront.OfRegion(c, closed) == WaterAccess.Inland && !Adjacent(n, closed) &&
                    !ColonisationCore.Reaches(c, n, closed), "ocean cannot land on a Caspian shore");
            }
            c.ConfigureSinglePlayer(n.Id);
            var budget = n.Treasury = ColonisationCore.CostFor(c, n, target);
            Require(budget > 0 && ColonisationCore.Reaches(c, n, target) == allowed &&
                (ColonisationCore.Refusal(c, n, target).Length == 0) == allowed, "reach " + tag);
            var order = new ColoniseCommand { IssuerId = n.Id, StateMapIndex = target.MapIndex };
            order.Apply(c);
            Require(order.Started == allowed && target.ColonistMapIndex == (allowed ? n.MapIndex : 0) &&
                    n.Treasury == (allowed ? 0f : budget), "settlement and debit " + tag);
            Console.WriteLine($"PASS maritime colony {tag} -> {destination}, funded={budget:R}, started={order.Started}, left={n.Treasury:R}");
        }
    }
}
