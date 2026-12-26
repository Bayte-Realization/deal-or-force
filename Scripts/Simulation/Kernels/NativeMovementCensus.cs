// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace DealOrForce.Simulation.Kernels;

/// <summary>Numeric census shared by full builds and incremental movement patches.</summary>
internal sealed class NativeMovementCensus
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Name
    {
        internal int Culture, Religion, Rank, Hash;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Region
    {
        internal ulong Signature;
        internal int End, Cultures, Religions, Pairs;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Group
    {
        internal long Size;
        internal int Culture, Religion;
        internal long Key;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Total
    {
        internal long Size;
        internal int Culture, Religion;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Stamp
    {
        internal int Culture, Religion, Total, Head;
    }

    private const string Export = "dof_movement_census_v1";
    internal static bool Available => NativeKernelsLoader.EnableMovementPeople &&
        NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapMovementPeople, Export, out _);
    internal const int BatchSize = 64;
    private const int MaxGroups = 4096;

    // The catalog belongs to the campaign and is immutable for a parallel
    // read. Scratch belongs to the worker and retains no references to it.
    private Name[] _names = Array.Empty<Name>();
    private int[] _cultures = Array.Empty<int>(), _religions = Array.Empty<int>();
    private int _classes, _calls;
    internal int Calls => _calls;

    private sealed class Buffers
    {
        internal readonly Region[] Regions = new Region[BatchSize];
        internal readonly Group[] Groups = new Group[MaxGroups];
        internal readonly Total[] Totals = new Total[MaxGroups];
        internal Stamp[] Stamps = Array.Empty<Stamp>();
    }

    [ThreadStatic] private static Buffers _worker;

    internal static NativeMovementCensus Prepare(Campaign campaign, MovementRules.MovementPeopleCache cache)
    {
        if (cache.RawCount < 2 || !Available) return null;
        var census = cache.NativeCensus ??= new();
        census._classes = Math.Max(cache.CanonicalCultures.Count, cache.ReligionBucketsById.Count);
        if (census._classes == 0) return null;
        if (census._names.Length < cache.RawCount) census._names = new Name[cache.RawStrings.Length];
        for (int i = 0; i < cache.RawCount; i++)
            census._names[i] = new Name { Culture = cache.RawCultureId[i], Religion = cache.RawReligionId[i],
                Rank = cache.RawRank[i], Hash = cache.RawHash[i] };
        var population = campaign.Population;
        if (population.IsBound)
        {
            MapRows(cache, population.Cultures, ref census._cultures);
            MapRows(cache, population.Religions, ref census._religions);
        }
        return census;
    }

    private static void MapRows(MovementRules.MovementPeopleCache cache, IReadOnlyList<string> names, ref int[] rows)
    {
        if (rows.Length < names.Count) rows = new int[Math.Max(64, names.Count * 2)];
        for (int i = 0; i < names.Count; i++) rows[i] = MovementRules.FindRawRow(cache, names[i]);
    }

    private int Pack(Campaign campaign, ScenarioState state, Group[] groups, int used)
    {
        if (state is null) return used;
        if (!ScenarioState.SuppressPopulationGroupsJson &&
            state.TryGetUnexposedSoASlice(out var population, out var offset, out var count) &&
            ReferenceEquals(population, campaign.Population))
        {
            if (count > MaxGroups - used) return -1;
            var sizes = population.RawSize;
            var cultures = population.RawCultureId;
            var religions = population.RawReligionId;
            var cultureCount = population.Cultures.Count;
            var religionCount = population.Religions.Count;
            for (int i = offset; i < offset + count; i++)
            {
                if (sizes[i] <= 0) continue;
                ref var row = ref groups[used++];
                row.Size = sizes[i];
                row.Culture = _cultures[cultures[i] < cultureCount ? cultures[i] : 0];
                row.Religion = _religions[religions[i] < religionCount ? religions[i] : 0];
            }
            return used;
        }
        var source = new PopulationIdentityRows(state);
        if (source.Count > MaxGroups - used) return -1;
        string culture = null, faith = null;
        int left = 0, right = 0;
        var cache = campaign.MovementPeople;
        for (int i = 0; i < source.Count; i++)
        {
            var item = source[i];
            if (item.Size <= 0) continue;
            if (!ReferenceEquals(culture, item.Culture))
                left = MovementRules.FindRawRow(cache, culture = item.Culture);
            if (!ReferenceEquals(faith, item.Religion))
                right = MovementRules.FindRawRow(cache, faith = item.Religion);
            ref var row = ref groups[used++];
            row.Size = item.Size;
            row.Culture = left;
            row.Religion = right;
        }
        return used;
    }

    internal unsafe bool TryRead(Campaign campaign, IReadOnlyList<ScenarioState> states,
        List<int> dirty, int first, int end, int baseIndex)
    {
        int count = end - first;
        if (count < 16 || count > BatchSize || !NativeKernelsLoader.EnableMovementPeople ||
            !NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapMovementPeople, Export, out var address)) return false;
        var call = (delegate* unmanaged[Cdecl]<int, Region*, int, Group*, Total*, int, Name*, int, Stamp*, int>)address;
        const KernelId id = KernelId.MovementSupport;
        var timer = KernelTelemetry.Begin();
        var cache = campaign.MovementPeople;
        var buffers = _worker ??= new();
        var blocks = buffers.Regions;
        var rows = buffers.Groups;
        var sums = buffers.Totals;
        int used = 0;
        for (var i = 0; i < count; i++)
        {
            var index = first + i;
            var region = states[dirty is null ? index : dirty[index]];
            used = Pack(campaign, region, rows, used);
            if (used < 0) return false;
            blocks[i].Signature = region is null ? 0 : MovementRules.DemographyHeader(region);
            blocks[i].End = used;
        }
        if (used < 128) return false;
        if (buffers.Stamps.Length < _classes) buffers.Stamps = new Stamp[Math.Max(64, _classes * 2)];
        KernelTelemetry.EndPack(id, timer);
        timer = KernelTelemetry.Begin();
        int status;
        fixed (Region* regions = blocks)
        fixed (Group* groups = rows)
        fixed (Total* totals = sums)
        fixed (Name* names = _names)
        fixed (Stamp* classes = buffers.Stamps)
            status = call(count, regions, used, groups, totals, cache.RawCount, names, _classes, classes);
        if (status != 0)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.NativeError, timer, used);
            return false;
        }
        KernelTelemetry.RecordSuccess(id, timer, used);
        Interlocked.Increment(ref _calls);
        timer = KernelTelemetry.Begin();
        int start = 0;
        for (int i = 0; i < count; i++)
        {
            var slot = cache.ParallelSlots[first + i - baseIndex];
            ref readonly var result = ref blocks[i];
            slot.NeedsMainThread = result.Pairs < 0;
            if (!slot.NeedsMainThread)
            {
                slot.Sig = result.Signature;
                slot.EnsureCapacity(result.Cultures, result.Religions, result.Pairs);
                for (int j = 0; j < slot.CultCount; j++)
                {
                    slot.CultIds[j] = sums[start + j].Culture;
                    slot.CultSums[j] = sums[start + j].Size;
                }
                for (int j = 0; j < slot.NewRelCount; j++) slot.NewRelIds[j] = sums[start + j].Religion;
                for (int j = 0; j < slot.RelCultCount; j++)
                {
                    ref readonly var row = ref rows[start + j];
                    slot.RelCults[j] = (row.Religion, cache.RawStrings[row.Culture] ?? "", row.Size);
                }
            }
            start = result.End;
        }
        KernelTelemetry.EndApply(id, timer);
        return true;
    }
}
