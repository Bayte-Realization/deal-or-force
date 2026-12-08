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
    private bool _canV, _canH, _dragging;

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
            if (!ShouldStartDrag(x - _startX, y - _startY, _canV, _canH))
            {
                _lastX = x;
                _lastY = y;
                return default;
            }
            _dragging = true;
            var first = new Step(true, true, true, x - _startX, y - _startY);
            _lastX = x;
            _lastY = y;
            return first;
        }
        var step = new Step(true, false, false, x - _lastX, y - _lastY);
        _lastX = x;
        _lastY = y;
        return step;
    }

    /// <summary>The finger lifted: true when it was a scroll (the lift is not a click), false for a tap.</summary>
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
