using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private bool _isLoading;
    private bool _startupComplete;
    private bool _loadingCanReturn;
    private CampaignLoadGate _loadingGate;
    private LoadingScreen _loadingScreen;
    private CanvasLayer _loadingCanvas;
    private string _loadingHeading;
    private string _loadingStage;
    private readonly Stopwatch _loadingClock = new();
    private double _loadingStageStart;
    private Control _loadingPreviousFocus;

    private async Task<bool> RunLoadingOperation(string heading, Func<Task> operation, bool canReturn = false, Action onFailureDismissed = null)
    {
        if (_isLoading) return false;
        var firstWorld = !_startupComplete && MainMenuScene.Wanted is MenuIntent.NewCampaign or MenuIntent.None;
        _isLoading = true;
        var gate = _loadingGate = new CampaignLoadGate();
        _loadingCanReturn = canReturn;
        _loadingHeading = heading;
        _loadingStage = "";
        _loadingStageStart = 0;
        _loadingClock.Restart();
        _loadingPreviousFocus = GetViewport().GuiGetFocusOwner();
        _loadingCanvas = new CanvasLayer { Name = "LoadingCanvas", Layer = 100 };
        AddChild(_loadingCanvas);
        _loadingScreen = new LoadingScreen { Name = "LoadingScreen" };
        _loadingCanvas.AddChild(_loadingScreen);
        _loadingScreen.GrabFocus();
        if (canReturn) _loadingScreen.OfferCancellation(() =>
        {
            if (!ReferenceEquals(gate, _loadingGate) || !gate.Cancel()) return;
            _loadingScreen.StopCancellation(true);
        });
        if (_globe is not null)
        {
            _globe.LoadingInputBlocked = true;
            _globe.SetViewportRenderingPaused(true);
        }
        try
        {
            await LoadingPhase("loading.start");
            await operation();
            EnsureLoadingAlive();
            if (MainMenuScene.Wanted != MenuIntent.Scenarios && DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary != true)
            {
                await LoadingPhase("loading.workspaces", fast: true);
                PrebuildScreens();
            }
            // Present the status before the first full draw. A cold driver cache
            // can hold that frame for seconds even with all campaign data ready.
            await LoadingPhase("loading.first_frame", "loading.first_frame_hint");
            _globe?.SetViewportRenderingPaused(false);
            // Share the final covered frame with the doctrine canvas. Its
            // layout and fonts need a real draw, without opening a workspace.
            using (var preview = firstWorld ? PrepareDoctrineFrame().GetEnumerator() : null)
            {
                var start = Stopwatch.GetTimestamp();
                var prepared = preview?.MoveNext() == true;
                var prepareMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                await PresentLoadingFrame();
                if (prepared)
                    DiagnosticLogs.Write("performance", FormattableString.Invariant(
                        $"DOCTRINE_FRAME bind_ms={prepareMs:F2} covered_ms={Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2}"));
            }
            gate.Presented(_campaign);
            LogLoadingStage();
            DiagnosticLogs.Write("performance", FormattableString.Invariant(
                $"LOADING_COMPLETE operation={heading} elapsed_ms={_loadingClock.Elapsed.TotalMilliseconds:F1}"));
            CloseLoadingScreen();
            FirstFrameTrace.ArmCover();
            return true;
        }
        catch (OperationCanceledException) when (!IsInstanceValid(this) || !IsInsideTree()) { return false; }
        catch (OperationCanceledException) when (gate.CancelRequested)
        {
            var toMenu = !_startupComplete || NoCampaignSurface;
            if (_saveLoadLayer is { Visible: true } && IsInstanceValid(_saveStatus))
                _saveStatus.Text = Loc.Get("loading.cancelled");
            DiagnosticLogs.Write("system", $"LOADING_CANCELLED operation={heading} stage={_loadingStage}");
            CloseLoadingScreen();
            if (toMenu) ShowMainMenu();
            return false;
        }
        catch (Exception exception)
        {
            if (!IsInstanceValid(this) || !IsInsideTree()) return false;
            DiagnosticLogs.Write("errors", $"LOADING_FAILED operation={heading} stage={_loadingStage} elapsed_ms={_loadingClock.Elapsed.TotalMilliseconds:F1} error={exception}");
            if (_loadingCanReturn) GD.Print($"[dof] load rejected ({_loadingStage}): {exception.Message}");
            else GD.PushError($"[dof] loading failed ({_loadingStage}): {exception.Message}");
            ShowLoadingFailure(exception, onFailureDismissed);
            return false;
        }
    }

    private void ShowLoadingFailure(Exception exception, Action onFailureDismissed)
    {
        var gate = _loadingGate;
        bool toMenu = _loadingCanReturn && (!_startupComplete || gate.Installing || NoCampaignSurface);
        if (gate.Installing) _campaignInProgress = false;
        var backup = toMenu ? (exception as RejectedSave)?.Backup : null;
        void Dismiss()
        {
            if (!ReferenceEquals(gate, _loadingGate)) return;
            if (!_loadingCanReturn) { ApplicationExit.Request(this); return; }
            CloseLoadingScreen();
            if (toMenu) ShowMainMenu();
            else onFailureDismissed?.Invoke();
        }
        void ReviewBackup()
        {
            if (!ReferenceEquals(gate, _loadingGate) || backup is null) return;
            CloseLoadingScreen();
            MainMenuScene.ReturnTo(GetTree(), backup.Slot);
        }
        var reason = exception is System.IO.FileNotFoundException { FileName: { Length: > 0 } file }
            ? Loc.Format("loading.file_missing", System.IO.Path.GetFileName(file)) : exception.Message;
        _loadingScreen.ShowFailure(reason, _loadingCanReturn, Dismiss, toMenu,
            backup is null ? null : ReviewBackup, toArchive: _saveLoadLayer is { Visible: true });
    }

    private void BeginLoadingInstall(Campaign next, ScenarioCatalogScope catalogs)
    {
        EnsureLoadingAlive();
        _loadingGate.BeginInstall(next, catalogs);
        _loadingScreen.StopCancellation(false);
    }

    private async Task LoadingPhase(string stage, string detail = null, bool fast = false)
    {
        EnsureLoadingAlive();
        _loadingGate.Checkpoint();
        if (_loadingStage != stage)
        {
            LogLoadingStage();
            _loadingStage = stage;
            _loadingStageStart = _loadingClock.Elapsed.TotalMilliseconds;
        }
        _loadingScreen.DescribeStage(_loadingHeading, stage,
            detail ?? (_loadingGate.Installing ? "loading.installing" : "loading.safe_cancel"));
        if (fast) await PresentLoadingFrameFast();
        else await PresentLoadingFrame();
        _loadingGate.Checkpoint();
    }

    private void LogLoadingStage()
    {
        if (_loadingStage.Length > 0)
            DiagnosticLogs.Write("performance", $"LOADING_STAGE stage={_loadingStage} elapsed_ms={_loadingClock.Elapsed.TotalMilliseconds - _loadingStageStart:F1}");
    }

    private async Task PresentLoadingFrameFast()
    {
        EnsureLoadingAlive();
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        EnsureLoadingAlive();
    }

    private async Task PresentLoadingFrame()
    {
        EnsureLoadingAlive();
        var tree = GetTree();
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        if (DisplayServer.GetName() != "headless")
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        // Work starts on the next main-thread frame, after the updated cover was rendered.
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        EnsureLoadingAlive();
    }

    private void EnsureLoadingAlive()
    {
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree()) throw new OperationCanceledException();
    }

    // The scenario worker owns its world until it returns. Only create hidden
    // controls here, on the scene thread, from the already loaded UI catalogues.
    // No controls are passed to Task.Run, no country is needed or selected.
    private async Task PrepareWhileCreatingWorld(Task creation)
    {
        if (_startupComplete || !_isLoading || _loadingCanvas is not { Visible: true } ||
            _hudLayer is not { Visible: false } || _campaign is not null) return;
        using var shells = PrepareWorkspaceShells().GetEnumerator();
        var costs = new List<string>();
        while (!creation.IsCompleted && !_loadingGate.CancelRequested)
        {
            var start = Stopwatch.GetTimestamp();
            if (!shells.MoveNext()) break;
            costs.Add(FormattableString.Invariant($"{shells.Current}={Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2}"));
            if (!creation.IsCompleted) await PresentLoadingFrameFast();
        }
        DiagnosticLogs.Write("performance", $"UI_SHELLS steps={costs.Count} {string.Join(" ", costs)}");
    }

    private IEnumerable<string> PrepareWorkspaceShells()
    {
        EnsureScreen("trade", BuildTradeScreen);
        yield return "Trade";
        if (_recruitmentLayer is null) BuildRecruitmentWorkbench();
        yield return "Recruitment";
        EnsureScreen("state_affairs", BuildStateAffairsInterface);
        yield return "Affairs";
        EnsureScreen("diplomacy", BuildDiplomacyScreen);
        yield return "Diplomacy";
        EnsureScreen("doctrine", BuildDoctrineScreen);
        yield return "Doctrine";
        EnsureScreen("policy", BuildPolicyWorkspace);
        yield return "Laws";
        EnsureScreen("research", BuildResearchScreen);
        yield return "Research";
        EnsureScreen("production", BuildProductionScreen);
        yield return "Production";
        foreach (var step in PrepareDoctrineCatalogue()) yield return "DoctrineShelf";
        if (CommodityCatalog.Snapshot.AllGoods.Length > 128) yield break;
        // A short canvas needs about 18 rows including both scroll margins.
        // The real viewport can add more once it has its final size.
        FillGoodPicker();
        for (var rows = 6; rows <= 18; rows += 6)
        {
            PrepareTradeRows(rows);
            yield return $"Rows{rows}";
        }
    }

    // Let the first layout and font uploads run under the opaque campaign cover.
    // Yield to the map after each piece. Disposal also handles a short map wait,
    // an error or cancellation. Never open a workspace, issue a command, change
    // the selected nation or mark a tutorial step while preparing the controls.
    private IEnumerable<string> PrepareCampaignWorkspaces()
    {
        if (_startupComplete || !_isLoading || _loadingCanvas is not { Visible: true } ||
            _campaign is not { IsPaused: true, Player: not null } || _hudLayer is not { Visible: false })
            yield break;
        var previousPartner = _diplomacySelectedId;
        var previousResearch = _researchSelected;
        try
        {
            _hudLayer.Show();
            // A fast world creation may have left any shell unfinished. Each
            // request is idempotent. Only yield on actual work, never on a hit.
            EnsureScreen("trade", BuildTradeScreen);
            using (var trade = PrepareTradeOpening().GetEnumerator())
            {
                if (trade.MoveNext())
                {
                    if (_newShellBuilt && IsNewShellActive) _shell?.FitWorkspaceLayer(_tradeScreenLayer, previewOnly: true);
                    yield return "TradeLayout";
                }
                foreach (var step in PrepareRecruitmentCatalogue()) yield return "Recruitment";
                while (trade.MoveNext()) yield return "Trade";
            }

            EnsureScreen("state_affairs", BuildStateAffairsInterface);
            _stateAffairsLayer.Show();
            RefreshStateAffairs();
            yield return "Affairs";
            _stateAffairsLayer.Hide();
            EnsureScreen("diplomacy", BuildDiplomacyScreen);
            _diplomacyLayer.Show();
            if (_newShellBuilt && IsNewShellActive) _shell?.FitWorkspaceLayer(_diplomacyLayer, previewOnly: true);
            RebuildDiplomacyList();
            yield return "Countries";
            _diplomacySelectedId = DiplomacyDefaultPartner()?.Id ?? -1;
            RefreshDiplomacyScreen();
            yield return "Diplomacy";
            _diplomacyLayer.Hide();
            foreach (var step in PreparePolicyOpening()) yield return "Laws";
            EnsureScreen("research", BuildResearchScreen);
            _researchLayer.Show();
            if (TechnologyCatalog.All.Count > 0) _researchSelected = TechnologyCatalog.All[0].Id;
            RefreshResearchScreen();
            yield return "Research";
        }
        finally
        {
            _diplomacySelectedId = previousPartner;
            _researchSelected = previousResearch;
            _diplomacyPageKey = "";
            _diplomacyListSignature = default;
            if (IsInstanceValid(_hudLayer)) _hudLayer.Hide();
            if (IsInstanceValid(_stateAffairsLayer)) _stateAffairsLayer.Hide();
            if (IsInstanceValid(_diplomacyLayer)) _diplomacyLayer.Hide();
            if (IsInstanceValid(_researchLayer)) _researchLayer.Hide();
        }

        EnsureScreen("production", BuildProductionScreen);
        foreach (var step in PrepareTradeScrollIcons()) yield return "TradeScroll";
    }

    private async Task WaitForMapPresentation()
    {
        _globe.LoadingInputBlocked = true;
        // A map that stops answering used to be an endless "Ready" on the loading screen: the
        // loop waited for a ready flag that would never be set and had no idea anything was
        // wrong. Two minutes with no progress at all is not a slow map, it is a map that is
        // not coming - and the player is owed the stage it stopped at rather than a still frame.
        var lastDisplayedStage = "";
        var lastReportedStage = "";
        var lastReportedProgress = -1d;
        var lastChange = Time.GetTicksMsec();
        using var preparation = PrepareCampaignWorkspaces().GetEnumerator();
        using var cards = PrepareDoctrineCards().GetEnumerator();
        var cardsPending = true;
        var preparing = true;
        var costs = new Dictionary<string, double>();
        var longest = 0d;
        var steps = 0;
        void RecordCost(string stage, long start)
        {
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            costs[stage] = costs.GetValueOrDefault(stage) + elapsed;
            longest = Math.Max(longest, elapsed);
            steps++;
        }
        bool AdvancePreparation()
        {
            var start = Stopwatch.GetTimestamp();
            var pageReady = preparation.MoveNext();
            if (pageReady) RecordCost(preparation.Current, start);
            // A cached map can finish before the last workspace. Give the
            // hidden tree a small slice alongside each page, starting only if
            // the guarded preparation actually ran. No additional frame wait.
            if (steps == 0) return false;
            if (cardsPending)
            {
                start = Stopwatch.GetTimestamp();
                EnsureScreen("doctrine", BuildDoctrineScreen);
                do
                {
                    cardsPending = cards.MoveNext();
                } while (cardsPending && Stopwatch.GetElapsedTime(start).TotalMilliseconds < 12);
                RecordCost("DoctrineCards", start);
            }
            return pageReady || cardsPending;
        }
        while (!_globe.IsMapPresentationReady)
        {
            if (!string.IsNullOrEmpty(_globe.MapLoadingError)) throw new InvalidOperationException(_globe.MapLoadingError);
            if (preparing) preparing = AdvancePreparation();
            var stage = _globe.MapLoadingStage;
            var progress = _globe.MapLoadingProgress;
            var now = Time.GetTicksMsec();
            if (!string.Equals(stage, lastReportedStage, StringComparison.Ordinal) ||
                Math.Abs(progress - lastReportedProgress) > 0.001)
            {
                lastReportedStage = stage;
                lastReportedProgress = progress;
                lastChange = now;
            }
            if (!string.Equals(stage, lastDisplayedStage, StringComparison.Ordinal))
            {
                lastDisplayedStage = stage;
                await LoadingPhase(stage, fast: true);
            }
            else
            {
                if (!_loadingScreen.Suspended && CampaignLoadGate.MapStalled(now, lastChange, _loadingScreen.LastResumeMs))
                    throw new InvalidOperationException(Loc.Format("loading.map_timeout", Loc.Get(stage)));
                await PresentLoadingFrameFast();
            }
        }

        // ProcessFrame can be a whole terrain upload away. Once the map is
        // ready, only finish small leftovers, never wait on another map frame.
        var tail = Stopwatch.GetTimestamp();
        if (preparing && _isMobileRuntime && !_startupComplete &&
            Platform.PlatformProfile.Current?.GraphicsQualityTier == Platform.PlatformGraphicsTier.MobileMedium)
        {
            while (preparing && Stopwatch.GetElapsedTime(tail).TotalMilliseconds < 100)
                preparing = AdvancePreparation();
        }
        if (steps > 0)
        {
            var summary = string.Join(" ", costs.Select(pair => FormattableString.Invariant($"{pair.Key}={pair.Value:F2}")));
            DiagnosticLogs.Write("performance", FormattableString.Invariant(
                $"UI_PREP steps={steps} finished={!preparing} max_ms={longest:F2} tail_ms={Stopwatch.GetElapsedTime(tail).TotalMilliseconds:F2} {summary}"));
        }
    }

    private void CloseLoadingScreen()
    {
        _loadingCanvas.Hide();
        _loadingCanvas.QueueFree();
        // A later input/loading operation must not inspect the already freed
        // cover's child buttons through a surviving managed wrapper.
        _loadingCanvas = null;
        _loadingScreen = null;
        _loadingGate = null;
        if (_globe is not null)
        {
            _globe.LoadingInputBlocked = false;
            _globe.SetViewportRenderingPaused(IsGlobeObscuredByFullCoverModal());
        }
        _isLoading = false;
        _frameClock.Reset();
        if (GodotObject.IsInstanceValid(_loadingPreviousFocus) && _loadingPreviousFocus.IsVisibleInTree())
            _loadingPreviousFocus.GrabFocus();
    }

    private Task<bool> RebuildCampaignWithLoading() => RunLoadingOperation("Preparing a new campaign", async () =>
    {
        await LoadingPhase("Creating countries and regions");
        await StartCampaignAsync();
        await WaitForMapPresentation();
        // The second campaign of a session gets the preferences the first one had. Without
        // this the map came back as a globe however the player had left it, because the
        // settings were pushed at a globe that was still being assembled.
        ApplyAllSettings();
    }, canReturn: true);
}
