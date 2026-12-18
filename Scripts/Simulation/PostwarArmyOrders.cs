using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>The ended operation owns these orders, not the next war or the peacetime staff.</summary>
internal static class PostwarArmyOrders
{
    internal static void Release(Army army)
    {
        army.AssignedWarId = -1;
        army.OrderKind = ArmyOrder.Manual;
        army.PlanActive = army.DirectOrder = army.SupportOnly = false;
        army.OrderProvinceId = army.OrderStateMapIndex = army.ObjectiveStateMapIndex = -1;
        army.RedeployTarget = -1;
        army.Route.Clear();
        army.PlannedRoute.Clear();
        army.MoveProgress = 0f;
        army.OrderRouteSteps = army.OrderStepsCompleted = 0;
        BattleMovementOrders.Clear(army);
        // Keep FrontLineId: ReturnToWholeFronts may still find another active war on it.
        // Position, losses, readiness and entrenchment are not a peace-order cleanup's to edit.
    }

    /// <summary>
    /// Drops manual marches, support moves, and queued post-battle waypoints whose destination or
    /// route now crosses ground the formation can no longer legally enter (after peace or revoked
    /// military access).
    /// </summary>
    internal static int ClearIllegalRoutes(Campaign c, IReadOnlySet<int> nationIds)
    {
        if (c?.ProvinceMap is null || c.ProvinceController is null || nationIds is null || nationIds.Count == 0)
            return 0;
        var controls = c.ProvinceController;
        var walkableByNation = new Dictionary<int, HashSet<ushort>>();
        var cleared = 0;
        foreach (var army in c.Armies)
        {
            if (!nationIds.Contains(army.NationId) || army.InBattle || army.EmbarkedFleetId >= 0) continue;
            if (army.Route.Count == 0 && army.OrderProvinceId <= 0 &&
                army.PostBattleWaypoints.Count == 0 && army.RedeployTarget <= 0)
                continue;
            if (!walkableByNation.TryGetValue(army.NationId, out var walkable))
                walkableByNation[army.NationId] = walkable = SeaLift.Walkable(c, army.NationId);

            bool Allowed(int provinceId) =>
                provinceId <= 0 || (provinceId < controls.Length && walkable.Contains(controls[provinceId]));

            var illegal = !Allowed(army.OrderProvinceId) || !Allowed(army.RedeployTarget);
            if (!illegal)
            {
                for (var i = 0; i < army.Route.Count; i++)
                    if (!Allowed(army.Route[i])) { illegal = true; break; }
            }
            if (!illegal)
            {
                for (var i = 0; i < army.PostBattleWaypoints.Count; i++)
                    if (!Allowed(army.PostBattleWaypoints[i])) { illegal = true; break; }
            }
            if (!illegal) continue;

            army.Route.Clear();
            army.PlannedRoute.Clear();
            army.MoveProgress = 0f;
            army.OrderProvinceId = army.OrderStateMapIndex = army.ObjectiveStateMapIndex = -1;
            army.RedeployTarget = -1;
            army.DirectOrder = army.SupportOnly = false;
            army.OrderRouteSteps = army.OrderStepsCompleted = 0;
            BattleMovementOrders.Clear(army);
            cleared++;
        }
        return cleared;
    }

    /// <summary>
    /// Unified post-peace cleanup for every participant (player and AI alike):
    /// clears stale manual marches into former-enemy land, cancels/recalls sea lifts and naval
    /// invasions targeting now-neutral shores, and immediately repatriates columns standing on
    /// neutral ground without military access back to their capital-connected homeland.
    /// </summary>
    internal static void AfterPeace(Campaign c, IEnumerable<int> affectedNationIds)
    {
        if (c is null || affectedNationIds is null) return;
        var affected = new HashSet<int>();
        foreach (var id in affectedNationIds)
            if (id >= 0) affected.Add(id);
        if (affected.Count == 0) return;

        WarCoalition.InvalidateRoutes(c);
        Warfare.InvalidateAccessRoutes(c);

        ClearIllegalRoutes(c, affected);
        SeaLift.AbortIllegalLifts(c, affected);

        // Recall manual naval invasions heading toward a coast that turned neutral on peace.
        if (c.ProvinceMap is not null && c.ProvinceController is { } controls)
        {
            var walkableByNation = new Dictionary<int, HashSet<ushort>>();
            foreach (var fleet in c.Fleets)
            {
                if (!affected.Contains(fleet.NationId) || fleet.Hulls <= 0) continue;
                if (fleet.Mission != FleetMission.Invasion || fleet.TargetProvinceId <= 0 ||
                    fleet.TargetProvinceId >= controls.Length)
                    continue;
                if (!walkableByNation.TryGetValue(fleet.NationId, out var walkable))
                    walkableByNation[fleet.NationId] = walkable = SeaLift.Walkable(c, fleet.NationId);
                if (!walkable.Contains(controls[fleet.TargetProvinceId]))
                    NavalOperations.SendHome(c, fleet);
            }
        }

        // Immediately repatriate formations standing on neutral foreign soil without access
        // so armies do not linger inside former enemies while paused after signing peace.
        MilitaryAccess.RepatriateNow(c, affected);
    }
}
