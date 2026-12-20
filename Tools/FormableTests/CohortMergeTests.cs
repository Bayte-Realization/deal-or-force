// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using DealOrForce.Simulation.Kernels;

internal static class CohortMergeTests
{
    [TestSuite("--cohort-merge-only", IncludeInDefaultRun = false,
        Description = "Assimilation and ordered cohort merge. DOF_EXPECT_COHORT_MERGE=1 or 0 enforces the library capability.")]
    public static void Run()
    {
        bool wasEnabled = NativeKernelsLoader.EnableCohortMerge;
        bool loaded = NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapCohortMerge);
        string expected = Environment.GetEnvironmentVariable("DOF_EXPECT_COHORT_MERGE");
        Check(expected is not ("1" or "0") || loaded == (expected == "1"), "unexpected native capability");
        try
        {
            NativeKernelsLoader.EnableCohortMerge = false;
            Exercise(17, new Random(113), false);
            NativeKernelsLoader.EnableCohortMerge = true;
            InvalidBuffers();
            var random = new Random(4423);
            foreach (int n in new[] { 1, 2, 10, 16, 17, 32, 63, 64, 65, 128, 255, 256, 257 })
                for (int pass = 0; pass < 32; pass++)
                    Exercise(n, random, loaded && n <= NativeCohortMerge.MaxRows);
            Console.WriteLine($"PASS cohort transfers and merges native={loaded}. Ordered results and rejection paths verified.");
        }
        finally { NativeKernelsLoader.EnableCohortMerge = wasEnabled; }
    }

    private static void InvalidBuffers()
    {
        ushort[] ids = { 1, 1 };
        byte[] classes = { 3, 3 };
        long[] people = { 20, 11 }, added = { 0, 0 };
        float[] rates = { .5f, -1f }, a = { 0, 0 }, b = { 0, 0 }, c = { 0, 0 };
        var order = new int[2];
        var bytes = new byte[18];
        Check(NativeCohortMerge.Shift(ids, ids, classes, rates, people, order, people) < 0, "aliased populations");
        Check(NativeCohortMerge.Shift(ids, ids, classes, rates, people,
            MemoryMarshal.Cast<long, int>(people.AsSpan()).Slice(1), added) < 0, "partial overlap");
        Check(NativeCohortMerge.Shift(ids, ids, classes, rates, people, order, added.AsSpan(1)) < 0, "short addition");
        Check(NativeCohortMerge.Merge(ids, ids, ids, classes, people, a, b, c, a) < 0, "aliased indicators");
        Check(NativeCohortMerge.Merge(ids, ids, ids, classes, people, a, b, c,
            MemoryMarshal.Cast<byte, float>(bytes.AsSpan(1))) < 0, "unaligned indicator");
        Check(NativeCohortMerge.Merge(ids, ids, ids.AsSpan(1), classes, people, a, b, c, rates) < 0, "short ID column");
        Check(people[0] == 20 && people[1] == 11 && added[0] == 0 && added[1] == 0 && order[0] == 0 &&
            Array.TrueForAll(bytes, x => x == 0), "failure modified data");
    }

    private static void Exercise(int n, Random random, bool native)
    {
        var cultures = new ushort[n];
        var faith = new ushort[n];
        var jobs = new ushort[n];
        var classes = new byte[n];
        var sizes = new long[n];
        var rates = new float[n];
        var stats = new[] { new float[n], new float[n], new float[n], new float[n] };
        long[] limits = { -2, 0, 1, 3, 4, 10, 11, 13, 15, 249, 250, 251, 1L << 35, long.MaxValue };
        float[] fractions = { -1, -1, -1, 0, float.Epsilon, .00001f, .5f, .75f, 1, 2, float.NaN, float.PositiveInfinity };
        for (int i = 0; i < n; i++)
        {
            cultures[i] = (ushort)random.Next(1, 4);
            faith[i] = (ushort)random.Next(2);
            jobs[i] = (ushort)random.Next(3);
            classes[i] = (byte)(random.Next(2) * 16 + random.Next(2));
            sizes[i] = limits[random.Next(limits.Length)];
            rates[i] = fractions[random.Next(fractions.Length)];
            foreach (var col in stats) col[i] = random.NextSingle() * 10 - 5;
        }

        var moved = (long[])sizes.Clone();
        var sources = new int[n];
        var added = new long[n];
        int status = NativeCohortMerge.Shift(faith, jobs, classes, rates, moved, sources, added);
        var expected = (long[])sizes.Clone();
        bool Same(int a, int b) => faith[a] == faith[b] && jobs[a] == jobs[b] && classes[a] == classes[b];
        var extra = new List<(int Source, long Amount)>();
        int changed = 0;
        if (native) for (int i = 0; i < n; i++)
        {
            if (sizes[i] <= 0 || !(rates[i] > 0)) continue;
            long amount = Math.Min(sizes[i], (long)Math.Round(sizes[i] * (double)rates[i]));
            if (amount == 0 && sizes[i] <= 10) amount = sizes[i] <= 3 ? sizes[i] : 1;
            if (amount == 0) continue;
            changed = 1;
            expected[i] -= amount;
            int j = 0;
            while (j < n && !(rates[j] == -1 && Same(i, j))) j++;
            if (j < n) expected[j] += amount;
            else
            {
                j = 0;
                while (j < extra.Count && !Same(i, extra[j].Source)) j++;
                if (j == extra.Count) extra.Add((i, amount));
                else extra[j] = (extra[j].Source, extra[j].Amount + amount);
            }
        }
        Check(status == (native ? changed + extra.Count : -1) && moved.AsSpan().SequenceEqual(expected), "transfer");
        for (int i = 0; i < extra.Count; i++)
            Check((sources[i], added[i]) == extra[i], "order or size of new cohort");

        var actual = (long[])sizes.Clone();
        var columns = Array.ConvertAll(stats, x => (float[])x.Clone());
        status = NativeCohortMerge.Merge(cultures, faith, jobs, classes, actual, columns[0], columns[1], columns[2], columns[3]);
        changed = 0;
        void Combine(int first, int second)
        {
            long sum = sizes[first] + sizes[second];
            if (sum > 0)
            {
                double weight = sizes[second] / (double)sum;
                foreach (var col in stats)
                    col[first] = (float)(col[first] + (col[second] - col[first]) * weight);
            }
            sizes[first] = sum;
            sizes[second] = 0;
            changed = 1;
        }
        if (native)
        {
            var exact = new Dictionary<(ushort, ushort, ushort, byte), int>();
            var leader = new Dictionary<(ushort, ushort), int>();
            bool small = n > 16 && Array.Exists(sizes, x => (uint)(x - 1) < 250);
            for (int i = 0; i < n; i++)
            {
                if (sizes[i] <= 0) continue;
                var key = (cultures[i], faith[i], jobs[i], classes[i]);
                if (exact.TryGetValue(key, out int host))
                {
                    Combine(host, i);
                    continue;
                }
                exact[key] = i;
                var pair = (cultures[i], faith[i]);
                if (!leader.TryGetValue(pair, out host) || sizes[host] < sizes[i]) leader[pair] = i;
            }
            if (small) for (int i = 0; i < n; i++)
            {
                if (sizes[i] is < 1 or > 250) continue;
                int host = leader[(cultures[i], faith[i])];
                if (sizes[host] > sizes[i]) Combine(host, i);
            }
        }
        Check(status == (native ? changed : -1) && actual.AsSpan().SequenceEqual(sizes), "merged population");
        for (int i = 0; i < stats.Length; i++)
            Check(MemoryMarshal.AsBytes(stats[i].AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(columns[i].AsSpan())),
                "weighted indicator bits");
    }

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException("Cohort merge: " + label);
    }
}
