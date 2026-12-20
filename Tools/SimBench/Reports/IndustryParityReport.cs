// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Tools;

/// <summary>Two independent worlds from one save. Alternate the first runner
/// every week to spread clock and GC noise. Do not time map setup, saves,
/// fingerprint calculation or logging as part of a simulation day.</summary>
internal static class IndustryParityReport
{
    [SimBenchReport("--industry-parity", SimBenchPhase.PostOpening, Order = 9380,
        Description = "DAYS SEED --industry-parity. Compare two copies of a save with the new Rust paths off/on, after 14 warm days.")]
    public static int Run(SimBenchContext ctx)
    {
        const uint required = NativeKernelsLoader.CapHarbours | NativeKernelsLoader.CapSeaGraph |
            NativeKernelsLoader.CapLogisticsTrace | NativeKernelsLoader.CapRegionAlienation;
        var map = ctx.Campaign.ProvinceMap;
        if (map is null || !NativeKernelsLoader.HasCapability(required) ||
            !NativeKernelsLoader.EnableSeaGraph || !NativeKernelsLoader.EnableWartimeGraphDefault)
        {
            Console.Error.WriteLine("Requires a province map and Rust with sea, supply and regional identity enabled.");
            return 2;
        }

        var prior = (NativeKernelsLoader.EnableHarbours, NativeKernelsLoader.EnableLogisticsCoasts,
            NativeKernelsLoader.EnableLogisticsTrace, NativeKernelsLoader.EnableRegionAlienation);
        static void Select(bool enabled)
        {
            NativeKernelsLoader.EnableHarbours = enabled;
            NativeKernelsLoader.EnableLogisticsCoasts = enabled;
            NativeKernelsLoader.EnableLogisticsTrace = false;
            NativeKernelsLoader.EnableRegionAlienation = enabled;
        }

        var folder = Directory.CreateTempSubdirectory("dof-industry-");
        try
        {
            SaveSystem.Save(folder.FullName, "pair", ctx.Campaign, "bench");
            Campaign Load(bool enabled)
            {
                Select(enabled);
                var restored = SaveSystem.Load(folder.FullName, "pair", "bench");
                var c = restored.Campaign ?? throw new InvalidDataException(restored.Warning);
                c.AttachProvinceTopology(map.CloneForOverrides());
                c.IsPaused = false;
                return c;
            }
            var a = Load(false);
            var b = Load(true);
            var off = new List<double>();
            var on = new List<double>();
            var start = a.ElapsedDays;
            void Compare(int day)
            {
                var left = CampaignFingerprint.Of(a);
                var right = CampaignFingerprint.Of(b);
                if (a.ElapsedDays != day || b.ElapsedDays != day || left != right || a.Random.State != b.Random.State)
                    throw new InvalidOperationException($"Mismatch at {day}: {left:X16}/{right:X16}, RNG {a.Random.State}/{b.Random.State}");
            }
            static double Advance(Campaign c, bool enabled, int days)
            {
                Select(enabled);
                long before = Stopwatch.GetTimestamp();
                for (int i = 0; i < days; i++)
                    if (!SimulationReportProgress.TickDay(c, out var problem))
                        throw new InvalidOperationException(problem);
                return Stopwatch.GetElapsedTime(before).TotalMilliseconds / days;
            }

            Compare(start);
            Advance(a, false, 14);
            Advance(b, true, 14);
            Compare(start + 14);
            int measured = 0;
            while (measured < ctx.Days)
            {
                int count = Math.Min(7, ctx.Days - measured);
                bool nativeFirst = on.Count % 2 == 0;
                if (nativeFirst) on.Add(Advance(b, true, count));
                off.Add(Advance(a, false, count));
                if (!nativeFirst) on.Add(Advance(b, true, count));
                measured += count;
                Compare(start + 14 + measured);
                Console.WriteLine(FormattableString.Invariant($"INDUSTRY_PAIR day={a.ElapsedDays} n={count} native_first={nativeFirst} off_ms_day={off[^1]:F3} on_ms_day={on[^1]:F3}"));
            }
            static double Median(List<double> list)
            {
                list.Sort();
                return (list[(list.Count - 1) / 2] + list[list.Count / 2]) / 2.0;
            }
            int wins = off.Zip(on, (x, y) => y < x).Count(faster => faster);
            Console.WriteLine(FormattableString.Invariant($"INDUSTRY_EQUAL days={measured} checks={on.Count + 2} faster={wins}/{on.Count} median_off={Median(off):F3} median_on={Median(on):F3} fingerprint={CampaignFingerprint.Of(a):X16} rng={a.Random.State}"));
            return 0;
        }
        finally
        {
            (NativeKernelsLoader.EnableHarbours, NativeKernelsLoader.EnableLogisticsCoasts,
                NativeKernelsLoader.EnableLogisticsTrace, NativeKernelsLoader.EnableRegionAlienation) = prior;
            folder.Delete(recursive: true);
        }
    }
}
