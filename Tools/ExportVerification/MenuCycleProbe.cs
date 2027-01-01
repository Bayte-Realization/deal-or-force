// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;
using Thread = System.Threading.Thread;

namespace DealOrForce;

// The asynchronous driver owns only the tree, value data and weak handles.
// Keep scene/button locals in synchronous calls, including the confirmation click.
internal sealed class MenuCycleProbe
{
    private const int Passes = 5;
    private const string Scenario = "2024";
    private const string Country = "RUS";
    private readonly SceneTree _tree;
    private readonly bool _short;
    private readonly List<Retired> _closed = new();
    private int _pass;
    private (int Seed, int States, int Nations, int Provinces) _opening;
    private static string _documents;

    private MenuCycleProbe(SceneTree tree, bool quick)
    {
        _tree = tree;
        _short = quick;
    }

#if DOF_ANDROID_SHELL
    // Compiled only when the isolated QA stage explicitly copies this source.
    private static bool _attached, _quick;
    internal static string AndroidDocuments => _documents;

    internal static bool SelectAndroid(string mode)
    {
        var path = OS.GetUserDataDir();
        if (mode is not ("cycles" or "cycles60") || OS.GetName() != "Android" ||
            !Path.IsPathFullyQualified(path) || !path.Split('/').Contains("com.bayterealization.dofcompassq"))
            return false;
        _quick = mode == "cycles";
        _documents = Fresh(path);
        return true;
    }

    internal static async void AttachAndroid(SceneTree tree)
    {
        if (_documents is null || _attached) return;
        _attached = true;
        try
        {
            await new MenuCycleProbe(tree, _quick).Run(false);
            ApplicationExit.Request(tree.Root);
        }
        catch (Exception ex)
        {
            GD.Print($"M02_FAIL {ex.GetType().Name} {ex.Message}");
            if (!ApplicationExit.Requested) ApplicationExit.Request(tree.Root, 1);
        }
    }
#else
    // The title menu prepares settings before the desktop router runs. Even an
    // invalid invocation must not migrate or read the player's ordinary profile.
    internal static string DesktopDocuments(string parent) => _documents ??= Fresh(
        !string.IsNullOrWhiteSpace(parent) && Path.IsPathFullyQualified(parent) ? parent : Path.GetTempPath());

    internal static Task Desktop(SceneTree tree, string[] args)
    {
        var parent = OS.GetEnvironment("DOF_VERIFICATION_DOCUMENTS");
        if (!args.Contains("--verify-development") || string.IsNullOrWhiteSpace(parent) ||
            !Path.IsPathFullyQualified(parent) || args.Any(a => a.StartsWith("--verify-", StringComparison.Ordinal) &&
                a is not ("--verify-build" or "--verify-development" or "--verify-menu-cycles-only" or "--verify-build-output")))
            throw new InvalidOperationException("M02 requires an isolated absolute DOF_VERIFICATION_DOCUMENTS and the dedicated development route");
        return new MenuCycleProbe(tree, args.Contains("--cycles-short")).Run(args.Contains("--cycles-diagnostic-gc"));
    }
#endif

    private static string Fresh(string parent) =>
        Path.GetFullPath(Path.Combine(parent, "M02-" + Guid.NewGuid().ToString("N")));

    private async Task Run(bool diagnostic)
    {
        if (DisplayServer.GetName() == "headless" || string.IsNullOrEmpty(_documents) ||
            GamePaths.Folders is null || !string.Equals(GamePaths.Root, GameFolders.For(_documents)?.Root, StringComparison.Ordinal))
            throw new InvalidOperationException("M02 requires a rendered, isolated QA profile");
        GD.Print($"M02_BEGIN passes={Passes} short={Bit(_short)} diagnostic={Bit(diagnostic)} scenario={Scenario} map=world_compact_2024 player={Country}");
        for (_pass = 1; _pass <= Passes; _pass++)
        {
            await Until("menu", MenuReady);
            Configure();
            if (_pass == 1) Sample("baseline");
            Press("NewCampaign");
            await Until("scenario", ChooseScenario);
            await Until("start_selection", () => FindButton("StartSelectedScenario") is not null);
            await Delay(150);
            var launch = Now;
            Press("StartSelectedScenario");
            await Until("picker", PickerReady, 420_000);
            GD.Print($"M02_PICKER pass={_pass} ready_ms={Now - launch}");
            Game().CyclePick(Country);
            await Delay(250);
            await Until("begin", () => FindButton("PickerBeginButton") is not null);
            Press("PickerBeginButton");
            await Until("paused_hud", () => Game().CycleHudReady);
            await Delay(1_200);
            CheckOpening();
            Sample("map");
            await Delay(1_200);
            Game().CycleOpenPause();
            await Until("pause_menu", () => Game().CyclePauseVisible);
            await Delay(300);
            CheckOpening();
            Game().CycleLeave();
            await Until("leave_confirmation", () => Dialog() is not null);
            await Delay(150);
            RetireAndConfirm();
            await Until("return", MenuReady, 120_000);
            var returned = Now;
            Sample("return", returned);
            if (_short)
                await TimedSample(returned, 3_000, "menu03");
            else
            {
                await TimedSample(returned, 10_000, "menu10");
                await TimedSample(returned, 60_000, "menu60");
            }
            await Delay(1_200);
            CheckClosed();
        }
        _pass = Passes;
        GD.Print($"M02_SERIES_END passes={Passes}");
#if !DOF_ANDROID_SHELL
        if (diagnostic) await Diagnostic();
#endif
        GD.Print($"M02_DONE passes={Passes} short={Bit(_short)} diagnostic={Bit(diagnostic)}");
    }

    private void Configure()
    {
        if (Directory.Exists(GamePaths.Saves) && SaveSystem.List(GamePaths.Saves).Any())
            throw new InvalidOperationException("M02 unexpected archive content");
        if (_pass != 1) return;
        SettingsCatalog.Store("fresh_world_each_game", false);
        SettingsCatalog.Store("map_pack", MapCatalog.CompactId);
        if (!MapCatalog.SetActiveMap(MapCatalog.CompactId))
            throw new InvalidOperationException("M02 compact map missing");
    }

    private DealOrForceGame Game() => _tree.CurrentScene as DealOrForceGame ??
        throw new InvalidOperationException($"M02 pass={_pass} unexpected scene");
    private Button FindButton(string name) =>
        _tree.CurrentScene?.FindChild(name, true, false) is Button { Disabled: false } b && b.IsVisibleInTree() ? b : null;
    private void Press(string name) =>
        (FindButton(name) ?? throw new InvalidOperationException("M02 unavailable " + name)).EmitSignal(BaseButton.SignalName.Pressed);

    private bool MenuReady() => _tree.CurrentScene is MainMenuScene menu && menu.IsNodeReady() &&
        menu.GetNodeOrNull<StartupIntro>("StartupIntro") is not { Finished: false } &&
        MainMenuScene.Wanted == MenuIntent.None && FindButton("NewCampaign") is not null;

    private bool ChooseScenario()
    {
        var list = _tree.CurrentScene?.FindChild("ScenarioList", true, false);
        var target = list?.FindChildren("*", "Button", true, false).OfType<Button>().SingleOrDefault(b =>
            b.HasMeta("scenario_id") && b.GetMeta("scenario_id").AsString() == Scenario);
        if (target is null || target.Disabled || !target.IsVisibleInTree()) return false;
        target.EmitSignal(BaseButton.SignalName.Pressed);
        return true;
    }

    private bool PickerReady()
    {
        if (_tree.CurrentScene is MainMenuScene && MainMenuScene.Wanted == MenuIntent.None)
            throw new InvalidOperationException("M02 returned during loading");
        return _tree.CurrentScene is DealOrForceGame game && game.CyclePickerReady;
    }

    private void CheckOpening()
    {
        var observed = Game().CycleOpening(Scenario, Country);
        if (_opening == default) _opening = observed;
        if (_opening != observed) throw new InvalidOperationException("M02 changed world data");
    }

    private ConfirmationDialog Dialog() =>
        Game().GetNodeOrNull<ConfirmationDialog>("LeaveConfirmation") is { Visible: true } dialog &&
        dialog.HasMeta("leave_confirmation") ? dialog : null;

    private void RetireAndConfirm()
    {
        _closed.Add(Game().CycleHandles());
        Dialog().EmitSignal(ConfirmationDialog.SignalName.Confirmed);
    }

    private static ulong Now => Time.GetTicksMsec();
    private static int Bit(bool value) => value ? 1 : 0;

    private async Task Until(string stage, Func<bool> ready, ulong timeout = 30_000)
    {
        var start = Now;
        while (!ready())
        {
            if (ApplicationExit.Requested || Now - start >= timeout)
                throw new TimeoutException($"M02 pass={_pass} interrupted or timed out at {stage}");
            await Delay(100);
        }
    }

    private async Task Delay(ulong ms)
    {
        await _tree.ToSignal(_tree.CreateTimer(ms * .001, true, false, true), SceneTreeTimer.SignalName.Timeout);
        if (ApplicationExit.Requested) throw new OperationCanceledException("M02 stopping");
    }

    private async Task TimedSample(ulong returned, ulong offset, string stage)
    {
        for (var elapsed = Now - returned; elapsed < offset; elapsed = Now - returned)
            await Delay(offset - elapsed);
        if (!MenuReady()) throw new InvalidOperationException("M02 expected idle menu");
        Sample(stage, returned);
    }

    internal sealed class Retired
    {
        private static readonly FieldInfo Worker = typeof(BackgroundSimRunner)
            .GetField("_thread", BindingFlags.Instance | BindingFlags.NonPublic);
        private readonly WeakReference _runner, _thread;
        private readonly List<(string Name, WeakReference Work)> _tasks = new();
        private readonly int _generation = GC.CollectionCount(GC.MaxGeneration);
        internal readonly WeakReference Scene, World, Map, Globe;

        internal Retired(DealOrForceGame game, Campaign world, GlobePresentation globe, BackgroundSimRunner runner)
        {
            Scene = new(game);
            World = new(world);
            Map = new(world.ProvinceMap);
            Globe = new(globe);
            _runner = new(runner);
            // Stop drops the runner's thread field even after a timed-out Join.
            if (Worker?.GetValue(runner) is not Thread { IsAlive: true } thread)
                throw new InvalidOperationException("M02 missing simulation thread");
            _thread = new(thread);
        }

        internal void Track(string name, Task task)
        {
            if (task is { IsCompletedSuccessfully: false }) _tasks.Add((name, new(task)));
        }

        internal bool WorkerAlive => _thread.Target is Thread { IsAlive: true };
        internal bool StillBound => _runner.Target is BackgroundSimRunner r && (r.IsActive || r.Campaign != null);
        internal bool NativeScene => (Scene.Target is Node n && GodotObject.IsInstanceValid(n)) ||
            (Globe.Target is Node g && GodotObject.IsInstanceValid(g));
        internal int FullCollections => GC.CollectionCount(GC.MaxGeneration) - _generation;
        internal bool Retained => Scene.IsAlive || World.IsAlive || Map.IsAlive || Globe.IsAlive;
        internal IEnumerable<string> Pending => _tasks.Where(t => t.Work.Target is Task { IsCompleted: false }).Select(t => t.Name);
    }

    private void Sample(string phase, ulong returned = 0)
    {
        static long Read(Performance.Monitor m) => (long)Performance.GetMonitor(m);
        static string Bits(IEnumerable<Retired> old, Func<Retired, bool> alive) =>
            string.Concat(old.Select(w => alive(w) ? "1" : "0")).PadRight(Passes, '-');
        var tick = Now;
        var heap = GC.GetTotalMemory(false);
        long heapBytes = -1, committed = -1, rss = -1, privateBytes = -1;
        try
        {
            var gc = GC.GetGCMemoryInfo();
            heapBytes = gc.HeapSizeBytes;
            committed = gc.TotalCommittedBytes;
        }
        catch (NotSupportedException) { /* Some mobile runtimes expose only GetTotalMemory. */ }
        try
        {
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            rss = self.WorkingSet64;
            privateBytes = self.PrivateMemorySize64;
        }
        catch (Exception) { /* Process accounting is optional on mobile. */ }
        var tasks = string.Join(",", _closed.SelectMany((w, index) => w.Pending.Select(name => $"{index + 1}.{name}")));
        GD.Print($"M02_SAMPLE pass={_pass} cold={Bit(_pass == 1)} phase={phase} ticks_ms={tick} menu_ms={(returned == 0 ? 0 : tick - returned)} " +
            $"seed={_opening.Seed} states={_opening.States} nations={_opening.Nations} provinces={_opening.Provinces} managed_bytes={heap} heap_bytes={heapBytes} committed_bytes={committed} rss_bytes={rss} private_bytes={privateBytes} " +
            $"engine_bytes={OS.GetStaticMemoryUsage()} texture_bytes={Read(Performance.Monitor.RenderTextureMemUsed)} video_bytes={Read(Performance.Monitor.RenderVideoMemUsed)} " +
            $"tree_nodes={_tree.GetNodeCount()} nodes={Read(Performance.Monitor.ObjectNodeCount)} orphans={Read(Performance.Monitor.ObjectOrphanNodeCount)} resources={Read(Performance.Monitor.ObjectResourceCount)} " +
            $"gc0={GC.CollectionCount(0)} gc1={GC.CollectionCount(1)} gc2={GC.CollectionCount(GC.MaxGeneration)} " +
            $"scenes={Bits(_closed, x => x.Scene.IsAlive)} native={Bits(_closed, x => x.NativeScene)} worlds={Bits(_closed, x => x.World.IsAlive)} " +
            $"maps={Bits(_closed, x => x.Map.IsAlive)} globes={Bits(_closed, x => x.Globe.IsAlive)} workers={Bits(_closed, x => x.WorkerAlive)} " +
            $"bound={Bits(_closed, x => x.StillBound)} full_since={(_closed.Count == 0 ? "-" : string.Join(",", _closed.Select(x => x.FullCollections)))} pending={(tasks.Length == 0 ? "-" : tasks)} " +
            $"flags={DealOrForceGame.PendingFlagWarmups} textures={TextureWarmup.PendingWarmups}");
    }

    private void CheckClosed()
    {
        if (!MenuReady() || _closed.Any(w => w.NativeScene || w.WorkerAlive || w.StillBound || w.Pending.Any()))
            throw new InvalidOperationException($"M02 pass={_pass} stale scene, simulation thread or unfinished job");
        if (_closed.Any(w => w.Retained))
            GD.Print($"M02_WEAK pass={_pass} uncollected={_closed.Count(w => w.Retained)} " +
                $"after_two_collections={_closed.Count(w => w.Retained && w.FullCollections >= 2)}");
    }

#if !DOF_ANDROID_SHELL
    private async Task Diagnostic()
    {
        // This is a separate, explicitly requested post-series experiment.
        // Never run it in a campaign or while optional art is being retired.
        for (int i = 0; i < 2; i++)
        {
            await Until("retired_loads", () => DealOrForceGame.PendingFlagWarmups == 0 && TextureWarmup.PendingWarmups == 0);
            CheckClosed();
            GC.Collect();
            await Delay(500);
        }
        Sample("diagnostic_only");
        if (_closed.Any(w => w.Retained))
            throw new InvalidOperationException("M02 former scene, world or topology survived diagnostic collections");
    }
#endif
}

public sealed partial class DealOrForceGame
{
    internal bool CyclePickerReady
    {
        get
        {
            if (_loadingGate?.CancelRequested == true ||
                _loadingScreen?.FindChild("LoadingDismiss", true, false) is Button { Visible: true })
                throw new InvalidOperationException("M02 cancelled or failed while loading " + _loadingStage);
            return _startupComplete && !_isLoading && _loadingGate is null && _loadingScreen is null &&
                _globe is { IsMapPresentationReady: true } && _pickerBegin is { Disabled: false } && _pickerBegin.IsVisibleInTree();
        }
    }

    internal void CyclePick(string tag) => SetPickerNation(_campaign.NationByTag(tag) ??
        throw new InvalidOperationException("M02 missing player country"), true);

    internal bool CycleHudReady => _startupComplete && !_isLoading && _loadingGate is null && _campaignInProgress &&
        _globe is { IsMapPresentationReady: true } && _hudLayer.Visible && !_pickerLayer.Visible &&
        ReferenceEquals(_simRunner.Campaign, _campaign) && _simRunner.IsActive && _simRunner.DesiredPaused &&
        _simRunner.ReadHudSnapshot(_campaign) is { IsPaused: true, ElapsedHours: 0, HasSimulationFault: false };

    internal (int Seed, int States, int Nations, int Provinces) CycleOpening(string scenario, string country)
    {
        if (!CycleHudReady || _campaign.ScenarioId != scenario || _campaign.MapId != "world_compact_2024" ||
            _campaign.Player is not { IsHuman: true } player || player.Tag != country || _campaign.ProvinceMap is not { ProvinceCount: 10368 } ||
            _campaign.ElapsedHours != 0 || !_campaign.IsPaused || SaveRoot != GamePaths.Saves)
            throw new InvalidOperationException("M02 expected the same isolated, paused opening");
        return (_campaign.Seed, _campaign.States.Count, _campaign.Nations.Count, _campaign.ProvinceMap.ProvinceCount);
    }

    internal void CycleOpenPause() => ShowPauseMenu();
    internal bool CyclePauseVisible => _pauseMenuLayer is { Visible: true } &&
        _leaveButton is { Disabled: false } && _leaveButton.IsVisibleInTree();
    internal void CycleLeave() => _leaveButton.EmitSignal(BaseButton.SignalName.Pressed);

    internal MenuCycleProbe.Retired CycleHandles()
    {
        var old = new MenuCycleProbe.Retired(this, _campaign, _globe, _simRunner);
        old.Track("save_contracts", _saveWarmupTask);
        old.Track("save", _pendingSave);
        _globe.CycleTrackTasks(old);
        return old;
    }
}

public sealed partial class GlobePresentation
{
    internal void CycleTrackTasks(MenuCycleProbe.Retired old)
    {
        old.Track("map", _mapTask);
        old.Track("plate", _plateWork);
        old.Track("labels", _labelTask);
        old.Track("terrain", _terrainImages);
        old.Track("lights", _worldLights);
        old.Track("trade", _sailGeometry);
    }
}
