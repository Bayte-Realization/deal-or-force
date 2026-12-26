using System;
using Godot;

namespace DealOrForce;

/// <summary>
/// Global touch-drag scroll controller for Godot 4 <see cref="ScrollContainer"/>s.
///
/// On Android, child <see cref="Button"/> and <see cref="PanelContainer"/> nodes (whose default
/// <see cref="Control.MouseFilterEnum"/> is <c>Stop</c>) swallow <see cref="InputEventScreenDrag"/>
/// before it can bubble to the enclosing <see cref="ScrollContainer"/>. This lightweight controller
/// intercepts single-finger drags that start inside any visible scrollable <see cref="ScrollContainer"/>,
/// scrolls vertical and/or horizontal axes with sub-pixel accumulation and gentle inertial coasting,
/// cancels any pressed child <see cref="BaseButton"/> once the drag threshold is crossed so scrolling
/// never triggers accidental clicks, and swallows synthetic touch-emulated mouse events during and
/// immediately after the drag so the globe camera underneath never moves.
/// </summary>
public sealed partial class TouchScrollController : Node
{
    internal const string MapTextureMeta = "dof_map_texture_only";
    internal const float DragThresholdPx = TouchScrollModel.DragThresholdPx;
    private const float InertiaMinVelocityPxPerSec = 40f;
    private const float InertiaDecayRate = 7.5f;
    private const ulong SyntheticMouseSuppressUsec = 200_000UL;

    private readonly TouchScrollModel _model = new();
    private int _activeFinger = -1;
    private ScrollContainer _targetScroll;
    private BaseButton _pressedButton;
    private Vector2 _startPos;
    private Vector2 _lastPos;
    private ulong _lastDragUsec;
    private bool _isDragging;
    private bool _canScrollV;
    private bool _canScrollH;
    private float _accumV;
    private float _accumH;
    private Vector2 _velocity;

    private ScrollContainer _inertiaScroll;
    private Vector2I _inertiaPosition;
    private bool _inertiaCanV;
    private bool _inertiaCanH;
    private Vector2 _inertiaVelocity;
    private float _inertiaAccumV;
    private float _inertiaAccumH;
    private ulong _suppressSyntheticMouseUntilUsec;

    public static TouchScrollController EnsureInstalled(Node host)
    {
        if (host is null || !GodotObject.IsInstanceValid(host)) return null;
        if (host.GetNodeOrNull<TouchScrollController>("TouchScrollController") is { } existing &&
            GodotObject.IsInstanceValid(existing))
            return existing;
        var controller = new TouchScrollController
        {
            Name = "TouchScrollController",
            ProcessMode = ProcessModeEnum.Always
        };
        host.AddChild(controller);
        return controller;
    }

    public override void _Input(InputEvent inputEvent)
    {
        if (inputEvent is InputEventScreenTouch touch)
        {
            HandleScreenTouch(touch);
            return;
        }
        if (inputEvent is InputEventScreenDrag drag)
        {
            HandleScreenDrag(drag);
            return;
        }
        if (inputEvent is InputEventMouse mouse && mouse.Device == -1)
        {
            if (_isDragging || Time.GetTicksUsec() < _suppressSyntheticMouseUntilUsec)
                GetViewport()?.SetInputAsHandled();
        }
    }

    public override void _Process(double delta)
    {
        if (_activeFinger >= 0 || _inertiaScroll is null) return;
        if (!IsInstanceValid(_inertiaScroll) || !_inertiaScroll.IsVisibleInTree())
        {
            StopInertia();
            return;
        }
        // A page switch, native scrollbar or keyboard command owns any new
        // position. Momentum from the previous swipe must not move it again.
        if (ScrollPosition(_inertiaScroll) != _inertiaPosition || _inertiaVelocity.Length() < InertiaMinVelocityPxPerSec)
        {
            StopInertia();
            return;
        }
        var dt = (float)Math.Clamp(delta, 0.001, 0.05);
        var moved = ApplyScrollDelta(_inertiaScroll, _inertiaCanV, _inertiaCanH,
            _inertiaVelocity.X * dt, _inertiaVelocity.Y * dt, ref _inertiaAccumH, ref _inertiaAccumV);
        _inertiaPosition = ScrollPosition(_inertiaScroll);
        var decay = MathF.Exp(-InertiaDecayRate * dt);
        _inertiaVelocity *= decay;
        if (!moved && _inertiaVelocity.Length() < 120f)
            StopInertia();
    }

    private void HandleScreenTouch(InputEventScreenTouch touch)
    {
        if (touch.Pressed)
        {
            // Second finger down cancels active scroll so multi-touch/pinch never gets stuck.
            if (_activeFinger >= 0 && _activeFinger != touch.Index)
            {
                ResetActiveTracking();
                return;
            }
            StopInertia();
            var root = GetParent() as Control ?? GetTree()?.Root as Node;
            var hit = HitTestTopControl(root, touch.Position);
            if (hit is null || IsDirectManipulationControl(hit))
            {
                ResetActiveTracking();
                return;
            }
            var scroll = FindScrollableAncestor(hit, out var canV, out var canH);
            // ScrollContainer's native bars are internal children, absent from
            // the normal control walk. Leave thumb dragging to Godot.
            if (scroll is null || OnBar(scroll.GetVScrollBar(), touch.Position) ||
                OnBar(scroll.GetHScrollBar(), touch.Position))
            {
                ResetActiveTracking();
                return;
            }
            _activeFinger = touch.Index;
            _targetScroll = scroll;
            _pressedButton = FindButtonAncestorInside(hit, scroll);
            _canScrollV = canV;
            _canScrollH = canH;
            _startPos = touch.Position;
            _lastPos = touch.Position;
            _lastDragUsec = Time.GetTicksUsec();
            _isDragging = false;
            _accumV = 0f;
            _accumH = 0f;
            _velocity = Vector2.Zero;
            _model.Begin(touch.Index, touch.Position.X, touch.Position.Y, canV, canH);
            return;
        }

        if (touch.Index != _activeFinger) return;
        var wasDragging = _isDragging;
        var scrollRef = _targetScroll;
        var canVRef = _canScrollV;
        var canHRef = _canScrollH;
        var velRef = _velocity;
        _model.End(touch.Index);
        ResetActiveTracking();

        if (wasDragging)
        {
            GetViewport()?.SetInputAsHandled();
            _suppressSyntheticMouseUntilUsec = Time.GetTicksUsec() + SyntheticMouseSuppressUsec;
            if (!touch.Canceled && scrollRef is not null && IsInstanceValid(scrollRef) &&
                velRef.Length() >= InertiaMinVelocityPxPerSec)
            {
                _inertiaScroll = scrollRef;
                _inertiaPosition = ScrollPosition(scrollRef);
                _inertiaCanV = canVRef;
                _inertiaCanH = canHRef;
                _inertiaVelocity = velRef;
                _inertiaAccumV = 0f;
                _inertiaAccumH = 0f;
            }
        }
    }

    private void HandleScreenDrag(InputEventScreenDrag drag)
    {
        if (drag.Index != _activeFinger) return;
        if (_targetScroll is null || !IsInstanceValid(_targetScroll) || !_targetScroll.IsVisibleInTree())
        {
            ResetActiveTracking();
            return;
        }

        var nowUsec = Time.GetTicksUsec();
        var move = _model.Drag(drag.Index, drag.Position.X, drag.Position.Y);
        if (move.CancelButton)
        {
            CancelPressedButton(_pressedButton);
            _pressedButton = null;
        }
        if (!move.Handled)
        {
            _lastPos = drag.Position;
            _lastDragUsec = nowUsec;
            return;
        }
        var step = new Vector2(move.FingerDx, move.FingerDy);
        if (move.StartedScrolling)
            _isDragging = true;
        ApplyScrollDelta(_targetScroll, _canScrollV, _canScrollH, move.FingerDx, move.FingerDy, ref _accumH, ref _accumV);

        var dtSec = Math.Clamp((nowUsec - _lastDragUsec) / 1_000_000f, 0.004f, 0.1f);
        var instVel = new Vector2(_canScrollH ? step.X / dtSec : 0f, _canScrollV ? step.Y / dtSec : 0f);
        _velocity = _velocity.Lerp(instVel, 0.45f).LimitLength(2400f);
        _lastPos = drag.Position;
        _lastDragUsec = nowUsec;
        GetViewport()?.SetInputAsHandled();
    }

    private void ResetActiveTracking()
    {
        _activeFinger = -1;
        _targetScroll = null;
        _pressedButton = null;
        _isDragging = false;
        _canScrollV = false;
        _canScrollH = false;
        _accumV = 0f;
        _accumH = 0f;
        _velocity = Vector2.Zero;
        _model.Cancel();
    }

    private static Vector2I ScrollPosition(ScrollContainer scroll) => new(scroll.ScrollHorizontal, scroll.ScrollVertical);

    private void StopInertia()
    {
        _inertiaScroll = null;
        _inertiaVelocity = Vector2.Zero;
        _inertiaAccumV = 0f;
        _inertiaAccumH = 0f;
    }

    /// <summary>
    /// Pure threshold and axis check deciding when a touch motion becomes a scroll drag.
    /// </summary>
    internal static bool ShouldStartDrag(float dx, float dy, bool canScrollV, bool canScrollH, float thresholdPx = DragThresholdPx) =>
        TouchScrollModel.ShouldStartDrag(dx, dy, canScrollV, canScrollH, thresholdPx);

    internal static int ClampScrollValue(double current, double delta, double maxValue, double page) =>
        TouchScrollModel.ClampScrollValue(current, delta, maxValue, page);

    private static bool ApplyScrollDelta(ScrollContainer scroll, bool canV, bool canH,
        float fingerDx, float fingerDy, ref float accumH, ref float accumV)
    {
        var moved = false;
        if (canV && scroll.GetVScrollBar() is { } vbar && IsInstanceValid(vbar))
        {
            accumV -= fingerDy;
            var whole = (int)MathF.Truncate(accumV);
            if (whole != 0)
            {
                accumV -= whole;
                var before = scroll.ScrollVertical;
                var next = ClampScrollValue(before, whole, vbar.MaxValue, vbar.Page);
                if (next != before)
                {
                    scroll.ScrollVertical = next;
                    moved = true;
                }
            }
        }
        if (canH && scroll.GetHScrollBar() is { } hbar && IsInstanceValid(hbar))
        {
            accumH -= fingerDx;
            var whole = (int)MathF.Truncate(accumH);
            if (whole != 0)
            {
                accumH -= whole;
                var before = scroll.ScrollHorizontal;
                var next = ClampScrollValue(before, whole, hbar.MaxValue, hbar.Page);
                if (next != before)
                {
                    scroll.ScrollHorizontal = next;
                    moved = true;
                }
            }
        }
        return moved;
    }

    private static void CancelPressedButton(BaseButton button)
    {
        if (button is null || !IsInstanceValid(button) || button.Disabled) return;
        // We consume the release. Let BaseButton clear both its pending press
        // and the captured touch index, so the next tap on the same row works.
        button.Notification((int)Control.NotificationScrollBegin);
        ButtonMotion.CancelPress(button);
    }

    private static bool IsDirectManipulationControl(Control control) =>
        control is ScrollBar or Slider or SpinBox or LineEdit or TextEdit;

    private static bool OnBar(ScrollBar bar, Vector2 position) =>
        bar is not null && bar.IsVisibleInTree() && ContainsPointer(bar, position);

    // _Input receives viewport coordinates. A window fitted to a phone can be drawn
    // through a scaled CanvasLayer, whereas GetGlobalRect is in that layer's canvas.
    private static bool ContainsPointer(Control control, Vector2 position)
    {
        var transform = control.GetGlobalTransformWithCanvas();
        if (MathF.Abs(transform.Determinant()) < .000001f) return false;
        var local = transform.AffineInverse() * position;
        return local.X >= 0 && local.Y >= 0 && local.X < control.Size.X && local.Y < control.Size.Y;
    }

    private static ScrollContainer FindScrollableAncestor(Control control, out bool canV, out bool canH)
    {
        canV = false;
        canH = false;
        Node current = control;
        while (current is not null)
        {
            if (current is ScrollContainer sc && sc.IsVisibleInTree())
            {
                var v = CanScrollVertically(sc);
                var h = CanScrollHorizontally(sc);
                if (v || h)
                {
                    canV = v;
                    canH = h;
                    return sc;
                }
            }
            current = current.GetParent();
        }
        return null;
    }

    private static bool CanScrollVertically(ScrollContainer sc) =>
        sc.VerticalScrollMode != ScrollContainer.ScrollMode.Disabled &&
        sc.GetVScrollBar() is { } bar && IsInstanceValid(bar) &&
        bar.MaxValue > bar.Page + 1.0;

    private static bool CanScrollHorizontally(ScrollContainer sc) =>
        sc.HorizontalScrollMode != ScrollContainer.ScrollMode.Disabled &&
        sc.GetHScrollBar() is { } bar && IsInstanceValid(bar) &&
        bar.MaxValue > bar.Page + 1.0;

    private static BaseButton FindButtonAncestorInside(Control control, ScrollContainer stopAt)
    {
        Node current = control;
        while (current is not null && current != stopAt)
        {
            if (current is BaseButton btn) return btn;
            current = current.GetParent();
        }
        return null;
    }

    /// <summary>
    /// The control that is drawn topmost under a touch point, as the engine draws them: by canvas layer, then by the
    /// effective z-index, then by tree order. Walking the children last-to-first is not that when a panel sits in a
    /// canvas layer or carries a z-index of its own (a full-screen Stop control later in the tree but drawn below the
    /// settings window answered for the touch, and the list under the finger was never found).
    /// </summary>
    private static Control HitTestTopControl(Node node, Vector2 point)
    {
        using var step = new FrameSeams.Step("touch_hit");
        var best = new TopHit();
        Collect(node, point, 0, 0, ref best);
        return best.Found;
    }

    private struct TopHit
    {
        public Control Found;
        public int Layer, Z;
        public long Order;
        public long Counter;
    }

    private static void Collect(Node node, Vector2 point, int layer, int z, ref TopHit best)
    {
        if (node is null || !GodotObject.IsInstanceValid(node)) return;
        // Do not walk the 3D scene on every finger down. Other viewports,
        // including modded ones, still take part in normal hit testing.
        if (node is SubViewport && node.HasMeta(MapTextureMeta)) return;
        if (node is CanvasLayer canvas)
        {
            if (!canvas.Visible) return;
            layer = canvas.Layer;
            z = 0;
        }
        if (node is CanvasItem item)
        {
            if (!item.Visible) return;
            z = item.ZAsRelative ? z + item.ZIndex : item.ZIndex;
        }
        if (node is Control ctrl)
        {
            var clips = ctrl.ClipContents;
            var accepts = ctrl.MouseFilter != Control.MouseFilterEnum.Ignore;
            if (clips || accepts)
            {
                var inside = ContainsPointer(ctrl, point);
                if (clips && !inside) return;
                // A child at the same layer and z wins over its parent.
                if (inside && accepts) Offer(ctrl, layer, z, ref best);
            }
        }
        var count = node.GetChildCount();
        for (var i = 0; i < count; i++)
            Collect(node.GetChild(i), point, layer, z, ref best);
    }

    private static void Offer(Control control, int layer, int z, ref TopHit best)
    {
        best.Counter++;
        var better = best.Found is null || layer > best.Layer ||
                     (layer == best.Layer && (z > best.Z || (z == best.Z && best.Counter > best.Order)));
        if (!better) return;
        best.Found = control;
        best.Layer = layer;
        best.Z = z;
        best.Order = best.Counter;
    }
}
