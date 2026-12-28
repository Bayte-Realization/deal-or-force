using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class StraitRouteTests
{
    [TestSuite("--strait-routes-only", Order = 3397, IncludeInDefaultRun = false,
        Description = "Gibraltar to Azov and Edirne to Ankara on every map, with dated ferries")]
    public static void Run()
    {
        var saved = MapCatalog.ActiveMapId;
        try
        {
            foreach (var id in new[] { MapCatalog.StandardId, MapCatalog.TacticalId, MapCatalog.CompactId })
            {
                Require(MapCatalog.SetActiveMap(id), "map " + id);
                ProvinceOwnership.ResetCatalog();
                var world = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 42);
                new ModLoader().ApplyCampaignData(world);
                Require(ScenarioWorldCheck.AttachMap(world, out var error), "attach " + error);
                Ships(world);
                Roads(world, id);
                Console.WriteLine($"PASS strait routes {id} ships, passages, overland routes and dates");
            }
            Data();
        }
        finally
        {
            MapCatalog.SetActiveMap(saved);
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
            LandCrossingCatalog.ResetCatalog();
        }
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("strait routes " + MapCatalog.ActiveMapId + ": " + detail);
    }

    private static void Ships(Campaign c)
    {
        var esp = c.NationByTag("ESP").Id;
        var points = new List<float>();
        Require(SeaLanes.Plan(c, esp, 36f, -8.5f, 46f, 36.8f, points, out var distance) && distance < 60,
            "Atlantic to Azov without going around Africa");
        var passages = SeaPassageCatalog.All.ToList();
        foreach (var (id, fromLat, fromLon, toLat, toLon) in new[]
        {
            ("strait_of_gibraltar", 36f, -8f, 36f, -3f),
            ("dardanelles", 39.5f, 25.2f, 40.65f, 28.2f),
            ("bosporus", 40.65f, 28.2f, 43f, 30f),
            ("kerch_strait", 44f, 36.6f, 46f, 36.8f)
        })
        {
            var index = passages.FindIndex(p => p.Id == id);
            Require(index is >= 0 and < 62, id + " registered");
            Require(SeaLanes.Plan(c, esp, fromLat, fromLon, toLat, toLon, points, out var forward) && forward < 10, id);
            var expected = points.ToArray();
            Require(SeaLanes.Plan(c, esp, toLat, toLon, fromLat, fromLon, points, out var reverse) && reverse < 10, id + " return");
            bool alternate = SeaLanes.PlanUnder(c, 1L << index, fromLat, fromLon, toLat, toLon, points, out var detour);
            Require(id == "strait_of_gibraltar" ? alternate && detour > 100 : !alternate, id + " closed");
            Require(SeaLanes.Plan(c, esp, fromLat, fromLon, toLat, toLon, points, out _) &&
                expected.SequenceEqual(points), id + " reopened");
        }
    }

    private static void Roads(Campaign c, string id)
    {
        var m = c.ProvinceMap;
        var tur = (ushort)c.NationByTag("TUR").MapIndex;
        int At(float lat, float lon) => m.CellToProvince[
            (int)((90f - lat) / 180f * m.Height) * m.Width + (int)((lon + 180f) / 360f * m.Width)];
        int edirne = At(41.67f, 26.56f), ankara = At(39.94f, 32.85f);
        bool Connects(ProvinceTopology map, int a, int b) =>
            map.FindOperationalRoute(a, b, tur, tur, c.ProvinceController).Length > 0;
        Require(Connects(m, edirne, ankara) && Connects(m, ankara, edirne), "Edirne - Ankara");
        foreach (var key in new[] { "gibraltar_ferry", "crimean_bridge" })
        {
            var link = m.Crossings.Single(x => x.Id == key);
            int a = link.From, b = link.To;
            var owners = m.ProvinceToNation;
            bool Direct(int x, int y) => m.FindOperationalRoute(x, y, owners[x], owners[y],
                c.ProvinceController).SequenceEqual(new[] { y });
            Require(Direct(a, b) && Direct(b, a), key + " direct both ways");
            if (key == "crimean_bridge") Dates(c, link, new(2018, 5, 15), new(2018, 5, 16));
        }
        foreach (var key in new[] { "bosporus_bridge", "dardanelles_bridge" })
        {
            var link = m.Crossings.SingleOrDefault(x => x.Id == key);
            if (id == MapCatalog.StandardId)
            {
                Require(link == null, key + " should not be a loop");
                continue;
            }
            Require(link != null && m.ProvinceToNation[link.From] == tur && m.ProvinceToNation[link.To] == tur,
                key + " within Turkish territory");
            var copy = m.CloneForOverrides();
            copy.AttachCrossings(new[] { link });
            Require(Connects(copy, edirne, ankara) && Connects(copy, ankara, edirne), key + " independently usable");
            if (key == "bosporus_bridge") Dates(c, link, new(1973, 10, 29), new(1973, 10, 30));
            else Dates(c, link, new(2022, 3, 17), new(2022, 3, 18));
        }
    }

    private static void Dates(Campaign c, ResolvedCrossing link, GameDate before, GameDate opened)
    {
        var date = c.Date;
        var nation = c.NationByTag(link.Id == "crimean_bridge" ? "RUS" : "TUR");
        var opponent = c.NationByTag("DZA");
        var war = new StrategicWar { Id = 990001, AttackerId = opponent.Id, DefenderId = nation.Id };
        var fleet = new Fleet { Id = 990001, NationId = opponent.Id, Hulls = 120, Mission = FleetMission.Patrol,
            Latitude = link.SeaLatitude, Longitude = link.SeaLongitude };
        c.Wars.Add(war);
        c.Fleets.Add(fleet);
        try
        {
            foreach (var time in new[] { before, opened, before })
            {
                c.Date = time;
                bool early = time.Equals(before);
                var at = link.On(time);
                var line = LandCrossings.Links(c, nation.Id, null).Single(x => x.Id == link.Id);
                Require(at.Kind == (early ? LandCrossingKind.Ferry : LandCrossingKind.Bridge) &&
                    line.Kind == at.Kind && line.Name == at.Name && line.Contested && line.Closed == early &&
                    LandCrossings.ClosedTo(c, link, nation.Id) == early, link.Id + " blockade and tooltip");
                Require(LandCrossings.MarchMultiplier(c, link.From, link.To) ==
                    (early ? c.Defines.CrossingFerryMarch : c.Defines.CrossingFixedLinkMarch), link.Id + " march speed");
                Require(Math.Abs(1f - LandCrossings.AssaultAversion(c, link.From, link.To) -
                    (early ? c.Defines.CrossingFerryAttack : c.Defines.CrossingFixedLinkAttack)) < 0.0001f, link.Id + " attack");
            }
        }
        finally { c.Wars.Remove(war); c.Fleets.Remove(fleet); c.Date = date; }
    }

    private static void Data()
    {
        var errors = new List<string>();
        using var bad = JsonDocument.Parse("""{"crimean_bridge":{"ferry_before":{"until":"bad"},"if_separate":"false"}}""");
        LandCrossingCatalog.Merge(bad.RootElement, errors);
        Require(errors.Count == 2 && LandCrossingCatalog.Of("crimean_bridge").EarlierFerry.HasValue,
            "invalid overlay must report errors and preserve the original");
        using var remove = JsonDocument.Parse("""{"crimean_bridge":{"ferry_before":false}}""");
        LandCrossingCatalog.Merge(remove.RootElement, errors);
        Require(errors.Count == 2 && !LandCrossingCatalog.Of("crimean_bridge").EarlierFerry.HasValue, "mod can remove earlier ferry");
    }
}
