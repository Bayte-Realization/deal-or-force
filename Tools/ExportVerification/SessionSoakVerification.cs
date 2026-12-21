using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Controls;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // Fresh DOF_VERIFICATION_DOCUMENTS, a rendered window and
    // -- --verify-build --verify-development --verify-session-soak [--soak-cycles 12] [--soak-reloads 2] [--soak-return]
    // All timings are in microseconds. The worker stays paused throughout both phases.
    private async Task VerifySessionSoak(string[] args)
    {
        var documents = OS.GetEnvironment("DOF_VERIFICATION_DOCUMENTS");
        if (!args.Contains("--verify-development") || !HasIsolatedDocuments ||
            !Path.IsPathFullyQualified(documents) || DisplayServer.GetName() == "headless")
        {
            Check(false, "SESSION_SOAK requires --verify-development, isolated absolute DOF_VERIFICATION_DOCUMENTS and a rendered window");
            return;
        }

        int Count(string option, int fallback, int min, int max)
        {
            var index = Array.IndexOf(args, option);
            if (index < 0) return fallback;
            if (index + 1 >= args.Length || !int.TryParse(args[index + 1], out var value) || value < min || value > max)
                throw new ArgumentException($"SESSION_SOAK {option} must be in [{min}, {max}]");
            return value;
        }

        var cycles = Count("--soak-cycles", 12, 1, 200);
        var reloads = Count("--soak-reloads", 2, 0, 20);
        var cadence = args.Contains("--soak-mobile-idle") && Platform.GodotPlatformBridge.EmulatedPhone;
        var enforce = args.Contains("--check-mobile-idle");
        if (enforce && !cadence) throw new InvalidOperationException("Missing mobile profile or idle probe");
        if (cadence)
        {
            await Wait(1);
            SettingsCatalog.Store("max_fps", "60");
            SettingsCatalog.Store("rest_fps", "30");
            SettingsCatalog.Store("background_fps", "0");
            ((MainMenuScene)GetTree().CurrentScene).Call("ApplyMenuSetting", "max_fps");
            await VerifyMobileCadence(GetTree().CurrentScene, "menu", enforce);
        }
        var game = await EnterSoakCampaign(args);
        var seed = game.VerificationWorld.Seed;
        var former = new List<WeakReference>(reloads);
        RequireSoakPause(game, seed);
        GD.Print($"SESSION_SETUP seed={seed} scenario=2024 player=RUS lang={Loc.Language} touch={game.VerificationTouchShell} canvas={GetViewport().GetVisibleRect().Size} cap={Engine.MaxFps} cycles={cycles} reloads={reloads}");
        if (cadence)
        {
            await VerifyMobileCadence(game, "paused", enforce);
            if (args.Contains("--soak-mobile-swipes")) await VerifyPhoneSwipes(game, enforce);
            RequireSoakPause(game, seed);
        }
        SoakMemory("entry", 0, former);
        for (var pass = 1; pass <= 2; pass++)
            await SoakMenuCycle(game, "warmup", pass, seed);
        await SoakCheckpoint("warm", 0, former);
        for (var pass = 1; pass <= cycles; pass++)
        {
            await SoakMenuCycle(game, "fixed", pass, seed);
            SoakMemory("fixed", pass, former);
        }
        await SoakCheckpoint("fixed_end", cycles, former);
        Check(true, $"SESSION_SOAK completed {cycles} measured cycles without advancing RUS 2024");
        if (reloads > 0)
        {
            await SoakReloads(documents, game, seed, former, reloads);
            // The async reload loop has returned and its locals are gone. Only
            // weak handles cross this checkpoint, outside all timed actions.
            await SoakCheckpoint("after_reloads", reloads, former);
            var retained = former.Count(reference => reference.IsAlive);
            Check(former.Count == reloads && retained == 0,
                $"SESSION_SOAK former campaigns still alive after collection: {retained}/{reloads}");
        }
        if (args.Contains("--soak-lifecycle"))
        {
            const string method = "VerificationSessionLifecycle";
            if (!game.HasMethod(method)) throw new InvalidOperationException("SESSION_SOAK lifecycle check was not included");
            var failure = game.Call(method).AsString();
            Check(string.IsNullOrEmpty(failure), $"SESSION_SOAK lifecycle {failure}");
        }
        if (args.Contains("--soak-return"))
        {
            // A reload inside the game node never exercises the scene change.
            var scene = new WeakReference(game);
            var world = new WeakReference(game.VerificationWorld);
            game.SoakReturnToMenu();
            game = null;
            var start = Time.GetTicksUsec();
            while (GetTree().CurrentScene is not MainMenuScene menu || !menu.IsNodeReady())
            {
                if (Time.GetTicksUsec() - start > 120_000_000)
                    throw new TimeoutException("SESSION_SOAK main menu did not become ready");
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            await SoakSettle();
            await SoakCheckpoint("main_menu", 0, new List<WeakReference> { world });
            Check(!scene.IsAlive, "SESSION_SOAK released the campaign scene on return to the menu");
            Check(!world.IsAlive, "SESSION_SOAK released the world on return to the menu");
        }
    }

    // Sample only in the rendered client, with an isolated settings folder.
    // These are engine draw counts and process CPU time, not Android temperatures.
    private async Task VerifyMobileCadence(Node scene, string phase, bool enforce)
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var menu = scene is MainMenuScene;
        var globe = menu ? scene.FindChild("MenuGlobeView", true, false)?.GetParent() as MenuGlobe : null;
        await Wait(menu ? 8.0 : 3.0);
        var frames = Engine.GetFramesDrawn();
        var redraws = globe?.RequestedFrames ?? 0;
        var cpu = process.TotalProcessorTime;
        var at = Time.GetTicksUsec();
        while (Time.GetTicksUsec() - at < 5_000_000)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        var seconds = (Time.GetTicksUsec() - at) / 1_000_000d;
        var used = (process.TotalProcessorTime - cpu).TotalMilliseconds;
        var draws = Engine.GetFramesDrawn() - frames;
        var updates = (globe?.RequestedFrames ?? 0) - redraws;
        var idle = Engine.MaxFps;
        using var touch = new InputEventScreenTouch { Index = 0, Position = new Vector2(12, 12), Pressed = false };
        var touchedAt = Time.GetTicksUsec();
        scene._Input(touch);
        var immediate = Engine.MaxFps;
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        var wake = Time.GetTicksUsec() - touchedAt;
        var active = Engine.MaxFps;
        GD.Print(FormattableString.Invariant($"PHONE_CADENCE phase={phase} elapsed={seconds:F3} draws={draws} fps={draws / seconds:F2} globe={updates} cpu_ms_sec={used / seconds:F2} idle={idle} immediate={immediate} active={active} next_draw_us={wake}"));
        if (!enforce) return;
        Check(idle == 30 && draws > 0 && draws / seconds <= 31.5, "idle mobile cap " + phase);
        Check(immediate == 60 && active == 60, "touch restores active cap on input " + phase);
        if (menu) Check(updates > 0 && updates / seconds <= 21.5, "resting menu globe stays animated");
    }


    private async Task VerifyPhoneSwipes(DealOrForceGame game, bool enforce)
    {
        var globe = game.VerificationGlobe;
        var start = globe.Size * 0.5f;
        var idleScale = globe.RenderScale;
        var minScale = idleScale;
        var previousScale = idleScale;
        var changes = 0;
        var frames = new List<double>();
        var last = Time.GetTicksUsec();
        async Task Draw()
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var now = Time.GetTicksUsec();
            frames.Add((now - last) / 1000d);
            last = now;
            var scale = globe.RenderScale;
            if (Math.Abs(previousScale - scale) > .001f) changes++;
            previousScale = scale;
            minScale = Math.Min(scale, minScale);
        }
        void Contact(Vector2 pos, bool down)
        {
            using var touch = new InputEventScreenTouch { Index = 0, Position = pos, Pressed = down };
            game._Input(touch);
            globe._Input(touch);
            globe._GuiInput(touch);
        }
        for (var pass = 0; pass < 6; pass++)
        {
            var pos = start;
            var dx = new Vector2(pass % 2 == 0 ? 11f : -11f, 0);
            Contact(pos, true);
            await Draw();
            for (var i = 0; i < 18; i++)
            {
                pos += dx;
                using var drag = new InputEventScreenDrag { Index = 0, Position = pos, Relative = dx };
                game._Input(drag);
                globe._Input(drag);
                globe._GuiInput(drag);
                await Draw();
            }
            Contact(pos, false);
            await Draw();
            await Draw();
        }
        var activeCap = Engine.MaxFps;
        frames.Sort();
        var p95 = frames[(int)(frames.Count * .95)];
        var hz = 1000 / frames.Average();
        await Wait(2.5);
        if (Math.Abs(previousScale - globe.RenderScale) > .001f) changes++;
        GD.Print(FormattableString.Invariant($"PHONE_SWIPE frames={frames.Count} active={activeCap} rate={hz:F2} p95_ms={p95:F2} over33={frames.Count(x => x > 33.34)} changes={changes} start={idleScale:F3} min={minScale:F3} final={globe.RenderScale:F3}"));
        Check(minScale < idleScale && activeCap == 60, "phone swipes exercise reduced resolution at the active cap");
        if (enforce)
        {
            Check(changes <= 2, "one gesture burst uses one resize and one restore");
            Check(Math.Abs(globe.RenderScale - idleScale) < .001f, "resting map resolution returns after the last swipe");
        }
    }


    private async Task SoakReloads(string documents, DealOrForceGame game, int seed, List<WeakReference> former, int reloads)
    {
        // Continue opens the newest save. Require an empty private archive and check
        // the game's actual destination as well as the menu's resolved directory.
        var root = DealOrForceGame.ResolveSaveRoot();
        var relative = Path.GetRelativePath(documents, root);
        if (relative == "." || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            Path.IsPathRooted(relative) || Path.GetRelativePath(root, game.SoakSaveRoot) != "." ||
            SaveSystem.List(root).Count != 0)
            throw new InvalidOperationException("SESSION_SOAK needs an empty save directory inside the isolated profile");
        for (var dir = new DirectoryInfo(root); dir != null; dir = dir.Parent)
        {
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("SESSION_SOAK refuses a redirected save directory");
            if (Path.GetRelativePath(documents, dir.FullName) == ".") break;
        }
        var slot = "soak_" + Guid.NewGuid().ToString("N");
        await game.VerificationSaveToSlot(slot);
        await SoakSettle();
        RequireSoakPause(game, seed);
        await SoakCheckpoint("saved", 0, former);
        for (var pass = 1; pass <= reloads; pass++)
        {
            if (SaveSystem.List(root).SingleOrDefault()?.Slot != slot || Path.GetRelativePath(root, game.SoakSaveRoot) != ".")
                throw new InvalidOperationException("SESSION_SOAK private save was not the sole Continue target");
            var previous = new WeakReference(game.VerificationWorld);
            former.Add(previous);
            var start = Time.GetTicksUsec();
            game.VerificationContinueLatestSave();
            var sync = Time.GetTicksUsec() - start;
            while (game.VerificationLoading || ReferenceEquals(previous.Target, game.VerificationWorld) ||
                   game.VerificationGlobe is not { IsMapPresentationReady: true })
            {
                if (Time.GetTicksUsec() - start > 420_000_000)
                    throw new TimeoutException("SESSION_SOAK Continue did not replace the campaign");
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            GD.Print($"SESSION_RELOAD pass={pass} sync_us={sync} ready_draw_us={Time.GetTicksUsec() - start}");
            await SoakSettle();
            RequireSoakPause(game, seed);
            SoakMemory("loaded", pass, former);
            await SoakMenuCycle(game, "reload_first", pass, seed);
            await SoakWaitForFlags("reload", pass);
            await SoakMenuCycle(game, "reload_warm", pass, seed);
            await SoakCheckpoint("reload_end", pass, former);
        }
        Check(true, $"SESSION_SOAK restored the same isolated slot {reloads} times on pause");
    }

    private async Task<DealOrForceGame> EnterSoakCampaign(string[] args)
    {
        await Wait(6);
        var menu = (MainMenuScene)GetTree().CurrentScene;
        var language = Array.IndexOf(args, "--verify-language");
        if (language >= 0 && language + 1 < args.Length) Loc.Language = args[language + 1];
        SettingsCatalog.Store("language", Loc.Language);
        SettingsCatalog.Store("fresh_world_each_game", false);
        SettingsCatalog.Store("ui_shell", "new");
        SettingsCatalog.Store("background_fps", "0");
        menu.Call("ApplyMenuSetting", "language");
        await Wait(.3);
        SoakButton(menu, "NewCampaign").EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.6);
        var list = menu.FindChild("ScenarioList", true, false);
        list.FindChildren("*", "Button", true, false).OfType<Button>().Single(b =>
            b.HasMeta("scenario_id") && b.GetMeta("scenario_id").AsString() == "2024")
            .EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.3);
        SoakButton(menu, "StartSelectedScenario").EmitSignal(BaseButton.SignalName.Pressed);
        var deadline = Time.GetTicksMsec() + 420_000;
        while (Time.GetTicksMsec() < deadline)
        {
            await Wait(.25);
            if (GetTree().CurrentScene is not DealOrForceGame game || game.VerificationLoading ||
                game.VerificationGlobe is not { IsMapPresentationReady: true } ||
                game.FindChild("PickerBeginButton", true, false) is not Button begin || !begin.IsVisibleInTree()) continue;
            game.VerificationPickerSelect(game.VerificationWorld.NationByTag("RUS"));
            await Wait(.75);
            SoakButton(game, "PickerBeginButton").EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(1.5);
            return game;
        }
        throw new TimeoutException("SESSION_SOAK scenario picker timed out");
    }

    private static void RequireSoakPause(DealOrForceGame game, int seed)
    {
        var world = game.VerificationWorld;
        if (world is not { ScenarioId: "2024", IsPaused: true, ElapsedHours: 0, Player: { Tag: "RUS", IsHuman: true } } ||
            world.Seed != seed || game.VerificationLoading || !game.VerificationBackgroundSimulation ||
            !game.VerificationFirstPlayRunner.DesiredPaused ||
            game.VerificationFirstPlayRunner.ReadHudSnapshot(world) is not { IsPaused: true, ElapsedHours: 0, HasSimulationFault: false })
            throw new InvalidOperationException("SESSION_SOAK lost the paused opening world");
    }

    private static Button SoakButton(Node root, string name)
    {
        if (root.FindChild(name, true, false) is Button { Disabled: false } button && button.IsVisibleInTree()) return button;
        throw new InvalidOperationException($"SESSION_SOAK unavailable button {name}");
    }

    private async Task SoakMenuCycle(DealOrForceGame game, string phase, int pass, int seed)
    {
        RequireSoakPause(game, seed);
        async Task Measure(string action, Action invoke)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var bytes = GC.GetAllocatedBytesForCurrentThread();
            var start = Time.GetTicksUsec();
            invoke();
            var sync = Time.GetTicksUsec() - start;
            var allocation = GC.GetAllocatedBytesForCurrentThread() - bytes;
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            var draw = Time.GetTicksUsec() - start;
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            GD.Print($"SESSION_MENU phase={phase} pass={pass} action={action} sync_us={sync} draw_us={draw} next_us={Time.GetTicksUsec() - start} allocated_bytes={allocation}");
        }

        Task Press(string action, Button button) => Measure(action, () => button.EmitSignal(BaseButton.SignalName.Pressed));
        await Press("country", SoakButton(game, "ShellFlagButton"));
        await Press("staff", SoakButton(game, "ShellOverviewOpenStaff"));
        SoakButton(game, "ShellStaffToggleAll");
        var tabs = game.FindChild("WorkPanelTabsAndBody", true, false).GetChild(0);
        var overview = tabs.GetChildren().OfType<Button>().Single(b => b.Text == Loc.Get("Overview") && b.IsVisibleInTree());
        await Press("overview", overview);
        SoakButton(game, "ShellOverviewOpenStaff");
        await Press("country_close", SoakButton(game, "CloseShellWorkPanel"));
        if (game.IsNewShellNationOpen) throw new InvalidOperationException("SESSION_SOAK dossier did not close");
        foreach (var screen in new[] { "Economy", "Research", "State Affairs", "Diplomacy" })
        {
            // Same callback as the navigation buttons, also available on a collapsed mobile rail.
            var key = screen.Replace(' ', '_');
            await Measure(key, () => game.SoakToggle(screen));
            if (!game.SoakVisible(screen)) throw new InvalidOperationException($"SESSION_SOAK did not open {screen}");
            await Measure(key + "_close", () => game.SoakToggle(screen));
            if (game.SoakVisible(screen)) throw new InvalidOperationException($"SESSION_SOAK did not close {screen}");
        }
        await SoakSettle();
        RequireSoakPause(game, seed);
    }

    private async Task SoakSettle()
    {
        for (var frame = 0; frame < 4; frame++)
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    // Let ApplicationExit._Process finish collecting the threaded ResourceLoader
    // requests before a forced GC can tear down their managed texture handles.
    private async Task SoakWaitForFlags(string phase, int pass)
    {
        var pending = DealOrForceGame.PendingFlagWarmups;
        var start = Time.GetTicksUsec();
        while (DealOrForceGame.PendingFlagWarmups > 0)
        {
            if (Time.GetTicksUsec() - start > 120_000_000)
                throw new TimeoutException($"SESSION_SOAK flags did not settle in {phase} pass {pass}");
            await SoakSettle();
        }
        if (pending > 0)
            GD.Print($"SESSION_FLAGS phase={phase} pass={pass} pending={pending} drain_us={Time.GetTicksUsec() - start}");
    }

    // Natural growth is sampled every pass. Only phase boundaries force collections,
    // with intervening frames for Godot's deferred frees. No collection is timed as a menu action.
    private async Task SoakCheckpoint(string phase, int pass, List<WeakReference> former)
    {
        SoakMemory(phase + "_before_gc", pass, former);
        for (var i = 0; i < 2; i++)
        {
            await SoakWaitForFlags(phase, pass);
            GC.Collect();
            await SoakSettle();
        }
        SoakMemory(phase + "_after_gc", pass, former);
        for (var index = 0; index < former.Count; index++)
            GD.Print($"SESSION_OLD_WORLD pass={pass} old_index={index} alive={(former[index].IsAlive ? 1 : 0)}");
    }

    private void SoakMemory(string phase, int pass, List<WeakReference> former)
    {
        static long Monitor(Performance.Monitor metric) => (long)Performance.GetMonitor(metric);
        static int Listeners(Type type, string name) =>
            (type.GetField(name, BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) as Delegate)
                ?.GetInvocationList().Length ?? 0;
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        GD.Print($"SESSION_MEMORY phase={phase} pass={pass} managed_bytes={GC.GetTotalMemory(false)} private_bytes={process.PrivateMemorySize64} working_bytes={process.WorkingSet64} " +
                 $"engine_bytes={OS.GetStaticMemoryUsage()} texture_bytes={Monitor(Performance.Monitor.RenderTextureMemUsed)} video_bytes={Monitor(Performance.Monitor.RenderVideoMemUsed)} " +
                 $"tree_nodes={GetTree().GetNodeCount()} nodes={Monitor(Performance.Monitor.ObjectNodeCount)} objects={Monitor(Performance.Monitor.ObjectCount)} resources={Monitor(Performance.Monitor.ObjectResourceCount)} orphans={Monitor(Performance.Monitor.ObjectOrphanNodeCount)} " +
                 $"gc={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)} flags_pending={DealOrForceGame.PendingFlagWarmups} old_worlds_alive={former.Count(reference => reference.IsAlive)} old_worlds_total={former.Count} " +
                 $"undo_listeners={Listeners(typeof(BatchActionUndo), "Changed")} skin_listeners={Listeners(typeof(InterfaceSkin), "Changed")} language_listeners={Listeners(typeof(Loc), "LanguageChanged")}");
    }
}

public sealed partial class DealOrForceGame
{
    internal string SoakSaveRoot => SaveRoot;
    internal void SoakReturnToMenu() => ReturnToMainMenu();
    internal void SoakToggle(string screen) => ToggleCampaignScreen(screen);
    internal bool SoakVisible(string screen) => CampaignScreen(screen).Open;
}
