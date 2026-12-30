// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private Button _eventFold, _eventReminder;
    private (int Day, int Language, int End, bool Shell, EventViewport View)? _reminderStamp;
    private bool _reminderDockQueued;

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
        // The narrow order layout can hide the entire reports column while the
        // decision is folded. Wait until its containers finish arranging.
        if (_armyPanel != null) _armyPanel.VisibilityChanged += QueueReminderDock;
        if (_orderTabs != null) _orderTabs.ItemRectChanged += QueueReminderDock;
        if (_planningBar != null) _planningBar.VisibilityChanged += QueueReminderDock;
        if (_shell?.Context.ReportsRoot is { } reports) reports.VisibilityChanged += QueueReminderDock;
        return button;
    }

    private void QueueReminderDock()
    {
        if (!_reminderStamp.HasValue || _reminderDockQueued) return;
        _reminderDockQueued = true;
        Callable.From(RefreshReminderDock).CallDeferred();
    }

    private void RefreshReminderDock()
    {
        _reminderDockQueued = false;
        if (_reminderStamp is { } stamp && IsInsideTree())
            PlaceEventReminder(_eventReminder, stamp.Shell, stamp.View);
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
        button.Text = _eventHeading.Reminder(world, item, action);
        button.AccessibilityName = button.Text;
        button.TooltipText = Ui.Tip(button.Text + "\n" + Loc.Get("event.fold.tip"));
        PlaceEventReminder(button, shell, view);
        button.Show();
    }

    private void PlaceEventReminder(Button button, bool shell, EventViewport view)
    {
        bool orders = OrdersCoverReports(shell);
        bool inReports = shell && !orders;
        Control host = inReports ? _shell.Alerts.EventDock : _hudLayer;
        if (button.GetParent() != host)
        {
            button.GetParent()?.RemoveChild(button);
            host.AddChild(button);
        }
        var font = Math.Max(Ui.Text(15), (int)Math.Ceiling(15 / view.Scale));
        button.AddThemeFontSizeOverride("font_size", font);
        var height = Math.Max(50f, button.GetMinimumSize().Y);
        button.CustomMinimumSize = new Vector2(0, height);
        if (inReports) return;
        var room = view.Bounds;
        button.Size = new Vector2(Math.Min(338, room.Size.X * .40f), height);
        var top = room.Position.Y + Math.Min(112f, room.Size.Y * .19f);
        if (orders && _orderTabs.IsVisibleInTree()) top = Math.Max(top, _orderTabs.GetGlobalRect().End.Y + 6);
        float left = ReminderLeft(room, orders, button.Size.X);
        button.Position = new Vector2(left, top).Clamp(room.Position, room.End - button.Size);
    }

    private bool OrdersCoverReports(bool shell) =>
        UseOrdersDrawers && (shell ? !_shell.Context.ReportsRoot.Visible : ClassicReportsCovered);

    private float ReminderLeft(Rect2 room, bool orders, float width)
    {
        if (orders) return room.End.X - width - 10;
        var left = (_hudNavigationPanel?.GetGlobalRect().End.X ?? room.Position.X) + 10;
        if (_armyPanel?.IsVisibleInTree() == true)
            left = Math.Max(left, _armyPanel.GetGlobalRect().End.X + 10);
        return left;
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
        _eventHeading.Clear();
        _shownEvent = null;
    }

    private static bool HasEventDeadline(PendingCampaignEvent item) => item.ExpiresDay is > 0 and < int.MaxValue;
}
