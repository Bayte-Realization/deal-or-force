// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

public static partial class NativeKernelsLoader
{
    internal static bool EnableBrainDrain { get; set; } = ReadEnvFlag("DOF_NATIVE_BRAIN_DRAIN", false);
}

/// <summary>One regional pressure and destination forecast. Output lives
/// in scratch until the caller reaches each country in simulation order.</summary>
internal sealed class NativeBrainDrain
{
    internal const KernelId Kernel = KernelId.BrainDrain;
    internal const int Limit = 1 << 20;
    internal const int MaxPairs = 1 << 18;
    internal const uint War = 1, Retention = 2, Strict = 4, Cohesion = 8;
    internal const ushort Barred = 1, Friendly = 2;
    internal const int MaxHosts = 8192;

    internal static bool Available(out nint address)
    {
        address = 0;
        return NativeKernelsLoader.EnableBrainDrain && !ScenarioState.SuppressPopulationGroupsJson &&
            NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapDemographyCensus,
                "dof_brain_drain_v1", out address);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Origin
    {
        internal int Country, Start, End, Continent, Faith, Family, Primary;
        internal uint Policies;
        internal float Living, Inflation, Food;
        internal int Destination, TradeEnd;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Host
    {
        internal int Country, Continent, Faith, Family, Start, End;
        internal float Living, Stability, Productivity, OpenDoors, Labour;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Region
    {
        internal float Damage, Stress, Stability, Radicalism, Employment;
        internal float Divergence, Approval, Identity, Living, Literacy;
        internal int Universities, Labs, Active;
        internal float Pressure;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Link
    {
        // Low bits are the diplomatic status. The remaining bits index
        // full-precision values in one sender's trade list, 0 for no link.
        // Each sender has at most MaxHosts different trading partners here.
        private ushort _key;

        internal void TradeAt(int position) => _key = checked((ushort)(position << 2));

        internal void SetFlags(ushort flags) => _key = (ushort)((_key & ~3) | flags);
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Frame
    {
        internal Origin* Origins;
        internal Region* Regions;
        internal Host* Hosts;
        internal Link* Links;
        internal int* Peoples;
        internal float* Trades;
        internal int OriginCount, RegionCount, HostCount, LinkCount, PeopleCount, TradeCount;
        internal float Stability, Living;
    }

    internal readonly List<Origin> Origins = new();
    internal readonly List<Region> Regions = new();
    internal readonly List<Host> Hosts = new();
    internal readonly List<int> Peoples = new();
    internal readonly List<float> Trades = new();
    internal Link[] Links = Array.Empty<Link>();

    internal void Clear()
    {
        Origins.Clear();
        Regions.Clear();
        Hosts.Clear();
        Peoples.Clear();
        Trades.Clear();
    }

    internal bool Reserve()
    {
        long pairs = (long)Origins.Count * Hosts.Count;
        if (pairs is < 128 or > MaxPairs || Hosts.Count > MaxHosts) return false;
        int n = (int)pairs;
        if (Links.Length < n) Links = new Link[Math.Min(MaxPairs, n + Math.Max(128, n / 4))];
        else Array.Clear(Links, 0, n);
        return true;
    }

    internal unsafe bool Forecast(nint address, Defines rules, long pack)
    {
        int count = Origins.Count * Hosts.Count;
        if (address == 0 || count > Links.Length) return false;
        var call = (delegate* unmanaged[Cdecl]<Frame*, int>)address;
        KernelTelemetry.EndPack(Kernel, pack);
        long started = KernelTelemetry.Begin();
        int result;
        fixed (Origin* origins = CollectionsMarshal.AsSpan(Origins))
        fixed (Host* hosts = CollectionsMarshal.AsSpan(Hosts))
        fixed (Region* regions = CollectionsMarshal.AsSpan(Regions))
        fixed (int* peoples = CollectionsMarshal.AsSpan(Peoples))
        fixed (float* trades = CollectionsMarshal.AsSpan(Trades))
        fixed (Link* links = Links)
        {
            var frame = new Frame
            {
                Origins = origins, Hosts = hosts, Regions = regions, Links = links, Peoples = peoples, Trades = trades,
                OriginCount = Origins.Count, RegionCount = Regions.Count, HostCount = Hosts.Count,
                LinkCount = count, PeopleCount = Peoples.Count, TradeCount = Trades.Count,
                Stability = rules.BrainDrainStabilityThreshold, Living = rules.BrainDrainLivingThreshold
            };
            result = call(&frame);
        }
        if (result != Origins.Count)
        {
            KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.InvalidArgs, started, count);
            return false;
        }
        KernelTelemetry.RecordSuccess(Kernel, started, count);
        return true;
    }
}
