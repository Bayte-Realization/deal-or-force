using System;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

/// <summary>
/// Write-lock-safe command dispatch, lazy stroke anchoring, touch-native prompts,
/// scrollable planning-bar chrome with Cancel/Done actions, and NewShell z-order / dock
/// helpers for <see cref="DealOrForceGame"/>'s battle-plan and army-orders UI.
/// </summary>
public partial class DealOrForceGame
{
    private GridContainer _planningBarRow;
    private Button _planCancelButton;
    private Button _planDoneButton;
    private string _planTransientHint = "";

    private static bool IsTouchPrimaryUi => Platform.PlatformProfile.Current?.IsTouchPrimary == true;

    /// <summary>
    /// Executes battle-plan mutations safely under <see cref="BackgroundSimRunner.RunWrite"/>
    /// whenever the background worker is active, publishes a fresh visual snapshot immediately,
    /// and wakes globe rendering so drawn lines appear on Frame 0 even while paused.
    /// </summary>
    private void ApplyBattlePlanCommands(Action<Campaign> enqueue)
    {
        if (_campaign is null) return;
        if (_simRunner is not null && _simRunner.IsActive &&
            ReferenceEquals(_simRunner.Campaign, _campaign) &&
            !_campaign.AccessGate.IsWriterHeldByCurrentThread)
        {
            _simRunner.RunWrite(c =>
            {
                enqueue(c);
                c.Commands.ApplyAll(c);
            }, refreshSnapshot: true);
        }
        else
        {
            enqueue(_campaign);
            _campaign.Commands.ApplyAll(_campaign);
        }
        _globe?.RefreshBattlePlans();
        _globe?.WakeGlobeRendering();
    }

    private void CancelBattlePlanDrawing()
    {
        EndDrawing();
        SetArmyFeedback(Tr("The line was abandoned."));
    }

    private void OnBorderStrokeCanceled()
    {
        _planDraftReady = false;
        _borderDraft = null;
        _editingBorderId = -1;
        _drawnProvinces.Clear();
        _offensiveStroke.Clear();
        _offensiveSource = null;
        _defensiveStroke.Clear();
        _defensiveStrokeValid = false;
        _globe?.ClearPlanPreview();
        RefreshDrawingUi();
    }

    /// <summary>
    /// Forgiving drag anchor: if a drag started slightly inland (or on friendly territory for
    /// an offensive arrow) and then crossed onto valid border / target / controlled land, start
    /// the stroke seamlessly instead of dropping the entire drag.
    /// </summary>
    private bool TryLazyAnchorBorderStroke(GlobePick pick)
    {
        var owner = _campaign?.Player?.Id ?? -1;
        if (owner < 0 || !SelectedPlayerArmies().Any()) return false;

        if (_drawingKind == FrontLineKind.Fallback)
        {
            if (_defensiveStrokeValid) return true;
            if (!DefensivePlanning.IsPost(_campaign, owner, pick.ProvinceId)) return false;
            _defensiveStrokeValid = true;
            _planTransientHint = "";
            return true;
        }

        if (_drawingKind == FrontLineKind.Offensive)
        {
            if (_offensiveSource is null)
                _offensiveSource = OffensivePlanning.Source(_campaign, SelectedPlayerArmies());
            if (_offensiveSource is null) return false;
            _planTransientHint = "";
            return true;
        }

        if (_drawingKind == FrontLineKind.Defence && _borderDraft is null)
        {
            var foreign = BorderFronts.ForeignAt(_campaign, owner, pick.ProvinceId);
            if (foreign < 0) return false;
            _planTransientHint = "";
            _editingStart = false;
            _borderDraft = new DrawnFrontLine
            {
                NationId = owner,
                Kind = FrontLineKind.Defence,
                BorderNationId = foreign,
                WholeBorder = false,
                StartLatitude = pick.Latitude,
                StartLongitude = pick.Longitude,
                EndLatitude = pick.Latitude,
                EndLongitude = pick.Longitude
            };
            return true;
        }
        return _borderDraft is not null;
    }

    /// <summary>
    /// Keeps the drawing tool armed with a visible on-bar guidance message when a click or drag
    /// missed valid territory, rather than silently exiting drawing mode.
    /// </summary>
    private bool HandleEmptyStrokeRetry(FrontLineKind kind)
    {
        if (kind == FrontLineKind.AreaDefence) return false;
        var touch = IsTouchPrimaryUi;
        var key = kind switch
        {
            FrontLineKind.Defence => touch ? "mobile.plan.need_border_retry" : "plan.pc.need_border_retry",
            FrontLineKind.Offensive => touch ? "mobile.plan.need_enemy_retry" : "plan.pc.need_enemy_retry",
            _ => touch ? "mobile.plan.need_own_retry" : "plan.pc.need_own_retry"
        };
        _planTransientHint = Tr(key);
        SetArmyFeedback(_planTransientHint);
        _borderDraft = null;
        _offensiveStroke.Clear();
        _defensiveStroke.Clear();
        _defensiveStrokeValid = false;
        _drawnProvinces.Clear();
        _globe?.ClearPlanPreview();
        RefreshDrawingUi();
        return true;
    }

    private void BuildPlanningBarControls(VBoxContainer column)
    {
        _planningBar.ClipContents = true;
        var isTouch = ArmyPointOrderUsesTouch;
        var height = isTouch ? 54f : MathF.Max(34, Ui.Metric("planning_bar.button_height", 30));

        _drawFeedback = new Label
        {
            Text = "",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.Off,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        _drawFeedback.AddThemeFontSizeOverride("font_size", Ui.Text(Ui.TypeStep((int)Ui.Metric("planning_bar.hint_font", 11))));
        _drawFeedback.AddThemeColorOverride("font_color", Ui.Colour("text.caption"));
        if (isTouch) _drawFeedback.AddThemeFontSizeOverride("font_size", Ui.Text(15));
        BuildOrderStrip(column, height);
        _stripTools = OrderGrid(column, "ArmyAutomatic", 3);
        AddOrderButton(_stripTools, "army_defend", ArmyOrder.DefendFront, "Front line",
            "Hold the assigned sector of the front. Entrench, recover, and repel what comes.");
        AddOrderButton(_stripTools, "army_advance", ArmyOrder.AdvanceFront, "Offensive line",
            "Push the front forward across its whole width once the plan is ready.");
        AddOrderButton(_stripTools, "army_spearhead", ArmyOrder.Spearhead, "Spearhead",
            "Drive at the last selected enemy region, or at the war goal if none was picked.");
        AddOrderButton(_stripTools, "army_reserve", ArmyOrder.ReserveFront, "Reserve",
            "Stand behind the contact line, recover faster and reinforce defensive battles nearby.");

        var autoFront = StripButton(_stripTools, "ArmyAutoDeploy", "Auto-deploy", () =>
        {
            if (!CanOrderFromStrip() || _armyStripMode != ArmyStripMode.Automatic) return;
            LeaveArmyOrderMode();
            AutoDeployFront();
            RefreshPlanningBar();
        }, height);
        ArmyCommandTip(autoFront, "Auto-deploy", "Spread the selection across unique sectors of the active front.");



        _planningBarRow = OrderGrid(column, "PlanningBarRow", 3);
        var wholeFront = ArmyIconButton("Whole front", AssignWholeFront, 0, height, false, "plan_front");
        wholeFront.Name = "WholeFront";
        ArmyCommandTip(wholeFront, "Whole front",
            "One front along every land border with every country at war with you: all wars, their allies and occupied ground. It grows and shrinks by itself as the line moves and as enemies join the war or make peace, and the selection spreads along all of it. Pressing it for another army group adds that group to the same front.");


        AddPlanningDrawButton(_planningBarRow, "One border", "plan_front", FrontLineKind.Defence, height,
            "Front on one border", isTouch ? "mobile.plan.one_border_tip" : "plan.pc.one_border_tip");
        AddPlanningDrawButton(_planningBarRow, "Attack", "plan_attack", FrontLineKind.Offensive, height,
            "Offensive", isTouch ? "mobile.plan.attack_tip" : "plan.pc.attack_tip");
        AddPlanningDrawButton(_planningBarRow, "Defend", "plan_fallback", FrontLineKind.Fallback, height,
            "Defensive line", isTouch ? "mobile.plan.defend_tip" : "plan.pc.defend_tip");

        AddPlanningDrawButton(_planningBarRow, "area to guard", "army_defend", FrontLineKind.AreaDefence, height,
            "area to guard", "plan.bar.done_tip");
        _planningBarRow.AddChild(wholeFront);
        _planEraserButton = ArmyIconButton("Eraser", TogglePlanEraser, isTouch ? 44 : 0, height, false, "plan_erase");
        ArmyCommandTip(_planEraserButton, "Eraser",
            isTouch ? "mobile.plan.eraser_tip" : "Click a plan on the map to erase it. An offensive arrow erases only its objective and keeps the front it leaves from.");
        _planningBarRow.AddChild(_planEraserButton);



        _planningExecute = ArmyIconButton("Execute", () => SetPlanningExecution(true), 0, height, true, "plan_execute");
        _planningExecute.Name = "ArmyStripExecute";
        _planningExecute.FocusMode = FocusModeEnum.All;
        _planningExecute.ClipText = true;
        _planningExecute.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _stripEditing.AddChild(_planningExecute);
        ArmyCommandTip(_planningExecute, "Execute",
            "Set the selected offensive going: the divisions advance phase by phase and stop after the last objective. Fronts and defensive lines are not affected.");
        _planningPause = StripButton(_stripEditing, "ArmyStripPause", "army.strip.pause",
            () => SetPlanningExecution(false), height);
        ArmyCommandTip(_planningPause, "Executing",
            "The offensive is under way. Press to hold it: the divisions stop on their front, dig in and build up the plan again.");

        var clear = StripButton(_stripEditing, "ArmyStripClear", "Clear plans", () =>
        {
            if (_armyStripMode == ArmyStripMode.Plan && !StripDrawing && CanOrderFromStrip()) ClearDrawnLine();
        }, height);
        _stripClear = clear;
        ArmyCommandTip(clear, "Clear plans", "Delete the plans of the selected divisions and stop their planned movement. Battles already joined go on.");


        _planDoneButton = ActionButton(Tr("plan.bar.done"), CommitDrawnLine, isTouch ? 74 : 64, height, primary: true);
        _planDoneButton.Name = "PlanDrawDone";
        _planDoneButton.TooltipText = Ui.Tip(Tr("plan.bar.done_tip"));
        _planDoneButton.Visible = false;
        _planDoneButton.FocusMode = FocusModeEnum.All;
        _stripEditing.AddChild(_planDoneButton);

        _planCancelButton = ActionButton(Tr("plan.bar.cancel"), CancelBattlePlanDrawing, isTouch ? 82 : 68, height, primary: false);
        _planCancelButton.Name = "PlanDrawCancel";
        _planCancelButton.TooltipText = Ui.Tip(Tr("plan.bar.cancel_tip"));
        _planCancelButton.Visible = false;
        _planCancelButton.FocusMode = FocusModeEnum.All;
        _stripEditing.AddChild(_planCancelButton);

        foreach (var node in _planningBarRow.GetChildren())
            if (node is Button button) FitToolButton(button, height);
        FitToolButton(_planningExecute, height);
        FitToolButton(_planningPause, height);
        FitToolButton(_planDoneButton, height);
        FitToolButton(_planCancelButton, height);
        BuildOrdersDrawerTabs();
        _planningBar.Resized += QueueOrderDock;
        _planningBar.MinimumSizeChanged += QueueOrderDock;
        _planningBar.VisibilityChanged += () =>
        {
            if (!_planningBar.Visible) RestoreOrderChrome();
            if (!_planningBar.Visible && (_armyStripMode != ArmyStripMode.Direct || StripPointArmed))
                LeaveArmyOrderMode();
        };
    }

    private void AddPlanningDrawButton(
        Container parent, string label, string icon, FrontLineKind kind, float height, string name, string helpKey)
    {
        var button = ArmyIconButton(label, () => ToggleDrawing(kind), 92, height, false, icon);
        ArmyCommandTip(button, name, helpKey);
        button.Name = kind == FrontLineKind.Defence ? "ArmyDrawFront" : "ArmyDraw" + kind;
        button.FocusMode = FocusModeEnum.All;
        _drawButtons[kind] = button;
        parent.AddChild(button);
    }

    private void FormatDrawingFeedback()
    {
        var activeTool = _drawingKind is not null || _erasingPlans;
        if (IsInstanceValid(_planCancelButton))
        {
            _planCancelButton.Visible = activeTool;
            _planCancelButton.Text = Tr("plan.bar.cancel");
        }
        if (IsInstanceValid(_planDoneButton))
        {
            _planDoneButton.Visible = _planDraftReady || _drawingKind == FrontLineKind.AreaDefence;
            _planDoneButton.Text = Tr("army.strip.accept");
        }
        if (!IsInstanceValid(_drawFeedback)) return;
        RefreshOrderStripLayout();
        if (_armyStripMode == ArmyStripMode.Direct) return;
        if (_armyStripMode is ArmyStripMode.Automatic or ArmyStripMode.More)
        {
            _drawFeedback.Text = Tr(_armyStripMode == ArmyStripMode.More ? "army.strip.orders_more" : "army.strip.automatic");
            _drawFeedback.TooltipText = _drawFeedback.Text;
            return;
        }

        var hasWarning = !string.IsNullOrEmpty(_planTransientHint);
        if (hasWarning && _borderDraft is null && _offensiveStroke.Count == 0 && _defensiveStroke.Count == 0)
        {
            _drawFeedback.Text = _planTransientHint;
            SetStripHintInk("state.warning");
            return;
        }

        var touch = IsTouchPrimaryUi;
        _drawFeedback.Text = _planDraftReady ? Tr("army.strip.draft") + " · " + DrawName(_drawingKind.Value)
            : activeTool ? ResolveDrawingPromptText(touch)
            : _activePlans + _preparedPlans == 0 ? Tr("army.strip.plan_hint")
            : PlanExecutionStatus();
        _drawFeedback.TooltipText = activeTool ? _drawFeedback.Text : OffensiveStatus();
        SetStripHintInk(activeTool ? "text.bright" : "text.muted");
    }

    private string ResolveDrawingPromptText(bool touch)
    {
        if (_erasingPlans)
            return Tr(touch ? "mobile.plan.eraser_idle" : "Eraser: click one of your plans. Offensive arrows erase the objective only. Esc cancels.");
        if (_drawingKind is null)
            return OffensiveStatus();
        if (_drawingKind == FrontLineKind.Defence)
        {
            if (_borderDraft is not null)
                return Tr("army.strip.draft") + " · " + DrawName(_drawingKind.Value) + " · " + _drawnProvinces.Count;
            if (!touch && _borderHoverCountry >= 0 && _campaign?.NationById(_borderHoverCountry) is { } neighbour)
                return Loc.Format("plan.pc.border_hover", neighbour.DisplayName, _drawnProvinces.Count);
            return Tr(touch ? "mobile.plan.border_idle" : "plan.pc.border_idle");
        }
        if (_drawingKind == FrontLineKind.Offensive)
        {
            if (touch && _offensiveStroke.Count == 0) return Tr("mobile.plan.offensive_idle");
            return Tr("army.strip.draft") + " · " + DrawName(_drawingKind.Value) + " · " + _offensiveStroke.Count;
        }
        if (_drawingKind == FrontLineKind.Fallback)
        {
            if (touch && _defensiveStroke.Count == 0) return Tr("mobile.plan.fallback_idle");
            return Tr("army.strip.draft") + " · " + DrawName(_drawingKind.Value) + " · " + _defensiveStroke.Count;
        }
        return DrawName(_drawingKind.Value) + " · " + _drawnProvinces.Count + " · " + Tr("army.strip.accept");
    }

    private (float Width, float Height) MeasurePlanningBarDesiredSize()
    {
        var isTouch = IsTouchPrimaryUi;
        var rowW = _armyStripMode == ArmyStripMode.Direct ? 582f : 610f;
        var minH = _planningBar is not null && IsInstanceValid(_planningBar)
            ? _planningBar.GetCombinedMinimumSize().Y
            : 0f;
        var wantedH = MathF.Max(minH, isTouch ? 74f : 60f);
        return (MathF.Max(340f, rowW), wantedH);
    }

    private void RaiseArmyAndPlanningChromeForNewShell(bool modalOpen)
    {
        if (modalOpen || _hudLayer is null || _newShellRoot is null || !IsInstanceValid(_newShellRoot)) return;
        var targetIdx = Math.Min(_hudLayer.GetChildCount() - 1, _newShellRoot.GetIndex() + 1);
        if (_armyPanel is { Visible: true } && IsInstanceValid(_armyPanel) && _armyPanel.GetIndex() < _newShellRoot.GetIndex())
            _hudLayer.MoveChild(_armyPanel, targetIdx);
        if (_planningBar is { Visible: true } && IsInstanceValid(_planningBar) && _planningBar.GetIndex() < _newShellRoot.GetIndex())
            _hudLayer.MoveChild(_planningBar, Math.Min(_hudLayer.GetChildCount() - 1, _newShellRoot.GetIndex() + 1));
        if (_compactProvincePopover is { Visible: true } && IsInstanceValid(_compactProvincePopover))
            _compactProvincePopover.MoveToFront();
    }

    private void DockPlanningBarClassic()
    {
        if (!IsInstanceValid(_armyBar) || !IsInstanceValid(_planningBar)) return;
        // ArmyBar positions itself beside this panel. Follow the fixed rail
        // instead of feeding the previous frame's panel width back into it.
        var left = _hudNavigationPanel is { Visible: true } rail
            ? rail.GetGlobalRect().End.X - _hudLayer.GetGlobalRect().Position.X + Ui.Gap(8)
            : float.IsNaN(_armyBarBaseLeft) ? _armyBar.OffsetLeft : _armyBarBaseLeft;
        if (_armyPanel is { Visible: true })
        {
            // Reserve the right column for dispatches, including reskins with a wider rail.
            var side = _armyPanel.Size;
            var top = MathF.Max(112, _armyPanel.Position.Y);
            _armyPanel.SetAnchorsPreset(LayoutPreset.TopLeft);
            _armyPanel.Position = new Vector2(left, top);
            _armyPanel.Size = new Vector2(side.X, MathF.Min(side.Y, _armyBar.Position.Y - top - 8));
            left = _armyPanel.Position.X + _armyPanel.Size.X + 10;
        }
        var vpW = _hudLayer?.Size.X > 320f ? _hudLayer.Size.X : GetViewportRect().Size.X;
        var (desiredW, desiredH) = MeasurePlanningBarDesiredSize();
        var maxRight = vpW - 12f;
        if (_mapControlsPanel is { Visible: true } && IsInstanceValid(_mapControlsPanel))
            maxRight = MathF.Min(maxRight, _mapControlsPanel.GetGlobalRect().Position.X - 10f);
        var clampedW = MathF.Max(220f, MathF.Min(desiredW, maxRight - left));
        _planningBar.SetAnchorsPreset(LayoutPreset.TopLeft);
        _planningBar.Position = new Vector2(left, _armyBar.Position.Y - desiredH - 8);
        _planningBar.Size = new Vector2(clampedW, desiredH);
        FitOrderStrip();
    }
}
