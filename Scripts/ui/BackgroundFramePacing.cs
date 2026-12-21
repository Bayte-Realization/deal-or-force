using System;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

// A paused game behind other windows does not need sixty frames a second of the map shader.
public partial class DealOrForceGame
{
    /// <summary>True whenever the window is unfocused/minimised or intentionally background-throttled.</summary>
    private bool _isBackgroundFramePaced;
    private ulong _fpsSettingsCheckedAtMsec;
    private int _cachedMaxFps = -1;
    private int _cachedBackgroundFps = -1;
    private int _cachedRestFps;
    private ulong _lastInputMsec;
    private bool _isRestFramePaced;

    /// <summary>How long after the last touch a phone goes on drawing at the full rate: a panel opens, a swipe runs out.</summary>
    internal const ulong RestAfterMsec = Platform.MobileFrameBudget.RestAfterMs;

    // DOF_MAX_FPS is a probe's knob: a phone is measured at another rate without another build.
    private static readonly int ProbeFps =
        int.TryParse(System.Environment.GetEnvironmentVariable("DOF_MAX_FPS"), out var asked) ? Math.Clamp(asked, 0, 240) : 0;

    private static bool MobileCadence => _isMobileRuntime || Platform.GodotPlatformBridge.EmulatedPhone;

    private void NoteFrameInput()
    {
        _lastInputMsec = Time.GetTicksMsec();
        if (!MobileCadence || _isBackgroundFramePaced || !_isRestFramePaced || _cachedMaxFps < 0) return;
        var active = Platform.AndroidThermal.Budget.Limit(_cachedMaxFps, 0, 0, true, false);
        if (ProbeFps > 0) active = Math.Min(active, ProbeFps);
        if (Engine.MaxFps != active) Engine.MaxFps = active;
        _isRestFramePaced = active != _cachedMaxFps;
    }

    // A visible, unfocused window may be on the player's other monitor. Only a
    // minimised window stops map work. The engine can still deliver process frames.
    private bool _desktopMapHeld;
    private bool _desktopWasBehind;
    private bool? _headlessWindow;
    private bool _desktopWasMinimized;
    private ulong _desktopAwayAt, _desktopResumeAt, _desktopLastFrameAt;
    private int _desktopResumeFrames;
    private int _desktopWarmFrames;
    private long _desktopWorkingSet;
    private bool _desktopMeasureResume;
    // Used only by the isolated export probe. No native window manipulation or focus stealing.
    private (bool Focused, bool Minimized)? _desktopProbeState;

    // Only record intervals inside the game. A frame after a pointer event
    // is not proof that the OS compositor presented it or a command succeeded.
    private long _recoveryStart, _recoveryDraw, _recoveryPointer;
    private int _recoveryFrames, _recoveryOver50, _recoveryOver250, _recoverySample;
    private double _recoveryFirst, _recoveryInput, _recoveryWorst;

    private void MeasureReturn(ulong elapsed)
    {
        var draw = FrameSeams.LastDrawEnded;
        if (draw > _recoveryDraw)
        {
            if (_recoveryFrames++ == 0)
                _recoveryFirst = System.Diagnostics.Stopwatch.GetElapsedTime(_recoveryStart, draw).TotalMilliseconds;
            else
            {
                var ms = System.Diagnostics.Stopwatch.GetElapsedTime(_recoveryDraw, draw).TotalMilliseconds;
                _recoveryWorst = Math.Max(_recoveryWorst, ms);
                if (ms > 50) _recoveryOver50++;
                if (ms > 250) _recoveryOver250++;
            }
            if (_recoveryPointer != 0 && _recoveryInput < 0 && draw >= _recoveryPointer)
                _recoveryInput = System.Diagnostics.Stopwatch.GetElapsedTime(_recoveryPointer, draw).TotalMilliseconds;
            _recoveryDraw = draw;
        }
        if (elapsed < (_recoverySample == 0 ? 1000UL : _recoverySample == 1 ? 5000UL : 30000UL)) return;
        DiagnosticLogs.Write("performance", $"WINDOW_DRAW elapsed_ms={elapsed} frames={_recoveryFrames} " +
            $"first_ms={DiagnosticLogs.N(_recoveryFirst)} after_input_ms={DiagnosticLogs.N(_recoveryInput)} " +
            $"worst_ms={DiagnosticLogs.N(_recoveryWorst)} over50={_recoveryOver50} over250={_recoveryOver250} " +
            $"working_set={System.Environment.WorkingSet} cap={Engine.MaxFps}");
        if (elapsed >= 30000) _recoveryStart = 0;
        else _recoverySample = elapsed >= 5000 ? 2 : 1;
    }

    private void RememberDesktopAbsence(ulong now)
    {
        // FocusOut can be the last notification before a long interval without
        // process callbacks. Capture the baseline here as well as in the poll.
        if (_desktopWasBehind || _isMobileRuntime || !_startupComplete) return;
        _desktopWasBehind = true;
        _desktopAwayAt = now;
        _desktopWorkingSet = DiagnosticLogs.Enabled ? System.Environment.WorkingSet : 0;
        _recoveryStart = 0;
        _desktopMeasureResume = false;
        _desktopWarmFrames = 0;
        _globe?.CancelArmyTargetPointer();
    }

    private void TrackDesktopWindow(ulong now, bool behind, bool minimized)
    {
        if (behind && !_desktopWasBehind) RememberDesktopAbsence(now);
        var restored = _desktopWasMinimized && !minimized;
        var focused = _desktopWasBehind && !behind;
        var away = now - _desktopAwayAt;
        var resume = restored || focused;
        _desktopMapHeld = (minimized || (resume && away >= 2000)) && _globe is { MapReady: true };
        if (resume)
        {
            _desktopWarmFrames = 3;
            _globe?.ResetIdleCadence();
            if (away >= 2000 && DiagnosticLogs.Enabled)
            {
                _recoveryDraw = _recoveryStart = System.Diagnostics.Stopwatch.GetTimestamp();
                _recoveryPointer = 0;
                _recoveryFirst = _recoveryInput = -1;
                _recoveryWorst = 0;
                _recoveryFrames = _recoveryOver50 = _recoveryOver250 = _recoverySample = 0;
                _desktopMeasureResume = true;
                _desktopResumeAt = now;
                _desktopResumeFrames = 0;
                DiagnosticLogs.Write("performance", $"WINDOW_RESUME away_ms={away} minimized={restored} " +
                    $"working_set_before={_desktopWorkingSet} working_set_now={System.Environment.WorkingSet} prior_frame_ms={now - _desktopLastFrameAt}");
            }
        }
        else if (_desktopWarmFrames > 0) _desktopWarmFrames--;
        if (_desktopMeasureResume && !minimized)
        {
            var elapsed = now - _desktopResumeAt;
            if (++_desktopResumeFrames <= 5 || elapsed >= 5000)
                DiagnosticLogs.Write("performance", $"WINDOW_RECOVERY frame={_desktopResumeFrames} elapsed_ms={elapsed} " +
                    $"interval_ms={now - _desktopLastFrameAt} working_set={System.Environment.WorkingSet} map_held={_desktopMapHeld}");
            if (elapsed >= 5000 && _desktopResumeFrames >= 5) _desktopMeasureResume = false;
        }
        if (_recoveryStart != 0 && !minimized) MeasureReturn(now - _desktopResumeAt);
        _desktopLastFrameAt = now;
        _desktopWasMinimized = minimized;
        _desktopWasBehind = behind;
    }

    /// <summary>
    /// Every frame: the player's frame limit, except while the game is paused and the window is
    /// not in front (or is minimised) - then "background_fps". A running game is never slowed,
    /// because the simulation's share of each frame is what moves the clock at the top speed.
    /// A strategy game is left paused in the background for hours; drawing the globe at full rate
    /// all that time was the graphics card running hot for a picture nobody was looking at.
    /// </summary>
    private void PaceBackgroundFrames(bool processFrame = false)
    {
        var now = Time.GetTicksMsec();
        if (_cachedMaxFps < 0 || now - _fpsSettingsCheckedAtMsec >= 500)
        {
            _fpsSettingsCheckedAtMsec = now;
            // These are string-valued choices, not sliders with a numeric 0..1 range.
            var maxFps = Math.Max(0, Whole("max_fps"));
            _cachedMaxFps = MobileCadence ? Platform.MobileFrameBudget.MobileMax(maxFps) : maxFps;
            _cachedBackgroundFps = Math.Max(0, Whole("background_fps"));
            _cachedRestFps = MobileCadence ? Math.Max(0, Whole("rest_fps")) : 0;
        }
        var limit = _cachedMaxFps;
        var background = _cachedBackgroundFps;
        var minimized = DisplayServer.WindowGetMode() == DisplayServer.WindowMode.Minimized;
        // The headless display server reports a permanently minimised window.
        // Keep verification and server-side map preparation alive there.
        if (minimized && (_headlessWindow ??= DisplayServer.GetName() == "headless")) minimized = false;
        var behind = minimized || !DisplayServer.WindowIsFocused();
        if (_desktopProbeState is { } sample)
        {
            minimized = sample.Minimized;
            behind = minimized || !sample.Focused;
        }
        if (processFrame && !_isMobileRuntime)
            TrackDesktopWindow(now, behind, minimized);
        var paused = _campaign is null || _campaign.IsPaused;
        _isBackgroundFramePaced = behind;
        var full = limit;
        if (ProbeFps > 0) limit = limit > 0 ? Math.Min(limit, ProbeFps) : ProbeFps;
        if (MobileCadence)
        {
            if (!behind) Platform.AndroidThermal.Poll(now);
            var idleCap = ProbeFps > 0 || _campaign is null || _isLoading ? 0 : _cachedRestFps;
            var moving = _globe?.IsActivelyPanning == true || _globe?.HandOnMap == true;
            limit = Platform.AndroidThermal.Budget.Limit(limit, idleCap, now - _lastInputMsec, moving, paused);
        }
        // A frame held back on purpose says nothing about what the phone can draw (MaintainQuality).
        _isRestFramePaced = limit != full;
        var wanted = behind && paused && background > 0 ? (limit > 0 ? Math.Min(limit, background) : background) : limit;
        // Focus notifications and settings can also write the engine's cap. Comparing
        // only our previous intent would miss such writes and leave a running clock slow.
        if (Engine.MaxFps != wanted) Engine.MaxFps = wanted;
    }
}
