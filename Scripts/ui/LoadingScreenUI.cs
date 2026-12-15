using System;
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
        _isLoading = true;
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
        if (_globe is not null)
        {
            _globe.LoadingInputBlocked = true;
            _globe.SetViewportRenderingPaused(true);
        }
        try
        {
            await LoadingPhase("Opening the archive", 0);
            await operation();
            EnsureLoadingAlive();
            LogLoadingStage();
            if (MainMenuScene.Wanted != MenuIntent.Scenarios && DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary != true)
                PrebuildScreens();
            _globe?.SetViewportRenderingPaused(false);
            _loadingScreen.SetStage(_loadingHeading, "Ready", 100, "Loading advances as each stage is completed.");
            DiagnosticLogs.Write("performance", $"LOADING_COMPLETE operation={heading} elapsed_ms={_loadingClock.Elapsed.TotalMilliseconds:F1}");
            // Present the completed map once before uncovering it. No timer/minimum duration.
            await PresentLoadingFrame();
            CloseLoadingScreen();
            return true;
        }
        catch (OperationCanceledException) { _globe?.SetViewportRenderingPaused(false); return false; }
        catch (Exception exception)
        {
            if (!IsInsideTree()) return false;
            DiagnosticLogs.Write("errors", $"LOADING_FAILED operation={heading} stage={_loadingStage} elapsed_ms={_loadingClock.Elapsed.TotalMilliseconds:F1} error={exception}");
            if (_loadingCanReturn) GD.Print($"[dof] load rejected ({_loadingStage}): {exception.Message}");
            else GD.PushError($"[dof] loading failed ({_loadingStage}): {exception.Message}");
            _loadingScreen.ShowFailure(exception.Message, _loadingCanReturn, () =>
            {
                if (_loadingCanReturn) { CloseLoadingScreen(); onFailureDismissed?.Invoke(); }
                else ApplicationExit.Request(this);
            });
            return false;
        }
    }

    private async Task LoadingPhase(string stage, double completed, string detail = "Loading advances as each stage is completed.", bool fast = false)
    {
        EnsureLoadingAlive();
        if (_loadingStage != stage)
        {
            LogLoadingStage();
            _loadingStage = stage;
            _loadingStageStart = _loadingClock.Elapsed.TotalMilliseconds;
        }
        _loadingScreen.SetStage(_loadingHeading, stage, completed, detail);
        if (fast) await PresentLoadingFrameFast();
        else await PresentLoadingFrame();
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

    // Let the first layout and font uploads run under the opaque campaign cover.
    // Yield to the map after each piece. Disposal also handles a short map wait,
    // an error or cancellation. Never open a workspace, issue a command, change
    // the selected nation or mark a tutorial step while preparing the controls.
    private System.Collections.Generic.IEnumerable<int> PrepareCampaignWorkspaces()
    {
        if (_startupComplete || !_isLoading || _loadingCanvas is not { Visible: true } ||
            _campaign is not { IsPaused: true, Player: not null } || _hudLayer is not { Visible: false } ||
            _stateAffairsLayer is not null || _diplomacyLayer is not null) yield break;

        EnsureScreen("state_affairs", BuildStateAffairsInterface);
        yield return 0;
        EnsureScreen("diplomacy", BuildDiplomacyScreen);
        yield return 0;
        var previousPartner = _diplomacySelectedId;
        var previousResearch = _researchSelected;
        try
        {
            _hudLayer.Show();
            _stateAffairsLayer.Show();
            RefreshStateAffairs();
            yield return 0;
            _stateAffairsLayer.Hide();
            _diplomacyLayer.Show();
            RebuildDiplomacyList();
            yield return 0;
            _diplomacySelectedId = DiplomacyDefaultPartner()?.Id ?? -1;
            RefreshDiplomacyScreen();
            yield return 0;
            EnsureScreen("research", BuildResearchScreen);
            yield return 0;
            _diplomacyLayer.Hide();
            _researchLayer.Show();
            if (TechnologyCatalog.All.Count > 0) _researchSelected = TechnologyCatalog.All[0].Id;
            RefreshResearchScreen();
            yield return 0;
        }
        finally
        {
            _diplomacySelectedId = previousPartner;
            _researchSelected = previousResearch;
            _diplomacyPageKey = _diplomacyListSignature = "";
            if (IsInstanceValid(_hudLayer)) _hudLayer.Hide();
            if (IsInstanceValid(_stateAffairsLayer)) _stateAffairsLayer.Hide();
            if (IsInstanceValid(_diplomacyLayer)) _diplomacyLayer.Hide();
            if (IsInstanceValid(_researchLayer)) _researchLayer.Hide();
        }

        // Build hidden controls under the cover. Prices are rebound to the chosen
        // country when the catalogue opens. No orders or tutorial steps are issued.
        if (_recruitmentLayer is null) BuildRecruitmentWorkbench();
        yield return 0;
        if (UnitTypeCatalog.All.Take(65).Count() <= 64)
        {
            BindRecruitmentTemplates("line_infantry");
            RefreshRecruitmentCatalogue(_campaign.Player);
        }
        yield return 0;
        EnsureScreen("trade", BuildTradeScreen);
        yield return 0;
        if (CommodityCatalog.Snapshot.AllGoods.Length <= 128) PrepareTradeRows(12);
        yield return 0;
        EnsureScreen("production", BuildProductionScreen);
        yield return 0;
        EnsureScreen("doctrine", BuildDoctrineScreen);
    }

    private async Task WaitForMapPresentation()
    {
        _globe.LoadingInputBlocked = true;
        // A map that stops answering used to be an endless "Ready" on the loading screen: the
        // loop waited for a ready flag that would never be set and had no idea anything was
        // wrong. Two minutes with no progress at all is not a slow map, it is a map that is
        // not coming - and the player is owed the stage it stopped at rather than a still frame.
        var lastDisplayedStage = "";
        var lastDisplayedProgress = -1d;
        var lastReportedStage = "";
        var lastReportedProgress = -1d;
        var lastChange = Time.GetTicksMsec();
        using var preparation = PrepareCampaignWorkspaces().GetEnumerator();
        var preparing = true;
        while (!_globe.IsMapPresentationReady)
        {
            if (!string.IsNullOrEmpty(_globe.MapLoadingError)) throw new InvalidOperationException(_globe.MapLoadingError);
            if (preparing) preparing = preparation.MoveNext();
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
            var shouldRedraw = !string.Equals(stage, lastDisplayedStage, StringComparison.Ordinal) ||
                               Math.Abs(progress - lastDisplayedProgress) >= 8.0;
            if (shouldRedraw)
            {
                lastDisplayedStage = stage;
                lastDisplayedProgress = progress;
                await LoadingPhase(stage, progress, fast: true);
            }
            else
            {
                if (now - lastChange > 120000)
                    throw new InvalidOperationException(
                        $"The map stopped answering while {stage} was in progress. " +
                        "Close any other copy of the game that is running, then try again.");
                await PresentLoadingFrameFast();
            }
        }

        // Cached phone maps sometimes finish before even the first trade row exists.
        // Spend a bounded amount of the initial campaign load on the remaining pieces.
        // Never delay an already prepared map, a scene reload or the scenario chooser.
        if (preparing && _isMobileRuntime && !_startupComplete &&
            Platform.PlatformProfile.Current?.GraphicsQualityTier == Platform.PlatformGraphicsTier.MobileMedium)
        {
            var started = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(started).TotalMilliseconds < 300 && preparation.MoveNext())
                await PresentLoadingFrameFast();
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
        await LoadingPhase("Creating countries and regions", 20);
        StartCampaign();
        await WaitForMapPresentation();
        // The second campaign of a session gets the preferences the first one had. Without
        // this the map came back as a globe however the player had left it, because the
        // settings were pushed at a globe that was still being assembled.
        ApplyAllSettings();
    });
}
