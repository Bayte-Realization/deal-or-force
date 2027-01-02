using System;
using System.Diagnostics;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // One timing value for the whole frame. Each phase writes only its own interval.
    private struct FrameCost
    {
        internal long Started;
        internal double EngineGap, Process, Drain, LockFree, FencedWait, FencedRead;
        internal double HudRefresh, NewShell, FencedGlobe, Mods, Autosave, SyncClock;
        internal readonly double ElapsedMs => Stopwatch.GetElapsedTime(Started).TotalMilliseconds;
    }

    private FrameCost _reportedFrame;

    public override void _Process(double delta)
    {
        TracyBridge.InterfaceFrame();
        if (_isLoading || !_startupComplete) { _lastProcessEndTicks = 0; return; }
        PrepareFrameSurface();
        var frame = BeginFrame();
        PumpCampaignUpdates(delta, ref frame);
        RefreshFrameControls(delta);
        SyncGlobeVisibilityFlags();
        TickDirectorCamera();

        if (BackgroundOwnsWorld()) PresentBackgroundFrame(delta, ref frame);
        else if (_campaign is not null) PresentLocalFrame(delta, ref frame);

        SyncGlobeVisibilityFlags(allowAutoFlush: false);
        if (_freeCameraMode) RefreshFreeCameraReadout();
        NetworkProcess(delta);
        if (_campaign is not null) RunFrameHooks(delta, ref frame);
        if (!string.IsNullOrEmpty(_campaign?.Curse)) EnsureScreen("world_curse", BuildWorldCurseLayer);
        UpdateWorldCurse(delta);
        if (!_pauseMenuPrepared && PauseTouch) PrepareIdlePauseSection(frame.Started);
        FinishCampaignFrame(delta, ref frame);
    }

    private void PrepareFrameSurface()
    {
        if (_fontThemeRevision != PresentationFonts.Revision) ApplyDeclaredFont();
        PaceBackgroundFrames(processFrame: true);
        if (_globe is not null)
        {
            _globe.DesktopMapHeld = _desktopMapHeld;
            _globe.SetViewportRenderingPaused(_desktopMapHeld || IsGlobeObscuredByFullCoverModal());
        }
    }

    private FrameCost BeginFrame()
    {
        var started = Stopwatch.GetTimestamp();
        (_gapStartedTicks, _gapEndedTicks) = (_lastProcessEndTicks, started);
        return new FrameCost
        {
            Started = started,
            EngineGap = _lastProcessEndTicks == 0 ? 0 : Stopwatch.GetElapsedTime(_lastProcessEndTicks, started).TotalMilliseconds
        };
    }

    private void PumpCampaignUpdates(double delta, ref FrameCost frame)
    {
        // A long desktop absence says nothing about the next visible frame.
        if (_desktopWarmFrames == 0) MaintainQuality(delta);
        if (_developerConsoleLayer is { Visible: true } && DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true)
            _developerConsole?.UpdateTouchKeyboardLayout();
        BindStepCompletion();
        var clkSw = Stopwatch.GetTimestamp();
        EnsureBackgroundSimSynced();
        frame.SyncClock = Stopwatch.GetElapsedTime(clkSw).TotalMilliseconds;
        var drainSw = Stopwatch.GetTimestamp();
        var drainAllocated = GC.GetAllocatedBytesForCurrentThread();
        DrainBackgroundSimUpdates();
        _windowAllocatedDrain += GC.GetAllocatedBytesForCurrentThread() - drainAllocated;
        frame.Drain = Stopwatch.GetElapsedTime(drainSw).TotalMilliseconds;
    }

    private void RefreshFrameControls(double delta)
    {
        RefreshMediaPreview();
        RefreshSoundtrackPlayer(delta);
        // Before any of the early returns below it: a panel is read while the game is
        // paused, and a caption squeezed to nothing on a paused screen is still squeezed.
        if (DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary != true)
            LayoutAudit.Watch(this, delta, busy:
                _globe is { IsActivelyPanning: true } or { ShowcasePan: true } ||
                (_campaign is { IsPaused: false } && _speed >= 7));
        MaintainControlsErgonomics();
        SyncCountryFactsHeight();
        TickNuclearAlert(delta);
    }

    private bool BackgroundOwnsWorld() =>
        _campaign is not null && _simRunner.IsActive && ReferenceEquals(_simRunner.Campaign, _campaign);

    private void PresentLocalFrame(double delta, ref FrameCost frame)
    {
        var start = Stopwatch.GetTimestamp();
        RefreshFrameHud(delta);
        frame.HudRefresh = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        start = Stopwatch.GetTimestamp();
        TickNewShell(delta);
        ReadDirectorEvents();
        frame.NewShell = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    private void RefreshFrameHud(double delta)
    {
        RefreshTroopEntryAlert();
        using (FrameSeams.Hud("hud_army")) MaintainArmyBar(delta);
        using (FrameSeams.Hud("hud_flush")) FlushInterfaceIfDue(delta);
        if (_bgHudRefreshDue && _campaign.SimulationFault.Length == 0)
        {
            _bgHudRefreshDue = false;
            using (FrameSeams.Hud("hud_due")) Refresh();
        }
    }

    private void PresentBackgroundFrame(double delta, ref FrameCost frame)
    {
        var world = _campaign;
        var isNewShell = IsNewShellActive;
        var snapshot = _simRunner.ReadHudSnapshot(world);
        var visual = PresentMapSnapshot(ref frame);
        var plan = PlanWorldRead(delta, snapshot, isNewShell, frame);
        if (RequestWorldRead(world, plan, ref frame))
            PresentLiveWorld(world, delta, plan, ref frame);
        else
            PresentSnapshotOnly(delta, snapshot, plan, isNewShell, ref frame);

        if (isNewShell) _shell?.DatePlate.RefreshClock();
        var presentedVer = visual > 0 ? visual : (snapshot?.Version ?? 0);
        if (!_desktopMapHeld && presentedVer > 0)
            _simRunner.NotifyVisualFramePresented(presentedVer);
    }

    private long PresentMapSnapshot(ref FrameCost frame)
    {
        var lfSw = Stopwatch.GetTimestamp();
        var lfAllocated = GC.GetAllocatedBytesForCurrentThread();
        var presentedVisualVer = _desktopMapHeld ? 0 : _globe?.SyncLockFreeWorldVisuals(_simRunner) ?? 0;
        _windowAllocatedLockFree += GC.GetAllocatedBytesForCurrentThread() - lfAllocated;
        frame.LockFree = Stopwatch.GetElapsedTime(lfSw).TotalMilliseconds;
        return presentedVisualVer;
    }

    private readonly record struct WorldReadPlan(bool Fast, bool NeedsLive, bool Android,
        bool Legacy, bool Deferred, bool Urgent, double MapBudgetMs);

    private WorldReadPlan PlanWorldRead(double delta, CampaignHudSnapshot hudSnap, bool isNewShell, in FrameCost frame)
    {
        var fastSim = !(hudSnap?.IsPaused ?? _campaign!.IsPaused) && _speed >= 7;
        var smoothMode = ActiveSmoothTimeMode();
        var framePolicy = SmoothTimePacer.MainThreadPolicy(smoothMode, _speed, _isMobileRuntime);
        var globeNeedsSync = !_desktopMapHeld && _globe is not null && _globe.NeedsFencedSync(fastSim);
        var globeUrgent = !_desktopMapHeld && _globe is not null && _globe.NeedsUrgentFencedSync(fastSim);
        var flushDue = _interfaceSinceRefresh + delta >= RunningInterfaceInterval || (hudSnap?.IsPaused ?? _campaign!.IsPaused);
        var legacyVisible = AnyLegacyModalOrScreenVisible();
        var priority = legacyVisible || EntryNeedsRead(hudSnap);
        var needLive = !isNewShell || _bgHudRefreshDue || flushDue || globeNeedsSync || priority ||
                       (_shell is not null && _shell.NeedsLiveCampaignRead(hudSnap));
        var mustReadNow = globeUrgent || priority || (hudSnap?.PendingEventCount ?? 0) > 0 || (hudSnap?.IsPaused ?? false);
        var canDefer = fastSim && !mustReadNow && framePolicy.FrameShieldBudgetMs > 0.0 &&
                       _deferredFencedReadFrames < framePolicy.MaxDeferredFencedFrames;
        var shieldDefer = canDefer && frame.ElapsedMs >= framePolicy.FrameShieldBudgetMs;
        // On Android both the initial read and a map update after a slow HUD
        // share one limit. A successful HUD read alone must not reset it.
        var android = Platform.PlatformProfile.Current?.IsAndroid == true;
        var shieldMap = android ? canDefer : fastSim && !globeUrgent;
        var urgentLive = mustReadNow || (Time.GetTicksMsec() - _lastBgLiveReadMsec >= framePolicy.LiveReadIntervalMs);
        return new(fastSim, needLive, android, legacyVisible, shieldDefer, urgentLive,
            shieldMap ? framePolicy.FrameShieldBudgetMs : 0.0);
    }

    private bool RequestWorldRead(Campaign world, in WorldReadPlan plan, ref FrameCost frame)
    {
        if (!plan.NeedsLive || plan.Deferred) return false;
        var start = Stopwatch.GetTimestamp();
        var urgentLive = plan.Urgent;
        var acquired = world.TryEnterRead(
            urgentLive && plan.Fast ? SmoothTimePacer.FrameReadWaitMs(_speed, _isMobileRuntime) : 0, requestWindowOnMiss: urgentLive);
        frame.FencedWait = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        return acquired;
    }

    private void PresentLiveWorld(Campaign world, double delta, in WorldReadPlan plan, ref FrameCost frame)
    {
        _lastBgLiveReadMsec = Time.GetTicksMsec();
        var start = Stopwatch.GetTimestamp();
        try
        {
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            RefreshFrameHud(delta);
            frame.HudRefresh = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            _windowAllocatedHud += GC.GetAllocatedBytesForCurrentThread() - allocated;
            PresentFrameShell(delta, true, ref frame);

            bool overBudget = plan.MapBudgetMs > 0 && frame.ElapsedMs >= plan.MapBudgetMs;
            if (overBudget && plan.Android) DeferFrameRead(plan);
            else _deferredFencedReadFrames = 0;
            if (!_desktopMapHeld && !overBudget && ReferenceEquals(_campaign, world))
                SyncFrameMap(delta, ref frame);
        }
        finally
        {
            world.ExitRead();
            frame.FencedRead = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
    }

    private void DeferFrameRead(in WorldReadPlan plan)
    {
        _deferredFencedReadFrames++;
        if (plan.Android) _globe?.DeferRoutineMapRead(_campaign);
    }

    private void SyncFrameMap(double delta, ref FrameCost frame)
    {
        var glSw = Stopwatch.GetTimestamp();
        var globeAllocated = GC.GetAllocatedBytesForCurrentThread();
        _globe?.SyncWorldVisualsUnderReadLock(_campaign, delta);
        _windowAllocatedGlobe += GC.GetAllocatedBytesForCurrentThread() - globeAllocated;
        frame.FencedGlobe = Stopwatch.GetElapsedTime(glSw).TotalMilliseconds;
    }

    private void PresentSnapshotOnly(double delta, CampaignHudSnapshot snapshot, in WorldReadPlan plan,
        bool isNewShell, ref FrameCost frame)
    {
        // Only a missed urgent read may ask the map to request another window.
        if (plan.Fast && plan.NeedsLive && !plan.Deferred && plan.Urgent && !plan.Legacy &&
            snapshot is { IsPaused: false, PendingEventCount: 0 } && !EvaluateAnyShellModalOpen() && !IsSidePanelOpen())
            _globe?.NoteMapReadMiss(_campaign);

        if (plan.Deferred) DeferFrameRead(plan);
        if (!isNewShell) return;
        _interfaceSinceRefresh = Math.Min(RunningInterfaceInterval, _interfaceSinceRefresh + delta);
        PresentFrameShell(delta, false, ref frame);
    }

    private void PresentFrameShell(double delta, bool live, ref FrameCost frame)
    {
        var start = Stopwatch.GetTimestamp();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        TickNewShell(delta, allowLiveReads: live);
        if (live) ReadDirectorEvents();
        _windowAllocatedShell += GC.GetAllocatedBytesForCurrentThread() - allocated;
        frame.NewShell = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    private void RunFrameHooks(double delta, ref FrameCost frame)
    {
        _modLoader.CaptureCrossoverSurface ??= () => _globe?.CaptureCrossoverSurface();
        _modLoader.CaptureCrossoverHydrology ??= () => _globe?.CaptureCrossoverHydrology();
        _modLoader.PresentCrossoverVoxels ??= blocks => _globe?.PresentCrossoverVoxels(blocks);
        _modLoader.PresentCrossoverWorks ??= works => _globe?.PresentCrossoverWorks(works);
        if (!_modLoader.HasRuntimeCode) return;

        var start = Stopwatch.GetTimestamp();
        var world = _campaign;
        if (!BackgroundOwnsWorld() || world.AccessGate.IsHeldByCurrentThread) _modLoader.OnFrame(world, delta);
        else if (world.TryEnterRead(0, requestWindowOnMiss: false))
        {
            try { _modLoader.OnFrame(world, delta); }
            finally { world.ExitRead(); }
        }
        frame.Mods = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    private void FinishCampaignFrame(double delta, ref FrameCost frame)
    {
        bool client = IsNetworkClient;
        if (client || _campaign is null) _pendingAutosave = false;
        else if (_pendingAutosave && !_campaign.MidStep)
        {
            _pendingAutosave = false;
            var start = Stopwatch.GetTimestamp();
            MaybeAutosave();
            frame.Autosave = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        if (_campaign is not null)
        {
            frame.Process = frame.ElapsedMs;
            _reportedFrame = frame;
            ReportFrameCost(delta);
        }
        _lastProcessEndTicks = Stopwatch.GetTimestamp();
        if (!client && _campaign is not null && !BackgroundOwnsWorld())
            RunSynchronousFrame(delta, frame.Started);
    }

    private void RunSynchronousFrame(double delta, long processWorkStarted)
    {
        var syncSmoothMode = ActiveSmoothTimeMode();
        if (_isMobileRuntime && _speed < 8 && syncSmoothMode == SmoothTimeMode.Off) syncSmoothMode = SmoothTimeMode.Adaptive;
        var wantedSliceMs = SmoothTimePacer.SyncStageSliceMs(syncSmoothMode, _speed, _isMobileRuntime);
        if (Campaign.StageSliceMilliseconds != wantedSliceMs)
            Campaign.StageSliceMilliseconds = wantedSliceMs;
        var spentElsewhereMs = Stopwatch.GetElapsedTime(processWorkStarted).TotalMilliseconds;
        try
        {
            _frameBeforeCall ??= BeginSynchronousStep;
            _frameAfterCall ??= FinishSynchronousStep;
            _frameClock.RunFrame(_campaign, delta, _speed, syncSmoothMode, _frameBeforeCall, _frameAfterCall,
                spentElsewhereMs, _isMobileRuntime);
        }
        catch (System.Exception exception) when (exception is not System.OutOfMemoryException && exception is not System.AccessViolationException)
        {
            _simulating = false;
            _applyingNetworkCommand = false;
            _frameClock.Reset();
            _campaign.BlockSimulation(exception.Message, exception);
            DiagnosticLogs.Write("errors", "SIMULATION_STOPPED " + exception);
            var path = SaveSystem.WriteDiagnosticSnapshot(SaveRoot, _campaign, exception.Message, exception);
            ShowCampaignFault(Simulation.Loc.Format(
                "Simulation stopped at {0}. The last good save is unchanged. Load it before continuing.", _campaign.Date.Display()),
                path, exception.Message);
        }
    }

    private void BeginSynchronousStep()
    {
        if (_networkConnected && _networkIsHost && _networkGameStarted) _applyingNetworkCommand = true;
        _simulating = true;
    }

    private bool FinishSynchronousStep(bool finished)
    {
        _simulating = false;
        _applyingNetworkCommand = false;
        if (!finished) return true;
        if (_campaign.SimulationFault.Length > 0) return false;
        _pendingAutosave = true;
        return !EntryArrivedDuringStep();
    }
}
