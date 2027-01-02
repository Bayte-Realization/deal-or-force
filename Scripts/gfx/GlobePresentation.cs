using System;
using System.Collections.Generic;
using Godot;

namespace DealOrForce;

/// <summary>
/// Godot rendering vertical slice of the globe and flat political map. Raster synthesis happens off the
/// rendering thread; staged GPU uploads and lock-free frame sync drive smooth 60 FPS interaction.
/// </summary>
public sealed partial class GlobePresentation : SubViewportContainer
{
    private const int MapWidth = 5760;
    private const int MapHeight = 2880;
    /// <summary>The colour plate is shown at a third of the id rasters. Borders stay the darkest
    /// pixel of each block, so the main thread never Lanczos-resizes sixteen million pixels.</summary>
    private const int PoliticalScale = 3;
    private const float GlobeRadius = 5f;
    private const float MinimumDistance = 5.25f;
    private const float MaximumDistance = 24f;
    private const float CounterPlatePixelSize = 0.00016f;
    private const float CounterTextPixelSize = 0.00025f;
    private const float CounterCloseScale = 1.35f;
    private const float CounterGrowthDistance = 6.6f;

    private readonly Dictionary<int, uint> _colorByMapIndex = new();
    private readonly Dictionary<int, Simulation.Nation> _nationByMapIndex = new();
    private readonly Dictionary<int, Simulation.ScenarioState> _stateByMapIndex = new();

    private int _stateIndexRevision = -1;
    private SubViewport _viewport = null!;
    private Camera3D _camera = null!;
    private Node3D _orbit = null!;
    private ShaderMaterial _globeMaterial = null!;
    private ShaderMaterial _cachedOwnersMovedMaterial;
    private bool? _cachedOwnersMoved;
    private Node3D _capitalRoot = null!;
    private Texture2D _capitalTexture = null!;
    private Node3D _armyRoot = null!;
    private Node3D _fleetRoot = null!;
    private Texture2D _fleetTexture = null!;
    private System.Threading.Tasks.Task<MapBuildResult> _mapTask;
    private MapBuildResult _pendingMapResult;
    private bool _mapFailureReported;
    private int _mapApplyStage;
    private volatile string _mapWorkerStage = "Reading province and terrain maps";
    private volatile int _mapWorkerProgress = 42;
    private long _mapUploadStartTicks;
    private double _militaryVisualAccumulator;
    private double _routeVisualAccumulator;
    private double _visualClock;
    private int _visualPhase;
    private readonly double[] _visualPhaseAccum = new double[4];
    private Simulation.ProvinceTopology _provinceTopology;

    internal bool GlobeViewInMotion =>
        _dragging ||
        _orbitGlide.LengthSquared() > 0.0025f ||
        MathF.Abs(_distance - _targetDistance) > 0.04f ||
        (_touchAdapter?.IsTouchActive == true);

    /// <summary>The provinces of the map this globe has built, or 0 before it has one.</summary>
    public int ProvinceCount => _provinceTopology?.ProvinceCount ?? 0;
    private Simulation.Campaign _campaign;
    private bool _mapApplied;
    public bool IsMapPresentationReady => _mapApplied;
    public bool IsTurboSimThrottling => _turboThrottlingActive;
    private bool? _cachedFlatMapBorder;
    private float _cachedDetailMix = -1f;
    private float _cachedProvinceDetail = -1f;
    private float _cachedMobileFastShader = -1f;
    private int _cachedFogViewerParam = -999;
    private float _baseRestRenderScale = 1f;
    private bool _keepMotionDetail;
    private bool _touchDragRenderScaleActive;
    private ulong _lastDragMsec;
    internal float LastTouchDragScale { get; private set; }
    private double _pendingWorldDelta;
    private double _sinceLastFencedSync;
    private double _labelRefreshTimer;
    private string _cachedHoverTooltip = "";
    private bool _lastCounterScaleFlatMap;
    private float _lastCounterScaleDistance = -1f;
    private float _lastCounterScaleFlatZoom = -1f;
    private ulong _fencedTimersAccumFrame = ulong.MaxValue;
    private ulong _lastFencedSyncFrame = ulong.MaxValue;
    private ulong _deferredMapReadFrame = ulong.MaxValue;
    private static readonly bool CoalesceMapReads = System.Environment.GetEnvironmentVariable("DOF_COALESCE_MAP_READS") == "1";
    private ulong _mapReadMissFrame = ulong.MaxValue;
    private Simulation.CampaignAccessGate _mapReadMissGate;
    private bool _routineMapReadMiss;
    private int _mapReadPairs, _mapReadEligible, _mapReadMerged;
    private ulong _cameraAdvancedFrame = ulong.MaxValue;
    private Simulation.Campaign _syncedCampaign;
    private int _frontWarRevision = -1;
    private long _lastCombatSyncHours = -1;

    internal bool NeedsFencedSync(bool fastSim)
    {
        if (_campaign is null) return false;
        ResetRevisionTrackingIfCampaignChanged(_campaign);
        var isMobileOrTouch = IsMobileMap;
        var snap = CurrentRenderSnapshot();
        var mapBehind = snap is { Version: > 0 } &&
                        (snap.MapRevision > _controlRevision || snap.MapRevision > _frontRevision || snap.WarRevision > _frontWarRevision);
        var housekeepingCap = FencedSyncCap(isMobileOrTouch, fastSim);
        return MapRebuildPending || mapBehind || _counterFlagQueue.Count > 0 || _sinceLastFencedSync >= housekeepingCap;
    }

    internal static double FencedSyncCap(bool mobileOrTouch, bool fastSim) => !mobileOrTouch ? 0.25 : fastSim ? 0.75 : 0.40;

    internal bool NeedsUrgentFencedSync(bool fastSim)
    {
        if (_campaign is null) return false;
        ResetRevisionTrackingIfCampaignChanged(_campaign);
        var isMobileOrTouch = IsMobileMap;
        var urgentCap = FencedSyncCap(isMobileOrTouch, fastSim);
        return MapRebuildPending || _sinceLastFencedSync >= urgentCap;
    }

    internal void SyncWorldVisualsUnderReadLock(Simulation.Campaign fencedCampaign, double delta)
    {
        if (fencedCampaign is null || !ReferenceEquals(fencedCampaign, _campaign)) return;
        var frame = Engine.GetProcessFrames();
        if (_lastFencedSyncFrame == frame) return;
        AdvanceCameraForFrame(delta);
        AccumulateFencedSyncTimers(delta);
        var snap = CurrentRenderSnapshot();
        SyncFencedWorldVisuals(snap, fencedCampaign);
        _lastFencedSyncFrame = frame;
    }

    private bool MapRebuildPending => !_mapApplied || _controlRevision < 0 ||
                                      _routeFingerprint == int.MinValue || _frontGeometryDirty;

    // Keep advancing the camera and timers. Only skip the routine live read
    // in the child process callback for the frame the parent deferred.
    internal void DeferRoutineMapRead(Simulation.Campaign world)
    {
        if (ReferenceEquals(world, _campaign)) _deferredMapReadFrame = Engine.GetProcessFrames();
    }

    internal void NoteMapReadMiss(Simulation.Campaign world)
    {
        if (!ReferenceEquals(_campaign, world)) return;
        _mapReadMissGate = world.AccessGate;
        _routineMapReadMiss = !MapRebuildPending;
        _mapReadMissFrame = Engine.GetProcessFrames();
    }

    internal string TakeMapReadCounts()
    {
        var counts = $" map_read_merge={(CoalesceMapReads ? 1 : 0)} map_read_pairs={_mapReadPairs}" +
                     $" map_read_eligible={_mapReadEligible} map_read_merged={_mapReadMerged}";
        _mapReadPairs = _mapReadEligible = _mapReadMerged = 0;
        return counts;
    }

    private bool TryBeginFrameRead(bool fastSim, ulong frame, out Simulation.Campaign campaign)
    {
        campaign = _campaign;
        if (campaign is null) return true;
        ResetRevisionTrackingIfCampaignChanged(campaign);
        var isMobileOrTouch = IsMobileMap;
        var urgentCap = FencedSyncCap(isMobileOrTouch, fastSim);
        var rebuild = MapRebuildPending;
        var wantWindow = rebuild || _sinceLastFencedSync >= urgentCap;
        if (!wantWindow && SkipRoutineRead(campaign, fastSim, frame)) return false;
        if (wantWindow && fastSim && IsRepeatRead(campaign.AccessGate, frame))
            return RetryFrameRead(campaign, rebuild);
        return campaign.TryEnterRead(0, wantWindow);
    }

    private bool SkipRoutineRead(Simulation.Campaign campaign, bool fastSim, ulong frame)
    {
        if (!fastSim || frame != _deferredMapReadFrame) return false;
        // The worker may already be yielding to a missed read from the previous frame.
        return !campaign.AccessGate.HasReaderRequested;
    }

    private bool IsRepeatRead(Simulation.CampaignAccessGate gate, ulong frame) =>
        frame == _mapReadMissFrame && ReferenceEquals(gate, _mapReadMissGate) && gate.HasReaderRequested;

    private bool RetryFrameRead(Simulation.Campaign campaign, bool rebuild)
    {
        var gate = campaign.AccessGate;
        // Two misses in one frame must not look like two missed frames. Count
        // only failed retries, not reads that succeeded since the parent's miss.
        var eligible = _routineMapReadMiss && !rebuild && !gate.HasPriorityReaderRequested && !gate.HasWriteWaiter;
        var merge = CoalesceMapReads && eligible;
        if (campaign.TryEnterRead(0, requestWindowOnMiss: !merge)) return true;
        _mapReadPairs++;
        if (eligible) _mapReadEligible++;
        if (!merge) return false;
        // The worker may have closed the original window during this attempt.
        if (!gate.HasReaderRequested || gate.HasPriorityReaderRequested || gate.HasWriteWaiter)
            return campaign.TryEnterRead(0, requestWindowOnMiss: true);
        _mapReadMerged++;
        return false;
    }

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what == NotificationApplicationPaused || what == NotificationOsMemoryWarning)
        {
            // These are temporary upload buffers. The textures bound to the map remain live.
            _repaintScratch = null;
            _packedLookupRgbaBytes = null;
            _packedLookupRgbaScratch?.Dispose();
            _packedLookupRgbaScratch = null;
            // Keep local scratch cleanup, but let the Android shell dispatch
            // autosave and memory trim once for the whole process.
            if (Platform.GodotPlatformBridge.HasAndroidLifecycleOverlay(this)) return;
            if (what == NotificationApplicationPaused)
                Platform.GodotPlatformBridge.NotifyApplicationPaused();
            else
                Platform.GodotPlatformBridge.NotifyLowMemory();
            return;
        }
        if (what == NotificationExitTree)
        {
            ReleasePendingMap();
            CancelPendingMapSelection();
            DisposeGpuMapCompute();
            _lastSelectedRegionLive = int.MinValue;
            _lastSelectedRegionCampaign = null;
            _lastSelectedRegionMap = null;
        }
    }

    private Simulation.CampaignRenderSnapshot CurrentRenderSnapshot() =>
        _campaign?.RenderSnapshot ?? Simulation.CampaignRenderSnapshot.Empty;

    public event Action<GlobePick> CountryPicked;
    public bool CountrySelectionOnly { get; set; }
    public event Action<Simulation.Army> ArmyPicked;
    public event Action<Simulation.Fleet> FleetPicked;
    public event Action<Simulation.SupportFormation> SupportPicked;
    public event Action<Simulation.LandBattle> BattlePicked;
    public event Action<IReadOnlyList<Simulation.Army>> ArmiesBoxPicked;
    public event Action<IReadOnlyList<Simulation.Fleet>> FleetsBoxPicked;
    public event Action<IReadOnlyList<int>> ProvincesBoxSelected;
    public event Action<GlobePick> ProvinceCommanded;
    public event Action EmptyMapClicked;
    public event Action<GlobePick> AltProvinceSplitCommanded;

    partial void SyncCameraLockedMapOverlays(double delta, Simulation.CampaignRenderSnapshot snap);

    private bool _turboRenderThisFrame = true;

    public override void _Input(InputEvent @event)
    {
        if (@event is InputEventScreenTouch or InputEventScreenDrag or InputEventMagnifyGesture or InputEventPanGesture or InputEventMouseButton)
            WakeGlobeRendering();
    }

    // Keep the map near the logical phone canvas while dragging on a
    // high-density panel. The HUD uses a separate viewport. Never increase
    // the chosen scale, or take an already small target down another step.
    internal static float ComputeTouchDragRenderScale(float restScale, int longEdge, bool compact)
    {
        var scale = restScale * 0.80f;
        if (compact && longEdge > 2000)
            scale = Math.Min(scale, Math.Max(MotionRenderScale.Floor, 1600f / longEdge));
        return Math.Clamp(scale, Math.Min(restScale, MobileRenderScaleFloor), restScale);
    }

    private float TouchDragScale(float restScale) => _keepMotionDetail ? restScale :
        ComputeTouchDragRenderScale(restScale, Math.Max(_mapOutputSize.X, _mapOutputSize.Y),
            Platform.PlatformProfile.Current?.ShouldUseCompactTextureBudget == true);

    private bool IsTouchDragScalingActive() =>
        _mapApplied && !_externalViewportPaused &&
        ((_touchAdapter is { IsTouchActive: true } adapter &&
          adapter.CurrentState is Platform.TouchGestureState.Panning or Platform.TouchGestureState.Pinching) ||
         (_dragging && (Platform.PlatformProfile.Current?.IsTouchPrimary == true || Platform.GodotPlatformBridge.EmulatedPhone)));

    private void UpdateTouchDragRenderScale()
    {
        var active = IsTouchDragScalingActive();
        // Consecutive drags used to recreate the full target on every finger
        // lift, then immediately discard it for the next gesture. Keep the
        // smaller target during a short re-grip and the end of inertial motion.
        if (active) _lastDragMsec = Time.GetTicksMsec();
        else if (_touchDragRenderScaleActive && KeepScaleBetweenGestures()) return;
        if (active == _touchDragRenderScaleActive) return;
        _touchDragRenderScaleActive = active;
        _restRenderScale = active ? TouchDragScale(_baseRestRenderScale) : _baseRestRenderScale;
        if (active) LastTouchDragScale = _restRenderScale;
        if (IsInstanceValid(_viewport)) ApplyRenderScale();
    }

    private bool KeepScaleBetweenGestures() =>
        _mapApplied && !_externalViewportPaused && (_isActivelyPanning || Time.GetTicksMsec() - _lastDragMsec < 180);

    internal void AdvanceCameraForFrame(double delta)
    {
        if (!IsInsideTree()) return;
        var frame = Engine.GetProcessFrames();
        if (_cameraAdvancedFrame == frame) return;
        _cameraAdvancedFrame = frame;

        var snap = CurrentRenderSnapshot();
        var isPaused = snap is { Version: > 0 } ? snap.IsPaused : (_campaign?.IsPaused ?? false);
        var speed = snap is { Version: > 0 } ? snap.Speed : (_campaign?.Speed ?? 1);

        ObservePreCameraTurboWakeState(isPaused, speed);
        UpdateCrossoverProjection();
        var inputBlocked = LoadingInputBlocked || MediaLibraryInputBlocked || MapLayerDrawerInputBlocked;
        TickTouchCamera(delta, inputBlocked);
        if (!inputBlocked && !_freeCamera) UpdateOrbitCamera(delta);
        else { if (!inputBlocked) UpdateFreeCamera(delta); _isActivelyPanning = false; }
        UpdateTouchDragRenderScale();
        if (_flatMap) UpdateFlatWorldPositions();
        RetryMapSelection(inputBlocked);
    }

    // Keep the last viewport texture for the first visible frame. Camera input,
    // overlays and the latest visual snapshot resume together on the next one.
    internal bool DesktopMapHeld { get; set; }
    internal void ResetIdleCadence()
    {
        _idleRedrawIntervalSeconds = 0;
        _turboRedrawAccumSeconds = 0;
        WakeGlobeRendering();
    }

    public override void _Process(double delta)
    {
        FrameSeams.MapBegins();
        if (!DesktopMapHeld || !_mapApplied)
        {
            ProcessMapFrame(delta);
            PositionTouchArmyCounters();
            KeepCityNamesOffCards();
            PositionSeaBadges();
        }
        FrameSeams.MapEnds();
    }

    private void ProcessMapFrame(double delta)
    {
        var snap = CurrentRenderSnapshot();
        var fastSim = snap is { Version: > 0 }
            ? snap is { IsPaused: false, Speed: >= 7 }
            : _campaign is { IsPaused: false, Speed: >= 7 };

        AdvanceCameraForFrame(delta);
        FrameSeams.MapPart("camera");
        _turboRenderThisFrame = UpdateViewportRenderCadence(delta, fastSim);
        AdvanceSkyAndGround(delta);
        FrameSeams.MapPart("ground");
        UpdateShaderZoomAndSurfaceState(delta);
        SyncCameraLockedMapOverlays(delta, snap);
        FrameSeams.MapPart("overlays");
        if (_mapApplied) AdvanceArmyMotion((float)delta);
        FrameSeams.MapPart("armies");
        AdvanceTradeMotion(delta);
        FrameSeams.MapPart("trade");
        KeepCountryNamesInSpelling();
        AccumulateFencedSyncTimers(delta);
        TrySyncCurrentFrame(snap, fastSim);
        FrameSeams.MapPart("world");
        if (!_mapApplied) AdvanceMapUpload();
    }

    private void AdvanceSkyAndGround(double delta)
    {
        _turboThrottledSkyDelta += delta;
        if (_turboRenderThisFrame)
        {
            var skyDelta = Math.Min(_turboThrottledSkyDelta, 0.25);
            _turboThrottledSkyDelta = 0.0;
            UpdateSky(skyDelta);
            UpdateWorldGround(skyDelta);
        }
    }

    private void AdvanceArmyMotion(float delta)
    {
        var zoom = _flatMap ? _flatZoom - _lastCounterScaleFlatZoom : ViewDistance - _lastCounterScaleDistance;
        if (_flatMap != _lastCounterScaleFlatMap || Mathf.Abs(zoom) > 1e-4f)
        {
            _lastCounterScaleFlatMap = _flatMap;
            _lastCounterScaleDistance = ViewDistance;
            _lastCounterScaleFlatZoom = _flatZoom;
            UpdateCounterScale();
        }
        if (!MilitaryMarkersEnabled) return;
        _turboThrottledArmyDelta += delta;
        if (!_turboRenderThisFrame && !_flatMap) return;
        var step = MathF.Min(_turboThrottledArmyDelta, 0.25f);
        _turboThrottledArmyDelta = 0f;
        using (Simulation.SimProfiler.Measure("f:army motion")) UpdateArmyMarkerMotion(step);
    }

    private void AdvanceTradeMotion(double delta)
    {
        _turboThrottledTradeDelta += delta;
        if (!_turboRenderThisFrame && !_flatMap) return;
        var step = Math.Min(_turboThrottledTradeDelta, 0.25);
        _turboThrottledTradeDelta = 0.0;
        if (!_mapApplied || _campaign is null) return;
        UpdateTradeTraffic(step);
        SailMarkers((float)step);
    }

    private void TrySyncCurrentFrame(Simulation.CampaignRenderSnapshot snap, bool fastSim)
    {
        var frame = Engine.GetProcessFrames();
        if (_lastFencedSyncFrame == frame || !TryBeginFrameRead(fastSim, frame, out var fencedCampaign)) return;
        try
        {
            SyncFencedWorldVisuals(snap, fencedCampaign);
            _lastFencedSyncFrame = frame;
        }
        finally { fencedCampaign?.ExitRead(); }
    }

    private void UpdateShaderZoomAndSurfaceState(double delta)
    {
        var detailMix = _flatMap
            ? Mathf.Clamp((13.5f - _flatZoom) / 4.0f, 0.15f, 1f)
            : Mathf.Clamp((21f - _distance) / 5.5f, 0.12f, 1f);
        var provinceDetail = _flatMap
            ? 1f - Mathf.SmoothStep(
                Math.Clamp(Simulation.InterfaceSkin.Metric("map.flat_province_full_zoom", 0.95f), MinimumFlatZoom, 3f),
                Math.Clamp(Simulation.InterfaceSkin.Metric("map.flat_province_hide_zoom", 3.8f), 3.1f, MaximumFlatZoom), _flatZoom)
            : Mathf.Clamp((9.3f - _distance) / 2.8f, 0f, 1f);
        if (Mathf.Abs(detailMix - _cachedDetailMix) > 0.002f)
        {
            _cachedDetailMix = detailMix;
            _globeMaterial?.SetShaderParameter(FrameUniform.DetailMix, detailMix);
        }
        if (Mathf.Abs(provinceDetail - _cachedProvinceDetail) > 0.002f)
        {
            _cachedProvinceDetail = provinceDetail;
            _globeMaterial?.SetShaderParameter(FrameUniform.ProvinceDetail, provinceDetail);
        }
        SyncMobileFastShaderUniform();
        UpdatePaperMix();
        if (_cachedFlatMapBorder != _flatMap)
        {
            _cachedFlatMapBorder = _flatMap;
            _globeMaterial?.SetShaderParameter("front_pixels", Math.Clamp(Ui.Metric("map.front_width_pixels", 1.6f), .75f, 3f));
            ApplyMapBorderStyle();
        }
        UpdateIce(delta);
    }
}
