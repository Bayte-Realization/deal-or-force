using System;
using System.Collections.Generic;
using Godot;

namespace DealOrForce;

/// <summary>A recorded amplitude overview, not a synthetic equalizer or a real-time spectrum.</summary>
public sealed partial class MediaWaveform : Control
{
    private IReadOnlyList<float> _peaks;
    private float _progress;
    private double _duration;
    private Vector2? _pressedAt;
    private const float Inset = 10;

    public event Action<double> SeekRequested;
    public void ShowRecording(IReadOnlyList<float> peaks)
    { _peaks = peaks; _progress = 0; _pressedAt = null; QueueRedraw(); }
    public void ShowProgress(double position, double duration, bool canSeek)
    {
        var active = canSeek && _peaks is { Count: > 0 } && duration > 0;
        if (active != (MouseFilter == MouseFilterEnum.Pass))
        {
            MouseFilter = active ? MouseFilterEnum.Pass : MouseFilterEnum.Ignore;
            MouseDefaultCursorShape = active ? CursorShape.PointingHand : CursorShape.Arrow;
            _pressedAt = null;
        }
        var p = duration > 0 ? (float)Math.Clamp(position / duration, 0, 1) : 0;
        if (_duration == duration && MathF.Abs(p - _progress) * Size.X < .6f && p is > 0 and < 1) return;
        if (_duration == duration && _progress == p) return;
        _duration = duration; _progress = p; QueueRedraw();
    }

    // Let the parent scroll view own drags, including synthetic touch mouse events.
    // Commit a deliberate tap on release only. A paused preview must stay paused.
    public override void _GuiInput(InputEvent input)
    {
        if (MouseFilter != MouseFilterEnum.Pass) return;
        const float slop = 10;
        if (input is InputEventMouseMotion motion && _pressedAt is { } start &&
            start.DistanceSquaredTo(motion.Position) > slop * slop) _pressedAt = null;
        if (input is not InputEventMouseButton { ButtonIndex: MouseButton.Left } mouse) return;
        var down = _pressedAt;
        _pressedAt = mouse.Pressed && !mouse.Canceled ? mouse.Position : null;
        if (mouse.Pressed || mouse.Canceled || down is null || Size.X <= 2 * Inset ||
            down.Value.DistanceSquaredTo(mouse.Position) > slop * slop ||
            !new Rect2(Vector2.Zero, Size).HasPoint(mouse.Position)) return;
        SeekRequested?.Invoke(Math.Clamp((mouse.Position.X - Inset) / (Size.X - 2 * Inset), 0f, 1f));
    }

    public override void _Draw()
    {
        var width = Size.X - Inset * 2;
        if (_peaks is not { Count: > 0 } || width < 1) return;
        var ruler = Size.Y >= 80 && _duration >= 2 && width >= 240;
        var bottom = Size.Y - (ruler ? 22 : 6);
        var mid = (bottom + 6) / 2;
        if (ruler) DrawRuler(width, bottom);
        DrawLine(new(Inset, mid), new(Size.X - Inset, mid), Ui.Colour("text.caption", .28f), 1);
        var count = Math.Min(_peaks.Count, Math.Max(1, (int)(width / 3)));
        var stride = width / count;
        var played = Ui.Colour("text.accent");
        var waiting = Ui.Colour("text.caption", .78f);
        for (var i = 0; i < count; i++)
        {
            // Collapse columns with their maximum, so narrow layouts do not hide short transients.
            var first = i * _peaks.Count / count; var end = (i + 1) * _peaks.Count / count;
            var peak = 0f; for (var k = first; k < end; k++) peak = MathF.Max(peak, _peaks[k]);
            var height = MathF.Max(1, peak * MathF.Max(1, bottom - 10));
            var x = Inset + i * stride;
            DrawRect(new Rect2(x, mid - height / 2, MathF.Max(1, stride - 1.5f), height),
                (i + .5f) / count <= _progress ? played : waiting);
        }
        var playhead = Inset + width * _progress;
        DrawLine(new(playhead, 6), new(playhead, bottom), Ui.Colour("text.bright", .96f), 1.5f);
        DrawRect(new(playhead - 3, 3, 6, 4), played);
    }

    private void DrawRuler(float width, float bottom)
    {
        var font = PresentationFonts.Tabular();
        var line = Ui.Colour("text.caption", .14f);
        var caption = Ui.Colour("text.caption");
        var cells = Math.Clamp((int)Math.Min(_duration, width / 86), 2, 10);
        for (var i = 0; i <= cells; ++i)
        {
            var x = Inset + i * width / cells;
            var seconds = (int)Math.Round(_duration * i / cells);
            DrawLine(new(x, 6), new(x, bottom), line, 1);
            DrawString(font, new(Math.Clamp(x - 30, Inset, Size.X - Inset - 60), bottom + 16),
                $"{seconds / 60}:{seconds % 60:00}",
                i == 0 ? HorizontalAlignment.Left : i == cells ? HorizontalAlignment.Right : HorizontalAlignment.Center,
                60, 12, caption);
        }
    }
}
