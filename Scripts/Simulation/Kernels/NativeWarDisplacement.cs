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
        ReadEnvFlag("DOF_NATIVE_WAR_DISPLACEMENT", false);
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
    private int _rowCount;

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
        Regions.Clear();
        Order.Clear();
        Keys.Clear();
        if (Rows is not null) ArrayPool<Resident>.Shared.Return(Rows);
        if (Events is not null) ArrayPool<Transfer>.Shared.Return(Events);
        Rows = null;
        Events = null;
    }

    internal void Reserve(int residents)
    {
        _rowCount = residents;
        Rows = ArrayPool<Resident>.Shared.Rent(Math.Min(Limit, Math.Max(128, residents + residents / 4)));
        Events = ArrayPool<Transfer>.Shared.Rent(Math.Max(256, residents * 2));
    }

    internal unsafe bool Compute(nint address, Defines rules, int cultures, long pack)
    {
        int count = Math.Max(64, _rowCount * 2);
        int slots = (int)BitOperations.RoundUpToPowerOf2((uint)count);
        var buckets = ArrayPool<int>.Shared.Rent(slots);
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
                KernelTelemetry.RecordFallback(Kernel, status is -2 or -3 ?
                    KernelFallbackReason.ScratchMissing : KernelFallbackReason.InvalidArgs, start, _rowCount);
                return false;
            }
            KernelTelemetry.RecordSuccess(Kernel, start, _rowCount);
            return true;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(buckets);
            ArrayPool<int>.Shared.Return(byCulture);
            ArrayPool<long>.Shared.Return(weights);
        }
    }
}
