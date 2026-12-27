using Godot;
using DealOrForce.Simulation;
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
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") is "english" or "russian")
        {
            Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
            game.Call("RefreshLocalisedText");
        }
        await Wait(.4);
        await Capture("mechanics-direct");
        await VerifyMechanicsCategories(game);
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

    private async Task VerifyMechanicsCategories(DealOrForceGame game)
    {
        var tabs = game.FindChild("MechanicsTabs", true, false) as GridContainer;
        var body = game.FindChild("WorldMechanicsRows", true, false)?.GetParent()?.GetParent() as ScrollContainer;
        Check(tabs is not null && body is not null, "mechanic categories and scrollable content exist");
        if (tabs is null || body is null) return;
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        var buttons = tabs.GetChildren().OfType<Button>().ToArray();
        var bounds = ((Control)tabs.GetParent()).GetGlobalRect().Grow(1);
        Check(buttons.Length > 0 && buttons[0].Text == Loc.Get("Ready sets"),
            $"tab language matches {Loc.Language}");
        Check(buttons.Length >= 10 && buttons.All(b => bounds.Encloses(b.GetGlobalRect())),
            $"all {buttons.Length} stock categories visible together");
        Check(body.Size.Y >= (touch ? 290 : 220), $"mechanic list has {body.Size.Y:0} px available");
        foreach (var b in buttons)
        {
            b.EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(.12);
            var available = b.Size - b.GetThemeStylebox("normal").GetMinimumSize();
            var text = b.GetThemeFont("font").GetMultilineStringSize(b.Text, HorizontalAlignment.Center,
                available.X, b.GetThemeFontSize("font_size"));
            Check(!b.ClipText && !string.IsNullOrWhiteSpace(b.Text) && b.Size.Y >= (touch ? 48 : 32) &&
                text.X <= available.X + 1 && text.Y <= available.Y + 1 && bounds.Encloses(b.GetGlobalRect()),
                $"{b.Text} fits when selected ({text} in {available})");
            Check(body.ScrollVertical == 0, $"{b.Name} opens at the top");
            if (b.Name == "MechanicsTab_armed_forces")
            {
                var area = body.GetGlobalRect().Grow(1);
                var visible = body.FindChildren("Mechanic_*", "HBoxContainer", true, false).OfType<Control>()
                    .Count(row => row.IsVisibleInTree() && area.Encloses(row.GetGlobalRect()));
                Check(visible >= 5, $"{visible} complete switches and explanations visible before scrolling");
                await Capture("mechanics-categories");
            }
            body.ScrollVertical = 300;
        }
        buttons[0].EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.2);
    }
}
