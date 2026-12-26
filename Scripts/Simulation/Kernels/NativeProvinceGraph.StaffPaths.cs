// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System;

namespace DealOrForce.Simulation.Kernels;

public sealed partial class NativeProvinceGraph
{
    internal static bool StaffPathsEnabled { get; set; } = StaffPathsRequested();

    private static bool StaffPathsRequested()
    {
        var flag = Environment.GetEnvironmentVariable("DOF_NATIVE_STAFF_PATHS");
        return flag != "0" && !string.Equals(flag, "false", StringComparison.OrdinalIgnoreCase);
    }

    // The returned prefix is borrowed until this thread's next graph call.
    // The immutable CSR keeps map order. Live ownership, access, water and
    // destruction layers are supplied on every search, even within a day.
    internal static unsafe bool TryStaffFlood(ProvinceTopology map, ushort[] controllers, bool[] access,
        int root, int target, int generation, int[] marks, int[] links, out ReadOnlySpan<int> visited)
    {
        visited = default;
        const KernelId id = KernelId.StaffPaths;
        if (!StaffPathsEnabled || !NativeKernelsLoader.EnableWartimeGraphDefault)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.FlagDisabled);
            return false;
        }
        if (!NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapWartimeGraph,
                "dof_staff_paths_v1", out var entry))
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NoCapability);
            return false;
        }

        long start = KernelTelemetry.Begin();
        var graph = ForMap(map);
        int n = map.Neighbors.Length;
        if (graph is null || graph._graph.IsInvalid || graph._adjacencyRevision != map.AdjacencyRevision ||
            graph._provinceCount != n || n != map.ProvinceCount + 1 || controllers.Length < n || access.Length == 0 ||
            map.WaterByProvince is not { } water || water.Length < n ||
            map.DestroyedByProvince is not { } destroyed || destroyed.Length < n ||
            marks.Length < n || links.Length < n || ReferenceEquals(marks, links))
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs, start);
            return false;
        }
        var queue = graph._workspace.Value!.OutProvinces;
        var call = (delegate* unmanaged[Cdecl]<nint, ushort*, bool*, bool*, uint, bool*, uint,
            int, int, int, int*, int*, int*, int>)entry;
        KernelTelemetry.EndPack(id, start);
        start = KernelTelemetry.Begin();
        int count;
        fixed (ushort* control = controllers)
        fixed (bool* lakes = water, ruins = destroyed, permitted = access)
        fixed (int* seen = marks, parents = links, output = queue)
            count = call(graph._graph.DangerousGetHandle(), control, lakes, ruins, (uint)n,
                permitted, (uint)Math.Min(access.Length, ushort.MaxValue + 1), root, target, generation,
                seen, parents, output);
        GC.KeepAlive(graph);

        if ((uint)(count - 1) >= (uint)n)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NativeError, start);
            return false;
        }
        KernelTelemetry.RecordSuccess(id, start, count);
        visited = queue.AsSpan(0, count);
        return true;
    }
}
