// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

public static partial class NativeKernelsLoader
{
    internal static bool EnableHomelandReview { get; set; } =
        ReadEnvFlag("DOF_NATIVE_HOMELAND_REVIEW", true);
}

/// <summary>A single ordered day of title reviews. All slots are local to
/// this call. No string, state or nation object crosses the boundary.</summary>
internal sealed class NativeHomelandReview
{
    internal const int Limit = 1 << 20;
    internal const int Track = 1, Share = 2, Settled = 3;
    internal const KernelId Kernel = KernelId.HomelandReview;

    internal static bool Available(out nint address)
    {
        address = 0;
        return NativeKernelsLoader.EnableHomelandReview &&
            NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapDemographyCensus,
                "dof_homeland_review_v1", out address);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Holder
    {
        public int Country, Start, HomeEnd, RenouncedEnd, HeldEnd;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Region
    {
        public int Map, Origin, Nation, Tracked, Since, Owner, AcceptanceOf;
        public float Acceptance, Radicalism;
        public int CoreStart, CoreEnd, Decision, First, End;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Frame
    {
        public Holder* Holders;
        public int* Titles;
        public Region* Regions;
        public int* Claims;
        public int HolderCount, TitleCount, RegionCount, ClaimCapacity;
        public int Today, Years, Fade;
        public float Calm;
    }

    internal readonly List<Holder> Holders = new();
    internal readonly List<int> Titles = new();
    internal readonly List<Region> Regions = new();
    internal int[] Claims = Array.Empty<int>();

    internal void Clear()
    {
        Holders.Clear();
        Titles.Clear();
        Regions.Clear();
    }

    internal unsafe bool Review(Campaign c, nint address, long pack)
    {
        int count = Regions.Count;
        if (count == 0 || Titles.Count == 0 || Holders.Count == 0) return false;
        int capacity = Math.Clamp(count * 2, 128, Limit);
        if (Claims.Length < capacity) Claims = new int[Math.Min(Limit, capacity + 32)];
        KernelTelemetry.EndPack(Kernel, pack);
        var call = (delegate* unmanaged[Cdecl]<Frame*, int>)address;
        long start = KernelTelemetry.Begin();
        int result;
        fixed (Holder* holders = CollectionsMarshal.AsSpan(Holders))
        fixed (int* titles = CollectionsMarshal.AsSpan(Titles), claims = Claims)
        fixed (Region* regions = CollectionsMarshal.AsSpan(Regions))
        {
            var frame = new Frame
            {
                Holders = holders, Titles = titles, Regions = regions, Claims = claims,
                HolderCount = Holders.Count, TitleCount = Titles.Count, RegionCount = count, ClaimCapacity = Claims.Length,
                Today = c.ElapsedDays, Years = c.Defines.HomelandIntegrationYears, Fade = c.Defines.HomelandFadeYears,
                Calm = c.Defines.HomelandIntegrationCalmRadicalism
            };
            result = call(&frame);
        }
        if ((uint)result > (uint)Claims.Length)
        {
            KernelTelemetry.RecordFallback(Kernel, result == -3 ? KernelFallbackReason.ScratchMissing :
                KernelFallbackReason.InvalidArgs, start, count);
            return false;
        }
        KernelTelemetry.RecordSuccess(Kernel, start, count);
        return true;
    }
}
