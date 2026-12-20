using System;
using System.Globalization;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // Simulate only the platform samples, never minimise a user's real window.
    // Use actual process frames so a second callback cannot consume the restore gate.
    private async Task VerifyDesktopResume(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        world.IsPaused = true;
        try
        {
            game.VerifyWindowSample(true, false);
            await Wait(.5);
            var flags = game.VerifyCounterQueue();
            Check(flags.Coalesced, "1,500 counter reads of a cold tag queue one lookup, leaving the visual pass free of file loading");
            Check(flags.Bounded, "each flag service pass spends at most eight lookups even on cold flags");
            await Wait(.4);
            Check(game.VerifyCounterReady(), "queued flags become available even with the paused army standing still");
            var fps = Engine.MaxFps;
            var fingerprint = CampaignFingerprint.Of(world);
            Check(!game.VerifyWindowHeld, "desktop map active before focus changes");
            game.VerifyWindowSample(false, false);
            await Wait(.3);
            Check(!game.VerifyWindowHeld, "a visible background window still shows map changes");
            game.VerifyWindowSample(false, true);
            await Wait(2.25);
            Check(game.VerifyWindowHeld && game.VerificationBenchViewport().RenderTargetUpdateMode == SubViewport.UpdateMode.Disabled,
                "minimised desktop map holds the last surface");
            // SceneTreeTimer fires after processing. Align to the beginning of a
            // frame before injecting focus, as the OS notification would be.
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            game.VerifyWindowSample(true, false);
            var start = Time.GetTicksUsec();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(game.VerifyWindowHeld && Engine.MaxFps == fps, "first foreground frame restores FPS with the previous surface");
            var first = Time.GetTicksUsec() - start;
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(!game.VerifyWindowHeld && game.VerificationBenchViewport().RenderTargetUpdateMode != SubViewport.UpdateMode.Disabled,
                "second frame presents the live map");
            GD.Print($"DESKTOP_RESUME first_process_us={first} second_process_us={Time.GetTicksUsec()-start} cap={Engine.MaxFps}");
            for (int i = 0; i < 3; i++)
            {
                game.VerifyWindowSample(false, true);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                Check(game.VerifyWindowHeld, "repeat minimisation holds map");
                game.VerifyWindowSample(true, false);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                Check(!game.VerifyWindowHeld && Engine.MaxFps == fps, "short focus change has no warm-up wait");
            }
            Check(world.IsPaused && fingerprint == CampaignFingerprint.Of(world),
                "desktop return preserves the paused world's time and fingerprint");
            game.VerificationBenchSpeed(8);
            await Wait(.4);
            var day = world.ElapsedDays;
            game.VerifyWindowSample(false, true);
            await Wait(2.5);
            Check(game.VerifyWindowHeld && world.ElapsedDays > day, "minimised running campaign still advances");
            game.VerifyWindowSample(true, false);
            await Wait(.5);
            Check(!game.VerifyWindowHeld && !world.IsPaused && world.SimulationFault.Length == 0, "returning to a running world restores the map and clock");
        }
        finally
        {
            game.VerifyWindowClear();
        }
    }

    /// <summary>`--verify-bench-only`: graphics time of three views of a paused world, then a watched world at speed 8. The same file in both builds under comparison.</summary>
    private async Task VerifyBench(DealOrForceGame game)
    {
        SettingsCatalog.Store("ui_shell", "new");
        game.Call("ApplySetting", "ui_shell");
        await Wait(.3);
        game.VerificationBeginObserving();
        await Wait(1.5);
        var viewport = game.VerificationBenchViewport();
        RenderingServer.ViewportSetMeasureRenderTime(viewport.GetViewportRid(), true);
        foreach (var (view, latitude, longitude, distance) in new[] { ("world", 45f, 30f, 12.5f), ("europe", 50f, 22f, 9f), ("near", 52.5f, 24f, 6.2f) })
        {
            game.VerificationFocusMap(latitude, longitude, distance);
            await Wait(4.0);
            var sum = 0.0; var count = 0;
            var until = Time.GetTicksMsec() + 4000;
            while (Time.GetTicksMsec() < until)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                sum += RenderingServer.ViewportGetMeasuredRenderTimeGpu(viewport.GetViewportRid());
                count++;
            }
            GD.Print(string.Format(CultureInfo.InvariantCulture, "BENCH gpu {0} {1:0.00}", view, sum / Math.Max(1, count)));
            await Capture("bench-" + view);
        }
        game.VerificationFocusMap(48f, 14f, 9f);
        await Wait(2.0);
        game.VerificationBenchSpeed(8);
        var seconds = float.TryParse(System.Environment.GetEnvironmentVariable("DOF_TOUR_SECONDS"), NumberStyles.Float, CultureInfo.InvariantCulture, out var asked) ? asked : 120f;
        var day = game.VerificationWorld.ElapsedDays;
        var started = Time.GetTicksMsec();
        await Wait(seconds);
        var took = (Time.GetTicksMsec() - started) / 1000.0;
        GD.Print(string.Format(CultureInfo.InvariantCulture, "BENCH days {0} seconds {1:0.0} per_second {2:0.00}", game.VerificationWorld.ElapsedDays - day, took, (game.VerificationWorld.ElapsedDays - day) / took));
        GD.Print(string.Format(CultureInfo.InvariantCulture, "BENCH video_mb {0:0} private_mb {1:0}", Performance.GetMonitor(Performance.Monitor.RenderVideoMemUsed) / 1048576.0,
            System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64 / 1048576.0));
    }
}

public partial class DealOrForceGame
{
    internal (bool Coalesced, bool Bounded) VerifyCounterQueue() => _globe.VerifyCounterQueue();
    internal bool VerifyCounterReady() => _globe.VerifyCounterReady();

    internal void VerifyWindowSample(bool focused, bool minimized) => _desktopProbeState = (focused, minimized);
    internal void VerifyWindowClear() => _desktopProbeState = null;
    internal bool VerifyWindowHeld => _desktopMapHeld && _globe.DesktopMapHeld;
    internal void VerificationBenchSpeed(int speed) => SetSpeed(speed);
    internal SubViewport VerificationBenchViewport() => _globe.VerificationBenchViewport;
}

public sealed partial class GlobePresentation
{
    internal (bool Coalesced, bool Bounded) VerifyCounterQueue()
    {
        _flagsThisSync.Clear();
        _queuedFlagTags.Clear();
        _counterFlagQueue.Clear();
        var started = Time.GetTicksUsec();
        for (int i = 0; i < 1500; ++i) FlagThisSync("FRA");
        GD.Print($"DESKTOP_FLAG_READS stacks=1500 queued={_counterFlagQueue.Count} us={Time.GetTicksUsec()-started}");
        var one = _counterFlagQueue.Count == 1 && _flagsThisSync.Count == 0;
        foreach (var tag in new[] { "GBR", "RUS", "CHN", "USA", "JPN", "IND", "CAN", "MEX", "BRA", "ESP", "ITA" })
            FlagThisSync(tag);
        _servicedFlagFrame = ulong.MaxValue;
        ServiceCounterFlags();
        return (one, _counterFlagQueue.Count >= 4 && _queuedFlagTags.Count == _counterFlagQueue.Count);
    }
    internal bool VerifyCounterReady() => _flagsThisSync.TryGetValue("FRA", out var flag) && flag.Id != 0 && !_queuedFlagTags.Contains("FRA");
    internal SubViewport VerificationBenchViewport => _viewport;
}
