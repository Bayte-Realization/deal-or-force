// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

public static partial class LogisticsSystem
{
    // One campaign, one uninterrupted part of the trace. The three chains in
    // each row refer to living subjects, current wars and possible transit hosts.
    // These are candidates only. Diplomatic decisions still belong to MilitaryAccess.
    private sealed class CorridorIndex
    {
        private struct Row
        {
            public int Host, Subjects, Wars, Grants;
        }

        private Row[] _rows = Array.Empty<Row>();
        private readonly List<(int Next, int Value)> _links = new();
        private readonly List<(int Guest, int Host)> _grants = new();
        private List<Nation> _living;
        private IReadOnlyList<StrategicWar> _wars;
        private int _count;

        // One-based links leave zero as the empty list, including for nation zero.
        private void Link(ref int head, int value)
        {
            _links.Add((head, value));
            head = _links.Count;
        }

        private int Next(ref int cursor)
        {
            var link = _links[cursor - 1];
            cursor = link.Next;
            return link.Value;
        }

        public void Prepare(Campaign campaign, List<Nation> living)
        {
            _count = 0;
            int count = campaign.Nations.Count;
            if (count > ushort.MaxValue + 1) return;
            if (_rows.Length < count) _rows = new Row[Math.Max(count, _rows.Length + 256)];
            else Array.Clear(_rows, 0, count);
            _links.Clear();
            _living = living;
            for (int i = 0; i < living.Count; i++)
            {
                var host = living[i];
                if ((uint)host.Id >= (uint)count || _rows[host.Id].Host != 0) return;
                _rows[host.Id].Host = i + 1;
                if (host.IsSubject && (uint)host.OverlordId < (uint)count)
                    Link(ref _rows[host.OverlordId].Subjects, i);
            }
            _wars = Warfare.LiveWars(campaign);
            for (int i = 0; i < _wars.Count; i++)
            {
                var war = _wars[i];
                if (war.Ended) continue;
                if (war.AttackerId < 0 || war.DefenderId < 0) return;
                foreach (int id in war.Side(true))
                    if ((uint)id < (uint)count) Link(ref _rows[id].Wars, i);
                foreach (int id in war.Side(false))
                    if ((uint)id < (uint)count) Link(ref _rows[id].Wars, i);
            }
            if (_wars.Count > 0) IndexGrants(count);
            _count = count;
        }

        private void IndexGrants(int count)
        {
            _grants.Clear();
            DiplomaticRelation.PossiblePassagePairs(_grants);
            foreach (var (guest, host) in _grants)
            {
                if ((uint)guest >= (uint)count || (uint)host >= (uint)count ||
                    _rows[guest].Wars == 0 || _rows[host].Host == 0 || host == guest) continue;
                Link(ref _rows[guest].Grants, _rows[host].Host - 1);
            }
        }

        public bool TryCollect(Campaign campaign, Nation nation, Scratch board)
        {
            int guest = nation.Id;
            if ((uint)guest >= (uint)_count) return false;
            var row = _rows[guest]; // Only this worker's copy advances through the chains.
            board.Belligerent = row.Wars != 0;
            int parent = nation.OverlordId;
            if (nation.IsSubject && (uint)parent < (uint)_count && _rows[parent].Host != 0)
                AddFriendly(campaign, guest, _living[_rows[parent].Host - 1], board);
            while (row.Subjects != 0)
                AddFriendly(campaign, guest, _living[Next(ref row.Subjects)], board);
            while (row.Wars != 0)
                AddAllies(campaign, guest, _wars[Next(ref row.Wars)], board);
            while (row.Grants != 0)
            {
                var host = _living[Next(ref row.Grants)];
                if (MilitaryAccess.Granted(campaign, guest, host.Id))
                    AddFriendly(campaign, guest, host, board);
            }
            return true;
        }
    }

    private static void MarkCorridor(Scratch board, int map)
    {
        if (map <= 0) return;
        if (map >= board.CorridorStamp.Length) board.EnsureMapStampCapacity(map);
        board.CorridorStamp[map] = board.CorridorGen;
    }

    private static void AddFriendly(Campaign campaign, int guest, Nation host, Scratch board)
    {
        if (host.Id != guest && !MilitaryAccess.Hostile(campaign, guest, host.Id))
            MarkCorridor(board, host.MapIndex);
    }

    private static void AddAllies(Campaign campaign, int guest, StrategicWar war, Scratch board)
    {
        // Coalition partners do not need an individual grant or a living population.
        foreach (var id in war.Side(war.IsAttacking(guest)))
            if (id != guest && campaign.NationById(id) is { } friend) MarkCorridor(board, friend.MapIndex);
    }

    private static void CollectCorridors(Campaign campaign, Nation nation, Scratch board, Scratch shared)
    {
        if (++board.CorridorGen == int.MaxValue) { Array.Clear(board.CorridorStamp); board.CorridorGen = 1; }
        if (shared.Corridors.TryCollect(campaign, nation, board)) return;

        // Preserve the full scan for irregular IDs, duplicate hosts and oversized rosters.
        int guest = nation.Id;
        foreach (var host in shared.LivingNations)
            if (host.AnswersTo(guest) || nation.AnswersTo(host.Id)) AddFriendly(campaign, guest, host, board);

        bool atWar = false;
        var wars = Warfare.LiveWars(campaign);
        for (int i = 0; i < wars.Count; i++)
        {
            var war = wars[i];
            if (war.Ended || !war.Involves(guest)) continue;
            atWar = true;
            AddAllies(campaign, guest, war, board);
        }
        board.Belligerent = atWar;
        if (!atWar) return;
        foreach (var host in shared.LivingNations)
            if (host.Id != guest && MilitaryAccess.Granted(campaign, guest, host.Id))
                AddFriendly(campaign, guest, host, board);
    }

    private static bool Passable(Nation nation, ushort controller, Scratch board) =>
        controller == nation.MapIndex ||
        (controller != 0 && controller < board.CorridorStamp.Length && board.CorridorStamp[controller] == board.CorridorGen);

    // Group the current harbours once per uninterrupted trace. No worker
    // sees writes to these buffers, and no grouping survives a yield.
    private sealed class CoastIndex
    {
        private readonly int[] _starts = new int[ushort.MaxValue + 2];
        private NativeProvinceGraph.SupplyCoast[] _ports = Array.Empty<NativeProvinceGraph.SupplyCoast>();
        private ProvinceTopology _map;
        private ushort[] _controllers;
        private int _highest;
        public int Count => _starts[_highest + 1];
        public int BasinSlots;
        public NativeProvinceGraph Graph;

        public bool Prepare(ProvinceTopology map, ushort[] controllers, NativeProvinceGraph graph)
        {
            _map = map;
            _controllers = controllers;
            Graph = graph;
            var coasts = SeaLanes.CoastalProvinceArray(map, out var basins);
            if (_ports.Length < coasts.Length) _ports = new NativeProvinceGraph.SupplyCoast[coasts.Length];
            return NativeProvinceGraph.TryLogisticsCoasts(controllers, coasts, basins, _starts, _ports,
                out _highest, out BasinSlots);
        }

        public bool Matches(ProvinceTopology map, ushort[] controllers)
            => ReferenceEquals(_map, map) && ReferenceEquals(_controllers, controllers);

        public ReadOnlySpan<NativeProvinceGraph.SupplyCoast> Ports(ushort code)
            => code > _highest ? default : _ports.AsSpan(_starts[code], _starts[code + 1] - _starts[code]);
    }

    private static CoastIndex PrepareCoasts(Scratch shared, ProvinceTopology map, ushort[] controllers)
    {
        if (!NativeKernelsLoader.EnableLogisticsCoasts || !NativeKernelsLoader.EnableWartimeGraphDefault ||
            !NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapLogisticsTrace) ||
            map is null || controllers is null) return null;

        // The grouped coast table is useful even without a native graph.
        // The optional BFS reads the same live stamps as the managed walk.
        var start = KernelTelemetry.Begin();
        var graph = NativeKernelsLoader.EnableLogisticsTrace ? NativeProvinceGraph.ForMap(map) : null;
        var index = shared.CoastScratch ??= new CoastIndex();
        var ready = index.Prepare(map, controllers, graph);
        if (ready) KernelTelemetry.RecordSuccess(KernelId.LogisticsCoasts, start, index.Count);
        else KernelTelemetry.RecordFallback(KernelId.LogisticsCoasts, KernelFallbackReason.InvalidArgs, start);
        return ready ? index : null;
    }
}
