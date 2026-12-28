// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class SavedMarchRoutesTests
{
    [TestSuite("--retired-marches-only", Order = 3427, IncludeInDefaultRun = false,
        Description = "Repairs saved marches over retired borders and preserves unaffected steps and flights.")]
    public static void Run()
    {
        var previous = MapCatalog.ActiveMapId;
        var folder = Directory.CreateTempSubdirectory("dof-march-");
        try
        {
            Check(MapCatalog.SetActiveMap(MapCatalog.CompactId), "compact activated");
            ProvinceOwnership.ResetCatalog();
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1986"), 42);
            new ModLoader().ApplyCampaignData(c);
            if (!ScenarioWorldCheck.AttachMap(c, out var error)) throw new Exception(error);
            var nation = c.NationByTag("SYR");
            var army = c.Armies.First(a => a.NationId == nation.Id && a.EmbarkedFleetId < 0);
            Order(army, 6165, 6267);
            army.StateMapIndex = c.ProvinceMap.ProvinceToState[army.ProvinceId];
            army.OrderStateMapIndex = c.ProvinceMap.ProvinceToState[army.OrderProvinceId];
            Check(!c.ProvinceMap.Neighbors[6165].Contains(6267), "old Syrian road was removed");
            SaveSystem.Save(folder.FullName, "old", c, "retired-roads");
            var load = SaveSystem.Load(folder.FullName, "old", "retired-roads");
            if (!load.Success) throw new Exception(load.Warning);
            var game = load.Campaign;
            if (!ScenarioWorldCheck.AttachMap(game, out error)) throw new Exception(error);
            var a = game.Armies.Single(x => x.Id == army.Id);
            var route = MilitaryAccess.Route(game, a.NationId, 6165, 6267, game.ProvinceController);
            Check(route.Length > 1 && a.Route.SequenceEqual(route) && a.PlannedRoute.SequenceEqual(route) &&
                a.OrderProvinceId == 6267 && a.MoveProgress == 0f && a.OrderRouteSteps == route.Length,
                "load rebuilt both routes to the same destination");
            CheckOtherOrders(game, a, route);
        }
        finally
        {
            MapCatalog.SetActiveMap(previous);
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
            new ModLoader().ApplyCampaignData(Campaign.CreateBootstrap(42));
            folder.Delete(recursive: true);
        }
    }

    private static void CheckOtherOrders(Campaign game, Army army, int[] path)
    {
        Order(army, 6052, 6165, 6267);
        army.PlannedRoute.Add(6356);
        var units = new[] { SupportMoveMode.Land, SupportMoveMode.Rail, SupportMoveMode.Sea, SupportMoveMode.Air }
            .Select((mode, i) => new SupportFormation { Id = 90000 + i, NationId = army.NationId, ProvinceId = 6165,
                MoveProgress = .4f, Route = { 6267 }, RouteModes = { (int)mode } }).ToArray();
        game.SupportFormations.AddRange(units);
        var rng = game.Random.State;
        SavedMarchRoutes.Repair(game);
        Check(army.Route.SequenceEqual(path.Prepend(6165)) && army.PlannedRoute.SequenceEqual(army.Route.Append(6356)) &&
            army.MoveProgress == .75f && army.ReadyDay == 7, "intact first step, combat suffix and delay survive");
        Check(units.Take(2).All(f => f.Route.SequenceEqual(path) && f.RouteModes.Count == path.Length && f.MoveProgress == 0) &&
            units.Skip(2).All(f => f.Route.SequenceEqual(new[] { 6267 }) && f.MoveProgress == .4f),
            "roads and rail reconnect without redirecting sea and air");
        var hash = CampaignFingerprint.Of(game);
        SavedMarchRoutes.Repair(game);
        Check(hash == CampaignFingerprint.Of(game) && rng == game.Random.State, "second repair has no effect");

        Order(army, 6165, 6267);
        foreach (var next in game.ProvinceMap.Neighbors[6165]) game.ProvinceController[next] = 0;
        SavedMarchRoutes.Repair(game);
        Check(army.ProvinceId == 6165 && army.Route.Count == 0 && army.PlannedRoute.Count == 0 &&
            army.LastMoveResult == ArmyMoveResult.RouteInterrupted && army.ReadyDay == 7,
            "a closed corridor interrupts the march in place");
    }

    private static void Order(Army a, int start, params int[] route)
    {
        a.ProvinceId = start;
        a.Route.Clear();
        a.PlannedRoute.Clear();
        a.Route.AddRange(route);
        a.PlannedRoute.AddRange(route);
        a.DirectOrder = true;
        a.OrderKind = ArmyOrder.Manual;
        a.AssignedWarId = -1;
        a.OrderProvinceId = route[^1];
        a.OrderRouteSteps = route.Length;
        a.MoveProgress = .75f;
        a.ReadyDay = 7;
    }

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception("Retired marches " + reason);
        Console.WriteLine("PASS retired marches " + reason);
    }
}
