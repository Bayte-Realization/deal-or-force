using static DealOrForce.TerritoryLabelLayout;
using System;
using System.Collections.Generic;
using Godot;
using SourceEarthData = DealOrForce.Simulation.WorldMapSource;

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
        var isMobileOrTouch = Platform.PlatformProfile.Current?.IsTouchPrimary == true ||
                              Platform.PlatformProfile.Current?.IsMobile == true;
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
        var isMobileOrTouch = Platform.PlatformProfile.Current?.IsTouchPrimary == true ||
                              Platform.PlatformProfile.Current?.IsMobile == true;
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
        var fastSim = snap is { Version: > 0 }
            ? snap is { IsPaused: false, Speed: >= 7 }
            : fencedCampaign is { IsPaused: false, Speed: >= 7 };
        SyncFencedWorldVisuals(snap, fencedCampaign, fastSim);
        _lastFencedSyncFrame = frame;
    }

    private bool MapRebuildPending => !_mapApplied || _controlRevision < 0 ||
                                      _routeFingerprint == int.MinValue || _frontGeometryDirty;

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
        var isMobileOrTouch = Platform.PlatformProfile.Current?.IsTouchPrimary == true ||
                              Platform.PlatformProfile.Current?.IsMobile == true;
        var urgentCap = FencedSyncCap(isMobileOrTouch, fastSim);
        var rebuild = MapRebuildPending;
        var wantWindow = rebuild || _sinceLastFencedSync >= urgentCap;
        var gate = campaign.AccessGate;
        if (!wantWindow || !fastSim || frame != _mapReadMissFrame ||
            !ReferenceEquals(gate, _mapReadMissGate) || !gate.HasReaderRequested)
            return campaign.TryEnterRead(0, wantWindow);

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
        else if (_touchDragRenderScaleActive && _mapApplied && !_externalViewportPaused &&
                 (_isActivelyPanning || Time.GetTicksMsec() - _lastDragMsec < 180)) return;
        if (active == _touchDragRenderScaleActive) return;
        _touchDragRenderScaleActive = active;
        _restRenderScale = active ? TouchDragScale(_baseRestRenderScale) : _baseRestRenderScale;
        if (active) LastTouchDragScale = _restRenderScale;
        if (IsInstanceValid(_viewport)) ApplyRenderScale();
    }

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
        _turboThrottledSkyDelta += delta;
        if (_turboRenderThisFrame)
        {
            var skyDelta = Math.Min(_turboThrottledSkyDelta, 0.25);
            _turboThrottledSkyDelta = 0.0;
            UpdateSky(skyDelta);
            UpdateWorldGround(skyDelta);
        }
        FrameSeams.MapPart("ground");
        UpdateShaderZoomAndSurfaceState(delta);
        SyncCameraLockedMapOverlays(delta, snap);
        FrameSeams.MapPart("overlays");

        if (_mapApplied &&
            (_flatMap != _lastCounterScaleFlatMap ||
             (_flatMap ? Mathf.Abs(_flatZoom - _lastCounterScaleFlatZoom) > 1e-4f
                       : Mathf.Abs(ViewDistance - _lastCounterScaleDistance) > 1e-4f)))
        {
            _lastCounterScaleFlatMap = _flatMap;
            _lastCounterScaleDistance = ViewDistance;
            _lastCounterScaleFlatZoom = _flatZoom;
            UpdateCounterScale();
        }

        if (MilitaryMarkersEnabled && _mapApplied)
        {
            _turboThrottledArmyDelta += (float)delta;
            if (_turboRenderThisFrame || _flatMap)
            {
                var armyDelta = MathF.Min(_turboThrottledArmyDelta, 0.25f);
                _turboThrottledArmyDelta = 0f;
                using (Simulation.SimProfiler.Measure("f:army motion")) UpdateArmyMarkerMotion(armyDelta);
            }
        }

        FrameSeams.MapPart("armies");
        _turboThrottledTradeDelta += delta;
        if (_turboRenderThisFrame || _flatMap)
        {
            var sailed = Math.Min(_turboThrottledTradeDelta, 0.25);
            _turboThrottledTradeDelta = 0.0;
            if (_mapApplied && _campaign is not null)
            {
                UpdateTradeTraffic(sailed);
                SailMarkers((float)sailed);
            }
        }

        FrameSeams.MapPart("trade");
        KeepCountryNamesInSpelling();
        AccumulateFencedSyncTimers(delta);

        var processFrame = Engine.GetProcessFrames();
        if (_lastFencedSyncFrame != processFrame && TryBeginFrameRead(fastSim, processFrame, out var fencedCampaign))
        {
            try
            {
                SyncFencedWorldVisuals(snap, fencedCampaign, fastSim);
                _lastFencedSyncFrame = processFrame;
            }
            finally
            {
                if (fencedCampaign is not null) fencedCampaign.ExitRead();
            }
        }

        FrameSeams.MapPart("world");
        if (!_mapApplied && _pendingMapResult is null && _mapTask is { IsCompletedSuccessfully: true })
        {
            _pendingMapResult = _mapTask.Result;
            _mapApplyStage = 0;
        }
        else if (!_mapApplied && !_mapFailureReported && _mapTask is { IsFaulted: true })
        {
            _mapFailureReported = true;
            var reason = _mapTask.Exception?.GetBaseException().Message ?? "unknown map-data error";
            MapLoadingError = reason;
            GD.PushError($"[dof] authored province map is required: {reason}");
        }
        if (!_mapApplied && !_mapFailureReported && _pendingMapResult is not null)
        {
            try { ApplyPoliticalMapStage(); }
            catch (Exception exception)
            {
                _mapFailureReported = true;
                MapLoadingError = exception.Message;
                GD.PushError($"[dof] map upload failed: {exception}");
            }
        }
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

    private void SyncFencedWorldVisuals(Simulation.CampaignRenderSnapshot snap, Simulation.Campaign fencedCampaign, bool fastSim)
    {
        _sinceLastFencedSync = 0;
        ServiceCounterFlags();
        var heavyGpuUploadedThisFrame = PollPlateRepaint();
        var fogViewer = FogOfWarActive && fencedCampaign?.Player is { IsHuman: true } ? fencedCampaign.Player.Id : -1;
        if (_fogViewer != fogViewer) { _fogViewer = fogViewer; _lastMapModeDay = -100; _uploadedVisionRevision = -1; }
        var fogViewerParam = FogOfWarActive && fencedCampaign?.Player is { IsHuman: true } ? fencedCampaign.Player.MapIndex : -1;
        if (_cachedFogViewerParam != fogViewerParam)
        {
            _cachedFogViewerParam = fogViewerParam;
            _globeMaterial?.SetShaderParameter("fog_viewer", fogViewerParam);
        }
        UpdateFogTint();
        if (FogOfWarActive && _mapApplied && fencedCampaign?.Player is { IsHuman: true } && fencedCampaign.ProvinceMap is not null &&
            (!heavyGpuUploadedThisFrame || _uploadedVisionRevision < 0))
            UpdateFogVisibility();
        var syncDelta = Math.Min(_pendingWorldDelta, 0.25);
        _pendingWorldDelta = 0.0;
        _labelRefreshTimer += syncDelta;
        if (heavyGpuUploadedThisFrame)
            RequestMapRedraw();
        var worldDelta = Simulation.WorldCurses.Frozen(fencedCampaign) ? 0.0 : syncDelta;
        _turboThrottledWeatherDelta += syncDelta;
        _turboThrottledPulseDelta += worldDelta;
        if (_turboRenderThisFrame || heavyGpuUploadedThisFrame)
        {
            var weatherDt = Math.Min(_turboThrottledWeatherDelta, 0.25);
            var pulseDt = Math.Min(_turboThrottledPulseDelta, 0.25);
            _turboThrottledWeatherDelta = 0.0;
            _turboThrottledPulseDelta = 0.0;
            using (new FrameSeams.Step("weather")) UpdateWeather(weatherDt);
            using (new FrameSeams.Step("trade plan")) PlanTradeTraffic(worldDelta == 0.0 && syncDelta > 0.0);
            using (new FrameSeams.Step("pulses")) UpdateEventPulses(pulseDt);
        }
        UpdateNuclearBlasts();
        KeepAllowedProjection();
        if (_mapApplied && fencedCampaign is not null && (_capitalRevision != fencedCampaign.CapitalRevision ||
            _capitalDestroyedCount != fencedCampaign.DestroyedProvinces.Count))
            using (new FrameSeams.Step("capitals")) BuildCapitalMarkers(fencedCampaign);

        var isTouchPrimary = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        var isMobileOrTouch = isTouchPrimary || Platform.PlatformProfile.Current?.IsMobile == true;
        var speedTopRunning = snap is { Version: > 0 }
            ? snap is { IsPaused: false, Speed: >= 8 }
            : fencedCampaign is { IsPaused: false, Speed: >= 8 };
        var isPausedNow = snap is { Version: > 0 } ? snap.IsPaused : fencedCampaign?.IsPaused == true;
        var phaseInterval = isMobileOrTouch ? 0.045 : 0.030;
        if (_visualClock >= phaseInterval)
        {
            _visualClock = 0;
            var phase = _visualPhase;
            _visualPhase = (_visualPhase + 1) & 3;
            var visualStep = Math.Min(_visualPhaseAccum[phase], 0.25);
            _visualPhaseAccum[phase] = 0.0;
            using (new FrameSeams.Step(phase switch { 0 => "fleets", 1 => "counters", 2 => "cities", _ => "labels" })) StepStaggeredVisualPhase(phase, visualStep);
        }

        var controllerUploadedThisFrame = false;
        var mapChanged = _mapApplied && fencedCampaign is not null && _controlRevision != fencedCampaign.MapRevision;
        var warChanged = _mapApplied && fencedCampaign is not null && _frontWarRevision != fencedCampaign.WarRevision;
        var frontBehind = _mapApplied && fencedCampaign is not null &&
                          (_frontGeometryDirty || warChanged || _frontRevision != fencedCampaign.MapRevision);
        if (_mapApplied && fencedCampaign is not null && (mapChanged || frontBehind))
        {
            _controllerUploadTimer = 0;
            if (mapChanged)
            {
                controllerUploadedThisFrame = true;
                using (Simulation.SimProfiler.Measure("f:map paint")) RefreshProvinceControllers();
            }
            if (_frontGeometryDirty || warChanged || _frontRevision != fencedCampaign.MapRevision)
            {
                using (Simulation.SimProfiler.Measure("f:front preview")) BuildFrontPreviewCore();
                _frontRevision = fencedCampaign.MapRevision;
                _frontWarRevision = fencedCampaign.WarRevision;
                _frontPreviewDeferred = false;
            }
        }
        if (_frontPreviewDeferred && _mapApplied && fencedCampaign is not null)
        {
            _frontPreviewDeferred = false;
            using (Simulation.SimProfiler.Measure("f:front preview")) BuildFrontPreviewCore();
            _frontRevision = fencedCampaign.MapRevision;
            _frontWarRevision = fencedCampaign.WarRevision;
        }
        if (IsInstanceValid(_frontPreview))
        {
            var showFront = MilitaryMarkersEnabled && _frontMesh.GetSurfaceCount() > 0;
            if (_frontPreview.Visible != showFront) _frontPreview.Visible = showFront;
        }

        var armySyncInterval = isPausedNow ? 0.0 : (isMobileOrTouch ? 0.045 : 0.033);
        var routeSelectionDirty = _routeFingerprint == int.MinValue;
        var routeInterval = isPausedNow ? 0.0 : (isMobileOrTouch ? 0.045 : 0.033);
        var desktopTopologyMoved = !isMobileOrTouch && (controllerUploadedThisFrame || warChanged);
        var hoursChanged = fencedCampaign is not null && fencedCampaign.ElapsedHours != _lastCombatSyncHours;
        var armyLockFreeFresh = fencedCampaign is not null &&
            _lastLockFreeArmyHours == fencedCampaign.ElapsedHours &&
            _lastLockFreeArmyMapRev == fencedCampaign.MapRevision &&
            _lastLockFreeArmyFog == FogOfWarActive &&
            _lastLockFreeArmyShownNation == ShownCountryId &&
            _lastLockFreeArmyFlat == _flatMap &&
            _lastLockFreeArmySelectionHash == CurrentSelectedArmyHash();
        var combatDueDesktop = !isMobileOrTouch &&
            (desktopTopologyMoved || isPausedNow ||
             (hoursChanged && _militaryVisualAccumulator >= armySyncInterval) ||
             _militaryVisualAccumulator >= armySyncInterval);
        var armyDue = isMobileOrTouch ? _militaryVisualAccumulator >= armySyncInterval : combatDueDesktop;
        if (MilitaryMarkersEnabled && _mapApplied && fencedCampaign is not null && (armyDue || desktopTopologyMoved))
        {
            _militaryVisualAccumulator = 0;
            _lastCombatSyncHours = fencedCampaign.ElapsedHours;
            if (_lastLockFreeArmyVersion <= 0)
            {
                if (!armyLockFreeFresh || desktopTopologyMoved)
                {
                    using (Simulation.SimProfiler.Measure("f:army sync")) SyncArmyMarkers();
                    using (Simulation.SimProfiler.Measure("f:army look")) UpdateMilitaryPresentation(forceNow: desktopTopologyMoved);
                    if (desktopTopologyMoved)
                    {
                        RefreshArmyMarkerVisibility();
                        InvalidateFlatCounterDensity();
                    }
                }
                else
                {
                    UpdateBattleMarkers(forceNow: false);
                }
            }
            else
            {
                if (!armyLockFreeFresh || desktopTopologyMoved || _hydratedLockFreeArmyVersion != _lastLockFreeArmyVersion)
                    using (new FrameSeams.Step("hydrate")) HydrateLockFreeMarkerStacks(fencedCampaign);
                if (desktopTopologyMoved)
                {
                    RefreshArmyMarkerVisibility();
                    InvalidateFlatCounterDensity();
                }
                using (new FrameSeams.Step("battles")) UpdateBattleMarkers(forceNow: false);
            }
            RequestMapRedraw();
        }
        if (IsInstanceValid(_battleRoot) && _battleRoot.Visible != MilitaryMarkersEnabled)
            _battleRoot.Visible = MilitaryMarkersEnabled;
        var routeDue = routeSelectionDirty || desktopTopologyMoved || _routeVisualAccumulator >= routeInterval;
        if (routeDue)
        {
            _routeVisualAccumulator = 0;
            using var routeStep = new FrameSeams.Step("routes");
            using (Simulation.SimProfiler.Measure("f:routes")) UpdateRoutePreview();
            using (Simulation.SimProfiler.Measure("f:sealift")) UpdateSeaLiftPreview();
            using (Simulation.SimProfiler.Measure("f:supply lines")) UpdateSupplyLines();
            using (Simulation.SimProfiler.Measure("f:strait crossings")) UpdateStraitCrossings();
            RequestMapRedraw();
        }
        var labelInterval = isMobileOrTouch ? 0.45 : 0.25;
        var gpuGateOk = !isMobileOrTouch || !heavyGpuUploadedThisFrame;
        if (_mapApplied && fencedCampaign is not null &&
            (_deferredLabelAnchors is not null || _labelTask is not null ||
             (gpuGateOk && _labelRevision != fencedCampaign.MapRevision &&
              (_labelRefreshTimer >= labelInterval || isPausedNow))))
        {
            if (_labelTask is null && _deferredLabelAnchors is null) _labelRefreshTimer = 0.0;
            using (new FrameSeams.Step("label place"))
            using (Simulation.SimProfiler.Measure("f:label place")) RefreshCountryLabelPlacement();
        }
        if (RegionIconsWanted || _badgePendingRedraw || AnyRegionBadgeActive())
            using (new FrameSeams.Step("badges")) KeepRegionIcons(syncDelta);
        if (fencedCampaign is not null && _mapMode is not (StrategicMapMode.Political or StrategicMapMode.Terrain or StrategicMapMode.Relief) &&
            (!controllerUploadedThisFrame && !heavyGpuUploadedThisFrame || _lastMapModeDay <= -100))
            UpdateMapModePaletteIfNeeded();
    }

    private void StepStaggeredVisualPhase(int phase, double visualStep)
    {
        switch (phase)
        {
            case 0:
                UpdateMarkerVisibility(_capitalRoot, _capitalMarkers, ViewDistance <= 13.8f && Simulation.WorldLayers.On("capitals"), CityHorizon());
                if (MilitaryMarkersEnabled)
                    using (Simulation.SimProfiler.Measure("f:fleets")) UpdateFleetMarkers();
                UpdateMarkerVisibility(_fleetRoot, _fleetMarkers, MilitaryMarkersEnabled && (_flatMap || ViewDistance <= 13.5f),
                    _flatMap ? 0f : GlobeRadius / Math.Max(GlobeRadius, _camera.GlobalPosition.Length()) + .002f);
                UpdateSupportPresentation(visualStep);
                break;
            case 1:
                using (Simulation.SimProfiler.Measure("f:army vis"))
                {
                    RefreshArmyMarkerVisibility();
                    UpdateCounterScale();
                }
                if (MilitaryMarkersEnabled)
                {
                    if (_flatMap)
                        using (Simulation.SimProfiler.Measure("f:counter layout")) UpdateFlatCounterDensity();
                    else
                        using (Simulation.SimProfiler.Measure("f:surface layout")) UpdateSurfaceCounterDensity();
                    LayoutSupportCounters();
                }
                break;
            case 2:
                UpdateCityLabels(visualStep);
                if (CanRenderSettlements())
                    UpdateSettlementModels(visualStep);
                else if (SettlementBuildingCount > 0)
                    HideSettlementModels();
                break;
            case 3:
                using (Simulation.SimProfiler.Measure("f:labels"))
                {
                    UpdateCountryLabelVisibility(visualStep);
                    UpdateRegionLabels(visualStep);
                }
                break;
        }
    }

    /// <summary>
    /// GPU uploads are deliberately split across frames during live play, and batched up to a
    /// 12 ms per-frame budget while the loading screen covers the map so boot finishes in 1-2 frames.
    /// </summary>
    private void ApplyPoliticalMapStage()
    {
        var budgetWatch = LoadingInputBlocked ? System.Diagnostics.Stopwatch.StartNew() : null;
        while (!_mapApplied && !_mapFailureReported && _pendingMapResult is not null)
        {
            var stage = _mapApplyStage;
            var uploadStart = TraceMapEntry ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
            ApplySinglePoliticalMapStage();
            if (TraceMapEntry)
            {
                var work = System.Diagnostics.Stopwatch.GetElapsedTime(uploadStart);
                GD.Print(FormattableString.Invariant($"FIRST_MAP_UPLOAD stage={stage} cpu_ms={work.TotalMilliseconds:F3}"));
            }
            if (!LoadingInputBlocked || _mapApplied || _pendingMapResult is null || stage >= 5)
                break;
            if (budgetWatch is { ElapsedMilliseconds: >= 12 })
                break;
        }
    }

    private void ApplySinglePoliticalMapStage()
    {
        var result = _pendingMapResult;
        if (_mapApplyStage == 0) _mapUploadStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        switch (_mapApplyStage++)
        {
            case 0:
            {
                using var plate = Image.CreateFromData(MapWidth / PoliticalScale, MapHeight / PoliticalScale,
                    false, Image.Format.Rgba8, result.PoliticalPixels);
                plate.GenerateMipmaps();
                _plateTexture = ImageTexture.CreateFromImage(plate);
                _globeMaterial.SetShaderParameter("political_map", _plateTexture);
                PlateApplied(result.PlateSource, result.PlateOwners);
                result.PoliticalPixels = null;
                _frontierAuthored = FrontierFieldWanted() && Platform.PlatformProfile.Current?.IsTouchPrimary != true
                    ? result.FrontierAuthored : null;
                result.FrontierAuthored = null;
                ApplyFrontier(result.Frontier);
                if (result.Frontier is not null) FrontierApplied(result.PlateOwners);
                result.Frontier?.Dispose();
                result.Frontier = null;
                WakeGlobeRendering();
                break;
            }
            case 1:
            {
                UploadProvinceLookupLuts(result.Provinces);
                break;
            }
            case 2:
            {
                if (_packedLookups is null && result.ProvinceIds is not null)
                {
                    using var img = Image.CreateFromData(result.GpuMapWidth, result.GpuMapHeight, false, Image.Format.Rg8, result.ProvinceIds);
                    UploadMapImage("province_ids", img);
                    result.ProvinceIds = null;
                }
                break;
            }
            case 3:
            {
                if (_packedLookups is not null && result.ProvinceIds is not null)
                {
                    using var provinceImg = Image.CreateFromData(result.GpuMapWidth, result.GpuMapHeight, false, Image.Format.Rg8, result.ProvinceIds);
                    UploadPackedIds(provinceImg);
                    result.ProvinceIds = null;
                }
                _globeMaterial.SetShaderParameter("id_coarse", (float)MapWidth / result.GpuMapWidth);
                if (result.IdBlockLayer is not null)
                {
                    using var blocks = Image.CreateFromData(result.IdBlockWidth, result.IdBlockHeight, false, Image.Format.R8, result.IdBlockLayer);
                    UploadMapImage("id_block_map", blocks);
                    _globeMaterial.SetShaderParameter("id_block_ready", 1f);
                    GD.Print($"[map] boundary marks ({result.IdBlockWidth}x{result.IdBlockHeight}): {100.0 * System.MemoryExtensions.Count(System.MemoryExtensions.AsSpan(result.IdBlockLayer), (byte)255) / result.IdBlockLayer.Length:0.0}% one province, {100.0 * System.MemoryExtensions.Count(System.MemoryExtensions.AsSpan(result.IdBlockLayer), (byte)128) / result.IdBlockLayer.Length:0.0}% one country");
                    result.IdBlockLayer = null;
                }
                WakeGlobeRendering();
                break;
            }
            case 4:
            {
                _crossoverHydrology = null;
                if (ReducedMap)
                {
                    result.HydrologyPixels = null;
                    result.RiverCentrePixels = null;
                    break;
                }
                using var img = Image.CreateFromData(result.GpuHydrologyWidth, result.GpuHydrologyHeight, false, Image.Format.R8, result.HydrologyPixels);
                _globeMaterial.SetShaderParameter("hydrology_map", ImageTexture.CreateFromImage(img));
                result.HydrologyPixels = null;
                if (result.RiverCentrePixels is { } centre)
                {
                    using var lines = Image.CreateFromData(result.RiverTextureWidth, result.RiverTextureHeight,
                        false, Image.Format.Rgba8, centre);
                    _globeMaterial.SetShaderParameter("river_centre_map", ImageTexture.CreateFromImage(lines));
                    _globeMaterial.SetShaderParameter("river_atlas_header_rows", result.RiverAtlasHeaderRows);
                    var riverSourceW = result.RiverAtlasHeaderRows > 0 ? MapWidth : result.RiverTextureWidth;
                    var riverSourceH = result.RiverAtlasHeaderRows > 0 ? MapHeight : result.RiverTextureHeight;
                    _globeMaterial.SetShaderParameter("river_source_size", new Vector2(riverSourceW, riverSourceH));
                    result.RiverCentrePixels = null;
                }
                WakeGlobeRendering();
                break;
            }
            case 5:
                ApplyTerrainPresentation(result.Provinces);
                break;
            default:
                _provinceTopology = result.Provinces;
                _paintedOwner = (ushort[])result.Provinces.ProvinceToNation.Clone();
                _labelOwner = (ushort[])result.Provinces.ProvinceToNation.Clone();
                TryStartGpuMapCompute(_provinceTopology, _plateShownOwners ?? _paintedOwner);
                result.Provinces.RememberAuthoredBorders();
                if (result.ProvinceRasterLoaded) GD.Print($"[dof] province data map loaded: {result.ProvinceSource}");
                else GD.PushWarning($"[dof] province data map fallback: {result.ProvinceSource}");
                GD.Print($"[dof] hydrology data source: {result.HydrologySource}");
                if (_campaign is { } initCampaign && initCampaign.TryEnterRead(250, true))
                {
                    try
                    {
                        BindArmyTopology();
                        ReconcileArmyMarkers(initCampaign);
                        BuildCountryLabels(result.LabelAnchors);
                        AdoptRegionLabelAnchors(result.RegionAnchors);
                        AdoptRiverAnchors(result.RiverAnchors);
                        result.RegionAnchors = null;
                        result.RiverAnchors = null;
                        BuildFrontPreview();
                        RefreshProvinceControllers();
                    }
                    finally { initCampaign.ExitRead(); }
                }
                else
                {
                    BindArmyTopology();
                    ReconcileArmyMarkers(_campaign);
                    BuildCountryLabels(result.LabelAnchors);
                    AdoptRegionLabelAnchors(result.RegionAnchors);
                    AdoptRiverAnchors(result.RiverAnchors);
                    result.RegionAnchors = null;
                    result.RiverAnchors = null;
                    BuildFrontPreview();
                    RefreshProvinceControllers();
                }
                _pendingMapResult = null;
                SourceEarthData.ReleaseDecodedGrids();
                Simulation.LakeRegions.ReleaseWaterCache();

                var gcWatch = System.Diagnostics.Stopwatch.StartNew();
                if (!OperatingSystem.IsAndroid() && !OperatingSystem.IsIOS())
                {
                    try
                    {
                        System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
                            System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                    }
                    catch (PlatformNotSupportedException)
                    {
                        GC.Collect();
                    }
                }
                else
                {
                    try { GC.Collect(2, GCCollectionMode.Forced, blocking: true); }
                    catch { GC.Collect(); }
                }
                gcWatch.Stop();
                var uploadMs = _mapUploadStartTicks > 0
                    ? (System.Diagnostics.Stopwatch.GetTimestamp() - _mapUploadStartTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency
                    : 0.0;
                GD.Print($"[dof-boot] gpu_upload_ms={uploadMs:F0} gc_ms={gcWatch.Elapsed.TotalMilliseconds:F0}");
                GD.Print($"[dof] map applied; managed heap {GC.GetTotalMemory(false) / (1024 * 1024):N0} MB");
                GD.Print($"[dof] tactical province topology ready: {_provinceTopology.ProvinceCount:N0} land provinces, " +
                         $"{_provinceTopology.RiverCrossingCount:N0} river crossings, {_riverAnchors.Count:N0} river labels");
                _lastSelectedRegionLive = int.MinValue;
                _lastSelectedRegionCampaign = null;
                _lastSelectedRegionMap = null;
                _mapApplied = true;
                break;
        }
    }
}
