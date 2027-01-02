// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

public static partial class BorderFronts
{
    // The per-worker table is also the wire format of DofWholeFront. Zero means neutral.
    private enum FrontRole : byte { Neutral, Friendly, Hostile }
    [ThreadStatic] private static HashSet<int> _wholeFrontEnemies;
    [ThreadStatic] private static byte[] _wholeFrontSides;

    /// <summary>Friendly land provinces touching an enemy in any active war, in province order.</summary>
    public static HashSet<int> WholeFront(Campaign campaign, int nationId)
    {
        var result = new HashSet<int>();
        FillWholeFront(campaign, nationId, result);
        return result;
    }

    private static void FillWholeFront(Campaign campaign, int nationId, HashSet<int> result)
    {
        result.Clear();
        var map = campaign.ProvinceMap;
        var own = campaign.NationById(nationId);
        if (map is null || own is null) return;
        var enemies = _wholeFrontEnemies ??= new HashSet<int>();
        FillEnemies(campaign, nationId, enemies);
        if (enemies.Count == 0) return;
        var sides = FrontSides(campaign, own, enemies);
        var controllers = campaign.ProvinceController ?? map.ProvinceToNation;
        if (!NativeProvinceGraph.TryWholeFront(map, controllers, sides, result))
            CollectWholeFront(map, controllers, sides, result);
    }

    // Only actual co-belligerents can hold the front. Passage and overlord
    // status do not qualify. Across conflicting wars the hostile side wins.
    private static byte[] FrontSides(Campaign campaign, Nation own, HashSet<int> enemies)
    {
        var sides = ResetSides(campaign);
        MarkAllies(campaign, own, sides);
        foreach (var id in enemies) sides.Mark(campaign.NationById(id), FrontRole.Hostile);
        sides.Mark(own, FrontRole.Friendly);
        return sides.Roles;
    }

    private static FrontTable ResetSides(Campaign campaign)
    {
        var largest = 0;
        foreach (var nation in campaign.Nations) largest = Math.Max(largest, nation.MapIndex);
        var length = Math.Min(largest, ushort.MaxValue) + 1;
        if (_wholeFrontSides is null || _wholeFrontSides.Length < length)
            _wholeFrontSides = new byte[length];
        else
            Array.Clear(_wholeFrontSides);
        return new FrontTable(_wholeFrontSides);
    }

    private static void MarkAllies(Campaign campaign, Nation own, FrontTable sides)
    {
        var wars = Warfare.LiveWars(campaign);
        for (int i = 0; i < wars.Count; i++)
        {
            var war = wars[i];
            if (war.Ended || !war.Involves(own.Id)) continue;
            foreach (var id in war.Side(war.IsAttacking(own.Id)))
                sides.Mark(campaign.NationById(id), FrontRole.Friendly);
        }
    }

    private readonly record struct FrontTable(byte[] Roles)
    {
        internal void Mark(Nation nation, FrontRole role)
        {
            if (nation is { MapIndex: > 0 } && nation.MapIndex < Roles.Length)
                Roles[nation.MapIndex] = (byte)role;
        }

        internal FrontRole Role(ushort owner) =>
            owner > 0 && owner < Roles.Length ? (FrontRole)Roles[owner] : FrontRole.Neutral;
    }

    internal static void CollectWholeFront(ProvinceTopology map, ushort[] control, byte[] sides, HashSet<int> result)
    {
        var front = new FrontTable(sides);
        for (var p = 1; p <= map.ProvinceCount; p++)
        {
            if (front.Role(control[p]) != FrontRole.Friendly || map.IsWater(p)) continue;
            if (TouchesHostile(map, control, front, p)) result.Add(p);
        }
    }

    private static bool TouchesHostile(ProvinceTopology map, ushort[] control, FrontTable front, int province)
    {
        foreach (int n in map.Neighbors[province])
            if (front.Role(control[n]) == FrontRole.Hostile && !map.IsWater(n)) return true;
        return false;
    }
}
