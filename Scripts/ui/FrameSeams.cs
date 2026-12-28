using System.Diagnostics;
using System.Text;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// What lies between the game's own frame and the next: the map's frame, the other nodes, the drawing, the wait.
///
/// The log called all of it "gap", and nine stalls in ten were a gap (1 December 2026): the map's frame is a node's
/// own and runs after the game's, so its work was counted as the engine's. The seams are the engine's two signals
/// round the drawing and the map's own clock; a stall now says which side of them it fell on.
/// </summary>
internal static class FrameSeams
{
    private const int Parts = 14;
    private static readonly string[] Names = new string[Parts];
    private static readonly double[] Spent = new double[Parts];
    private static readonly double[] Cpu = new double[Parts];
    private static int _parts;
    private static long _mapStarted, _partStarted, _drawStarted, _drawEnded;
    private static bool _listening;
    internal static long LastDrawEnded => _drawEnded;
    // Existing release samples stay bounded; opt-in probes extend the same timing to every screen.
    private static readonly bool TraceAllMenuOpens =
        string.Equals(System.Environment.GetEnvironmentVariable("DOF_TRACE_MENU_OPEN"), "1", System.StringComparison.Ordinal);
    internal static string WatchedMenu(string screen) =>
        !string.IsNullOrEmpty(screen) && (TraceAllMenuOpens || screen is "Trade" or "Diplomacy") ? screen : null;
    private static readonly System.Collections.Generic.Dictionary<string, int> MenuCounts = new(3);
    private static (string Screen, long Start, long End, long Bytes) _pendingMenu;

    /// <summary>The map's last frame, its drawing and the time from the end of the drawing, in milliseconds.</summary>
    internal static double MapMs { get; private set; }
    internal static double DrawMs { get; private set; }

    internal static void Listen()
    {
        if (_listening) return;
        MapCpuTiming.Configure(Parts);
        _listening = true;
        RenderingServer.FramePreDraw += () => _drawStarted = Stopwatch.GetTimestamp();
        RenderingServer.FramePostDraw += () =>
        {
            _drawEnded = Stopwatch.GetTimestamp();
            DrawMs = Stopwatch.GetElapsedTime(_drawStarted, _drawEnded).TotalMilliseconds;
            // Report the handler and the subsequent frame even when it was
            // too short for FRAME_STALL. This is not a display presentation timestamp.
            if (_pendingMenu.Screen is { } screen)
            {
                var sample = _pendingMenu;
                _pendingMenu = default;
                MenuCounts.TryGetValue(screen, out var index);
                MenuCounts[screen] = index + 1;
                DiagnosticLogs.Write("performance", System.FormattableString.Invariant(
                    $"MENU_OPEN screen={screen} pass={index} sync_ms={Stopwatch.GetElapsedTime(sample.Start, sample.End).TotalMilliseconds:F3} frame_ms={Stopwatch.GetElapsedTime(sample.Start, _drawEnded).TotalMilliseconds:F3} bytes={sample.Bytes} handler_us={Micros(sample.Start)} postdraw_us={Micros(_drawEnded)}"));
            }
        };
    }

    // Monotonic anchors for aligning performance traces. A draw can precede
    // presentation by several frames. Ignore a draw from an earlier gap.
    private static long Micros(long stamp) => (long)(stamp * (1_000_000d / Stopwatch.Frequency));

    internal static string ClockMarks(long start, long end)
    {
        bool drawn = start > 0 && _drawStarted >= start && _drawEnded >= _drawStarted && _drawEnded <= end;
        return $"gap_us={Micros(start)} predraw_us={(drawn ? Micros(_drawStarted) : 0)} " +
            $"postdraw_us={(drawn ? Micros(_drawEnded) : 0)} process_us={Micros(end)}";
    }

    internal static void MapBegins()
    {
        _mapStarted = _partStarted = Stopwatch.GetTimestamp();
        _parts = 0;
        if (MapCpuTiming.Active) MapCpuTiming.Begin();
    }

    /// <summary>The part of the map's frame that has just been done.</summary>
    internal static void MapPart(string name)
    {
        var now = Stopwatch.GetTimestamp();
        if (_parts < Parts)
        {
            Names[_parts] = name;
            Spent[_parts] = Stopwatch.GetElapsedTime(_partStarted, now).TotalMilliseconds;
            if (MapCpuTiming.Active) Cpu[_parts] = MapCpuTiming.Record(name, Spent[_parts]);
            _parts++;
        }
        _partStarted = now;
    }

    // HUD children appear next to their enclosing step. Durations overlap.
    // With tracing off the default struct skips both clocks and allocation counters.
    private static readonly bool TraceHud =
        string.Equals(System.Environment.GetEnvironmentVariable("DOF_TRACE_HUD"), "1", System.StringComparison.Ordinal);
    internal static Step Hud(string name) => TraceHud ? new Step(name) : default;

    /// <summary>One step inside a frame that can be long: named in the log when it took a millisecond or 64 KB.</summary>
    internal readonly struct Step : System.IDisposable
    {
        private readonly string _name, _menu;
        private readonly long _started, _allocated;

        internal Step(string name, string menu = null)
        {
            _name = name;
            _menu = menu;
            _allocated = System.GC.GetAllocatedBytesForCurrentThread();
            _started = Stopwatch.GetTimestamp();
        }

        public void Dispose()
        {
            if (_name is null) return;
            var end = Stopwatch.GetTimestamp();
            var spent = Stopwatch.GetElapsedTime(_started, end).TotalMilliseconds;
            var bytes = System.GC.GetAllocatedBytesForCurrentThread() - _allocated;
            if (_menu is not null && _listening && (!MenuCounts.TryGetValue(_menu, out var count) || count < 2))
                _pendingMenu = (_menu, _started, end, bytes);
            if (_steps >= StepNames.Length || spent < 1.0 && bytes < 65536) return;
            StepNames[_steps] = _name;
            StepSpent[_steps] = spent;
            StepBytes[_steps++] = bytes;
        }
    }

    private static readonly string[] StepNames = new string[24];
    private static readonly double[] StepSpent = new double[24];
    private static readonly long[] StepBytes = new long[24];
    private static int _steps;

    internal static void NoteStep(string name, double spent)
    {
        if (_steps >= StepNames.Length) return;
        StepNames[_steps] = name;
        StepSpent[_steps] = spent;
        StepBytes[_steps++] = 0;
    }

    /// <summary>The steps since the last frame was reported.</summary>
    internal static string DescribeSteps()
    {
        if (_steps == 0) return "steps=none";
        var text = new StringBuilder(160).Append("steps=");
        for (var i = 0; i < _steps; i++)
        {
            if (i > 0) text.Append('/');
            text.Append(StepNames[i]).Append('=').Append(DiagnosticLogs.N(StepSpent[i]));
            if (StepBytes[i] >= 65536) text.Append('(').Append(StepBytes[i] / 1024).Append("KB)");
        }
        return text.ToString();
    }

    internal static void ForgetSteps() => _steps = 0;

    internal static void MapEnds() => MapMs = Stopwatch.GetElapsedTime(_mapStarted).TotalMilliseconds;

    /// <summary>The gap that has just ended, taken apart: the other nodes, the drawing, the wait after it, and the map's costly parts.</summary>
    internal static string Describe(long gapStarted, long gapEnded)
    {
        if (gapStarted == 0 || _drawStarted < gapStarted || _drawEnded < _drawStarted) return "seams=none";
        var tree = Stopwatch.GetElapsedTime(gapStarted, _drawStarted).TotalMilliseconds - MapMs;
        var wait = Stopwatch.GetElapsedTime(_drawEnded, gapEnded).TotalMilliseconds;
        var text = new StringBuilder(160).Append("seams=map=").Append(DiagnosticLogs.N(MapMs)).Append("/nodes=").Append(DiagnosticLogs.N(tree))
            .Append("/draw=").Append(DiagnosticLogs.N(DrawMs)).Append("/wait=").Append(DiagnosticLogs.N(wait));
        for (var i = 0; i < _parts; i++)
        {
            if (Spent[i] < 1.0) continue;
            text.Append('/').Append(Names[i]).Append('=').Append(DiagnosticLogs.N(Spent[i]));
            if (MapCpuTiming.Active && Cpu[i] >= 0)
                text.Append('/').Append(Names[i]).Append("_cpu=").Append(DiagnosticLogs.N(Cpu[i]));
        }
        return text.ToString();
    }
}
