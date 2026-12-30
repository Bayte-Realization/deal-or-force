// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

/// <summary>A sunk squadron can still have paid work ashore. It has no ships at sea until launch.</summary>
internal static class FleetRebuilding
{
    private readonly record struct Berth(int Port, float Latitude, float Longitude);

    private static bool ActiveOwner(Campaign c, Nation n) =>
        n is { Population: > 0, MapIndex: > 0 } && !c.Fallen.Contains(n.Id) && c.HasOwnedLand(n);

    private static bool Automatic(Campaign c, Nation n, Fleet f) =>
        f.HullsLost > 0 && f.Establishment > 0 && Delegation.ComputerRuns(n, Delegation.Navy) &&
        MechanicFeatures.SystemEnabled(c, nameof(Shipbuilding));

    internal static bool Retain(Campaign c, Fleet f)
    {
        if (f.Hulls != 0) return false;
        var n = c.NationById(f.NationId);
        if (!ActiveOwner(c, n)) return false;
        if (f.HullsOrdered <= 0 && !Automatic(c, n, f)) return false;
        StandDown(f);
        return true;
    }

    private static void StandDown(Fleet f)
    {
        f.InAction = false;
        f.HasOrder = f.Routed = false;
        f.Waypoints.Clear();
        f.TargetProvinceId = f.BerthProvinceId = -1;
        f.Mission = FleetMission.Anchored;
    }

    private static Berth Site(Campaign c, Nation n, Fleet f)
    {
        if (!ActiveOwner(c, n)) return default;
        if (FleetQuote.OwnPort(c, n, f.HomeProvinceId) && TryBerth(c, f.HomeProvinceId, out var home)) return home;
        foreach (var port in FleetQuote.Harbours(c, n))
            if (TryBerth(c, port, out var other)) return other;
        return default;
    }

    private static bool TryBerth(Campaign c, int port, out Berth berth)
    {
        berth = default;
        if (c.DestroyedProvinces.Contains(port)) return false;
        if (!SeaLanes.TryHarbourPoint(c.ProvinceMap, port, out var lat, out var lon)) return false;
        berth = new(port, lat, lon);
        return true;
    }

    internal static bool CanWork(Campaign c, Nation n, Fleet f) =>
        f.Hulls > 0 || (f.Hulls == 0 && Site(c, n, f).Port > 0);

    internal static bool HasWork(Campaign c, Nation n, Fleet f) =>
        f.NationId == n.Id && f.HullsOrdered > 0 && CanWork(c, n, f);

    // Keep an existing queue, including its stock payment and mode. An automated
    // replacement without one is a normal new order, not a free starting hull.
    internal static void Order(Campaign c, Nation n, Fleet f, int target)
    {
        if (f.HullsOrdered > 0 || target <= 0) return;
        if (!Automatic(c, n, f)) return;
        new OrderHullsCommand { IssuerId = n.Id, FleetId = f.Id, Count = Math.Min(Shipbuilding.OrderLimit, target) }.Apply(c);
    }

    internal static void Dock(Campaign c, Nation n, Fleet f)
    {
        var site = Site(c, n, f);
        StandDown(f);
        f.HomeProvinceId = f.BerthProvinceId = site.Port;
        f.HomeLatitude = f.Latitude = site.Latitude;
        f.HomeLongitude = f.Longitude = site.Longitude;
    }
}
