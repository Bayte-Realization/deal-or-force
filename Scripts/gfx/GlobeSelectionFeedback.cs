using System;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    // Screen-space only. No owner, unit or selected-region state is published until
    // the real pick succeeds. This canvas stays above the last map texture even if
    // the world viewport is waiting for its next redraw.
    private Control _selectionFeedback;
    private Button _selectionCancel;
    private Label _selectionText;
    private Rect2 _selectionFrame;
    private ulong _selectionNoticeUntil;

    private void EnsureSelectionFeedback()
    {
        if (IsInstanceValid(_selectionFeedback)) return;
        _selectionFeedback = new Control
        {
            Name = "MapSelectionFeedback", MouseFilter = MouseFilterEnum.Ignore, Visible = false
        };
        AddChild(_selectionFeedback);
        _selectionFeedback.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _selectionFeedback.Draw += DrawPendingSelection;
        _selectionText = new Label
        {
            Name = "SelectionStatus", MouseFilter = MouseFilterEnum.Ignore,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        _selectionText.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        _selectionText.AddThemeStyleboxOverride("normal",
            Ui.ChromeBox("shell.plate_top", .98f, "shell.brass_hi", .9f, 5, 1, 9, 5));
        _selectionFeedback.AddChild(_selectionText);
        _selectionCancel = new Button
        {
            Name = "CancelMapSelection", Text = "×", FocusMode = FocusModeEnum.None,
            MouseFilter = MouseFilterEnum.Stop, MouseDefaultCursorShape = CursorShape.PointingHand
        };
        _selectionCancel.AddThemeStyleboxOverride("normal",
            Ui.ChromeBox("shell.plate_top", .98f, "shell.brass_hi", 1f, 6));
        _selectionCancel.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        _selectionCancel.AddThemeFontSizeOverride("font_size", Ui.Text(20));
        _selectionFeedback.AddChild(_selectionCancel);
    }

    private void ShowSelectionFeedback(Rect2 area, bool box)
    {
        EnsureSelectionFeedback();
        _selectionNoticeUntil = 0;
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true ||
            (_lastTouchInputUsec > 0 && Time.GetTicksUsec() - _lastTouchInputUsec < 350_000UL);
        var scale = Math.Clamp(1f / Ui.PixelScale(this), 1f, 2f);
        _selectionFrame = box ? area : area.Grow((touch ? 18f : 12f) * scale);
        _selectionText.Hide();
        _selectionCancel.TooltipText = Loc.Get("Cancel");
        _selectionCancel.Size = Vector2.One * ((touch ? 46f : 30f) * scale);
        var button = _selectionCancel.Size;
        var x = _selectionFrame.End.X + 6f;
        if (x + button.X > Size.X - 4f) x = _selectionFrame.Position.X - button.X - 6f;
        var y = _selectionFrame.Position.Y - button.Y;
        if (y < 4f) y = _selectionFrame.End.Y + 4f;
        _selectionCancel.Position = FitSelectionBadge(new Vector2(x, y), button);
        _selectionCancel.Show();
        _selectionFeedback.Show();
        _selectionFeedback.QueueRedraw();
    }

    private Vector2 FitSelectionBadge(Vector2 point, Vector2 size) => new(
        Math.Clamp(point.X, 4f, Math.Max(4f, Size.X - size.X - 4f)),
        Math.Clamp(point.Y, 4f, Math.Max(4f, Size.Y - size.Y - 4f)));

    private void DrawPendingSelection()
    {
        if (!_pendingMapSelection.HasValue) return;
        _selectionFeedback.DrawRect(_selectionFrame, Ui.Colour("shell.plate_top"), false, 5f);
        _selectionFeedback.DrawRect(_selectionFrame, Ui.Colour("shell.brass_hi"), false, 2f);
    }

    private void ShowSelectionWaitText()
    {
        if (!_selectionText.Visible) DisplaySelectionMessage("map.pick.waiting");
    }

    private void ShowSelectionNotice(string key)
    {
        _selectionNoticeUntil = Time.GetTicksMsec() + 3000;
        _selectionCancel.Hide();
        DisplaySelectionMessage(key);
        _selectionFeedback.Show();
        _selectionFeedback.QueueRedraw();
    }

    private void DisplaySelectionMessage(string key)
    {
        var font = PresentationFonts.For("map.counters") ?? _selectionText.GetThemeFont("font");
        var fontSize = Math.Clamp(Ui.Text(16), 14, 24);
        var text = Loc.Get(key);
        _selectionText.AddThemeFontOverride("font", font);
        _selectionText.AddThemeFontSizeOverride("font_size", fontSize);
        _selectionText.Text = text;
        var width = Math.Clamp(MathF.Ceiling(font.GetStringSize(text, fontSize: fontSize).X) + 24f,
            48f, Math.Max(48f, Math.Min(500f, Size.X - 12f)));
        var height = font.GetMultilineStringSize(text, HorizontalAlignment.Center, width - 22f, fontSize).Y + 16f;
        _selectionText.Size = new Vector2(width, height);
        var x = _selectionFrame.GetCenter().X - width * .5f;
        var y = _selectionCancel.Position.Y < _selectionFrame.Position.Y
            ? _selectionFrame.End.Y + 8f : _selectionFrame.Position.Y - height - 8f;
        _selectionText.Position = FitSelectionBadge(new Vector2(x, y), _selectionText.Size);
        _selectionText.Show();
    }

    private void HideCancelledSelectionFeedback()
    {
        if (_pendingMapSelection is null && _selectionNoticeUntil == 0) HideSelectionFeedback();
    }

    private void HideSelectionFeedback()
    {
        _selectionNoticeUntil = 0;
        if (IsInstanceValid(_selectionFeedback)) _selectionFeedback.Hide();
    }
}
