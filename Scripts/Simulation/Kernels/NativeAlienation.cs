// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation.Kernels;

/// <summary>Borrow live population slices for one regional identity review.
/// No resident is packed, interned or materialized for the native path.</summary>
internal sealed partial class NativeAlienation
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Region
    {
        internal int First, Count, Culture, Faith;
    }

    [LibraryImport(NativeKernelsLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial int dof_region_alienation_v1(
        int slots, Region* regions, int rows, long* people, ushort* cultures, ushort* religions,
        int cultureCount, int* cultureKeys, int faithCount, int* faithKeys, float* values);

    private const KernelId Kernel = KernelId.RegionAlienation;
    private readonly Dictionary<string, int> _cultures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _faiths = new(StringComparer.OrdinalIgnoreCase);
    private Region[] _regions = Array.Empty<Region>();
    private int[] _cultureKeys = Array.Empty<int>();
    private int[] _faithKeys = Array.Empty<int>();
    internal int Calls { get; private set; }

    internal static bool Available => NativeKernelsLoader.EnableRegionAlienation &&
        !ScenarioState.SuppressPopulationGroupsJson &&
        NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapRegionAlienation);

    // Rebuild the small dictionaries, reusing storage. A mod can change the
    // faith families without changing the row count or the spelling of an id.
    private static void Index(IReadOnlyList<string> names, bool faith,
        Dictionary<string, int> classes, ref int[] keys)
    {
        if (keys.Length < names.Count) Array.Resize(ref keys, Math.Max(names.Count, keys.Length * 2));
        classes.Clear();
        for (int i = 0; i < names.Count; i++)
        {
            string name = faith ? StateIdentity.CanonicalFaith(names[i]) : names[i];
            if (!classes.TryGetValue(name, out int code))
                classes.Add(name, code = i + 1);
            keys[i] = code;
        }
    }

    internal unsafe bool TryRead(Campaign campaign, Nation[] owners, ScenarioState[] states,
        int first, int count, float[] scores)
    {
        var population = campaign.Population;
        long pack = KernelTelemetry.Begin();
        if (count < 1 || first < 0 || first > states.Length - count || first > owners.Length - count ||
            first > scores.Length - count || population.RawSize.Length == 0 ||
            population.RawSize.Length != population.RawCultureId.Length ||
            population.RawSize.Length != population.RawReligionId.Length ||
            population.Cultures.Count is < 1 or > 65536 || population.Religions.Count is < 1 or > 65536)
        {
            KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.InvalidArgs);
            return false;
        }
        if (_regions.Length < count) Array.Resize(ref _regions, Math.Max(count, _regions.Length * 2));
        // A freshly loaded campaign can have entire ranges of editable lists.
        // Keep the parallel C# review in that case. A few edits do not have to
        // disqualify the other regions in the same batch.
        Span<int> exposed = stackalloc int[Math.Min(count / 8, 256)];
        int listed = 0, groups = 0;
        for (int i = 0; i < count; i++)
        {
            var state = states[first + i];
            ref var row = ref _regions[i];
            row = default;
            if (state is null || state.Population <= 0) continue;
            if (!state.TryGetUnexposedSoASlice(out var soa, out row.First, out row.Count) ||
                !ReferenceEquals(soa, population))
            {
                if (listed == exposed.Length)
                {
                    KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.ThresholdSkipped);
                    return false;
                }
                row = default;
                exposed[listed++] = i;
                continue;
            }
            groups += row.Count;
            row.Culture = -1; // Include valid empty slices, skip default holes below.
        }
        // Only build the current mod's name tables for an eligible batch.
        Nation last = null;
        int culture = 0, faith = 0;
        Index(population.Cultures, false, _cultures, ref _cultureKeys);
        Index(population.Religions, true, _faiths, ref _faithKeys);
        for (int i = 0; i < count; i++)
        {
            ref var row = ref _regions[i];
            if (row.Culture == 0) continue;
            var nation = owners[first + i];
            if (!ReferenceEquals(last, nation))
            {
                last = nation;
                string name = nation.DeclaredCulture;
                string religion = nation.DeclaredReligion;
                culture = string.IsNullOrWhiteSpace(name) ? 0 : _cultures.GetValueOrDefault(name, -1);
                faith = string.IsNullOrWhiteSpace(religion) || StateIdentity.IsSecular(religion)
                    ? 0 : _faiths.GetValueOrDefault(StateIdentity.CanonicalFaith(religion), -1);
                if (culture == 0 && faith == 0) return false;
            }
            row.Culture = culture;
            row.Faith = faith;
        }
        KernelTelemetry.EndPack(Kernel, pack);
        long start = KernelTelemetry.Begin();
        int result;
        fixed (Region* regions = _regions)
        fixed (long* sizes = population.RawSize)
        fixed (ushort* cultures = population.RawCultureId, religions = population.RawReligionId)
        fixed (int* ck = _cultureKeys, fk = _faithKeys)
        fixed (float* values = &scores[first])
            result = dof_region_alienation_v1(count, regions, population.RawSize.Length,
                sizes, cultures, religions, population.Cultures.Count, ck, population.Religions.Count, fk, values);
        if (result != 0)
        {
            KernelTelemetry.RecordFallback(Kernel, KernelFallbackReason.NativeError, start);
            return false;
        }
        Calls++;
        KernelTelemetry.RecordSuccess(Kernel, start, groups);
        if (listed > 0)
        {
            long apply = KernelTelemetry.Begin();
            for (int j = 0; j < listed; j++)
            {
                int i = first + exposed[j];
                scores[i] = StateIdentity.RegionAlienation(campaign, owners[i], states[i]);
            }
            KernelTelemetry.EndApply(Kernel, apply);
        }
        return true;
    }
}
