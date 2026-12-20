// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Count = DealOrForce.Simulation.PopulationFolding.CultureCount;

namespace DealOrForce.Simulation.Kernels;

// Per campaign. A suspended sweep may resume after a list edit, so only
// use local totals while the region's revision is still current.
internal sealed partial class NativeDemographyCensus
{
    [StructLayout(LayoutKind.Sequential)]
    private struct District { public int First, Used; }
    [StructLayout(LayoutKind.Sequential, Size = 16)]
    private struct Local { public long People; public ushort Id; }
    private District[] _districts = Array.Empty<District>();
    private Local[] _local = Array.Empty<Local>();
    private int[] _revisions = Array.Empty<int>();
    private int _slots, _space;
    private const int LocalRowLimit = 1_000_000;
    internal bool Ready { get; private set; }

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_demography_census_v1(int slots, int* offsets, int* lengths,
        int rows, ushort* ids, long* sizes, int capacity, Count* world, ushort* order,
        District* districts, int space, Local* local);

    internal static bool Available(int rows)
    {
        if (!NativeKernelsLoader.EnableDemographyCensus ||
            (!Campaign.IsUnboundedStep && !NativeKernelsLoader.EnableSlicedDemographyCensus)) return false;
        if (NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapDemographyCensus)) return true;
        KernelTelemetry.RecordFallback(KernelId.DemographyCensus, KernelFallbackReason.NoCapability, elements: rows);
        return false;
    }

    internal void Reset() => Ready = false;
    internal void Begin(int slots)
    {
        Ready = false;
        _slots = slots;
        _space = 0;
        if (_districts.Length < slots) _districts = new District[Math.Max(slots, _districts.Length * 2)];
        if (_revisions.Length < slots) _revisions = new int[_districts.Length];
        _districts.AsSpan(0, slots).Fill(new District { First = -1 });
    }

    // Bound retained local scratch to 16 MB for large mods. Districts beyond
    // that limit still use the original managed path.
    internal void Include(PopulationSoA soa, int slot)
    {
        int count = soa.GetStateGroupCount(slot);
        if ((uint)slot >= (uint)_slots || count < 2 || _space + (long)count > LocalRowLimit) return;
        _districts[slot].First = _space;
        _revisions[slot] = soa.GetStateRevision(slot);
        _space += count;
    }

    internal unsafe bool TryCount(PopulationSoA soa, Span<Count> totals, Span<ushort> order, out int seen)
    {
        seen = 0;
        Ready = false;
        if (_space == 0 || soa.StateCount != _slots || totals.Length != order.Length ||
            !NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapDemographyCensus)) return false;
        if (_local.Length < _space) _local = new Local[Math.Max(_space, Math.Min(LocalRowLimit, _local.Length * 2))];
        const KernelId id = KernelId.DemographyCensus;
        long start = KernelTelemetry.Begin();
        fixed (int* offsets = soa.StateOffsets, lengths = soa.StateLengths)
        fixed (ushort* cultures = soa.CultureId, keys = order)
        fixed (long* people = soa.Size)
        fixed (Count* world = totals)
        fixed (District* slices = _districts)
        fixed (Local* local = _local)
            seen = dof_demography_census_v1(soa.StateCount, offsets, lengths, soa.Count, cultures, people,
                totals.Length, world, keys, slices, _space, local);
        if ((uint)seen > (uint)totals.Length)
        {
            KernelTelemetry.RecordFallback(id, KernelFallbackReason.InvalidArgs, start, soa.LiveCount);
            return false;
        }
        KernelTelemetry.RecordSuccess(id, start, soa.LiveCount);
        Ready = true;
        return true;
    }

    internal bool Read(int slot, PopulationSoA soa, Dictionary<string, long> people)
    {
        if (!Ready || (uint)slot >= (uint)_slots || _revisions[slot] != soa.GetStateRevision(slot)) return false;
        var d = _districts[slot];
        if (d.First < 0 || d.Used < 0) return false;
        people.Clear();
        // Retain the original case-insensitive merge and the first spelling.
        for (int i = 0; i < d.Used; i++)
        {
            ref readonly var item = ref _local[d.First + i];
            CollectionsMarshal.GetValueRefOrAddDefault(people, soa.GetCulture(item.Id), out _) += item.People;
        }
        return true;
    }
}
