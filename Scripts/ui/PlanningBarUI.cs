using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>The selected divisions share one order surface across both map shells.</summary>
public partial class DealOrForceGame
{
    private PanelContainer _planningBar;
    private Button _planningExecute, _planningPause;
    private int _activePlans, _preparedPlans;

    private string PlanExecutionStatus()
    {
        if (_activePlans == 0) return Tr("army.strip.paused");
        return _preparedPlans == 0 ? Tr("army.strip.active")
            : Loc.Format("army.strip.running", _activePlans, _activePlans + _preparedPlans);
    }

    private void BuildPlanningBar()
    {
        _planningBar = new PanelContainer { Name = "PlanningBar", Visible = false, MouseFilter = Control.MouseFilterEnum.Stop };
        var style = new StyleBoxFlat
        {
            BgColor = Ui.Colour("planning_bar.background"),
            BorderColor = Ui.Colour("planning_bar.border"),
            CornerRadiusTopLeft = 3, CornerRadiusTopRight = 3, CornerRadiusBottomLeft = 3, CornerRadiusBottomRight = 3,
            ContentMarginLeft = 8, ContentMarginRight = 8, ContentMarginTop = 5, ContentMarginBottom = 5
        };
        style.SetBorderWidthAll(1);
        style.BorderWidthTop = 2;
        style.BorderColor = Ui.Colour("shell.brass_hi");
        // A paper reskin may only supply the general text and surface tokens.
        // Keep its ink legible even when the legacy planning bar is still dark.
        var planning = Ui.Colour("planning_bar.background").Darkened(.17f);
        style.BgColor = OrderStripSkin.Contrast(planning, Ui.Colour("text.bright")) >= 4.5f
            ? planning : Ui.Colour("surface.background");
        style.ShadowSize = 5;
        style.ShadowOffset = new Vector2(0, 3);
        style.ShadowColor = new Color(0, 0, 0, .28f);
        _planningBar.AddThemeStyleboxOverride("panel", style);
        _hudLayer.AddChild(_planningBar);
        Ui.Place(_planningBar, "hud.planning_bar");

        var column = new VBoxContainer { ClipContents = true };
        column.AddThemeConstantOverride("separation", 3);
        _planningBar.AddChild(column);
        BuildPlanningBarControls(column);
        _stripCount.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _stripCount.VerticalAlignment = VerticalAlignment.Center;
        // The row of named actions shares the same theme tokens as its plan tools.
        foreach (var grid in new[] { _planningBarRow, _stripTools, _stripEditing })
            foreach (var child in grid.GetChildren())
                if (child is Button button && !button.HasMeta("atlas_nav_tile"))
                {
                    button.SetMeta("atlas_nav_tile", true);
                    StyleButton(button, button.GetMeta("skin_button_primary", false).AsBool());
                }
    }

    // Keep the summary and the currently relevant action visually distinct, including
    // when the global button skin is reapplied on selection or a language change.
    private void RefreshOrderAppearance()
    {
        OrderStripSkin.Count(_stripCount);
        if (_armyStripMode != ArmyStripMode.Plan) SetStripHintInk("text.bright");
        if (_armyStripMode == ArmyStripMode.More) OrderStripSkin.Key(_stripClearAll, "state.negative");
        if (_armyStripMode == ArmyStripMode.Direct)
        {
            if (_stripMoreButton.Visible) OrderStripSkin.Key(_armyTapOrder, "shell.brass_hi");
            OrderStripSkin.Key(_stripHalt, "state.negative");
            OrderStripSkin.Key(_stripPlan, _activePlans + _preparedPlans == 0 ? "surface.line" :
                _preparedPlans == 0 ? "state.positive" : "state.warning");
        }
        else if (_armyStripMode == ArmyStripMode.Plan)
        {
            if (StripDrawing)
            {
                if (_planDoneButton.Visible) OrderStripSkin.Key(_planDoneButton, "state.positive");
                OrderStripSkin.Key(_planCancelButton, "surface.line");
            }
            else
            {
                if (!_planningExecute.Disabled)
                    OrderStripSkin.Key(_planningExecute, "state.positive");
                if (!_planningPause.Disabled) OrderStripSkin.Key(_planningPause, "state.warning");
                OrderStripSkin.Key(_stripClear, "state.negative");
            }
        }
    }

    // Scenario skins can load after the HUD was built. Read the actual face here
    // instead of assuming that the optional paper palette darkened its background.
    private void SetStripHintInk(string token)
    {
        var ink = Ui.Colour(token);
        if (_planningBar.GetThemeStylebox("panel") is StyleBoxFlat background)
            ink = OrderStripSkin.Ink(background.BgColor, ink);
        if (!_drawFeedback.GetThemeColor("font_color").IsEqualApprox(ink))
            _drawFeedback.AddThemeColorOverride("font_color", ink);
    }

    private static class OrderStripSkin
    {
        private static readonly Dictionary<(string, bool), StyleBoxFlat> Faces = new();
        private static StyleBoxFlat _count;

        static OrderStripSkin() => InterfaceSkin.Changed += () => { Faces.Clear(); _count = null; };

        private static float Luma(Color tone)
        {
            var c = tone.SrgbToLinear();
            return .2126f * c.R + .7152f * c.G + .0722f * c.B;
        }

        internal static float Contrast(Color a, Color b)
        {
            var first = Luma(a) + .05f;
            var second = Luma(b) + .05f;
            return first >= second ? first / second : second / first;
        }

        internal static Color Ink(Color paper, Color preferred)
        {
            if (Contrast(paper, preferred) >= 4.5f) return preferred;
            var theme = Ui.Colour("text.bright");
            if (Contrast(paper, theme) >= 4.5f) return theme;
            return Contrast(paper, Colors.Black) > Contrast(paper, Colors.White) ? Colors.Black : Colors.White;
        }

        internal static void Count(Label label)
        {
            _count ??= new StyleBoxFlat
            {
                BgColor = Ui.Colour("shell.brass_hi"),
                ContentMarginLeft = 6, ContentMarginRight = 6, ContentMarginTop = 5, ContentMarginBottom = 5,
                CornerRadiusTopLeft = 2, CornerRadiusBottomLeft = 2
            };
            if (label.GetThemeStylebox("normal") == _count) return;
            label.AddThemeStyleboxOverride("normal", _count);
            label.AddThemeColorOverride("font_color", Ink(_count.BgColor, Ui.Colour("surface.inset")));
        }

        internal static void Key(Button button, string token)
        {
            var face = Face(token, false);
            if (button.GetThemeStylebox("normal") == face) return;
            // Leave keyboard focus, pressed and unavailable states to the common theme.
            button.BeginBulkThemeOverride();
            try
            {
                button.AddThemeStyleboxOverride("normal", face);
                var hover = Face(token, true);
                button.AddThemeStyleboxOverride("hover", hover);
                button.AddThemeColorOverride("font_color", Ink(face.BgColor, button.GetThemeColor("font_color")));
                button.AddThemeColorOverride("font_hover_color", Ink(hover.BgColor, button.GetThemeColor("font_hover_color")));
            }
            finally { button.EndBulkThemeOverride(); }
        }

        private static StyleBoxFlat Face(string token, bool hover)
        {
            if (Faces.TryGetValue((token, hover), out var cached)) return cached;
            var tone = Ui.Colour(token);
            var face = new StyleBoxFlat
            {
                BgColor = Ui.Colour("surface.inset").Lerp(tone, hover ? .29f : .16f),
                BorderColor = Ui.Colour("surface.line").Lerp(tone, hover ? .96f : .80f),
                BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 3,
                ContentMarginLeft = 4, ContentMarginRight = 4, ContentMarginTop = 5, ContentMarginBottom = 5
            };
            face.SetCornerRadiusAll(3);
            return Faces[(token, hover)] = face;
        }
    }

    /// <summary>Shown while divisions are selected or a tool is in hand; beside the orders panel.</summary>
    private void RefreshPlanningBar()
    {
        if (_planningBar is null) return;
        if (ArmyReadNeeded) { RequestArmyRead(roster: false); return; }
        if (_campaign?.Player is not { IsHuman: true } || ObserverUiRules.IsObserving(_campaign, _observerMode) ||
            _hudLayer is not { Visible: true } || (!_armyRosterCollapsed && _armyPanel is not { Visible: true }))
        {
            if (_stripRecipients.Count > 0) { _stripRecipients.Clear(); LeaveArmyOrderMode(); }
            if (_planningBar.Visible) _planningBar.Visible = false;
            return;
        }
        var mine = SelectedPlayerDivisions();
        if (!StripSelectionMatches())
        {
            LeaveArmyOrderMode();
            _stripRecipients.Clear();
            _stripRecipients.AddRange(mine);
        }
        var show = _rosterChoiceSource is null && StripSelectionMatches() && !EvaluateAnyShellModalOpen() && !IsSystemModalBlockingCampaignInput();
        if (!show) LeaveArmyOrderMode();
        if (_planningBar.Visible != show) _planningBar.Visible = show;
        if (!show)
        {
            if (_rosterChoiceSource is not null && UseOrdersDrawers && _armyPanel.IsVisibleInTree())
            {
                if (IsNewShellActive)
                {
                    var ctx = _shell.Context;
                    ctx.NavigationRoot.Visible = ctx.ReportsRoot.Visible = ctx.LayersRoot.Visible = ctx.ArmiesRoot.Visible = false;
                }
                SyncPlanningBarDock();
            }
            return;
        }


        // A second click must never reverse the first order. Keep both controls in place.
        _activePlans = _preparedPlans = 0;
        foreach (var army in mine)
        {
            if (!IsOffensive(army)) continue;
            if (army.PlanActive) _activePlans++;
            else _preparedPlans++;
        }
        _planningExecute.Disabled = _preparedPlans == 0;
        _planningPause.Disabled = _activePlans == 0;
        _planningExecute.AccessibilityName = _planningExecute.Text = Tr("Execute");
        _planningPause.AccessibilityName = _planningPause.Text = Tr("army.strip.pause");
        StyleButton(_planningExecute, !_planningExecute.Disabled);
        StyleButton(_planningPause, false);
        RefreshDrawingUi();
        SyncPlanningBarDock();
        FitOrderStrip();
    }

    private void SetPlanningExecution(bool active)
    {
        if (_armyStripMode != ArmyStripMode.Plan || StripDrawing || !CanOrderFromStrip()) return;
        IssuePlanExecution(active);
        RefreshPlanningBar();
    }
}
