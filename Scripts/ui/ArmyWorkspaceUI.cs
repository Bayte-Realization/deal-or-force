using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>One roster with a pinned heading and a separate, independently scrolling
/// command area. Roster and Orders use the same Orders page at different heights.</summary>
public partial class DealOrForceGame
{
    private static bool ArmyTouch => ArmyPointOrderUsesTouch;
    private static int RosterGap => ArmyTouch ? 1 : 2;
    private static int ArmyRowHeight => ArmyTouch
        ? Mathf.Clamp((int)Ui.Metric("atlas.touch", 44), 44, 80)
        : Mathf.Clamp((int)Ui.Metric("atlas.compact", 32), 28, 64);
    private static int ArmyCommandHeight => ArmyTouch ? 44 : 34;
    private PanelContainer _armyRosterFrame, _armyBanner;
    private Label _armyPostureCaption, _armyHqCaption;
    private HBoxContainer _armyRosterHeading;
    private HBoxContainer _armySections;
    private HFlowContainer _armyQuickActions;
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

    private VBoxContainer _armyTypes, _armyComposition;
    private Label _armyTypeHeading, _armyTypeHint, _armyTemplateProfile;
    private bool _choosingTypes;
    private readonly Dictionary<string, Button> _armyTypeChoices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (int Total, int Marked)> _armyTypeTally = new(StringComparer.Ordinal);
    private int _armyTypeSerial;
    private string _shortArmyCount = "";

    private void SetArmyCountCaption(string full, string compact = "")
    {
        _armyPanelCount.AccessibilityName = full;
        _shortArmyCount = compact;
        FitArmyCountCaption();
    }

    private void FitArmyCountCaption()
    {
        var label = _armyPanelCount;
        var full = label.AccessibilityName;
        bool compact = _shortArmyCount.Length > 0 && label.Size.X > 0 &&
            label.GetThemeFont("font").GetStringSize(full, fontSize: label.GetThemeFontSize("font_size")).X > label.Size.X;
        label.Text = compact ? _shortArmyCount : full;
        label.TooltipText = compact ? full : "";
    }

    // Let the three captions share the space between page arrows by their
    // translated widths. Equal shares cut off the longer action in a draft.
    private static void FitRosterCaption(Button button)
    {
        var text = button.GetThemeFont("font").GetStringSize(button.Text, fontSize: button.GetThemeFontSize("font_size"));
        var padding = button.GetThemeStylebox("normal").GetMinimumSize().X;
        button.CustomMinimumSize = new Vector2(Math.Max(ArmyCommandHeight, MathF.Ceiling(text.X + padding)), ArmyCommandHeight);
    }

    private static void FitRosterAction(Button button)
    {
        // Keep the theme's plate and focus treatment. In the draft, three captions
        // share the row with two page arrows, so menu-sized side margins won't fit.
        foreach (var state in new[] { "normal", "hover", "pressed", "disabled", "hover_pressed" })
        {
            if (button.GetThemeStylebox(state)?.Duplicate() is not StyleBox plate) continue;
            plate.ContentMarginLeft = plate.ContentMarginRight = 5;
            button.AddThemeStyleboxOverride(state, plate);
        }
    }

    private void BuildArmyTypes(VBoxContainer page)
    {
        _armyTypeChoices.Clear();
        _armyTypes = new VBoxContainer { Name = "ArmyTemplateSection" };
        _armyTypes.AddThemeConstantOverride("separation", 5);
        page.AddChild(_armyTypes);
        _armyTypeHeading = Title("army.workspace.type_heading", 14, Ui.Colour("text.accent"));
        _armyTypeHint = Title("army.workspace.type_hint", 13, Ui.Colour("text.body_soft"));
        _armyTypes.AddChild(_armyTypeHeading);
        _armyTypes.AddChild(_armyTypeHint);
        _armyTemplateProfile = Title("", 13, Ui.Colour("text.body"));
        _armyTemplateProfile.Name = "ArmyTemplateStats";
        _armyTemplateProfile.MouseFilter = MouseFilterEnum.Pass;
        _armyTypes.AddChild(_armyTemplateProfile);
        _armyComposition = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _armyComposition.AddThemeConstantOverride("separation", 5);
        _armyTypes.AddChild(_armyComposition);
    }

    private Button CreateArmyTypeChoice(string id)
    {
        var button = new Button
        {
            Name = "ArmyTemplateChoice_" + _armyTypeSerial++, CustomMinimumSize = new Vector2(0, ArmyCommandHeight),
            SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseDefaultCursorShape = CursorShape.PointingHand,
            FocusMode = FocusModeEnum.All, AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        button.SetMeta("army_template", id);
        button.AddThemeFontOverride("font", PresentationFonts.For("shell.sans"));
        button.AddThemeFontSizeOverride("font_size", Ui.Text(ArmyTouch ? 14 : 13));
        button.AddThemeStyleboxOverride("normal", Ui.ChromeBox("shell.well_top", 1f, "shell.brass_dim", padX: 5, padY: 3));
        button.AddThemeStyleboxOverride("hover", Ui.ChromeBox("shell.plate_hover", 1f, "shell.brass_hi", padX: 5, padY: 3));
        button.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        button.Pressed += () =>
        {
            var order = _rosterOrder;
            NavigateWorkspace(_armyPanel, () =>
            {
                if (order != _rosterOrder || !IsInstanceValid(button) || !button.IsVisibleInTree() || button.Disabled) return;
                MarkRosterType(id);
            });
        };
        _armyComposition.AddChild(button);
        _armyTypeChoices.Add(id, button);
        return button;
    }

    private static string TemplateProfile(UnitTypeDefinition template)
    {
        static string Number(float value) => value.ToString("0.##", Loc.InterfaceCulture);
        return Loc.Format("army.workspace.template_stats", Number(template.CombatWidth),
            Number(template.SoftAttack), Number(template.HardAttack), Number(template.Defense),
            Number(template.Breakthrough), Number(template.Armour), Number(template.Piercing));
    }

    private void RefreshComposition(List<Army> divisions, bool mine)
    {
        bool single = mine && divisions.Count == 1;
        bool canMark = mine && divisions.Count > 1;
        _armyTypeHeading.Visible = canMark;
        _armyTypeHint.Visible = _choosingTypes;
        _armyComposition.Visible = !single;
        _armyTemplateProfile.Visible = single;
        if (single)
        {
            _armyTemplateProfile.Text = TemplateProfile(UnitTypeCatalog.Get(divisions[0].TemplateId));
            _armyTemplateProfile.TooltipText = Ui.Tip(Loc.Format("army.workspace.frontage", _campaign.Defines.CombatWidth));
            return;
        }
        _armyTypeTally.Clear();
        foreach (var army in divisions)
        {
            var key = army.TemplateId ?? "";
            var count = _armyTypeTally.GetValueOrDefault(key);
            _armyTypeTally[key] = (count.Total + 1, count.Marked + (_rosterChoice.Contains(army) ? 1 : 0));
        }
        foreach (var (key, previous) in _armyTypeChoices)
        {
            if (_armyTypeTally.ContainsKey(key)) continue;
            _armyComposition.RemoveChild(previous);
            previous.QueueFree();
            _armyTypeChoices.Remove(key);
        }
        int index = 0;
        foreach (var (id, count) in _armyTypeTally.OrderByDescending(row => row.Value.Total))
        {
            if (!_armyTypeChoices.TryGetValue(id, out var item)) item = CreateArmyTypeChoice(id);
            if (item.GetIndex() != index) _armyComposition.MoveChild(item, index);
            index++;
            var template = UnitTypeCatalog.Get(id);
            string caption = Loc.Get(template.Name);
            item.Text = _choosingTypes ? Loc.Format("army.workspace.type_marked", caption, count.Marked, count.Total)
                : Loc.Format("army.workspace.type_name", caption, count.Total);
            item.Disabled = !canMark || count.Marked == count.Total;
            item.AccessibilityName = item.Disabled ? item.Text : Loc.Format("army.workspace.type_action", caption, count.Total);
            item.TooltipText = Ui.Tip(Loc.Format("army.workspace.type_name", caption, count.Total) + "\n" +
                TemplateProfile(template) + "\n" + Loc.Format("army.workspace.frontage", _campaign.Defines.CombatWidth));
        }
    }

    private bool PrepareRosterTypes()
    {
        if (_rosterChoiceSource is null) return StartRosterChoice();
        if (RosterChoiceCurrent() && !ObserverUiRules.IsObserving(_campaign, _observerMode)) return true;
        CancelRosterChoice();
        return false;
    }

    private void ToggleRosterTypes()
    {
        var order = _rosterOrder;
        var draft = _rosterChoiceSource;
        NavigateWorkspace(_armyPanel, () =>
        {
            if (order != _rosterOrder || draft != _rosterChoiceSource ||
                !_armyChooseTypes.IsVisibleInTree() || !PrepareRosterTypes()) return;
            _choosingTypes = !_choosingTypes;
            SetArmySection(0);
            RefreshArmyPanel();
        });
    }

    // Work on the same draft as manual checkmarks. Only ApplyRosterChoice
    // commits the subset to the map, in the player's original selection order.
    private void MarkRosterType(string id)
    {
        if (!PrepareRosterTypes()) return;
        foreach (var unit in _rosterChoiceSource)
            if ((unit.TemplateId ?? "") == id) _rosterChoice.Add(unit);
        _choosingTypes = false;
        SetArmySection(0);
        RefreshArmyPanel();
    }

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
        row.AddThemeConstantOverride("separation", ColumnGap);
        host.AddChild(row);
        // Same columns as the rows, including the space for the battle shortcut.
        var widths = new[] { 0, OrgWidth, StrengthWidth, EquipmentWidth, ReasonWidth + ColumnGap + (ArmyTouch ? 44 : 24) };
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
        _armySections.Visible = selected && !draft;
        _armyHalf.Visible = selected && !draft;
        _armyMergeHqButton.Visible = count > 1 && !draft;
        _armyPanelCount.Visible = true;
        RefreshArmySections();
        FitArmyWorkspace();
    }

    // The roster is the only list. A single selection exposes its details without a hover.
    private sealed record DivisionBrief(PanelContainer Plate, Label Activity, Label Order, Label Men, Label Equipment);
    private DivisionBrief _divisionBrief;

    private DivisionBrief BuildDivisionBrief()
    {
        var plate = new PanelContainer { Name = "ArmyDivisionBrief_0" };
        plate.AddThemeStyleboxOverride("panel", Ui.ChromeBox("surface.inset", 1f, "surface.line", padX: 8, padY: 6));
        _armyOrderDetails.AddChild(plate);
        var rows = new VBoxContainer();
        rows.AddThemeConstantOverride("separation", 2);
        plate.AddChild(rows);
        Label AddLine(string suffix, string tone)
        {
            var line = Title("", ArmyTouch ? 14 : 13, Ui.Colour(tone));
            line.Name = "ArmyBrief" + suffix + "_0";
            line.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            line.MouseFilter = MouseFilterEnum.Ignore;
            rows.AddChild(line);
            return line;
        }
        return new DivisionBrief(plate, AddLine("Activity", "text.bright"),
            AddLine("Order", "text.body"), AddLine("Men", "text.body_soft"), AddLine("Equipment", "text.body_soft"));
    }

    private void RefreshDivisionBrief(bool mine)
    {
        if (!mine || _rosterOrder.Length != 1)
        {
            _divisionBrief?.Plate.Hide();
            return;
        }
        var brief = _divisionBrief ??= BuildDivisionBrief();
        brief.Plate.Show();
        var army = _rosterOrder[0];
        brief.Activity.Text = ArmyTouch && army.InBattle && army.PostBattleWaypoints.Count > 0
            ? Loc.Format("army.workspace.battle_queue", army.BattleId, army.PostBattleWaypoints.Count)
            : ArmyVocabulary.Situation(_campaign, army);
        brief.Order.Text = Loc.Format("Order: {0} · posture: {1}", OrderName(army.OrderKind), StanceName(army.Stance));
        var culture = Loc.InterfaceCulture;
        brief.Men.Text = Loc.Format("Manpower: {0:N0} of {1:N0}",
            army.Personnel.ToString("N0", culture), army.MaxPersonnel.ToString("N0", culture));
        brief.Equipment.Text = Loc.Format("Equipment: {0:P0} · experience: {1:P0}",
            army.Equipment.ToString("P0", culture), army.Experience.ToString("P0", culture));
    }

    // Never squeeze a long list between two toolbars. Share a command page
    // only if all selected divisions, or at least six rows, can be seen.
    private enum RosterLayout { Commands, Shared, Fitted, Roster, Draft, Types }

    private RosterLayout ChooseRosterLayout(int pitch)
    {
        if (_choosingTypes) return RosterLayout.Types;
        if (_armyLayoutCount == 0) return RosterLayout.Commands;
        if (_rosterChoiceSource is not null) return RosterLayout.Draft;
        var height = _armyPanel.Size.Y;
        if (_armyLayoutCount == 1 || _armyLayoutCount * pitch <= height - 360) return RosterLayout.Fitted;
        if (_rosterOverview) return RosterLayout.Roster;
        return height >= 155 + 225 + 6 * pitch ? RosterLayout.Shared : RosterLayout.Commands;
    }

    private void FitArmyWorkspace()
    {
        if (_armyOrderDetails is null || _armyHqCaption is null || _armyTypes is null) return;
        int pitch = Math.Max(_rosterPitch, ArmyRowHeight + RosterGap);
        var layout = ChooseRosterLayout(pitch);
        _armyRosterFrame.Visible = layout is not (RosterLayout.Types or RosterLayout.Commands);
        if (!_armyRosterFrame.Visible) _rosterPrevious.Visible = _rosterNext.Visible = false;
        SetArmyHeaderVisibility(layout);
        SetOrderDeckVisibility(layout);
        SizeRosterDeck(layout, pitch);
        UpdateRosterPages();
    }

    private void SetArmyHeaderVisibility(RosterLayout layout)
    {
        bool compact = ArmyTouch && _armyPanel.Size.Y < 494;
        bool draft = layout is RosterLayout.Draft or RosterLayout.Types;
        _armyBanner.Visible = !compact || !draft;
        _armyRosterHeading.Visible = !compact || (!draft && layout != RosterLayout.Roster);
        _armyPostureCaption.Visible = _armyHqCaption.Visible = !compact;
        _armyReadinessStrip.Visible = _armyLayoutCount > 0 && !draft && _armyRosterHeading.Visible;
    }

    private void SetOrderDeckVisibility(RosterLayout layout)
    {
        bool list = layout is RosterLayout.Roster or RosterLayout.Draft;
        bool draft = layout is RosterLayout.Draft or RosterLayout.Types;
        _armyQuickActions.Visible = _armyLayoutCount > 0 && !draft && (!ArmyTouch || !list);
        _armyOrderDetails.Visible = !list && !draft;
        // A type is a filter, not an additional list of the selected divisions.
        _armyTypes.Visible = layout == RosterLayout.Types || (_armyOrderDetails.Visible && _armyLayoutCount == 1);
        _armyCommandTabs.SizeFlagsVertical = list ? SizeFlags.ShrinkEnd : SizeFlags.ExpandFill;
        _armyCommandTabs.CustomMinimumSize = new Vector2(0, list ? PinnedRosterHeight() : ArmyTouch ? 128 : 165);
    }

    private void SizeRosterDeck(RosterLayout layout, int pitch)
    {
        if (!_armyRosterFrame.Visible) return;
        int extra = _armyRosterHeading.Visible ? 24 : 4;
        int wanted = layout switch
        {
            RosterLayout.Fitted => _armyLayoutCount,
            RosterLayout.Shared => 6,
            _ => 1,
        };
        float room = Math.Max(extra + pitch, _armyPanel.Size.Y - _armyCommandTabs.CustomMinimumSize.Y - 155);
        _armyRosterFrame.CustomMinimumSize = new Vector2(0, Math.Min(extra + wanted * pitch, room));
        _armyRosterFrame.SizeFlagsVertical = layout == RosterLayout.Fitted ? SizeFlags.ShrinkBegin : SizeFlags.ExpandFill;
        _armyRosterFrame.SizeFlagsStretchRatio = ArmyTouch ? .70f : _armyCommandTabs.CurrentTab == 0 ? 1.65f : 1f;
    }

    private float PinnedRosterHeight()
    {
        float deck = _armyRosterChooser.Visible ? Math.Max(ArmyCommandHeight, _armyRosterChooser.GetCombinedMinimumSize().Y) : 0;
        if (_armyQuickActions.Visible)
            deck += Math.Max(ArmyCommandHeight, _armyQuickActions.GetCombinedMinimumSize().Y) + (deck > 0 ? 4 : 0);
        return deck;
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
