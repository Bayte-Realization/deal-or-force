// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class LostLands
{
    /// <summary>Whether this claimant's title alone warrants ending a partnership.
    /// The map, ownership, ordinary title checks and the memory of a seizure are unchanged.</summary>
    internal static bool HasAllianceDispute(Campaign campaign, Nation claimant, Nation holder) =>
        HasClaimedLand(campaign, claimant, holder, includeEmptyHomeland: false, alliance: true);

    // RepartitionWorld can assign a few cells of a region to a different owner before
    // either country is seen. The title then comes solely from the original region ID.
    private static bool IsOpeningFragment(Campaign c, Nation claimant, Nation holder, ScenarioState s, List<int> home)
    {
        if (s.ParentMapIndex <= 0 || !c.Defines.BorderShapeIgnoresDrawnBorders || c.ProvinceMap is null) return false;
        // Without homeland memory, any surviving title was named explicitly.
        if (home is null || home.Contains(s.MapIndex) ||
            TerritorialClaims.TitleWithHomelands(claimant, s, null) != TerritorialTitle.None) return false;
        if (c.StateByMapIndex(s.ParentMapIndex)?.NationMapIndex != claimant.MapIndex ||
            c.Homelands.GetValueOrDefault(holder.Id)?.Contains(s.MapIndex) != true) return false;

        if (s.OwnerSinceDay >= 0 || (s.TrackedOwnerMapIndex != 0 && s.TrackedOwnerMapIndex != holder.MapIndex) ||
            RevoltRecovery.DaysLeft(c, holder, s) > 0) return false;
        if (CampaignDiplomacy.Peek(c, claimant.Id, holder.Id)?.StructuralTension > 0 ||
            CampaignDiplomacy.AtWar(c, claimant.Id, holder.Id)) return false;
        if (s.MapIndex == holder.CapitalStateMapIndex || s.MapIndex == claimant.CapitalStateMapIndex ||
            s.Buildings.GetValueOrDefault(BuildingKind.Port) > 0 || s.Buildings.GetValueOrDefault(BuildingKind.Shipyard) > 0 ||
            LandArrangementSystem.Covering(c, s.MapIndex) != null) return false;

        return SmallOriginalBorder(c, claimant, holder, s.MapIndex);
    }

    private static bool SmallOriginalBorder(Campaign c, Nation claimant, Nation holder, int region)
    {
        // Match HealBorderSlivers' upper bounds, while requiring the whole piece
        // to be on the holder's side of this scenario's original border.
        var ours = ScenarioWorld.BookmarkProvinces(c, claimant.Tag);
        var theirs = ScenarioWorld.BookmarkProvinces(c, holder.Tag);
        if (ours.Length <= 4 || theirs.Length <= 4) return false;

        var map = c.ProvinceMap;
        var count = 0;
        var hasLandBorder = false;
        foreach (var p in map.ProvincesOfState(region))
        {
            if (map.IsWater(p)) continue;
            if (++count > 2 || map.ProvinceToNation[p] != holder.MapIndex ||
                Array.IndexOf(theirs, p) < 0 || Array.IndexOf(ours, p) >= 0) return false;
            if (p == claimant.CapitalProvinceId || p == holder.CapitalProvinceId ||
                map.Neighbors[p].Length > map.LandNeighbors[p].Length || CityCatalog.CityIn(map, p) != null) return false;
            var center = map.CenterOf(p);
            if (TerritorialTopology.IsProtectedRealWorldExclave(center.Latitude, center.Longitude)) return false;
            foreach (var next in map.LandNeighbors[p])
                if (!map.IsWater(next) && map.ProvinceToState[next] != region) hasLandBorder = true;
        }
        return hasLandBorder;
    }

    private static bool MaterialLoss(Campaign c, Nation claimant, Nation holder, double people)
    {
        // Escalation.QuarrelFacts uses this same lost-land contribution before
        // treaty and distance modifiers. Only a potential exception needs the reverse weight.
        var scale = c.Defines.TensionFromLostLand;
        if (scale <= 0f) return true;
        var weight = WeightOfPopulation(c, claimant, holder, people) + Weight(c, holder, claimant);
        var contribution = weight * scale;
        return !float.IsFinite(contribution) || contribution > 0.01f;
    }
}
