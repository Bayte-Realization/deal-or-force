// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using DealOrForce.Simulation.Kernels;
using HarbourPoint = (float Latitude, float Longitude);

namespace DealOrForce.Simulation;

public static partial class LogisticsSystem
{
    // One controller's coastline in the fast path. Without the index, read
    // both tables from the same immutable harbour snapshot and filter by owner.
    private readonly ref struct SupplyPorts
    {
        private readonly ReadOnlySpan<NativeProvinceGraph.SupplyCoast> _owned;
        private readonly int[] _all, _basins;

        internal SupplyPorts(ProvinceTopology map, CoastIndex index, ushort owner)
        {
            if (index is null) _all = SeaLanes.CoastalProvinceArray(map, out _basins);
            else _owned = index.Ports(owner);
        }

        public int Count => _all?.Length ?? _owned.Length;
        public int Province(int i) => _all is null ? _owned[i].Province : _all[i];
        public int Basin(int i, int[] restricted) => restricted?[Province(i)] ??
            (_basins is null ? _owned[i].Basin : _basins[i]);

        public static int BasinAt(ProvinceTopology map, int[] waters, int port) =>
            waters?[port] ?? SeaLanes.HarbourBasin(map, port);

        public static int ArrivalBasin(ProvinceTopology map, int[] waters, int port, out HarbourPoint point) =>
            SeaLanes.TryHarbourPoint(map, port, out point.Latitude, out point.Longitude)
                ? BasinAt(map, waters, port) : -1;
    }

    // A trace belongs to one generation of a worker's scratch board. The
    // second walk starts at sea arrivals and cannot launch another convoy.
    private readonly struct SupplyTrace(Campaign world, Nation country, Scratch board, CoastIndex ports)
    {
        private ushort Owner => (ushort)country.MapIndex;

        internal int[] Trace(bool restrictions)
        {
            int[] waters = restrictions && ports is not null && ports.Ports(Owner).Length > 1
                ? SeaLanes.RestrictedHarbours(world, country.Id) : null;
            if (TryNative(waters)) return waters;

            ExpandFromRoots();
            var coast = new SupplyPorts(world.ProvinceMap, ports, Owner);
            if (coast.Count == 0) return waters;
            NextBasins(board);
            if (MarkDepartureBasins(coast, restrictions && ports is null, ref waters))
                Expand(LandConvoys(coast, waters));
            return waters;
        }

        private bool TryNative(int[] waters)
        {
            if (ports?.Graph is not { } graph) return false;
            NextBasins(board);
            var slots = ports.BasinSlots;
            var endpoints = ports.Ports(Owner);
            if (waters is not null) endpoints = ProjectPorts(board, endpoints, waters, ref slots);
            if (board.OpenBasinStamp.Length < slots)
                Array.Resize(ref board.OpenBasinStamp, slots);
            return graph.TryLogisticsNetwork(world.ProvinceMap, world.ProvinceController, Owner,
                board.CorridorStamp, board.CorridorGen, CollectionsMarshal.AsSpan(board.Roots), endpoints,
                board.OpenBasinStamp, board.OpenBasinGen, board.Reach, board.Generation, board.QueueBuf);
        }

        private static void NextBasins(Scratch scratch)
        {
            if (++scratch.OpenBasinGen != int.MaxValue) return;
            Array.Clear(scratch.OpenBasinStamp);
            scratch.OpenBasinGen = 1;
        }

        private void Add(int province, ref int tail)
        {
            board.Reach[province] = board.Generation;
            board.QueueBuf[tail++] = province;
        }

        private void ExpandFromRoots()
        {
            int tail = 0;
            foreach (var root in board.Roots)
                if (board.Reach[root] != board.Generation) Add(root, ref tail);
            Expand(tail);
        }

        private void Expand(int tail)
        {
            var neighbors = world.ProvinceMap.Neighbors;
            var controls = world.ProvinceController;
            for (int head = 0; head < tail; head++)
                foreach (var next in neighbors[board.QueueBuf[head]])
                    if (board.Reach[next] != board.Generation && Passable(country, controls[next], board))
                        Add(next, ref tail);
        }

        private bool MarkDepartureBasins(SupplyPorts coast, bool checkClosures, ref int[] waters)
        {
            bool found = false;
            for (int i = 0; i < coast.Count; ++i)
            {
                var port = coast.Province(i);
                if (board.Reach[port] != board.Generation || world.ProvinceController[port] != Owner) continue;
                if (checkClosures)
                {
                    waters = SeaLanes.RestrictedHarbours(world, country.Id);
                    checkClosures = false;
                }
                int basin = coast.Basin(i, waters);
                if (basin < 0) continue;
                OpenBasin(basin);
                found = true;
            }
            return found;
        }

        private void OpenBasin(int basin)
        {
            if (basin >= board.OpenBasinStamp.Length)
                Array.Resize(ref board.OpenBasinStamp, Math.Max(basin + 32, board.OpenBasinStamp.Length * 2));
            board.OpenBasinStamp[basin] = board.OpenBasinGen;
        }

        private int LandConvoys(SupplyPorts coast, int[] waters)
        {
            int tail = 0;
            for (int i = 0; i < coast.Count; ++i)
            {
                int port = coast.Province(i);
                if (board.Reach[port] == board.Generation || world.ProvinceController[port] != Owner) continue;
                int basin = coast.Basin(i, waters);
                if ((uint)basin < (uint)board.OpenBasinStamp.Length && board.OpenBasinStamp[basin] == board.OpenBasinGen)
                    Add(port, ref tail);
            }
            return tail;
        }

        // Match the native and managed distance rules. Only a road to a
        // working depot can feed a convoy. Blockades are charged at delivery.
        internal void SupplyBySea(List<Army> armies, int[] waters)
        {
            var map = world.ProvinceMap;
            List<int> departures = null;
            foreach (var army in armies)
            {
                if (!NeedsConvoy(army, out int p)) continue;
                int basin = SupplyPorts.ArrivalBasin(map, waters, p, out var destination);
                if (basin < 0) continue;
                departures ??= LoadDepartures();
                int best = NearestPort(departures, waters, basin, destination);
                if (best >= 0) ApplyConvoy(best, p);
            }
        }

        private void ApplyConvoy(int origin, int destination)
        {
            var bySea = board.Distance[origin] + Math.Max(0, world.Defines.SeaSupplyHops);
            if (board.Stamp[destination] == board.Generation && bySea >= board.Distance[destination]) return;
            board.Stamp[destination] = board.Generation;
            board.Distance[destination] = bySea;
            board.Source[destination] = board.Source[origin];
        }

        private bool NeedsConvoy(Army army, out int p)
        {
            p = army.ProvinceId;
            if (army.EmbarkedFleetId >= 0) return false;
            if (p <= 0 || p >= board.Stamp.Length) return false;
            return world.ProvinceController[p] == Owner &&
                   (board.Stamp[p] != board.Generation || board.Distance[p] > world.Defines.SupplyTraceRange);
        }

        private List<int> LoadDepartures()
        {
            var coast = new SupplyPorts(world.ProvinceMap, ports, Owner);
            board.Ports.Clear();
            for (int i = 0; i < coast.Count; ++i)
            {
                int p = coast.Province(i);
                if (p >= board.Stamp.Length || board.Stamp[p] != board.Generation) continue;
                if (world.ProvinceController[p] != Owner || IsolatedHub(board, board.Source[p])) continue;
                board.Ports.Add(p);
            }
            return board.Ports;
        }

        private int NearestPort(List<int> origins, int[] waters, int basin, HarbourPoint destination)
        {
            var map = world.ProvinceMap;
            int best = -1;
            var shortest = float.MaxValue;
            foreach (int port in origins)
            {
                if (SupplyPorts.BasinAt(map, waters, port) != basin) continue;
                if (!SeaLanes.TryHarbourPoint(map, port, out var lat, out var lon)) continue;
                var distance = NavalOperations.Distance(destination.Latitude, destination.Longitude, lat, lon);
                if (distance >= shortest) continue;
                shortest = distance;
                best = port;
            }
            return best;
        }
    }

    private static bool IsolatedHub(Scratch board, int state) =>
        (uint)state < (uint)board.HubGenByState.Length && board.HubGenByState[state] == board.Generation &&
        (board.HubFlagsByState[state] & 1) != 0;

    private static void CollectStrandedArmies(ProvinceTopology topology, List<Army> armies, Scratch board)
    {
        var suspects = board.BlockedByPassage;
        suspects.Clear();
        foreach (var army in armies)
        {
            int p = army.ProvinceId;
            if (!army.CutOff) continue;
            if (p <= 0 || p > topology.ProvinceCount) continue;
            if (board.Reach[p] != board.Generation) suspects.Add((army, p));
        }
    }

    // Only compare a pocket in a country with closures. Reuse this worker after
    // delivery, without changing stocks or applying another day of hunger.
    private static void CheckSeaIsolation(Campaign campaign, Nation nation, List<Army> armies,
        List<int> territory, Scratch board, Scratch shared, CoastIndex ports, bool insurgent)
    {
        CollectStrandedArmies(campaign.ProvinceMap, armies, board);
        var suspects = board.BlockedByPassage;
        if (suspects.Count == 0) return;
        // If every controlled harbour was already reached, reopening a sea
        // passage cannot add another entry point. Keep ordinary land pockets cheap.
        if (!HasUnreachedHarbour(campaign, nation, board, ports))
        {
            suspects.Clear();
            return;
        }
        int open = NextGeneration(board);
        new SupplyTrace(campaign, nation, board, ports).Trace(restrictions: false);
        bool staged = false;
        foreach (var entry in suspects)
        {
            if (board.Reach[entry.Province] != open) continue;
            if (!staged)
            {
                StageDepots(campaign, nation, armies, territory, board, shared, ports, insurgent, null);
                staged = true;
            }
            RecordPassageBlock(board, shared, entry, open);
        }
        suspects.Clear();
    }

    private static void RecordPassageBlock(Scratch board, Scratch shared, (Army Army, int Province) entry, int open)
    {
        if (board.Stamp[entry.Province] != open) return;
        if (IsolatedHub(board, board.Source[entry.Province])) return;
        lock (shared.BlockedByPassage) shared.BlockedByPassage.Add(entry);
    }

    private static bool HasUnreachedHarbour(Campaign campaign, Nation nation, Scratch board, CoastIndex ports)
    {
        var coast = new SupplyPorts(campaign.ProvinceMap, ports, (ushort)nation.MapIndex);
        for (int i = 0; i < coast.Count; ++i)
        {
            int p = coast.Province(i);
            if (campaign.ProvinceController[p] == nation.MapIndex && board.Reach[p] != board.Generation) return true;
        }
        return false;
    }

    private static ReadOnlySpan<NativeProvinceGraph.SupplyCoast> ProjectPorts(Scratch board,
        ReadOnlySpan<NativeProvinceGraph.SupplyCoast> ports, int[] waters, scoped ref int slots)
    {
        if (board.RoutedPorts.Length < ports.Length)
            Array.Resize(ref board.RoutedPorts, ports.Length);
        for (int i = 0; i < ports.Length; i++)
        {
            int province = ports[i].Province;
            int water = waters[province];
            slots = Math.Max(slots, water + 1);
            board.RoutedPorts[i] = new(province, water);
        }
        return board.RoutedPorts.AsSpan(0, ports.Length);
    }
}
