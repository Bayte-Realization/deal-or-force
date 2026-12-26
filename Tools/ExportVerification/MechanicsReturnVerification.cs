using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace DealOrForce;

public partial class ExportVerification
{
    // Enter through the real front menu. Opening the editor on a pre-existing
    // campaign would mask the missing return surface after a scene transition.
    private async Task VerifyMechanicsReturn(MainMenuScene menu)
    {
        var tree = GetTree();
        var viewport = GetViewport();
        await ConfigureVerificationWindow();
        await Wait(.4);
        void Press(Node root, string name)
        {
            var control = root.FindChild(name, true, false) as Button;
            if (control is null || control.Disabled) throw new InvalidOperationException($"Unavailable {name}");
            control.EmitSignal(BaseButton.SignalName.Pressed);
        }

        Press(menu, "ScenariosEditor");
        await Wait(.5);
        var list = menu.FindChild("ScenarioList", true, false);
        var card = list.FindChildren("*", "Button", true, false).OfType<Button>()
            .First(b => b.HasMeta("scenario_id") && b.GetMeta("scenario_id").AsString() == "2024");
        card.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.2);
        Press(menu, "OpenWorldMechanics");
        var stop = Time.GetTicksMsec() + 180_000;
        while (Time.GetTicksMsec() < stop &&
               tree.CurrentScene is not DealOrForceGame { VerificationWorldMechanicsOpen: true })
            await Wait(.25);
        var game = tree.CurrentScene as DealOrForceGame;
        Check(game is { VerificationWorldMechanicsOpen: true }, "front menu opens world mechanics directly");
        if (game is null || !game.VerificationWorldMechanicsOpen) return;
        var world = game.VerificationWorld;
        await Wait(.4);
        await Capture("mechanics-direct");
        foreach (var route in new[] { "WorldMechanicsDone", "CloseWorldMechanics", "Escape", "SystemBack" })
        {
            if (route != "WorldMechanicsDone")
            {
                Press(game, "OpenWorldMechanics");
                await Wait(.3);
            }
            Check(game.VerificationWorldMechanicsOpen, $"editor visible before {route}");
            if (route == "SystemBack") GetWindow().EmitSignal(Window.SignalName.GoBackRequested);
            else if (route == "Escape")
            {
                using var down = new InputEventKey { Pressed = true, Keycode = Key.Escape, PhysicalKeycode = Key.Escape };
                using var up = new InputEventKey { Keycode = Key.Escape, PhysicalKeycode = Key.Escape };
                viewport.PushInput(down, true);
                viewport.PushInput(up, true);
            }
            else Press(game, route);
            await Wait(.4);
            var exit = game.FindChild("WorkshopMainMenu", true, false) as Button;
            var back = exit is { Disabled: false } && exit.IsVisibleInTree() &&
                exit.GetGlobalRect().Intersects(viewport.GetVisibleRect());
            Check(back && !game.VerificationWorldMechanicsOpen && game.VerificationWorld == world,
                $"{route} returns to a usable workshop in the same world");
            if (route == "WorldMechanicsDone") await Capture("mechanics-return");
            if (!back) return;
        }
        Press(game, "WorkshopMainMenu");
        for (int i = 0; i < 80 && tree.CurrentScene is not MainMenuScene; i++) await Wait(.15);
        await Wait(.5);
        Check(tree.CurrentScene is MainMenuScene &&
            tree.CurrentScene.FindChild("ScenariosEditor", true, false) is Button { Disabled: false },
            "workshop can return to the main menu after a direct editor visit");
    }
}
