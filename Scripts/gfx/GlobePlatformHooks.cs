using System.Collections.Generic;
using DealOrForce.Platform;
using Godot;

namespace DealOrForce;

/// <summary>
/// Platform graphics tier propagation (DesktopHigh / MobileMedium / MobileLow) and
/// multi-touch camera hookup bridging <see cref="PlatformProfile"/> and <see cref="TouchCameraAdapter"/>
/// into <see cref="GlobePresentation"/> with strictly zero impact on desktop mouse/keyboard controls.
/// </summary>
public sealed partial class GlobePresentation
{
    private TouchCameraAdapter _touchAdapter;
    private float _cachedShaderQualityTier = -1f;

    /// <summary>Live multi-touch camera adapter (consumed by mobile Touch-Mode HUD controls).</summary>
    internal TouchCameraAdapter TouchAdapter => _touchAdapter;

    // The terrain shader stays in its mobile tier even on High. Districts use
    // separate, bounded geometry and remain off by default on a touch device.
    private bool CanRenderSettlements()
    {
        if (CurrentShaderQualityTier() < 0.5f) return true;
        return PlatformProfile.Current is { IsMobile: true, GraphicsQualityTier: PlatformGraphicsTier.MobileMedium }
            && _quality is { Order: 0, CityLabels: true } && CurrentShaderQualityTier() < 1.5f
            && _mapLookMode == Simulation.MapLook.RealisticValue
            && Simulation.SettingsCatalog.Flag("map_city_models");
    }

    /// <summary>
    /// Map the active platform and runtime quality profile to the uniform <c>quality_tier</c>
    /// contract shared by <c>globe_map.gdshader</c>, <c>CloudShader</c>, <c>MistShader</c>, and
    /// <c>AtmosphereShader</c>: <c>0 = DesktopHigh</c>, <c>1 = MobileMedium</c>, <c>2 = MobileLow</c>.
    /// </summary>
    private float CurrentShaderQualityTier()
    {
        var active = PlatformProfile.Current ?? PlatformProfile.DesktopDefault;
        var platformTier = active?.GraphicsQualityTier ?? PlatformGraphicsTier.DesktopHigh;
        if (platformTier == PlatformGraphicsTier.MobileLow) return 2f;
        if (platformTier == PlatformGraphicsTier.MobileMedium)
        {
            if (_quality is not null && (_quality.Order >= 2 || !_quality.MapSmoothing || _quality.RenderScale <= 0.65f))
                return 2f;
            return 1f;
        }
        if (_quality is not null)
        {
            if (_quality.Order >= 2 || !_quality.MapSmoothing || _quality.RenderScale <= 0.65f)
                return 2f;
            if (_quality.Order == 1 || _quality.RenderScale < 0.95f || !_quality.SunShadows)
                return 1f;
        }
        return 0f;
    }

    /// <summary>Push <c>quality_tier</c> once to all map/weather/atmosphere materials when it changes.</summary>
    private void ApplyShaderQualityTier(bool force = false)
    {
        var tier = CurrentShaderQualityTier();
        var compat = RenderingServer.GetCurrentRenderingMethod() == "gl_compatibility" ? 1f : 0f;
        if (!force && Mathf.IsEqualApprox(tier, _cachedShaderQualityTier)) return;
        WakeGlobeRendering();
        _cachedShaderQualityTier = tier;
        _globeMaterial?.SetShaderParameter("quality_tier", tier);
        _globeMaterial?.SetShaderParameter("compat_renderer", compat);
        if (IsInstanceValid(_atmosphereLayer) && _atmosphereLayer.MaterialOverride is ShaderMaterial atmo)
            atmo.SetShaderParameter("quality_tier", tier);
        ApplyWeatherQualityTier(tier);
        ApplyBattleVfxQualityTier(tier);
        ApplyTradeQualityTier(tier);
        ApplySupplyLineQualityTier(tier);
        ApplyEventPulseQualityTier(tier);
        ApplyCapitalAndUrbanQualityTier(tier);
    }

    private void CreateTouchCameraHooks()
    {
        var logicalH = Size.Y > 1f ? Size.Y : 1080f;
        var profile = GodotPlatformBridge.EnsureInitialized(logicalH);
        _touchAdapter = new TouchCameraAdapter(profile);
        _touchAdapter.ModeChanged += _ => CancelPendingMapSelection();
        _touchAdapter.PinchStarted += () =>
        {
            _flatGlide = Vector2.Zero;
            _orbitGlide = Vector2.Zero;
            _globeZoomAnchorActive = false;
            _flatZoomAnchorActive = false;
            CancelPendingMapSelection();
        };
        _touchAdapter.PanRequested += delta =>
        {
            _globeZoomAnchorActive = false;
            _flatZoomAnchorActive = false;
            DragCamera(delta, recordGlide: false);
        };
        _touchAdapter.ZoomRequested += (anchor, _, rawScale) =>
        {
            _flatGlide = Vector2.Zero;
            _orbitGlide = Vector2.Zero;
            if (_flatMap) PinchZoomFlatMapAt(anchor, rawScale);
            else PinchZoomGlobeAt(anchor, rawScale);
        };
        // Two-finger pinch must never orbit-drag lat/lon sideways on this 2-axis orbit rig
        // (there is no camera roll axis, so feeding twist/tilt into _yaw/_pitch drifts the globe).
        _touchAdapter.TapRequested += position => DispatchPrimaryClick(position, fromTouch: true);
        _touchAdapter.LongPressContextRequested += pos =>
        {
            if (PlanEraseMode || CountrySelectionOnly || !TryBeginPriorityActionRead(out var campaign, 120)) return;
            GlobePick commanded = default;
            var picked = false;
            try { picked = TryPick(pos, out commanded, updateSelection: false); }
            finally { campaign.ExitRead(); }
            if (picked) ProvinceCommanded?.Invoke(commanded);
        };
        _touchAdapter.BoxSelectUpdated += rect =>
        {
            _boxSelecting = true;
            _boxRegions = false;
            _paintBoxing = InPeacePaintMode && ProvincesBoxPainted is not null;
            _paintBoxClaims = PeaceTouchClaims;
            _dragging = false;
            _flatGlide = Vector2.Zero;
            _orbitGlide = Vector2.Zero;
            _boxStart = rect.Position;
            _boxCurrent = rect.End;
            QueueRedraw();
        };
        _touchAdapter.BoxSelectCompleted += rect =>
        {
            _boxSelecting = false;
            _boxRegions = false;
            _dragging = false;
            if (InPeacePaintMode && ProvincesBoxPainted is not null)
            {
                _boxStart = rect.Position;
                var claimed = CompletePeaceBox(rect.End);
                if (claimed is { Count: > 0 }) ProvincesBoxPainted?.Invoke(claimed, _paintBoxClaims);
            }
            else if (!CountrySelectionOnly)
            {
                _paintBoxing = false;
                DispatchBoxUnitSelection(rect);
            }
            QueueRedraw();
        };
        _touchAdapter.BoxSelectCanceled += () =>
        {
            _boxSelecting = false;
            _boxRegions = false;
            _paintBoxing = false;
            _dragging = false;
            QueueRedraw();
        };
    }

    private bool HandleTouchInput(InputEvent inputEvent)
    {
        if (inputEvent is InputEventScreenTouch or InputEventScreenDrag or InputEventMagnifyGesture or InputEventPanGesture)
            WakeGlobeRendering();
        return _touchAdapter is not null && _touchAdapter.TryHandleInput(inputEvent,
            allowTwoFingerPan: PeaceDrawingToolActive);
    }

    private void TickTouchCamera(double delta, bool blocked)
    {
        if (_touchAdapter is null) return;
        if (blocked || (PeaceDrawingToolActive && !IsVisibleInTree()))
        {
            if (PeaceDrawingToolActive && _touchPlanFingers.Count > 0) ResetPeaceTouchState();
            else _touchAdapter.Cancel();
        }
        else _touchAdapter.Tick(delta);
    }

    private bool TryDispatchPrimaryClick(Vector2 position, int timeoutMs, bool priority = false, PrimaryOrigin origin = default)
    {
        Simulation.Campaign campaign;
        if (priority ? !TryBeginPriorityActionRead(out campaign, timeoutMs) : !TryBeginActionRead(out campaign, timeoutMs))
            return false;
        // Materialize pick under read lock and invoke UI signals AFTER releasing the read fence
        // so UI click handlers that acquire write locks for ICampaignCommand never self-deadlock!
        // On a Frame-0 direct tap (!priority), keep RequestPriorityRead held from before ExitRead
        // across CountryPicked / signal dispatch so the background worker cannot grab the gate
        // before OpenNewShellMapSelection / ShowMapSelection refreshes its panel.
        var heldPriority = false;
        if (!priority)
        {
            campaign.AccessGate.RequestPriorityRead();
            heldPriority = true;
        }
        Simulation.Nation movement = null;
        GlobePick? pickedCountry = null;
        Simulation.LandBattle pickedBattle = null;
        IReadOnlyList<Simulation.Army> pickedStack = null;
        Simulation.Fleet pickedFleet = null;
        Simulation.SupportFormation pickedSupport = null;
        Simulation.ScenarioState pickedUnclaimed = null;
        int pickedUnclaimedProvince = -1;
        PrimaryMiss? miss = null;
        bool changedOwner = false;
        try
        {
            try
            {
                if (origin.Queued is { } pending && SelectionOwnerChanged(campaign, pending))
                    changedOwner = true;
                else if (!CountrySelectionOnly && _movementLayer is not null && _movementLayer.TryPickAt(position, out movement))
                { }
                else if (CountrySelectionOnly)
                {
                    if (TryPick(position, out var country)) pickedCountry = country;
                }
                else if (SupportRebaseArmed)
                {
                    // A strike target is being named in the long-range panel: the click is its.
                    if (TryPick(position, out var destination)) pickedCountry = destination;
                }
                else if (TryPickBattle(position, out pickedBattle)) { }
                else if (TryPickArmyStack(position, out pickedStack)) { }
                else if (TryPickFleet(position, out pickedFleet)) { }
                else if (TryPickSupport(position, out pickedSupport)) { }
                else if (TryPick(position, out var pick)) pickedCountry = pick;
                else if (TryPickUnclaimed(position, out pickedUnclaimed, out pickedUnclaimedProvince)) { }
                else miss = CheckPrimaryMiss(origin, position);
            }
            finally
            {
                campaign.ExitRead();
            }

            if (changedOwner) ShowSelectionNotice("map.pick.owner_changed");
            else if (movement is not null) MovementPicked?.Invoke(movement);
            else if (pickedCountry is { } country) CountryPicked?.Invoke(country with { PointerPosition = position });
            else if (pickedBattle is not null) BattlePicked?.Invoke(pickedBattle);
            else if (pickedStack is not null)
            {
                if (pickedStack.Count == 1) ArmyPicked?.Invoke(pickedStack[0]);
                else if (pickedStack.Count > 1) ArmiesBoxPicked?.Invoke(pickedStack);
            }
            else if (pickedFleet is not null) FleetPicked?.Invoke(pickedFleet);
            else if (pickedSupport is not null) SupportPicked?.Invoke(pickedSupport);
            else if (pickedUnclaimed is not null) UnclaimedPicked?.Invoke(pickedUnclaimed, pickedUnclaimedProvince);
            else if (miss.HasValue) FinishPrimaryMiss(miss.Value);
            return true;
        }
        finally
        {
            if (heldPriority) campaign.AccessGate.ClearPriorityRead();
        }
    }
}
