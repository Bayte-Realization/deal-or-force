using System;
using System.Collections;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

public static partial class AiStatecraft
{
    // A worker can still be reading yesterday's snapshot when another scan
    // opens. Each result owns its ids and pair bits, never the build scratch.
    internal sealed class SeaZonePairs : IReadOnlyCollection<long>
    {
        internal static readonly SeaZonePairs Empty = new(Array.Empty<int>(), 0);
        private readonly int[] _ids;
        private readonly ushort[] _dense;
        private readonly HashSet<long> _sparse;
        internal readonly ulong[] Bits;
        internal bool Projected { get; private set; }
        public int Count { get; private set; }

        internal SeaZonePairs(int[] countries, int count)
        {
            _ids = countries.AsSpan(0, count).ToArray();
            _dense = CountrySlots(_ids);
            if (_dense is not null) Bits = new ulong[(count * count + 63) / 64];
            else _sparse = new HashSet<long>(PairKeyComparer.Instance);
        }

        private static ushort[] CountrySlots(int[] ids)
        {
            if (ids.Length > 2048) return null;
            int max = -1;
            foreach (int id in ids)
            {
                if ((uint)id > ushort.MaxValue) return null;
                max = Math.Max(id, max);
            }
            var slots = new ushort[max + 1];
            for (int i = 0; i < ids.Length; i++)
            {
                if (slots[ids[i]] != 0) return null;
                slots[ids[i]] = (ushort)(i + 1);
            }
            return slots;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void Add(int a, int b)
        {
            if (Bits is null) { _sparse.Add(WeeklyPairKey(_ids[a], _ids[b])); return; }
            int at = Math.Min(a, b) * _ids.Length + Math.Max(a, b);
            Bits[at >> 6] |= 1UL << (at & 63);
        }

        internal void Complete(bool projected)
        {
            Projected = projected;
            if (Bits is null) { Count = _sparse.Count; return; }
            int total = 0;
            foreach (ulong word in Bits) total += BitOperations.PopCount(word);
            Count = total;
        }

        public bool Contains(long key)
        {
            if (Bits is null) return _sparse.Contains(key);
            int a = (int)(key >> 32), b = (int)key;
            if (a >= b) return false;
            if ((uint)a >= (uint)_dense.Length || (uint)b >= (uint)_dense.Length) return false;
            int first = _dense[a] - 1, second = _dense[b] - 1;
            if (first < 0 || second < 0) return false;
            int at = Math.Min(first, second) * _ids.Length + Math.Max(first, second);
            return (Bits[at >> 6] & (1UL << (at & 63))) != 0;
        }

        public bool SetEquals(IEnumerable<long> other) =>
            new HashSet<long>(other, PairKeyComparer.Instance).SetEquals(this);

        public IEnumerator<long> GetEnumerator()
        {
            if (_sparse is not null) return _sparse.GetEnumerator();
            return DensePairs();
        }

        private IEnumerator<long> DensePairs()
        {
            for (int i = 0; i < Bits.Length; i++)
                for (ulong word = Bits[i]; word != 0; word &= word - 1)
                {
                    int at = i * 64 + BitOperations.TrailingZeroCount(word);
                    yield return WeeklyPairKey(_ids[at / _ids.Length], _ids[at % _ids.Length]);
                }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static SeaZonePairs RefreshSeaZoneNeighbors(Campaign campaign, DiplomaticLodState state, float seaThreshold)
    {
        var graph = HarbourGraph(campaign, seaThreshold);
        if (graph is null || graph.HarbourCount < 2)
        {
            state.PrevSeaGraph = graph;
            state.PrevHarbourNationIds = null;
            return SeaZonePairs.Empty;
        }

        long start = KernelTelemetry.Begin();
        if (!ReadPortControllers(campaign, state, graph, out int liveCount)) return state.SeaZoneNeighbors;

        var pairs = SeaZonePairs.Empty;
        if (liveCount >= 2)
        {
            pairs = new SeaZonePairs(state.DenseNationIds, liveCount);
            bool projected = state.Zones.TryProject(graph.Compact, state.CurHarbourDense, liveCount, pairs.Bits, start);
            if (!projected) new ManagedSeaProjection(state, graph.Cells.Length, pairs).Build(graph);
            pairs.Complete(projected);
        }

        (state.CurHarbourNationIds, state.PrevHarbourNationIds) =
            (state.PrevHarbourNationIds, state.CurHarbourNationIds);
        state.PrevSeaGraph = graph;
        return pairs;
    }

    private static StaticSeaGraph HarbourGraph(Campaign c, float threshold)
    {
        var map = c.ProvinceMap;
        if (c.ProvinceController is null) return null;
        if (map is not { Width: > 1, Height: > 1, ProvinceCount: > 0, CellToProvince.Length: > 1 }) return null;
        var harbours = SeaLanes.Harbours(map);
        return harbours.Province.Length == 0 ? null : GetStaticSeaGraph(harbours, threshold);
    }

    private static void PrepareHarbourSlots(DiplomaticLodState state, int ports, int countries)
    {
        if (state.CurHarbourNationIds?.Length != ports) state.CurHarbourNationIds = new int[ports];
        if (state.CurHarbourDense?.Length != ports) state.CurHarbourDense = new int[ports];
        int maxOwners = Math.Min(ports, countries);
        if (state.DenseNationIds.Length < maxOwners) state.DenseNationIds = new int[maxOwners + 64];
        state.MapToDense.Clear();
    }

    // Only actual port controllers need a slot. Resolve each sparse code
    // once, including codes with no surviving owner.
    private static bool ReadPortControllers(Campaign c, DiplomaticLodState state,
        StaticSeaGraph graph, out int count)
    {
        var controllers = c.ProvinceController;
        var previous = state.PrevHarbourNationIds;
        bool changed = state.SeaZoneNeighbors is null || !ReferenceEquals(state.PrevSeaGraph, graph) ||
                       previous?.Length != graph.HarbourCount;
        var byMap = c.NationsByMapIndex();
        PrepareHarbourSlots(state, graph.HarbourCount, byMap.Count);
        count = 0;
        for (int i = 0; i < graph.HarbourCount; i++)
        {
            int province = graph.Provinces[i];
            int code = province > 0 && province < controllers.Length ? controllers[province] : 0;
            int dense = ControllerSlot(state, byMap, code, ref count);
            int nation = dense < 0 ? -1 : state.DenseNationIds[dense];
            state.CurHarbourDense[i] = dense;
            state.CurHarbourNationIds[i] = nation;
            if (!changed && previous[i] != nation) changed = true;
        }
        return changed;
    }

    private static int ControllerSlot(DiplomaticLodState state, Dictionary<int, Nation> byMap, int code, ref int count)
    {
        if (code == 0) return -1;
        if (state.MapToDense.TryGetValue(code, out int dense)) return dense;
        dense = -1;
        if (byMap.TryGetValue(code, out var owner) && owner.Population > 0)
        {
            dense = count++;
            state.DenseNationIds[dense] = owner.Id;
        }
        state.MapToDense.Add(code, dense);
        return dense;
    }

    // Old libraries and sparse mod graphs use the same cell geometry with
    // an ordinary walk over distinct controllers. No scratch arrays escape.
    private readonly struct ManagedSeaProjection
    {
        private readonly SeaZonePairs _pairs;
        private readonly int[] _ports, _starts, _owners;

        internal ManagedSeaProjection(DiplomaticLodState state, int cells, SeaZonePairs pairs)
        {
            _pairs = pairs;
            _ports = state.CurHarbourDense;
            if (state.CellOwnerStart.Length <= cells) state.CellOwnerStart = new int[cells + 1];
            if (state.CellOwners.Length < _ports.Length) state.CellOwners = new int[_ports.Length];
            _starts = state.CellOwnerStart;
            _owners = state.CellOwners;
        }

        internal void Build(StaticSeaGraph graph)
        {
            CollectOwners(graph.Cells);
            if (graph.Compact is { } compact)
            {
                ProjectCompleteCells(compact);
                foreach (uint link in compact.Boundary)
                    Boundary((int)(link >> 16), (int)(link & 65535));
                return;
            }
            ProjectSparse(graph);
        }

        private void ProjectSparse(StaticSeaGraph graph)
        {
            for (int block = 0; block < graph.Interior.BlockCount; block++)
                foreach (var (a, b) in graph.Interior.Block(block)) Connect(a, b);
            for (int block = 0; block < graph.Boundary.BlockCount; block++)
                foreach (var (a, b) in graph.Boundary.Block(block)) Boundary(a, b);
        }

        private void CollectOwners(StaticSeaCell[] cells)
        {
            int write = 0;
            for (int i = 0; i < cells.Length; i++)
            {
                _starts[i] = write;
                ref readonly var cell = ref cells[i];
                for (int p = cell.HarbourStart; p < cell.HarbourEnd; p++)
                    AddOwner(_ports[p], _starts[i], ref write);
                if (cell.SelfAllConnected) ConnectInside(_starts[i], write);
            }
            _starts[cells.Length] = write;
        }

        private void AddOwner(int owner, int start, ref int write)
        {
            if (owner < 0) return;
            for (int i = start; i < write; i++)
                if (_owners[i] == owner) return;
            _owners[write++] = owner;
        }

        private void ConnectInside(int start, int end)
        {
            for (int i = start; i < end; i++)
                for (int j = i + 1; j < end; j++) _pairs.Add(_owners[i], _owners[j]);
        }

        private void ProjectCompleteCells(NativeOpinionSeaZones.Graph compact)
        {
            for (int index = 0; index < compact.Interior.Length; index++)
            {
                ulong word = compact.Interior[index];
                if (word == 0) continue;
                ConnectDestinations(index / compact.Stride, index % compact.Stride * 64, word);
            }
        }

        private void ConnectDestinations(int left, int firstCell, ulong word)
        {
            for (; word != 0; word &= word - 1)
            {
                int right = firstCell + BitOperations.TrailingZeroCount(word);
                if (left != right) Connect(left, right);
            }
        }

        private void Connect(int first, int second)
        {
            int end = _starts[first + 1], otherEnd = _starts[second + 1];
            for (int i = _starts[first]; i < end; i++)
                for (int j = _starts[second]; j < otherEnd; j++)
                    if (_owners[i] != _owners[j]) _pairs.Add(_owners[i], _owners[j]);
        }

        private void Boundary(int first, int second)
        {
            int a = _ports[first], b = _ports[second];
            if (a < 0 || b < 0) return;
            if (a != b) _pairs.Add(a, b);
        }
    }
}
