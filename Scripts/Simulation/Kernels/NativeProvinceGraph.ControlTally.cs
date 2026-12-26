// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

public sealed partial class NativeProvinceGraph
{
    internal static bool ControlTallyEnabled { get; set; } = ControlTallyRequested();

    private static bool ControlTallyRequested()
    {
        var value = Environment.GetEnvironmentVariable("DOF_NATIVE_CONTROL_TALLY");
        return value != "0" && !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Opposition
    {
        internal uint Previous, First, End;
    }

    // Owned by the campaign. One reference to the opposite roster per side
    // member, with no expansion into every possible pair of opponents.
    internal sealed class ControlBuffers
    {
        internal readonly List<ushort> Rosters = new();
        internal uint[] Heads = Array.Empty<uint>();
        internal Opposition[] Links = Array.Empty<Opposition>();

        internal int Pack(Campaign campaign)
        {
            var flags = Rosters;
            flags.Clear();
            int max = 0;
            foreach (var war in Warfare.OpenWars(campaign))
            {
                if (war.Ended) continue;
                int start = flags.Count;
                flags.Add(0);
                flags.Add(0);
                Add(war.AttackerId);
                foreach (var ally in war.AttackerAllies) Add(ally);
                int middle = flags.Count;
                Add(war.DefenderId);
                foreach (var ally in war.DefenderAllies) Add(ally);
                int attackers = middle - start - 2, defenders = flags.Count - middle;
                if (attackers > ushort.MaxValue || defenders > ushort.MaxValue) return 0;
                flags[start] = (ushort)attackers;
                flags[start + 1] = (ushort)defenders;
            }

            // The empty ledger also needs a non-null pointer.
            if (Heads.Length <= max) Heads = new uint[Math.Min(65536, max + 129)];
            if (Links.Length < flags.Count || Links.Length == 0) Links = new Opposition[flags.Count + 64];
            return max + 1;

            void Add(int id)
            {
                if (campaign.NationById(id) is not { } nation) return;
                ushort flag = (ushort)nation.MapIndex;
                flags.Add(flag);
                if (flag > max) max = flag;
            }
        }
    }

    internal static unsafe bool TryControlTally(Campaign campaign, ControlTally.TallyState tally)
    {
        const KernelId id = KernelId.ControlTally;
        if (!ControlTallyEnabled || !NativeKernelsLoader.EnableWartimeGraphDefault)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.FlagDisabled);
            return false;
        }
        if (!NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapWartimeGraph,
                "dof_control_tally_v1", out var entry))
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NoCapability);
            return false;
        }

        long start = KernelTelemetry.Begin();
        var map = campaign.ProvinceMap;
        var controllers = campaign.ProvinceController;
        int n = map.ProvinceCount + 1;
        var graph = ForMap(map);
        if (graph is null || graph._graph.IsInvalid || graph._graph.IsClosed ||
            graph._adjacencyRevision != map.AdjacencyRevision || graph._provinceCount != n ||
            controllers.Length != n || map.ProvinceToNation.Length < n ||
            tally.RegionOwner.Length != 65536 || tally.ByRegion.Length != 65536)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs, start);
            return false;
        }
        var buffers = tally.NativeBuffers ??= new ControlBuffers();
        int length = buffers.Pack(campaign);
        if (length == 0)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs, start);
            return false;
        }

        var words = CollectionsMarshal.AsSpan(buffers.Rosters);
        var spills = graph._workspace.Value!.OutProvinces;
        var owners = map.ProvinceToNation;
        var states = map.ProvinceToState;
        var call = (delegate* unmanaged[Cdecl]<nint, ushort*, ushort*, ushort*, uint,
            ushort*, uint, uint*, uint, Opposition*, ushort*, RegionControl*, uint, int*, int>)entry;
        KernelTelemetry.EndPack(id, start);
        start = KernelTelemetry.Begin();
        int count;
        ushort zero = 0;
        fixed (ushort* owner = owners, state = states, controller = controllers, flags = words, first = tally.RegionOwner)
        fixed (uint* heads = buffers.Heads)
        fixed (Opposition* links = buffers.Links)
        fixed (RegionControl* rows = tally.ByRegion)
        fixed (int* spill = spills)
            count = call(graph._graph.DangerousGetHandle(), owner, state, controller, (uint)n,
                flags != null ? flags : &zero, (uint)words.Length, heads, (uint)length, links,
                first, rows, (uint)tally.ByRegion.Length, spill);
        GC.KeepAlive(graph);

        if ((uint)count >= (uint)n)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NativeError, start);
            return false;
        }
        int previous = 0;
        for (int i = 0; i < count; i++)
        {
            int p = (int)((uint)spills[i] >> 2);
            if (p <= previous || p >= n || (spills[i] & 3) == 2 || owners[p] == 0 || states[p] == 0 ||
                owners[p] == tally.RegionOwner[states[p]] || ((spills[i] & 1) != 0) != (controllers[p] == owners[p]))
            {
                KernelTelemetry.RecordFallback(id, KernelFallbackReason.NativeError, start);
                return false;
            }
            previous = p;
        }
        KernelTelemetry.RecordSuccess(id, start, n - 1);
        long apply = KernelTelemetry.Begin();
        tally.SplitRegions.Clear();
        for (int i = 0; i < count; i++)
        {
            int value = spills[i], p = (int)((uint)value >> 2);
            ref var row = ref ControlTally.Slot(tally, owners[p], states[p]);
            row.Provinces++;
            row.Held += value & 1;
            row.Bordered += (value >> 1) & 1;
        }
        KernelTelemetry.EndApply(id, apply);
        return true;
    }
}
