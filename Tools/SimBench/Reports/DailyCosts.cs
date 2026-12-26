using System;
using System.Diagnostics;

namespace DealOrForce.Tools;

/// <summary>Report main-thread work separately from the whole-process GC counter.
/// The measured loop performs no formatting, sorting or file I/O.</summary>
internal sealed class DailyCosts
{
    private readonly double[] _elapsed;
    private readonly long[] _local;
    private int _slowest;
    private int _largest;
    private long _total;

    internal DailyCosts(int days)
    {
        _elapsed = new double[days];
        _local = new long[days];
    }

    internal void Record(int index, long start, long allocatedBefore)
    {
        _elapsed[index] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        var bytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        _local[index] = bytes;
        _total += bytes;
        if (bytes > _local[_largest]) _largest = index;
        if (_elapsed[index] > _elapsed[_slowest]) _slowest = index;
    }

    internal void Report(long processBytes)
    {
        var days = _elapsed.Length;
        if (days == 0) return;
        Array.Sort(_elapsed);
        Array.Sort(_local);
        int left = (days - 1) / 2, right = days / 2, p95 = (int)Math.Ceiling(.95 * days) - 1;
        var medianMs = .5 * (_elapsed[left] + _elapsed[right]);
        var medianBytes = .5 * (_local[left] + _local[right]);
        Console.WriteLine(FormattableString.Invariant(
            $"  DAILY_COST days={days} median_ms={medianMs:F3} p95_ms={_elapsed[p95]:F3} max_ms={_elapsed[^1]:F3} slowest_day={_slowest + 1} main_median_bytes={medianBytes:F1} main_p95_bytes={_local[p95]} main_max_bytes={_local[^1]} largest_day={_largest + 1} main_total_bytes={_total} process_bytes={processBytes}"));
    }
}
