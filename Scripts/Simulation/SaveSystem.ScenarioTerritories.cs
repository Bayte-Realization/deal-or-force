using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

public static partial class SaveSystem
{
    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_scenario_territories_v1(
        ushort* owners, int count, int slots, int* starts, int* ids);

    // Every nation gets its own array, even where it holds no land. Preserve the
    // nation's position in the document and ascending province IDs within each row.
    private static Dictionary<string, int[]> ScenarioTerritoriesForExport(Campaign campaign, ushort[] owners)
    {
        int count = campaign.ProvinceMap.ProvinceCount;
        int slots = 1;
        foreach (var nation in campaign.Nations)
            if ((uint)nation.MapIndex <= ushort.MaxValue) slots = Math.Max(slots, nation.MapIndex + 1);
        var result = new Dictionary<string, int[]>(campaign.Nations.Count);
        var counts = ArrayPool<int>.Shared.Rent(slots + 1);
        try
        {
            if (NativeKernelsLoader.EnableScenarioTerritories && count > 0 && owners.Length > count &&
                NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapScenarioTerritories) &&
                TryGroupTerritories(campaign, owners, count, slots, counts, result))
                return result;

            var rows = new int[slots][];
            Array.Clear(counts, 0, slots);
            for (int p = 1; p <= count; p++)
                if (owners[p] < slots) counts[owners[p]]++;
            foreach (var nation in campaign.Nations)
            {
                int owner = nation.MapIndex;
                var row = (uint)owner >= slots || counts[owner] == 0 ? Array.Empty<int>()
                    : rows[owner] ??= new int[counts[owner]];
                result.Add(nation.Tag, row);
            }
            for (int p = count; p > 0; p--)
            {
                int owner = owners[p];
                if (owner < slots && rows[owner] is { } row) row[--counts[owner]] = p;
            }
            return result;
        }
        finally { ArrayPool<int>.Shared.Return(counts); }
    }

    private static unsafe bool TryGroupTerritories(Campaign campaign, ushort[] owners, int count, int slots,
        int[] starts, Dictionary<string, int[]> result)
    {
        var ids = ArrayPool<int>.Shared.Rent(count);
        try
        {
            fixed (ushort* input = owners)
            fixed (int* offsets = starts)
            fixed (int* grouped = ids)
                if (dof_scenario_territories_v1(input, count, slots, offsets, grouped) != 0) return false;
            foreach (var nation in campaign.Nations)
            {
                int owner = nation.MapIndex;
                var row = (uint)owner >= slots ? Array.Empty<int>()
                    : ids.AsSpan(starts[owner], starts[owner + 1] - starts[owner]).ToArray();
                result.Add(nation.Tag, row);
            }
            return true;
        }
        finally { ArrayPool<int>.Shared.Return(ids); }
    }
}
