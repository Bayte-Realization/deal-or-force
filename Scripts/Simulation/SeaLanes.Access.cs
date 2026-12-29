// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace DealOrForce.Simulation;

// Fleet routing and convoys share both the closure test and the live body of
// water at each harbour. All mutable caches here are accessed under Gate.
public static partial class SeaLanes
{
    // The table is immutable for one sea graph and one set of closures.
    // The holder and all war sides are rechecked every time it is requested.
    private static readonly ConditionalWeakTable<int[], int[]> PortComponents = new();
    private static bool[] _convoyClosures; // Guarded by Gate, never retained by route tables.

    internal static void PrepareSupplyHarbours(Campaign campaign)
    {
        lock (Gate) Prepare(campaign.ProvinceMap, campaign);
    }

    internal static int[] RestrictedHarbours(Campaign campaign, int nationId)
    {
        lock (Gate)
        {
            Prepare(campaign.ProvinceMap, campaign);
            var closed = ClosedPassages(campaign, nationId, _convoyClosures);
            if (closed is null) return null;
            _convoyClosures = closed;
            var parts = Components(closed);
            if (PortComponents.TryGetValue(parts, out var known)) return known;

            var water = new int[_harbourNode.Length];
            Array.Fill(water, -1);
            foreach (int port in _coastal)
            {
                // Use the very same landing rule as a ship, including a harbour
                // whose normal water pixel lies in a closed passage.
                int node = NodeNear(_harbourPixel[port], closed, out _);
                if (node >= 0) water[port] = parts[node];
            }
            PortComponents.Add(parts, water);
            return water;
        }
    }

    private static Dictionary<(ulong, ulong, ulong, ulong), int[]> ComponentsByMask = new();

    /// <summary>
    /// Which body of water each piece belongs to with these passages shut, worked out once
    /// for each set of shut passages the world actually produces - a handful - and kept.
    /// </summary>
    private static int[] Components(bool[] closed)
    {
        // The saved course mask has 62 bits. A live fleet or convoy can meet
        // every passage on the raster, including ones added by a mod.
        Span<ulong> bits = stackalloc ulong[4];
        bits.Clear();
        for (var index = 0; index < closed.Length && index < MappedPassages; index++)
            if (closed[index]) bits[index >> 6] |= 1UL << (index & 63);
        var mask = (bits[0], bits[1], bits[2], bits[3]);
        if ((bits[0] | bits[1] | bits[2] | bits[3]) == 0) return _nodeBasin;
        if (ComponentsByMask.TryGetValue(mask, out var known)) return known;

        var parts = LabelComponents(closed);
        ComponentsByMask[mask] = parts;
        return parts;
    }

    private static int[] LabelComponents(bool[] closed)
    {
        var parts = new int[_nodes];
        Array.Fill(parts, -1);
        var label = 0;
        var queue = new Queue<int>();
        for (var seed = 0; seed < _nodes; seed++)
        {
            if (parts[seed] >= 0) continue;
            parts[seed] = label++;
            if (!NodeOpen(seed, closed)) continue;
            queue.Enqueue(seed);
            MarkConnectedWater(queue, parts, closed);
        }
        return parts;
    }

    private static void MarkConnectedWater(Queue<int> queue, int[] parts, bool[] closed)
    {
        while (queue.TryDequeue(out var node))
        {
            for (var i = _linkStart[node]; i < _linkStart[node + 1]; i++)
            {
                var next = _links[i];
                if (parts[next] >= 0 || !NodeOpen(next, closed)) continue;
                parts[next] = parts[node];
                queue.Enqueue(next);
            }
        }
    }

    private static bool[] ClosedPassages(Campaign campaign, int nationId, bool[] scratch = null)
    {
        var passages = SeaPassageCatalog.All;
        if (campaign is null || passages.Count == 0) return null;
        if (nationId < 0) return null;
        bool[] closed = null;
        var access = new PassageAccess(campaign, nationId);
        for (var index = 0; index < passages.Count && index < _holders.Length; index++)
        {
            if (access.Denied(passages[index], index))
            {
                closed ??= ClearClosures(scratch, passages.Count);
                closed[index] = true;
            }
        }
        return closed;
    }

    // Cache the guest's belligerent status only for this pass over the catalogue.
    private struct PassageAccess(Campaign world, int guest)
    {
        private bool? _atWar;

        internal bool Denied(SeaPassage passage, int index)
        {
            if (!passage.ClosesToEnemies && !passage.ClosesToBelligerents) return false;
            var holder = NavalOperations.HolderOf(world, _holders[index]);
            if (holder is null || holder.Id == guest) return false;
            return DeniedBy(passage, holder.Id);
        }

        private bool DeniedBy(SeaPassage passage, int holder)
        {
            if (passage.ClosesToEnemies && CampaignDiplomacy.AtWar(world, holder, guest)) return true;
            if (!passage.ClosesToBelligerents) return false;
            _atWar ??= AtWarWithAnybody(world, guest);
            return _atWar.Value && !FightsBeside(world, holder, guest);
        }
    }

    private static bool[] ClearClosures(bool[] buffer, int length)
    {
        if (buffer?.Length != length) return new bool[length];
        Array.Clear(buffer);
        return buffer;
    }

    private static bool AtWarWithAnybody(Campaign campaign, int nationId)
    {
        foreach (var war in Warfare.OpenWars(campaign))
            if (!war.Ended && war.Involves(nationId)) return true;
        return false;
    }

    private static bool FightsBeside(Campaign campaign, int holderId, int nationId)
    {
        foreach (var war in Warfare.OpenWars(campaign))
        {
            if (war.Ended || !war.Involves(holderId)) continue;
            if (war.Involves(nationId) && !war.Opposes(holderId, nationId)) return true;
        }
        return false;
    }
}
