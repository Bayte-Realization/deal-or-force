// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

/// <summary>Two ordered reviews use the same directed commitments and war
/// membership tables. All storage belongs to this campaign and is reused.</summary>
internal sealed partial class NativeAllianceReview
{
    private const string Review = "dof_alliance_review_v1";
    private const string Shifts = "dof_alliance_shifts_v1";
    private const int MaxPairs = 524_288;
    private const int MaxWords = 2_097_152;
    private const uint Allied = 1, Rival = 2, ProtectsA = 4, ProtectsB = 8;
    private const uint HumanA = 16, HumanB = 32, LivingA = 64, LivingB = 128;

    internal static bool Enabled { get; set; } =
        Environment.GetEnvironmentVariable("DOF_NATIVE_ALLIANCE_REVIEW")?.ToLowerInvariant() is "1" or "true";
    internal static bool Available => Resolve(Review, out _) && Resolve(Shifts, out _);

    private static bool Resolve(string symbol, out nint address)
    {
        address = 0;
        return Enabled && NativeOpinionReview.Available &&
            NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapOpinionReview, symbol, out address);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Pair
    {
        internal int A, B;
        internal uint Flags;

        internal bool Read(Campaign c, DiplomaticRelation relation, out Nation a, out Nation b)
        {
            A = relation.A;
            B = relation.B;
            a = c.NationById(A);
            b = c.NationById(B);
            if (a is null || b is null || A == B) return false;
            Flags = (a.IsHuman ? HumanA : 0) | (b.IsHuman ? HumanB : 0);
            return true;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Member
    {
        internal int Country, Side;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Frame
    {
        internal int Countries, Count, Wars, Members, LinkWords, MapWords;
        internal void* Rows;
        internal void* Decisions;
        internal Member* Parties;
        internal uint* Links;
        internal ulong* Maps;
    }

    private uint[] _links = Array.Empty<uint>();
    private ulong[] _maps = Array.Empty<ulong>();
    private Member[] _parties = Array.Empty<Member>();
    private int _warCount, _memberCount;

    private static void Fit<T>(ref T[] items, int count) where T : unmanaged
    {
        if (items.Length < count) items = new T[Math.Max(64, Math.Max(count, items.Length * 2))];
    }

    private bool Prepare(IReadOnlyList<StrategicWar> wars, int countries, int count)
    {
        if (countries is < 1 or > 65_536 || count is < 1 or > MaxPairs) return false;
        int participants = 0;
        _warCount = 0;
        for (int i = 0; i < wars.Count; i++)
        {
            var war = wars[i];
            if (war.Ended) continue;
            if (war.AttackerId < 0 || war.DefenderId < 0) return false;
            participants += 2 + war.AttackerAllies.Count + war.DefenderAllies.Count;
            if (++_warCount > 4096 || (uint)participants > 1_048_576) return false;
        }

        // Two bit planes per country for each block of 64 wars. The tail
        // stores rival keys. Links hold adjacency heads, removals and two
        // possible directed edges per relationship.
        int mapWords = countries * 2 * ((_warCount + 63) / 64) + count;
        if (mapWords > MaxWords) return false;
        Fit(ref _maps, mapWords);
        Fit(ref _links, countries + count * 3);
        Fit(ref _parties, participants);
        PackWars(wars);
        return true;
    }

    private void PackWars(IReadOnlyList<StrategicWar> wars)
    {
        _memberCount = 0;
        int side = 0;
        for (int i = 0; i < wars.Count; i++)
        {
            var war = wars[i];
            if (war.Ended) continue;
            foreach (int id in war.Side(true))
                _parties[_memberCount++] = new Member { Country = id, Side = side };
            foreach (int id in war.Side(false))
                _parties[_memberCount++] = new Member { Country = id, Side = side + 1 };
            side += 2;
        }
    }

    private unsafe int Execute<TPolicy, TRow, TDecision>(nint address, TPolicy policy,
        TRow[] rows, TDecision[] decisions, int countries, int count)
        where TPolicy : unmanaged where TRow : unmanaged where TDecision : unmanaged
    {
        var call = (delegate* unmanaged[Cdecl]<void*, Frame*, int>)address;
        fixed (TRow* input = rows)
        fixed (TDecision* output = decisions)
        fixed (Member* parties = _parties)
        fixed (uint* links = _links)
        fixed (ulong* maps = _maps)
        {
            var frame = new Frame
            {
                Countries = countries, Count = count, Wars = _warCount, Members = _memberCount,
                LinkWords = countries + count * 3, MapWords = countries * 2 * ((_warCount + 63) / 64) + count,
                Rows = input, Decisions = output, Parties = parties, Links = links, Maps = maps
            };
            return call(&policy, &frame);
        }
    }
}
