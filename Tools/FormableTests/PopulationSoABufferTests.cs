// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Runtime.InteropServices;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class PopulationSoABufferTests
{
    [TestSuite("--soa-buffers-only", IncludeInDefaultRun = false,
        Description = "Population SoA native column alignment and exclusive writes")]
    public static void Run()
    {
        var state = new ScenarioState { Id = "test", MapIndex = 1, Population = 1000 };
        state.PopulationGroups.Add(new PopulationGroup
        {
            Size = 1000, Employment = .8f, Wealth = 1.2f, StandardOfLiving = .45f, Radicalism = .1f
        });
        var pop = new PopulationSoA();
        pop.BindAndImportFromStates(new[] { state });
        int[] dense = { -1, 0 }, groups = { -1 };
        var sums = new long[5];
        var labor = new float[6];
        var weighted = new double[4];
        var raw = new byte[24];
        float[] zero = { 0 }, target = { .5f };
        double[] growth = { .02 };
        int revision = pop.GlobalRevision;

        // One state. These views deliberately share unused tails but their
        // first elements are distinct unless a test substitutes another view.
        bool Prepare(Span<float> upper, Span<int> counts) =>
            NativeEconomyDemoKernels.TryNativePrepareSoAEconomyBatch(pop, dense,
                upper, labor.AsSpan(1), labor.AsSpan(2), labor.AsSpan(3), labor.AsSpan(4), labor.AsSpan(5),
                sums.AsSpan(0, 1), counts, .62f, .15f, out _);

        bool Aggregate(Span<double> employment, Span<long> workforce, ReadOnlySpan<int> lookup) =>
            NativeEconomyDemoKernels.TryNativeAggregatePopulationByStateBatch(pop, lookup,
                sums.AsSpan(0, 1), workforce, employment, weighted.AsSpan(1), weighted.AsSpan(2),
                weighted.AsSpan(3), sums.AsSpan(2), sums.AsSpan(3), sums.AsSpan(4), groups, .62f, out _);

        bool Demography(ReadOnlySpan<double> rates, ReadOnlySpan<float> living, ReadOnlySpan<int> lookup) =>
            NativeEconomyDemoKernels.TryNativeRunPopulationDemographyBatch(pop, lookup, rates, zero,
                living, zero, 7f / 365f, out _, out _);

        Check(!Prepare(labor.AsSpan(1), groups), "overlapping labor columns");
        Check(!Prepare(pop.Wealth, groups), "population input reused as labor output");
        Check(!Prepare(MemoryMarshal.Cast<long, float>(sums.AsSpan()).Slice(1), groups), "partial long/float overlap");
        Check(!Prepare(labor, dense.AsSpan(1)), "dense lookup reused for group counts");
        Check(!Prepare(MemoryMarshal.Cast<byte, float>(raw.AsSpan(1, 4)), groups), "unaligned labor");

        Check(!Aggregate(weighted, sums, dense), "overlapping population totals");
        Check(!Aggregate(weighted, pop.Size, dense), "source population reused for workforce");
        Check(!Aggregate(MemoryMarshal.Cast<long, double>(sums.AsSpan()), sums.AsSpan(1), dense), "long/double overlap");
        Check(!Aggregate(MemoryMarshal.Cast<byte, double>(raw.AsSpan(1, 8)), sums.AsSpan(1), dense),
            "unaligned aggregate");
        Check(!Aggregate(weighted, sums.AsSpan(1), MemoryMarshal.Cast<byte, int>(raw.AsSpan(1, 8))),
            "unaligned lookup");

        Check(!Demography(growth, pop.StandardOfLiving, dense), "in-place column used as target");
        Check(!Demography(MemoryMarshal.Cast<long, double>(pop.Size), target, dense), "size used as growth");
        Check(!Demography(growth, target, MemoryMarshal.Cast<long, int>(pop.Size)), "size used as lookup");
        Check(!Demography(MemoryMarshal.Cast<byte, double>(raw.AsSpan(1, 8)), target, dense), "unaligned growth");
        Check(groups[0] == -1 && dense[1] == 0 && pop.GlobalRevision == revision &&
              pop.Size[0] == 1000 && pop.Wealth[0] == 1.2f && pop.StandardOfLiving[0] == .45f &&
              Array.TrueForAll(sums, x => x == 0) && Array.TrueForAll(labor, x => x == 0) &&
              Array.TrueForAll(weighted, x => x == 0) && Array.TrueForAll(raw, x => x == 0),
            "rejected call changed a buffer or revision");

        Check(Prepare(labor, groups) && groups[0] == 1 && sums[0] == 1000, "native preparation");
        sums[0] = 0;
        Check(Aggregate(weighted, sums.AsSpan(1), dense) && sums[0] == 1000 && weighted[0] > 0,
            "native aggregation");
        Check(Demography(growth, target, dense) && pop.GlobalRevision != revision,
            "native demography with shared read-only drifts");
        Console.WriteLine("PASS SoA: invalid ranges rejected, adjacent columns and shared reads accepted by Rust");
    }

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException("SoA buffers: " + label);
    }
}
