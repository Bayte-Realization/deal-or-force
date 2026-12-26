// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Numerics;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

/// <summary>One optional rebuild per changed set of territorial titles. All
/// buffers belong to the campaign and remain pinned only during the call.</summary>
internal sealed class NativeOpinionTerritory
{
    // One-based links leave the full signed domain available for modded ids.
    [StructLayout(LayoutKind.Sequential)]
    internal struct Actor
    {
        internal int Map, Id, PreviousTag;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Region(int Map, int Origin, int OwnerMap, int ClaimsEnd);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Home(int Claimant, int Map);

    [StructLayout(LayoutKind.Sequential)]
    private struct MapEntry
    {
        internal int Key, Direct, Parts;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Resolved
    {
        internal int Actor, NextPart;
    }

    private const string Export = "dof_opinion_disputes_v1";
    private const int Limit = 1 << 20;
    private const int NeedSpace = -2;

    internal static bool Available => NativeOpinionReview.Available &&
        NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapOpinionReview, Export, out _);

    private MapEntry[] _maps = Array.Empty<MapEntry>();
    private Resolved[] _owners = Array.Empty<Resolved>();
    private long[] _keys = Array.Empty<long>();

    internal bool Contains(long key)
    {
        var mask = _keys.Length - 1;
        var index = PairKeyComparer.Instance.GetHashCode(key) & mask;
        // The builder leaves at least one quarter of the table empty.
        while (_keys[index] != 0)
        {
            if (_keys[index] == key) return true;
            index = (index + 1) & mask;
        }
        return false;
    }

    internal unsafe bool TryBuild(TerritorialDisputeIndex.Snapshot data, long packStart)
    {
        if (data.Countries is < 1 or > Limit || data.States is < 1 or > Limit ||
            data.Titles > Limit || data.Homelands > Limit ||
            !NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapOpinionReview, Export, out var address))
            return false;

        // A region can contribute both its own index and its parent's. Reuse
        // the same map space for the first-owner lookup, even for sparse ids.
        int capacity = Math.Max(data.Countries * 2, data.States * 4);
        if (_maps.Length < capacity)
            _maps = new MapEntry[BitOperations.RoundUpToPowerOf2((uint)capacity)];
        if (_owners.Length < data.States) _owners = new Resolved[data.States + 64];
        if (_keys.Length == 0)
        {
            int estimate = Math.Max(64, (data.Titles + data.Homelands) * 3 / 2);
            _keys = new long[BitOperations.RoundUpToPowerOf2((uint)estimate)];
        }

        const KernelId id = KernelId.OpinionDisputes;
        KernelTelemetry.EndPack(id, packStart);
        var call = (delegate* unmanaged[Cdecl]<Actor*, int, Region*, int, int*, int, Home*, int,
            MapEntry*, int, Resolved*, long*, int, int>)address;
        var timer = KernelTelemetry.Begin();
        while (true)
        {
            int result;
            fixed (Actor* actors = data.Actors)
            fixed (Region* regions = data.Regions)
            fixed (int* claims = data.Claims)
            fixed (Home* homes = data.Homes)
            fixed (MapEntry* table = _maps)
            fixed (Resolved* owned = _owners)
            fixed (long* pairs = _keys)
                result = call(actors, data.Countries, regions, data.States, claims, data.Titles,
                    homes, data.Homelands, table, _maps.Length, owned, pairs, _keys.Length);
            if ((uint)result <= (uint)(_keys.Length * 3 / 4))
            {
                KernelTelemetry.RecordSuccess(id, timer, data.States);
                return true;
            }
            // Duplicate tags or many partitions can outgrow the estimate.
            if (result != NeedSpace || _keys.Length >= 4 * Limit)
            {
                KernelTelemetry.RecordFallback(id, KernelFallbackReason.NativeError, timer, data.States);
                return false;
            }
            _keys = new long[_keys.Length * 2];
        }
    }
}
