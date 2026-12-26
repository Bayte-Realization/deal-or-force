// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

public static partial class NativeKernelsLoader
{
    internal static bool EnableDemographyProtection { get; set; } =
        ReadEnvFlag("DOF_NATIVE_DEMOGRAPHY_PROTECTION", true);
}

/// <summary>One campaign's movement and homeland index for population folding.
/// The native pass sees only map IDs and source boundaries. Culture lookups use
/// the same mod definitions and the same ordinal comparisons as ordinary play.</summary>
internal sealed class NativeDemographyProtection
{
    private const int Limit = 1_048_576;
    private const KernelId Kernel = KernelId.DemographyProtection;
    [StructLayout(LayoutKind.Sequential)]
    private struct Link
    {
        public int Source, Next;
    }

    private readonly record struct Source(Nation Home, int First, int Count);
    private readonly List<Source> _sources = new();
    private readonly List<string> _peoples = new();
    private int[] _ends = Array.Empty<int>();
    private int[] _regions = Array.Empty<int>();
    private int[] _heads = Array.Empty<int>();
    private Link[] _links = Array.Empty<Link>();
    private int _entries;
    internal bool Ready { get; private set; }

    internal static bool Available(Campaign campaign, out nint address)
    {
        address = 0;
        return NativeKernelsLoader.EnableDemographyProtection &&
            campaign.States.Count is >= 32 and <= Limit / 4 &&
            NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapDemographyCensus,
                "dof_demography_protection_v1", out address);
    }

    internal void Reset()
    {
        _sources.Clear();
        _peoples.Clear();
        _entries = 0;
        Ready = false;
    }

    private bool Reserve(int count)
    {
        if (count < 0 || count > Limit - _entries || _sources.Count == Limit) return false;
        if (_entries + count > _regions.Length)
            Array.Resize(ref _regions, Math.Max(_entries + count,
                Math.Clamp(_regions.Length * 2, 1024, Limit)));
        if (_sources.Count >= _ends.Length)
            Array.Resize(ref _ends, Math.Max(256, _ends.Length * 2));
        _ends[_sources.Count] = _entries + count;
        return true;
    }

    internal bool Add(MovementState state, List<string> peoples)
    {
        if (peoples.Count > Limit - _peoples.Count ||
            !Reserve(state.Support.Count + state.Infiltrated.Count + 1)) return false;
        _sources.Add(new Source(null, _peoples.Count, peoples.Count));
        _peoples.AddRange(peoples);
        state.Support.Keys.CopyTo(_regions, _entries);
        _entries += state.Support.Count;
        state.Infiltrated.Keys.CopyTo(_regions, _entries);
        _entries += state.Infiltrated.Count;
        _regions[_entries++] = state.HeadquartersStateMapIndex;
        return true;
    }

    internal bool Add(Nation country, List<int> homeland)
    {
        if (!Reserve(homeland.Count)) return false;
        _sources.Add(new Source(country, 0, 0));
        homeland.CopyTo(_regions, _entries);
        _entries += homeland.Count;
        return true;
    }

    internal unsafe bool Build(nint address, int states, long pack)
    {
        if (_entries == 0) return false;
        int capacity = (int)BitOperations.RoundUpToPowerOf2((uint)states * 4);
        if (_heads.Length < capacity) _heads = new int[capacity];
        if (_links.Length < _entries) _links = new Link[_regions.Length];
        KernelTelemetry.EndPack(Kernel, pack);
        var call = (delegate* unmanaged[Cdecl]<int, int*, int, int*, int, int*, Link*, int>)address;
        long started = KernelTelemetry.Begin();
        int result;
        fixed (int* ends = _ends, regions = _regions, heads = _heads)
        fixed (Link* links = _links)
            result = call(_sources.Count, ends, _entries, regions, _heads.Length, heads, links);
        if (result != 1)
        {
            KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.InvalidArgs, started, _entries);
            return false;
        }
        Ready = true;
        KernelTelemetry.RecordSuccess(Kernel, started, _entries);
        return true;
    }

    internal bool Covers(int region, string culture, bool homes)
    {
        if (!Ready || culture is null) return false;
        uint key = (uint)region;
        int mask = _heads.Length - 1;
        int bucket = (int)((key ^ (key >> 16)) & (uint)mask);
        // Same bounded search as demography_census/protection.rs, including
        // arbitrary sparse IDs. Repeated support and homeland entries collapse.
        for (int attempt = 0; attempt < 64; attempt++, bucket = (bucket + 1) & mask)
        {
            int row = _heads[bucket];
            if (row < 0) return false;
            if (_regions[row] != region) continue;
            for (; row >= 0; row = _links[row].Next)
            {
                var source = _sources[_links[row].Source];
                if (source.Home is not null)
                {
                    if (homes && PopulationFolding.Own(source.Home, culture)) return true;
                    continue;
                }
                for (int i = source.First; i < source.First + source.Count; i++)
                    if (string.Equals(_peoples[i], culture, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
        return false;
    }
}
