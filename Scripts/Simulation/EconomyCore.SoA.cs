using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>
/// The weekly economy's reads and writes of a region's peoples made straight on
/// <see cref="Campaign.Population"/> (<see cref="PopulationSoA"/>) while nothing holds the region's managed
/// <see cref="ScenarioState.PopulationGroups"/> list. Reading that list builds one
/// <see cref="PopulationGroup"/> object per cohort (about 268 thousand in 2024), and the weekly pass used to
/// do it for every region every week.
///
/// Every routine here is its list routine's arithmetic, row for row in the same order and in the same
/// types, so a region gives bit-identical results whichever path it takes (the list path stays for a
/// region the interface has opened, whose list is authoritative until the demographic pass flushes it).
/// </summary>
public static partial class EconomySystem
{
    /// <summary><see cref="ForeignShare"/> on the region's SoA slice. False when the list is authoritative.</summary>
    private static bool TryForeignShareSoA(ScenarioState state, string ownerTag, out float share)
    {
        share = 0f;
        if (!state.TryGetUnexposedSoASlice(out var soa, out var offset, out var count)) return false;
        if (count == 0) return true;
        var primary = DemographyCatalog.PrimarySet(ownerTag);
        var sizes = soa.RawSize;
        var cultures = soa.RawCultureId;
        long total = 0;
        long foreign = 0;
        var end = offset + count;
        for (var i = offset; i < end; i++)
        {
            var size = sizes[i];
            if (size <= 0) continue;
            total += size;
            if (!IsOwnCulture(primary, soa.GetCulture(cultures[i]))) foreign += size;
        }
        share = total <= 0 ? 0f : foreign / (float)total;
        return true;
    }

    private static bool IsOwnCulture(IReadOnlySet<string> primary, string culture) =>
        primary is not null && culture is not null && primary.Contains(culture);

    /// <summary>Culture totals of a region into <paramref name="totals"/>, as AccumulateByKey keys them.</summary>
    private static bool TryAccumulateCulturesSoA(ScenarioState state, Dictionary<string, long> totals)
    {
        if (!state.TryGetUnexposedSoASlice(out var soa, out var offset, out var count)) return false;
        var sizes = soa.RawSize;
        var cultures = soa.RawCultureId;
        var end = offset + count;
        for (var i = offset; i < end; i++)
        {
            var size = sizes[i];
            if (size <= 0) continue;
            var key = soa.GetCulture(cultures[i]);
            if (string.IsNullOrEmpty(key)) key = "?";
            totals[key] = totals.GetValueOrDefault(key) + size;
        }
        return true;
    }

    private static bool TryCultureSizeSoA(ScenarioState state, string culture, out long total)
    {
        total = 0;
        if (!state.TryGetUnexposedSoASlice(out var soa, out var offset, out var count)) return false;
        var sizes = soa.RawSize;
        var cultures = soa.RawCultureId;
        var end = offset + count;
        for (var i = offset; i < end; i++)
            if (sizes[i] > 0 && string.Equals(soa.GetCulture(cultures[i]), culture, StringComparison.OrdinalIgnoreCase))
                total += sizes[i];
        return true;
    }

    private static bool TryPeoplesSizeSoA(ScenarioState state, IReadOnlyList<string> peoples, out long total)
    {
        total = 0;
        if (!state.TryGetUnexposedSoASlice(out var soa, out var offset, out var count)) return false;
        var sizes = soa.RawSize;
        var cultures = soa.RawCultureId;
        var end = offset + count;
        for (var i = offset; i < end; i++)
        {
            if (sizes[i] <= 0) continue;
            var culture = soa.GetCulture(cultures[i]);
            if (string.IsNullOrEmpty(culture)) continue;
            for (var pi = 0; pi < peoples.Count; pi++)
            {
                if (string.Equals(peoples[pi], culture, StringComparison.OrdinalIgnoreCase))
                {
                    total += sizes[i];
                    break;
                }
            }
        }
        return true;
    }

    /// <summary>
    /// <see cref="GrowGroups"/> on the region's SoA slice: the population spread over its cohorts in
    /// proportion, emptied cohorts dropped. <paramref name="knownTotal"/> is the slice's size total when the
    /// caller already has it (the weekly batch's AggregatePopulationByStateBatch), or -1.
    /// Safe inside a parallel pass: it touches only this region's slice.
    /// </summary>
    private static bool TryGrowGroupsSoA(ScenarioState state, long delta, long knownTotal)
    {
        if (!state.TryGetUnexposedSoASlice(out var soa, out var offset, out var count)) return false;
        if (count == 0 || delta == 0) return true;
        var sizes = soa.RawSize;
        var total = knownTotal;
        if (total < 0)
        {
            total = 0;
            for (var i = 0; i < count; i++) total += sizes[offset + i];
        }
        long cumulative = 0, assigned = 0;
        var anyEmptied = false;
        for (var index = 0; index < count; index++)
        {
            cumulative += sizes[offset + index];
            var through = index == count - 1 ? state.Population :
                (long)Math.Round(state.Population * (cumulative / (double)Math.Max(1, total)));
            var next = Math.Max(0, through - assigned);
            sizes[offset + index] = next;
            if (next == 0) anyEmptied = true;
            assigned = through;
        }
        var slot = state._populationSoaSlot;
        if (!(anyEmptied && soa.RemoveEmptiedRowsParallelSafe(slot))) soa.MarkStateModifiedBySoa(slot);
        return true;
    }

    /// <summary><see cref="CompactEmptiedGroups"/> on the region's SoA slice.</summary>
    private static bool TryCompactEmptiedSoA(ScenarioState state)
    {
        if (!state.TryGetUnexposedSoASlice(out var soa, out _, out _)) return false;
        soa.RemoveEmptiedRowsParallelSafe(state._populationSoaSlot);
        return true;
    }

    /// <summary>The size total of a region's SoA slice, or -1 when the list is authoritative.</summary>
    private static long SoASliceTotal(ScenarioState state, out int count)
    {
        count = 0;
        if (!state.TryGetUnexposedSoASlice(out var soa, out var offset, out count)) return -1;
        var sizes = soa.RawSize;
        long total = 0;
        for (var i = 0; i < count; i++) total += sizes[offset + i];
        return total;
    }

    /// <summary>
    /// The size totals of the given regions' cohorts in one pass over the whole store
    /// (<see cref="Kernels.NativeEconomyDemoKernels.AggregatePopulationByStateBatch"/>: native when the
    /// kernels are loaded, the same integer sums in C# otherwise). <paramref name="outTotals"/>[i] is -1 for
    /// a region whose list is authoritative; <paramref name="outRevisions"/>[i] is the slice revision the
    /// total belongs to, so a later edit of that slice invalidates it.
    /// </summary>
    internal static void AggregateGroupTotalsSoA(Campaign campaign, ReadOnlySpan<ScenarioState> states,
        Span<long> outTotals, Span<int> outRevisions, SoATotalsScratch scratch)
    {
        outTotals.Fill(-1);
        var soa = campaign.Population;
        if (!soa.IsBound || states.Length == 0) return;
        var tPackSoa = Kernels.KernelTelemetry.Begin();
        var maxMap = 0;
        for (var i = 0; i < states.Length; i++)
            if (states[i] is { } s && s.MapIndex > maxMap) maxMap = s.MapIndex;
        scratch.Ensure(maxMap + 1, states.Length);
        var dense = scratch.Dense.AsSpan(0, maxMap + 1);
        dense.Fill(-1);
        var any = false;
        for (var i = 0; i < states.Length; i++)
        {
            var s = states[i];
            if (s is null || !s.TryGetUnexposedSoASlice(out var owner, out _, out _) || !ReferenceEquals(owner, soa)) continue;
            dense[s.MapIndex] = i;
            outRevisions[i] = soa.GetStateRevision(s._populationSoaSlot);
            any = true;
        }
        Kernels.KernelTelemetry.EndPack(Kernels.KernelId.DemoAggregateSoAStates, tPackSoa);
        if (!any) return;
        var n = states.Length;
        Kernels.NativeEconomyDemoKernels.AggregatePopulationByStateBatch(
            soa, dense,
            scratch.TotalPop.AsSpan(0, n), scratch.Workforce.AsSpan(0, n),
            scratch.WeightedEmployment.AsSpan(0, n), scratch.WeightedWealth.AsSpan(0, n),
            scratch.WeightedSol.AsSpan(0, n), scratch.WeightedRadicalism.AsSpan(0, n),
            scratch.LowerPop.AsSpan(0, n), scratch.MiddlePop.AsSpan(0, n), scratch.UpperPop.AsSpan(0, n),
            scratch.GroupCount.AsSpan(0, n));
        var tApplySoa = Kernels.KernelTelemetry.Begin();
        for (var i = 0; i < n; i++)
            if (states[i] is { } s && (uint)s.MapIndex < (uint)dense.Length && dense[s.MapIndex] == i)
                outTotals[i] = scratch.TotalPop[i];
        Kernels.KernelTelemetry.EndApply(Kernels.KernelId.DemoAggregateSoAStates, tApplySoa);
    }

    /// <summary>A known slice total, if the slice has not been edited since it was counted.</summary>
    internal static long KnownGroupTotal(ScenarioState state, long total, int revision) =>
        total >= 0 && state._populationSoa is { } soa && state._populationSoaSlot >= 0 &&
        soa.GetStateRevision(state._populationSoaSlot) == revision
            ? total
            : -1;

    internal sealed class SoATotalsScratch
    {
        public int[] Dense = Array.Empty<int>();
        public long[] TotalPop = Array.Empty<long>();
        public long[] Workforce = Array.Empty<long>();
        public double[] WeightedEmployment = Array.Empty<double>();
        public double[] WeightedWealth = Array.Empty<double>();
        public double[] WeightedSol = Array.Empty<double>();
        public double[] WeightedRadicalism = Array.Empty<double>();
        public long[] LowerPop = Array.Empty<long>();
        public long[] MiddlePop = Array.Empty<long>();
        public long[] UpperPop = Array.Empty<long>();
        public int[] GroupCount = Array.Empty<int>();

        public void Ensure(int mapLength, int states)
        {
            if (Dense.Length < mapLength) Dense = new int[Math.Max(mapLength, Dense.Length * 2)];
            if (TotalPop.Length >= states) return;
            var cap = Math.Max(states, Math.Max(512, TotalPop.Length * 2));
            TotalPop = new long[cap];
            Workforce = new long[cap];
            WeightedEmployment = new double[cap];
            WeightedWealth = new double[cap];
            WeightedSol = new double[cap];
            WeightedRadicalism = new double[cap];
            LowerPop = new long[cap];
            MiddlePop = new long[cap];
            UpperPop = new long[cap];
            GroupCount = new int[cap];
        }
    }
}
