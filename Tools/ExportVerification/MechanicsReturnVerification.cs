using Godot;
using DealOrForce.Platform;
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
        var language = SettingsCatalog.Chosen("language");
        var text = SettingsCatalog.Chosen(Ui.PhoneTextSetting);
        try
        {
            await ConfigureMechanicsWindow(menu);
            if (!await VerifyMenuMechanics(menu)) return;
            var game = await OpenMechanicsFromMenu(menu);
            if (game is not { VerificationWorldMechanicsOpen: true }) return;
            await Wait(.4);
            await Capture("mechanics-direct");
            await VerifyMechanicsCategories(game);
            if (!await VerifyMechanicsExits(game)) return;
            if (GodotPlatformBridge.EmulatedPhone && DisplayServer.GetName() != "headless")
                await VerifyReturnedWorkshop(game);
            await LeaveReturnedWorkshop(game);
        }
        finally
        {
            if (GodotPlatformBridge.EmulatedPhone) SettingsCatalog.Store(Ui.PhoneTextSetting, text);
            if (SettingsCatalog.Chosen("language") != language)
            {
                SettingsCatalog.Store("language", language);
                Loc.Language = language;
            }
        }
    }

    private async Task ConfigureMechanicsWindow(MainMenuScene menu)
    {
        await ConfigureVerificationWindow();
        if (GodotPlatformBridge.EmulatedPhone)
        {
            GetTree().Root.Size = GodotPlatformBridge.EmulatedCanvas;
            SettingsCatalog.Store(Ui.PhoneTextSetting, "0");
        }
        // The workshop underneath the modal is built during the scene change.
        var requested = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
        if (requested is "english" or "russian")
        {
            SettingsCatalog.Store("language", requested);
            menu.Call("ApplyMenuSetting", "language");
        }
        await Wait(.4);
    }

    private async Task LeaveReturnedWorkshop(DealOrForceGame game)
    {
        PressMechanicsButton(game, "WorkshopMainMenu");
        var tree = GetTree();
        for (int i = 0; i < 80 && tree.CurrentScene is not MainMenuScene; i++) await Wait(.15);
        await Wait(.5);
        Check(tree.CurrentScene is MainMenuScene &&
            tree.CurrentScene.FindChild("ScenariosEditor", true, false) is Button { Disabled: false },
            "workshop can return to the main menu after a direct editor visit");
    }

    private static void PressMechanicsButton(Node root, string name)
    {
        var control = root.FindChild(name, true, false) as Button;
        if (control is null || control.Disabled) throw new InvalidOperationException($"Unavailable {name}");
        control.EmitSignal(BaseButton.SignalName.Pressed);
    }

    private async Task<DealOrForceGame> OpenMechanicsFromMenu(MainMenuScene menu)
    {
        var tree = GetTree();
        menu.VerificationEnterMechanicsWithWorld();
        var stop = Time.GetTicksMsec() + 180_000;
        while (Time.GetTicksMsec() < stop &&
               tree.CurrentScene is not DealOrForceGame { VerificationWorldMechanicsOpen: true })
            await Wait(.25);
        var game = tree.CurrentScene as DealOrForceGame;
        Check(game is { VerificationWorldMechanicsOpen: true }, "campaign-backed visit opens world mechanics directly");
        return game;
    }

    private async Task<bool> VerifyMechanicsExits(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        foreach (var route in new[] { "WorldMechanicsDone", "CloseWorldMechanics", "Escape", "SystemBack" })
        {
            if (route != "WorldMechanicsDone")
            {
                PressMechanicsButton(game, "OpenWorldMechanics");
                await Wait(.3);
            }
            Check(game.VerificationWorldMechanicsOpen, $"editor visible before {route}");
            ExitMechanics(game, route);
            await Wait(.4);
            var back = WorkshopExitVisible(game);
            Check(back && !game.VerificationWorldMechanicsOpen && game.VerificationWorld == world,
                $"{route} returns to a usable workshop in the same world");
            if (route == "WorldMechanicsDone") await Capture("mechanics-return");
            if (!back) return false;
        }
        return true;
    }

    private bool WorkshopExitVisible(Node host) =>
        host.FindChild("WorkshopMainMenu", true, false) is Button { Disabled: false } exit &&
        exit.IsVisibleInTree() && exit.GetGlobalRect().Intersects(GetViewport().GetVisibleRect());

    private void ExitMechanics(DealOrForceGame game, string route)
    {
        if (route == "SystemBack") GetWindow().EmitSignal(Window.SignalName.GoBackRequested);
        else if (route == "Escape")
        {
            using var down = new InputEventKey { Pressed = true, Keycode = Key.Escape, PhysicalKeycode = Key.Escape };
            using var up = new InputEventKey { Keycode = Key.Escape, PhysicalKeycode = Key.Escape };
            GetViewport().PushInput(down, true);
            GetViewport().PushInput(up, true);
        }
        else PressMechanicsButton(game, route);
    }

    private async Task VerifyReturnedWorkshop(DealOrForceGame game)
    {
        var saved = (TouchSafeFrame.VerificationDisplay, _safeCanvas, _edgeName);
        var text = SettingsCatalog.Chosen(Ui.PhoneTextSetting);
        try
        {
            await CheckReturnedWorkshopSizes(game);
        }
        finally
        {
            (TouchSafeFrame.VerificationDisplay, _safeCanvas, _edgeName) = saved;
            SettingsCatalog.Store(Ui.PhoneTextSetting, text);
        }
    }

    private async Task CheckReturnedWorkshopSizes(DealOrForceGame game)
    {
        _edgeName = "system back";
        _safeCanvas = GetTree().Root.GetVisibleRect().Grow(1f);
        Check(Ui.PhoneTextFloor == 0, "workshop opens at ordinary phone text size");
        CheckReturnedWorkshop(game);
        await Capture("mechanics-return-system-back");

        var screen = EdgeDisplays().Last();
        await RotateCutout(screen, false);
        await TapReturnedBookmark(game);
        SettingsCatalog.Store(Ui.PhoneTextSetting, "18");
        await Wait(.1);
        game.VerificationOpenScenarioLibrary("2024");
        await RotateCutout(screen, true);
        Check(Ui.PhoneTextFloor == 18, "workshop honors the largest phone text");
        await TapReturnedBookmark(game);
        await Capture("mechanics-return-large");
    }

    private Button CheckReturnedWorkshop(DealOrForceGame game)
    {
        var surface = SafeControl(game, "WorkshopSurface");
        CheckReturnedHeader(game, SafeControl(surface, "WorkshopLibraryHeader"));
        var list = (ScrollContainer)SafeControl(surface, "ScenarioList");
        var cards = list.FindChildren("*", "Button", true, false).OfType<Button>()
            .Where(b => b.HasMeta("scenario_id")).ToDictionary(b => b.GetMeta("scenario_id").AsString());
        var area = EdgeRect(list).Grow(1f);
        var visible = cards.Values.Count(b => b.IsVisibleInTree() && area.Encloses(EdgeRect(b)));
        var stock = new[] { "2024", "2024_neutral", "1986", "1986_neutral", "1854", "1619" };
        Check(stock.All(cards.ContainsKey), $"{_edgeName} all stock scenarios available");
        Check(cards.Values.All(b => b.Size.Y >= 58 && !b.Disabled), $"{_edgeName} {cards.Count} full-size touch bookmarks");
        Check(cards["2024"].ButtonPressed && cards.Values.Count(b => b.ButtonPressed) == 1,
            $"{_edgeName} selected start survives the mechanics visit");
        // Test the initial view before PressRosterTarget can scroll the list.
        if (Ui.PhoneTextFloor == 0 && cards.Count == stock.Length)
            Check(list.ScrollVertical == 0 && visible == stock.Length,
                $"{_edgeName} {visible}/{stock.Length} complete starts at ordinary size in {area}");
        if (visible < cards.Count)
            Check(list.GetVScrollBar().Visible, $"{_edgeName} longer lists remain scrollable");
        return cards["1619"];
    }

    private void CheckReturnedHeader(DealOrForceGame game, Control header)
    {
        var mod = DealOrForceGame.AuthorPackageName(game.VerificationSelectedAuthorRoot);
        foreach (var (name, expected) in new[]
        {
            ("WorkshopLibraryTitle", Loc.Get("Scenarios & workshop")),
            ("AuthorPackageDestination", Loc.Format("Editing mod: {0}", mod))
        })
        {
            var label = (Label)SafeControl(header, name);
            Check(label.Text == expected && label.GetLineCount() == label.GetVisibleLineCount() &&
                label.GetCharacterBounds(expected.Length - 1).HasArea(),
                $"{_edgeName} complete workshop label '{expected}'");
        }
        var minimum = MathF.Max(PlatformProfile.Current.RecommendedCloseButtonPx, Ui.Metric("atlas.touch", 44));
        foreach (var (name, key) in new[]
        {
            ("WorkshopChooseMod", "Create / select mod"),
            ("WorkshopMainMenu", "Back to the main menu"),
            ("WorkshopCloseButton", "×")
        })
        {
            var button = (Button)SafeControl(header, name);
            Check(button.Text == Loc.Get(key) && !button.ClipText, $"{_edgeName} {name} full caption '{key}'");
            Check(!button.Disabled && button.Size.X >= minimum && button.Size.Y >= minimum,
                $"{_edgeName} {name} has a complete touch target {button.Size}");
        }
    }

    private async Task TapReturnedBookmark(DealOrForceGame game)
    {
        var card = CheckReturnedWorkshop(game);
        await PressRosterTarget(card, _edgeName + " workshop 1619", true);
        var expected = Loc.Get("era.pilot.1619.name");
        CheckBookmarkTitle(card, expected);
        var preview = (Label)SafeControl(game, "ScenarioName");
        Check(card.ButtonPressed && preview.Text == expected,
            $"{_edgeName} the last stock bookmark selects and previews '{expected}'");
    }

    private async Task VerifyMechanicsCategories(DealOrForceGame game)
    {
        var tabs = game.FindChild("MechanicsTabs", true, false) as GridContainer;
        var body = game.FindChild("WorldMechanicsRows", true, false)?.GetParent()?.GetParent() as ScrollContainer;
        var available = tabs is not null && body is not null;
        Check(available, "mechanic categories and scrollable content exist");
        if (!available) return;
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        var buttons = tabs.GetChildren().OfType<Button>().ToArray();
        var bounds = ((Control)tabs.GetParent()).GetGlobalRect().Grow(1);
        Check(buttons.Length > 0 && buttons[0].Text == Loc.Get("Ready sets"),
            $"tab language matches {Loc.Language}");
        Check(buttons.Length >= 10, $"all {buttons.Length} stock categories exist");
        Check(buttons.All(b => bounds.Encloses(b.GetGlobalRect())),
            $"all {buttons.Length} stock categories visible together");
        Check(body.Size.Y >= (touch ? 290 : 220), $"mechanic list has {body.Size.Y:0} px available");
        foreach (var b in buttons)
        {
            b.EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(.12);
            CheckMechanicsTab(b, bounds, touch ? 48 : 32);
            Check(body.ScrollVertical == 0, $"{b.Name} opens at the top");
            if (b.Name == "MechanicsTab_armed_forces")
            {
                CheckMechanicsRows(body);
                await Capture("mechanics-categories");
            }
            body.ScrollVertical = 300;
        }
        buttons[0].EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.2);
    }

    private void CheckMechanicsTab(Button b, Rect2 bounds, int minimumHeight)
    {
        var available = b.Size - b.GetThemeStylebox("normal").GetMinimumSize();
        var text = b.GetThemeFont("font").GetMultilineStringSize(b.Text, HorizontalAlignment.Center,
            available.X, b.GetThemeFontSize("font_size"));
        Check(!b.ClipText && !string.IsNullOrWhiteSpace(b.Text) && b.Size.Y >= minimumHeight &&
            text.X <= available.X + 1 && text.Y <= available.Y + 1 && bounds.Encloses(b.GetGlobalRect()),
            $"{b.Text} fits when selected ({text} in {available})");
    }

    private void CheckMechanicsRows(ScrollContainer body)
    {
        var area = body.GetGlobalRect().Grow(1);
        var visible = body.FindChildren("Mechanic_*", "HBoxContainer", true, false).OfType<Control>()
            .Count(row => row.IsVisibleInTree() && area.Encloses(row.GetGlobalRect()));
        Check(visible >= 5, $"{visible} complete switches and explanations visible before scrolling");
    }
}
