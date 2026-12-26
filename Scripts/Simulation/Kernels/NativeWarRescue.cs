// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

internal static class NativeWarRescue
{
    internal static bool Enabled { get; set; } = Requested();

    private static bool Requested()
    {
        var flag = Environment.GetEnvironmentVariable("DOF_NATIVE_WAR_RESCUE");
        return flag != "0" && !string.Equals(flag, "false", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class Scratch
    {
        internal int[] Patrons = Array.Empty<int>();
        internal int[] Candidates = Array.Empty<int>();
        internal byte[] Roles = Array.Empty<byte>();
        internal readonly List<int> Ties = new(32);

        internal void Prepare(int n)
        {
            Ties.Clear();
            if (Patrons.Length >= n) return;
            int capacity = Math.Max(n, Math.Min(65536, 2 * Patrons.Length));
            Patrons = new int[capacity];
            Candidates = new int[capacity];
            Roles = new byte[capacity];
        }
    }

    [ThreadStatic] private static Scratch? _scratch;

    // Slots in campaign order, borrowed until the next appeal on this thread.
    // No answer is reused: a surrender, treaty, new subject or delegation can
    // change the next appeal even during the same diplomatic pass.
    internal static unsafe bool TryCandidates(Campaign c, Nation requester, StrategicWar war,
        bool domestic, bool nuclear, IReadOnlyList<int>? defence, out ReadOnlySpan<int> candidates)
    {
        candidates = default;
        const KernelId id = KernelId.WarRescue;
        int n = c.Nations.Count;
        if ((!domestic && !nuclear) || n is < 128 or > 65536) return false;
        if (!Enabled || !NativeKernelsLoader.EnableDiplomacyDefault)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.FlagDisabled, 0, n);
            return false;
        }
        if (!NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapAiDiplomacyPrecheck,
                "dof_war_rescue_candidates_v1", out var entry))
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NoCapability, 0, n);
            return false;
        }

        long pack = KernelTelemetry.Begin();
        var box = _scratch ??= new Scratch();
        box.Prepare(n);
        var ties = box.Ties;
        // A non-negative tie is a sworn ally. A complemented id is already
        // fighting, which takes precedence over any number of treaties.
        if (war.AttackerId >= 0) ties.Add(~war.AttackerId);
        if (war.DefenderId >= 0) ties.Add(~war.DefenderId);
        foreach (var member in war.AttackerAllies) if (member >= 0) ties.Add(~member);
        foreach (var member in war.DefenderAllies) if (member >= 0) ties.Add(~member);
        if (nuclear && defence is not null)
            for (var i = 0; i < defence.Count; i++)
                if (defence[i] >= 0) ties.Add(defence[i]);

        // -2 denotes an unavailable government, -1 an independent country.
        // Old or modded rosters with non-positional ids use the reference walk.
        var patrons = box.Patrons;
        for (int i = 0; i < n; i++)
        {
            var donor = c.Nations[i];
            if (donor.Id != i)
            {
                KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs, pack, n);
                return false;
            }
            if (donor.Population <= 0 || donor.IsHuman || donor.Movement is not null)
            {
                patrons[i] = -2;
                continue;
            }
            patrons[i] = donor.OverlordId >= 0 && donor.IsSubject ? donor.OverlordId : -1;
            if (nuclear && CampaignDiplomacy.Peek(c, requester.Id, i)?.Stance == DiplomaticStance.Allied)
                ties.Add(i);
        }

        uint policy = (domestic ? 1u : 0u) | (nuclear ? 2u : 0u);
        int protector = requester.IsSubject ? requester.OverlordId : -1;
        var call = (delegate* unmanaged[Cdecl]<int*, uint, int*, uint, int, int, uint, byte*, int*, int>)entry;
        var claims = CollectionsMarshal.AsSpan(ties);
        KernelTelemetry.EndPack(id, pack);
        var start = KernelTelemetry.Begin();
        int count, empty = 0;
        fixed (int* owners = patrons, raw = claims, rows = box.Candidates)
        fixed (byte* roles = box.Roles)
            count = call(owners, (uint)n, raw != null ? raw : &empty, (uint)claims.Length,
                requester.Id, protector, policy, roles, rows);
        if ((uint)count > (uint)n)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NativeError, start, n);
            return false;
        }
        KernelTelemetry.RecordSuccess(id, start, n);
        candidates = box.Candidates.AsSpan(0, count);
        return true;
    }
}
