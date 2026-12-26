using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // One fresh process per sample. No tour, simulated steps, synthetic save, HUD warm-up or speed override.
    // DOF_VERIFICATION_DOCUMENTS=<absolute scratch directory>, DOF_EMULATE_PHONE=1
    // --windowed --resolution 1280x591 --rendering-method gl_compatibility --
    // --verify-build --verify-development --verify-first-play [--verify-language russian]
    private async Task VerifyFirstPlay(string[] args)
    {
        if (!args.Contains("--verify-development") || !HasIsolatedDocuments ||
            !System.IO.Path.IsPathFullyQualified(OS.GetEnvironment("DOF_VERIFICATION_DOCUMENTS")) ||
            !Platform.GodotPlatformBridge.EmulatedPhone || DisplayServer.GetName() == "headless" ||
            RenderingServer.GetCurrentRenderingMethod() != "gl_compatibility")
        {
            Check(false, "FIRST_PLAY requires --verify-development, absolute DOF_VERIFICATION_DOCUMENTS, DOF_EMULATE_PHONE and a rendered gl_compatibility window");
            return;
        }

        // Enter through the actual menu and the same result row, start button and time plate a player uses.
        await Wait(6);
        var menu = (MainMenuScene)GetTree().CurrentScene;
        var languageAt = Array.IndexOf(args, "--verify-language");
        if (languageAt >= 0 && languageAt + 1 < args.Length)
        {
            Loc.Language = args[languageAt + 1];
            SettingsCatalog.Store("language", Loc.Language);
            menu.Call("ApplyMenuSetting", "language");
            await Wait(.3);
        }
        SettingsCatalog.Store("fresh_world_each_game", false);
        SettingsCatalog.Store("ui_shell", "new");
        // Avoid the background cap on the paused campaign when the PC window is hidden.
        SettingsCatalog.Store("background_fps", "0");
        static void Press(Button button)
        {
            if (button is not { Disabled: false } || !button.IsVisibleInTree())
                throw new InvalidOperationException($"FIRST_PLAY setup button unavailable {button?.Name}");
            button.EmitSignal(BaseButton.SignalName.Pressed);
        }
        Press(menu.FindChild("NewCampaign", true, false) as Button);
        await Wait(.6);
        var list = menu.FindChild("ScenarioList", true, false);
        Press(list.FindChildren("*", "Button", true, false).OfType<Button>().Single(b =>
            b.HasMeta("scenario_id") && b.GetMeta("scenario_id").AsString() == "2024"));
        await Wait(.3);
        Press(menu.FindChild("StartSelectedScenario", true, false) as Button);
        var deadline = Time.GetTicksMsec() + 420_000;
        while (Time.GetTicksMsec() < deadline)
        {
            await Wait(.25);
            if (GetTree().CurrentScene is not DealOrForceGame game || game.VerificationLoading ||
                game.VerificationGlobe is not { IsMapPresentationReady: true } ||
                game.FindChild("PickerBeginButton", true, false) is not Button begin || !begin.IsVisibleInTree()) continue;
            var search = (LineEdit)game.FindChild("PickerCountrySearch", true, false);
            search.Text = "RUS";
            search.EmitSignal(LineEdit.SignalName.TextChanged, search.Text);
            await Wait(.2);
            var row = (Button)game.FindChild("PickerCountryRow0", true, false);
            if (row.FindChild("PickerCountryTag", true, false) is not Label { Text: "RUS" })
                throw new InvalidOperationException("FIRST_PLAY RUS is not the first country search result");
            Press(row);
            await Wait(.75);
            Press(begin);
            await Wait(.6);
            var world = game.VerificationWorld;
            var runner = game.VerificationFirstPlayRunner;
            if (world.ScenarioId != "2024" || world.Player is not { Tag: "RUS", IsHuman: true } ||
                !game.VerificationBackgroundSimulation || !runner.DesiredPaused ||
                runner.ReadHudSnapshot(world) is not { IsPaused: true, ElapsedHours: 0, ElapsedDays: 0 } ||
                (IsInstanceValid(begin) && begin.IsVisibleInTree()))
                throw new InvalidOperationException("FIRST_PLAY expected the paused RUS 2024 opening with background simulation");
            var plate = (Button)game.FindChild("ShellDatePauseButton", true, false);
            var date = runner.ReadPresentationDate(world).Display(withTime: true);
            var label = plate.FindChildren("*", "Label", true, false).OfType<Label>()
                .Single(l => l.IsVisibleInTree() && l.Text == date);
            var speed = runner.DesiredSpeed;
            var nominal = BackgroundSimRunner.AdaptiveStepSecondsPerDay(world.Defines, speed, runner.MobilePacing);
            var step = world.Defines.HoursPerTick == 1 ? BackgroundSimRunner.AdaptiveStepHours(speed) : world.TickHours;
            GD.Print(FormattableString.Invariant($"FIRST_PLAY_SETUP scenario={world.ScenarioId} seed={world.Seed} nation={world.Player.Tag} provinces={world.ProvinceMap.ProvinceCount} lang={Loc.Language} speed={speed} step_h={step} nominal_step_ms={nominal * step * 1000 / 24:F2} nominal_day_ms={nominal * 1000:F2} mobile_pacing={runner.MobilePacing} smooth={runner.SmoothMode} scopes={SimProfiler.Enabled} window={GetTree().Root.Size} canvas={GetViewport().GetVisibleRect().Size} fps_cap={Engine.MaxFps} background_fps={SettingsCatalog.Chosen("background_fps")}"));
            var first = await MeasureFirstPlay(game, plate, label, "first", speed);
            if (first is null) return;
            await Wait(1);
            var resume = await MeasureFirstPlay(game, plate, label, "resume", speed);
            if (resume is not null)
                GD.Print($"FIRST_PLAY_COMPARE first_minus_resume_us draw={first.Draw - resume.Draw} hour={first.Hour - resume.Hour} label={first.Label - resume.Label} day={first.Day - resume.Day} max_gap={first.MaxGap - resume.MaxGap}");
            return;
        }
        Check(false, "FIRST_PLAY scenario picker timed out");
    }

    private sealed record PlayResult(long Draw, long Hour, long Label, long Day, long MaxGap);

    // FramePostDraw means engine draw completion. It is not a measurement of display presentation.
    // Observe the completed worker clock, the HUD snapshot and the drawn plate separately, with no gate reads.
    private async Task<PlayResult> MeasureFirstPlay(DealOrForceGame game, Button plate, Label label, string phase, int speed)
    {
        var world = game.VerificationWorld;
        var runner = game.VerificationFirstPlayRunner;
        var before = runner.ReadHudSnapshot(world) ?? throw new InvalidOperationException("FIRST_PLAY lost HUD snapshot");
        var initial = runner.ReadPresentationDate(world);
        var initialLabel = initial.Display(withTime: true);
        if (!runner.DesiredPaused || !before.IsPaused || !plate.IsVisibleInTree() || plate.Disabled ||
            !label.IsVisibleInTree() || label.Text != initialLabel || runner.DesiredSpeed != speed)
            throw new InvalidOperationException($"FIRST_PLAY phase={phase} clock not ready");
        static long Hours(GameDate date) => new DateTime(date.Year, date.Month, date.Day).Ticks / TimeSpan.TicksPerHour + date.Hour;
        var startHour = Hours(initial);
        var intervals = new List<ulong>(4096);
        var peaks = new (ulong Gap, ulong End, int Frame, long Hour, ulong Draw, FirstPlayPhases Cost)[3];
        var completion = new TaskCompletionSource<bool>();
        ulong anchor = 0, previous = 0, preDraw = 0, start = 0, sync = 0, firstDraw = 0, running = 0;
        ulong hour = 0, day = 0, hudHour = 0, hudDay = 0, labelHour = 0, labelDay = 0;
        long lastHour = 0, firstHours = 0;
        int signals = 0, beforeFrames = 0;
        string failure = null;
        bool finished = false;
        void Pressed() => signals++;
        void PreDraw() => preDraw = Time.GetTicksUsec();
        void PostDraw()
        {
            if (finished || failure != null) return;
            var now = Time.GetTicksUsec();
            var gap = now - previous;
            previous = now;
            if (start == 0) { beforeFrames++; return; }
            try
            {
                var elapsed = now - start;
                if (firstDraw == 0) firstDraw = elapsed;
                var snapshot = runner.ReadHudSnapshot(world);
                if (!game.VerificationBackgroundSimulation || snapshot is null || snapshot.HasSimulationFault)
                { failure = "simulation fault or missing worker"; return; }
                if (snapshot.Speed != speed) { failure = "speed changed"; return; }
                if (!snapshot.IsPaused && running == 0) running = elapsed;
                if (snapshot.IsPaused && running != 0 && day == 0)
                { failure = $"unexpected pause pending_events={snapshot.PendingEventCount}"; return; }
                if (hudHour == 0 && snapshot.ElapsedHours > before.ElapsedHours) hudHour = elapsed;
                if (hudDay == 0 && snapshot.ElapsedHours >= before.ElapsedHours + 24) hudDay = elapsed;
                var date = runner.ReadPresentationDate(world);
                var advanced = Hours(date) - startHour;
                if (advanced < lastHour) { failure = "published clock reversed"; return; }
                lastHour = advanced;
                if (advanced > 0 && hour == 0) { hour = elapsed; firstHours = advanced; }
                if (advanced >= 24 && day == 0) day = elapsed;
                if ((hour != 0 && labelHour == 0 || day != 0 && labelDay == 0) && label.IsVisibleInTree() &&
                    label.Text == date.Display(withTime: true))
                {
                    if (labelHour == 0) labelHour = elapsed;
                    if (day != 0) labelDay = elapsed;
                }
                intervals.Add(gap);
                for (int i = 0; i < peaks.Length; i++)
                {
                    if (gap <= peaks[i].Gap) continue;
                    for (int j = peaks.Length - 1; j > i; j--) peaks[j] = peaks[j - 1];
                    peaks[i] = (gap, elapsed, intervals.Count, advanced, now - preDraw, game.VerificationFirstPlayPhases);
                    break;
                }
                finished = day != 0 && hudDay != 0 && labelDay != 0 && elapsed >= day + 100_000;
                if (!finished && day != 0 && elapsed > day + 3_000_000) failure = "HUD did not follow completed day";
                if (!finished && elapsed > 90_000_000) failure ??= "timeout waiting for 24 hours";
            }
            catch (Exception ex) { failure = ex.ToString(); }
            finally { if (finished || failure != null) completion.TrySetResult(true); }
        }

        var viewport = plate.GetViewport();
        var point = plate.GetGlobalTransformWithCanvas() * (plate.Size * .5f);
        using var motion = new InputEventMouseMotion { Position = point, GlobalPosition = point };
        using var down = new InputEventMouseButton { Position = point, GlobalPosition = point,
            ButtonIndex = MouseButton.Left, ButtonMask = MouseButtonMask.Left, Pressed = true };
        using var up = new InputEventMouseButton { Position = point, GlobalPosition = point,
            ButtonIndex = MouseButton.Left, Pressed = false };
        viewport.PushInput(motion, true);
        GD.Print($"FIRST_PLAY_ARM phase={phase} from_h={before.ElapsedHours} focused={DisplayServer.WindowIsFocused()} fps_cap={Engine.MaxFps} ticks_us={Time.GetTicksUsec()}");
        (double Work, double Gate, double Reader, double Frame, double Pace) work;
        (double Milliseconds, long Bytes, long Count) snapshots;
        TimeSpan gc;
        using var limit = GetTree().CreateTimer(90);
        void Timeout()
        {
            failure ??= "timeout waiting for 24 hours";
            completion.TrySetResult(false);
        }
        limit.Timeout += Timeout;
        plate.Pressed += Pressed;
        RenderingServer.FramePreDraw += PreDraw;
        RenderingServer.FramePostDraw += PostDraw;
        try
        {
            // Start at a process boundary, after at least two real paused draws. Preserve
            // the previous draw to include time spent synchronously in the first click.
            var readyBy = Time.GetTicksMsec() + 8_000;
            do { await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }
            while (beforeFrames < 2 && Time.GetTicksMsec() < readyBy);
            if (beforeFrames < 2) throw new InvalidOperationException("FIRST_PLAY no rendered paused frames");
            work = runner.ReadWorkerTimings();
            snapshots = runner.ReadSnapshotTimings();
            gc = GC.GetTotalPauseDuration();
            anchor = previous;
            start = Time.GetTicksUsec();
            viewport.PushInput(down, true);
            viewport.PushInput(up, true);
            sync = Time.GetTicksUsec() - start;
            if (signals != 1 || runner.DesiredPaused) failure = $"clock did not accept click signals={signals}";
            if (failure == null) await completion.Task;
        }
        finally
        {
            limit.Timeout -= Timeout;
            RenderingServer.FramePostDraw -= PostDraw;
            RenderingServer.FramePreDraw -= PreDraw;
            if (IsInstanceValid(plate)) plate.Pressed -= Pressed;
        }

        var afterWork = runner.ReadWorkerTimings();
        var afterSnapshots = runner.ReadSnapshotTimings();
        var gcMs = (GC.GetTotalPauseDuration() - gc).TotalMilliseconds;
        if (!runner.DesiredPaused && game.VerificationBackgroundSimulation)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            viewport.PushInput(down, true);
            viewport.PushInput(up, true);
        }
        var deadline = Time.GetTicksMsec() + 5_000;
        while (runner.DesiredPaused && runner.ReadHudSnapshot(world) is { IsPaused: false } && Time.GetTicksMsec() < deadline)
            await Wait(.05);
        var paused = runner.ReadHudSnapshot(world);
        if (!runner.DesiredPaused || paused is not { IsPaused: true, HasSimulationFault: false })
            failure ??= "pause after sample failed or simulation faulted";
        if (running == 0 || hour == 0 || labelHour == 0 || hudHour == 0 || intervals.Count < 2)
            failure ??= "missing time transition or rendered frames";

        GD.Print($"FIRST_PLAY phase={phase} click_us={start} since_prev_draw_us={start - anchor} click_sync_us={sync} first_draw_us={firstDraw} running_snapshot_us={running} first_hour_us={hour} first_observed_h={firstHours} hud_hour_us={hudHour} label_hour_us={labelHour} first_day_us={day} hud_day_us={hudDay} label_day_us={labelDay} observed_h={lastHour} paused_h={paused?.ElapsedHours}");
        GD.Print(FormattableString.Invariant($"FIRST_PLAY_WORKER phase={phase} work_ms={afterWork.Work - work.Work:F2} gate_ms={afterWork.Gate - work.Gate:F2} reader_ms={afterWork.Reader - work.Reader:F2} frame_wait_ms={afterWork.Frame - work.Frame:F2} pacing_ms={afterWork.Pace - work.Pace:F2} snapshots={afterSnapshots.Count - snapshots.Count} snapshot_ms={afterSnapshots.Milliseconds - snapshots.Milliseconds:F2} snapshot_bytes={afterSnapshots.Bytes - snapshots.Bytes} gc_pause_ms={gcMs:F2}"));
        if (intervals.Count > 0)
        {
            var first = string.Join(",", intervals.Take(6));
            intervals.Sort();
            ulong Quantile(double q) => intervals[(int)Math.Ceiling(q * intervals.Count) - 1];
            GD.Print($"FIRST_PLAY_FRAMES phase={phase} draws={intervals.Count} first_gaps_us={first} p50_us={Quantile(.50)} p95_us={Quantile(.95)} p99_us={Quantile(.99)} max_us={intervals[^1]} over50ms={intervals.Count(x => x > 50_000)} over100ms={intervals.Count(x => x > 100_000)} over250ms={intervals.Count(x => x > 250_000)}");
            foreach (var p in peaks)
                if (p.Frame != 0) GD.Print($"FIRST_PLAY_PEAK phase={phase} frame={p.Frame} end_us={p.End} elapsed_h={p.Hour} gap_us={p.Gap} pre_to_post_us={p.Draw} {p.Cost.Describe()}");
        }
        Check(failure == null, $"FIRST_PLAY phase={phase} {failure ?? "advanced one day and paused"}");
        return failure == null ? new PlayResult((long)firstDraw, (long)hour, (long)labelHour, (long)day, (long)peaks[0].Gap) : null;
    }

    internal readonly record struct FirstPlayPhases(double Gap, double Process, double SyncClock, double Drain,
        double LockFree, double Gate, double Read, double Hud, double Shell, double Globe, double Map)
    {
        // Some phases overlap. The gap also includes work by other nodes.
        public string Describe() => FormattableString.Invariant(
            $"engine_gap_ms={Gap:F2} process_ms={Process:F2} sync_ms={SyncClock:F2} drain_ms={Drain:F2} lockfree_ms={LockFree:F2} gate_ms={Gate:F2} read_ms={Read:F2} hud_ms={Hud:F2} shell_ms={Shell:F2} globe_ms={Globe:F2} map_node_ms={Map:F2}");
    }
}

public sealed partial class DealOrForceGame
{
    internal BackgroundSimRunner VerificationFirstPlayRunner => _simRunner;
    internal ExportVerification.FirstPlayPhases VerificationFirstPlayPhases =>
        new(_reportedFrame.EngineGap, _reportedFrame.Process, _reportedFrame.SyncClock, _reportedFrame.Drain, _reportedFrame.LockFree, _reportedFrame.FencedWait,
            _reportedFrame.FencedRead, _reportedFrame.HudRefresh, _reportedFrame.NewShell, _reportedFrame.FencedGlobe, FrameSeams.MapMs);
}
