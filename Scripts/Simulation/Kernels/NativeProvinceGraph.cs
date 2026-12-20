// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace DealOrForce.Simulation.Kernels;

/// <summary>
/// Persistent native province topology arena (<c>DofProvinceGraph*</c>) bound once per
/// <see cref="ProvinceTopology"/> via <see cref="ConditionalWeakTable{TKey, TValue}"/>, paired
/// with zero-contention thread-local generation-stamped scratch (<c>DofGraphScratch*</c>).
/// </summary>
public sealed partial class NativeProvinceGraph
{
    private sealed class SafeGraphHandle : SafeHandle
    {
        public SafeGraphHandle() : base(IntPtr.Zero, ownsHandle: true) { }
        public override bool IsInvalid => handle == IntPtr.Zero;
        public void Init(IntPtr ptr) => SetHandle(ptr);
        protected override bool ReleaseHandle()
        {
            if (handle != IntPtr.Zero) dof_graph_destroy_v1(handle);
            handle = IntPtr.Zero;
            return true;
        }
    }

    private sealed class SafeScratchHandle : SafeHandle
    {
        public SafeScratchHandle() : base(IntPtr.Zero, ownsHandle: true) { }
        public override bool IsInvalid => handle == IntPtr.Zero;
        public void Init(IntPtr ptr) => SetHandle(ptr);
        protected override bool ReleaseHandle()
        {
            if (handle != IntPtr.Zero) dof_graph_scratch_destroy_v1(handle);
            handle = IntPtr.Zero;
            return true;
        }
    }

    private sealed class ThreadWorkspace
    {
        internal SafeScratchHandle? Scratch;
        internal int[] OutProvinces;
        internal byte[]? PocketRoles;
        internal float[] OutDistances;
        internal int[] SrcBuffer;
        internal uint[] BorderPairsBuffer;
        internal ushort[] HomeKeysBuffer;
        internal int[] HomeCountsBuffer;
        internal uint[] OccPairsBuffer;
        internal int[] OccCountsBuffer;

        internal ThreadWorkspace(int provinceCount)
        {
            OutProvinces = new int[provinceCount];
            OutDistances = new float[provinceCount];
            SrcBuffer = new int[Math.Min(provinceCount, 1024)];
            BorderPairsBuffer = new uint[4096];
            HomeKeysBuffer = new ushort[2048];
            HomeCountsBuffer = new int[2048];
            OccPairsBuffer = new uint[4096];
            OccCountsBuffer = new int[4096];
        }
    }

    private static readonly ConditionalWeakTable<ProvinceTopology, NativeProvinceGraph> Table = new();

    private readonly SafeGraphHandle _graph;
    private readonly int _provinceCount;
    private readonly int _adjacencyRevision;
    private readonly ThreadLocal<ThreadWorkspace> _workspace;

    public int ProvinceCount => _provinceCount;

    private NativeProvinceGraph(SafeGraphHandle graph, int provinceCount, int adjacencyRevision)
    {
        _graph = graph;
        _provinceCount = provinceCount;
        _adjacencyRevision = adjacencyRevision;
        _workspace = new ThreadLocal<ThreadWorkspace>(() => CreateWorkspace(provinceCount), trackAllValues: false);
    }

    ~NativeProvinceGraph()
    {
        _workspace.Dispose();
        _graph.Dispose();
    }

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial IntPtr dof_graph_create_v1(
        uint provinceCount,
        uint* csrOffsets,
        uint* csrEdges,
        float* edgeKm,
        uint edgeCount,
        uint* landOffsets,
        uint* landEdges,
        uint landEdgeCount,
        byte* water,
        byte* coastal,
        int* harbourBasin,
        float* provLat,
        float* provLon);

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static partial void dof_graph_destroy_v1(IntPtr graph);

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static partial IntPtr dof_graph_scratch_create_v1(uint provinceCount);

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static partial void dof_graph_scratch_destroy_v1(IntPtr scratch);

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_graph_distance_field_v1(
        IntPtr graph,
        IntPtr scratch,
        int* sources,
        uint sourceCount,
        float boundKm,
        int* outProvinces,
        float* outDistances,
        uint outCapacity,
        uint* outCount);

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_graph_solve_supply_v1(
        IntPtr graph,
        IntPtr scratch,
        ushort* controllers,
        uint controllerCount,
        ushort* provinceToNation,
        ulong* passableBits,
        uint passableWordCount,
        ushort ownMapIndex,
        ushort* provinceToState,
        int* roots,
        uint rootCount,
        int* territory,
        uint territoryCount,
        ulong* barracksStateBits,
        uint barracksWordCount,
        ushort* landStateIds,
        int* landStateCounts,
        uint landStateLen,
        ushort* heldStateIds,
        int* heldStateCounts,
        uint heldStateLen,
        byte insurgent,
        float forwardDepotHeldShare,
        int* armyProvinces,
        uint armyCount,
        byte* outArmyFlags,
        int* outArmyDistance,
        int* outArmySourceState);

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_graph_hierarchical_path_v1(
        IntPtr graph,
        IntPtr scratch,
        ushort* provinceToState,
        uint provinceCount,
        uint regionCount,
        ushort* controllers,
        ulong* passableBits,
        uint passableWordCount,
        ushort ownMapIndex,
        int startProv,
        int goalProv,
        byte allowWater,
        byte weightedKm,
        int* outPath,
        uint outCapacity,
        uint* outLen,
        float* outCost);

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_graph_front_candidates_v1(
        IntPtr graph,
        ushort* controllers,
        uint controllerCount,
        ulong* friendlyBits,
        uint friendlyWordCount,
        ushort foreignMapIndex,
        int* outCandidates,
        uint outCapacity,
        uint* outCount);

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_graph_supply_reach_batch_v1(
        uint armyCount,
        byte* armyFlags,
        int* armyHopDist,
        float* hubCapacity,
        float* hubDemand,
        int maxHop,
        float hopFalloff,
        float cutOffFloor,
        float* outSupplyReach);

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_graph_owner_components_v1(
        IntPtr graph,
        IntPtr scratch,
        ushort* owners,
        uint ownerCount,
        int* outLabels,
        int* outMembers,
        int* outComponentOffsets,
        int* outComponentCount,
        int* outMemberCount);

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_graph_border_pairs_v1(
        IntPtr graph,
        IntPtr scratch,
        ushort* controllers,
        uint controllerCount,
        uint* outPairs,
        uint outCapacity,
        uint* outCount);

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_graph_occupation_census_v1(
        IntPtr scratch,
        ushort* provinceToNation,
        ushort* controllers,
        uint arrayLen,
        uint provinceCount,
        ushort* outHomeKeys,
        int* outHomeCounts,
        uint homeCapacity,
        uint* outHomeLen,
        uint* outOccPairs,
        int* outOccCounts,
        uint occCapacity,
        uint* outOccLen);

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_graph_flood_vision_v1(
        IntPtr graph,
        IntPtr scratch,
        byte* reach,
        uint reachLen,
        int* seeds,
        byte* seedDepths,
        uint seedCount);

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_graph_seed_territory_vision_v1(
        IntPtr graph,
        IntPtr scratch,
        int* ownedProvinces,
        uint ownedCount,
        byte borderDepth,
        byte* reach,
        uint reachLen);

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_logistics_coasts_v1(
        ushort* controllers, int slots, int* coasts, int* basins, int count,
        int* offsets, SupplyCoast* grouped, int* basinSlots);

    internal static unsafe bool TryLogisticsCoasts(ushort[] controllers, int[] coasts, int[] basins,
        int[] offsets, SupplyCoast[] grouped, out int highest, out int basinSlots)
    {
        highest = -1;
        basinSlots = 0;
        if (!NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapLogisticsTrace) ||
            offsets.Length < ushort.MaxValue + 2 || coasts.Length != basins.Length || grouped.Length < coasts.Length)
            return false;
        int slots;
        fixed (ushort* controls = controllers)
        fixed (int* ports = coasts, water = basins, starts = offsets)
        fixed (SupplyCoast* output = grouped)
            highest = dof_logistics_coasts_v1(controls, controllers.Length, ports, water,
                coasts.Length, starts, output, &slots);
        if (highest < 0) return false;
        basinSlots = slots;
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct SupplyCoast
    {
        internal readonly int Province, Basin;
        internal SupplyCoast(int province, int basin) => (Province, Basin) = (province, basin);
    }

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_logistics_network_v1(
        SafeGraphHandle graph, int slots, ushort* controllers,
        ushort owner, int* corridors, int corridorCount, int corridorGen,
        int* roots, int rootCount, SupplyCoast* coasts, int coastCount,
        int* basins, int basinCount, int basinGen, int* reach, int generation, int* queue);

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_logistics_depots_v1(
        SafeGraphHandle graph, int slots, ushort* controllers,
        ushort owner, int* corridors, int corridorCount, int corridorGen,
        byte* water, byte* destroyed, int* queue, int seedCount,
        int* stamp, int generation, int* distance, int* source);

    private bool CanTraceLogistics(ProvinceTopology map, ushort[] controllers, int[] queue, int[] marks)
        => !_graph.IsInvalid && NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapLogisticsTrace) &&
           map.AdjacencyRevision == _adjacencyRevision && map.ProvinceCount + 1 == _provinceCount &&
           controllers.Length >= _provinceCount && queue.Length >= _provinceCount && marks.Length >= _provinceCount;

    internal unsafe bool TryLogisticsNetwork(ProvinceTopology map, ushort[] controllers,
        ushort owner, int[] corridors, int corridorGen, ReadOnlySpan<int> roots,
        ReadOnlySpan<SupplyCoast> coasts, int[] basins, int basinGen, int[] reach, int generation, int[] queue)
    {
        const KernelId id = KernelId.LogisticsNetwork;
        if (!CanTraceLogistics(map, controllers, queue, reach))
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs);
            return false;
        }
        var t = KernelTelemetry.Begin();
        int count;
        fixed (ushort* controls = controllers)
        fixed (int* access = corridors, seeds = roots, open = basins, marks = reach, frontier = queue)
        fixed (SupplyCoast* ports = coasts)
            count = dof_logistics_network_v1(_graph, _provinceCount, controls,
                owner, access, corridors.Length, corridorGen, seeds, roots.Length, ports, coasts.Length,
                open, basins.Length, basinGen, marks, generation, frontier);
        if (count < 0)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NativeError, t);
            return false;
        }
        KernelTelemetry.RecordSuccess(id, t, count);
        return true;
    }

    internal unsafe bool TryLogisticsDepots(ProvinceTopology map, ushort[] controllers,
        ushort owner, int[] corridors, int corridorGen, int[] queue, int seedCount,
        int[] stamp, int generation, int[] distance, int[] source)
    {
        const KernelId id = KernelId.LogisticsDepots;
        if (!CanTraceLogistics(map, controllers, queue, stamp) ||
            map.WaterByProvince is not { } water || water.Length < _provinceCount ||
            map.DestroyedByProvince is not { } destroyed || destroyed.Length < _provinceCount ||
            distance.Length < _provinceCount || source.Length < _provinceCount)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs);
            return false;
        }
        var t = KernelTelemetry.Begin();
        int count;
        fixed (ushort* controls = controllers)
        fixed (bool* lakes = water, lost = destroyed)
        fixed (int* access = corridors, frontier = queue, marks = stamp, hops = distance, hubs = source)
            count = dof_logistics_depots_v1(_graph, _provinceCount, controls, owner, access,
                corridors.Length, corridorGen, (byte*)lakes, (byte*)lost, frontier, seedCount,
                marks, generation, hops, hubs);
        if (count < 0)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NativeError, t);
            return false;
        }
        KernelTelemetry.RecordSuccess(id, t, count);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BreakoutResult
    {
        public int Destination, Head, Tail;
    }

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_graph_breakout_v1(
        SafeGraphHandle graph, ushort* controllers, bool* water, bool* destroyed, uint slots,
        byte* access, uint accessLen, int start, int depthLimit, int pocketLimit,
        int pocketStamp, int searchStamp, int* pocket, int* visited, int* parent,
        int* depths, int* queue, BreakoutResult* result);

    // One call walks the friendly component and then the legal corridor. Never cache
    // permissions, controller changes, lakes or destroyed provinces in the CSR graph.
    internal unsafe bool TryPocketBreakout(ProvinceTopology map, ushort[] controllers,
        HashSet<ushort> allowed, HashSet<ushort> friendly, int start, int depthLimit, int pocketLimit,
        int pocketStamp, int searchStamp, int[] pocket, int[] visited, int[] parent, int[] depths,
        Queue<int> frontier, out int destination)
    {
        destination = 0;
        const KernelId id = KernelId.GraphPocketBreakout;
        if (_graph.IsInvalid || !NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapPocketBreakout))
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NoCapability);
            return false;
        }
        int n = _provinceCount;
        if (map.AdjacencyRevision != _adjacencyRevision || map.ProvinceCount + 1 != n ||
            controllers.Length < n || map.WaterByProvince is not { } water || water.Length < n ||
            map.DestroyedByProvince is not { } destroyed || destroyed.Length < n ||
            pocket.Length < n || visited.Length < n || parent.Length < n || depths.Length < n)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs);
            return false;
        }

        var t = KernelTelemetry.Begin();
        var ws = _workspace.Value!;
        var roles = ws.PocketRoles ??= new byte[ushort.MaxValue + 1];
        foreach (var code in allowed) roles[code] = 1;
        foreach (var code in friendly) roles[code] |= 2;
        KernelTelemetry.EndPack(id, t);
        BreakoutResult result = default;
        t = KernelTelemetry.Begin();
        int status;
        try
        {
            fixed (ushort* controlPtr = controllers)
            fixed (bool* waterPtr = water, destroyedPtr = destroyed)
            fixed (byte* access = roles)
            fixed (int* mark = pocket, seen = visited, previous = parent, distance = depths, queue = ws.OutProvinces)
                status = dof_graph_breakout_v1(_graph, controlPtr, waterPtr, destroyedPtr, (uint)n,
                    access, (uint)roles.Length, start, depthLimit, pocketLimit, pocketStamp, searchStamp,
                    mark, seen, previous, distance, queue, &result);
        }
        finally
        {
            foreach (var code in allowed) roles[code] = 0;
            foreach (var code in friendly) roles[code] = 0;
        }
        // A rejected call leaves the stamps and queue unchanged.
        if (status != 0)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NativeError, t);
            return false;
        }
        KernelTelemetry.RecordSuccess(id, t, result.Tail);
        t = KernelTelemetry.Begin();
        destination = result.Destination;
        frontier.Clear();
        for (int i = result.Head; i < result.Tail; i++) frontier.Enqueue(ws.OutProvinces[i]);
        KernelTelemetry.EndApply(id, t);
        return true;
    }

    private static ThreadWorkspace CreateWorkspace(int provinceCount)
    {
        var ws = new ThreadWorkspace(provinceCount);
        var ptr = dof_graph_scratch_create_v1((uint)provinceCount);
        if (ptr != IntPtr.Zero)
        {
            var sh = new SafeScratchHandle();
            sh.Init(ptr);
            ws.Scratch = sh;
        }
        return ws;
    }

    public static NativeProvinceGraph? ForMap(ProvinceTopology? map)
    {
        if (map is null || !NativeKernelsLoader.IsAvailable) return null;
        var rev = map.AdjacencyRevision;
        if (Table.TryGetValue(map, out var existing) && existing._adjacencyRevision == rev)
            return existing;

        var created = TryBuildFromTopology(map, rev);
        if (created is null) return null;

        lock (Table)
        {
            if (Table.TryGetValue(map, out existing) && existing._adjacencyRevision == rev)
                return existing;
            Table.AddOrUpdate(map, created);
            return created;
        }
    }

    private static unsafe NativeProvinceGraph? TryBuildFromTopology(ProvinceTopology map, int adjacencyRevision)
    {
        var neighbors = map.Neighbors;
        if (neighbors is null || neighbors.Length < 1) return null;

        var n = neighbors.Length;
        var csrOffsets = new uint[n + 1];
        var edgeCount = 0;
        for (var u = 0; u < n; u++)
        {
            var row = neighbors[u];
            if (row is not null)
            {
                for (var k = 0; k < row.Length; k++)
                {
                    var v = row[k];
                    if (v >= 0 && v < n) edgeCount++;
                }
            }
            csrOffsets[u + 1] = (uint)edgeCount;
        }

        var csrEdges = new uint[edgeCount];
        var edgeKm = new float[edgeCount];
        var provLat = new float[n];
        var provLon = new float[n];
        for (var p = 1; p < n; p++)
        {
            var c = map.CenterOf(p);
            provLat[p] = c.Latitude;
            provLon[p] = c.Longitude;
        }

        const float radians = MathF.PI / 180f;
        var ew = 0;
        for (var u = 0; u < n; u++)
        {
            var row = neighbors[u];
            if (row is null) continue;
            var fromLat = provLat[u];
            var fromLon = provLon[u];
            var cosFrom = MathF.Cos(fromLat * radians);
            for (var k = 0; k < row.Length; k++)
            {
                var v = row[k];
                if (v < 0 || v >= n) continue;
                csrEdges[ew] = (uint)v;
                var toLat = provLat[v];
                var toLon = provLon[v];
                var dLat = (toLat - fromLat) * radians;
                var dLon = (toLon - fromLon) * radians;
                var sinLat = MathF.Sin(dLat * 0.5f);
                var sinLon = MathF.Sin(dLon * 0.5f);
                var haversine = sinLat * sinLat + cosFrom * MathF.Cos(toLat * radians) * sinLon * sinLon;
                edgeKm[ew] = 6371f * 2f * MathF.Asin(MathF.Min(1f, MathF.Sqrt(haversine)));
                ew++;
            }
        }

        var landNeighbors = map.LandNeighbors;
        var landOffsets = new uint[n + 1];
        var landCount = 0;
        if (landNeighbors is not null && landNeighbors.Length == n)
        {
            for (var u = 0; u < n; u++)
            {
                var row = landNeighbors[u];
                if (row is not null)
                {
                    for (var k = 0; k < row.Length; k++)
                    {
                        var v = row[k];
                        if (v >= 0 && v < n) landCount++;
                    }
                }
                landOffsets[u + 1] = (uint)landCount;
            }
        }

        var landEdges = new uint[landCount];
        if (landCount > 0 && landNeighbors is not null)
        {
            var lw = 0;
            for (var u = 0; u < n; u++)
            {
                var row = landNeighbors[u];
                if (row is null) continue;
                for (var k = 0; k < row.Length; k++)
                {
                    var v = row[k];
                    if (v >= 0 && v < n) landEdges[lw++] = (uint)v;
                }
            }
        }

        var water = new byte[n];
        var coastal = new byte[n];
        var basins = new int[n];
        Array.Fill(basins, -1);
        for (var p = 1; p < n; p++)
            water[p] = map.IsWater(p) ? (byte)1 : (byte)0;

        var coastalArr = SeaLanes.CoastalProvinceArray(map);
        for (var i = 0; i < coastalArr.Length; i++)
        {
            var cp = coastalArr[i];
            if (cp > 0 && cp < n)
            {
                coastal[cp] = 1;
                basins[cp] = SeaLanes.HarbourBasin(map, cp);
            }
        }

        fixed (uint* pOff = csrOffsets)
        fixed (uint* pEdges = csrEdges)
        fixed (float* pKm = edgeKm)
        fixed (uint* pLOff = landOffsets)
        fixed (uint* pLEdges = landEdges)
        fixed (byte* pWater = water)
        fixed (byte* pCoast = coastal)
        fixed (int* pBasin = basins)
        fixed (float* pLat = provLat)
        fixed (float* pLon = provLon)
        {
            var raw = dof_graph_create_v1(
                (uint)n, pOff, pEdges, pKm, (uint)edgeCount,
                pLOff, pLEdges, (uint)landCount,
                pWater, pCoast, pBasin, pLat, pLon);
            if (raw == IntPtr.Zero) return null;
            var handle = new SafeGraphHandle();
            handle.Init(raw);
            return new NativeProvinceGraph(handle, n, adjacencyRevision);
        }
    }

    /// <summary>
    /// Computes bit-identical road Dijkstra distances up to <paramref name="boundKm"/> matching
    /// <c>LongRangeMovement.DistanceField</c>.
    /// </summary>
    public unsafe bool TryDistanceField(
        List<int> sources,
        float boundKm,
        out Dictionary<int, float>? distances,
        out List<int>? within)
    {
        distances = null;
        within = null;
        if (!NativeKernelsLoader.IsAvailable || _graph.IsInvalid)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphDistanceField, KernelFallbackReason.NoCapability);
            return false;
        }
        if (sources is null)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphDistanceField, KernelFallbackReason.InvalidArgs);
            return false;
        }

        var ws = _workspace.Value;
        if (ws?.Scratch is null || ws.Scratch.IsInvalid)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphDistanceField, KernelFallbackReason.ScratchMissing);
            return false;
        }

        var tPack = KernelTelemetry.Begin();
        var sc = sources.Count;
        if (sc > ws.SrcBuffer.Length)
            ws.SrcBuffer = new int[Math.Max(sc, ws.SrcBuffer.Length * 2)];
        for (var i = 0; i < sc; i++) ws.SrcBuffer[i] = sources[i];
        KernelTelemetry.EndPack(KernelId.GraphDistanceField, tPack);

        uint count = 0;
        var t0 = KernelTelemetry.Begin();
        fixed (int* pSrc = ws.SrcBuffer)
        fixed (int* pOutProv = ws.OutProvinces)
        fixed (float* pOutDist = ws.OutDistances)
        {
            var status = dof_graph_distance_field_v1(
                _graph.DangerousGetHandle(),
                ws.Scratch.DangerousGetHandle(),
                pSrc, (uint)sc, boundKm,
                pOutProv, pOutDist, (uint)_provinceCount, &count);
            if (status != 0)
            {
                KernelTelemetry.RecordFallback(KernelId.GraphDistanceField, KernelFallbackReason.NativeError, t0, sc);
                return false;
            }
        }
        KernelTelemetry.RecordSuccess(KernelId.GraphDistanceField, t0, count);

        var tApply = KernelTelemetry.Begin();
        var cInt = (int)count;
        var dict = new Dictionary<int, float>(cInt);
        var list = new List<int>(cInt);
        var op = ws.OutProvinces;
        var od = ws.OutDistances;
        for (var i = 0; i < cInt; i++)
        {
            var p = op[i];
            list.Add(p);
            dict[p] = od[i];
        }
        KernelTelemetry.EndApply(KernelId.GraphDistanceField, tApply);

        distances = dict;
        within = list;
        return true;
    }

    /// <summary>
    /// Computes bit-identical road Dijkstra distances directly into caller-owned
    /// <paramref name="distances"/> (previously cleared over prior <paramref name="within"/> entries)
    /// with zero managed heap allocations.
    /// </summary>
    internal unsafe bool TryFillDistanceField(
        List<int> sources,
        float boundKm,
        float[] distances,
        List<int> within)
    {
        if (!NativeKernelsLoader.IsAvailable || _graph.IsInvalid)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphFillDistanceField, KernelFallbackReason.NoCapability);
            return false;
        }
        if (sources is null || distances is null || distances.Length <= _provinceCount)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphFillDistanceField, KernelFallbackReason.InvalidArgs);
            return false;
        }

        var ws = _workspace.Value;
        if (ws?.Scratch is null || ws.Scratch.IsInvalid)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphFillDistanceField, KernelFallbackReason.ScratchMissing);
            return false;
        }

        var tPack = KernelTelemetry.Begin();
        var sc = sources.Count;
        if (sc > ws.SrcBuffer.Length)
            ws.SrcBuffer = new int[Math.Max(sc, ws.SrcBuffer.Length * 2)];
        for (var i = 0; i < sc; i++) ws.SrcBuffer[i] = sources[i];
        KernelTelemetry.EndPack(KernelId.GraphFillDistanceField, tPack);

        uint count = 0;
        var t0 = KernelTelemetry.Begin();
        fixed (int* pSrc = ws.SrcBuffer)
        fixed (int* pOutProv = ws.OutProvinces)
        fixed (float* pOutDist = ws.OutDistances)
        {
            var status = dof_graph_distance_field_v1(
                _graph.DangerousGetHandle(),
                ws.Scratch.DangerousGetHandle(),
                pSrc, (uint)sc, boundKm,
                pOutProv, pOutDist, (uint)_provinceCount, &count);
            if (status != 0)
            {
                KernelTelemetry.RecordFallback(KernelId.GraphFillDistanceField, KernelFallbackReason.NativeError, t0, sc);
                return false;
            }
        }
        KernelTelemetry.RecordSuccess(KernelId.GraphFillDistanceField, t0, count);

        var tApply = KernelTelemetry.Begin();
        for (var i = 0; i < within.Count; i++) distances[within[i]] = float.PositiveInfinity;
        within.Clear();
        var cInt = (int)count;
        var op = ws.OutProvinces;
        var od = ws.OutDistances;
        for (var i = 0; i < cInt; i++)
        {
            var p = op[i];
            if ((uint)p < (uint)distances.Length)
            {
                distances[p] = od[i];
                within.Add(p);
            }
        }
        within.Sort();
        KernelTelemetry.EndApply(KernelId.GraphFillDistanceField, tApply);
        return true;
    }

    public unsafe bool TrySolveSupply(
        ushort[] controllers,
        ushort[] provinceToNation,
        ulong[] passableBits,
        ushort ownMapIndex,
        ushort[] provinceToState,
        ReadOnlySpan<int> roots,
        ReadOnlySpan<int> territory,
        ulong[] barracksStateBits,
        ReadOnlySpan<ushort> landStateIds,
        ReadOnlySpan<int> landStateCounts,
        ReadOnlySpan<ushort> heldStateIds,
        ReadOnlySpan<int> heldStateCounts,
        bool insurgent,
        float forwardDepotHeldShare,
        ReadOnlySpan<int> armyProvinces,
        Span<byte> outArmyFlags,
        Span<int> outArmyDistance,
        Span<int> outArmySourceState)
    {
        if (!NativeKernelsLoader.IsAvailable || _graph.IsInvalid)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphSolveSupply, KernelFallbackReason.NoCapability, 0, armyProvinces.Length);
            return false;
        }
        var ws = _workspace.Value;
        if (ws?.Scratch is null || ws.Scratch.IsInvalid)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphSolveSupply, KernelFallbackReason.ScratchMissing, 0, armyProvinces.Length);
            return false;
        }
        if (controllers.Length < _provinceCount || provinceToNation.Length < _provinceCount || provinceToState.Length < _provinceCount ||
            outArmyFlags.Length < armyProvinces.Length || outArmyDistance.Length < armyProvinces.Length || outArmySourceState.Length < armyProvinces.Length)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphSolveSupply, KernelFallbackReason.InvalidArgs, 0, armyProvinces.Length);
            return false;
        }

        var t0 = KernelTelemetry.Begin();
        fixed (ushort* pCtrl = controllers)
        fixed (ushort* pPtn = provinceToNation)
        fixed (ulong* pPass = passableBits)
        fixed (ushort* pPts = provinceToState)
        fixed (int* pRoots = roots)
        fixed (int* pTerr = territory)
        fixed (ulong* pBar = barracksStateBits)
        fixed (ushort* pLsi = landStateIds)
        fixed (int* pLsc = landStateCounts)
        fixed (ushort* pHsi = heldStateIds)
        fixed (int* pHsc = heldStateCounts)
        fixed (int* pArm = armyProvinces)
        fixed (byte* pFlags = outArmyFlags)
        fixed (int* pDist = outArmyDistance)
        fixed (int* pSrc = outArmySourceState)
        {
            var ok = dof_graph_solve_supply_v1(
                _graph.DangerousGetHandle(),
                ws.Scratch.DangerousGetHandle(),
                pCtrl, (uint)controllers.Length, pPtn,
                pPass, (uint)passableBits.Length, ownMapIndex, pPts,
                pRoots, (uint)roots.Length, pTerr, (uint)territory.Length,
                pBar, (uint)barracksStateBits.Length,
                pLsi, pLsc, (uint)landStateIds.Length,
                pHsi, pHsc, (uint)heldStateIds.Length,
                insurgent ? (byte)1 : (byte)0, forwardDepotHeldShare,
                pArm, (uint)armyProvinces.Length,
                pFlags, pDist, pSrc) == 0;
            if (ok) KernelTelemetry.RecordSuccess(KernelId.GraphSolveSupply, t0, armyProvinces.Length);
            else KernelTelemetry.RecordFallback(KernelId.GraphSolveSupply, KernelFallbackReason.NativeError, t0, armyProvinces.Length);
            return ok;
        }
    }

    public unsafe bool TryComputeOwnerComponents(
        ushort[] owners,
        int[] outLabels,
        int[] outMembers,
        int[] outComponentOffsets,
        out int componentCount,
        out int memberCount)
    {
        componentCount = 0;
        memberCount = 0;
        if (!NativeKernelsLoader.IsAvailable || _graph.IsInvalid)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphOwnerComponents, KernelFallbackReason.NoCapability, 0, _provinceCount);
            return false;
        }
        var ws = _workspace.Value;
        if (ws?.Scratch is null || ws.Scratch.IsInvalid)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphOwnerComponents, KernelFallbackReason.ScratchMissing, 0, _provinceCount);
            return false;
        }
        if (owners.Length != _provinceCount || outLabels.Length < _provinceCount ||
            outMembers.Length < _provinceCount || outComponentOffsets.Length < _provinceCount + 1)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphOwnerComponents, KernelFallbackReason.InvalidArgs, 0, _provinceCount);
            return false;
        }

        int cc = 0, mc = 0;
        var t0 = KernelTelemetry.Begin();
        fixed (ushort* pOw = owners)
        fixed (int* pLab = outLabels)
        fixed (int* pMem = outMembers)
        fixed (int* pOff = outComponentOffsets)
        {
            var status = dof_graph_owner_components_v1(
                _graph.DangerousGetHandle(),
                ws.Scratch.DangerousGetHandle(),
                pOw, (uint)owners.Length,
                pLab, pMem, pOff, &cc, &mc);
            if (status != 0)
            {
                KernelTelemetry.RecordFallback(KernelId.GraphOwnerComponents, KernelFallbackReason.NativeError, t0, _provinceCount);
                return false;
            }
        }
        KernelTelemetry.RecordSuccess(KernelId.GraphOwnerComponents, t0, _provinceCount);

        componentCount = cc;
        memberCount = mc;
        return true;
    }

    /// <summary>
    /// Scans the persistent CSR province graph in native Rust to collect sorted unique
    /// <c>(owner &lt;&lt; 16) | other</c> border pairs for <c>CampaignDiplomacy.Borders</c>.
    /// </summary>
    public unsafe bool TryBorderPairs(ushort[] controllers, out ReadOnlySpan<uint> pairs)
    {
        pairs = ReadOnlySpan<uint>.Empty;
        if (!NativeKernelsLoader.EnableWartimeGraphDefault)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphBorderPairs, KernelFallbackReason.FlagDisabled, 0, _provinceCount);
            return false;
        }
        if (!NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapWartimeGraph) || _graph.IsInvalid)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphBorderPairs, KernelFallbackReason.NoCapability, 0, _provinceCount);
            return false;
        }
        if (controllers is null || controllers.Length < _provinceCount)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphBorderPairs, KernelFallbackReason.InvalidArgs, 0, _provinceCount);
            return false;
        }
        var ws = _workspace.Value;
        if (ws?.Scratch is null || ws.Scratch.IsInvalid)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphBorderPairs, KernelFallbackReason.ScratchMissing, 0, _provinceCount);
            return false;
        }

        var t0 = KernelTelemetry.Begin();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            uint count = 0;
            fixed (ushort* pCtrl = controllers)
            fixed (uint* pOut = ws.BorderPairsBuffer)
            {
                var status = dof_graph_border_pairs_v1(
                    _graph.DangerousGetHandle(),
                    ws.Scratch.DangerousGetHandle(),
                    pCtrl, (uint)controllers.Length,
                    pOut, (uint)ws.BorderPairsBuffer.Length, &count);
                GC.KeepAlive(_graph);
                GC.KeepAlive(ws.Scratch);
                if (status == 0)
                {
                    pairs = ws.BorderPairsBuffer.AsSpan(0, (int)count);
                    KernelTelemetry.RecordSuccess(KernelId.GraphBorderPairs, t0, _provinceCount);
                    return true;
                }
                if (status == -3)
                {
                    ws.BorderPairsBuffer = new uint[ws.BorderPairsBuffer.Length * 2];
                    continue;
                }
                KernelTelemetry.RecordFallback(KernelId.GraphBorderPairs, KernelFallbackReason.NativeError, t0, _provinceCount);
                return false;
            }
        }
        KernelTelemetry.RecordFallback(KernelId.GraphBorderPairs, KernelFallbackReason.NativeError, t0, _provinceCount);
        return false;
    }

    /// <summary>
    /// Native Rust occupation census matching <c>Warfare.MeasureOccupation</c>.
    /// Returns spans into thread-local reusable scratch buffers (consume before next call on same thread).
    /// </summary>
    public unsafe bool TryOccupationCensus(
        ushort[] provinceToNation,
        ushort[] controllers,
        int provinceCount,
        out ReadOnlySpan<ushort> homeKeys,
        out ReadOnlySpan<int> homeCounts,
        out ReadOnlySpan<uint> occPairs,
        out ReadOnlySpan<int> occCounts)
    {
        homeKeys = ReadOnlySpan<ushort>.Empty;
        homeCounts = ReadOnlySpan<int>.Empty;
        occPairs = ReadOnlySpan<uint>.Empty;
        occCounts = ReadOnlySpan<int>.Empty;
        if (!NativeKernelsLoader.EnableWartimeGraphDefault)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphOccupationCensus, KernelFallbackReason.FlagDisabled, 0, provinceCount);
            return false;
        }
        if (!NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapWartimeGraph) || _graph.IsInvalid)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphOccupationCensus, KernelFallbackReason.NoCapability, 0, provinceCount);
            return false;
        }
        if (provinceToNation is null || controllers is null ||
            provinceCount < 0 || provinceCount + 1 > provinceToNation.Length || provinceCount + 1 > controllers.Length)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphOccupationCensus, KernelFallbackReason.InvalidArgs, 0, provinceCount);
            return false;
        }
        var ws = _workspace.Value;
        if (ws?.Scratch is null || ws.Scratch.IsInvalid)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphOccupationCensus, KernelFallbackReason.ScratchMissing, 0, provinceCount);
            return false;
        }

        var arrayLen = (uint)Math.Min(provinceToNation.Length, controllers.Length);
        var t0 = KernelTelemetry.Begin();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            uint hLen = 0, oLen = 0;
            fixed (ushort* pPtn = provinceToNation)
            fixed (ushort* pCtrl = controllers)
            fixed (ushort* pHk = ws.HomeKeysBuffer)
            fixed (int* pHc = ws.HomeCountsBuffer)
            fixed (uint* pOp = ws.OccPairsBuffer)
            fixed (int* pOc = ws.OccCountsBuffer)
            {
                var status = dof_graph_occupation_census_v1(
                    ws.Scratch.DangerousGetHandle(),
                    pPtn, pCtrl, arrayLen, (uint)provinceCount,
                    pHk, pHc, (uint)ws.HomeKeysBuffer.Length, &hLen,
                    pOp, pOc, (uint)ws.OccPairsBuffer.Length, &oLen);
                GC.KeepAlive(ws.Scratch);
                if (status == 0)
                {
                    homeKeys = ws.HomeKeysBuffer.AsSpan(0, (int)hLen);
                    homeCounts = ws.HomeCountsBuffer.AsSpan(0, (int)hLen);
                    occPairs = ws.OccPairsBuffer.AsSpan(0, (int)oLen);
                    occCounts = ws.OccCountsBuffer.AsSpan(0, (int)oLen);
                    KernelTelemetry.RecordSuccess(KernelId.GraphOccupationCensus, t0, provinceCount);
                    return true;
                }
                if (status == -3)
                {
                    ws.HomeKeysBuffer = new ushort[ws.HomeKeysBuffer.Length * 2];
                    ws.HomeCountsBuffer = new int[ws.HomeCountsBuffer.Length * 2];
                    ws.OccPairsBuffer = new uint[ws.OccPairsBuffer.Length * 2];
                    ws.OccCountsBuffer = new int[ws.OccCountsBuffer.Length * 2];
                    continue;
                }
                KernelTelemetry.RecordFallback(KernelId.GraphOccupationCensus, KernelFallbackReason.NativeError, t0, provinceCount);
                return false;
            }
        }
        KernelTelemetry.RecordFallback(KernelId.GraphOccupationCensus, KernelFallbackReason.NativeError, t0, provinceCount);
        return false;
    }

    /// <summary>Native CSR BFS matching <c>CampaignIntel.FloodVision</c>.</summary>
    public unsafe bool TryFloodVision(byte[] reach, ReadOnlySpan<int> seeds, ReadOnlySpan<byte> depths)
    {
        if (!NativeKernelsLoader.EnableWartimeGraphDefault)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphFloodVision, KernelFallbackReason.FlagDisabled, 0, seeds.Length);
            return false;
        }
        if (!NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapWartimeGraph) || _graph.IsInvalid)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphFloodVision, KernelFallbackReason.NoCapability, 0, seeds.Length);
            return false;
        }
        if (reach is null || reach.Length < _provinceCount || seeds.Length != depths.Length)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphFloodVision, KernelFallbackReason.InvalidArgs, 0, seeds.Length);
            return false;
        }
        var ws = _workspace.Value;
        if (ws?.Scratch is null || ws.Scratch.IsInvalid)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphFloodVision, KernelFallbackReason.ScratchMissing, 0, seeds.Length);
            return false;
        }

        var t0 = KernelTelemetry.Begin();
        fixed (byte* pReach = reach)
        fixed (int* pSeeds = seeds)
        fixed (byte* pDepths = depths)
        {
            var ok = dof_graph_flood_vision_v1(
                _graph.DangerousGetHandle(),
                ws.Scratch.DangerousGetHandle(),
                pReach, (uint)reach.Length,
                pSeeds, pDepths, (uint)seeds.Length) == 0;
            GC.KeepAlive(_graph);
            GC.KeepAlive(ws.Scratch);
            if (ok) KernelTelemetry.RecordSuccess(KernelId.GraphFloodVision, t0, seeds.Length);
            else KernelTelemetry.RecordFallback(KernelId.GraphFloodVision, KernelFallbackReason.NativeError, t0, seeds.Length);
            return ok;
        }
    }

    /// <summary>Native CSR territory vision clear + border seed + flood matching <c>CampaignIntel.Vision</c>.</summary>
    public unsafe bool TrySeedTerritoryVision(ReadOnlySpan<int> ownedProvinces, byte borderDepth, byte[] reach)
    {
        if (!NativeKernelsLoader.EnableWartimeGraphDefault)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphSeedTerritoryVision, KernelFallbackReason.FlagDisabled, 0, ownedProvinces.Length);
            return false;
        }
        if (!NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapWartimeGraph) || _graph.IsInvalid)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphSeedTerritoryVision, KernelFallbackReason.NoCapability, 0, ownedProvinces.Length);
            return false;
        }
        if (reach is null || reach.Length < _provinceCount)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphSeedTerritoryVision, KernelFallbackReason.InvalidArgs, 0, ownedProvinces.Length);
            return false;
        }
        var ws = _workspace.Value;
        if (ws?.Scratch is null || ws.Scratch.IsInvalid)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphSeedTerritoryVision, KernelFallbackReason.ScratchMissing, 0, ownedProvinces.Length);
            return false;
        }

        var t0 = KernelTelemetry.Begin();
        fixed (int* pOwned = ownedProvinces)
        fixed (byte* pReach = reach)
        {
            var ok = dof_graph_seed_territory_vision_v1(
                _graph.DangerousGetHandle(),
                ws.Scratch.DangerousGetHandle(),
                pOwned, (uint)ownedProvinces.Length,
                borderDepth, pReach, (uint)reach.Length) == 0;
            GC.KeepAlive(_graph);
            GC.KeepAlive(ws.Scratch);
            if (ok) KernelTelemetry.RecordSuccess(KernelId.GraphSeedTerritoryVision, t0, ownedProvinces.Length);
            else KernelTelemetry.RecordFallback(KernelId.GraphSeedTerritoryVision, KernelFallbackReason.NativeError, t0, ownedProvinces.Length);
            return ok;
        }
    }

    /// <summary>Two-level hierarchical pathfinding (coarse region CSR -> local province CSR refinement).</summary>
    public unsafe bool TryHierarchicalPath(
        ReadOnlySpan<ushort> provinceToState,
        int regionCount,
        ReadOnlySpan<ushort> controllers,
        ReadOnlySpan<ulong> passableBits,
        ushort ownMapIndex,
        int startProv,
        int goalProv,
        bool allowWater,
        bool weightedKm,
        Span<int> outPath,
        out int pathLength,
        out float outCost)
    {
        pathLength = 0;
        outCost = 0f;
        if (!NativeKernelsLoader.EnableWideMigrationDefault)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphHierarchicalPath, KernelFallbackReason.FlagDisabled, 0, 1);
            return false;
        }
        if (!NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapWideMigration) || _graph.IsInvalid)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphHierarchicalPath, KernelFallbackReason.NoCapability, 0, 1);
            return false;
        }
        if (regionCount <= 0 || provinceToState.Length < _provinceCount || controllers.Length < _provinceCount)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphHierarchicalPath, KernelFallbackReason.InvalidArgs, 0, 1);
            return false;
        }
        var ws = _workspace.Value;
        if (ws?.Scratch is null || ws.Scratch.IsInvalid)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphHierarchicalPath, KernelFallbackReason.ScratchMissing, 0, 1);
            return false;
        }

        uint len = 0;
        float cost = 0f;
        var t0 = KernelTelemetry.Begin();
        fixed (ushort* pPts = provinceToState)
        fixed (ushort* pCtrl = controllers)
        fixed (ulong* pBits = passableBits)
        fixed (int* pOut = outPath)
        {
            var status = dof_graph_hierarchical_path_v1(
                _graph.DangerousGetHandle(),
                ws.Scratch.DangerousGetHandle(),
                pPts, (uint)_provinceCount, (uint)regionCount,
                pCtrl, pBits, (uint)passableBits.Length, ownMapIndex,
                startProv, goalProv,
                allowWater ? (byte)1 : (byte)0,
                weightedKm ? (byte)1 : (byte)0,
                pOut, (uint)outPath.Length,
                &len, &cost);
            GC.KeepAlive(_graph);
            GC.KeepAlive(ws.Scratch);
            if (status != 0)
            {
                KernelTelemetry.RecordFallback(KernelId.GraphHierarchicalPath, KernelFallbackReason.NativeError, t0, 1);
                return false;
            }
        }
        KernelTelemetry.RecordSuccess(KernelId.GraphHierarchicalPath, t0, len);
        pathLength = (int)len;
        outCost = cost;
        return true;
    }

    /// <summary>Native CSR border-candidate province scan matching <see cref="BorderFronts.Candidates"/>.</summary>
    public unsafe bool TryFrontCandidates(
        ReadOnlySpan<ushort> controllers,
        ReadOnlySpan<ulong> friendlyBits,
        ushort foreignMapIndex,
        Span<int> outCandidates,
        out int candidateCount)
    {
        candidateCount = 0;
        if (!NativeKernelsLoader.EnableWideMigrationDefault)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphFrontCandidates, KernelFallbackReason.FlagDisabled, 0, _provinceCount);
            return false;
        }
        if (!NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapWideMigration) || _graph.IsInvalid)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphFrontCandidates, KernelFallbackReason.NoCapability, 0, _provinceCount);
            return false;
        }
        if (controllers.Length < _provinceCount)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphFrontCandidates, KernelFallbackReason.InvalidArgs, 0, _provinceCount);
            return false;
        }

        uint count = 0;
        var t0 = KernelTelemetry.Begin();
        fixed (ushort* pCtrl = controllers)
        fixed (ulong* pBits = friendlyBits)
        fixed (int* pOut = outCandidates)
        {
            var status = dof_graph_front_candidates_v1(
                _graph.DangerousGetHandle(),
                pCtrl, (uint)controllers.Length,
                pBits, (uint)friendlyBits.Length,
                foreignMapIndex,
                pOut, (uint)outCandidates.Length, &count);
            GC.KeepAlive(_graph);
            if (status != 0)
            {
                KernelTelemetry.RecordFallback(KernelId.GraphFrontCandidates, KernelFallbackReason.NativeError, t0, _provinceCount);
                return false;
            }
        }
        KernelTelemetry.RecordSuccess(KernelId.GraphFrontCandidates, t0, _provinceCount);
        candidateCount = (int)count;
        return true;
    }

    /// <summary>Batched supply reach factors with IEEE-754 parity and managed fallback.</summary>
    public static bool SupplyReachBatch(
        ReadOnlySpan<byte> armyFlags,
        ReadOnlySpan<int> armyHopDist,
        ReadOnlySpan<float> hubCapacity,
        ReadOnlySpan<float> hubDemand,
        int maxHop,
        float hopFalloff,
        float cutOffFloor,
        Span<float> outSupplyReach)
    {
        if (!NativeKernelsLoader.EnableWideMigrationDefault)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphSupplyReach, KernelFallbackReason.FlagDisabled, 0, armyFlags.Length);
        }
        else if (TryNativeSupplyReachBatch(armyFlags, armyHopDist, hubCapacity, hubDemand, maxHop, hopFalloff, cutOffFloor, outSupplyReach))
        {
            return true;
        }
        ManagedSupplyReachBatch(armyFlags, armyHopDist, hubCapacity, hubDemand, maxHop, hopFalloff, cutOffFloor, outSupplyReach);
        return false;
    }

    public static unsafe bool TryNativeSupplyReachBatch(
        ReadOnlySpan<byte> armyFlags,
        ReadOnlySpan<int> armyHopDist,
        ReadOnlySpan<float> hubCapacity,
        ReadOnlySpan<float> hubDemand,
        int maxHop,
        float hopFalloff,
        float cutOffFloor,
        Span<float> outSupplyReach)
    {
        var n = armyFlags.Length;
        if (!NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapWideMigration))
        {
            KernelTelemetry.RecordFallback(KernelId.GraphSupplyReach, KernelFallbackReason.NoCapability, 0, n);
            return false;
        }
        if (n == 0)
        {
            KernelTelemetry.RecordSuccess(KernelId.GraphSupplyReach, 0, 0);
            return true;
        }
        if (armyHopDist.Length < n || hubCapacity.Length < n || hubDemand.Length < n || outSupplyReach.Length < n)
        {
            KernelTelemetry.RecordFallback(KernelId.GraphSupplyReach, KernelFallbackReason.InvalidArgs, 0, n);
            return false;
        }

        var t0 = KernelTelemetry.Begin();
        fixed (byte* pFlags = armyFlags)
        fixed (int* pHop = armyHopDist)
        fixed (float* pCap = hubCapacity)
        fixed (float* pDem = hubDemand)
        fixed (float* pOut = outSupplyReach)
        {
            var ok = dof_graph_supply_reach_batch_v1(
                (uint)n, pFlags, pHop, pCap, pDem, maxHop, hopFalloff, cutOffFloor, pOut) == 0;
            if (ok) KernelTelemetry.RecordSuccess(KernelId.GraphSupplyReach, t0, n);
            else KernelTelemetry.RecordFallback(KernelId.GraphSupplyReach, KernelFallbackReason.NativeError, t0, n);
            return ok;
        }
    }

    public static void ManagedSupplyReachBatch(
        ReadOnlySpan<byte> armyFlags,
        ReadOnlySpan<int> armyHopDist,
        ReadOnlySpan<float> hubCapacity,
        ReadOnlySpan<float> hubDemand,
        int maxHop,
        float hopFalloff,
        float cutOffFloor,
        Span<float> outSupplyReach)
    {
        var n = armyFlags.Length;
        if (armyHopDist.Length < n || hubCapacity.Length < n || hubDemand.Length < n || outSupplyReach.Length < n)
            throw new ArgumentException("Mismatched span lengths for ManagedSupplyReachBatch.");
        var maxHopF = (float)(maxHop < 1 ? 1 : maxHop);
        var floor = cutOffFloor < 0f ? 0f : cutOffFloor;
        for (var i = 0; i < n; i++)
        {
            var flags = armyFlags[i];
            var hop = armyHopDist[i];
            if ((flags & 0x02) != 0 || hop < 0)
            {
                outSupplyReach[i] = floor;
                continue;
            }
            var distClamped = hop == 0 ? 0f : ((float)hop > maxHopF ? maxHopF : (float)hop);
            var distTerm = 1.0f - (distClamped * hopFalloff);
            var distFactor = distTerm < floor ? floor : distTerm;
            var dem = hubDemand[i];
            float capRatio;
            if (dem <= 0.0001f)
                capRatio = 1.0f;
            else
            {
                var r = hubCapacity[i] / dem;
                capRatio = r < 0.15f ? 0.15f : (r > 1.0f ? 1.0f : r);
            }
            var reach = distFactor * capRatio;
            if ((flags & 0x04) != 0) reach += 0.15f;
            if ((flags & 0x01) == 0) reach *= 0.75f;
            outSupplyReach[i] = reach < floor ? floor : (reach > 1.0f ? 1.0f : reach);
        }
    }
}
