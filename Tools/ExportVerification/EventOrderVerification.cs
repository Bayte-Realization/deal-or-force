// SPDX-License-Identifier: GPL-3.0-only
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // Send a single physical contact through the engine. Injecting an extra
    // mouse click here can activate the same button twice in the phone profile.
    private static void PressDecisionButton(DealOrForceGame game, Button button)
    {
        if (!Platform.GodotPlatformBridge.EmulatedPhone)
        {
            PressEventControl(game, button);
            return;
        }
        var point = button.GetViewport().GetFinalTransform() * button.GetGlobalTransformWithCanvas() * (button.Size * .5f);
        Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = point, Pressed = true });
        Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = point, Pressed = false });
    }

    private async Task VerifyFoldWithOrders(DealOrForceGame game, PendingCampaignEvent pending, string label)
    {
        var world = game.VerificationWorld;
        var units = world.Armies.Where(a => ArmyInteraction.CanSelect(world, a) && a.Personnel > 0).Take(3).ToArray();
        Check(units.Length == 3, "the current player has three units to select under an event");
        if (units.Length != 3) return;
        var stamp = EventStamp(world, pending);
        var orders = world.Commands.Count;
        PressDecisionButton(game, (Button)game.FindChild("EventFold", true, false));
        await Wait(.16);
        try
        {
            game.VerificationPickOrderUnits(units);
            await Wait(.45);
            var button = (Button)game.FindChild("EventReminder", true, false);
            await Capture(label + "-orders");
            Check(game.VerificationOrderSelection(units), label + " three divisions can be inspected with a folded event");
            Check(button.IsVisibleInTree(), label + " return to event is visible while giving orders");
            if (!button.IsVisibleInTree()) return;
            CheckFits(button, label + " return to event during orders");
            Check(game.VerificationReminderClear(button), label + " return button leaves army controls free");
            PressDecisionButton(game, button);
            await Wait(.25);
            Check(DispatchShown(game, "CampaignEvent") && !button.IsVisibleInTree(),
                label + " one tap reopens a folded event over the army panel");
            Check(world.PendingEvents.Contains(pending), label + " restoring keeps the pending choice");
            Check(EventStamp(world, pending) == stamp, label + " restoring preserves the world, deadline and pause");
            Check(orders == world.Commands.Count, label + " inspecting a decision issues no order");
            Check(game.VerificationGlobe.VerificationArmyIdsMatch(units.Select(unit => unit.Id)),
                label + " the same units stay selected behind the open event");
            PressDecisionButton(game, (Button)game.FindChild("EventFold", true, false));
            await Wait(.3);
            Check(game.VerificationOrderSelection(units) && button.IsVisibleInTree(),
                label + " the recipients and the reminder return with the order strip");
            game.VerificationClearOrderUnits();
            await Wait(.35);
            CheckFoldedEvent(game, button, pending, label + " after orders");
            if (button.IsVisibleInTree()) PressDecisionButton(game, button);
            await Wait(.25);
            Check(DispatchShown(game, "CampaignEvent"), label + " the normal reminder reopens the same event");
        }
        finally
        {
            if (!game.VerificationOrderSelectionEmpty) game.VerificationClearOrderUnits();
            await Wait(.25);
        }
    }
}

public partial class DealOrForceGame
{
    internal bool VerificationReminderClear(Button reminder)
    {
        var area = reminder.GetGlobalRect();
        return new Control[] { _armyPanel, _planningBar, _orderTabs, _armyBar, _hudDatePlate }
            .All(control => control?.IsVisibleInTree() != true || !area.Intersects(control.GetGlobalRect()));
    }
}
