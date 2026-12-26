// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

// No controllers, membership or diplomatic answer survives a capture or a
// command between two slices. Only the map directory's row order is reusable.
internal static partial class NativePassage
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Host
    {
        internal int Nation, Map, Overlord;
    }

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_passage_candidates_v1(Host* hosts, uint count,
        int* sides, uint sideCount, int* grants, uint grantCount, int guest, int home,
        int overlord, byte* flags, uint nations, int* result);

    private sealed class Scratch
    {
        internal Host[] Hosts = Array.Empty<Host>();
        internal byte[] Flags = Array.Empty<byte>();
        internal int[] Rows = Array.Empty<int>();
        internal readonly List<int> Sides = new(64);
        internal readonly List<int> Grants = new(32);

        internal void Start(int nations)
        {
            Sides.Clear();
            Grants.Clear();
            if (Flags.Length >= nations) return;
            int slots = Math.Max(nations, Math.Min(65536, Flags.Length * 2));
            Flags = new byte[slots];
            Rows = new int[slots];
        }
    }

    [ThreadStatic] private static Scratch? _scratch;

    internal static bool Enabled(Campaign c) =>
        c.Nations.Count is >= 256 and <= 65536 && NativeKernelsLoader.EnablePassage &&
        NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapPassage);

    internal static unsafe bool TryFill(Campaign c, int guest, Nation own, ISet<ushort> allowed)
    {
        const KernelId id = KernelId.Passage;
        int nations = c.Nations.Count;
        if ((uint)guest >= (uint)nations || allowed is not HashSet<ushort>) return false;
        long pack = KernelTelemetry.Begin();
        var box = _scratch ??= new Scratch();
        box.Start(nations);
        var wars = Warfare.LiveWars(c);
        for (int i = 0; i < wars.Count; i++)
        {
            var war = wars[i];
            if (war.Ended) continue;
            bool attacking = war.IsAttacking(guest);
            if (!attacking && !war.IsDefending(guest)) continue;
            foreach (int ally in war.Side(attacking))
                if (ally >= 0) box.Sides.Add(ally);
            foreach (int foe in war.Side(!attacking))
                if (foe >= 0) box.Sides.Add(~foe);
        }

        var index = c.NationsByMapIndex();
        if (index.Count > nations || index.Count == 0) return false;
        if (FrontPassageEnabled && NativeKernelsLoader.TryOptionalExport(
            NativeKernelsLoader.CapPassage, "dof_front_passage_v2", out var entry))
        {
            DiplomaticRelation.PossiblePassageHosts(box.Grants, guest);
            return FillFrontPassage(c, guest, own, allowed, box, index, entry, pack);
        }

        DiplomaticRelation.PossiblePassageHosts(box.Grants);
        if (box.Hosts.Length < nations) box.Hosts = new Host[box.Flags.Length];
        var hosts = box.Hosts;
        int count = 0;
        foreach (var pair in index)
        {
            var host = pair.Value;
            if (host is null) return false;
            hosts[count++] = new Host { Nation = host.Id, Map = pair.Key,
                Overlord = host.IsSubject ? host.OverlordId : -1 };
        }
        int overlord = own.IsSubject ? own.OverlordId : -1;
        var rows = box.Rows;
        var sides = CollectionsMarshal.AsSpan(box.Sides);
        var grants = CollectionsMarshal.AsSpan(box.Grants);
        KernelTelemetry.EndPack(id, pack);
        long start = KernelTelemetry.Begin();
        int found;
        int zero = 0;
        fixed (Host* h = hosts)
        fixed (int* s = sides, g = grants, r = rows)
        fixed (byte* f = box.Flags)
            found = dof_passage_candidates_v1(h, (uint)count, s != null ? s : &zero, (uint)sides.Length,
                g != null ? g : &zero, (uint)grants.Length, guest, own.MapIndex, overlord, f, (uint)nations, r);
        return Apply(c, guest, own, allowed, rows, hosts, count, found, id, start, count);
    }

    private static bool Apply(Campaign c, int guest, Nation own, ISet<ushort> allowed, int[] rows,
        Host[] hosts, int count, int found, KernelId id, long start, int elements)
    {
        if ((uint)found > (uint)count)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NativeError, start);
            return false;
        }
        int previous = -1;
        for (int k = 0; k < found; k++)
        {
            int row = rows[k] < 0 ? ~rows[k] : rows[k];
            if (row <= previous || row >= count)
            {
                KernelTelemetry.RecordFallback(id, KernelFallbackReason.NativeError, start);
                return false;
            }
            previous = row;
        }
        KernelTelemetry.RecordSuccess(id, start, elements);
        long apply = KernelTelemetry.Begin();
        for (int k = 0; k < found; k++)
        {
            int row = rows[k];
            var host = hosts[row < 0 ? ~row : row];
            if (host.Map != own.MapIndex)
            {
                var relation = CampaignDiplomacy.Peek(c, guest, host.Nation);
                if (relation?.Stance == DiplomaticStance.AtWar) continue;
                if (row < 0 && relation?.GrantsMilitaryAccess(host.Nation) != true) continue;
            }
            allowed.Add((ushort)host.Map);
        }
        KernelTelemetry.EndApply(id, apply);
        return true;
    }
}
