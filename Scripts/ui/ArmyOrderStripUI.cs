// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using Godot;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private enum ArmyStripMode { Direct, Automatic, Plan, More }
    private enum PointIntent { Normal, Redeploy, Support }
    private PointIntent _pointIntent;
    private ArmyStripMode _armyStripMode;
    private readonly List<Army> _stripRecipients = new();
    private bool _armyRosterCollapsed;
    private bool _planDraftReady;
    private bool _stripTouchTarget;
    private Label _stripCount;
    private GridContainer _stripDirect, _stripTools, _stripEditing, _stripMore;
    private Button _stripMoreButton, _stripRoster, _stripBack, _stripHalt, _stripPlan, _stripAuto, _stripClear, _stripReturnHome;
    private Button _stripClearAll;
    private HBoxContainer _stripHomeCell, _stripWhyCell;
    private HBoxContainer _stripHeader;
    private bool StripPointArmed => _desktopArmyPointOrderArmed || _stripTouchTarget;
    private bool StripDrawing => _drawingKind.HasValue || _erasingPlans;
    private bool OrdersVisible => _planningBar is { Visible: true } && _planningBar.IsVisibleInTree();

    private bool StripSelectionMatches()
    {
        if (_campaign?.Player is not { IsHuman: true } player ||
            ObserverUiRules.IsObserving(_campaign, _observerMode) || _stripRecipients.Count == 0) return false;
        int n = _selectedArmies.Count;
        if (_stripRecipients.Count != (n == 0 ? 1 : n)) return false;
        for (int i = 0; i < _stripRecipients.Count; i++)
        {
            var unit = _stripRecipients[i];
            if (unit.NationId != player.Id || !ReferenceEquals(unit, n == 0 ? _selectedArmy : _selectedArmies[i]))
                return false;
        }
        return true;
    }

    private bool CanOrderFromStrip() =>
        OrdersVisible && StripSelectionMatches() && _globe is { FreeCamera: false } &&
        !EvaluateAnyShellModalOpen() && !IsSystemModalBlockingCampaignInput();

    private void LeaveArmyOrderMode()
    {
        _armyStripMode = ArmyStripMode.Direct;
        _redeploymentArmed = false;
        _ordersDrawer = OrdersDrawer.None;
        _planDraftReady = false;
        CancelArmyPointOrder();
        if (StripDrawing) EndDrawing();
        _planTransientHint = "";
    }

    private bool BackFromArmyOrderMode()
    {
        if (_rosterChoiceSource is not null)
        {
            CancelRosterChoice();
            return true;
        }
        if (CancelArmyPointOrder(includeToolbar: true)) return true;
        if (_ordersDrawer != OrdersDrawer.None)
        {
            _ordersDrawer = OrdersDrawer.None;
            RefreshPlanningBar();
            return true;
        }
        if (_redeploymentArmed)
        {
            _redeploymentArmed = false;
            RefreshPlanningBar();
            return true;
        }
        if (StripDrawing) CancelBattlePlanDrawing();
        else if (_armyStripMode == ArmyStripMode.Direct && _armyRosterCollapsed)
        {
            ClearArmySelectionAndClose();
            return true;
        }
        else if (_armyStripMode == ArmyStripMode.Direct) return false;
        else LeaveArmyOrderMode();
        RefreshPlanningBar();
        return true;
    }

    private void ChangeOrderMode(ArmyStripMode mode)
    {
        if (!CanOrderFromStrip()) return;
        CancelArmyPointOrder(includeToolbar: true);
        LeaveArmyOrderMode();
        _redeploymentArmed = false;
        CollapseTouchRoster();
        _armyStripMode = mode;
        RefreshPlanningBar();
    }

    private void ToggleRosterOnly()
    {
        if (!CanOrderFromStrip()) return;
        _ordersDrawer = OrdersDrawer.None;
        _armyRosterCollapsed = !_armyRosterCollapsed;
        _armyPanel.Visible = !_armyRosterCollapsed;
        if (!_armyRosterCollapsed) RefreshArmyPanel();
        RefreshPlanningBar();
    }

    private void MoreOrder(Action action)
    {
        if (_armyStripMode != ArmyStripMode.More || !CanOrderFromStrip()) return;
        LeaveArmyOrderMode();
        action();
        RefreshPlanningBar();
    }

    private void StartSpecialTarget(PointIntent intent)
    {
        ToggleArmyPointOrder();
        if (!StripPointArmed) return;
        _pointIntent = intent;
        RefreshArmyTapOrder();
    }

    private void StripStop()
    {
        if (!CanOrderFromStrip()) return;
        LeaveArmyOrderMode();
        _redeploymentArmed = false;
        IssueArmyOrder(ArmyOrder.Manual);
    }

    private Button StripButton(Container parent, string name, string key, Action action, float height, bool primary = false)
    {
        var symbol = name switch
        {
            "ArmyTapOrder" => "army_advance",
            "ArmyStripPlan" => "plan_front",
            "ArmyStripErase" => "plan_erase",
            "ArmyStripAuto" => "army_defend",
            _ => ""
        };
        // ActionButton stores the source key for live language changes. A previously
        // translated caption would leave all secondary orders in the startup language.
        var b = ActionButton(key, action, 0, height, primary, symbol.Length == 0 ? "" : Icon(symbol));
        b.SetMeta(name.StartsWith("ArmyOpen", StringComparison.Ordinal) || name == "ArmyEndSelection" ?
            "atlas_tab_button" : "atlas_nav_tile", true);
        if (symbol.Length > 0)
        {
            b.SetMeta("army_monochrome_icon", true);
            b.SetMeta("army_icon_sprite", "icon_" + symbol);
        }
        StyleButton(b, primary);
        if (ArmyPointOrderUsesTouch) b.AddThemeFontSizeOverride("font_size", Ui.Text(17));
        b.Name = name;
        b.AccessibilityName = b.Text;
        b.FocusMode = FocusModeEnum.All;
        b.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        b.ClipText = true;
        parent.AddChild(b);
        return b;
    }

    private static GridContainer OrderGrid(Container parent, string name, int columns)
    {
        var grid = new GridContainer { Name = name, Columns = columns, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", Ui.Gap(5));
        grid.AddThemeConstantOverride("v_separation", Ui.Gap(4));
        parent.AddChild(grid);
        return grid;
    }

    private void BuildOrderStrip(VBoxContainer column, float height)
    {
        _stripCaptionRevision = -1;
        BuildOrderSummary(column);
        BuildDirectOrders(column, height);
        BuildPlanNavigation(column, height);
        BuildMoreOrders(column, height);
    }

    private void BuildOrderSummary(VBoxContainer column)
    {
        _stripHeader = new HBoxContainer { Name = "ArmyOrderSummary" };
        _stripHeader.AddThemeConstantOverride("separation", Ui.Gap(ArmyPointOrderUsesTouch ? 6 : 10));
        column.AddChild(_stripHeader);
        _stripCount = Title("", 13, Ui.Colour("text.caption"));
        _stripCount.Name = "ArmyStripCount";
        _stripCount.AutowrapMode = TextServer.AutowrapMode.Off;
        _stripCount.ClipText = false;
        _stripCount.AddThemeColorOverride("font_color", Ui.Colour("shell.brass_hi"));
        if (ArmyPointOrderUsesTouch) _stripCount.AddThemeFontSizeOverride("font_size", Ui.Text(17));
        _stripHeader.AddChild(_stripCount);
        _stripHeader.AddChild(_drawFeedback);
        _stripMoreButton = StripButton(_stripHeader, "ArmyStripMore", "army.strip.orders_more",
            () => ChangeOrderMode(ArmyStripMode.More), ArmyPointOrderUsesTouch ? 48 : 25);
        _stripMoreButton.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        _stripMoreButton.ClipText = false;
        _stripRoster = StripButton(_stripHeader, "ArmyStripRoster", "army.strip.show", ToggleRosterOnly,
            ArmyPointOrderUsesTouch ? 48 : 25);
        _stripRoster.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        _stripRoster.ClipText = false;
    }

    private void BuildDirectOrders(VBoxContainer column, float height)
    {
        _stripDirect = OrderGrid(column, "ArmyDirect", 4);
        _armyTapOrder = StripButton(_stripDirect, "ArmyTapOrder", "army.strip.move", ToggleArmyPointOrder, height, true);
        _stripHalt = StripButton(_stripDirect, "ArmyStripHalt", "army.strip.halt", StripStop, height);
        ArmyCommandTip(_stripHalt, "Halt (H)", "They are still on their plan - Ctrl+H takes them off it.");
        _stripPlan = StripButton(_stripDirect, "ArmyStripPlan", "army.strip.plan",
            () => ChangeOrderMode(ArmyStripMode.Plan), height);
        _stripAuto = StripButton(_stripDirect, "ArmyStripAuto", "army.strip.automatic",
            () => ChangeOrderMode(ArmyStripMode.Automatic), height);
        if (_globe.TouchAdapter is { } adapter)
            adapter.ModeChanged += mode =>
            {
                // Dispatch sends the completed tap before announcing auto-return to Select.
                // A manual change of the map toolbar therefore cannot leave a target armed.
                if (!adapter.IsSingleArmyOrder && _stripTouchTarget)
                {
                    _stripTouchTarget = false;
                    _pointIntent = PointIntent.Normal;
                }
                if (mode == Platform.TouchTapMode.Order && _armyStripMode != ArmyStripMode.Direct)
                {
                    LeaveArmyOrderMode();
                    RefreshPlanningBar();
                }
                RefreshArmyTapOrder();
            };

    }

    private void BuildPlanNavigation(VBoxContainer column, float height)
    {
        _stripEditing = OrderGrid(column, "ArmyPlanActions", 3);
        // On touch, Back occupies the same header slot as More. Keep a single button
        // with a stable parent, even while a stroke swaps the controls underneath.
        _stripBack = StripButton(ArmyPointOrderUsesTouch ? _stripHeader : _stripEditing,
            "ArmyStripBack", "army.strip.back", () => ChangeOrderMode(ArmyStripMode.Direct),
            ArmyPointOrderUsesTouch ? 48 : height);
        if (ArmyPointOrderUsesTouch)
        {
            _stripHeader.MoveChild(_stripBack, _stripRoster.GetIndex());
            _stripBack.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
            _stripBack.ClipText = false;
        }
    }

    private void BuildMoreOrders(VBoxContainer column, float height)
    {
        _stripMore = OrderGrid(column, "ArmyExtraCommands", 3);
        void Extra(string name, string key, Action action) =>
            StripButton(_stripMore, "ArmyStrip" + name, "army.strip." + key, () => MoreOrder(action), height);
        Extra("Rail", "rail", () => StartSpecialTarget(PointIntent.Redeploy));
        Extra("Support", "support", () => StartSpecialTarget(PointIntent.Support));
        Extra("ClearQueue", "queue_clear", CancelSelectedQueuedOrders);
        Extra("Detach", "detach", DetachSelectedDivisions);
        Extra("Return", "return", ReturnSelectedDivisionsToPlan);
        Extra("Cohesion", "cohesion", CyclePlanCohesion);
        BuildReturnHomeCell(height);
        var erase = StripButton(_stripMore, "ArmyStripErase", "Eraser", ArmEraserFromMore, height);
        ArmyCommandTip(erase, "Eraser", ArmyPointOrderUsesTouch ? "mobile.plan.eraser_tip" : "army.plan.erase_tip");
        _stripClearAll = StripButton(_stripMore, "ArmyStripClearAll", "army.plan.clear_all",
            () => ReviewPlanRemoval(country: true), height);
        ArmyCommandTip(_stripClearAll, "army.plan.clear_all", "army.plan.all_tip");
    }

    private void BuildReturnHomeCell(float height)
    {
        _stripHomeCell = new HBoxContainer { Name = "ReturnHomeCell", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _stripHomeCell.AddThemeConstantOverride("separation", Ui.Gap(3));
        _stripMore.AddChild(_stripHomeCell);
        _stripReturnHome = StripButton(_stripHomeCell, "ArmyStripReturnHome", "army.strip.return_home",
            () => MoreOrder(ReturnSelectedToHomeland), height);
        _stripReturnHome.AddThemeColorOverride("font_disabled_color", Ui.Colour("shell.paper_faint"));
        _stripReturnWhy = BlockedActionHelp.Why("ArmyStripReturnWhy", Tr("Return home"), (int)height, ExplainReturnHome);
        _stripReturnWhy.Visible = false;
        _stripReturnWhy.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        _stripHomeCell.AddChild(_stripReturnWhy);
        // On a two-column dock the explanatory action needs its own slot. Keep that
        // slot even while return is available so erase and clear never jump apart.
        _stripWhyCell = new HBoxContainer { Name = "ReturnWhyCell", SizeFlagsHorizontal = SizeFlags.ExpandFill, Visible = false };
        _stripMore.AddChild(_stripWhyCell);
    }

    private void FitReturnHomeCell(bool narrow)
    {
        if (_stripWhyCell.Visible == narrow) return;
        _stripWhyCell.Visible = narrow;
        _stripReturnWhy.Reparent(narrow ? _stripWhyCell : _stripHomeCell, keepGlobalTransform: false);
        _stripReturnWhy.SizeFlagsHorizontal = narrow ? SizeFlags.ExpandFill : SizeFlags.ShrinkEnd;
    }

    private int _stripCaptionRevision = -1;

    private void RefreshOrderStripLayout()
    {
        if (_stripDirect is null) return;
        bool plan = _armyStripMode == ArmyStripMode.Plan;
        bool drawing = plan && StripDrawing;
        bool direct = _armyStripMode == ArmyStripMode.Direct;
        _stripDirect.Visible = direct;
        bool headerBack = _stripBack.GetParent() == _stripHeader;
        _stripEditing.Visible = !direct && (plan || !headerBack);
        _stripMore.Visible = _armyStripMode == ArmyStripMode.More;
        _stripMoreButton.Visible = direct && !StripPointArmed;
        _stripTools.Visible = _armyStripMode == ArmyStripMode.Automatic;
        _planningBarRow.Visible = plan && !drawing;
        _stripBack.Visible = !drawing && (!headerBack || !direct);
        _stripClear.Visible = plan && !drawing;
        _planningExecute.Visible = _planningPause.Visible = plan && !drawing;
        _stripEditing.Columns = drawing ? (_planDoneButton.Visible ? 2 : 1) : plan ? (headerBack ? 3 : 4) : 1;
        _stripCount.Text = Loc.Format("army.strip.units", _stripRecipients.Count);
        _stripCount.TooltipText = _stripRecipients.Count == 1 ? _stripRecipients[0].Name : _stripCount.Text;
        _drawFeedback.Visible = !direct || StripPointArmed || _planningBar.Size.X > 460;
        if (_stripCaptionRevision != Loc.Revision) RefreshStripCaptions();
        StyleButton(_stripRoster, !_armyRosterCollapsed);
        RefreshArmyTapOrder();
        RefreshOrderAppearance();
    }

    private void RefreshStripCaptions()
    {
        _stripCaptionRevision = Loc.Revision;
        static void Caption(Button button)
        {
            if (button.HasMeta(LocSourceMeta))
                button.AccessibilityName = button.Text = Tr(button.GetMeta(LocSourceMeta).AsString());
        }
        Caption(_stripRoster);
        Caption(_stripMoreButton);
        Caption(_stripHalt);
        Caption(_stripAuto);
        Caption(_stripPlan);
        Caption(_stripBack);
        Caption(_stripClear);
        Caption(_stripReturnHome);
        foreach (var child in _stripMore.GetChildren())
            if (child is Button button) Caption(button);
        BlockedActionHelp.LabelButton(_stripReturnWhy, Tr("Return home"));
    }

    private bool _dockPending;

    private void OrderReceipt(string text)
    {
        SetArmyFeedback(text);
        if (!OrdersVisible || !_armyRosterCollapsed || _armyStripMode != ArmyStripMode.Direct) return;
        _drawFeedback.Visible = true;
        _drawFeedback.Text = text;
        _drawFeedback.TooltipText = text;
        _drawFeedback.AccessibilityName = text;
    }

    private void FitToolButton(Button button, float height)
    {
        _armyCaptionIconButtons.Remove(button);
        button.FocusMode = FocusModeEnum.All;
        button.ClipText = true;
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        button.CustomMinimumSize = new Vector2(0, height);
        button.AccessibilityName = button.Text;
    }

    private void QueueOrderDock()
    {
        if (_dockPending || !OrdersVisible) return;
        _dockPending = true;
        Callable.From(() =>
        {
            _dockPending = false;
            if (OrdersVisible) SyncPlanningBarDock();
        }).CallDeferred();
    }

    private void FitOrderStrip()
    {
        if (_stripDirect is null || _planningBar.Size.X < 100) return;
        var (columns, autoColumns) = ShellPlanningDock.OrderColumns(_planningBar.Size.X, ArmyPointOrderUsesTouch);
        if (_stripDirect.Columns != columns) _stripDirect.Columns = columns;
        if (_stripTools.Columns != autoColumns) _stripTools.Columns = autoColumns;
        if (_stripMore.Columns != autoColumns) _stripMore.Columns = autoColumns;
        FitReturnHomeCell(autoColumns < 3);
        if (_planningBarRow.Columns != autoColumns) _planningBarRow.Columns = autoColumns;
    }

    private void StagePlanStroke()
    {
        if (_planDraftReady || _drawingKind is null) return;
        if (!CanOrderFromStrip() || _armyStripMode != ArmyStripMode.Plan)
        {
            EndDrawing();
            return;
        }
        int count = _drawingKind == FrontLineKind.Offensive ? _offensiveStroke.Count :
            _drawingKind == FrontLineKind.Fallback ? _defensiveStroke.Count : _drawnProvinces.Count;
        if (count == 0) { HandleEmptyStrokeRetry(_drawingKind.Value); return; }
        _planDraftReady = true;
        _planTransientHint = "";
        RefreshPlanningBar();
    }
}
