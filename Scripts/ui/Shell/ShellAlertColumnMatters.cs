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
    private float _matterRowsHeight;
    private ScrollContainer _priorities;

    private bool MattersTouch => _profile?.TouchMode ?? false;
    private float MatterRowHeight => MattersTouch ? (_outlinerOpen || _moreOpen ? 48f : 54f) : _profile?.Compact == true ? 44f : 50f;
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
        hc.Add(row.Capital); hc.Add(row.ConfirmedDay);
        hc.Add(row.TopicKey); hc.Add(row.Title); hc.Add(row.Why); hc.Add(row.IsViewed); hc.Add(row.DeadlineLabel); hc.Add(row.Severity);
    }

    /// <summary>
    /// What was ticked or hidden belongs to one seat of one world. A watcher has no seat: a played
    /// country's memory waits for its player to come back and is never shown to the watcher.
    /// </summary>
    private void SyncMattersSeat(Campaign world, Nation player, bool observing)
    {
        var changedMode = _mattersObserving != observing;
        _mattersObserving = observing;
        if (changedMode)
        {
            _capitalReads.Clear();
            _briefingOpen = _outlinerOpen = _moreOpen = false;
            _hasPreSnapHash = _hasSnapHash = false;
            ApplyBriefingLayout();
        }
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
        _capitalReads.Clear();
        _moreOpen = false;
        _briefingOpen = false;
        _outlinerOpen = false;
        ApplyBriefingLayout();
        _localMutationRev++;
    }

    private int HiddenCount => _mattersObserving ? 0 : _snoozes.Count;

    private bool HasMoreRow(ShellAlertSnapshot snap) => snap.Rest.Count > 0 || HiddenCount > 0;

    /// <summary>The height of everything above the "Watching" row, open list included.</summary>
    private float MattersHeight(ShellAlertSnapshot snap)
    {
        var height = _matterRowsHeight;
        if (HasMoreRow(snap)) height += RestRowHeight + 4f;
        return height + (_moreOpen ? RestHeight(snap) : 0f);
    }

    private float ColumnHeight(ShellLayoutProfile profile)
    {
        var bottom = SettingsCatalog.Flag("ui_shell_minimap") ? ShellLayout.MinimapRect(profile).Y : profile.MapBar.Y;
        return MathF.Max(72f, MathF.Min(profile.AlertColumn.H, bottom - profile.AlertColumn.Y - 6f));
    }

    // Keep the two toggles outside the scrolling area. A long translation or larger
    // phone text can make the priorities taller than the space above the minimap.
    private void FitPriorities(float columnHeight)
    {
        if (_priorities is null || !_sheetStack.Visible) return;
        var free = columnHeight - _sheet.GetThemeStylebox("panel").GetMinimumSize().Y -
            BriefingHeight(_profile.Compact);
        foreach (var node in _sheetStack.GetChildren())
            if (node is Control { Visible: true } child && child != _alertRows)
                free -= child.GetCombinedMinimumSize().Y;
        foreach (var node in _alertRows.GetChildren())
            if (node is Control { Visible: true } child && child != _priorities)
                free -= child.GetCombinedMinimumSize().Y;
        _priorities.CustomMinimumSize = new Vector2(0, Math.Clamp(free, 0f, _matterRowsHeight));
    }

    // Both scroll areas share the same frame and two fixed controls. Reserve
    // their measured height first so a third priority cannot lose its reason.
    private float FixedColumnHeight => _sheet.GetThemeStylebox("panel").GetMinimumSize().Y +
        _outlinerTopRule.GetCombinedMinimumSize().Y + _outlinerToggleBtn.GetCombinedMinimumSize().Y;

    /// <summary>The open list shares the column with the priorities and Watching.</summary>
    private float RestHeight(ShellAlertSnapshot snap)
    {
        var rows = snap.Rest.Count + (HiddenCount > 0 ? 1 : 0);
        if (rows == 0) return 0f;
        var compact = _profile?.Compact ?? false;
        var column = _profile is null ? 360f : ColumnHeight(_profile);
        var above = BriefingHeight(compact) +
                    _matterRowsHeight + RestRowHeight + 4f;
        var below = FixedColumnHeight + (_outlinerOpen ? 92f : 0f);
        var wholeRows = MathF.Floor((column - above - below) / RestRowHeight);
        return RestRowHeight * Math.Clamp(wholeRows, 1f, rows);
    }

    private void BuildMatterRows(ShellAlertSnapshot snap)
    {
        _matterRowsHeight = 0f;
        _priorities = null;
        if (snap.Alerts.Count > 0)
        {
            _priorities = new ScrollContainer
            {
                Name = "ShellMatterPriorities", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
                VerticalScrollMode = ScrollContainer.ScrollMode.Auto
            };
            _alertRows.AddChild(_priorities);
            var priorities = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            priorities.AddThemeConstantOverride("separation", 0);
            _priorities.AddChild(priorities);
            for (var i = 0; i < snap.Alerts.Count; i++)
            {
                if (i > 0) AddMatterRule(priorities, i);
                var row = MatterRow(snap.Alerts[i], withWhy: true);
                priorities.AddChild(row);
            }
            _matterRowsHeight = priorities.GetCombinedMinimumSize().Y;
        }
        if (!HasMoreRow(snap)) { _moreOpen = false; return; }
        if (snap.Alerts.Count > 0) AddMatterRule(_alertRows, snap.Alerts.Count);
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

    private void AddMatterRule(VBoxContainer parent, int seed)
    {
        var compact = _profile?.Compact ?? false;
        var pad = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        pad.AddThemeConstantOverride("margin_left", compact ? 12 : 16);
        pad.AddThemeConstantOverride("margin_right", compact ? 10 : 12);
        pad.AddChild(ShellContext.CreateRuledLine(7 + seed * 3, "shell.ruled_ink", 1.35f, 4f));
        parent.AddChild(pad);
    }

    /// <summary>The title and reason share a left edge. Reading a row changes its mark without moving its text.</summary>
    private Button MatterRow(ShellAlertEntry item, bool withWhy)
    {
        var compact = _profile?.Compact ?? false;
        var rowH = withWhy ? MatterRowHeight : RestRowHeight;
        var why = string.IsNullOrEmpty(item.Why) ? item.Summary : item.Why;
        var inset = compact ? 8 : 10;
        var right = compact ? 8 : 12;
        var gap = compact ? 5 : 7;
        var iconSize = compact ? 16 : 20;
        var face = item.IsViewed ? "shell.serif" : "shell.serif_semibold";
        var titleSize = compact ? 13 : 14;
        var whySize = compact ? 11 : 13;
        var deadlineSize = compact ? 11 : 13;
        var title = MakeLabel(item.Title, face, titleSize,
            item.IsViewed ? "shell.paper_muted" : "shell.paper", clip: true, expand: true);
        // The 44px touch overflow can show the danger or holder without a hover.
        var reason = (withWhy || item.Capital.Active && MattersTouch) && !string.IsNullOrEmpty(why)
            ? MakeLabel(why, "shell.sans", whySize, "shell.paper_muted", clip: true, expand: true)
            : null;
        if (withWhy && _profile is not null)
        {
            // The deadline uses only the title line. Allow for the scrollbar on a short
            // screen when another list is expanded, without shrinking the player's text.
            var reserve = _moreOpen || _outlinerOpen ? 16 : 0;
            var available = _profile.AlertColumn.W - inset - right - 3 - iconSize - 12 - 3 * gap - reserve;
            var titleWidth = available;
            if (!string.IsNullOrEmpty(item.DeadlineLabel))
                titleWidth -= gap + _ctx.Font("shell.sans", true).GetStringSize(item.DeadlineLabel,
                    fontSize: Ui.Text(deadlineSize)).X;
            var height = FitMatterText(title, titleWidth);
            if (reason is not null) height += FitMatterText(reason, available);
            rowH = MathF.Max(rowH, height + 6f);
        }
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
            _snoozes.Hide(new CampaignAlert(item.Id, CampaignAlertGroup.Should, item.Title, item.Summary, item.Route, item.TargetId),
                world.ElapsedDays, 7, item.Capital);
            _localMutationRev++;
            Refresh();
            btn.AcceptEvent();
        };
        var tip = string.Equals(why, item.Summary, StringComparison.Ordinal) || string.IsNullOrEmpty(item.Summary)
            ? $"{item.Title}\n{why}" : $"{item.Title}\n{why}\n{item.Summary}";
        if (item.Capital.Active)
        {
            var action = Loc.Get(item.RouteKind == "Place" ? "capital.briefing.place" : "capital.briefing.war");
            if (item.ConfirmedDay >= 0)
                action += " · " + Loc.Format("capital.briefing.read", ShellMessageModalView.DispatchDate(_ctx.World, item.ConfirmedDay));
            btn.AccessibilityDescription = action;
            tip += "\n" + action;
        }
        btn.TooltipText = Ui.Tip(item.Snoozable ? $"{tip}\n{Loc.Get("Right-click: hide temporarily.")}" : tip);
        btn.AccessibilityName = item.Title + ". " + why;

        var h = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore, ClipContents = true };
        h.AddThemeConstantOverride("separation", gap);
        h.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        h.OffsetLeft = inset;
        h.OffsetRight = -right;
        btn.AddChild(h);

        // Crisp 3px severity accent bar along left edge of the row
        h.AddChild(new ColorRect
        {
            CustomMinimumSize = new Vector2(3f, rowH - 10f), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            Color = SeverityTint(item.Severity, iconTint: false), MouseFilter = Control.MouseFilterEnum.Ignore
        });
        h.AddChild(new TextureRect
        {
            Texture = _ctx.Icon(ResolveAlertIcon(item)), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(iconSize, iconSize),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, Modulate = SeverityTint(item.Severity, iconTint: true),
            MouseFilter = Control.MouseFilterEnum.Ignore
        });

        var lines = new VBoxContainer
        {
            MouseFilter = Control.MouseFilterEnum.Ignore, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            Alignment = BoxContainer.AlignmentMode.Center, ClipContents = true
        };
        lines.AddThemeConstantOverride("separation", compact ? 0 : 1);
        h.AddChild(lines);

        var head = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        head.AddThemeConstantOverride("separation", gap);
        lines.AddChild(head);
        head.AddChild(title);
        if (!string.IsNullOrEmpty(item.DeadlineLabel))
            head.AddChild(MakeLabel(item.DeadlineLabel, "shell.sans", deadlineSize,
                item.Severity switch
                {
                    ShellAlertSeverity.Critical => "shell.state.negative_text",
                    ShellAlertSeverity.Warning => "shell.state.warning_text",
                    _ => "shell.paper"
                },
                tabular: true, align: HorizontalAlignment.Right));
        if (reason is not null)
        {
            reason.Name = "ShellMatterWhy";
            lines.AddChild(reason);
        }

        var marks = new VBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.Center, MouseFilter = Control.MouseFilterEnum.Ignore
        };
        marks.AddThemeConstantOverride("separation", 0);
        h.AddChild(marks);
        var mark = new Label
        {
            Text = item.Severity switch { ShellAlertSeverity.Critical => "●", ShellAlertSeverity.Warning => "▲", _ => "◆" },
            CustomMinimumSize = new Vector2(12, 0), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, MouseFilter = Control.MouseFilterEnum.Ignore
        };
        mark.AddThemeFontSizeOverride("font_size", Ui.Text(compact ? 10 : 11));
        mark.AddThemeColorOverride("font_color", SeverityTint(item.Severity, iconTint: false));
        marks.AddChild(mark);
        if (item.IsViewed) marks.AddChild(TickSlot(compact));
        return btn;
    }

    private static float FitMatterText(Label label, float width)
    {
        var font = label.GetThemeFont("font");
        var measured = font.GetStringSize(label.Text, fontSize: label.GetThemeFontSize("font_size"));
        var height = MathF.Ceiling(measured.Y);
        if (measured.X <= width - 1f) return height;
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.MaxLinesVisible = 2;
        label.AddThemeConstantOverride("line_spacing", 0);
        label.CustomMinimumSize = new Vector2(0, height * 2f);
        return height * 2f;
    }

    private Control TickSlot(bool compact)
    {
        return new TextureRect
        {
            Name = "ShellMatterViewed", Texture = _ctx.Icon("icon_shell_tick"), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            CustomMinimumSize = new Vector2(12, compact ? 10 : 12),
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, Modulate = Ui.Colour("shell.tick_ink"), MouseFilter = Control.MouseFilterEnum.Ignore
        };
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
        if (arrow.Length > 0) row.AddChild(MakeLabel(arrow, "shell.sans", 14, "shell.brass_hi"));
        btn.AddChild(row);
        return btn;
    }

    /// <summary>Where a matter is dealt with: the world's where its row says, a country's where the alert itself leads.</summary>
    private void FollowMatter(ShellAlertEntry item)
    {
        if (item.Capital.Active) _capitalReads.Confirm(item, _ctx.World.ElapsedDays);
        else if (!_mattersObserving) _viewedAlerts.Add(item.TopicKey);
        _localMutationRev++;
        _ctx.PlayCue?.Invoke("ui_select");
        if (item.Id == "obs_movements") RouteTopic("Movements", -1);
        else if (item.RouteKind == "Place" && item.Capital.Active && _ctx.FocusLatLon is { } focus &&
            _ctx.World.NationById(item.TargetId) is { } capital && capital.CapitalProvinceId == item.Capital.Province &&
            float.IsFinite(capital.CapitalLatitude) && float.IsFinite(capital.CapitalLongitude) &&
            (capital.CapitalLatitude != 0f || capital.CapitalLongitude != 0f))
            // The city in the report is the legal capital. The government may have evacuated elsewhere.
            focus(capital.CapitalLatitude, capital.CapitalLongitude, 5.5f);
        else if (item.RouteKind.Length > 0) RouteTopic(item.RouteKind, item.TargetId);
        else if (item.IsNextHint)
            RouteTopic(item.Id switch { "next:time" => "Space", "next:build" => "Economy", _ => RouteOfEntry(item.Route) }, item.TargetId);
        else if (item.Route == CampaignAlertRoute.War || _ctx.FollowAlert is null) RouteTopic(RouteOfEntry(item.Route), item.TargetId);
        else _ctx.FollowAlert(item.Id);
        Refresh();
    }

    private static string SafeName(string id) => id.Replace(':', '_').Replace('.', '_').Replace('/', '_');
}
