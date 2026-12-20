// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Tools;

internal static class OpinionReviewReport
{
    [SimBenchReport("--opinion-review-check", SimBenchPhase.PostOpening, Order = 9390,
        Description = "Compare weekly opinion results and the complete synchronous pass, including input gathering.")]
    public static int Run(SimBenchContext ctx)
    {
        var c = ctx.Campaign;
        var force = NativeOpinionReview.Force;
        var prev = NativeKernelsLoader.EnableOpinionReview;
        var settle = OpinionSystem.ReviewProbe(c);
        try
        {
            NativeOpinionReview.Force = true;
            NativeKernelsLoader.EnableOpinionReview = true;
            if (!NativeOpinionReview.Available)
                throw new InvalidOperationException("Opinion review capability missing.");
            var initial = c.ElapsedDays;
            if (c.Relations.Count < 5000)
            {
                c.IsPaused = false;
                for (int i = 0; i < 14; i++)
                    if (!SimulationReportProgress.TickDay(c, out var error))
                        throw new InvalidOperationException(error);
            }
            var today = c.ElapsedDays;
            var rows = c.Relations.Values.Where(r => r.MissionByA is null && r.MissionByB is null).ToArray();
            var buckets = Enumerable.Range(0, 7).Select(i => rows.Where(r => (r.A + r.B) % 7 == i).ToArray()).ToArray();
            if (rows.Length == 0) throw new InvalidOperationException("No relations.");
            var hours = typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!;
            var control = new List<double>();
            var variant = new List<double>();
            long calls = NativeOpinionReview.Calls;
            double Pass(bool fast, bool check = false)
            {
                NativeKernelsLoader.EnableOpinionReview = fast;
                var t = Stopwatch.GetTimestamp();
                foreach (var bucket in buckets)
                {
                    long before = NativeOpinionReview.Calls, rejected = NativeOpinionReview.Rejected;
                    settle(bucket);
                    if (check && bucket.Length > 0 &&
                        (before == NativeOpinionReview.Calls || rejected != NativeOpinionReview.Rejected))
                        throw new InvalidOperationException($"Day {c.ElapsedDays}, bucket starting {bucket[0].A}/{bucket[0].B}: no native settlement or rejected input.");
                }
                return Stopwatch.GetElapsedTime(t).TotalMilliseconds;
            }
            // Let the first settlement prune expired reasons before comparing.
            Pass(false);
            for (int i = -2; i < 12; i++)
            {
                bool first = i % 2 == 0;
                double a = Pass(first), b = Pass(!first);
                if (i < 0) continue;
                control.Add(first ? b : a);
                variant.Add(first ? a : b);
            }
            float[] expected = new float[rows.Length];
            foreach (int day in new[] { today, 365, 366, 3649, 3650, 3651, 36500, 73001 })
            {
                hours.SetValue(c, day * 24L);
                Pass(false);
                for (int i = 0; i < rows.Length; i++) expected[i] = rows[i].Opinion;
                Pass(true, check: true);
                for (int i = 0; i < rows.Length; i++)
                    if (BitConverter.SingleToInt32Bits(rows[i].Opinion) != BitConverter.SingleToInt32Bits(expected[i]))
                        throw new InvalidOperationException($"Mismatch on {day}, pair {rows[i].A}/{rows[i].B}: {expected[i]:R} vs {rows[i].Opinion:R}");
            }
            hours.SetValue(c, today * 24L);
            static double Median(List<double> xs) => xs.OrderBy(x => x).Skip(5).Take(2).Average();
            Console.WriteLine(FormattableString.Invariant($"OPINION_CHECK day={initial} pairs={rows.Length} snapshots=8 calls={NativeOpinionReview.Calls - calls} off_ms={Median(control):F3} on_ms={Median(variant):F3} wins={control.Zip(variant).Count(p => p.First > p.Second)}/12"));
            return 0;
        }
        finally { NativeOpinionReview.Force = force; NativeKernelsLoader.EnableOpinionReview = prev; }
    }
}
