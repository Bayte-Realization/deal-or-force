using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // Explicit development-only probe of a private copied fixture. Normal launches
    // neither read a save nor advance it, and the player's archive is never a target.
    private async Task VerifyLateSaveStability(DealOrForceGame game, string path, int days)
    {
        var fullPath = Path.GetFullPath(path);
        if (!PrivateLateCopy(fullPath)) return;
        var args = OS.GetCmdlineUserArgs();
        if (args.Contains("--verify-late-save-idle-clock") || WantsLateGestureWindow(args))
            await ConfigureVerificationWindow();
        await game.VerificationRestoreCopiedSave(fullPath);
        var world = game.VerificationWorld;
        Check(world.IsPaused && world.ProvinceMap is not null, "copied late campaign loads paused with the real province map");
        if (world.ProvinceMap is null) return;
        await InspectLateSave(game, world, args, (fullPath, days));
    }

    private async Task InspectLateSave(DealOrForceGame game, Campaign world, string[] args, (string Path, int Days) sample)
    {
        if (WantsLateGestureWindow(args)) await InspectLateInterface(game, world, args);
        else if (args.Contains("--verify-late-save-idle-clock")) await VerifyLateClock(game, world);
        else if (args.Contains("--verify-late-save-layers")) await VerifyLateLayers(game, world);
        else if (args.Contains("--verify-late-save-flags")) await VerifyRestoredFlags(game, world);
        else if (args.Contains("--verify-late-save-quicksave")) await VerifyLateQuicksave(game, Path.GetDirectoryName(sample.Path)!);
        else await AdvanceLateFixture(game, sample.Path, sample.Days);
    }

    private Task InspectLateInterface(DealOrForceGame game, Campaign world, string[] args)
    {
        var index = Array.IndexOf(args, "--verify-late-save-caption");
        if (index >= 0) return VerifyStoredCaption(game, world, int.Parse(args[index + 1]));
        var claim = Array.IndexOf(args, "--verify-late-save-land-name");
        if (claim >= 0) return VerifyRestoredClaim(game, world, int.Parse(args[claim + 1]));
        var places = Array.IndexOf(args, "--verify-late-save-deal-places");
        if (places >= 0) return VerifyTerritoryLinks(game, world, int.Parse(args[places + 1]));
        if (args.Contains("--verify-late-save-strain")) return VerifyStrainForecast(game, world);
        if (args.Contains("--verify-late-save-yards")) return VerifyLateShipyard(game, world);
        if (args.Contains("--verify-late-save-dispatch")) return VerifyStoredDispatch(game, world);
        if (args.Contains("--verify-late-save-army")) return VerifyRunningArmy(game, world);
        return VerifyRunningDiplomacy(game, world);
    }

    private async Task AdvanceLateFixture(DealOrForceGame game, string fullPath, int days)
    {
        var world = game.VerificationWorld;
        var start = world.ElapsedDays;
        if (world.NationByTag("RUS") is { } identity)
            GD.Print($"LATE_SAVE_IDENTITY tag={identity.Tag} name={identity.Name} display={identity.DisplayName} " +
                $"formed={identity.FormedNationId} colour={identity.Color} people={identity.Population}");
        game.VerificationFocusAdministration(world.Player);
        GetTree().Root.Size = new(1920, 1080);
        await Wait(.5);
        if (OS.GetCmdlineUserArgs().Contains("--verify-late-save-realtime"))
            await VerifyLateSpeed(game, fullPath, start, days);
        else
            await VerifyLateNativeDays(world, start, days);
    }

    private bool PrivateLateCopy(string fullPath)
    {
        var temporaryRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var valid = fullPath.StartsWith(temporaryRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(fullPath);
        Check(valid, "late-save renderer probe only accepts an existing private temporary copy");
        return valid;
    }

    private async Task VerifyLateLayers(DealOrForceGame game, Campaign world)
    {
        var fp = CampaignFingerprint.ForNetwork(world);
        await Wait(5);
        Check(await CountryLabelsReady(game, TimeSpan.FromSeconds(20)), "restored country names settle before measuring the map");
        var globe = game.VerificationGlobe;
        var names = globe.VerificationCountrySignature();
        var words = globe.VerificationCountryWords();
        Check(words.Count > 0 && words.Valid, "restored names have complete glyph coverage and finite positions");
        await Capture("late-layers-before");
        await MapLayerProbe.Run(globe, game.VerificationBenchViewport(), 17);
        await Wait(.4);
        await Capture("late-layers-after");
        Check(names == globe.VerificationCountrySignature(), "all country names and visibilities return exactly");
        Check(world.IsPaused && fp == CampaignFingerprint.ForNetwork(world), "render diagnostics preserve the campaign");
    }

    private async Task VerifyLateSpeed(DealOrForceGame game, string fullPath, int start, int days)
    {
        var world = game.VerificationWorld;
        // Drive the actual _Process/StepFor loop, not synchronous TickDay calls.
        // Keep diagnostic output alongside the private fixture as well.
        DiagnosticLogs.Stop();
        DiagnosticLogs.Start(Path.Combine(Path.GetDirectoryName(fullPath)!, "native-realtime-logs"));
        var frames = new LateFrameSample();
        var realtime = Stopwatch.StartNew();
        RenderingServer.FramePostDraw += frames.AfterDraw;
        try
        {
            game.VerificationStartMaximumSpeed();
            while (world.ElapsedDays < start + days && world.SimulationFault.Length == 0)
            {
                if (realtime.Elapsed.TotalSeconds >= 120) break;
                await Wait(.2);
            }
        }
        finally
        {
            RenderingServer.FramePostDraw -= frames.AfterDraw;
            realtime.Stop();
            frames.Stop();
            world.IsPaused = true;
            world.FinishStep();
        }
        if (DisplayServer.GetName() != "headless")
            Check(frames.Report(), "late campaign produced consecutive rendered frames");
        Check(world.ElapsedDays >= start + days && world.SimulationFault.Length == 0,
            "late save advances through actual high-speed frames without a campaign fault");
        using var process = Process.GetCurrentProcess(); process.Refresh();
        GD.Print($"LATE_SAVE_REALTIME_RESULT start={start} end={world.ElapsedDays} seconds={realtime.Elapsed.TotalSeconds:0.###} " +
            $"speed={world.Speed} private_bytes={process.PrivateMemorySize64} managed_bytes={GC.GetTotalMemory(false)} " +
            $"logs={DiagnosticLogs.DirectoryPath} failures={_failures}");
        await Capture("late-save-realtime");
    }

    private async Task VerifyLateNativeDays(Campaign world, int start, int days)
    {
        var repairsBefore = Warfare.RepairedBattleAssignments;
        for (var day = 0; day < days; day++)
        {
            world.IsPaused = false;
            try { world.TickDay(); world.FinishStep(); }
            finally { world.IsPaused = true; }
            // Draw every simulated day. This exercises actual labels, counters and
            // deferred frees instead of calling a headless simulation a renderer test.
            await Wait(.04);
            if (world.ElapsedDays != start + day + 1 || world.SimulationFault.Length > 0)
            {
                Check(false, "late-save native day completes without simulation fault");
                break;
            }
            if ((day + 1) % 10 == 0 || day + 1 == days)
            {
                using var process = Process.GetCurrentProcess();
                process.Refresh();
                GD.Print($"LATE_SAVE_NATIVE day={world.ElapsedDays} days={day + 1} formations={world.Armies.Count} " +
                    $"private_bytes={process.PrivateMemorySize64} working_set={process.WorkingSet64} managed_bytes={GC.GetTotalMemory(false)}");
            }
        }
        Check(world.ElapsedDays == start + days && world.SimulationFault.Length == 0,
            "late-save native renderer completes requested days without a campaign fault");
        Check(world.IsPaused, "late-save probe leaves the private copied campaign paused");
        GD.Print($"LATE_SAVE_NATIVE_RESULT start={start} end={world.ElapsedDays} requested_days={days} " +
            $"repaired_assignments={Warfare.RepairedBattleAssignments - repairsBefore} failures={_failures}");
        await Capture("late-save-stability");
    }

    // Keep the loaded viewpoint, observer seat and agenda. No synthetic ticks,
    // pans, screenshots or dismissal of decisions inside the measurement.
    private async Task VerifyLateClock(DealOrForceGame game, Campaign world)
    {
        var shell = System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") == "classic" ? "classic" : "new";
        var lang = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
        if (lang is "russian" or "english") Loc.Language = lang;
        SettingsCatalog.Store("ui_shell", shell);
        game.Call("ApplySetting", "ui_shell");
        game.Call("RefreshLocalisedText");
        await Wait(.25);
        // A private Windows desktop may wait 80 ms for presentation even
        // with no map geometry. Compare a separate run without that wait.
        // Leave the selected FPS cap, save and persisted settings alone.
        var saved = DisplayServer.WindowGetVsyncMode();
        bool free = OS.GetCmdlineUserArgs().Contains("--verify-late-save-no-vsync");
        try
        {
            if (free) DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
            await SampleLateClock(game, world, shell);
        }
        finally
        {
            if (free) DisplayServer.WindowSetVsyncMode(saved);
        }
    }

    private async Task SampleLateClock(DealOrForceGame game, Campaign world, string shell)
    {
        var from = world.ElapsedHours;
        var player = world.Player?.Id;
        var observer = world.ObserverMode;
        var globe = game.VerificationGlobe;
        GD.Print($"LATE_CLOCK_BEGIN hours={from} shell={shell} locale={Loc.Language} viewport={GetTree().Root.Size} observer={observer} cap={Engine.MaxFps} vsync={DisplayServer.WindowGetVsyncMode()}");
        var speed = OS.GetCmdlineUserArgs().Contains("--verify-late-save-fast-clock") ? 8 : 1;
        game.VerificationLateSpeed(speed);
        await MeasureClockWindows(game, world, speed);
        Check(world.ElapsedHours > from && world.SimulationFault.Length == 0, "idle clock advances without a campaign fault");
        Check(world.Player?.Id == player && world.ObserverMode == observer, "idle clock keeps the original seat");
        Check(globe.BatchedCountryNames + globe.NativeCountryGlyphs > 0,
            "restored country names are present after the clock sample");
        await Capture("late-running-clock");
        game.VerificationPause();
        await Capture("late-idle-clock");
    }

    private async Task MeasureClockWindows(DealOrForceGame game, Campaign world, int speed)
    {
        var globe = game.VerificationGlobe;
        var samples = new System.Collections.Generic.List<double>(600);
        var scene = GetTree();
        for (var window = 0; window < 4; ++window)
        {
            samples.Clear();
            var start = Stopwatch.GetTimestamp();
            var previous = start;
            var pause = GC.GetTotalPauseDuration();
            var first = world.ElapsedHours;
            do
            {
                await ToSignal(scene, SceneTree.SignalName.ProcessFrame);
                var now = Stopwatch.GetTimestamp();
                samples.Add(Stopwatch.GetElapsedTime(previous, now).TotalMilliseconds);
                previous = now;
            } while (Stopwatch.GetElapsedTime(start, previous).TotalSeconds < 5);
            var seconds = Stopwatch.GetElapsedTime(start, previous).TotalSeconds;
            var gc = (GC.GetTotalPauseDuration() - pause).TotalMilliseconds;
            var running = world.Speed == speed && !world.IsPaused && world.SimulationFault.Length == 0;
            samples.Sort();
            var p95 = samples[(int)Math.Ceiling(samples.Count * .95) - 1];
            GD.Print(FormattableString.Invariant($"LATE_CLOCK window={window} live={running} h0={first} h1={world.ElapsedHours} seconds={seconds:F3} n={samples.Count} fps={samples.Count/seconds:F2} p95_ms={p95:F2} max_ms={samples[^1]:F2} over50={samples.Count(x => x > 50)} over100={samples.Count(x => x > 100)} gc_ms={gc:F2} calls={globe.LastMapDrawCalls} batched={globe.BatchedCountryNames} fallback={globe.NativeCountryGlyphs} nodes={Performance.GetMonitor(Performance.Monitor.ObjectNodeCount)}"));
            if (!running) break;
        }
    }

    private async Task VerifyRestoredFlags(DealOrForceGame game, Campaign world)
    {
        var fp = CampaignFingerprint.ForNetwork(world);
        var retired = world.Nations.Count(n => n.RetiredDay >= 0);
        GD.Print($"LATE_FLAGS total={world.Nations.Count} retired={retired} day={world.ElapsedDays}");
        for (int pass = 0; pass <= 3; pass++)
        {
            var start = Stopwatch.GetTimestamp();
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            if (pass > 0) game.VerificationBindCampaignIdentityFlags(world);
            var cost = GC.GetAllocatedBytesForCurrentThread() - allocated;
            var bind = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            var queued = DealOrForceGame.PendingFlagWarmups;
            var watch = Stopwatch.StartNew();
            while (DealOrForceGame.PendingFlagWarmups > 0 && watch.Elapsed.TotalSeconds < 75)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            GD.Print($"FLAG_REBIND pass={pass} cpu_thread_bytes={cost} bind_us={bind:F0} queued={queued} settle_ms={watch.ElapsedMilliseconds}");
            Check(DealOrForceGame.PendingFlagWarmups == 0 && DealOrForceGame.FlagTextureFor(world.Player.Tag) is not null,
                "reloading the roster finishes with a flag for the player");
            DealOrForceGame.VerificationFlagThumbnails(Array.Empty<string>());
            if (pass == 0) await Capture("late-flags");
        }
        CheckFormerFlags(world);
        Check(CampaignFingerprint.ForNetwork(world) == fp, "preparing flags preserves the world");
    }

    private void CheckFormerFlags(Campaign world)
    {
        foreach (var former in world.Nations.Where(n => n.RetiredDay >= 0 && !string.IsNullOrWhiteSpace(n.Tag)).Take(12))
        {
            var flag = DealOrForceGame.FlagTextureFor(former.Tag);
            Check(flag != null && flag.GetSize().X > 0 && flag.GetSize().Y > 0 &&
                flag == DealOrForceGame.FlagTextureFor(former.Tag), "former seat flag can be read from history " + former.Tag);
        }
    }

    private async Task VerifyLateQuicksave(DealOrForceGame game, string root)
    {
        var world = game.VerificationWorld;
        var deadline = Time.GetTicksMsec() + 10_000;
        while (!game.VerificationOwnsBackgroundSave && Time.GetTicksMsec() < deadline) await Wait(.05);
        Check(game.VerificationOwnsBackgroundSave, "late campaign uses the background save path");
        if (!game.VerificationOwnsBackgroundSave) return;

        var path = Path.Combine(root, SaveSystem.QuickSlot + SaveSystem.Extension);
        Check(!File.Exists(path), "quicksave verification starts with an empty private slot");
        if (File.Exists(path)) return;
        var (save, dispatchMs) = DispatchQuickSave(game, world, path);
        await save.WaitAsync(TimeSpan.FromSeconds(45));

        var loaded = await Task.Run(() => SaveSystem.Load(root, SaveSystem.QuickSlot, "", world.ProvinceMap.ProvinceCount));
        Check(loaded.Success && loaded.Campaign.Date.Equals(world.Date) && loaded.Campaign.ElapsedHours == world.ElapsedHours &&
              loaded.Metadata.NationTag == world.Player.Tag && world.IsPaused,
            "the production quicksave restores the paused late campaign at its captured date");
        GD.Print(FormattableString.Invariant($"LATE_QUICKSAVE dispatch_ms={dispatchMs:F3} bytes={new FileInfo(path).Length}"));
    }

    private (Task Pending, double Milliseconds) DispatchQuickSave(DealOrForceGame game, Campaign world, string path)
    {
        var previous = game.VerificationPendingSave;
        world.AccessGate.EnterWrite();
        try
        {
            using var key = new InputEventKey { Pressed = true, Keycode = Key.F5 };
            var dispatch = Stopwatch.GetTimestamp();
            game._Input(key);
            var dispatchMs = Stopwatch.GetElapsedTime(dispatch).TotalMilliseconds;
            var save = game.VerificationPendingSave;
            Check(!ReferenceEquals(save, previous) && !save.IsCompleted && !File.Exists(path),
                "F5 queues the save while the current game frame still owns the campaign");
            return (save, dispatchMs);
        }
        finally { world.AccessGate.ExitWrite(); }
    }
}

public partial class DealOrForceGame
{
    internal bool VerificationOwnsBackgroundSave => WantsBackgroundSimulation && _simRunner.IsActive &&
        ReferenceEquals(_simRunner.Campaign, _campaign);
    internal Task VerificationPendingSave => _pendingSave;

    internal void VerificationStartMaximumSpeed()
    {
        _frameReportAccumulator = 0; _frameReportFrames = 0; _frameDurations.Clear();
        _frameReportDay = _campaign.ElapsedDays; _lastProfiles.Clear();
        SetSpeed(Math.Max(1, _campaign?.Defines?.MaxSpeed ?? 8));
    }

    internal async Task VerificationRestoreCopiedSave(string path)
    {
        // Override BEFORE the real load path. Even an autosave or UI callback in
        // this process can write only beside the disposable fixture, not Documents.
        _saveRoot = Path.GetDirectoryName(path)!;
        var restored = await RunLoadingOperation("Restoring a campaign", async () =>
        {
            await RestoreArchiveVersion(Path.GetFileNameWithoutExtension(path), previous: false);
            _campaign.IsPaused = true;
            await WaitForMapPresentation();
        }, canReturn: true);
        if (!restored) throw new InvalidOperationException("Private late-save fixture could not be restored.");
        Refresh();
    }
}
