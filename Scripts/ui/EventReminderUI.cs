// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private Button _eventFold, _eventReminder;
    private (int Day, int Language, int End, bool Shell, EventViewport View)? _reminderStamp;

    private void FoldEvent()
    {
        if (!_eventLayer.IsVisibleInTree() || _shownEvent is null) return;
        _eventOpenRequested = false;
        _eventDragging = false;
        _eventLayer.Hide();
        ShowEventReminder(_campaign, _shownEvent, ReadEventViewport());
    }

    private Button MakeEventReminder()
    {
        var button = ActionButton("", OpenWaitingEvent, 0, 50, true);
        button.Name = "EventReminder";
        button.FocusMode = FocusModeEnum.All;
        button.ClipText = true;
        button.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        button.RemoveMeta(LocSourceMeta);
        button.RemoveMeta(LocAppliedMeta);
        return button;
    }

    private void ShowEventReminder(Campaign world, PendingCampaignEvent item, EventViewport view)
    {
        var shell = IsNewShellActive && _shell != null;
        var stamp = (world.ElapsedDays, Loc.Revision, item.ExpiresDay, shell, view);
        if (_reminderStamp == stamp) return;
        _reminderStamp = stamp;
        var button = _eventReminder ??= MakeEventReminder();
        var left = Math.Max(0, item.ExpiresDay - world.ElapsedDays);
        var action = HasEventDeadline(item) ? Loc.Format(Plural.Key("event.fold.due", left), left) : Loc.Get("event.fold.open");
        var colour = HasEventDeadline(item) && left <= 2 ? "shell.state.negative_text" : "text.accent";
        button.AddThemeColorOverride("font_color", Ui.Colour(colour));
        button.Text = action + "\n" + Loc.Get(item.Title).ReplaceLineEndings(" ");
        button.AccessibilityName = button.Text;
        button.TooltipText = Ui.Tip(button.Text + "\n" + Loc.Get("event.fold.tip"));
        PlaceEventReminder(button, shell, view);
        button.Show();
    }

    private void PlaceEventReminder(Button button, bool shell, EventViewport view)
    {
        Control host = shell ? _shell.Alerts.EventDock : _hudLayer;
        if (button.GetParent() != host)
        {
            button.GetParent()?.RemoveChild(button);
            host.AddChild(button);
        }
        var font = Math.Max(Ui.Text(15), (int)Math.Ceiling(15 / view.Scale));
        button.AddThemeFontSizeOverride("font_size", font);
        var height = Math.Max(50f, button.GetMinimumSize().Y);
        button.CustomMinimumSize = new Vector2(0, height);
        if (shell) return;
        var room = view.Bounds;
        button.Size = new Vector2(Math.Min(338, room.Size.X * .40f), height);
        float left = (_hudNavigationPanel?.GetGlobalRect().End.X ?? room.Position.X) + 10f;
        var top = room.Position.Y + Math.Min(112f, room.Size.Y * .19f);
        button.Position = new Vector2(left, top).Clamp(room.Position, room.End - button.Size);
    }

    private void HideEventReminder()
    {
        if (!_reminderStamp.HasValue) return;
        _reminderStamp = null;
        _eventReminder.Hide();
    }

    private void ClearEventWindow()
    {
        _eventOpenRequested = false;
        _eventLayer?.Hide();
        HideEventReminder();
        _eventDragging = false;
        _shownEvent = null;
    }

    private static bool HasEventDeadline(PendingCampaignEvent item) => item.ExpiresDay is > 0 and < int.MaxValue;
}
