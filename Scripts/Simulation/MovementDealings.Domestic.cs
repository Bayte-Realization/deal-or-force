// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class MovementDealings
{
    internal const float PublicFollowing = .05f;
    internal const float RadicalismStep = .01f;

    internal readonly record struct DomesticFollowing(
        Nation Group, ScenarioState Region, float Audience, float Residents, int Regions);

    // Dossiers can be opened between two simulation slices. Count residents in
    // this region only, as the region card does. Never surface covert networks.
    internal static DomesticFollowing StrongestLocal(Campaign world, Nation country, Nation group)
    {
        if (group?.Movement is not { Dissolved: false, Support.Count: > 0 } state || country is null)
            return default;
        DomesticFollowing best = default;
        int count = 0;
        foreach (var region in world.StatesOf(country))
        {
            float support = state.Support.GetValueOrDefault(region.MapIndex);
            if (!(support >= PublicFollowing)) continue;
            count++;
            var residents = MovementReach.ResidentSupport(world, group, region);
            if (best.Region is null || residents > best.Residents ||
                (residents == best.Residents && support > best.Audience))
                best = new(group, region, support, residents, 0);
        }
        return best with { Regions = count };
    }

    internal static List<DomesticFollowing> LocalGroups(Campaign world, Nation country)
    {
        var groups = new List<DomesticFollowing>();
        if (country is null || country.Movement is not null || world.StatesOf(country).Length == 0) return groups;
        foreach (var group in Movements.Active(world))
        {
            var entry = StrongestLocal(world, country, group);
            if (entry.Region is not null) groups.Add(entry);
        }
        groups.Sort(static (a, b) => a.Residents != b.Residents
            ? b.Residents.CompareTo(a.Residents) : a.Group.Id.CompareTo(b.Group.Id));
        return groups;
    }

    private static bool Affected(MovementState state, int index) =>
        state.Support.GetValueOrDefault(index) >= PublicFollowing || state.Infiltrated.ContainsKey(index);

    private static bool HasFollowingIn(Campaign campaign, Nation country, MovementState state)
    {
        if (state.Support.Count == 0 && state.Infiltrated.Count == 0) return false;
        foreach (var region in campaign.StatesOf(country))
            if (Affected(state, region.MapIndex)) return true;
        return false;
    }

    internal static float StabilityAfterResponse(Campaign world, Nation country) =>
        M.Clamp(country.Stability - world.Defines.MovementCrackdownStability, EstateCouncil.Floor(world), .98f);

    private static int ApplyRegionalResponse(Campaign world, Nation country, MovementState state)
    {
        int count = 0;
        foreach (var region in world.StatesOf(country))
        {
            int index = region.MapIndex;
            if (!Affected(state, index)) continue;
            state.Support[index] = state.Support.GetValueOrDefault(index) * world.Defines.MovementCrackdownSupportKept;
            if (state.Infiltrated.TryGetValue(index, out var hidden)) state.Infiltrated[index] = hidden * .3f;
            region.Radicalism = M.Clamp01(region.Radicalism + RadicalismStep);
            count++;
        }
        return count;
    }
}
