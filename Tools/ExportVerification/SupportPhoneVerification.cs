using DealOrForce.Simulation;
using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-phone-support-only. Use an existing major power and real, unaltered
    // formations. Exercise selection and cancellation without issuing military orders.
    private async Task VerifyPhoneSupport(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments || !Platform.GodotPlatformBridge.EmulatedPhone)
            throw new InvalidOperationException("The long-range forces probe needs an isolated, rendered phone profile.");
        await ConfigureVerificationWindow();
        game.VerificationPause();
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        var world = game.VerificationWorld;
        var language = Loc.Language;
        var shell = SettingsCatalog.Chosen("ui_shell");
        var units = world.SupportFormations.Where(f => SupportCore.Enabled(world, f.TypeId) && f.BaseProvinceId > 0)
            .GroupBy(f => f.NationId).Where(g => g.Any(game.VerificationSupportStriker))
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key).FirstOrDefault();
        Check(units is not null && units.Count() >= 6, "a real roster includes several formations and a strike unit");
        if (units is null) return;
        var strike = units.First(game.VerificationSupportStriker);
        world.AccessGate.EnterWrite();
        try
        {
            world.FinishStep();
            world.ConfigureSinglePlayer(units.Key);
            world.IsPaused = true;
        }
        finally { world.AccessGate.ExitWrite(); }
        var previous = world.Commands.SubmitInterceptor;
        int commands = 0;
        world.Commands.SubmitInterceptor = command => { commands++; return true; };
        try
        {
            foreach (var layout in new[] { "new", "classic" })
            {
                game.ApplySettingChoice("ui_shell", layout);
                await Wait(.35);
                foreach (var locale in new[] { "russian", "english" })
                {
                    Loc.Language = locale;
                    game.Call("RefreshLocalisedText");
                    var centre = world.ProvinceMap.CenterOf(strike.BaseProvinceId);
                    game.VerificationContinuityView(layout == "classic", centre.Latitude, centre.Longitude, 5.35f);
                    await Wait(.35);
                    await InspectPhoneSupport(game, strike, layout, locale);
                    game.VerificationCloseSupport();
                    await Wait(.18);
                }
            }
            Check(commands == 0, "selection, reach, backing out and closing the panel send no commands");
        }
        finally
        {
            world.Commands.SubmitInterceptor = previous;
            SettingsCatalog.Store("ui_shell", shell);
            Loc.Language = language;
        }
    }

    private async Task InspectPhoneSupport(DealOrForceGame game, SupportFormation strike, string layout, string language)
    {
        var world = game.VerificationWorld;
        var stamp = CampaignFingerprint.Of(world);
        string slug = layout + "-" + language + "-" + GetTree().Root.Size.X;
        var view = game.GetViewport();
        T Find<T>(string name) where T : Control => game.FindChild(name, true, false) as T;
        async Task Tap(Button button, string purpose)
        {
            await PressRosterTarget(button, slug + " " + purpose, true);
            await Wait(.1);
        }
        async Task Escape()
        {
            view.PushInput(new InputEventKey { Keycode = Key.Escape, PhysicalKeycode = Key.Escape, Pressed = true }, true);
            view.PushInput(new InputEventKey { Keycode = Key.Escape, PhysicalKeycode = Key.Escape, Pressed = false }, true);
            await Wait(.22);
        }
        game.Call("OpenScreen", "Support");
        await Wait(.55);
        var panel = Find<Control>("SupportForcesPanel");
        var scroll = game.VerificationSupportRows;
        var date = Find<Control>(layout == "new" ? "ShellDatePlate" : "DatePlate");
        var mail = Find<Control>(layout == "new" ? "ShellBriefingMail" : "DatePlateDeals");
        Check(panel?.IsVisibleInTree() == true && scroll?.IsVisibleInTree() == true && game.VerificationSupportMap,
            slug + " roster and map command mode open together");
        if (panel is null || scroll is null) return;
        Button[] Rows() => scroll.FindChildren("SupportRow_*", "Button", true, false).OfType<Button>()
            .Where(b => b.IsVisibleInTree() && scroll.GetGlobalRect().Grow(1f).Encloses(b.GetGlobalRect()) &&
                view.GetVisibleRect().Grow(1).Encloses(b.GetGlobalRect())).OrderBy(b => b.GlobalPosition.Y).ToArray();
        void Measure(string stage)
        {
            var rows = Rows();
            GD.Print($"SUPPORT_PHONE {slug} {stage} country={world.Player.Tag} panel={panel.GetGlobalRect()} scale={panel.Scale} viewport={scroll.GetGlobalRect()} rows={rows.Length} selected={game.VerificationSupportSelection().Selected}");
            Check(view.GetVisibleRect().Grow(1).Encloses(panel.GetGlobalRect()) &&
                date?.IsVisibleInTree() == true && mail?.IsVisibleInTree() == true &&
                !panel.GetGlobalRect().Intersects(date.GetGlobalRect()) && !panel.GetGlobalRect().Intersects(mail.GetGlobalRect()),
                slug + " " + stage + " panel fits beside clock and mail");
        }
        var clear = game.VerificationSupportButton("clear");
        var close = game.VerificationSupportButton("close");
        var raise = game.VerificationSupportButton("raise");
        var coverage = game.VerificationSupportButton("coverage");
        var pick = game.VerificationSupportButton("target");
        var row = Find<Button>("SupportRow_" + strike.Id);
        Check(clear is not null && close is not null && raise is not null && coverage is not null && pick is not null && row is not null,
            slug + " reach, close, target, clear and raise controls exist");
        if (clear is null || close is null || raise is null || coverage is null || pick is null || row is null) return;
        if (game.VerificationSupportRaising) await Tap(raise, "collapse training on entry");
        scroll.ScrollVertical = 0;
        await Wait(.18);
        Measure("list");
        var visible = Rows();
        Check(visible.Length >= 5 && visible.All(b => b.GetGlobalRect().Size.Y >= 42),
            $"{slug} has five complete tappable formation rows, actual={visible.Length}");
        await Capture("forces-list-" + slug);
        await Tap(row, "select a strike unit");
        Measure("selected");
        Check(game.VerificationSupportSelection() is (true, 1, true, true),
            slug + " selecting an existing strike unit draws its range");
        await Capture("forces-selected-" + slug);
        await Tap(pick, "pick a strike region");
        Check(game.VerificationSupportArmed, slug + " strike selection arms the map");
        await Escape();
        Check(!game.VerificationSupportArmed && game.VerificationSupportSelection() is (true, 1, true, true),
            slug + " Escape cancels targeting and retains the selected unit and its range");
        await Tap(clear, "clear selection");
        Check(game.VerificationSupportSelection() is (true, 0, false, false) && !game.VerificationSupportArmed,
            slug + " clear removes both range visibility and geometry");
        await Wait(.35);
        Check(game.VerificationSupportSelection() is (true, 0, false, false),
            slug + " no stale radius after a roster refresh");
        await Tap(coverage, "preview coverage");
        Check(game.VerificationSupportSelection() is (true, 0, true, true), slug + " coverage is explicit and independent");
        await Tap(coverage, "turn off coverage");
        Check(game.VerificationSupportSelection() is (true, 0, false, false), slug + " coverage can be removed with one tap");
        await Tap(raise, "open recruitment");
        Measure("recruitment");
        Check(game.VerificationSupportRaising, slug + " recruitment is reachable");
        await Capture("forces-recruitment-" + slug);
        await Tap(raise, "back to formations");
        Check(!game.VerificationSupportRaising && scroll.IsVisibleInTree(), slug + " roster restored in one tap");
        await Tap(row, "select before exit");
        await Tap(pick, "arm before exit");
        Check(game.VerificationSupportArmed, slug + " a second target selection is armed");
        await Tap(close, "leave with target armed");
        Check(game.VerificationSupportSelection() is (false, 0, false, false) && !game.VerificationSupportArmed &&
            !game.VerificationSupportMap, slug + " close clears selection, geometry, target and map commands together");
        Check(world.IsPaused && stamp == CampaignFingerprint.Of(world), slug + " the paused campaign is unchanged");
        await Capture("forces-closed-" + slug);
    }
}

public partial class DealOrForceGame
{
    internal bool VerificationSupportStriker(SupportFormation formation) => CanStrike(formation);
    internal ScrollContainer VerificationSupportRows => _supportScroll;
    internal bool VerificationSupportArmed => _supportTargetArmed || _globe.SupportRebaseArmed;
    internal bool VerificationSupportMap => _globe.SupportCommandMode || _globe.SupportOverlay;
    internal bool VerificationSupportRaising => _supportRaiseOpen && _supportRaiseScroll.IsVisibleInTree();
    internal Button VerificationSupportButton(string name) => name switch
    {
        "clear" => _supportSelectionBar.FindChildren("*", "Button", true, false).OfType<Button>().FirstOrDefault(b => b.Text == Tr("CLEAR")),
        "close" => _supportLayer.FindChildren("*", "Button", true, false).OfType<Button>().FirstOrDefault(b => b.Text == "×"),
        "raise" => _supportRaiseToggle,
        "coverage" => _supportCoverage,
        "target" => _supportTargetPick,
        _ => null
    };
}
