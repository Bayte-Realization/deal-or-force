using System;

namespace DealOrForce;

/// <summary>
/// The decisions of a finger scrolling a list, with no engine in them: when a touch that started on a child button turns
/// into a scroll, how far the list moves, and when the button must be let go of so the lift does not press it. The
/// <c>TouchScrollController</c> feeds it the touch events and applies what it says to the real
/// <c>ScrollContainer</c>; the tests feed it the same events without an engine.
/// </summary>
public sealed class TouchScrollModel
{
    public const float DragThresholdPx = 12f;

    /// <summary>What one drag event asks for.</summary>
    public readonly record struct Step(bool Handled, bool StartedScrolling, bool CancelButton, float FingerDx, float FingerDy);

    private int _finger = -1;
    private float _startX, _startY, _lastX, _lastY;
    private bool _canV, _canH, _dragging, _buttonCancelled;

    public bool Active => _finger >= 0;
    public bool Dragging => _dragging;
    public int Finger => _finger;

    /// <summary>A finger went down on something inside a list that can scroll on these axes.</summary>
    public void Begin(int finger, float x, float y, bool canScrollV, bool canScrollH)
    {
        _finger = finger;
        _startX = _lastX = x;
        _startY = _lastY = y;
        _canV = canScrollV;
        _canH = canScrollH;
        _buttonCancelled = false;
        _dragging = false;
    }

    public void Cancel()
    {
        _finger = -1;
        _dragging = false;
        _canV = _canH = false;
    }

    /// <summary>The finger moved. Before the threshold nothing happens (a tap may still be a tap); at it the whole
    /// distance since the touch is scrolled at once and the button under the finger is cancelled; after it, each step.</summary>
    public Step Drag(int finger, float x, float y)
    {
        if (finger != _finger) return default;
        if (!_dragging)
        {
            var dx = x - _startX;
            var dy = y - _startY;
            // A sideways swipe across a vertical list is not a tap either.
            // Reject the click once, but leave the unused axis to other controls.
            var cancel = !_buttonCancelled && (_canV || _canH) &&
                         dx * dx + dy * dy >= DragThresholdPx * DragThresholdPx;
            _buttonCancelled |= cancel;
            if (!ShouldStartDrag(dx, dy, _canV, _canH))
                return new Step(false, false, cancel, 0f, 0f);
            _dragging = true;
            var first = new Step(true, true, cancel, dx, dy);
            _lastX = x;
            _lastY = y;
            return first;
        }
        var step = new Step(true, false, false, x - _lastX, y - _lastY);
        _lastX = x;
        _lastY = y;
        return step;
    }

    /// <summary>The finger lifted: true if the list scrolled. A perpendicular swipe can cancel a button without scrolling.</summary>
    public bool End(int finger)
    {
        if (finger != _finger) return false;
        var wasDragging = _dragging;
        Cancel();
        return wasDragging;
    }

    public static bool ShouldStartDrag(float dx, float dy, bool canScrollV, bool canScrollH, float thresholdPx = DragThresholdPx)
    {
        if (!canScrollV && !canScrollH) return false;
        if (dx * dx + dy * dy < thresholdPx * thresholdPx) return false;
        var absX = MathF.Abs(dx);
        var absY = MathF.Abs(dy);
        if (canScrollV && canScrollH) return true;
        if (canScrollV) return absY >= absX * 0.45f;
        return absX >= absY * 0.45f;
    }

    public static int ClampScrollValue(double current, double delta, double maxValue, double page)
    {
        var maxScroll = Math.Max(0.0, maxValue - page);
        return (int)Math.Round(Math.Clamp(current + delta, 0.0, maxScroll));
    }
}
