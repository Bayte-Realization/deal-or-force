// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

public static partial class NativeKernelsLoader
{
    internal static bool EnableWarDisplacement { get; set; } =
        ReadEnvFlag("DOF_NATIVE_WAR_DISPLACEMENT", true);
}

/// <summary>Temporary weekly population and reconstruction review. A failed
/// native call can only change these buffers. The caller publishes a complete
/// country window in order on the simulation thread.</summary>
internal sealed class NativeWarDisplacement
{
    internal const int Limit = 1 << 20;
    internal const int Safe = 1, HomeOwner = 2, Read = 4, Dirty = 8;
    internal const int ClearLedger = 16, AdoptOwner = 32, Returned = 64;
    internal const uint Settled = uint.MaxValue;
    internal const KernelId Kernel = KernelId.WarDisplacement;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Actor
    {
        public int First, End, AbroadEnd, Worst, EventEnd;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Region
    {
        public long Population;
        public float Damage, Living, Recovery;
        public int Flags, First, Count, Tail, Actor, KeyStart, KeyCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Resident
    {
        public ulong Kind;
        public long Size;
        public int Next, SameHash, SameCulture;
        public uint Address;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Ledger
    {
        public long Waiting, Found;
        public int Culture, First, Last;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Transfer
    {
        public uint Source, Destination;
        public long People;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Window
    {
        public Actor* Actors;
        public Region* Regions;
        public int* Order;
        public Resident* Rows;
        public Ledger* Keys;
        public Transfer* Events;
        public int* Buckets;
        public int* ByCulture;
        public long* Weights;
        public int ActorCount, RegionCount, OrderCount, RowCount, RowCapacity;
        public int KeyCount, EventCapacity, BucketCount, Cultures;
        public float SafeBelow, ReturnShare, FleeShare, StayHome, LivingLoss;
    }

    internal readonly List<Actor> Actors = new();
    internal readonly List<Region> Regions = new();
    internal readonly List<int> Order = new();
    internal readonly List<Ledger> Keys = new();
    internal Resident[] Rows;
    internal Transfer[] Events;
    private Resident[] _residents;
    private Transfer[] _events;
    private int[] _buckets;
    private int _rowCount, _rowReserve, _eventReserve;
    internal bool CanRetry => _rowReserve > 0 || _eventReserve > 0;

    internal static bool Available(out nint address)
    {
        address = 0;
        return NativeKernelsLoader.EnableWarDisplacement &&
            NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapDemographyCensus,
                "dof_war_displacement_v1", out address);
    }

    internal void Clear()
    {
        Actors.Clear();
        Order.Clear();
        _rowReserve = _eventReserve = 0;
        ResetData();
    }

    internal void ResetData()
    {
        Regions.Clear();
        Keys.Clear();
        if (Rows is not null && Rows != _residents) ArrayPool<Resident>.Shared.Return(Rows);
        if (Events is not null && Events != _events) ArrayPool<Transfer>.Shared.Return(Events);
        Rows = null;
        Events = null;
    }

    // Keep a single ordinary window per campaign while displacement
    // remains widespread. Let the pool handle exceptional fan-outs.
    // The local arrays (residents, events, alias checks, buckets) use
    // less than 2 MiB together even at their caps on a 64-bit platform.
    internal static T[] Borrow<T>(ref T[] scratch, int size)
    {
        if (size > 32768) return ArrayPool<T>.Shared.Rent(size);
        if (scratch is null || scratch.Length < size)
            scratch = new T[BitOperations.RoundUpToPowerOf2((uint)size)];
        return scratch;
    }

    internal void Reserve(int residents)
    {
        _rowCount = residents;
        int minimum = Math.Max(128, residents + residents / 4);
        Rows = Borrow(ref _residents, Math.Max(_rowReserve, Math.Min(Limit, minimum)));
        Events = Borrow(ref _events, Math.Max(_eventReserve, Math.Max(256, minimum)));
        _rowReserve = _eventReserve = 0;
    }

    // Older v1 libraries stop at the first event that doesn't fit. Newer
    // ones also return the exact length in the last actor's end offset.
    private void CapacityHint(int status)
    {
        if (status == -2 && Rows.Length < Limit)
        {
            _rowReserve = Math.Min(Limit, Math.Max(4096, Rows.Length * 2));
            _eventReserve = Math.Max(Events.Length, _rowReserve);
        }
        else if (status == -3 && Events.Length < 4 * Limit)
        {
            int needed = Actors[^1].EventEnd;
            _eventReserve = Math.Min(4 * Limit, needed > Events.Length ? needed : Events.Length * 2);
        }
    }

    internal unsafe bool Compute(nint address, Defines rules, int cultures, long pack)
    {
        int count = Math.Max(64, _rowCount);
        int slots = (int)BitOperations.RoundUpToPowerOf2((uint)count);
        var buckets = Borrow(ref _buckets, slots);
        var byCulture = ArrayPool<int>.Shared.Rent(cultures);
        var weights = ArrayPool<long>.Shared.Rent(Order.Count);
        try
        {
            var call = (delegate* unmanaged[Cdecl]<Window*, int>)address;
            KernelTelemetry.EndPack(Kernel, pack);
            long start = KernelTelemetry.Begin();
            int status;
            fixed (Actor* actors = CollectionsMarshal.AsSpan(Actors))
            fixed (Region* regions = CollectionsMarshal.AsSpan(Regions))
            fixed (int* order = CollectionsMarshal.AsSpan(Order))
            fixed (Resident* rows = Rows)
            fixed (Ledger* keys = CollectionsMarshal.AsSpan(Keys))
            fixed (Transfer* events = Events)
            fixed (int* heads = buckets, labels = byCulture)
            fixed (long* room = weights)
            {
                var window = new Window
                {
                    Actors = actors, Regions = regions, Order = order, Rows = rows, Keys = keys,
                    Events = events, Buckets = heads, ByCulture = labels, Weights = room,
                    ActorCount = Actors.Count, RegionCount = Regions.Count, OrderCount = Order.Count,
                    RowCount = _rowCount, RowCapacity = Rows.Length, KeyCount = Keys.Count,
                    EventCapacity = Events.Length, BucketCount = slots, Cultures = cultures,
                    SafeBelow = rules.WarDamageSafeBelow, ReturnShare = rules.WarDamageReturnPerWeek,
                    FleeShare = rules.WarDamageFleePerWeek, StayHome = rules.WarDamageRefugeesStayHome,
                    LivingLoss = rules.WarDamageLivingPerWeek
                };
                status = call(&window);
            }
            if (status != 1)
            {
                CapacityHint(status);
                KernelTelemetry.RecordFallback(Kernel, status is -2 or -3 ?
                    KernelFallbackReason.ScratchMissing : KernelFallbackReason.InvalidArgs, start, _rowCount);
                return false;
            }
            KernelTelemetry.RecordSuccess(Kernel, start, _rowCount);
            return true;
        }
        finally
        {
            if (buckets != _buckets) ArrayPool<int>.Shared.Return(buckets);
            ArrayPool<int>.Shared.Return(byCulture);
            ArrayPool<long>.Shared.Return(weights);
        }
    }
}
