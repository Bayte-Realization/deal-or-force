// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>Repair roads which existed when a disk save was written. A valid province
/// number can outlive a border. Only known retired land edges need a new path.</summary>
internal sealed class SavedMarchRoutes
{
    private readonly Campaign _campaign;
    private HashSet<(int, int)> _retired;

    private SavedMarchRoutes(Campaign campaign) => _campaign = campaign;

    internal static void Repair(Campaign campaign)
    {
        var repair = new SavedMarchRoutes(campaign);
        foreach (var army in campaign.Armies)
            if (army.EmbarkedFleetId < 0 && army.Route.Count > 0) repair.Reconnect(army);
        foreach (var unit in campaign.SupportFormations)
            if (unit.Route.Count > 0) repair.Reconnect(unit);
    }

    private bool LostRoad(int from, int to)
    {
        var map = _campaign.ProvinceMap;
        if (from <= 0 || from > map.ProvinceCount || to <= 0 || to > map.ProvinceCount ||
            from == to || Array.IndexOf(map.Neighbors[from], to) >= 0) return false;
        _retired ??= RetiredRoads(map);
        return _retired.Contains((Math.Min(from, to), Math.Max(from, to)));
    }

    private void Reconnect(Army army)
    {
        for (var i = 0; i < army.Route.Count; i++)
        {
            var from = i == 0 ? army.ProvinceId : army.Route[i - 1];
            if (!LostRoad(from, army.Route[i])) continue;
            // A staff order has one destination. Preserve its live first step, then
            // find a fresh approach so the new route does not double back. A direct
            // order keeps every waypoint on either side of the lost border.
            if (!army.DirectOrder && i > 1)
            {
                i = 1;
                from = army.Route[0];
            }
            int count = army.DirectOrder ? 1 : army.Route.Count - i;
            int destination = army.Route[i + count - 1];
            var path = MilitaryAccess.Route(_campaign, army.NationId, from, destination, _campaign.ProvinceController);
            if (path.Length == 0 && from != destination)
            {
                Interrupted(army, i);
                return;
            }
            // Route is the marchable prefix. Combat still decides every hostile step.
            if (Matches(army.PlannedRoute, army.Route, i, count))
                Replace(army.PlannedRoute, i, count, path);
            Replace(army.Route, i, count, path);
            if (i == 0) army.MoveProgress = 0f;
            army.OrderRouteSteps += path.Length - count;
            i += path.Length - 1;
        }
    }

    private void Reconnect(SupportFormation unit)
    {
        for (var i = 0; i < unit.Route.Count; i++)
        {
            // Sea and air legs may legitimately span non-neighbours. Ground pace
            // rechecks the railway on the day the formation enters each province.
            var mode = i < unit.RouteModes.Count ? (SupportMoveMode)unit.RouteModes[i] : SupportMoveMode.Land;
            if (mode is not (SupportMoveMode.Land or SupportMoveMode.Rail)) continue;
            var from = i == 0 ? LongRangeMovement.At(unit) : unit.Route[i - 1];
            if (!LostRoad(from, unit.Route[i])) continue;
            var path = MilitaryAccess.Route(_campaign, unit.NationId, from, unit.Route[i], _campaign.ProvinceController);
            if (path.Length == 0)
            {
                StopAtLastReachable(unit, i);
                return;
            }
            while (unit.RouteModes.Count < unit.Route.Count) unit.RouteModes.Add((int)SupportMoveMode.Land);
            Replace(unit.Route, i, 1, path);
            for (int j = 1; j < path.Length; j++) unit.RouteModes.Insert(i, (int)mode);
            if (i == 0) unit.MoveProgress = 0f;
            i += path.Length - 1;
        }
    }

    private static bool Matches(List<int> plan, List<int> march, int index, int count)
    {
        if (plan.Count < index + count) return false;
        for (var i = Math.Max(0, index - 1); i < index + count; i++)
            if (plan[i] != march[i]) return false;
        return true;
    }

    private static void Replace(List<int> route, int index, int count, int[] path)
    {
        route.RemoveRange(index, count);
        route.InsertRange(index, path);
    }

    private void Interrupted(Army army, int index)
    {
        // Keep the reachable prefix and any active operation's objective. A front
        // can plan its next approach, while a manual march reports the interruption.
        army.Route.RemoveRange(index, army.Route.Count - index);
        if (army.PlannedRoute.Count > index) army.PlannedRoute.RemoveRange(index, army.PlannedRoute.Count - index);
        if (index == 0) army.MoveProgress = 0f;
        army.OrderRouteSteps = army.OrderStepsCompleted + index;
        if (army.AssignedWarId >= 0 && army.OrderKind != ArmyOrder.Manual) return;
        army.LastMoveResult = ArmyMoveResult.RouteInterrupted;
        army.LastMoveResultDay = _campaign.ElapsedDays;
        if (index > 0) return;
        army.DirectOrder = false;
        army.RedeployTarget = army.OrderProvinceId = army.OrderStateMapIndex = -1;
        army.OrderRouteSteps = army.OrderStepsCompleted = 0;
    }

    private static void StopAtLastReachable(SupportFormation unit, int index)
    {
        unit.Route.RemoveRange(index, unit.Route.Count - index);
        if (unit.RouteModes.Count > index) unit.RouteModes.RemoveRange(index, unit.RouteModes.Count - index);
        if (index > 0) return;
        unit.MoveProgress = 0f;
        unit.SeaCourseMask = 0;
        unit.ProvinceId = LongRangeMovement.At(unit);
        unit.BaseProvinceId = -1;
        unit.DeployDaysLeft = SupportTypeCatalog.TryGet(unit.TypeId, out var type) ? Math.Max(1, type.DeployDays) : 1;
    }

    private static HashSet<(int, int)> RetiredRoads(ProvinceTopology map)
    {
        var result = new HashSet<(int, int)>();
        var pack = MapCatalog.ActiveEntry;
        if (pack is not { IsBuiltIn: true, IsMod: false } || pack.CompiledProvinceCount != map.ProvinceCount) return result;
        var file = GameDataLoader.FindDataFile("map_data", "00_retired_land_edges.json");
        var stamp = MapCatalog.ResolveMapFile(MapCatalog.RegionFingerprintFile);
        if (!File.Exists(file) || !File.Exists(stamp)) return result;
        using var doc = JsonDocument.Parse(File.ReadAllText(file), GameDataLoader.ForgivingJson);
        if (!doc.RootElement.TryGetProperty(pack.Id, out var row) ||
            row.GetProperty("count").GetInt32() != map.ProvinceCount ||
            row.GetProperty("regions").GetString() != File.ReadAllText(stamp).Trim()) return result;
        foreach (var edge in RetiredEdges(row).EnumerateArray())
            result.Add((edge[0].GetInt32(), edge[1].GetInt32()));
        return result;
    }

    // Older packs stored the pairs under the now-reserved deletion alias.
    private static JsonElement RetiredEdges(JsonElement row) =>
        row.TryGetProperty("retired_edges", out var pairs) ? pairs : row.GetProperty("removed");
}
