using System;
using Godot;

namespace DealOrForce;

/// <summary>
/// How often a map nobody touches is drawn, and how its canvas is asked for the next picture.
/// The cadence that uses these is <c>StepTurboSimCadence</c>; the phone measurements behind them are
/// section 7 of docs/AUDIT_0_8_8_2026_11_28_RU.md.
/// </summary>
public sealed partial class GlobePresentation
{
    // How long an untouched map may wait for its next redraw, learned from the frames it costs.
    private double _idleRedrawIntervalSeconds = TurboSimRedrawIntervalSeconds;
    internal ulong MapRedrawsRequested { get; private set; }

    /// <summary>
    /// How often a map nobody touches is redrawn: as often as thirty times a second where the machine
    /// carries it, and never so rarely that a running world reads as a still. Nothing that moves by
    /// itself on the map needs more than this; a finger, a camera move or a selection draws at once.
    /// </summary>
    internal static void IdleRedrawBounds(bool simPaused, bool fastSim, out double min, out double max)
    {
        min = simPaused ? 0.1 : TurboSimRedrawIntervalSeconds;
        max = simPaused ? 0.25 : fastSim ? 0.2 : 0.125;
    }

    /// <summary>
    /// One frame of evidence for <see cref="IdleRedrawBounds"/>. A frame past forty milliseconds - the
    /// thirty-a-second target with a fifth to spare, so a 30 FPS limit is not taken for slowness -
    /// lengthens the wait, any other shortens it, and the wait settles where about one frame in
    /// fifteen is slow. A picture that takes 80 ms is then drawn a few times a second and the
    /// interface stays smooth, instead of every frame taking 80 ms.
    /// </summary>
    internal static double NextIdleRedrawInterval(double current, double frameSeconds, double min, double max)
    {
        if (!double.IsFinite(current) || current <= 0.0) current = min;
        if (double.IsFinite(frameSeconds) && frameSeconds > 0.0)
            current *= frameSeconds > 0.040 ? 1.08 : 0.995;
        return Math.Clamp(current, min, max);
    }

    /// <summary>The wait for this frame; only frames of a map already on the cadence say what it costs.</summary>
    private double StepIdleRedrawInterval(double delta, bool fastSim)
    {
        var snap = CurrentRenderSnapshot();
        var simPaused = snap is { Version: > 0 } ? snap.IsPaused : (_campaign?.IsPaused ?? true);
        IdleRedrawBounds(simPaused, fastSim, out var min, out var max);
        // A deliberate 20 fps setting has a 50 ms interval. It is not a missed
        // 30 fps deadline. Still react when frames exceed the selected budget.
        var measured = _turboThrottlingActive ? delta : 0.0;
        if (measured > .04 && Engine.MaxFps is > 0 and < 30 &&
            Platform.PlatformProfile.Current?.IsTouchPrimary == true && measured <= 1.2 / Engine.MaxFps)
            measured = 0;
        return _idleRedrawIntervalSeconds = NextIdleRedrawInterval(
            _idleRedrawIntervalSeconds, measured, min, max);
    }

    /// <summary>
    /// Whether the canvas's draw mode has to be written. The engine turns the canvas off by itself
    /// after one <c>Once</c> frame, and the node's property goes on saying <c>Once</c>; comparing with
    /// the property therefore never armed a second redraw in a row, and under a 30 FPS limit (or on a
    /// phone slower than that) the map stood still at speed 7-8 until it was touched.
    /// </summary>
    internal static bool MustWriteViewportMode(SubViewport.UpdateMode current, SubViewport.UpdateMode target) =>
        target == SubViewport.UpdateMode.Once || current != target;

    /// <summary>
    /// Something on the map changed because the world moved, not because the player did anything.
    /// A map drawn every frame shows it with this one; a map on the idle cadence shows it with the
    /// next redraw, a quarter of a second away at most. At the top speeds the world changes in every
    /// frame, so waking for each change would be drawing every frame again.
    /// </summary>
    private void RequestMapRedraw()
    {
        if (!_turboThrottlingActive) WakeGlobeRendering();
    }

    private readonly MotionRenderScale _motionScale = new();
    private float _restRenderScale = 1f;

    /// <summary>
    /// Fewer pixels while the camera moves, on a machine that drops its frames with all of them
    /// (<see cref="MotionRenderScale"/>). Called before the cadence remembers where the camera stands.
    /// </summary>
    private void UpdateMotionScale(double delta)
    {
        var moved = _mapApplied && !_externalViewportPaused && IsTurboSimEligiblePlatform() &&
            (_cameraTransformDirty || _flatMap != _turboObsFlatMap ||
             MathF.Abs(_yaw - _turboObsYaw) > 1e-5f || MathF.Abs(_pitch - _turboObsPitch) > 1e-5f ||
             MathF.Abs(_distance - _turboObsDistance) > 1e-4f ||
             MathF.Abs(_flatX - _turboObsFlatX) > 1e-5f || MathF.Abs(_flatY - _turboObsFlatY) > 1e-5f ||
             MathF.Abs(_flatZoom - _turboObsFlatZoom) > 1e-4f);
        _motionScale.Rest = _restRenderScale;
        _motionScale.Frame(moved, delta);
        ApplyRenderScale();
    }

    private void ApplyRenderScale()
    {
        if (!IsInstanceValid(_picture) || _mapOutputSize.X < 1) return;
        var scale = _mapScaling == "driver" ? 1f :
            _keepMotionDetail ? _baseRestRenderScale : MathF.Min(_restRenderScale, _motionScale.Cap);
        if (MathF.Abs(_appliedMapScale - scale) <= 0.0005f) return;
        ApplyMapScaling(scale);
        // The shader measures its lines in pixels of the picture it draws. Tell it how many of the resting
        // ones each stands for, or every frontier grows thicker the moment the camera moves.
        _globeMaterial?.SetShaderParameter("pixel_share", Math.Clamp(scale / MathF.Max(_baseRestRenderScale, 0.05f), 0.25f, 1f));
        WakeGlobeRendering();
    }

    /// <summary>
    /// What a phone's map is multisampled with. A choice made by name is kept; Automatic (what a new
    /// phone has) is off on GLES, where resolving it stalls the tile memory, and on weak tiers.
    /// </summary>
    internal static Viewport.Msaa ResolveMobileMsaa(
        string chosen, string renderingMethod, string adapterName, float shaderQualityTier, float renderScale)
    {
        chosen = (chosen ?? "").Trim().ToLowerInvariant();
        if (chosen is "off" or "0" or "none")
            return Viewport.Msaa.Disabled;
        if (chosen is "2x" or "4x" or "8x")
            return Viewport.Msaa.Msaa2X;
        if (renderingMethod == "gl_compatibility")
            return Viewport.Msaa.Disabled;
        var adapter = (adapterName ?? "").ToLowerInvariant();
        if (adapter.Contains("angle", StringComparison.Ordinal) ||
            adapter.Contains("swiftshader", StringComparison.Ordinal) ||
            adapter.Contains("llvmpipe", StringComparison.Ordinal) ||
            adapter.Contains("bluestacks", StringComparison.Ordinal))
            return Viewport.Msaa.Disabled;
        return shaderQualityTier >= 0.5f || renderScale < 0.99f
            ? Viewport.Msaa.Disabled
            : Viewport.Msaa.Msaa2X;
    }
}
