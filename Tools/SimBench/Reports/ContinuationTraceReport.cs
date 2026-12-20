using System;
using System.IO;
using System.Collections.Generic;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>
/// Compare two independent processes from the same world. Both can save on the
/// same day. One keeps ticking, the other supplies its checkpoint to --load.
/// With no --trace-dir this is also a no-write control.
/// </summary>
internal static class ContinuationTraceReport
{
    [SimBenchReport("--continuation-trace", SimBenchPhase.PreWarm,
        Description = "DAYS SEED --scenario ID [--trace-after N] [--trace-dir NEW_DIR] [--load DIR SLOT] [--trace-reference LOG]")]
    public static int Run(SimBenchContext ctx)
    {
        var c = ctx.Campaign;
        var start = c.ElapsedDays;
        var offset = ctx.IntArg("--trace-after", ctx.Has("--trace-after") ? -1 : 0);
        var folder = ctx.Arg("--trace-dir");
        if (offset < 0 || offset > ctx.Days ||
            (ctx.Has("--trace-dir") && (string.IsNullOrWhiteSpace(folder) || folder.StartsWith("--") ||
                Directory.Exists(folder) || File.Exists(folder))))
        {
            Console.Error.WriteLine("Use an offset in 0..DAYS and a new checkpoint directory.");
            return 2;
        }
        // Use a separate process to avoid changing the live world's map or catalogs.
        var referencePath = ctx.Arg("--trace-reference");
        if (ctx.Has("--trace-reference") && !File.Exists(referencePath))
        {
            Console.Error.WriteLine("Missing --trace-reference LOG.");
            return 2;
        }
        using var reference = referencePath == null ? null : File.OpenText(referencePath);
        var differences = new HashSet<string>(StringComparer.Ordinal);
        LongCampaignWatchReport.CheckWorld(ctx);
        c.IsPaused = false;
        Console.WriteLine($"TRACE_BEGIN scenario={c.ScenarioId} seed={c.Seed} map={c.MapId} day={start} days={ctx.Days} after={offset}");
        for (int step = 0; step <= ctx.Days; step++)
        {
            if (step > 0)
            {
                if (!SimulationReportProgress.TickDay(c, out var error) || c.ElapsedDays != start + step)
                    throw new InvalidDataException($"Stopped at {start + step}: {error}");
            }
            if (step < offset)
            {
                if (step % 365 == 0) Console.WriteLine($"TRACE_WARM day={c.ElapsedDays} rng={c.Random.State}");
                continue;
            }

            if (step == offset && folder is not null)
            {
                Directory.CreateDirectory(folder);
                using var guard = new FileStream(Path.Combine(folder, "trace.lock"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                var signature = LongCampaignWatchReport.Signature(c);
                SaveSystem.Save(folder, "anchor", c, "");
                if (LongCampaignWatchReport.Signature(c) != signature || c.IsPaused)
                    throw new InvalidDataException("Save changed the live campaign.");
                Console.WriteLine($"TRACE_SAVED signature={signature}");
            }
            var row = Sample(c);
            Console.WriteLine(row);
            if (reference is not null)
                CompareDay(reference, row, differences);
        }
        LongCampaignWatchReport.CheckWorld(ctx);
        if (reference is not null)
        {
            if (ReadDay(reference) is not null)
                throw new InvalidDataException("Reference continues after the last requested day.");
            Console.WriteLine($"TRACE_COMPARE days={ctx.Days - offset + 1} differing_columns={differences.Count}");
        }
        Console.WriteLine($"TRACE_END signature={LongCampaignWatchReport.Signature(c)}");
        return differences.Count == 0 ? 0 : 1;
    }

    private static string ReadDay(StreamReader log)
    {
        while (log.ReadLine() is { } line)
            if (line.StartsWith("TRACE_DAY ", StringComparison.Ordinal)) return line;
        return null;
    }

    private static void CompareDay(StreamReader log, string actual, HashSet<string> differences)
    {
        var line = ReadDay(log) ?? throw new InvalidDataException("Reference has too few days.");
        if (actual == line) return;
        var expected = line.Split(' ');
        var fields = actual.Split(' ');
        if (expected.Length != fields.Length || expected[1] != fields[1])
            throw new InvalidDataException($"Reference is misaligned at {fields[1]}.");
        for (int i = 2; i < fields.Length; i++)
        {
            if (fields[i] == expected[i]) continue;
            var key = fields[i][..fields[i].IndexOf('=')];
            if (!expected[i].StartsWith(key + "=", StringComparison.Ordinal))
                throw new InvalidDataException($"Reference column {i} must be {key}.");
            if (differences.Add(key))
                Console.WriteLine($"TRACE_FIRST {fields[1]} expected_{expected[i]} actual_{fields[i]}");
        }
    }

    private static string Sample(Campaign c)
    {
        // Preserve the actual iteration order. Integer bits detect changes below
        // the precision of formatted fiscal totals, including signed zero.
        static void Add(ref ulong hash, float value) =>
            hash = unchecked((hash ^ BitConverter.SingleToUInt32Bits(value)) * 1099511628211UL);
        const ulong basis = 14695981039346656037UL;
        ulong gdp = basis, money = basis, prices = basis, goods = basis, trade = basis, order = basis;
        foreach (var n in c.Nations)
        {
            Add(ref order, n.Id);
            Add(ref gdp, n.Gdp);
            Add(ref money, n.Treasury);
            Add(ref money, n.PublicDebt);
            Add(ref trade, n.WeeklyTradeBalance);
            foreach (var (key, q) in n.Market)
            {
                Add(ref order, (int)key);
                Add(ref prices, q.Price);
                Add(ref goods, q.Demand);
                Add(ref goods, q.Production);
                Add(ref trade, q.Imports);
                Add(ref trade, q.Exports);
            }
        }
        var owners = XxHash64.HashToUInt64(MemoryMarshal.AsBytes(c.ProvinceMap.ProvinceToNation.AsSpan()));
        return $"TRACE_DAY day={c.ElapsedDays} rng={c.Random.State} owners={owners:X16} order={order:X16} gdp={gdp:X16} money={money:X16} prices={prices:X16} goods={goods:X16} trade={trade:X16} world={CampaignFingerprint.Of(c):X16}";
    }
}
