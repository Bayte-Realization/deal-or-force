// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

public sealed partial class NativeProvinceGraph
{
    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_graph_kindred_regions_v1(
        SafeGraphHandle graph, uint slots, int* owned, uint count, ushort buyer,
        ushort* owners, ushort* states, bool* water, bool* destroyed, ushort* regions, uint capacity);

    [ThreadStatic] private static ushort[]? _kindredOutput;

    // The CSR rows are immutable for this adjacency revision. Ownership,
    // destroyed provinces and memberships stay live, even within one turn.
    internal static unsafe bool TryKindredRegions(ProvinceTopology map, ReadOnlySpan<int> owned,
        ushort buyer, HashSet<int> destination)
    {
        const KernelId id = KernelId.GraphKindredRegions;
        if (!NativeKernelsLoader.EnableKindredRegions) return false;
        if (!NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapKindredRegions))
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NoCapability);
            return false;
        }
        long pack = KernelTelemetry.Begin();
        var graph = ForMap(map);
        int slots = map.ProvinceCount + 1;
        if (graph is null || graph._graph.IsInvalid || graph._provinceCount != slots ||
            map.AdjacencyRevision != graph._adjacencyRevision || owned.IsEmpty || owned.Length > slots ||
            map.WaterByProvince is not { } water || water.Length < slots ||
            map.DestroyedByProvince is not { } destroyed || destroyed.Length < slots ||
            map.ProvinceToNation.Length < slots)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs);
            return false;
        }
        int capacity = Math.Min(slots, ushort.MaxValue + 1);
        if (_kindredOutput is null || _kindredOutput.Length < capacity)
            _kindredOutput = new ushort[capacity];
        var output = _kindredOutput;
        KernelTelemetry.EndPack(id, pack);
        long start = KernelTelemetry.Begin();
        int count;
        fixed (int* provinces = owned)
        fixed (ushort* owners = map.ProvinceToNation, states = map.ProvinceToState, result = output)
        fixed (bool* lakes = water, ruins = destroyed)
            count = dof_graph_kindred_regions_v1(graph._graph, (uint)slots, provinces, (uint)owned.Length,
                buyer, owners, states, lakes, ruins, result, (uint)capacity);
        if ((uint)count > (uint)capacity)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NativeError, start);
            return false;
        }
        KernelTelemetry.RecordSuccess(id, start, owned.Length);
        long apply = KernelTelemetry.Begin();
        for (int i = 0; i < count; i++) destination.Add(output[i]);
        KernelTelemetry.EndApply(id, apply);
        return true;
    }
}
