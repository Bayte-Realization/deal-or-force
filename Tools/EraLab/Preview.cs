using System.Text.Json;
using DealOrForce.Simulation.Eras;

namespace DealOrForce.EraLab;

internal static class Preview
{
    // Alternative inputs for a designer to inspect, not observed dates, GDP
    // or calibrated coefficients. The order and windows come from the R2 plan.
    public static void Write(Gate[] gates, EraClock opening, string path)
    {
        var runs = new List<List<int[]>>();
        var start = new DateOnly(1986, 1, 1);
        for (int mode = 0; mode < 3; mode++)
        for (int policy = 0; policy < 2; policy++)
        {
            var series = new List<int[]>();
            runs.Add(series);
            var clock = opening;
            var stage = opening.Index;
            double port = 0, interior = 0;
            int[] tech = new int[gates.Length];
            for (var day = 0; ; day += 7)
            {
                var date = start.AddDays(day);
                if (date.Year > 2024) break;
                double years = day / 365.2425;
                // Two lasting signs in the open run, one in the closed run.
                ulong signs = clock.Index switch {
                    7 => (years >= 3 ? 1UL : 0) | (mode == 0 && years >= 5 ? 2UL : 0),
                    8 => (years >= 20 ? 1UL : 0) | (mode == 0 && years >= 22 ? 2UL : 0),
                    _ => 0
                };
                clock = clock.Step(gates, day, date.Year, signs, mode == 2);
                tech[8] = Math.Min(100, (int)(years * (policy == 0 ? 11 : 6)));
                tech[9] = Math.Clamp((int)((years - 15) * (policy == 0 ? 6 : 3)), 0, 100);
                stage = EraClock.AdvanceCountry(stage, tech);
                var w = clock.Blend(day, gates);
                // Diffusion is deliberately a separate state. Research alone
                // does not connect a specific factory to a market.
                double market = clock.Index == 7 ? 0 : clock.Index == 8 ? w : 1;
                if (stage >= 8)
                {
                    port += (1 - port) * (policy == 0 ? .010 : .005) * (.3 + .7 * market);
                    interior += (port - interior) * (policy == 0 ? .0012 : .008);
                }
                if (date.Month != 12 || date.Day < 25) continue;
                series.Add([date.Year, clock.Index, stage, (int)Math.Round(w * 100), (int)clock.Forced,
                    (int)clock.Met, tech[8], tech[9], (int)Math.Round(port * 100), (int)Math.Round(interior * 100)]);
            }
            if (series.Count != 39) throw new InvalidDataException("snapshot count");
        }
        var html = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "template.html"));
        File.WriteAllText(path, html.Replace("/*RUNS*/", JsonSerializer.Serialize(runs)));
    }
}
