// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public static partial class StrategicDeploymentPlanner
{
    // An opening war can leave a non-belligerent subject without a single post.
    // Once its own ground returns, give the existing formation its first position.
    internal static void DeployAfterOccupation(Campaign campaign, Army army)
    {
        if (army.ProvinceId > 0 || !Waiting(army)) return;
        if (campaign is not { OwnWorld: true, InitialDeploymentCompleted: true, ScenarioTerritories: not null }) return;
        var owner = campaign.NationById(army.NationId);
        if (owner is not { MapIndex: > 0, Movement: null, Tag.Length: > 0 }) return;
        if (!campaign.ScenarioTerritories.TryGetValue(owner.Tag, out var home)) return;
        if (!CanReturn(campaign, owner)) return;
        var post = HomePost(campaign, owner, home);
        if (post <= 0) return;

        Place(army, post, campaign.ProvinceMap);
        var rest = Math.Max(1, campaign.Defines.MilitaryRepatriationRestDays);
        army.ReadyDay = Math.Max(army.ReadyDay, campaign.ElapsedDays + rest);
        campaign.MarkStrategicChange();
    }

    // Ordinary saves use -1 and exported scenarios use 0 for no province.
    private static bool Waiting(Army army) => army is
    {
        ProvinceId: -1 or 0, StateMapIndex: -1, Personnel: > 0, Divisions: > 0, Strength: > 0,
        EmbarkedFleetId: < 0, LentById: < 0, BattleId: < 0, FrontLineId: < 0, AssignedWarId: < 0,
        ContractUntilDay: < 0, DirectOrder: false, OrderProvinceId: < 0, OrderStateMapIndex: < 0, RedeployTarget: < 0,
        Route.Count: 0, PlannedRoute.Count: 0, PostBattleWaypoints.Count: 0
    };

    private static bool CanReturn(Campaign c, Nation owner)
    {
        if (c.Fallen.Contains(owner.Id) || LogisticsSystem.Besieged(c, owner.Id)) return false;
        foreach (var war in WarBootstrap.Definitions)
            if (war.OccupiedSubjects.Contains(owner.Tag, StringComparer.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static int HomePost(Campaign c, Nation owner, ReadOnlySpan<int> home)
    {
        List<int> available = null;
        foreach (var p in home)
        {
            if (!OpenForDeployment(c, owner, p)) continue;
            if (p == owner.CapitalProvinceId) return p;
            (available ??= new()).Add(p);
        }
        return available is null ? 0 : Nearest(available, c.ProvinceMap, owner.CapitalLatitude, owner.CapitalLongitude);
    }

    private static bool OwnGround(Campaign c, Nation owner, int p)
    {
        var map = c.ProvinceMap;
        if (p <= 0 || p >= c.ProvinceController.Length) return false;
        if (p > map.ProvinceCount || map.ProvinceToState[p] == 0) return false;
        return map.ProvinceToNation[p] == owner.MapIndex && c.ProvinceController[p] == owner.MapIndex;
    }

    private static bool OpenForDeployment(Campaign c, Nation owner, int p)
    {
        if (!OwnGround(c, owner, p)) return false;
        if (c.ProvinceMap.IsWater(p) || c.DestroyedProvinces.Contains(p)) return false;
        foreach (var b in c.Battles)
            if (!b.Ended && b.ProvinceId == p) return false;
        return true;
    }
}
