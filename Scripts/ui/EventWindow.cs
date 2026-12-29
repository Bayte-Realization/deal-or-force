// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private readonly record struct EventViewport(Vector2 Canvas, float Scale, int Floor, SafeAreaInsets Edges)
    {
        public Rect2 Bounds => new(Edges.Left, Edges.Top,
            Math.Max(1f, Canvas.X - Edges.Left - Edges.Right),
            Math.Max(1f, Canvas.Y - Edges.Top - Edges.Bottom));

        // Preserve the skin's preferred centre even when the window needs to shrink.
        public Rect2 SkinRect()
        {
            var skin = InterfaceSkin.Layout(Ui.ForDevice("modal.event"));
            var a = new Vector2(skin.AnchorLeft * Canvas.X + skin.OffsetLeft, skin.AnchorTop * Canvas.Y + skin.OffsetTop);
            var b = new Vector2(skin.AnchorRight * Canvas.X + skin.OffsetRight, skin.AnchorBottom * Canvas.Y + skin.OffsetBottom);
            return new Rect2(a, b - a);
        }

        public Vector2 PaperSize(Vector2 skin, bool touch, int choices)
        {
            var ratio = Math.Min(1f, Scale);
            var room = Bounds.Size;
            if (touch)
            {
                // Leave the clock and map controls in reach. Both panes scroll independently.
                var width = Math.Min(1040f / ratio, room.X * .80f);
                var height = Math.Min(540f / ratio, room.Y * .74f);
                return new Vector2(width, height).Round();
            }
            var target = choices >= 3 ? new Vector2(1210, 732) : new Vector2(1060, 594);
            return (target / ratio).Max(skin).Min(room - new Vector2(32, 28)).Max(Vector2.One).Round();
        }
    }

    private EventViewport _eventLayout;

    private EventViewport ReadEventViewport()
    {
        var canvas = GetViewportRect().Size;
        return new EventViewport(canvas, Math.Clamp(Ui.PixelScale(_eventLayer), .5f, 4f),
            Ui.PhoneTextFloor, TouchSafeFrame.Read(canvas, sample: true));
    }

    private void ReflowOpenEvent()
    {
        if (_shownEvent != null) Callable.From(RefreshEventInterface).CallDeferred();
    }

    private int EventTextSize(int step, int physicalFloor) =>
        Math.Max(Ui.Text(Ui.TypeStep(step)), (int)Math.Ceiling(physicalFloor / _eventLayout.Scale));

    private void LayoutEventPanel(bool touch, int optionCount)
    {
        var skin = _eventLayout.SkinRect();
        var size = _eventLayout.PaperSize(skin.Size, touch, optionCount);
        var ratio = Math.Min(1f, _eventLayout.Scale);
        _eventColumns.Vertical = size.X * ratio < 680;
        _eventPicture.CustomMinimumSize = new Vector2(0, MathF.Round((touch ? 102 : 170) / ratio));
        SetEventTypeSizes(touch, ratio);
        Unpin(_eventPanel);
        _eventPanel.Size = size;
        _eventPanel.Position = ClampEventOrigin(_eventPlaced ?? (skin.GetCenter() - size * .5f));
    }

    private void SetEventTypeSizes(bool touch, float ratio)
    {
        var (grip, time, heading, titleFloor, body) = touch ? (16, 17, 22, 21, 17) : (13, 15, 28, 24, 16);
        _eventGrip.AddThemeFontSizeOverride("font_size", EventTextSize(13, grip));
        _eventDeadline.AddThemeFontSizeOverride("font_size", EventTextSize(16, time));
        _eventTitle.AddThemeFontSizeOverride("font_size", EventTextSize(heading, titleFloor));
        _eventDescription.AddThemeFontSizeOverride("font_size", EventTextSize(16, body));

        var font = EventTextSize(16, touch ? 17 : 14);
        var target = new Vector2(0, MathF.Ceiling((touch ? 48 : 40) / ratio));
        SizeAction(_eventFold);
        SizeAction(_eventPrevious);
        SizeAction(_eventNext);

        void SizeAction(Button button)
        {
            button.AddThemeFontSizeOverride("font_size", font);
            button.CustomMinimumSize = target;
        }
    }

    private void FitEventPage(PendingCampaignEvent pending)
    {
        if (_shownEvent != pending || _eventDragging) return;
        if (!IsInstanceValid(_eventLayer) || !_eventLayer.IsVisibleInTree()) return;
        if (_eventColumns.Vertical) return;
        TrimEventMargins();
    }

    private void TrimEventMargins()
    {
        var answers = _eventOptions.GetCombinedMinimumSize().Y;
        if (answers < 48) return;
        var article = _eventArticleScroll.GetChild<Control>(0).GetCombinedMinimumSize().Y;
        var contentHeight = Math.Max(answers, article) + 4f;
        var size = _eventPanel.Size;
        var unused = _eventColumns.Size.Y - contentHeight;
        if (unused <= 0) return;
        _eventPanel.Size = new Vector2(size.X, MathF.Ceiling(Math.Max(size.Y - unused, size.Y * .66f)));
        var centre = _eventLayout.SkinRect().GetCenter();
        _eventPanel.Position = ClampEventOrigin(_eventPlaced ?? (centre - _eventPanel.Size * .5f));
    }

    private Vector2 ClampEventOrigin(Vector2 origin)
    {
        var bounds = _eventLayout.Bounds;
        return origin.Round().Clamp(bounds.Position, (bounds.End - _eventPanel.Size).Max(bounds.Position));
    }

    private void PlaceEventWindow(Vector2 wanted)
    {
        _eventPanel.Position = ClampEventOrigin(wanted);
        _eventPlaced = _eventPanel.Position;
    }
}
