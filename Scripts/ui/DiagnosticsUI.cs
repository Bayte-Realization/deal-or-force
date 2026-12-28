using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private GameDiagnosticLogger _engineLog;
    private readonly List<double> _frameDurations = new(600);
    private readonly WeakReference<Campaign> _timedCampaign = new(null);
    private ulong _redrawsAtWindowStart;
    private readonly Dictionary<string, (double Time, long Allocations, int Runs)> _lastProfiles = new();

    private long _lastProcessEndTicks, _gapStartedTicks, _gapEndedTicks;
    private ulong _pipelinesSeen;

    /// <summary>Pipelines the renderer has had to compile since it was last asked: the classic stall of a first appearance.</summary>
    private static ulong PipelineCount() =>
        (ulong)(Performance.GetMonitor(Performance.Monitor.PipelineCompilationsCanvas) + Performance.GetMonitor(Performance.Monitor.PipelineCompilationsMesh) +
                Performance.GetMonitor(Performance.Monitor.PipelineCompilationsSurface) + Performance.GetMonitor(Performance.Monitor.PipelineCompilationsDraw));

    private ulong PipelinesCompiled()
    {
        var count = PipelineCount();
        var fresh = count >= _pipelinesSeen ? count - _pipelinesSeen : 0;
        _pipelinesSeen = count;
        return fresh;
    }

    private void StartDiagnostics()
    {
        // The journal goes where the player's other files are, so `logs/` holds the engine log
        // and these channels side by side instead of the two folders it used to be.
        // On Android, mirror to app-specific external storage so My Files & adb can read performance.log directly.
        var logDir = DealOrForce.Platform.BootCrashDiagnostics.IsAndroidRuntime &&
                     !string.IsNullOrWhiteSpace(DealOrForce.Platform.BootCrashDiagnostics.AccessibleLogDirectory)
            ? DealOrForce.Platform.BootCrashDiagnostics.AccessibleLogDirectory
            : GamePaths.Logs;
        if (!DiagnosticLogs.Start(logDir) &&
            !string.Equals(logDir, GamePaths.Logs, StringComparison.OrdinalIgnoreCase))
            DiagnosticLogs.Start(GamePaths.Logs);
        if (!DiagnosticLogs.Enabled)
        {
            if (DiagnosticLogs.LastFailure.Length > 0) GD.PushWarning("Diagnostic files unavailable: " + DiagnosticLogs.LastFailure);
            return;
        }
        _engineLog = new GameDiagnosticLogger();
        OS.AddLogger(_engineLog);
        DiagnosticLogs.Write("system", $"ENGINE version={Engine.GetVersionInfo()} renderer={RenderingServer.GetCurrentRenderingMethod()} gpu={RenderingServer.GetVideoAdapterName()} cpu={OS.GetProcessorName()} viewport={GetViewport().GetVisibleRect().Size} game={SaveSystem.GameVersion} map={SaveSystem.MapDataVersion}");
    }

    public override void _ExitTree()
    {
        // Static event publishers outlive the campaign scene. A later scene's
        // method group is a different delegate and cannot undo these registrations.
        Simulation.Controls.BatchActionUndo.Changed -= OnBatchUndoChanged;
        InterfaceSkin.Changed -= OnControlsSkinChanged;
        if (ReferenceEquals(ActiveControlsHost, this)) ActiveControlsHost = null;
        if (_menuWorkshopExit is not null) return;
        Loc.LanguageChanged -= RefreshHandbookLanguage;
        if (_stepCompletionCampaign is not null)
            _stepCompletionCampaign.StepCompleted -= CampaignStepCompleted;
        _stepCompletionCampaign = null;
        // A save still being written finishes before the game goes: it is the one the player
        // just asked for, or the month's autosave, and quitting is not a reason to lose it.
        WaitForPendingSave();
        PlayerSettings.FlushPendingWrites();
        _modLoader.StopCode();
        // GameDiagnosticLogger inherits Godot.Logger (RefCounted); never manually Dispose().
        if (_engineLog is not null) { OS.RemoveLogger(_engineLog); _engineLog = null; }
        DiagnosticLogs.Stop();
    }

    private ulong _lastFrameUsec;
    // Collections and their pauses, per frame and per window: a stall that a collection caused
    // says so, and a window says how much of it the collector had and how much the main thread
    // allocated (the young generation on a phone is small, so garbage per frame is frames lost).
    private bool _gcBaselineTaken;
    private int _frameGc0, _frameGc1, _frameGc2;
    private TimeSpan _frameGcPause, _windowGcPause;
    private long _windowMainAllocated;
    // Where the engine's side of a frame went: every node's processing, the renderer's setup,
    // and the processor's share of drawing the globe and the window. A long frame whose time is
    // outside this game's own _Process ("gap") is one of these, or the thread waiting its turn.
    private bool _rootRenderMeasured;
    private double _windowGpuMs;
    private double _windowEngineProcessMs, _windowRenderSetupMs, _windowGlobeRenderCpuMs, _windowRootRenderCpuMs;
    private TimeSpan _windowProcessCpu;
    private double _windowMainThreadCpuMs = -1;
    // What the frame thread allocated in each part of _Process while the simulation runs beside
    // it; main_allocated_bytes minus their sum is everything else on that thread.
    private long _windowAllocatedDrain, _windowAllocatedLockFree, _windowAllocatedHud, _windowAllocatedShell, _windowAllocatedGlobe;
    private long _windowAllocatedTotal;

    private void ReportFrameCost(double delta)
    {
        if (!DiagnosticLogs.Enabled) return;
        FrameSeams.Listen();
        DiagnosticLogs.SetDay(_campaign.ElapsedDays);
        // Wall time, not delta: the engine caps delta, so every stall longer than 150 ms was
        // written as 150 and the worst hitches - the ones a player calls a freeze - looked alike.
        var now = Time.GetTicksUsec();
        if (!_timedCampaign.TryGetTarget(out var timed) || !ReferenceEquals(timed, _campaign))
        {
            // Loading day 4356 is not simulating 4356 days during one frame window.
            _timedCampaign.SetTarget(_campaign);
            _lastFrameUsec = now;
            _frameReportDay = _campaign.ElapsedDays;
            _windowProcessCpu = default;
            _windowMainThreadCpuMs = -1;
            _lastProfiles.Clear();
            _gcBaselineTaken = false;
            ResetFrameWindow(GC.GetTotalPauseDuration());
            FrameSeams.ForgetSteps();
            return;
        }
        var wall = _lastFrameUsec == 0 ? delta * 1000 : (now - _lastFrameUsec) / 1000.0;
        _lastFrameUsec = now;
        int gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1), gc2 = GC.CollectionCount(2);
        var gcPause = GC.GetTotalPauseDuration();
        if (!_gcBaselineTaken)
        {
            _gcBaselineTaken = true;
            (_frameGc0, _frameGc1, _frameGc2, _frameGcPause, _windowGcPause) = (gc0, gc1, gc2, gcPause, gcPause);
            _windowMainAllocated = GC.GetAllocatedBytesForCurrentThread();
            _windowAllocatedTotal = GC.GetTotalAllocatedBytes(false);
        }
        int frameGc0 = gc0 - _frameGc0, frameGc1 = gc1 - _frameGc1, frameGc2 = gc2 - _frameGc2;
        var frameGcPauseMs = (gcPause - _frameGcPause).TotalMilliseconds;
        (_frameGc0, _frameGc1, _frameGc2, _frameGcPause) = (gc0, gc1, gc2, gcPause);
        // These are the engine's figures for the frame that has just been drawn, which is the
        // frame the gap belongs to.
        var rootRid = GetViewport().GetViewportRid();
        if (!_rootRenderMeasured) { RenderingServer.ViewportSetMeasureRenderTime(rootRid, true); _rootRenderMeasured = true; }
        var engineProcessMs = Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000.0;
        var renderSetupMs = RenderingServer.GetFrameSetupTimeCpu();
        var globeRenderCpuMs = Math.Max(0.0, _globe?.MeasuredRenderCpuMs ?? 0.0);
        var rootRenderCpuMs = RenderingServer.ViewportGetMeasuredRenderTimeCpu(rootRid);
        _windowEngineProcessMs += engineProcessMs;
        _windowRenderSetupMs += renderSetupMs;
        _windowGlobeRenderCpuMs += globeRenderCpuMs;
        _windowRootRenderCpuMs += rootRenderCpuMs;
        _windowGpuMs += Math.Max(0.0, _globe?.MeasuredRenderGpuMs ?? 0.0) + Math.Max(0.0, RenderingServer.ViewportGetMeasuredRenderTimeGpu(rootRid));
        _frameReportFrames++;
        _frameReportAccumulator += wall / 1000.0;
        if (_frameDurations.Count < 4096) _frameDurations.Add(wall);
        if (wall >= StallLogMs && (StallLogMs < 100 || !_isBackgroundFramePaced)) DiagnosticLogs.Write("performance", $"FRAME_STALL frame_ms={DiagnosticLogs.N(wall)} speed={_speed} paused={_campaign.IsPaused} pending_seconds={DiagnosticLogs.N(_frameClock.Pending)} " +
            $"phases=gap={DiagnosticLogs.N(_reportedFrame.EngineGap)}/proc={DiagnosticLogs.N(_reportedFrame.Process)}/drain={DiagnosticLogs.N(_reportedFrame.Drain)}/lf={DiagnosticLogs.N(_reportedFrame.LockFree)}/fw={DiagnosticLogs.N(_reportedFrame.FencedWait)}/fr={DiagnosticLogs.N(_reportedFrame.FencedRead)}/hud={DiagnosticLogs.N(_reportedFrame.HudRefresh)}/shell={DiagnosticLogs.N(_reportedFrame.NewShell)}/globe={DiagnosticLogs.N(_reportedFrame.FencedGlobe)}/mod={DiagnosticLogs.N(_reportedFrame.Mods)}/save={DiagnosticLogs.N(_reportedFrame.Autosave)}/clk={DiagnosticLogs.N(_reportedFrame.SyncClock)} " +
            $"after={ButtonMotion.LastPressed} {DiagnosticLogs.N((now - ButtonMotion.LastPressedUsec) / 1000.0)}ms_ago " +
            $"gc={frameGc0}/{frameGc1}/{frameGc2} gc_pause_ms={DiagnosticLogs.N(frameGcPauseMs)} " +
            $"engine=process={DiagnosticLogs.N(engineProcessMs)}/setup={DiagnosticLogs.N(renderSetupMs)}/globe_cpu={DiagnosticLogs.N(globeRenderCpuMs)}/root_cpu={DiagnosticLogs.N(rootRenderCpuMs)} " +
            FrameSeams.ClockMarks(_gapStartedTicks, _gapEndedTicks) + " " +
            FrameSeams.Describe(_gapStartedTicks, _gapEndedTicks) + $" lf_by_time={_globe?.LockFreeTimes()} pipelines={PipelinesCompiled()} " + FrameSeams.DescribeSteps());
        FrameSeams.ForgetSteps();
        if (_frameReportAccumulator < 5) return;
        var seconds = _frameReportAccumulator;
        var days = _campaign.ElapsedDays - _frameReportDay;
        _frameReportDay = _campaign.ElapsedDays;
        _frameDurations.Sort();
        var p95 = _frameDurations[(int)Math.Floor((_frameDurations.Count-1)*.95)];
        var maximum = _frameDurations[^1];
        // background_paced: the window was behind another or minimised and BackgroundFramePacing held it
        // to its low rate. Without it, a window of 10 fps read as a stall (5 December 2026: 176 of 264
        // windows of an evening's play were the game waiting while the owner took screenshots).
        DiagnosticLogs.Write("performance", $"FRAME_WINDOW seconds={DiagnosticLogs.N(seconds)} frames={_frameReportFrames} fps={DiagnosticLogs.N(_frameReportFrames/seconds)} p95_ms={DiagnosticLogs.N(p95)} max_ms={DiagnosticLogs.N(maximum)} speed={_speed} paused={_campaign.IsPaused} background_paced={_isBackgroundFramePaced} network_client={IsNetworkClient} days_per_second={DiagnosticLogs.N(days/seconds)} pending_seconds={DiagnosticLogs.N(_frameClock.Pending)} managed_heap_bytes={GC.GetTotalMemory(false)} engine_bytes={OS.GetStaticMemoryUsage()} video_bytes={(long)Performance.GetMonitor(Performance.Monitor.RenderVideoMemUsed)} texture_bytes={(long)Performance.GetMonitor(Performance.Monitor.RenderTextureMemUsed)} buffer_bytes={(long)Performance.GetMonitor(Performance.Monitor.RenderBufferMemUsed)} objects={(long)Performance.GetMonitor(Performance.Monitor.ObjectCount)} resources={(long)Performance.GetMonitor(Performance.Monitor.ObjectResourceCount)} nodes={(long)Performance.GetMonitor(Performance.Monitor.ObjectNodeCount)} orphans={(long)Performance.GetMonitor(Performance.Monitor.ObjectOrphanNodeCount)} process_bytes={PrivateBytes()} gc_counts={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)} borders_rebuilt={CampaignDiplomacy.Rebuilds-_frameReportRebuilds} map_revisions={_campaign.MapRevision-_frameReportRevision} gc_pause_ms={DiagnosticLogs.N((gcPause - _windowGcPause).TotalMilliseconds)} main_allocated_bytes={GC.GetAllocatedBytesForCurrentThread() - _windowMainAllocated} " +
            $"gpu_ms_per_frame={DiagnosticLogs.N(_frameReportFrames > 0 ? _windowGpuMs / _frameReportFrames : 0)} engine_process_ms={DiagnosticLogs.N(_windowEngineProcessMs)} render_setup_ms={DiagnosticLogs.N(_windowRenderSetupMs)} globe_render_cpu_ms={DiagnosticLogs.N(_windowGlobeRenderCpuMs)} root_render_cpu_ms={DiagnosticLogs.N(_windowRootRenderCpuMs)} last_drag_scale={DiagnosticLogs.N(_globe?.LastTouchDragScale ?? 0f)} " +
            $"{ProcessorUse(seconds)} allocated_by_part=drain={_windowAllocatedDrain}/lf={_windowAllocatedLockFree}/hud={_windowAllocatedHud}/shell={_windowAllocatedShell}/globe={_windowAllocatedGlobe} " +
            $"last_map_calls={_globe?.LastMapDrawCalls ?? -1} batched_names={_globe?.BatchedCountryNames ?? 0} native_letters={_globe?.NativeCountryGlyphs ?? 0} " +
            $"map_redraws={MapRedrawsInWindow()} lf_by_part={LockFreeAllocations()} army_by_part={ArmyAllocations()} {SimulationThreadUse()} " +
            $"allocated_total_bytes={Math.Max(0, GC.GetTotalAllocatedBytes(false) - _windowAllocatedTotal)} " +
            FrameSeams.ClockMarks(_gapStartedTicks, _gapEndedTicks));
        ResetFrameWindow(gcPause);
        foreach (var sample in SimProfiler.All.OrderBy(s => s.Name))
        {
            var last = _lastProfiles.GetValueOrDefault(sample.Name);
            var calls = sample.Runs-last.Runs;
            var elapsed = sample.TotalMilliseconds-last.Time;
            if (calls > 0) DiagnosticLogs.Write("performance", $"CALC_WINDOW name={sample.Name} calls={calls} total_ms={DiagnosticLogs.N(elapsed)} mean_ms={DiagnosticLogs.N(elapsed/calls)} last_ms={DiagnosticLogs.N(sample.LastMilliseconds)} allocated_bytes={sample.AllocatedBytes-last.Allocations}");
            _lastProfiles[sample.Name] = (sample.TotalMilliseconds, sample.AllocatedBytes, sample.Runs);
        }
    }

    private ulong MapRedrawsInWindow()
    {
        var current = _globe?.MapRedrawsRequested ?? 0;
        return current >= _redrawsAtWindowStart ? current - _redrawsAtWindowStart : current;
    }

    private void ResetFrameWindow(TimeSpan gcPause)
    {
        _redrawsAtWindowStart = _globe?.MapRedrawsRequested ?? 0;
        (_windowAllocatedDrain, _windowAllocatedLockFree, _windowAllocatedHud, _windowAllocatedShell, _windowAllocatedGlobe) = (0, 0, 0, 0, 0);
        MapCpuTiming.Flush();
        _windowGpuMs = 0;
        (_windowEngineProcessMs, _windowRenderSetupMs, _windowGlobeRenderCpuMs, _windowRootRenderCpuMs) = (0, 0, 0, 0);
        _windowGcPause = gcPause;
        _windowMainAllocated = GC.GetAllocatedBytesForCurrentThread();
        _windowAllocatedTotal = GC.GetTotalAllocatedBytes(false);
        _frameReportRebuilds = CampaignDiplomacy.Rebuilds;
        _frameReportRevision = _campaign.MapRevision;
        _frameReportAccumulator = 0;
        _frameReportFrames = 0;
        _frameDurations.Clear();
    }

    /// <summary>
    /// The whole process's private memory - what the player sees in the task manager. The heap
    /// and the engine's own allocator were a tenth of it in a long 2046 campaign; the rest is the
    /// renderer and the driver, so the log carries their counters beside it to show which grows.
    /// </summary>
    /// <summary>Where the memory is (MemoryReport); for tools that drive the game, and the console's `memory`.</summary>
    [DealOrForce.Simulation.ToolHook] public string MemoryReport(int top = 25) => DealOrForce.MemoryReport.Build(top);

    /// <summary>
    /// How many processor cores the whole game kept busy over the window, and what share of the
    /// window this thread - the one that runs the frame - was actually on a core. A frame thread
    /// near 1 is short of processor; one well below it was waiting: for the graphics card, for
    /// the display, or for its turn behind the simulation's threads. The second figure is read
    /// from /proc, so it is -1 where there is none (Windows).
    /// </summary>
    private string ProcessorUse(double seconds)
    {
        TimeSpan processCpu;
        using (var process = System.Diagnostics.Process.GetCurrentProcess()) processCpu = process.TotalProcessorTime;
        var cores = _windowProcessCpu == default || seconds <= 0 ? -1 : (processCpu - _windowProcessCpu).TotalSeconds / seconds;
        _windowProcessCpu = processCpu;
        var threadMs = -1.0;
        try
        {
            const string path = "/proc/thread-self/stat";
            if (System.IO.File.Exists(path))
            {
                var text = System.IO.File.ReadAllText(path);
                var fields = text[(text.LastIndexOf(')') + 2)..].Split(' ');
                // utime and stime, in clock ticks of 10 ms.
                threadMs = (long.Parse(fields[11], System.Globalization.CultureInfo.InvariantCulture) +
                            long.Parse(fields[12], System.Globalization.CultureInfo.InvariantCulture)) * 10.0;
            }
        }
        catch (Exception) { threadMs = -1; }
        var share = threadMs < 0 || _windowMainThreadCpuMs < 0 || seconds <= 0 ? -1 : (threadMs - _windowMainThreadCpuMs) / (seconds * 1000.0);
        _windowMainThreadCpuMs = threadMs;
        return $"cores_busy={DiagnosticLogs.N(cores)} frame_thread_on_cpu={DiagnosticLogs.N(share)}";
    }

    private (double Work, double Gate, double Reader, double Frame, double Pace) _windowSimThread;
    private (double Milliseconds, long Count) _windowSimSnapshots;

    // A probe's knob: shorter frames are written out too, whether or not the window is in front.
    private static readonly int StallLogMs =
        int.TryParse(System.Environment.GetEnvironmentVariable("DOF_STALL_MS"), out var asked) ? Math.Clamp(asked, 5, 100) : 100;

    /// <summary>
    /// The simulation's own thread over the window, in milliseconds: at work, waiting for the gate, standing aside for
    /// a reader, waiting for the picture, waiting out a paced day; and the snapshots it made for the picture.
    /// </summary>
    private string SimulationThreadUse()
    {
        var now = _simRunner.ReadWorkerTimings();
        var snapshots = _simRunner.ReadSnapshotTimings();
        var was = _windowSimThread;
        if (now.Work < was.Work) was = default;
        var count = snapshots.Count < _windowSimSnapshots.Count ? default : _windowSimSnapshots;
        _windowSimThread = now;
        _windowSimSnapshots = (snapshots.Milliseconds, snapshots.Count);
        return $"sim_work_ms={DiagnosticLogs.N(now.Work - was.Work)} sim_gate_ms={DiagnosticLogs.N(now.Gate - was.Gate)} " +
               $"sim_reader_ms={DiagnosticLogs.N(now.Reader - was.Reader)} sim_frame_ms={DiagnosticLogs.N(now.Frame - was.Frame)} " +
               $"sim_pace_ms={DiagnosticLogs.N(now.Pace - was.Pace)} sim_snapshot_ms={DiagnosticLogs.N(snapshots.Milliseconds - count.Milliseconds)} " +
               $"sim_snapshots={snapshots.Count - count.Count} clock_allowance={DiagnosticLogs.N(BigCores.ClockAllowance())} max_fps={Engine.MaxFps}" +
               _globe?.TakeMapReadCounts() + CampaignAccessGate.TakeAsks();
    }

    /// <summary>What each part of the lock-free map sync allocated over the window, and the counters started again.</summary>
    private string LockFreeAllocations()
    {
        if (_globe is null) return "";
        var counted = _globe.LockFreeAllocated;
        var text = new System.Text.StringBuilder(80);
        for (var i = 0; i < counted.Length; i++)
        {
            if (i > 0) text.Append('/');
            text.Append(GlobePresentation.LockFreeParts[i]).Append('=').Append(counted[i]);
            counted[i] = 0;
        }
        return text.ToString();
    }

    private string ArmyAllocations()
    {
        if (_globe is null) return "";
        var counted = _globe.ArmyAllocated;
        var text = new System.Text.StringBuilder(48);
        for (var i = 0; i < counted.Length; i++)
        {
            if (i > 0) text.Append('/');
            text.Append(GlobePresentation.ArmyParts[i]).Append('=').Append(counted[i]);
            counted[i] = 0;
        }
        return text.ToString();
    }

    private static long PrivateBytes()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        return process.PrivateMemorySize64;
    }
}
