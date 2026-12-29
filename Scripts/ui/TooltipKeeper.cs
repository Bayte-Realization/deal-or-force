using System.Linq;
using Godot;

namespace DealOrForce;

/// <summary>
/// Tooltips that survive the clock.
///
/// Godot shows a tooltip for the control under a resting mouse and takes it away when that
/// control goes - and half this interface is rebuilt on every tick: the top bar, the lists,
/// the panels redraw their rows from the simulation. A tooltip lasted until the next hour of
/// game time, which at speed is a fraction of a second; the only way to read one was to
/// pause, and in a game shared with other people nobody may pause.
///
/// So the engine's own tooltip is suppressed the moment it is made, and this shows the same
/// thing itself: the same text or the control's own custom tooltip, the same theme
/// (TooltipPanel, TooltipLabel), the same delay and placement. What it does differently is
/// what it follows. It follows the place, not the control: when the row under a resting
/// mouse is rebuilt it asks the viewport which control is there now and keeps the tooltip
/// open, refreshed from the new row, so a number that changed under it changes in it. It
/// goes when the mouse moves to something else, a button is pressed, or nothing with a
/// tooltip is under the mouse any more.
/// </summary>
public sealed partial class TooltipKeeper : Node
{
    private const double Delay = 0.5;
    private const double Grace = 0.6;
    private const double ProbeSeconds = 0.1;
    private static readonly Vector2 Offset = new(10f, 10f);
    private static SceneTree _installed;

    private CanvasLayer _layer;
    private PanelContainer _panel;
    private ulong _sourceId;
    private string _text = "";
    private Vector2 _mouse;
    private double _rest;
    private double _lost;
    private double _sinceProbe;
    private bool _probeWhenStill;
    private bool _scrolled;
    private bool _recheckAfterScroll;

    private bool BelongsTo(Control owner)
    {
        var source = _sourceId == 0 ? null : GodotObject.InstanceFromId(_sourceId) as Control;
        return IsInstanceValid(source) && (ReferenceEquals(source, owner) || owner.IsAncestorOf(source));
    }

    /// <summary>A modal blocks the map immediately, not after the row-rebuild grace
    /// period. Only dismiss this owner's tooltip; do not suppress the modal's help.</summary>
    internal static void DismissFor(Control owner)
    {
        if (!IsInstanceValid(owner) || !owner.IsInsideTree()) return;
        var keeper = owner.GetTree().Root.GetNodeOrNull<TooltipKeeper>("TooltipKeeper");
        if (keeper is null || !keeper.BelongsTo(owner)) return;
        keeper.Hide();
        keeper._sourceId = 0;
        keeper._text = "";
        keeper._rest = keeper._sinceProbe = 0;
    }

    // Runtime observation of the real persistent tooltip, not a test-only overlay.
    internal static string VisibleTextFor(Control owner)
    {
        if (!IsInstanceValid(owner) || !owner.IsInsideTree()) return "";
        var keeper = owner.GetTree().Root.GetNodeOrNull<TooltipKeeper>("TooltipKeeper");
        return keeper is not null && keeper.BelongsTo(owner) && IsInstanceValid(keeper._panel) && keeper._panel.Visible
            ? keeper._text : "";
    }

    public static void Install(SceneTree tree)
    {
        if (tree is null || ReferenceEquals(tree, _installed)) return;
        _installed = tree;
        var keeper = new TooltipKeeper { Name = "TooltipKeeper", ProcessMode = ProcessModeEnum.Always };
        tree.NodeAdded += keeper.OnAdded;
        tree.Root.CallDeferred(Node.MethodName.AddChild, keeper);
    }

    public override void _ExitTree()
    {
        if (ReferenceEquals(GetTree(), _installed))
        {
            GetTree().NodeAdded -= OnAdded;
            _installed = null;
        }
        Hide();
        if (IsInstanceValid(_layer)) _layer.QueueFree();
        _layer = null;
    }

    /// <summary>The engine's own tooltip panel, as it is made: gone before it is drawn.</summary>
    private void OnAdded(Node node)
    {
        if (node is PopupPanel panel)
            Callable.From(() => Suppress(panel)).CallDeferred();
    }

    private void Suppress(PopupPanel panel)
    {
        if (!IsInstanceValid(panel)) return;
        if (panel.ThemeTypeVariation != "TooltipPanel") return;
        panel.QueueFree();
    }

    public override void _Process(double delta)
    {
        if (_panel is not null && !IsInstanceValid(_panel)) _panel = null;
        var deferred = _probeWhenStill;
        _probeWhenStill = false;
        var scrolled = _scrolled;
        _scrolled = false;
        // Under a finger nothing hovers: the cursor stays parked on the last thing tapped, so a tooltip is
        // asked for by holding instead, and nothing is looked for until then.
        if (Platform.PlatformProfile.Current?.IsTouchPrimary == true)
        {
            TouchHold();
            return;
        }

        var root = GetTree().Root;
        var mouse = _eventPosition ?? root.GetMousePosition();
        var moved = mouse.DistanceSquaredTo(_mouse) > 0.25f;
        _mouse = mouse;

        if (scrolled || Input.GetMouseButtonMask() != 0)
        {
            // A list can replace the hovered row during the scroll. Keep
            // one retry for a previously active tip if the hover goes stale.
            _recheckAfterScroll = scrolled && (_panel is not null || _rest > 0 || _recheckAfterScroll);
            Hide();
            _rest = 0;
            _sourceId = 0;
            return;
        }

        // A moving pointer cannot open a new tooltip. Defer the control walk
        // and map picking, but keep tracking the owner of a visible popup.
        if (moved && _panel is null)
        {
            _recheckAfterScroll = false;
            _sourceId = 0;
            _rest = 0;
            _probeWhenStill = true;
            return;
        }

        var (source, text) = ResolveHover(root, moved, delta);
        if (source is null)
        {
            LoseHover(moved, delta);
            return;
        }

        _recheckAfterScroll = false;
        _lost = 0;
        var id = source.GetInstanceId();
        if (_panel is not null && KeepHover(source, id, text, moved)) return;
        if (moved || id != _sourceId || text != _text)
        {
            _sourceId = id;
            _text = text;
            _rest = 0;
            // Count the first still frame, but not time spent in a long stall.
            if (!deferred || delta >= ProbeSeconds) return;
        }
        _rest += delta;
        if (_rest >= Delay) Show(source, text, keepPlace: false);
    }

    private (Control Source, string Text) ResolveHover(Window root, bool moved, double delta)
    {
        var hit = Find(root, _mouse);
        if (hit.Source is not null || moved) return hit;
        if (_panel is null && _rest <= 0 && !_recheckAfterScroll) return hit;
        // A row was rebuilt under a stationary pointer. Give Godot a chance
        // to pick its replacement without re-running picking in every frame.
        _sinceProbe += delta;
        if (_sinceProbe < ProbeSeconds) return hit;
        _sinceProbe = 0;
        _recheckAfterScroll = false;
        root.PushInput(new InputEventMouseMotion
        {
            Position = _mouse, GlobalPosition = _mouse, ButtonMask = Input.GetMouseButtonMask()
        }, true);
        return Find(root, _mouse);
    }

    private void LoseHover(bool moved, double delta)
    {
        if (!moved && _panel is not null && (_lost += delta) < Grace) return;
        Hide();
        _rest = 0;
        _sourceId = 0;
    }

    private bool KeepHover(Control source, ulong id, string text, bool moved)
    {
        if (id == _sourceId && text == _text) return true;
        if (moved && text != _text)
        {
            Hide();
            return false;
        }
        _sourceId = id;
        _text = text;
        Show(source, text, keepPlace: true);
        return true;
    }

    /// <summary>The control under the mouse that has something to say, topmost window first.</summary>
    private (Control Source, string Text) Find(Window root, Vector2 mouse)
    {
        var windows = root.GetEmbeddedSubwindows();
        for (var i = windows.Count - 1; i >= 0; i--)
        {
            var window = windows[i];
            if (window is null || !window.Visible) continue;
            if (window is PopupPanel { ThemeTypeVariation: var theme } && theme == "TooltipPanel") continue;
            if (!new Rect2(window.Position, window.Size).HasPoint(mouse)) continue;
            return Speaker(window.GuiGetHoveredControl(), mouse - window.Position);
        }
        return Speaker(root.GuiGetHoveredControl(), mouse);
    }

    private static (Control, string) Speaker(Control hovered, Vector2 mouse)
    {
        for (var control = hovered; control is not null; control = control.GetParent() as Control)
        {
            if (!IsInstanceValid(control) || !control.IsVisibleInTree()) return (null, "");
            var local = control.GetGlobalTransformWithCanvas().AffineInverse() * mouse;
            var text = control.GetTooltip(local);
            if (!string.IsNullOrEmpty(text)) return (control, text);
            if (control.TopLevel) break;
        }
        return (null, "");
    }

    /// <summary>
    /// Whether this event is a press of a control that is not a button: at once under a mouse, and under a finger when
    /// it is let go where it began - a finger held there reads the tooltip and does not press (see _Input).
    /// </summary>
    internal static bool Pressed(InputEvent @event, Control on)
    {
        if (@event is not InputEventMouseButton { ButtonIndex: MouseButton.Left } press) return false;
        if (Platform.PlatformProfile.Current?.IsTouchPrimary != true) return press.Pressed;
        return !press.Pressed && new Rect2(Vector2.Zero, on.Size).HasPoint(press.Position);
    }

    private const ulong HoldMilliseconds = 450;
    private ulong _holdAt, _holdDuration;
    private const float HoldDrift = 14f;
    private const float TouchTipWidth = 640f;
    private bool _fingerDown, _holdSpent, _holdShown;
    private Vector2? _eventPosition;
    private int _touchIndex = -1;

    /// <summary>
    /// A finger held on something shows what it has to say, above the finger, and it stays to be read until the next
    /// touch. What a computer says under a resting mouse a phone could not say at all (the owner: everything in one
    /// must be in the other, 1 December 2026).
    /// </summary>
    private void BeginHold(Vector2 position)
    {
        Hide();
        _mouse = position;
        _eventPosition = position;
        _fingerDown = true;
        _holdSpent = _holdShown = false;
        _holdAt = Time.GetTicksMsec();
        _holdDuration = 0;
    }

    private void TouchHold()
    {
        if (_touchIndex < 0 && (Input.GetMouseButtonMask() & MouseButtonMask.Left) == 0)
        {
            _fingerDown = false;
            return;
        }

        var finger = _eventPosition ?? GetTree().Root.GetMousePosition();
        if (!_fingerDown) BeginHold(finger);
        else TryShowHold(finger);
    }

    // Sample a held finger across frames. During a long simulation stall there
    // is no evidence the finger is still down. The release may already be queued.
    private void TryShowHold(Vector2 position)
    {
        if (!_fingerDown || _holdSpent) return;
        if (position.DistanceSquaredTo(_mouse) > HoldDrift * HoldDrift) { _holdSpent = true; return; }
        var now = Time.GetTicksMsec();
        _holdDuration += System.Math.Min(80UL, now - _holdAt);
        _holdAt = now;
        if (_holdDuration < HoldMilliseconds) return;
        _holdSpent = true;
        var (source, text) = Find(GetTree().Root, _mouse);
        if (source is null) return;
        _sourceId = source.GetInstanceId();
        _text = text;
        Show(source, text, keepPlace: false);
        _holdShown = true;
    }

    /// <summary>The finger that asked for a tooltip does not press what it was held on: the press ends off the control.</summary>
    public override void _Input(InputEvent @event)
    {
        if (@event is InputEventMouse mouse) _eventPosition = mouse.Position;
        if (Platform.PlatformProfile.Current?.IsTouchPrimary == true)
            TrackFinger(@event);
        // Moving a list under a resting pointer should not build a new popup
        // for every passing row. Observe scrolling without consuming the input.
        if ((@event is InputEventPanGesture or InputEventMouseButton
                { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown
                    or MouseButton.WheelLeft or MouseButton.WheelRight }) &&
            Platform.PlatformProfile.Current?.IsTouchPrimary != true)
            _scrolled = true;

        // The next touch puts it away, however short: a tap can begin and end between two looks at the finger.
        if (@event is InputEventMouseButton { Pressed: true } && _panel is not null && Platform.PlatformProfile.Current?.IsTouchPrimary == true) Hide();
        if (!_holdShown || @event is not InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false }) return;
        _holdShown = false;
        var viewport = GetViewport();
        viewport.SetInputAsHandled();
        var away = new Vector2(-4000f, -4000f);
        viewport.PushInput(new InputEventMouseMotion { Position = away, GlobalPosition = away, ButtonMask = MouseButtonMask.Left });
        viewport.PushInput(new InputEventMouseButton { Position = away, GlobalPosition = away, ButtonIndex = MouseButton.Left, Pressed = false });
    }

    // On touch, the live OS cursor can still be parked at the position of a
    // previous gesture. Use the viewport-local event position for this hold.
    private void TrackFinger(InputEvent input)
    {
        switch (input)
        {
            case InputEventScreenTouch { Pressed: true } touch:
                // Android may repeat the down event for a long press. Keep the
                // original time, position and consumed release for that finger.
                if (_touchIndex >= 0)
                {
                    if (touch.Index == _touchIndex) TryShowHold(touch.Position);
                    else _holdSpent = true;
                    return;
                }
                _touchIndex = touch.Index;
                BeginHold(touch.Position);
                break;
            case InputEventScreenTouch touch when touch.Index == _touchIndex:
                if (!touch.Canceled) TryShowHold(touch.Position);
                _touchIndex = -1;
                _fingerDown = false;
                if (_holdShown) GetViewport().SetInputAsHandled();
                break;
            case InputEventScreenDrag drag when drag.Index == _touchIndex:
                _eventPosition = drag.Position;
                if (drag.Position.DistanceSquaredTo(_mouse) > HoldDrift * HoldDrift) _holdSpent = true;
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false, Canceled: false } up:
                TryShowHold(up.Position);
                break;
        }
    }

    private void Show(Control source, string text, bool keepPlace)
    {
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        var host = source.GetWindow() ?? GetTree().Root;
        var place = keepPlace && IsInstanceValid(_panel) && _panel.GetWindow() == host
            ? _panel.Position : (Vector2?)null;
        Hide();
        var content = TooltipContent(source, text, touch);
        // An embedded PopupPanel can intercept the next click even with the
        // MousePassthrough window flag. Make the whole hint input-transparent,
        // including any custom controls, in the same window as its source.
        _panel = new PanelContainer
        {
            Name = "PersistentHint", ThemeTypeVariation = "TooltipPanel",
            MouseFilter = Control.MouseFilterEnum.Ignore,
            MouseBehaviorRecursive = Control.MouseBehaviorRecursiveEnum.Disabled,
            FocusBehaviorRecursive = Control.FocusBehaviorRecursiveEnum.Disabled
        };
        _panel.AddChild(content);
        LayerFor(host).AddChild(_panel);
        var size = _panel.GetCombinedMinimumSize().Ceil();
        var mouse = host == GetTree().Root ? _mouse : _mouse - host.Position;
        _panel.Size = size;
        var at = Anchor(host.GetVisibleRect(), size, place, mouse, touch).Round();
        _panel.Position = !touch && source is GlobePresentation globe
            ? MapHintPosition(globe, new Rect2(at, size), mouse) : at;
    }

    private static Vector2 MapHintPosition(GlobePresentation globe, Rect2 hint, Vector2 pointer)
    {
        var covered = globe.SelectedSupportOverlap(hint);
        if (!covered.HasArea()) return hint.Position;

        // Leave the pointer and the selected unit clear. Never move a hint
        // through a window, or replace its text with a new hover query.
        var room = covered.Expand(pointer).Grow(Offset.Y);
        var visible = globe.GetWindow().GetVisibleRect();
        System.Span<Vector2> options = stackalloc Vector2[]
        {
            new(hint.Position.X, room.Position.Y - hint.Size.Y),
            new(hint.Position.X, room.End.Y),
            new(room.Position.X - hint.Size.X, hint.Position.Y),
            new(room.End.X, hint.Position.Y)
        };
        foreach (var origin in options)
        {
            var next = new Rect2(origin.Round(), hint.Size);
            if (visible.Encloses(next) && !globe.SelectedSupportOverlap(next).HasArea()) return next.Position;
        }
        return hint.Position;
    }

    private Control TooltipContent(Control source, string text, bool touch)
    {
        // Only a control that makes its own tooltip is asked for one: calling the virtual on a plain
        // Label or the globe is an engine error each time, logged every frame the mouse rests.
        var custom = source.HasMethod(Control.MethodName._MakeCustomTooltip)
            ? source.Call(Control.MethodName._MakeCustomTooltip, text).AsGodotObject() as Control
            : null;
        Control content = custom ?? new Label { Text = text, ThemeTypeVariation = "TooltipLabel" };
        if (content is Label words) Wrap(words, source, touch);
        return content;
    }

    private CanvasLayer LayerFor(Window host)
    {
        if (IsInstanceValid(_layer) && _layer.GetParent() == host) return _layer;
        if (IsInstanceValid(_layer)) _layer.QueueFree();
        _layer = new CanvasLayer { Name = "PersistentHints", Layer = 125, ProcessMode = ProcessModeEnum.Always };
        host.AddChild(_layer);
        return _layer;
    }

    private void Wrap(Label words, Control source, bool touch)
    {
        float width;
        if (source.HasMeta(DiplomaticBrief.Marker))
        {
            width = Mathf.Min(360f, GetTree().Root.GetVisibleRect().Size.X * .7f);
            if (words.GetCombinedMinimumSize().X <= width) return;
        }
        else
        {
            if (!touch || words.Text.Split((char)10).All(line => line.Length <= 72)) return;
            width = TouchTipWidth;
        }
        words.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        words.CustomMinimumSize = new Vector2(width, 0);
    }

    private static Vector2 Anchor(Rect2 visible, Vector2 size, Vector2? place, Vector2 mouse, bool touch)
    {
        var at = place ?? mouse + Offset;
        // Above the finger, where the hand does not cover it.
        if (touch && place is null)
        {
            at = new Vector2(mouse.X - size.X * 0.5f, mouse.Y - size.Y - 48f);
            if (at.Y < visible.Position.Y) at.Y = mouse.Y + 48f;
        }
        if (at.X + size.X > visible.End.X) at.X = visible.End.X - size.X;
        if (at.Y + size.Y > visible.End.Y) at.Y = mouse.Y - size.Y - Offset.Y;
        return at.Max(visible.Position);
    }

    private void Hide()
    {
        if (_panel is null) return;
        if (IsInstanceValid(_panel))
        {
            _panel.Hide();
            _panel.QueueFree();
        }
        _panel = null;
        _lost = 0;
    }
}
