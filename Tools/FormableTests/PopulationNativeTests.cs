using System;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class PopulationNativeTests
{
    [TestSuite("--population-native-only", Order = 3394, IncludeInDefaultRun = false,
        Description = "Historical cohort batches and legacy-library fallback. Set DOF_EXPECT_COHORT_KERNEL=1 or 0 to enforce a backend.")]
    public static void Run()
    {
        bool ready = HistoricalCohortKernels.IsAvailable;
        string expected = Environment.GetEnvironmentVariable("DOF_EXPECT_COHORT_KERNEL");
        if ((expected == "1" && !ready) || (expected == "0" && ready))
            throw new InvalidOperationException($"Unexpected historical cohort kernel availability {ready}.");
        var random = new Random(1218);
        int total = 0;
        foreach (int n in new[] { 1, 15, 16, 17, 64, 65, 256, 4097 })
        {
            var population = new float[n];
            var births = new long[n];
            var deaths = new long[n];
            var young = new float[n];
            var old = new float[n];
            var y = new float[n];
            var o = new float[n];
            var w = new float[n];
            for (int i = 0; i < n; i++)
            {
                population[i] = random.Next(1, 100000000);
                births[i] = random.Next(0, Math.Max(1, (int)population[i] / 40));
                deaths[i] = random.Next(0, Math.Max(1, (int)population[i] / 35));
                young[i] = .05f + random.NextSingle() * .57f;
                old[i] = .02f + random.NextSingle() * Math.Min(.43f, .9f - young[i]);
            }
            foreach (float interval in new[] { 1f / 365f, 7f / 365f, .25f, 1f })
            {
                Array.Fill(y, -1f); Array.Fill(o, -1f); Array.Fill(w, -1f);
                bool hit = HistoricalCohortKernels.TryStepCohortsBatch(population, births, deaths,
                    young, old, .055f, .018f, 1.4f, interval, y, o, w);
                if (hit != ready) throw new Exception($"Unexpected fallback for count {n}.");
                for (int i = 0; i < n; i++)
                {
                    HistoricalPopulation.StepCohorts(population[i], births[i], deaths[i],
                        young[i], old[i], .055f, .018f, 1.4f, interval, out var a, out var b, out var c);
                    if (Math.Abs(a + b + c - 1f) > 2e-6f || !(a > 0 && b > 0 && c > 0))
                        throw new Exception($"Invalid age shares at {i}.");
                    if (ready ? y[i] != a || o[i] != b || w[i] != c : y[i] != -1f || o[i] != -1f || w[i] != -1f)
                        throw new Exception($"Output mismatch {i}/{n} native={ready}.");
                }
                total += n;
            }
        }
        Console.WriteLine($"PASS historical cohorts native={ready} rows={total} values={3 * total}");
    }
}
