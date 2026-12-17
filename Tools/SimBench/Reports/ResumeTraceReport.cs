using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>
/// Record the continuation of an untouched world. In a separate process use --load
/// and --resume-check to find the first differing day, including the moment of load.
/// </summary>
internal static class ResumeTraceReport
{
    [SimBenchReport("--resume-record", SimBenchPhase.PreWarm,
        Description = "DAYS SEED --scenario ID --resume-record EMPTY_DIR --resume-after N")]
    public static int Record(SimBenchContext ctx) => Run(ctx, false);

    [SimBenchReport("--resume-check", SimBenchPhase.PreWarm,
        Description = "DAYS SEED --scenario ID --load DIR resume --resume-check DIR")]
    public static int Check(SimBenchContext ctx) => Run(ctx, true);

    private static int Run(SimBenchContext ctx, bool check)
    {
        try
        {
            var c = ctx.Campaign;
            var after = check ? 0 : ctx.IntArg("--resume-after", -1);
            var folder = ctx.Arg(check ? "--resume-check" : "--resume-record");
            if (string.IsNullOrWhiteSpace(folder) || folder.StartsWith("--", StringComparison.Ordinal) ||
                !int.TryParse(ctx.Args[0], out var days) || days < 1 || days != ctx.Days ||
                ctx.Arg("--scenario") != c.ScenarioId || after < 0 ||
                ctx.Has("--resume-record") == ctx.Has("--resume-check") ||
                check && (!ctx.Has("--load") || ctx.Has("--resume-after")) ||
                ctx.Has("--calendar") || ctx.Has("--split") || ctx.Has("--define"))
                throw new ArgumentException("Supply scenario, days and either an empty output directory with offset or a reference and load.");
            c.IsPaused = false;
            LongCampaignWatchReport.CheckWorld(ctx);
            folder = Path.GetFullPath(folder);
            if (!check)
            {
                Directory.CreateDirectory(folder);
                if (Directory.EnumerateFileSystemEntries(folder).Any())
                    throw new IOException("Recording needs a new, empty directory.");
            }

            var path = Path.Combine(folder, "resume.trace");
            using var input = check ? File.OpenText(path) : null;
            using var output = check ? null : new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write));
            for (var i = 0; i < after; ++i) Advance(c);
            LongCampaignWatchReport.CheckWorld(ctx);
            var initial = State(c);
            if (!check)
            {
                SaveSystem.Save(folder, "resume", c, "");
                if (State(c) != initial) throw new InvalidDataException("Save changed the live world.");
            }
            Console.WriteLine($"RESUME_START check={check} day={c.ElapsedDays} signature={initial}");
            for (var day = 0; ; ++day)
            {
                var current = day == 0 ? initial : State(c);
                if (check)
                {
                    var expected = input.ReadLine();
                    if (current != expected)
                        throw new InvalidDataException($"offset={day} day={c.ElapsedDays} expected={expected} actual={current}");
                }
                else output.WriteLine(current);

                if (day == days) break;
                Advance(c);
            }
            if (check && input.ReadLine() is not null)
                throw new InvalidDataException("Reference covers more days. Use the same length for both runs.");
            LongCampaignWatchReport.CheckWorld(ctx);
            Console.WriteLine($"RESUME_{(check ? "PASS" : "RECORDED")} days={days} day={c.ElapsedDays} date={c.Date}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"RESUME_FAIL {ex.Message}");
            return 1;
        }
    }

    private static void Advance(Campaign c)
    {
        var before = c.ElapsedDays;
        if (!SimulationReportProgress.TickDay(c, out var problem) || c.ElapsedDays != before + 1)
            throw new InvalidDataException($"Clock stopped after {before} days. {problem}");
    }

    // Keep the published campaign fingerprint intact. The extra columns include inputs
    // whose effects may be invisible in that fingerprint until the next cabinet meeting.
    private static string State(Campaign c)
    {
        static void Mix(ref ulong hash, long value) => hash = unchecked((hash ^ (ulong)value) * 1099511628211UL);
        ulong budgets = 14695981039346656037UL;
        foreach (var n in c.Nations)
        {
            Mix(ref budgets, n.Id);
            Mix(ref budgets, BitConverter.SingleToInt32Bits(n.TaxRate));
            Mix(ref budgets, BitConverter.SingleToInt32Bits(n.WeeklyBalance));
            Mix(ref budgets, n.SettledPlanKnown ? 1 : 0);
            if (!n.SettledPlanKnown) continue;
            Mix(ref budgets, BitConverter.SingleToInt32Bits(n.SettledPlanBalance));
            Mix(ref budgets, n.SettledRatesSignature);
        }
        ulong pairs = 14695981039346656037UL;
        foreach (var key in c.Relations.Keys) Mix(ref pairs, key);
        Mix(ref pairs, -1);
        foreach (var key in c.DormantRelations.Keys) Mix(ref pairs, key);
        return $"{LongCampaignWatchReport.Signature(c)} budgets={budgets:X16} pairs={pairs:X16}";
    }
}
