// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime;
using Godot;

namespace DealOrForce;

// The development probe runs on a private copy of a late save. Count only
// complete draw-to-draw intervals. Keep the final pause and capture outside.
internal sealed class LateFrameSample
{
    private readonly List<ulong> _gaps = new(4096);
    private TimeSpan _gc = GC.GetTotalPauseDuration();
    private TimeSpan _jit = JitInfo.GetCompilationTime();
    private TimeSpan _main = JitInfo.GetCompilationTime(currentThread: true);
    private ulong _previous;

    internal void AfterDraw()
    {
        var now = Time.GetTicksUsec();
        if (_previous != 0) _gaps.Add(now - _previous);
        _previous = now;
    }

    internal void Stop()
    {
        _main = JitInfo.GetCompilationTime(currentThread: true) - _main;
        _jit = JitInfo.GetCompilationTime() - _jit;
        _gc = GC.GetTotalPauseDuration() - _gc;
    }

    internal bool Report()
    {
        if (_gaps.Count == 0) return false;
        GD.Print(FormattableString.Invariant(
            $"LATE_WORK jit_main_ms={_main.TotalMilliseconds:F3} jit_process_ms={_jit.TotalMilliseconds:F3} gc_pause_ms={_gc.TotalMilliseconds:F3}"));
        _gaps.Sort();
        ulong At(double fraction) => _gaps[(int)Math.Ceiling(fraction * _gaps.Count) - 1];
        GD.Print($"LATE_FRAMES gaps={_gaps.Count} p50_us={At(.50)} p95_us={At(.95)} p99_us={At(.99)} max_us={_gaps[^1]} over50ms={_gaps.Count(x => x > 50_000)} over100ms={_gaps.Count(x => x > 100_000)} over250ms={_gaps.Count(x => x > 250_000)}");
        return true;
    }
}
