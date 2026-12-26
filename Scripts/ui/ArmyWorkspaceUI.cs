using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>One roster with a pinned heading and a separate, independently scrolling
/// command area. Roster and Orders use the same Orders page at different heights.</summary>
public partial class DealOrForceGame
{
    private static bool ArmyTouch => ArmyPointOrderUsesTouch;
    private static int RosterGap => ArmyTouch ? 1 : 2;
    private static int ArmyRowHeight => ArmyTouch ? 44 : 32;
    private static int ArmyCommandHeight => ArmyTouch ? 44 : 34;
    private PanelContainer _armyRosterFrame, _armyBanner;
    private Label _armyPostureCaption, _armyHqCaption;
    private HBoxContainer _armyRosterHeading;
    private HBoxContainer _armySections, _armyQuickActions;
    private VBoxContainer _armyOrderDetails;
    private Button _armyHalf;
    private Button _rosterPrevious, _rosterNext;
    private Control _rosterEdge;
    private readonly Button[] _armySectionButtons = new Button[5];
    private readonly Label[] _rosterHead = new Label[5];
    private bool _rosterOverview = true, _switchingArmyPage;
    private int _armyLayoutCount, _armyPageLanguage = -1, _paintedArmySection = -1;
    private static readonly string[] ArmySectionKeys =
    {
        "army.workspace.roster", "army.workspace.orders", "army.workspace.stance",
        "army.workspace.hq", "army.workspace.doctrines"
    };
    private static readonly string[] RosterCaptionKeys =
    {
        "shell.ws.army.col_div", "shell.ws.army.col_org", "shell.ws.army.col_str",
        "shell.ws.army.col_eqp", "shell.ws.army.col_state"
    };

    private void BuildArmySections(VBoxContainer shell)
    {
        _armySections = new HBoxContainer { Name = "ArmySections" };
        _armySections.AddThemeConstantOverride("separation", 3);
        shell.AddChild(_armySections);
        var names = new[] { "Roster", "Orders", "Stance", "HQ", "Doctrines" };
        for (int i = 0; i < _armySectionButtons.Length; i++)
        {
            int index = i;
            var button = new Button
            {
                Name = "ArmyPage" + names[i], FocusMode = FocusModeEnum.All,
                MouseDefaultCursorShape = CursorShape.PointingHand, SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, ArmyCommandHeight), ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
            };
            button.AddThemeFontOverride("font", PresentationFonts.For("shell.sans"));
            button.AddThemeFontSizeOverride("font_size", Ui.ChromeText(13));
            button.AddThemeStyleboxOverride("hover", Ui.ChromeBox("shell.plate_hover", 1f, "shell.brass_hi", padX: 2));
            button.AddThemeStyleboxOverride("pressed", Ui.ChromeBox("shell.well_top", 1f, "shell.brass_hi", padX: 2));
            button.Pressed += () => NavigateWorkspace(_armyPanel, () => OpenArmySection(index));
            _armySectionButtons[i] = button;
            _armySections.AddChild(button);
        }
        _armyPageLanguage = _paintedArmySection = -1;
        _armyPanel.Resized += FitArmyWorkspace;
    }

    private void BuildRosterHead(VBoxContainer host)
    {
        var row = _armyRosterHeading = new HBoxContainer { Name = "ArmyRosterHeading", ClipContents = true };
        row.AddThemeConstantOverride("separation", 4);
        host.AddChild(row);
        // Same columns as the rows, including the space for the battle shortcut.
        var widths = new[] { 0, 32, 30, 30, 80 + 4 + (ArmyTouch ? 44 : 24) };
        for (int i = 0; i < widths.Length; i++)
        {
            var label = Title("", 11, Ui.Colour("text.accent"));
            label.AutowrapMode = TextServer.AutowrapMode.Off;
            label.CustomMinimumSize = new Vector2(widths[i], 0);
            label.ClipText = true;
            label.SizeFlagsHorizontal = i == 0 ? SizeFlags.ExpandFill : SizeFlags.Fill;
            label.HorizontalAlignment = i == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            _rosterHead[i] = label;
            row.AddChild(label);
        }
        _rosterEdge = new Control { CustomMinimumSize = new Vector2(12, 0) };
        row.AddChild(_rosterEdge);
    }

    private Button RosterPageButton(bool next)
    {
        int side = ArmyCommandHeight;
        var button = new Button
        {
            Name = next ? "ArmyRosterNext" : "ArmyRosterPrevious", Text = next ? "↓" : "↑",
            CustomMinimumSize = new Vector2(side, side), Visible = false,
            MouseDefaultCursorShape = CursorShape.PointingHand, FocusMode = FocusModeEnum.All
        };
        button.AddThemeFontOverride("font", PresentationFonts.For("shell.sans"));
        button.AddThemeFontSizeOverride("font_size", Ui.ChromeText(20));
        button.AddThemeStyleboxOverride("normal", Ui.ChromeBox("shell.well_top", 1f, "shell.brass_dim"));
        button.AddThemeStyleboxOverride("disabled", Ui.ChromeBox("shell.well_top", 1f, "shell.engrave"));
        button.AddThemeStyleboxOverride("hover", Ui.ChromeBox("shell.plate_hover", 1f, "shell.brass_hi"));
        button.AddThemeColorOverride("font_color", Ui.Colour("shell.brass_hi"));
        button.Pressed += () =>
        {
            int pitch = Math.Max(1, _rosterPitch);
            int page = Math.Max(1, ((int)_rosterScroll.Size.Y + RosterGap) / pitch - 1);
            _rosterScroll.ScrollVertical += (next ? 1 : -1) * page * pitch;
        };
        _armyRosterChooser.AddChild(button);
        return button;
    }

    private void UpdateRosterPages()
    {
        if (_rosterNext is null || _rosterPitch <= 0 || !_rosterScroll.IsVisibleInTree()) return;
        var bar = _rosterScroll.GetVScrollBar();
        int total = _rosterOrder.Length;
        bool pages = total > 1 && bar.Page > 0 && bar.MaxValue > bar.Page + 1;
        _rosterPrevious.Visible = _rosterNext.Visible = pages;
        _rosterPrevious.Disabled = bar.Value < 1;
        _rosterNext.Disabled = bar.Value + bar.Page >= bar.MaxValue - 1;
        _rosterEdge.CustomMinimumSize = new Vector2(12 + (bar.Visible ? bar.Size.X : 0), 0);
        bool compact = !_armyRosterHeading.Visible && _rosterOverview;
        if (!pages || !compact) _armyChoose.Text = Tr("army.roster.choose");
        if (!pages) { _rosterHead[0].Text = Tr(RosterCaptionKeys[0]); return; }
        int first = Math.Min(total, 1 + (int)Math.Ceiling(bar.Value / _rosterPitch));
        int last = Math.Clamp((int)((bar.Value + bar.Page + RosterGap) / _rosterPitch), first, total);
        _rosterHead[0].Text = Loc.Format("army.workspace.range", first, last, total);
        if (compact) _armyChoose.Text = Loc.Format("army.workspace.choose_page", first, last, total);
    }

    private void RefreshArmySections()
    {
        int selected = _rosterOverview ? 0 : _armyCommandTabs.CurrentTab + 1;
        if (_paintedArmySection == selected && _armyPageLanguage == Loc.Revision) return;
        _armyPageLanguage = Loc.Revision;
        _paintedArmySection = selected;
        for (int i = 0; i < _armySectionButtons.Length; i++)
        {
            var button = _armySectionButtons[i];
            bool active = i == selected;
            button.Text = button.AccessibilityName = Tr(ArmySectionKeys[i]);
            var plate = active ? Ui.ChromeBox("shell.brass_hi", 1f, "shell.brass_hi", padX: 2)
                : Ui.ChromeBox("shell.well_top", 1f, "shell.engrave", padX: 2);
            button.AddThemeStyleboxOverride("normal", plate);
            button.AddThemeStyleboxOverride("hover", active ? plate :
                Ui.ChromeBox("shell.plate_hover", 1f, "shell.brass_hi", padX: 2));
            button.AddThemeColorOverride("font_color", Ui.Colour(active ? "shell.well_top" : "shell.paper"));
            button.AddThemeColorOverride("font_hover_color", Ui.Colour(active ? "shell.well_top" : "shell.paper"));
            _rosterHead[i].Text = Tr(RosterCaptionKeys[i]);
        }
        _armyMergeHqButton.AccessibilityName = Tr("New HQ");
        _armyHalf.AccessibilityName = Tr("army.workspace.split");
        _rosterPrevious.AccessibilityName = Tr("army.workspace.previous");
        _rosterNext.AccessibilityName = Tr("army.workspace.next");
        _rosterPrevious.TooltipText = Ui.Tip(_rosterPrevious.AccessibilityName);
        _rosterNext.TooltipText = Ui.Tip(_rosterNext.AccessibilityName);
    }

    private void SetArmySection(int section)
    {
        _rosterOverview = section == 0;
        _switchingArmyPage = true;
        try { _armyCommandTabs.CurrentTab = Math.Max(0, section - 1); }
        finally { _switchingArmyPage = false; }
        if (_armyCommandTabs.GetCurrentTabControl() is ScrollContainer page) page.ScrollVertical = 0;
    }

    private void OpenArmySection(int section)
    {
        if (_rosterChoiceSource is not null) return;
        PlayStrategicCue("ui_select");
        SetArmySection(section);
        RefreshArmyPanel();
    }

    private void OnArmyPageChanged(long tab)
    {
        if (_switchingArmyPage) return;
        _rosterOverview = false;
        _armyDoctrineDay = -1;
        if (_armyPanel.IsVisibleInTree()) NavigateWorkspace(_armyPanel, RefreshArmyPanel);
    }

    // Called only for a new selection, never when the user adjusts a command on
    // the current page. A previous doctrine inspection cannot swallow a new pick.
    private void PrepareArmySelection()
    {
        if (_armyCommandTabs is null) return;
        if (_rosterChoiceSource is not null) ResetRosterChoice();
        _armyRosterCollapsed = false;
        SetArmySection(0);
    }

    private void ArrangeArmyWorkspace(int count)
    {
        _armyLayoutCount = count;
        bool selected = count > 0;
        bool draft = _rosterChoiceSource is not null;
        _armyRosterFrame.Visible = selected;
        _armySections.Visible = selected && !draft;
        _armyMergeHqButton.Visible = _armyHalf.Visible = selected && !draft;
        _armyPanelCount.Visible = true;
        RefreshArmySections();
        FitArmyWorkspace();
    }

    // A single division or small patrol leaves room for the information that otherwise
    // lives in a mouse tooltip. Reuse up to four cards, always in visible roster order.
    private sealed record DivisionBrief(PanelContainer Plate, Label Name, Label Activity, Label Order, Label Men, Label Equipment);
    private readonly List<DivisionBrief> _divisionBriefs = new();

    private DivisionBrief BuildDivisionBrief(int index)
    {
        var plate = new PanelContainer { Name = "ArmyDivisionBrief_" + index };
        plate.AddThemeStyleboxOverride("panel", Ui.ChromeBox("surface.inset", 1f, "surface.line", padX: 8, padY: 6));
        _armyOrderDetails.AddChild(plate);
        var rows = new VBoxContainer();
        rows.AddThemeConstantOverride("separation", 2);
        plate.AddChild(rows);
        Label AddLine(string suffix, string tone)
        {
            var line = Title("", ArmyTouch ? 14 : 13, Ui.Colour(tone));
            line.Name = "ArmyBrief" + suffix + "_" + index;
            line.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            line.MouseFilter = MouseFilterEnum.Ignore;
            rows.AddChild(line);
            return line;
        }
        return new DivisionBrief(plate, AddLine("Unit", "text.accent"), AddLine("Activity", "text.bright"),
            AddLine("Order", "text.body"), AddLine("Men", "text.body_soft"), AddLine("Equipment", "text.body_soft"));
    }

    private void RefreshDivisionBriefs(bool mine)
    {
        int count = mine && _rosterOrder.Length <= 4 ? _rosterOrder.Length : 0;
        while (_divisionBriefs.Count < count) _divisionBriefs.Add(BuildDivisionBrief(_divisionBriefs.Count));
        for (int i = 0; i < _divisionBriefs.Count; i++)
        {
            var brief = _divisionBriefs[i];
            brief.Plate.Visible = i < count;
            if (i >= count) continue;
            var army = _rosterOrder[i];
            var region = _campaign.StateByMapIndex(army.StateMapIndex)?.DisplayName ?? Tr("unmapped");
            brief.Name.Text = Loc.Format("{0} · {1} · {2}", RosterDisplayName(army),
                Loc.Get(UnitTypeCatalog.Get(army.TemplateId).Name), region);
            brief.Activity.Text = ArmyTouch && army.InBattle && army.PostBattleWaypoints.Count > 0
                ? Loc.Format("army.workspace.battle_queue", army.BattleId, army.PostBattleWaypoints.Count)
                : ArmyVocabulary.Situation(_campaign, army);
            brief.Order.Text = Loc.Format("Order: {0} · posture: {1}", OrderName(army.OrderKind), StanceName(army.Stance));
            brief.Men.Text = Loc.Format("Manpower: {0:N0} of {1:N0}", army.Personnel, army.MaxPersonnel);
            brief.Equipment.Text = Loc.Format("Equipment: {0:P0} · experience: {1:P0}", army.Equipment, army.Experience);
        }
    }

    // Reading a command keeps the lead rows in reach. The overview gives all
    // remaining height to the roster. A draft pins only its confirmation controls.
    private void FitArmyWorkspace()
    {
        if (_armyOrderDetails is null || _armyHqCaption is null) return;
        bool draft = _rosterChoiceSource is not null;
        bool compact = ArmyTouch && _armyPanel.Size.Y < 494;
        bool orders = _armyCommandTabs.CurrentTab == 0;
        int pitch = Math.Max(_rosterPitch, ArmyRowHeight + RosterGap);
        bool shortList = _armyLayoutCount <= (compact ? 2 : 4) ||
            (_rosterOverview && _armyLayoutCount * pitch + 360 <= _armyPanel.Size.Y);
        bool listFirst = draft || (_rosterOverview && !shortList);
        bool tightList = compact && listFirst;
        _armyBanner.Visible = !compact || !draft;
        _armyReadinessStrip.Visible = _armyLayoutCount > 0 && !draft && (!compact || (!listFirst && orders));
        _armyQuickActions.Visible = _armyLayoutCount > 0 && !draft && !tightList;
        _armyRosterHeading.Visible = !compact || (!listFirst && orders);
        _armyPostureCaption.Visible = _armyHqCaption.Visible = !compact;
        _armyOrderDetails.Visible = !listFirst;
        _armyCommandTabs.SizeFlagsVertical = listFirst ? SizeFlags.ShrinkEnd : SizeFlags.ExpandFill;
        float deck = ArmyTouch ? 128 : 165;
        if (listFirst)
        {
            deck = _armyRosterChooser.Visible ? Math.Max(ArmyCommandHeight, _armyRosterChooser.GetCombinedMinimumSize().Y) : 0;
            if (_armyQuickActions.Visible) deck += Math.Max(ArmyCommandHeight, _armyQuickActions.GetCombinedMinimumSize().Y) + (deck > 0 ? 4 : 0);
        }
        _armyCommandTabs.CustomMinimumSize = new Vector2(0, deck);
        int wanted = shortList && !listFirst ? _armyLayoutCount : 2;
        float room = Math.Max(24 + pitch, _armyPanel.Size.Y - deck - 155);
        int extra = _armyRosterHeading.Visible ? 24 : 4;
        _armyRosterFrame.CustomMinimumSize = new Vector2(0, Math.Min(extra + wanted * pitch, room));
        _armyRosterFrame.SizeFlagsVertical = (shortList || compact) && !listFirst ? SizeFlags.ShrinkBegin : SizeFlags.ExpandFill;
        _armyRosterFrame.SizeFlagsStretchRatio = ArmyTouch ? (orders ? .70f : .45f) : (orders ? 1.65f : 1f);
        UpdateRosterPages();
    }
}

/// <summary>Sort the name shown in the roster without reordering command recipients.
/// Whole digit runs compare by magnitude. No regex, integer conversion or token strings.</summary>
internal sealed class ArmyRosterNames : IComparer<string>
{
    public static readonly ArmyRosterNames Instance = new();

    public int Compare(string x, string y)
    {
        if (ReferenceEquals(x, y)) return 0;
        var left = x.AsSpan();
        var right = y.AsSpan();
        int padding = 0;
        while (!left.IsEmpty && !right.IsEmpty)
        {
            if (char.IsAsciiDigit(left[0]) && char.IsAsciiDigit(right[0]))
            {
                var a = TakeNumber(ref left);
                var b = TakeNumber(ref right);
                if (padding == 0) padding = a.Length.CompareTo(b.Length);
                a = a.TrimStart('0');
                b = b.TrimStart('0');
                int order = a.Length == b.Length ? a.SequenceCompareTo(b) : a.Length.CompareTo(b.Length);
                if (order != 0) return order;
                continue;
            }
            if (left[0] != right[0]) return left[0].CompareTo(right[0]);
            left = left[1..];
            right = right[1..];
        }
        return left.Length == right.Length ? padding : left.Length.CompareTo(right.Length);
    }

    private static ReadOnlySpan<char> TakeNumber(ref ReadOnlySpan<char> name)
    {
        int digits = 1;
        while (digits < name.Length && char.IsAsciiDigit(name[digits])) digits++;
        var number = name[..digits];
        name = name[digits..];
        return number;
    }
}
