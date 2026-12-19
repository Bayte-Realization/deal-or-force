using System;
using System.Collections.Generic;
using DealOrForce.Platform;
using Godot;

namespace DealOrForce;

/// <summary>
/// Unified PC (LMB + RMB click/drag) and Android (1-finger tap/drag with seamless 2-finger pinch zoom)
/// battle-plan drawing, painting, and plan-erasing input pipeline for <see cref="GlobePresentation"/>.
/// </summary>
public sealed partial class GlobePresentation
{
    private const float MouseBorderDragThresholdPx = 10f;
    private const float TouchPlanDragThresholdPx = 16f;
    private const float TouchPlanEraseRadiusPx = 28f;
    private const float DesktopPlanEraseRadiusPx = 14f;

    public event Action BorderStrokeCanceled;

    private bool _borderPressed;
    private MouseButton _borderButton;
    private bool _borderDragStarted;
    private Vector2 _borderPressPos;
    private GlobePick _borderPressPick;
    private bool _borderPressHasPick;
    private bool _borderPressAlt;
    private bool _borderPressShift;

    private readonly Dictionary<int, Vector2> _touchPlanFingers = new();
    private int _touchPlanFingerId = -1;
    private bool _touchPlanActive;
    private bool _touchPlanDragging;
    private Vector2 _touchPlanStartPos;
    private GlobePick _touchPlanStartPick;
    private bool _touchPlanHasStartPick;
    private TouchTapMode? _savedTouchModeForPlan;
    private bool _peaceTwoFingerTracking;
    private int _peaceFingerA = -1;
    private int _peaceFingerB = -1;
    private Vector2 _prevPeaceA;
    private Vector2 _prevPeaceB;
    private Vector2 _prevPeaceMid;
    private float _prevPeaceSpan;

    private bool InPeacePaintMode => PaintMode && !BorderPaintMode && !PlanEraseMode;
    private bool PeaceTouchPanActive => InPeacePaintMode && (PaintPanMode || _touchAdapter?.ActiveMode == TouchTapMode.Pan);
    private bool PeaceTouchBoxActive => InPeacePaintMode && (PaintBoxMode || (_touchAdapter?.ActiveMode == TouchTapMode.BoxSelect && ProvincesBoxPainted is not null));
    private bool PeaceTouchClaims => !InPeacePaintMode || _touchAdapter?.ActiveMode != TouchTapMode.Order;

    /// <summary>Clears any in-flight touch peace stroke/box/two-finger pan tracking when switching conference tools.</summary>
    public void ResetPeaceTouchState()
    {
        CancelInProgressTouchPlanStroke();
        _touchPlanFingers.Clear();
        _peaceTwoFingerTracking = false;
        _peaceFingerA = -1;
        _peaceFingerB = -1;
        _touchAdapter?.Cancel();
        WakeGlobeRendering();
    }

    /// <summary>
    /// Resets transient drawing pointers and suspends/restores single-finger camera pan while
    /// a battle-plan tool (Front Line, Offensive Line, Defensive Line, Area Defence, or Eraser) is armed.
    /// </summary>
    public void SetBattlePlanToolActive(bool active)
    {
        _borderPressed = false;
        _borderPainting = false;
        _borderDragStarted = false;
        _borderPressHasPick = false;
        _borderHoverProvince = -1;
        _touchPlanActive = false;
        _touchPlanDragging = false;
        _touchPlanFingerId = -1;
        _touchPlanHasStartPick = false;
        _touchPlanFingers.Clear();
        _painting = false;
        _lastPaintedProvince = -1;
        if (active)
        {
            if (_touchAdapter is not null && _savedTouchModeForPlan is null)
                _savedTouchModeForPlan = _touchAdapter.ActiveMode;
            _touchAdapter?.Cancel();
            CancelPendingMapSelection();
        }
        else if (_savedTouchModeForPlan is { } restored)
        {
            _savedTouchModeForPlan = null;
            _touchAdapter?.SetTapMode(restored);
        }
        WakeGlobeRendering();
    }

    private bool HandleAnyTouchInput(InputEvent inputEvent) =>
        TryHandlePlanTouchInput(inputEvent) || HandleTouchInput(inputEvent);

    /// <summary>
    /// Handles raw touch events BEFORE <see cref="TouchCameraAdapter"/> whenever a battle-plan
    /// drawing, area-paint, or plan-erase tool is active. Single finger draws/taps the plan;
    /// adding a second finger cancels the stroke cleanly and hands off to 2-finger pinch zoom.
    /// </summary>
    private bool TryHandlePlanTouchInput(InputEvent inputEvent)
    {
        if (!PlanEraseMode && !BorderPaintMode && !PaintMode)
            return false;

        if (inputEvent is InputEventScreenTouch touch)
        {
            WakeGlobeRendering();
            if (touch.Canceled)
            {
                _touchPlanFingers.Remove(touch.Index);
                if (_touchPlanFingers.Count < 2) _peaceTwoFingerTracking = false;
                CancelInProgressTouchPlanStroke();
                return true;
            }
            if (touch.Pressed)
                return HandleTouchPlanDown(touch);
            return HandleTouchPlanUp(touch);
        }

        if (inputEvent is InputEventScreenDrag drag)
        {
            WakeGlobeRendering();
            if (PeaceTouchPanActive && !_touchPlanActive && !_paintBoxing && _touchPlanFingers.Count == 0)
                return false;
            _touchPlanFingers[drag.Index] = drag.Position;
            if (_touchPlanFingers.Count == 2 && InPeacePaintMode)
            {
                UpdatePeaceTwoFingerPan(drag.Index, drag.Position);
                return false;
            }
            if (_touchPlanFingers.Count >= 2 || !_touchPlanActive || drag.Index != _touchPlanFingerId)
                return false;
            return HandleTouchPlanDrag(drag);
        }

        return false;
    }

    private void BeginPeaceTwoFingerPan()
    {
        _peaceTwoFingerTracking = false;
        if (!InPeacePaintMode || _touchPlanFingers.Count != 2) return;
        using var it = _touchPlanFingers.GetEnumerator();
        if (!it.MoveNext()) return;
        _peaceFingerA = it.Current.Key;
        _prevPeaceA = it.Current.Value;
        if (!it.MoveNext()) return;
        _peaceFingerB = it.Current.Key;
        _prevPeaceB = it.Current.Value;
        _prevPeaceMid = (_prevPeaceA + _prevPeaceB) * 0.5f;
        _prevPeaceSpan = _prevPeaceA.DistanceTo(_prevPeaceB);
        _peaceTwoFingerTracking = true;
    }

    private void UpdatePeaceTwoFingerPan(int dragIndex, Vector2 dragPos)
    {
        if (!_peaceTwoFingerTracking)
        {
            BeginPeaceTwoFingerPan();
            return;
        }
        if (dragIndex != _peaceFingerA && dragIndex != _peaceFingerB) return;
        var curA = dragIndex == _peaceFingerA ? dragPos : _prevPeaceA;
        var curB = dragIndex == _peaceFingerB ? dragPos : _prevPeaceB;
        var dA = curA - _prevPeaceA;
        var dB = curB - _prevPeaceB;
        var curMid = (curA + curB) * 0.5f;
        var curSpan = curA.DistanceTo(curB);
        var midDelta = curMid - _prevPeaceMid;
        var spanRatio = _prevPeaceSpan > 1e-3f ? MathF.Abs(curSpan / _prevPeaceSpan - 1f) : 1f;
        // Parallel 2-finger movement pans smoothly even while Brush or Frame stays armed;
        // pinching/spreading hands off purely to TouchCameraAdapter zoom without drifting.
        if (_prevPeaceSpan >= 24f && dA.Dot(dB) > 0f && spanRatio < 0.045f && midDelta.LengthSquared() > 0.25f)
        {
            _globeZoomAnchorActive = false;
            _flatZoomAnchorActive = false;
            _flatGlide = Vector2.Zero;
            _orbitGlide = Vector2.Zero;
            DragCamera(midDelta, recordGlide: false);
        }
        _prevPeaceA = curA;
        _prevPeaceB = curB;
        _prevPeaceMid = curMid;
        _prevPeaceSpan = curSpan;
    }

    private bool HandleTouchPlanDown(InputEventScreenTouch touch)
    {
        if (PeaceTouchPanActive && !_touchPlanActive && !_paintBoxing && _touchPlanFingers.Count == 0)
            return false;

        _touchPlanFingers[touch.Index] = touch.Position;
        if (_touchPlanFingers.Count >= 2)
        {
            var firstId = -1;
            var firstPos = Vector2.Zero;
            foreach (var (id, pos) in _touchPlanFingers)
            {
                if (id != touch.Index) { firstId = id; firstPos = pos; break; }
            }
            CancelInProgressTouchPlanStroke();
            BeginPeaceTwoFingerPan();
            if (firstId >= 0 && _touchAdapter is not null && _touchAdapter.ActiveFingerCount == 0)
            {
                var synthetic = new InputEventScreenTouch { Index = firstId, Pressed = true, Position = firstPos };
                _touchAdapter.TryHandleInput(synthetic);
            }
            return false;
        }

        if (_touchAdapter is { IsTouchActive: true })
            return false;

        _touchAdapter?.Cancel();
        _touchPlanFingerId = touch.Index;
        _touchPlanStartPos = touch.Position;
        _touchPlanDragging = false;
        _touchPlanActive = true;
        _touchPlanHasStartPick = false;

        if (PlanEraseMode) return true;
        if (PaintMode)
        {
            var claiming = PeaceTouchClaims;
            if (PeaceTouchBoxActive)
            {
                _paintBoxing = true;
                _paintBoxClaims = claiming;
                _boxSelecting = true;
                _boxRegions = false;
                _boxStart = touch.Position;
                _boxCurrent = touch.Position;
                _dragging = false;
                QueueRedraw();
                return true;
            }
            _painting = true;
            _paintingClaims = claiming;
            _lastPaintedProvince = -1;
            Paint(touch.Position);
            return true;
        }

        var picked = TryPickForPlan(touch.Position, 150, out var pick);
        _touchPlanHasStartPick = picked;
        _touchPlanStartPick = pick;
        if (ObjectivePaintMode)
        {
            _touchPlanDragging = true;
            _borderPainting = true;
            if (picked) BorderStrokeStarted?.Invoke(pick, false, false, false);
        }
        else if (picked)
        {
            BorderHovered?.Invoke(pick);
        }
        return true;
    }

    private bool HandleTouchPlanDrag(InputEventScreenDrag drag)
    {
        if (PlanEraseMode) return true;
        if (PaintMode)
        {
            if (_paintBoxing)
            {
                _boxCurrent = drag.Position;
                QueueRedraw();
                return true;
            }
            Paint(drag.Position);
            return true;
        }

        var picked = TryPickForPlan(drag.Position, 35, out var pick);
        if (!ObjectivePaintMode && !_touchPlanDragging)
        {
            if (drag.Position.DistanceTo(_touchPlanStartPos) >= TouchPlanDragThresholdPx)
            {
                _touchPlanDragging = true;
                _borderPainting = true;
                if (_touchPlanHasStartPick) BorderStrokeStarted?.Invoke(_touchPlanStartPick, false, false, false);
                else if (picked) BorderStrokeStarted?.Invoke(pick, false, false, false);
                if (picked) BorderStrokeMoved?.Invoke(pick);
            }
            else if (picked)
            {
                BorderHovered?.Invoke(pick);
            }
            return true;
        }

        if (picked)
        {
            if (!_touchPlanHasStartPick)
            {
                _touchPlanHasStartPick = true;
                _touchPlanStartPick = pick;
                BorderStrokeStarted?.Invoke(pick, false, false, false);
            }
            BorderStrokeMoved?.Invoke(pick);
        }
        return true;
    }

    private bool HandleTouchPlanUp(InputEventScreenTouch touch)
    {
        _touchPlanFingers.Remove(touch.Index);
        if (_touchPlanFingers.Count < 2) _peaceTwoFingerTracking = false;
        if (!_touchPlanActive || touch.Index != _touchPlanFingerId)
            return false;

        _touchPlanActive = false;
        _touchPlanFingerId = -1;

        if (PlanEraseMode)
        {
            if (touch.Position.DistanceTo(_touchPlanStartPos) < TouchPlanDragThresholdPx)
                TryErasePlanAt(touch.Position, TouchPlanEraseRadiusPx);
            return true;
        }

        if (PaintMode)
        {
            if (_paintBoxing)
            {
                var claimed = CompletePeaceBox(touch.Position);
                if (claimed is { Count: > 0 }) ProvincesBoxPainted?.Invoke(claimed, _paintBoxClaims);
                QueueRedraw();
                return true;
            }
            _painting = false;
            _lastPaintedProvince = -1;
            return true;
        }

        _borderPainting = false;
        if (!ObjectivePaintMode && !_touchPlanDragging)
        {
            var hasPick = _touchPlanHasStartPick;
            var pick = _touchPlanStartPick;
            if (!hasPick) hasPick = TryPickForPlan(touch.Position, 150, out pick);
            if (hasPick) BorderStrokeStarted?.Invoke(pick, true, false, false);
            BorderStrokeFinished?.Invoke();
        }
        else
        {
            BorderStrokeFinished?.Invoke();
        }
        _touchPlanDragging = false;
        _touchPlanHasStartPick = false;
        return true;
    }

    private List<int> CompletePeaceBox(Vector2 endPos)
    {
        _boxCurrent = endPos;
        _paintBoxing = false;
        _boxSelecting = false;
        _boxRegions = false;
        var area = RectFromPoints(_boxStart, _boxCurrent);
        List<int> claimed = null;
        if (TryBeginActionRead(out var campaign, 150))
        {
            try
            {
                claimed = area.Size.Length() >= TouchPlanDragThresholdPx ? ProvincesInScreenRect(area) : new List<int>();
                if (claimed.Count == 0 && TryPick(endPos, out var single, updateSelection: false) && single.ProvinceId > 0)
                    claimed.Add(single.ProvinceId);
            }
            finally { campaign.ExitRead(); }
        }
        return claimed;
    }

    private void CancelInProgressTouchPlanStroke()
    {
        var hadStroke = _touchPlanActive || _borderPainting || _painting;
        var hadBox = _paintBoxing || _boxSelecting;
        _touchPlanActive = false;
        _touchPlanDragging = false;
        _touchPlanFingerId = -1;
        _touchPlanHasStartPick = false;
        _borderPainting = false;
        _painting = false;
        _paintBoxing = false;
        _boxSelecting = false;
        _boxRegions = false;
        _lastPaintedProvince = -1;
        if (hadBox) QueueRedraw();
        if (hadStroke && BorderPaintMode)
            BorderStrokeCanceled?.Invoke();
    }

    /// <summary>
    /// PC mouse input for border fronts, offensive objectives, and fallback lines:
    /// accepts BOTH LMB and RMB (click for whole border on Front Line; drag for border stretch,
    /// offensive objective, or defensive fallback line), while keeping MMB pan and wheel zoom.
    /// </summary>
    private bool HandleBattlePlanMouseInput(InputEvent input)
    {
        if (input is InputEventMouseButton button && button.ButtonIndex is MouseButton.Left or MouseButton.Right)
            return HandleBattlePlanMouseButton(button);

        if (input is InputEventMouseMotion motion && _borderPressed && _borderPainting)
            return HandleBattlePlanMouseMotion(motion);

        if (input is InputEventMouseMotion hover && !_dragging && !_borderPressed && BorderHovered is not null &&
            _campaign is { } hoverCampaign && hoverCampaign.TryEnterRead(0, true))
        {
            GlobePick under = default;
            var picked = false;
            try { picked = TryPick(hover.Position, out under, updateSelection: false); }
            finally { hoverCampaign.ExitRead(); }
            if (picked && under.ProvinceId != _borderHoverProvince)
            {
                _borderHoverProvince = under.ProvinceId;
                BorderHovered.Invoke(under);
                WakeGlobeRendering();
            }
        }

        if (input is InputEventMouseButton middle && middle.ButtonIndex == MouseButton.Middle)
        {
            if (middle.Pressed) BeginCameraDrag(middle.Position, middle.ButtonIndex);
            else _dragging = false;
            AcceptEvent();
            return true;
        }
        return false;
    }

    private bool HandleBattlePlanMouseButton(InputEventMouseButton button)
    {
        if (button.Pressed)
        {
            var picked = TryPickForPlan(button.Position, 150, out var pick);
            _borderPressed = true;
            _borderButton = button.ButtonIndex;
            _borderPressPos = button.Position;
            _borderPressPick = pick;
            _borderPressHasPick = picked;
            _borderPressAlt = button.AltPressed;
            _borderPressShift = button.ShiftPressed;
            _borderPainting = true;
            _borderDragStarted = ObjectivePaintMode;
            if (ObjectivePaintMode && picked)
                BorderStrokeStarted?.Invoke(pick, false, button.AltPressed, button.ShiftPressed);
            WakeGlobeRendering();
        }
        else if (_borderPressed && button.ButtonIndex == _borderButton)
        {
            _borderPressed = false;
            _borderPainting = false;
            if (!ObjectivePaintMode && !_borderDragStarted)
            {
                var hasPick = _borderPressHasPick;
                var pick = _borderPressPick;
                if (!hasPick) hasPick = TryPickForPlan(button.Position, 150, out pick);
                if (hasPick) BorderStrokeStarted?.Invoke(pick, true, _borderPressAlt, _borderPressShift);
                BorderStrokeFinished?.Invoke();
            }
            else
            {
                BorderStrokeFinished?.Invoke();
            }
            _borderDragStarted = false;
            _borderPressHasPick = false;
            WakeGlobeRendering();
        }
        AcceptEvent();
        return true;
    }

    private bool HandleBattlePlanMouseMotion(InputEventMouseMotion motion)
    {
        var picked = TryPickForPlan(motion.Position, 25, out var pick);
        if (!ObjectivePaintMode && !_borderDragStarted)
        {
            if (motion.Position.DistanceTo(_borderPressPos) >= MouseBorderDragThresholdPx)
            {
                _borderDragStarted = true;
                if (_borderPressHasPick)
                    BorderStrokeStarted?.Invoke(_borderPressPick, false, _borderPressAlt, _borderPressShift);
                else if (picked)
                    BorderStrokeStarted?.Invoke(pick, false, _borderPressAlt, _borderPressShift);
                if (picked) BorderStrokeMoved?.Invoke(pick);
                WakeGlobeRendering();
            }
            AcceptEvent();
            return true;
        }

        if (picked)
        {
            if (!_borderPressHasPick)
            {
                _borderPressHasPick = true;
                _borderPressPick = pick;
                BorderStrokeStarted?.Invoke(pick, false, _borderPressAlt, _borderPressShift);
            }
            BorderStrokeMoved?.Invoke(pick);
            WakeGlobeRendering();
        }
        AcceptEvent();
        return true;
    }

    private bool TryPickForPlan(Vector2 pixel, int timeoutMs, out GlobePick pick)
    {
        pick = default;
        if (!TryBeginPriorityActionRead(out var c, timeoutMs))
            return false;
        try { return TryPick(pixel, out pick, updateSelection: false); }
        finally { c.ExitRead(); }
    }

    private void TryErasePlanAt(Vector2 pixel, float hitRadiusPx)
    {
        if (!TryBeginPriorityActionRead(out var eraseCampaign, 150)) return;
        int lineId = -1;
        bool objectiveOnly = false;
        bool hit;
        try { hit = TryPickPlan(pixel, out lineId, out objectiveOnly, hitRadiusPx); }
        finally { eraseCampaign.ExitRead(); }
        if (hit)
        {
            PlanEraseRequested?.Invoke(lineId, objectiveOnly);
            WakeGlobeRendering();
        }
    }
}
