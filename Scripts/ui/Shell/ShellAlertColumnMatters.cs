using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

/// <summary>
/// The matters of the alert column: the three that cost most if they are left, each with one line
/// on why it counts now, and every other one behind a single "More" row with their count. The
/// order is MatterRanking's (common/attention); here it is only drawn. Nothing is out of reach:
/// the row opens the rest in the same order, and what a player has hidden comes back from its end.
/// </summary>
internal sealed partial class ShellAlertColumnView
{
    private bool _moreOpen, _mattersObserving;
    private Campaign _mattersWorld;
    private int _mattersSeat = int.MinValue;

    private bool MattersTouch => _profile?.TouchMode ?? false;
    private float MatterRowHeight => MattersTouch ? 54f : _profile?.Compact == true ? 44f : 50f;
    private float RestRowHeight => MattersTouch ? 44f : _profile?.Compact == true ? 28f : 32f;

    private void HashMatters(ShellAlertSnapshot snap, ref HashCode hc)
    {
        hc.Add(_moreOpen); hc.Add(HiddenCount);
        hc.Add(snap.Alerts.Count); hc.Add(snap.Rest.Count);
        for (var i = 0; i < snap.Alerts.Count; i++) HashRow(snap.Alerts[i], ref hc);
        if (!_moreOpen) return;
        for (var i = 0; i < snap.Rest.Count; i++) HashRow(snap.Rest[i], ref hc);
    }

    private static void HashRow(ShellAlertEntry row, ref HashCode hc)
    {
        hc.Add(row.Id); hc.Add(row.TargetId); hc.Add(row.Route); hc.Add(row.RouteKind);
        hc.Add(row.IsNextHint); hc.Add(row.Snoozable); hc.Add(row.Summary);
        hc.Add(row.TopicKey); hc.Add(row.Title); hc.Add(row.Why); hc.Add(row.IsViewed); hc.Add(row.DeadlineLabel); hc.Add(row.Severity);
    }

    /// <summary>
    /// What was ticked or hidden belongs to one seat of one world. A watcher has no seat: a played
    /// country's memory waits for its player to come back and is never shown to the watcher.
    /// </summary>
    private void SyncMattersSeat(Campaign world, Nation player, bool observing)
    {
        _mattersObserving = observing;
        var seat = observing || player is null ? _mattersSeat : player.Id;
        if (ReferenceEquals(world, _mattersWorld) && seat == _mattersSeat) return;
        // The text of a restored alert can be identical to its predecessor
        // while its destination and the day to snooze from belong to a new world.
        _hasPreSnapHash = false;
        _hasSnapHash = false;
        _mattersWorld = world;
        _mattersSeat = observing || player is null ? int.MinValue : player.Id;
        _snoozes.Clear();
        _viewedAlerts.Clear();
        _moreOpen = false;
        _localMutationRev++;
    }

    private int HiddenCount => _mattersObserving ? 0 : _snoozes.Count;

    private bool HasMoreRow(ShellAlertSnapshot snap) => snap.Rest.Count > 0 || HiddenCount > 0;

    /// <summary>The height of everything above the "Watching" row, open list included.</summary>
    private float MattersHeight(ShellAlertSnapshot snap)
    {
        var height = snap.Alerts.Count * (MatterRowHeight + 4f);
        if (HasMoreRow(snap)) height += RestRowHeight + 4f;
        return height + (_moreOpen ? RestHeight(snap) : 0f);
    }

    /// <summary>
    /// How tall the open list may be: its rows, or what the column has left for them - and never
    /// so little that two of them do not show.
    /// </summary>
    private float RestHeight(ShellAlertSnapshot snap)
    {
        var rows = snap.Rest.Count + (HiddenCount > 0 ? 1 : 0);
        if (rows == 0) return 0f;
        var compact = _profile?.Compact ?? false;
        var column = _profile?.AlertColumn.H ?? 360f;
        var above = (_inboxBar.IsVisible ? ShellInboxBarView.HeightForLayout(compact) : 0f) +
                    snap.Alerts.Count * (MatterRowHeight + 4f) + RestRowHeight + 4f;
        var below = 40f + (_outlinerOpen ? 92f : 0f);
        return MathF.Min(rows * RestRowHeight, MathF.Max(RestRowHeight * 2f, column - above - below));
    }

    private void BuildMatterRows(ShellAlertSnapshot snap)
    {
        for (var i = 0; i < snap.Alerts.Count; i++)
        {
            if (i > 0) AddMatterRule(i);
            _alertRows.AddChild(MatterRow(snap.Alerts[i], withWhy: true));
        }
        if (!HasMoreRow(snap)) { _moreOpen = false; return; }
        if (snap.Alerts.Count > 0) AddMatterRule(snap.Alerts.Count);
        if (snap.Rest.Count == 0) { _alertRows.AddChild(HiddenRow()); return; }
        _alertRows.AddChild(MoreRow(snap.Rest.Count));
        if (!_moreOpen) return;

        var scroll = new ScrollContainer
        {
            Name = "ShellMattersRest", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto, CustomMinimumSize = new Vector2(0, RestHeight(snap))
        };
        _alertRows.AddChild(scroll);
        var list = new VBoxContainer { Name = "ShellMattersRestRows", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        list.AddThemeConstantOverride("separation", 0);
        scroll.AddChild(list);
        for (var i = 0; i < snap.Rest.Count; i++) list.AddChild(MatterRow(snap.Rest[i], withWhy: false));
        if (HiddenCount > 0) list.AddChild(HiddenRow());
    }

    private void AddMatterRule(int seed)
    {
        var compact = _profile?.Compact ?? false;
        var pad = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        pad.AddThemeConstantOverride("margin_left", compact ? 12 : 16);
        pad.AddThemeConstantOverride("margin_right", compact ? 10 : 12);
        pad.AddChild(ShellContext.CreateRuledLine(7 + seed * 3, "shell.ruled_ink", 1.35f, 4f));
        _alertRows.AddChild(pad);
    }

    /// <summary>One matter: bar, tick, icon, title and deadline, and under them - on the sheet's own three - why it counts now.</summary>
    private Button MatterRow(ShellAlertEntry item, bool withWhy)
    {
        var compact = _profile?.Compact ?? false;
        var rowH = withWhy ? MatterRowHeight : RestRowHeight;
        var why = string.IsNullOrEmpty(item.Why) ? item.Summary : item.Why;
        var btn = MakeRowButton(withWhy ? "ShellMatter_" + SafeName(item.Id) : "ShellMatterRest_" + SafeName(item.Id), rowH);
        btn.Pressed += () =>
        {
            if (btn.IsInsideTree() && ReferenceEquals(_mattersWorld, _ctx.World)) FollowMatter(item);
        };
        btn.GuiInput += ev =>
        {
            if (ev is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right } || !item.Snoozable) return;
            var world = _ctx.World;
            if (world is null || !btn.IsInsideTree() || !ReferenceEquals(world, _mattersWorld)) return;
            _snoozes.Hide(new CampaignAlert(item.Id, CampaignAlertGroup.Should, item.Title, item.Summary, item.Route, item.TargetId), world.ElapsedDays, 7);
            _localMutationRev++;
            Refresh();
            btn.AcceptEvent();
        };
        var tip = string.Equals(why, item.Summary, StringComparison.Ordinal) || string.IsNullOrEmpty(item.Summary)
            ? $"{item.Title}\n{why}" : $"{item.Title}\n{why}\n{item.Summary}";
        btn.TooltipText = Ui.Tip(item.Snoozable ? $"{tip}\n{Loc.Get("Right-click: hide temporarily.")}" : tip);
        btn.AccessibilityName = item.Title + ". " + why;

        var h = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore, ClipContents = true };
        h.AddThemeConstantOverride("separation", compact ? 5 : 7);
        h.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        h.OffsetLeft = compact ? 4 : 6;
        h.OffsetRight = compact ? -6 : -8;
        btn.AddChild(h);

        // Crisp 3px severity accent bar along left edge of the row
        h.AddChild(new ColorRect
        {
            CustomMinimumSize = new Vector2(3f, rowH - 10f), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            Color = SeverityTint(item.Severity, iconTint: false), MouseFilter = Control.MouseFilterEnum.Ignore
        });

        var lines = new VBoxContainer
        {
            MouseFilter = Control.MouseFilterEnum.Ignore, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            Alignment = BoxContainer.AlignmentMode.Center, ClipContents = true
        };
        lines.AddThemeConstantOverride("separation", 0);
        h.AddChild(lines);

        var head = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        head.AddThemeConstantOverride("separation", compact ? 5 : 7);
        lines.AddChild(head);
        head.AddChild(TickSlot(item.IsViewed, compact));
        head.AddChild(new TextureRect
        {
            Texture = _ctx.Icon(ResolveAlertIcon(item)), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(compact ? 16 : 19, compact ? 16 : 19),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, Modulate = SeverityTint(item.Severity, iconTint: true), MouseFilter = Control.MouseFilterEnum.Ignore
        });
        head.AddChild(MakeLabel(item.Title, "shell.serif", compact ? 12 : 14,
            item.IsViewed ? "shell.paper_muted" : "shell.paper", clip: true, expand: true));
        if (!string.IsNullOrEmpty(item.DeadlineLabel))
            head.AddChild(MakeLabel(item.DeadlineLabel, "shell.sans", compact ? 11 : 13,
                item.Severity == ShellAlertSeverity.Critical ? "shell.state.negative_text" : "shell.paper",
                tabular: true, align: HorizontalAlignment.Right));
        var mark = new Label
        {
            Text = item.Severity switch { ShellAlertSeverity.Critical => "●", ShellAlertSeverity.Warning => "▲", _ => "◆" },
            CustomMinimumSize = new Vector2(12, 0), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, MouseFilter = Control.MouseFilterEnum.Ignore
        };
        mark.AddThemeFontSizeOverride("font_size", Ui.Text(compact ? 10 : 11));
        mark.AddThemeColorOverride("font_color", SeverityTint(item.Severity, iconTint: false));
        head.AddChild(mark);

        if (withWhy && !string.IsNullOrEmpty(why))
        {
            var pad = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            pad.AddThemeConstantOverride("margin_left", compact ? 3 : 4);
            var line = MakeLabel(why, "shell.sans", compact ? 11 : 12, "shell.paper_muted", clip: true, expand: true);
            line.Name = "ShellMatterWhy";
            pad.AddChild(line);
            lines.AddChild(pad);
        }
        return btn;
    }

    private Control TickSlot(bool viewed, bool compact)
    {
        var slot = new Control { CustomMinimumSize = new Vector2(compact ? 10 : 12, 18), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, MouseFilter = Control.MouseFilterEnum.Ignore };
        if (!viewed) return slot;
        var tick = new TextureRect
        {
            Texture = _ctx.Icon("icon_shell_tick"), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, Modulate = Ui.Colour("shell.tick_ink"), MouseFilter = Control.MouseFilterEnum.Ignore
        };
        tick.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        slot.AddChild(tick);
        return slot;
    }

    private Button MoreRow(int count) =>
        FoldRow("ShellMattersMore", _moreOpen ? Loc.Get("matter.less") : Loc.Format("matter.more", count), _moreOpen ? "▾" : "▸",
            Loc.Get("matter.more_tip"), () => { _moreOpen = !_moreOpen; _ctx.PlayCue?.Invoke("shell_drawer_slide"); });

    private Button HiddenRow() =>
        FoldRow("ShellMattersHidden", Loc.Format("matter.hidden", HiddenCount), "", "", () =>
        {
            _snoozes.Clear();
            _ctx.PlayCue?.Invoke("ui_select");
        });

    private Button FoldRow(string name, string text, string arrow, string tip, Action press)
    {
        var compact = _profile?.Compact ?? false;
        var btn = MakeRowButton(name, RestRowHeight);
        if (tip.Length > 0) btn.TooltipText = Ui.Tip(tip);
        btn.AccessibilityName = text;
        btn.Pressed += () => { press(); _localMutationRev++; Refresh(); };
        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        row.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        row.OffsetLeft = 12; row.OffsetRight = -12;
        row.AddChild(MakeLabel(text, "shell.serif_semibold", compact ? 12 : 13, "shell.paper_muted", tabular: true, clip: true, expand: true));
        if (arrow.Length > 0) row.AddChild(MakeLabel(arrow, "shell.sans", 12, "shell.paper_faint"));
        btn.AddChild(row);
        return btn;
    }

    /// <summary>Where a matter is dealt with: the world's where its row says, a country's where the alert itself leads.</summary>
    private void FollowMatter(ShellAlertEntry item)
    {
        _viewedAlerts.Add(item.TopicKey);
        _localMutationRev++;
        _ctx.PlayCue?.Invoke("ui_select");
        if (item.Id == "obs_movements") RouteTopic("Movements", -1);
        else if (item.RouteKind.Length > 0) RouteTopic(item.RouteKind, item.TargetId);
        else if (item.IsNextHint)
            RouteTopic(item.Id switch { "next:time" => "Space", "next:build" => "Economy", _ => RouteOfEntry(item.Route) }, item.TargetId);
        else if (item.Route == CampaignAlertRoute.War || _ctx.FollowAlert is null) RouteTopic(RouteOfEntry(item.Route), item.TargetId);
        else _ctx.FollowAlert(item.Id);
        Refresh();
    }

    private static string SafeName(string id) => id.Replace(':', '_').Replace('.', '_').Replace('/', '_');
}
