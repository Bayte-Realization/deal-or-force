// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>A majority freezes the line in a region. The original owner keeps its title.</summary>
internal static class ArmisticeLine
{
    internal static IEnumerable<(int Region, int Owner, int Holder)> Read(Campaign c, StrategicWar war)
    {
        if (c?.ProvinceMap is not { } map || c.ProvinceController is null || war is null) yield break;
        var regions = new SortedSet<int>();
        foreach (var p in war.OriginalController.Keys)
            if (p > 0 && p <= map.ProvinceCount && !map.IsWater(p))
                regions.Add(map.ProvinceToState[p]);

        var counts = new Dictionary<ushort, int>();
        foreach (var region in regions)
        {
            if (c.StateByMapIndex(region) is not { } state || LandArrangementSystem.Covering(c, region) is not null)
                continue;
            var owner = c.NationByMapIndex(state.NationMapIndex);
            if (owner is null) continue;
            var flag = Majority(c, region, counts);
            if (flag == 0 || flag == owner.MapIndex) continue;
            var holder = c.NationByMapIndex(flag);
            if (holder is { Movement: null } && war.Opposes(holder.Id, owner.Id))
                yield return (region, owner.Id, holder.Id);
        }
    }

    private static int Majority(Campaign c, int region, Dictionary<ushort, int> counts)
    {
        counts.Clear();
        var total = 0;
        var map = c.ProvinceMap;
        foreach (var p in map.ProvincesOfState(region))
        {
            if (map.IsWater(p)) continue;
            total++;
            var flag = c.ProvinceController[p];
            counts[flag] = counts.GetValueOrDefault(flag) + 1;
        }
        foreach (var (flag, count) in counts)
            if (count * 2 > total) return flag;
        return 0;
    }
}
