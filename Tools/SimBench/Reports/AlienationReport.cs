// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Tools;

internal static class AlienationReport
{
    [SimBenchReport("--alienation-only", SimBenchPhase.PreWarm, Order = 49,
        Description = "Compare complete regional identity reviews, including table preparation and native calls.")]
    public static int Run(SimBenchContext ctx)
    {
        var campaign = ctx.Campaign;
        var saved = NativeKernelsLoader.EnableRegionAlienation;
        var unavailable = NativeKernelsLoader.SimulateUnavailableForTests;
        try
        {
            if (!NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapRegionAlienation))
                throw new InvalidOperationException("Requires dof_region_alienation_v1.");
            NativeKernelsLoader.EnableRegionAlienation = false;
            var table = PoliticalCohorts.AlienationFor(campaign)
                ?? throw new InvalidOperationException("Political cohorts disabled.");
            void Review(bool bounded, bool native)
            {
                NativeKernelsLoader.EnableRegionAlienation = native;
                foreach (var _ in table.ReadStages(campaign, bounded)) { }
            }

            void Compare(bool bounded, bool requireNative)
            {
                Review(bounded, false);
                Array.Fill(table.Values, float.NaN);
                Review(bounded, false);
                var expected = (float[])table.Values.Clone();
                Array.Fill(table.Values, float.NaN);
                var before = table.NativeReviews;
                Review(bounded, true);
                if (requireNative && before == table.NativeReviews)
                    throw new InvalidOperationException("No native review ran.");
                if (!MemoryMarshal.AsBytes(expected.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(table.Values.AsSpan())))
                    throw new InvalidOperationException("Regional scores differ.");
                Console.WriteLine($"ALIENATION_EQUAL day={campaign.ElapsedDays} map={campaign.MapId} bounded={bounded} calls={table.NativeReviews-before}");
            }

            // Loaded games can start with exposed lists. The day tick makes
            // the normal SoA slices available without forcing a premature flush.
            Compare(false, false);
            campaign.IsPaused = false;
            var until = campaign.ElapsedDays + 2;
            campaign.TickDay();
            campaign.TickDay();
            if (campaign.ElapsedDays != until || campaign.SimulationFault.Length != 0)
                throw new InvalidOperationException("Could not complete two simulation days.");
            foreach (bool bounded in new[] { false, true })
            {
                Compare(bounded, true);
                var n = Math.Clamp(ctx.IntArg("--pairs", 9), 3, 99);
                double[] managed = new double[n], native = new double[n];
                var calls = table.NativeReviews;
                const int repeat = 12;
                for (int pair = -3; pair < n; pair++)
                {
                    for (int p = 0; p < 2; p++)
                    {
                        bool useNative = ((pair + p) & 1) != 0;
                        long start = Stopwatch.GetTimestamp();
                        for (int i = 0; i < repeat; i++) Review(bounded, useNative);
                        if (pair >= 0)
                            (useNative ? native : managed)[pair] = Stopwatch.GetElapsedTime(start).TotalMicroseconds / repeat;
                    }
                }
                Array.Sort(managed);
                Array.Sort(native);
                int k = n / 2;
                Console.WriteLine(FormattableString.Invariant($"ALIENATION_BENCH map={campaign.MapId} bounded={bounded} median_managed_us={managed[k]:F2} median_native_us={native[k]:F2} speedup={managed[k]/native[k]:F2} native_calls={table.NativeReviews-calls}"));
            }
            // An editor or a command can have changed a list without a flush.
            // Give one region deliberately different resident data. The rest
            // must still use their native slices in the same batch.
            bool exposed = false;
            for (int i = 0; i < campaign.Nations.Count && !exposed; i++)
            {
                if (table.RowOf(i) < 0) continue;
                foreach (var state in campaign.StatesOf(campaign.Nations[i]))
                {
                    if (state is null || state.Population <= 0 ||
                        !state.TryGetUnexposedSoASlice(out _, out _, out int n) || n == 0) continue;
                    var group = state.PopulationGroups[0];
                    var original = group.Size;
                    try
                    {
                        group.Size = original + 1234567;
                        Compare(false, true);
                    }
                    finally { group.Size = original; }
                    exposed = true;
                    break;
                }
            }
            if (!exposed) throw new InvalidOperationException("No editable population group.");
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            int previous = table.NativeReviews;
            Compare(false, false);
            if (table.NativeReviews != previous) throw new InvalidOperationException("Fallback was bypassed.");
            return 0;
        }
        finally
        {
            NativeKernelsLoader.SimulateUnavailableForTests = unavailable;
            NativeKernelsLoader.EnableRegionAlienation = saved;
        }
    }
}
