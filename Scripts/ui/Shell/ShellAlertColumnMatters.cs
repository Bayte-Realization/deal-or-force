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
        hc.Add(row.Capital); hc.Add(row.ConfirmedDay); hc.Add(row.Score);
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
        free = ReserveSiblings(free, _sheetStack, _alertRows);
        free = ReserveSiblings(free, _alertRows, _priorities);
        _priorities.CustomMinimumSize = new Vector2(0, Math.Clamp(free, 0f, _matterRowsHeight));
    }

    private static float ReserveSiblings(float free, VBoxContainer parent, Control flexible)
    {
        foreach (var node in parent.GetChildren())
            if (node is Control { Visible: true } child && child != flexible)
                free -= child.GetCombinedMinimumSize().Y;
        return free;
    }

    // Both scroll areas share the same frame and two fixed controls. Reserve
    // their measured height first so a third priority cannot lose its reason.
    private float FixedColumnHeight => _sheet.GetThemeStylebox("panel").GetMinimumSize().Y +
        _outlinerTopRule.GetCombinedMinimumSize().Y + _outlinerToggleBtn.GetCombinedMinimumSize().Y;

    /// <summary>The open list shares the column with the priorities and Watching.</summary>
    private float RestHeight(ShellAlertSnapshot snap)
    {
        // With only snoozed matters left, HiddenRow already occupies the toggle's
        // place. BuildMatterRows creates no scrolling list below it.
        if (snap.Rest.Count == 0) return 0f;
        var rows = snap.Rest.Count + (HiddenCount > 0 ? 1 : 0);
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
        if (snap.Alerts.Count > 0) BuildPriorityRows(snap.Alerts);
        if (!HasMoreRow(snap)) { _moreOpen = false; return; }
        if (snap.Alerts.Count > 0) AddMatterRule(_alertRows, snap.Alerts.Count);
        if (snap.Rest.Count == 0) { _alertRows.AddChild(HiddenRow()); return; }
        _alertRows.AddChild(MoreRow(snap.Rest.Count));
        if (_moreOpen) BuildRemainingRows(snap);
    }

    private void BuildPriorityRows(IReadOnlyList<ShellAlertEntry> alerts)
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
        for (var i = 0; i < alerts.Count; i++)
        {
            if (i > 0) AddMatterRule(priorities, i);
            priorities.AddChild(MatterRow(alerts[i], withWhy: true));
        }
        _matterRowsHeight = priorities.GetCombinedMinimumSize().Y;
    }

    private void BuildRemainingRows(ShellAlertSnapshot snap)
    {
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

    // Measurement and construction must reserve the same icon, gaps and severity mark.
    private readonly struct MatterMetrics(bool compact)
    {
        internal const int Stripe = 3, Mark = 12;
        internal readonly int Inset = compact ? 8 : 10;
        internal readonly int Right = compact ? 8 : 12;
        internal readonly int Gap = compact ? 5 : 7;
        internal readonly int Icon = compact ? 16 : 20;
        internal readonly int TitleSize = compact ? 13 : 14;
        internal readonly int DetailSize = compact ? 11 : 13;
        internal readonly int LineGap = compact ? 0 : 1;

        internal float TextWidth(float width, int scrollbar) =>
            width - Inset - Right - Stripe - Icon - Mark - 3 * Gap - scrollbar;
    }

    /// <summary>The title and reason share a left edge. Reading a row changes its mark without moving its text.</summary>
    private Button MatterRow(ShellAlertEntry item, bool withWhy)
    {
        var compact = _profile?.Compact ?? false;
        var rowH = withWhy ? MatterRowHeight : RestRowHeight;
        var why = string.IsNullOrEmpty(item.Why) ? item.Summary : item.Why;
        var metrics = new MatterMetrics(compact);
        var labels = MatterLabels(item, why, withWhy, metrics);
        if (withWhy && _profile is not null)
            rowH = MathF.Max(rowH, MeasurePriority(labels, MatterTail(item), metrics));

        var name = withWhy ? "ShellMatter_" + SafeName(item.Id) : "ShellMatterRest_" + SafeName(item.Id);
        var button = MakeRowButton(name, rowH);
        BindMatterInput(button, item);
        DescribeMatter(button, item, why);

        var content = BuildMatterContent(button, item, metrics, rowH);
        AddMatterLabels(content, item, metrics, labels);
        AddMatterMarks(content, item, compact);
        return button;
    }

    private (Label Title, Label Reason) MatterLabels(ShellAlertEntry item, string why, bool withWhy, in MatterMetrics metrics)
    {
        var face = item.IsViewed ? "shell.serif" : "shell.serif_semibold";
        var title = MakeLabel(item.Title, face, metrics.TitleSize,
            item.IsViewed ? "shell.paper_muted" : "shell.paper", clip: true, expand: true);
        // The 44px touch overflow can show the danger or holder without a hover.
        var showReason = withWhy || MattersTouch &&
            (item.Capital.Active || item.Id.StartsWith("presence:", StringComparison.Ordinal));
        var reason = showReason && !string.IsNullOrEmpty(why)
            ? MakeLabel(why, "shell.sans", metrics.DetailSize, "shell.paper_muted", clip: true, expand: true)
            : null;
        return (title, reason);
    }

    private float MeasurePriority((Label Title, Label Reason) labels, string deadline, in MatterMetrics metrics)
    {
        // Only the title shares its line with the deadline. Reserve the scrollbar
        // on a short screen when another list is expanded.
        var reserve = _moreOpen || _outlinerOpen ? 16 : 0;
        var available = metrics.TextWidth(_profile.AlertColumn.W, reserve);
        var titleWidth = available;
        if (!string.IsNullOrEmpty(deadline))
            titleWidth -= metrics.Gap + _ctx.Font("shell.sans", true).GetStringSize(deadline,
                fontSize: Ui.Text(metrics.DetailSize)).X;
        var height = FitMatterText(labels.Title, titleWidth);
        if (labels.Reason is not null) height += FitMatterText(labels.Reason, available);
        return height + 6f;
    }

    private void BindMatterInput(Button button, ShellAlertEntry item)
    {
        button.Pressed += () =>
        {
            if (button.IsInsideTree() && ReferenceEquals(_mattersWorld, _ctx.World)) FollowMatter(item);
        };
        button.GuiInput += input => SnoozeMatter(button, item, input);
    }

    private void SnoozeMatter(Button button, ShellAlertEntry item, InputEvent input)
    {
        if (input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right } || !item.Snoozable) return;
        var world = _ctx.World;
        if (world is null || !button.IsInsideTree()) return;
        if (!ReferenceEquals(world, _mattersWorld)) return;
        _snoozes.Hide(new CampaignAlert(item.Id, CampaignAlertGroup.Should, item.Title, item.Summary, item.Route, item.TargetId),
            world.ElapsedDays, 7, item.Capital);
        _localMutationRev++;
        Refresh();
        button.AcceptEvent();
    }

    private void DescribeMatter(Button button, ShellAlertEntry item, string why)
    {
        var tip = string.Equals(why, item.Summary, StringComparison.Ordinal) || string.IsNullOrEmpty(item.Summary)
            ? $"{item.Title}\n{why}" : $"{item.Title}\n{why}\n{item.Summary}";
        if (item.Capital.Active)
        {
            var action = Loc.Get(item.RouteKind == "Place" ? "capital.briefing.place" : "capital.briefing.war");
            if (item.ConfirmedDay >= 0)
                action += " · " + Loc.Format("capital.briefing.read", ShellMessageModalView.DispatchDate(_ctx.World, item.ConfirmedDay));
            button.AccessibilityDescription = action;
            tip += "\n" + action;
        }
        button.TooltipText = Ui.Tip(item.Snoozable ? $"{tip}\n{Loc.Get("Right-click: hide temporarily.")}" : tip);
        button.AccessibilityName = (item.Title + " " + MatterTail(item)).TrimEnd() + ". " + why;
    }

    private HBoxContainer BuildMatterContent(Button button, ShellAlertEntry item, in MatterMetrics metrics, float height)
    {
        var content = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore, ClipContents = true };
        content.AddThemeConstantOverride("separation", metrics.Gap);
        content.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        content.OffsetLeft = metrics.Inset;
        content.OffsetRight = -metrics.Right;
        button.AddChild(content);

        content.AddChild(new ColorRect
        {
            CustomMinimumSize = new Vector2(MatterMetrics.Stripe, height - 10f), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            Color = SeverityTint(item.Severity, iconTint: false), MouseFilter = Control.MouseFilterEnum.Ignore
        });
        content.AddChild(new TextureRect
        {
            Texture = _ctx.Icon(ResolveAlertIcon(item)), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(metrics.Icon, metrics.Icon),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, Modulate = SeverityTint(item.Severity, iconTint: true),
            MouseFilter = Control.MouseFilterEnum.Ignore
        });
        return content;
    }

    private void AddMatterLabels(HBoxContainer content, ShellAlertEntry item, in MatterMetrics metrics,
        (Label Title, Label Reason) labels)
    {
        var lines = new VBoxContainer
        {
            MouseFilter = Control.MouseFilterEnum.Ignore, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            Alignment = BoxContainer.AlignmentMode.Center, ClipContents = true
        };
        lines.AddThemeConstantOverride("separation", metrics.LineGap);
        content.AddChild(lines);

        var head = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        head.AddThemeConstantOverride("separation", metrics.Gap);
        lines.AddChild(head);
        head.AddChild(labels.Title);
        AddMatterTail(head, item, metrics);
        if (labels.Reason is not null)
        {
            labels.Reason.Name = "ShellMatterWhy";
            lines.AddChild(labels.Reason);
        }
    }

    private void AddMatterTail(HBoxContainer head, ShellAlertEntry item, in MatterMetrics metrics)
    {
        var tail = MatterTail(item);
        if (string.IsNullOrEmpty(tail)) return;
        var label = MakeLabel(tail, "shell.sans", metrics.DetailSize, TailColour(item),
            tabular: true, align: HorizontalAlignment.Right);
        if (!string.IsNullOrEmpty(item.Score.Text)) label.Name = "ShellWarScore";
        head.AddChild(label);
    }

    private static string MatterTail(ShellAlertEntry item)
    {
        if (string.IsNullOrEmpty(item.Score.Text)) return item.DeadlineLabel;
        if (string.IsNullOrEmpty(item.DeadlineLabel)) return item.Score.Text;
        return $"{item.Score.Text} · {item.DeadlineLabel}";
    }

    private static string TailColour(ShellAlertEntry item) => item.Score.Advantage switch
    {
        > 0 => "shell.state.positive",
        < 0 => "shell.state.negative_text",
        _ => DeadlineColour(item.Severity)
    };

    private static string DeadlineColour(ShellAlertSeverity severity) => severity switch
    {
        ShellAlertSeverity.Critical => "shell.state.negative_text",
        ShellAlertSeverity.Warning => "shell.state.warning_text",
        _ => "shell.paper"
    };

    private void AddMatterMarks(HBoxContainer content, ShellAlertEntry item, bool compact)
    {
        var marks = new VBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.Center, MouseFilter = Control.MouseFilterEnum.Ignore
        };
        marks.AddThemeConstantOverride("separation", 0);
        content.AddChild(marks);
        var mark = new Label
        {
            Text = item.Severity switch { ShellAlertSeverity.Critical => "●", ShellAlertSeverity.Warning => "▲", _ => "◆" },
            CustomMinimumSize = new Vector2(MatterMetrics.Mark, 0), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, MouseFilter = Control.MouseFilterEnum.Ignore
        };
        mark.AddThemeFontSizeOverride("font_size", Ui.Text(compact ? 10 : 11));
        mark.AddThemeColorOverride("font_color", SeverityTint(item.Severity, iconTint: false));
        marks.AddChild(mark);
        if (item.IsViewed) marks.AddChild(TickSlot(compact));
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
            CustomMinimumSize = new Vector2(MatterMetrics.Mark, compact ? 10 : 12),
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, Modulate = Ui.Colour("shell.tick_ink"), MouseFilter = Control.MouseFilterEnum.Ignore
        };
    }

    private Button MoreRow(int count)
    {
        var text = _moreOpen ? Loc.Get("matter.less") : Loc.Format("matter.more", count);
        var button = FoldRow("ShellMattersMore", text, _moreOpen ? "▾" : "▸", Loc.Get("matter.more_tip"));
        button.Pressed += ToggleMoreMatters;
        return button;
    }

    private void ToggleMoreMatters()
    {
        _moreOpen = !_moreOpen;
        _ctx.PlayCue?.Invoke("shell_drawer_slide");
        _localMutationRev++;
        Refresh();
    }

    private Button HiddenRow()
    {
        var button = FoldRow("ShellMattersHidden", Loc.Format("matter.hidden", HiddenCount), "", "");
        button.Pressed += RestoreHiddenMatters;
        return button;
    }

    private void RestoreHiddenMatters()
    {
        _snoozes.Clear();
        _ctx.PlayCue?.Invoke("ui_select");
        _localMutationRev++;
        Refresh();
    }

    private Button FoldRow(string name, string text, string arrow, string tip)
    {
        var compact = _profile?.Compact ?? false;
        var btn = MakeRowButton(name, RestRowHeight);
        if (tip.Length > 0) btn.TooltipText = Ui.Tip(tip);
        btn.AccessibilityName = text;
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
        OpenMatterTarget(item);
        Refresh();
    }

    private void OpenMatterTarget(ShellAlertEntry item)
    {
        if (item.Id == "obs_movements") RouteTopic("Movements", -1);
        else if (item.RouteKind.Length > 0)
        {
            if (!TryFocusReportedCapital(item)) RouteTopic(item.RouteKind, item.TargetId);
        }
        else if (item.IsNextHint)
            RouteTopic(item.Id switch { "next:time" => "Space", "next:build" => "Economy", _ => RouteOfEntry(item.Route) }, item.TargetId);
        else if (item.Route == CampaignAlertRoute.War || _ctx.FollowAlert is null) RouteTopic(RouteOfEntry(item.Route), item.TargetId);
        else _ctx.FollowAlert(item.Id);
    }

    private bool TryFocusReportedCapital(ShellAlertEntry item)
    {
        if (item.RouteKind != "Place" || !item.Capital.Active) return false;
        if (_ctx.FocusLatLon is not { } focus) return false;
        // The city in the report is the legal capital. The government may have evacuated elsewhere.
        var capital = _ctx.World.NationById(item.TargetId);
        if (capital is null || capital.CapitalProvinceId != item.Capital.Province) return false;
        if (!HasCapitalCoordinates(capital)) return false;
        focus(capital.CapitalLatitude, capital.CapitalLongitude, 5.5f);
        return true;
    }

    private static bool HasCapitalCoordinates(Nation capital) =>
        float.IsFinite(capital.CapitalLatitude) && float.IsFinite(capital.CapitalLongitude) &&
        (capital.CapitalLatitude != 0f || capital.CapitalLongitude != 0f);

    private static string SafeName(string id) => id.Replace(':', '_').Replace('.', '_').Replace('/', '_');
}
