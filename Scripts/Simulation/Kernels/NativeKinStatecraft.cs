// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

public static partial class NativeKernelsLoader
{
    internal static bool EnableKinStatecraft { get; set; } =
        ReadEnvFlag("DOF_NATIVE_KIN_STATECRAFT", true);
}

/// <summary>One reusable, independently restartable slice of the monthly kin review.
/// Direct regions borrow two population columns for the call. A list made authoritative
/// by an editor or command contributes its current rows instead.</summary>
internal sealed class NativeKinStatecraft
{
    internal const int BatchSize = 256;
    private const int Limit = 1_048_576;
    private const KernelId Kernel = KernelId.KinStatecraft;

    [StructLayout(LayoutKind.Sequential)]
    private struct Region
    {
        public int First, Count, Host, Edited;
        public long Population;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Edit
    {
        public long Size;
        public int Claim;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Total
    {
        public long Size;
        public int Stamp, Order;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Prefix
    {
        public int Culture, Next;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Hit
    {
        public int Region, Country;
        public float Share;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Review
    {
        public Region* Regions;
        public long* Sizes;
        public ushort* Cultures;
        public int* Names;
        public Edit* Edits;
        public int* Ends;
        public int* Countries;
        public Total* Scratch;
        public Hit* Hits;
        public int RegionCount, GroupCount, NameCount, EditCount;
        public int ClaimCount, CountryCount, Nations, Capacity;
        public float Minimum;
        public int Evaluations;
    }

    // One claim per distinct primary culture, followed by its countries
    // in campaign order. The end offsets are exclusive.
    internal readonly List<int> Ends = new();
    internal readonly List<int> Countries = new();
    private readonly Region[] _regions = new Region[BatchSize];
    private readonly List<Edit> _edits = new();
    private int[] _names = Array.Empty<int>();
    private Total[] _scratch = Array.Empty<Total>();
    private Hit[] _hits = Array.Empty<Hit>();
    private int[] _roots = Array.Empty<int>();
    private Prefix[] _prefixes = Array.Empty<Prefix>();
    private int _regionCount, _nameCount;
    private long _rows;

    internal int RegionCount => _regionCount;
    internal Hit Result(int i) => _hits[i];
    internal int Representative(int slot) => _roots[slot];

    internal unsafe bool TryGroup(ReadOnlySpan<byte> owners, long pack)
    {
        int nations = owners.Length;
        if (nations < 2 || nations > Limit || Countries.Count > Limit ||
            !NativeKernelsLoader.EnableKinStatecraft ||
            !NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapDemographyCensus,
                "dof_kin_statecraft_groups_v1", out var address)) return false;
        if (_roots.Length < nations) _roots = new int[nations + 64];
        if (_prefixes.Length <= Countries.Count) _prefixes = new Prefix[Countries.Count + 64];
        var call = (delegate* unmanaged[Cdecl]<int, int*, int, int*, int, byte*, int*, Prefix*, int>)address;
        KernelTelemetry.EndPack(Kernel, pack);
        long start = KernelTelemetry.Begin();
        int status;
        fixed (int* ends = CollectionsMarshal.AsSpan(Ends))
        fixed (int* countries = CollectionsMarshal.AsSpan(Countries))
        fixed (byte* hosts = owners)
        fixed (int* roots = _roots)
        fixed (Prefix* prefixes = _prefixes)
            status = call(Ends.Count, ends, Countries.Count, countries, nations, hosts, roots, prefixes);
        if (status != 1)
        {
            KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.InvalidArgs, start, Countries.Count);
            return false;
        }
        KernelTelemetry.RecordSuccess(Kernel, start, Countries.Count);
        return true;
    }

    internal void Begin(PopulationSoA population, Dictionary<string, int> claims)
    {
        _regionCount = 0;
        _rows = 0;
        _edits.Clear();
        var cultures = population?.Cultures;
        _nameCount = cultures?.Count ?? 0;
        if (_names.Length < _nameCount) _names = new int[_nameCount + 32];
        for (int i = 0; i < _nameCount; i++)
            _names[i] = string.IsNullOrEmpty(cultures[i]) ? -1 : claims.GetValueOrDefault(cultures[i], -1);
    }

    internal void Add(ScenarioState state, int host, PopulationSoA population, Dictionary<string, int> claims)
    {
        ref var region = ref _regions[_regionCount++];
        region.Host = host;
        region.Population = state.Population;
        if (state.TryGetUnexposedSoASlice(out var source, out int first, out int count))
        {
            if (ReferenceEquals(source, population))
            {
                region.Edited = 0;
                region.First = first;
                region.Count = count;
                _rows += count;
                return;
            }
            // Detached scenario regions can still refer to another column store.
            region.First = _edits.Count;
            for (int i = first; i < first + count; i++)
                AddEdit(source.RawSize[i], source.GetCulture(source.RawCultureId[i]), claims);
        }
        else
        {
            region.First = _edits.Count;
            var groups = state.PopulationGroups;
            foreach (var group in groups)
                if (group is not null) AddEdit(group.Size, group.Culture, claims);
        }
        region.Edited = 1;
        region.Count = _edits.Count - region.First;
        _rows += region.Count;
    }

    private void AddEdit(long size, string culture, Dictionary<string, int> claims)
    {
        if (size > 0 && !string.IsNullOrEmpty(culture) && claims.TryGetValue(culture, out int claim))
            _edits.Add(new Edit { Size = size, Claim = claim });
    }

    internal int ReviewSlice(PopulationSoA population, int nations, float minimum, long pack,
        out int evaluated, out bool native)
    {
        native = false;
        evaluated = 0;
        if (_regionCount == 0 || _rows == 0) return 0;
        int required = Ends.Count + nations;
        if (_scratch.Length < required) _scratch = new Total[required + 64];
        if (_hits.Length == 0) _hits = new Hit[Math.Min(1024, _regionCount * Math.Min(nations, 32))];
        KernelTelemetry.EndPack(Kernel, pack);
        if (!NativeKernelsLoader.EnableKinStatecraft)
            KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.FlagDisabled, elements: _rows);
        else if (!NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapDemographyCensus,
                     "dof_kin_statecraft_scan_v1", out var address))
            KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.NoCapability, elements: _rows);
        else
        {
            long start = KernelTelemetry.Begin();
            int found = Call(address, population, nations, minimum, out evaluated);
            if (found > _hits.Length && found <= Limit)
            {
                _hits = new Hit[found];
                found = Call(address, population, nations, minimum, out evaluated);
            }
            if ((uint)found <= (uint)_hits.Length)
            {
                native = true;
                KernelTelemetry.RecordSuccess(Kernel, start, _rows);
                return found;
            }
            KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.NativeError, start, _rows);
        }
        return Managed(population, nations, minimum, out evaluated);
    }

    private unsafe int Call(nint address, PopulationSoA population, int nations, float minimum, out int evaluated)
    {
        fixed (Region* regions = _regions)
        fixed (long* sizes = population?.RawSize)
        fixed (ushort* cultures = population?.RawCultureId)
        fixed (int* names = _names)
        fixed (Edit* edits = CollectionsMarshal.AsSpan(_edits))
        fixed (int* ends = CollectionsMarshal.AsSpan(Ends))
        fixed (int* countries = CollectionsMarshal.AsSpan(Countries))
        fixed (Total* scratch = _scratch)
        fixed (Hit* hits = _hits)
        {
            var review = new Review
            {
                Regions = regions, Sizes = sizes, Cultures = cultures, Names = names, Edits = edits,
                Ends = ends, Countries = countries, Scratch = scratch, Hits = hits,
                RegionCount = _regionCount, GroupCount = population?.Count ?? 0, NameCount = _nameCount,
                EditCount = _edits.Count, ClaimCount = Ends.Count, CountryCount = Countries.Count,
                Nations = nations, Capacity = _hits.Length, Minimum = minimum
            };
            var call = (delegate* unmanaged[Cdecl]<Review*, int>)address;
            int count = call(&review);
            evaluated = review.Evaluations;
            return count;
        }
    }

    // The fallback walks the original cohort-by-cohort rule. It reads the
    // same input even after a short native output, never a partial result.
    private int Managed(PopulationSoA population, int nations, float minimum, out int evaluated)
    {
        Array.Clear(_scratch, 0, nations);
        int found = evaluated = 0;
        var sizes = population?.RawSize;
        var cultures = population?.RawCultureId;
        for (int ri = 0; ri < _regionCount; ri++)
        {
            ref readonly var region = ref _regions[ri];
            int seen = 0;
            for (int i = region.First; i < region.First + region.Count; i++)
            {
                long size;
                int claim;
                if (region.Edited == 0)
                {
                    size = sizes[i];
                    int key = cultures[i];
                    claim = key < _nameCount ? _names[key] : -1;
                }
                else
                {
                    var edit = _edits[i];
                    size = edit.Size;
                    claim = edit.Claim;
                }
                if (size <= 0 || claim < 0) continue;
                int end = Ends[claim];
                for (int j = claim == 0 ? 0 : Ends[claim - 1]; j < end; j++)
                {
                    int slot = Countries[j];
                    if (slot == region.Host) continue;
                    ref var total = ref _scratch[slot];
                    if (total.Stamp != ri + 1)
                    {
                        total.Stamp = ri + 1;
                        total.Size = size;
                        _scratch[seen++].Order = slot;
                    }
                    else total.Size = unchecked(total.Size + size);
                }
            }
            evaluated += seen;
            for (int i = 0; i < seen; i++)
            {
                int slot = _scratch[i].Order;
                long size = _scratch[slot].Size;
                float share = M.Clamp01(size / (float)region.Population);
                if (size <= 0 || share < minimum) continue;
                if (found == _hits.Length) Array.Resize(ref _hits, _hits.Length * 2);
                _hits[found++] = new Hit { Region = ri, Country = slot, Share = share };
            }
        }
        return found;
    }
}
