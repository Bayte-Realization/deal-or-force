// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>A guest already on a host's coast can be collected for a voyage home.
/// No foreign berth, march to the host's port or permission to launch an assault.</summary>
internal static class CoastalPickup
{
    internal static int? Host(Campaign c, List<Army> armies, int landing, SeaLiftCommand command)
    {
        var guest = c.NationById(command.IssuerId);
        int origin = armies[0].ProvinceId;
        var host = NavalOperations.HolderOf(c, origin);
        if (!Access(c, guest.Id, host, origin) || !HomeRoute(c, guest, landing, command.TargetProvinceId)) return null;
        if (!AllPresent(armies, command, origin)) return null;
        if (!SeaLanes.TryHarbourPoint(c.ProvinceMap, origin, out var lat, out var lon)) return null;
        return Connected(c, guest.Id, (lat, lon), landing) ? host.Id : null;
    }

    private static bool AllPresent(List<Army> armies, SeaLiftCommand command, int origin) =>
        armies.Count == command.ArmyIds.Distinct().Count() &&
        armies.TrueForAll(a => Waiting(a, command.IssuerId, origin));

    private static bool Own(Campaign c, Nation n, int p) =>
        n is not null && p > 0 && p <= Math.Min(c.ProvinceMap.ProvinceCount, c.ProvinceController.Length - 1) &&
        (c.ProvinceController[p], c.ProvinceMap.ProvinceToNation[p]) == (n.MapIndex, n.MapIndex);

    private static bool Access(Campaign c, int guest, Nation host, int origin) =>
        host is { Population: > 0 } && host.Id != guest && Own(c, host, origin) &&
        MilitaryAccess.Granted(c, guest, host.Id) && !MilitaryAccess.Hostile(c, guest, host.Id);

    private static bool Waiting(Army army, int guest, int origin) =>
        army is { InBattle: false, EmbarkedFleetId: < 0, IsMoving: false, PlannedRoute.Count: 0,
            PostBattleWaypoints.Count: 0 } && army.NationId == guest && army.ProvinceId == origin;

    private static bool HomeRoute(Campaign c, Nation guest, int landing, int target)
    {
        if (!Own(c, guest, landing) || !Own(c, guest, target)) return false;
        if (landing == target) return true;
        var route = MilitaryAccess.Route(c, guest.Id, landing, target, c.ProvinceController);
        return route.Length > 0 && route.All(p => Own(c, guest, p));
    }

    private static bool Connected(Campaign c, int guest, (float Lat, float Lon) from, int shore) =>
        SeaLanes.TryHarbourPoint(c.ProvinceMap, shore, out var toLat, out var toLon) &&
        SeaLanes.Plan(c, guest, from.Lat, from.Lon, toLat, toLon, new List<float>(), out _);

    internal static bool Available(Campaign c, Fleet fleet, float lat, float lon)
    {
        if (fleet.InAction || fleet.ReadyDay > c.ElapsedDays) return false;
        if (fleet.Mission is not (FleetMission.Anchored or FleetMission.Patrol)) return false;
        if (fleet.HasOrder && !HeadingFor(fleet, lat, lon)) return false;
        return SeaLanes.Plan(c, fleet.NationId, fleet.Latitude, fleet.Longitude, lat, lon, new List<float>(), out _);
    }

    private static bool HeadingFor(Fleet fleet, float lat, float lon) =>
        (fleet.OrderLatitude, fleet.OrderLongitude) == (lat, lon);

    internal static void Reserve(Fleet fleet)
    {
        // An anchored arrival would search for a berth. Stay offshore on both legs.
        fleet.Mission = FleetMission.Patrol;
        fleet.BerthProvinceId = -1;
        fleet.TargetProvinceId = -1;
    }

    internal static bool Permitted(Campaign c, SeaLiftOrder order)
    {
        if (order.PickupHostId is not int host) return true;
        if (!Own(c, c.NationById(order.NationId), order.LandingProvinceId)) return false;
        return order.Stage == 1 || Access(c, order.NationId, c.NationById(host), order.PortProvinceId);
    }

    private static bool Assigned(Campaign c, SeaLiftOrder order, Fleet fleet)
    {
        if (fleet is not { Hulls: > 0, Mission: FleetMission.Patrol } || fleet.NationId != order.NationId) return false;
        if (!CarryingOrder(fleet, order)) return false;
        int goal = order.Stage == 0 ? order.PortProvinceId : order.LandingProvinceId;
        if (!SeaLanes.TryHarbourPoint(c.ProvinceMap, goal, out var lat, out var lon)) return false;
        return fleet.HasOrder ? HeadingFor(fleet, lat, lon)
            : NavalOperations.Distance(fleet.Latitude, fleet.Longitude, lat, lon) <= c.Defines.FleetEmbarkRangeDegrees;
    }

    private static bool CarryingOrder(Fleet fleet, SeaLiftOrder order) =>
        fleet.IsLoaded == (order.Stage == 1) && fleet.Carried.TrueForAll(order.ArmyIds.Contains);

    internal static void Recall(Campaign c, SeaLiftOrder order, Fleet fleet)
    {
        // Leave replacement orders, manual cargo and combat retreats alone.
        if (!Assigned(c, order, fleet)) return;
        if (Own(c, c.NationById(order.NationId), fleet.HomeProvinceId)) NavalOperations.SendHome(c, fleet);
        else
        {
            fleet.HasOrder = fleet.Routed = false;
            fleet.Waypoints.Clear();
        }
    }

    internal static bool Advance(Campaign c, SeaLiftOrder order)
    {
        var fleet = c.Fleets.Find(f => f.Id == order.FleetId);
        if (c is not { ProvinceMap: not null, ProvinceController: not null }) return false;
        if (!Assigned(c, order, fleet)) return false;
        if (Permitted(c, order) && Ready(c, order)) return Sail(c, order, fleet);
        Recall(c, order, fleet);
        return false;
    }

    private static bool Sail(Campaign c, SeaLiftOrder order, Fleet fleet)
    {
        if (fleet.HasOrder || fleet.InAction) return true;
        var guest = c.NationById(order.NationId);
        if (order.Stage == 0)
        {
            if (Board(c, guest, order, fleet)) return true;
            Recall(c, order, fleet);
            return false;
        }
        Arrive(c, guest, order, fleet);
        return false;
    }

    private static bool Ready(Campaign c, SeaLiftOrder order)
    {
        if (order.Stage == 1) return true;
        foreach (int id in order.ArmyIds)
            if (!Waiting(c.Armies.Find(a => a.Id == id), order.NationId, order.PortProvinceId)) return false;
        return order.ArmyIds.Count > 0;
    }

    private static bool Board(Campaign c, Nation guest, SeaLiftOrder order, Fleet fleet)
    {
        var group = order.ArmyIds.ConvertAll(id => c.Armies.Find(a => a.Id == id));
        if (!Fits(c, fleet, group)) return false;
        if (!HomeRoute(c, guest, order.LandingProvinceId, order.TargetProvinceId)) return false;
        if (!Connected(c, guest.Id, (fleet.Latitude, fleet.Longitude), order.PortProvinceId)) return false;
        // Plot the actual return before moving any soldiers off the map. A closed strait can refuse it.
        if (!PlotReturn(c, fleet, order.LandingProvinceId)) return false;
        foreach (var army in group) NavalInvasion.Embark(c, fleet, army);
        order.Stage = 1;
        return true;
    }

    private static bool Fits(Campaign c, Fleet fleet, List<Army> group) =>
        group.TrueForAll(a => NavalInvasion.CanEmbark(c, fleet, a, out _)) &&
        group.Sum(a => a.Divisions) <= NavalInvasion.Capacity(c, fleet) + .001f;

    private static bool PlotReturn(Campaign c, Fleet fleet, int landing) =>
        SeaLanes.TryHarbourPoint(c.ProvinceMap, landing, out var lat, out var lon) &&
        NavalOperations.SendTo(c, fleet, lat, lon);

    private static void Arrive(Campaign c, Nation guest, SeaLiftOrder order, Fleet fleet)
    {
        // NavalOperations runs before SeaLift. Never arm an Invasion mission which could storm
        // a newly captured shore before this step's ownership check.
        NavalInvasion.Land(c, fleet, order.LandingProvinceId);
        if (order.LandingProvinceId == order.TargetProvinceId) return;
        if (!HomeRoute(c, guest, order.LandingProvinceId, order.TargetProvinceId)) return;
        foreach (int id in order.ArmyIds)
            new MoveArmyCommand { IssuerId = guest.Id, ArmyId = id, TargetProvinceId = order.TargetProvinceId }.Apply(c);
    }
}
