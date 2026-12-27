// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>Compare the next days of a disk restore in a fresh process with
/// the continuously running owner. Loading must not change its catalogues.</summary>
internal sealed class CheckpointContinuation
{
    internal const string Flag = "--watch-ahead";
    private const string Prefix = "WATCH_NEXT ";
    private readonly Dictionary<int, string> _expected = new();
    public int Days { get; }
    private int _checked;

    public CheckpointContinuation(SimBenchContext ctx)
    {
        if (!ctx.Has(Flag)) return;
        Days = ctx.IntArg(Flag, -1);
        if (Days is < 1 or > 28) throw new ArgumentException("Use --watch-ahead <days> from 1 to 28.");
    }

    public void ReadReply(string reply, int start)
    {
        int count = 0;
        foreach (var line in reply.Split('\n'))
        {
            if (!line.StartsWith(Prefix, StringComparison.Ordinal)) continue;
            var pair = line[Prefix.Length..].TrimEnd().Split(' ', 2);
            if (pair.Length != 2 || !int.TryParse(pair[0], NumberStyles.None, CultureInfo.InvariantCulture, out int day) ||
                day != start + ++count || pair[1].Length == 0)
                throw new InvalidDataException("Malformed watch continuation.");
            if (_expected.TryGetValue(day, out var previous) && previous != pair[1])
                throw new InvalidDataException($"Two independent restores disagree at day {day}.");
            _expected[day] = pair[1];
        }
        if (count != Days) throw new InvalidDataException($"Expected {Days} future signatures and got {count}.");
    }

    public void Compare(Campaign c)
    {
        if (!_expected.Remove(c.ElapsedDays, out string expected)) return;
        var current = LongCampaignWatchReport.Signature(c);
        if (current != expected)
            throw new InvalidDataException($"After restore on day {c.ElapsedDays}: live={current}, restored={expected}.");
        _checked++;
        if (_expected.Count == 0)
            Console.WriteLine($"WATCH_MATCH through={c.ElapsedDays} checked={_checked} signature={current}");
    }

    // The target has already been measured and saved. Do not mix the tail
    // with its fiscal sample, elapsed days or benchmark timings.
    public void Finish(SimBenchContext ctx)
    {
        for (int day = 0; day < Days; ++day)
        {
            Advance(ctx);
            Compare(ctx.Campaign);
        }
        if (_expected.Count != 0) throw new InvalidDataException("Unchecked post-load days.");
    }

    public void WriteReply(SimBenchContext ctx)
    {
        for (int day = 0; day < Days; ++day)
        {
            Advance(ctx);
            Console.WriteLine($"{Prefix}{ctx.Campaign.ElapsedDays} {LongCampaignWatchReport.Signature(ctx.Campaign)}");
        }
    }

    private static void Advance(SimBenchContext ctx)
    {
        var c = ctx.Campaign;
        var start = c.ElapsedDays;
        c.IsPaused = false;
        if (!SimulationReportProgress.TickDay(c, out var why) || c.ElapsedDays != start + 1)
            throw new InvalidDataException($"Watch continuation halted after {start}: {why}");
        LongCampaignWatchReport.CheckWorld(ctx);
    }
}
