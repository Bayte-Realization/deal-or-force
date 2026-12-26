// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private void ArmEraserFromMore()
    {
        if (_armyStripMode != ArmyStripMode.More || !CanOrderFromStrip()) return;
        ChangeOrderMode(ArmyStripMode.Plan);
        TogglePlanEraser();
        RefreshPlanningBar();
    }

    private void ReviewPlanRemoval(bool country)
    {
        var mode = country ? ArmyStripMode.More : ArmyStripMode.Plan;
        if (_armyStripMode != mode || StripDrawing || !CanOrderFromStrip()) return;
        if (GetChildren().OfType<ConfirmationDialog>().Any(dialog => dialog.Visible)) return;
        var world = _campaign;
        var read = !world.AccessGate.IsHeldByCurrentThread;
        if (read && !world.TryEnterRead(24, requestWindowOnMiss: true))
        {
            SetArmyFeedback(Tr("The world is busy finishing a step. Try again in a moment."));
            return;
        }
        ArmyPlanRemoval review;
        try { review = new ArmyPlanRemoval(world, world.Player, _stripRecipients); }
        finally { if (read) world.ExitRead(); }

        if (review.Country.Lines.Length == 0)
        {
            SetArmyFeedback(Tr("army.plan.none"));
            return;
        }
        ShowPlanRemovalDialog(review, mode);
    }

    private void ShowPlanRemovalDialog(ArmyPlanRemoval review, ArmyStripMode mode)
    {
        var dialog = new ConfirmationDialog
        {
            Name = "ConfirmPlanRemoval", Exclusive = true, Theme = ScenarioEditorTheme.Create()
        };
        dialog.Theme.SetStylebox("panel", "AcceptDialog",
            ScenarioEditorTheme.Surface("shell.background", "shell.border", 16));
        var width = Math.Clamp((int)GetViewport().GetVisibleRect().Size.X - 80, 260, 510);
        var body = new VBoxContainer { CustomMinimumSize = new Vector2(width, 0) };
        body.AddThemeConstantOverride("separation", 10);
        var all = new CheckBox
        {
            Name = "AllCountryPlans", Text = Tr("army.plan.country"),
            ButtonPressed = mode == ArmyStripMode.More || review.Selected.Lines.Length == 0,
            Visible = review.Selected.Lines.Length > 0 && review.Country != review.Selected,
            CustomMinimumSize = new Vector2(0, 46)
        };
        var detail = new Label
        {
            Name = "PlanRemovalDetail", AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(width, 96)
        };
        body.AddChild(all);
        body.AddChild(detail);
        dialog.AddChild(body);
        var cancel = dialog.GetCancelButton();
        cancel.Text = Tr("Cancel");
        cancel.CustomMinimumSize = dialog.GetOkButton().CustomMinimumSize = new Vector2(128, 46);
        AddChild(dialog);
        void Explain(bool country)
        {
            dialog.Title = Tr(country ? "army.plan.confirm_country" : "army.plan.confirm_selection");
            dialog.GetOkButton().Text = Tr(country ? "army.plan.remove_all" : "army.plan.remove");
            detail.Text = PlanRemovalSummary(review.For(country), country);
        }
        all.Toggled += Explain;
        Explain(all.ButtonPressed);
        dialog.Confirmed += () =>
        {
            var country = all.ButtonPressed;
            dialog.Hide();
            dialog.QueueFree();
            ConfirmPlanRemoval(review, country, mode);
        };
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered();
        cancel.GrabFocus();
    }

    private static string PlanRemovalSummary(ArmyPlanRemoval.Scope scope, bool country)
    {
        var text = Loc.Format(country ? "army.plan.country_count" : "army.plan.selected_count",
            scope.Lines.Length, scope.Members.Length, scope.OutsideSelection);
        if (scope.KeepOrders.Length > 0) text += "\n" + Loc.Format("army.plan.keep", scope.KeepOrders.Length);
        return text + "\n" + Tr("army.plan.battles");
    }

    private void ConfirmPlanRemoval(ArmyPlanRemoval review, bool country, ArmyStripMode mode)
    {
        if (_armyStripMode != mode || StripDrawing || !CanOrderFromStrip()) return;
        var refusal = "army.plan.changed";
        ApplyBattlePlanCommands(c => refusal = review.Submit(c, _stripRecipients, country));
        if (refusal.Length > 0) { SetArmyFeedback(Tr(refusal)); return; }
        ShowSelectedArmies();
        OrderReceipt(Tr(IsNetworkClient ? "Order sent to the host. Awaiting confirmation." :
            country ? "army.plan.done_all" : "army.plan.done_selection"));
    }
}
