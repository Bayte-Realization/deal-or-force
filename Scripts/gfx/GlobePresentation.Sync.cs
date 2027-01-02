// SPDX-License-Identifier: GPL-3.0-only
using System;
using Godot;
using DealOrForce.Simulation;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    // One coherent view of the world per frame. The main screen sometimes
    // lends us its read lock. Otherwise the globe acquires one in ProcessMapFrame.
    private void SyncFencedWorldVisuals(CampaignRenderSnapshot snap, Campaign fencedCampaign)
    {
        ServiceCounterFlags();
        var heavyUpload = PollPlateRepaint();
        SyncFogViewer(fencedCampaign, heavyUpload);
        var delta = TakeWorldDelta();
        SyncWorldEffects(fencedCampaign, delta, heavyUpload);
        KeepAllowedProjection();
        var world = _mapApplied ? fencedCampaign : null;
        bool mobile = IsMobileMap;
        var capitalMs = SyncCapitals(world);
        AdvanceVisualPhase(mobile, world, capitalMs);
        _sinceLastFencedSync = 0;
        var repaint = SyncControlAndFront(world);
        bool topology = !mobile && (repaint.Controllers || repaint.War);
        bool paused = snap is { Version: > 0 } ? snap.IsPaused : fencedCampaign?.IsPaused == true;
        var interval = MapOverlaySyncRules.CombatInterval(mobile, paused);
        SyncCombat(world, topology, interval);
        SyncRoutes(topology, interval);
        if (world is not null) SyncLabelAnchors(world, mobile, paused, heavyUpload);
        SyncRegionBadges(delta);
        if (fencedCampaign is not null) SyncMapPalette(repaint.Controllers || heavyUpload);
    }

    private void SyncRegionBadges(double delta)
    {
        if (RegionIconsWanted || _badgePendingRedraw || AnyRegionBadgeActive())
            using (new FrameSeams.Step("badges")) KeepRegionIcons(delta);
    }

    private static bool IsMobileMap => Platform.PlatformProfile.Current is { IsTouchPrimary: true } or { IsMobile: true };

    private void SyncFogViewer(Campaign campaign, bool uploaded)
    {
        var viewer = FogOfWarActive && campaign?.Player is { IsHuman: true } player ? player : null;
        var id = viewer?.Id ?? -1;
        if (_fogViewer != id)
        {
            _fogViewer = id;
            _lastMapModeDay = -100;
            _uploadedVisionRevision = -1;
        }
        var param = viewer?.MapIndex ?? -1;
        if (_cachedFogViewerParam != param)
        {
            _cachedFogViewerParam = param;
            _globeMaterial?.SetShaderParameter("fog_viewer", param);
        }
        UpdateFogTint();
        if (!_mapApplied || viewer is null) return;
        if (campaign.ProvinceMap is null) return;
        if (!uploaded || _uploadedVisionRevision < 0) UpdateFogVisibility();
    }

    private double TakeWorldDelta()
    {
        var step = Math.Min(_pendingWorldDelta, 0.25);
        _pendingWorldDelta = 0;
        _labelRefreshTimer += step;
        return step;
    }

    private void SyncWorldEffects(Campaign campaign, double delta, bool uploaded)
    {
        if (uploaded) RequestMapRedraw();
        bool frozen = WorldCurses.Frozen(campaign);
        _turboThrottledWeatherDelta += delta;
        if (!frozen) _turboThrottledPulseDelta += delta;
        if (_turboRenderThisFrame || uploaded)
        {
            var weather = Math.Min(_turboThrottledWeatherDelta, 0.25);
            var pulse = Math.Min(_turboThrottledPulseDelta, 0.25);
            _turboThrottledWeatherDelta = _turboThrottledPulseDelta = 0.0;
            using (new FrameSeams.Step("weather")) UpdateWeather(weather);
            using (new FrameSeams.Step("trade plan")) PlanTradeTraffic(frozen && delta > 0);
            using (new FrameSeams.Step("pulses")) UpdateEventPulses(pulse);
        }
        UpdateNuclearBlasts();
    }

    private double SyncCapitals(Campaign world)
    {
        if (world is null) return 0;
        if (_capitalRevision == world.CapitalRevision && _capitalDestroyedCount == world.DestroyedProvinces.Count) return 0;
        var started = Stopwatch.GetTimestamp();
        using (new FrameSeams.Step("capitals")) BuildCapitalMarkers(world);
        return Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    private bool _visualPhaseDeferred;

    private bool CanSplitCapitalFrame(Campaign world, double capitalMs)
    {
        if (world.IsPaused || Platform.PlatformProfile.Current?.IsAndroid != true) return false;
        if (_counterLayoutPending || NeedsUrgentFencedSync(fastSim: true)) return false;
        if (!CameraAtRestForPhase()) return false;
        var mode = SmoothTimePacer.ResolveMode(SettingsCatalog.Flag(SmoothTimePacer.LegacySettingId),
            SettingsCatalog.Chosen(SmoothTimePacer.ModeSettingId));
        return MapOverlaySyncRules.DeferAfterCapitals(world.Speed, mode, capitalMs, _visualPhaseDeferred);
    }

    private bool CameraAtRestForPhase() =>
        _turboThrottlingActive && !HandOnMap && !_isActivelyPanning && !_cameraTransformDirty &&
        _turboLastWakeProcessFrame != Engine.GetProcessFrames() && !(_flatMap ? FlatViewInMotion : GlobeViewInMotion);

    private void AdvanceVisualPhase(bool mobile, Campaign world, double capitalMs)
    {
        if (_visualClock < MapOverlaySyncRules.PhaseInterval(mobile)) return;
        // Phase zero also places the capital markers. Leave the other phases
        // and their accumulated time intact for the next successful world read.
        _visualPhaseDeferred = capitalMs > 0 && _visualPhase != 0 && CanSplitCapitalFrame(world, capitalMs);
        if (_visualPhaseDeferred) return;
        _visualClock = 0;
        var phase = _visualPhase;
        _visualPhase = (phase + 1) & 3;
        var step = Math.Min(_visualPhaseAccum[phase], 0.25);
        _visualPhaseAccum[phase] = 0.0;
        using var sample = new FrameSeams.Step(phase switch { 0 => "fleets", 1 => "counters", 2 => "cities", _ => "labels" });
        StepStaggeredVisualPhase(phase, step);
    }

    private (bool Controllers, bool War) SyncControlAndFront(Campaign fencedCampaign)
    {
        bool mapChanged = fencedCampaign is not null && _controlRevision != fencedCampaign.MapRevision;
        bool warChanged = fencedCampaign is not null && _frontWarRevision != fencedCampaign.WarRevision;
        if (mapChanged)
        {
            _controllerUploadTimer = 0;
            using (SimProfiler.Measure("f:map paint")) RefreshProvinceControllers();
        }
        // Painting the controller layer can itself invalidate the border mesh.
        if (fencedCampaign is not null && NeedsFrontPreview(fencedCampaign, warChanged))
        {
            _controllerUploadTimer = 0;
            _frontPreviewDeferred = false;
            using (SimProfiler.Measure("f:front preview")) BuildFrontPreviewCore();
            _frontRevision = fencedCampaign.MapRevision;
            _frontWarRevision = fencedCampaign.WarRevision;
        }
        if (IsInstanceValid(_frontPreview))
        {
            var showFront = MilitaryMarkersEnabled && _frontMesh.GetSurfaceCount() > 0;
            if (_frontPreview.Visible != showFront) _frontPreview.Visible = showFront;
        }
        return (mapChanged, warChanged);
    }

    private bool NeedsFrontPreview(Campaign campaign, bool warChanged) =>
        _frontGeometryDirty || warChanged || _frontPreviewDeferred || _frontRevision != campaign.MapRevision;

    private void SyncCombat(Campaign world, bool topology, double interval)
    {
        bool due = topology || _militaryVisualAccumulator >= interval;
        if (due && MilitaryMarkersEnabled && world is not null)
        {
            _militaryVisualAccumulator = 0;
            _lastCombatSyncHours = world.ElapsedHours;
            SyncCombatMarkers(world, topology);
            RequestMapRedraw();
        }
        if (IsInstanceValid(_battleRoot) && _battleRoot.Visible != MilitaryMarkersEnabled)
            _battleRoot.Visible = MilitaryMarkersEnabled;
    }

    private void SyncCombatMarkers(Campaign fencedCampaign, bool desktopTopologyMoved)
    {
        bool refresh = desktopTopologyMoved || !ArmySnapshotMatches(fencedCampaign);
        bool lockFree = _lastLockFreeArmyVersion > 0;
        if (lockFree)
        {
            if (refresh || _hydratedLockFreeArmyVersion != _lastLockFreeArmyVersion)
                using (new FrameSeams.Step("hydrate")) HydrateLockFreeMarkerStacks(fencedCampaign);
        }
        else if (refresh)
        {
            using (SimProfiler.Measure("f:army sync")) SyncArmyMarkers();
            using (SimProfiler.Measure("f:army look")) UpdateMilitaryPresentation(forceNow: desktopTopologyMoved);
        }
        if (desktopTopologyMoved)
        {
            RefreshArmyMarkerVisibility();
            InvalidateFlatCounterDensity();
        }
        if (lockFree || !refresh)
            using (new FrameSeams.Step("battles")) UpdateBattleMarkers(forceNow: false);
    }

    private bool ArmySnapshotMatches(Campaign world) =>
        _lastLockFreeArmyHours == world.ElapsedHours && _lastLockFreeArmyMapRev == world.MapRevision &&
        _lastLockFreeArmyFog == FogOfWarActive && _lastLockFreeArmyShownNation == ShownCountryId &&
        _lastLockFreeArmyFlat == _flatMap && _lastLockFreeArmySelectionHash == CurrentSelectedArmyHash();

    private void SyncRoutes(bool topology, double interval)
    {
        bool forced = _routeFingerprint == int.MinValue || topology;
        if (!forced && _routeVisualAccumulator < interval) return;
        _routeVisualAccumulator = 0;
        using var routeStep = new FrameSeams.Step("routes");
        using (SimProfiler.Measure("f:routes")) UpdateRoutePreview();
        using (SimProfiler.Measure("f:sealift")) UpdateSeaLiftPreview();
        using (SimProfiler.Measure("f:supply lines")) UpdateSupplyLines();
        using (SimProfiler.Measure("f:strait crossings")) UpdateStraitCrossings();
        RequestMapRedraw();
    }

    private void SyncLabelAnchors(Campaign world, bool mobile, bool paused, bool uploaded)
    {
        if (_labelTask is null && _deferredLabelAnchors is null)
        {
            if (_labelRevision == world.MapRevision) return;
            if (mobile && uploaded) return;
            if (!paused && _labelRefreshTimer < (mobile ? 0.45 : 0.25)) return;
            _labelRefreshTimer = 0;
        }
        using (new FrameSeams.Step("label place"))
        using (SimProfiler.Measure("f:label place")) RefreshCountryLabelPlacement();
    }

    private void SyncMapPalette(bool uploaded)
    {
        if (_mapMode is StrategicMapMode.Political or StrategicMapMode.Terrain or StrategicMapMode.Relief) return;
        if (!uploaded || _lastMapModeDay <= -100) UpdateMapModePaletteIfNeeded();
    }

    private void StepStaggeredVisualPhase(int phase, double step)
    {
        switch (phase)
        {
            case 0:
                SyncFleetsAndSupport(step);
                break;
            case 1:
                SyncCounterLayouts();
                break;
            case 2:
                UpdateCityLabels(step);
                if (CanRenderSettlements())
                    using (FrameSeams.Hud("settlement models")) UpdateSettlementModels(step);
                else if (SettlementBuildingCount > 0) HideSettlementModels();
                break;
            case 3:
                using (SimProfiler.Measure("f:labels"))
                {
                    UpdateCountryLabelVisibility(step);
                    UpdateRegionLabels(step);
                }
                break;
        }
    }

    private void SyncFleetsAndSupport(double step)
    {
        UpdateMarkerVisibility(_capitalRoot, _capitalMarkers, ViewDistance <= 13.8f && WorldLayers.On("capitals"), CityHorizon());
        if (MilitaryMarkersEnabled)
            using (SimProfiler.Measure("f:fleets")) UpdateFleetMarkers();
        UpdateMarkerVisibility(_fleetRoot, _fleetMarkers, MilitaryMarkersEnabled && (_flatMap || ViewDistance <= 13.5f),
            _flatMap ? 0f : GlobeRadius / Math.Max(GlobeRadius, _camera.GlobalPosition.Length()) + .002f);
        UpdateSupportPresentation(step);
    }

    private bool _counterLayoutPending;

    private void ApplyCounterLayoutChange()
    {
        if (_campaign is null)
        {
            UpdateCounterScale(force: true);
            WakeGlobeRendering();
            return;
        }
        // Resizing puts a support plate back at the geographical anchor. Move
        // the other plates and lay out its slot before presenting the new frame.
        // A busy writer leaves the request for the next regular fenced pass.
        _counterLayoutPending = true;
        if (!TryBeginActionRead(out var world, 0)) return;
        try { SyncCounterLayouts(); }
        finally { world.ExitRead(); }
    }

    private void SyncCounterLayouts()
    {
        var resized = _counterLayoutPending;
        _counterLayoutPending = false;
        using (SimProfiler.Measure("f:army vis"))
        {
            RefreshArmyMarkerVisibility();
            UpdateCounterScale(force: resized);
        }
        if (!MilitaryMarkersEnabled) return;
        if (_flatMap)
            using (SimProfiler.Measure("f:counter layout")) UpdateFlatCounterDensity();
        else
            using (SimProfiler.Measure("f:surface layout")) UpdateSurfaceCounterDensity();
        LayoutSupportCounters();
        if (resized) WakeGlobeRendering();
    }
}
