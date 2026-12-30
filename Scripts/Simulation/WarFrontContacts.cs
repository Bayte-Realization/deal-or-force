// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class Warfare
{
    private readonly record struct FrontEdge(int Owner, int Other, int Province, int Neighbour);

    // One border can figure in several settlements. The first live war in
    // record order owns the staff work, as in WarBetween and FindWarAgainstController.
    private readonly record struct FrontContact(StrategicWar War, int AttackerMap)
    {
        public void Draw(FrontEdge edge)
        {
            bool attacking = edge.Owner == AttackerMap;
            War.AttackerFront.Add(attacking ? edge.Province : edge.Neighbour);
            War.DefenderFront.Add(attacking ? edge.Neighbour : edge.Province);
        }
    }

    private sealed class FrontContacts
    {
        private readonly Dictionary<long, FrontContact> _first = new();
        private readonly Dictionary<long, List<FrontContact>> _others = new();
        private readonly Dictionary<StrategicWar, Sectors> _shared = new();
        private List<StrategicWar> _active;
        private int _revision;
        private int _count;
        public bool[] Belligerents = Array.Empty<bool>();
        public bool Empty => _first.Count == 0;

        public void Build(Campaign c)
        {
            _active = c.ActiveWarsList;
            _revision = c.WarRevision;
            _count = c.Wars.Count;
            _first.Clear();
            _others.Clear();
            _shared.Clear();
            // Sparse breakaway and mod indices are unrelated to country count.
            ResetBelligerents(c);
            foreach (var war in _active) Register(c, war);
        }

        private void ResetBelligerents(Campaign c)
        {
            int largest = 0;
            foreach (var n in c.ActiveNations) largest = Math.Max(largest, n.MapIndex);
            if (Belligerents.Length <= largest) Belligerents = new bool[largest + 1];
            else Array.Clear(Belligerents);
        }

        private void Register(Campaign c, StrategicWar war)
        {
            foreach (int id in war.Side(true))
            {
                if (c.NationById(id) is not { } attacker) continue;
                RegisterOpponents(c, new FrontContact(war, attacker.MapIndex));
            }
        }

        private void RegisterOpponents(Campaign c, FrontContact row)
        {
            Mark(row.AttackerMap);
            foreach (int opposite in row.War.Side(false))
                if (c.NationById(opposite) is { } defender) RegisterPair(row, defender.MapIndex);
        }

        private void Mark(int mapIndex)
        {
            if ((uint)mapIndex < (uint)Belligerents.Length) Belligerents[mapIndex] = true;
        }

        private void RegisterPair(FrontContact row, int defender)
        {
            Mark(defender);
            long pair = PairKey(row.AttackerMap, defender);
            if (_first.TryAdd(pair, row) || _first[pair].War == row.War) return;
            if (!_others.TryGetValue(pair, out var additional)) _others[pair] = additional = new();
            additional.Add(row);
            if (!_shared.ContainsKey(row.War)) _shared[row.War] = new();
        }

        public void Draw(FrontEdge edge)
        {
            long pair = PairKey(edge.Owner, edge.Other);
            if (!_first.TryGetValue(pair, out var contact)) return;
            contact.Draw(edge);
            if (!_others.TryGetValue(pair, out var additional)) return;
            foreach (var row in additional) row.Draw(edge);
        }

        // A loaded game has saved fronts but no transient contact index. Rebuild
        // membership only, leaving the saved fronts and review clocks untouched.
        private bool Stale(Campaign c, StrategicWar war) =>
            _active is null || _revision != c.WarRevision || _count != c.Wars.Count ||
            _shared.ContainsKey(war) && !ReferenceEquals(_active, c.ActiveWarsList);

        public HashSet<int> Posts(Campaign c, StrategicWar war, int nation, HashSet<int> front)
        {
            if (Stale(c, war)) Build(c);
            if (!_shared.TryGetValue(war, out var sectors)) return front;
            if (sectors.Revision != c.MapRevision)
            {
                Filter(c, war, war.AttackerFront, sectors.Attacker);
                Filter(c, war, war.DefenderFront, sectors.Defender);
                sectors.Revision = c.MapRevision;
            }
            return war.IsAttacking(nation) ? sectors.Attacker : sectors.Defender;
        }

        private void Filter(Campaign c, StrategicWar war, HashSet<int> front, HashSet<int> posts)
        {
            posts.Clear();
            var map = c.ProvinceMap;
            var controllers = c.ProvinceController ?? map.ProvinceToNation;
            foreach (int province in front)
                if (OnLand(map, province) && OwnsEdge(map, controllers, war, province)) posts.Add(province);
        }

        private static bool OnLand(ProvinceTopology map, int province) =>
            province > 0 && province <= map.ProvinceCount && !map.IsWater(province);

        // A junction can face two different enemies. Keep the post if even one
        // distinct edge still needs this war's staff.
        private bool OwnsEdge(ProvinceTopology map, ushort[] controllers, StrategicWar war, int province)
        {
            int owner = controllers[province];
            foreach (int next in map.Neighbors[province])
            {
                if (map.IsWater(next)) continue;
                long key = PairKey(owner, controllers[next]);
                if (_first.TryGetValue(key, out var first) && first.War == war) return true;
            }
            return false;
        }

        private sealed class Sectors
        {
            public int Revision = int.MinValue;
            public readonly HashSet<int> Attacker = new(), Defender = new();
        }
    }

    internal static HashSet<int> PostingFront(Campaign c, StrategicWar war, int nation)
    {
        var front = war.FriendlyFrontSet(nation);
        if (front.Count == 0) return front;
        if (c.Wars.Count < 2 || c.ProvinceMap is null) return front;
        return LiveBoardFor(c).Contacts.Posts(c, war, nation, front);
    }

    internal static HashSet<int> OrderFront(Campaign c, StrategicWar war, int nation)
    {
        var full = war.FriendlyFrontSet(nation);
        var staff = PostingFront(c, war, nation);
        if (ReferenceEquals(full, staff)) return full;
        return Delegation.RunByAi(c.NationById(nation), Delegation.Command) ? staff : full;
    }
}
