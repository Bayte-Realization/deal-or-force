using DealOrForce.Simulation;
using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyFirstSteps(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("First steps needs an isolated profile.");
        var world = game.VerificationWorld;
        var lang = Loc.Language;
        var shell = SettingsCatalog.Chosen("ui_shell");
        var done = PlayerSettings.Text("first_steps_done", "");
        var storedProgress = PlayerSettings.Has("first_steps_done");
        var storedSteps = PlayerSettings.Has("show_first_steps");
        var steps = SettingsCatalog.Flag("show_first_steps");
        var touch = Platform.GodotPlatformBridge.EmulatedPhone;
        try
        {
            await ConfigureVerificationWindow();
            game.VerificationPause();
            game.VerificationOrderObserver(false);
            CloseTourScreens(game);
            world.AccessGate.EnterWrite();
            try
            {
                world.FinishStep();
                world.ConfigureSinglePlayer((world.NationByTag("POL") ?? world.Player).Id);
                world.IsPaused = true;
            }
            finally { world.AccessGate.ExitWrite(); }
            SettingsCatalog.Store("show_first_steps", true);
            foreach (var language in new[] { "russian", "english" })
            {
                Loc.Language = language;
                game.Call("RefreshLocalisedText");
                foreach (var layout in new[] { "new", "classic" })
                {
                    game.ApplySettingChoice("ui_shell", layout);
                    game.Call("Refresh");
                    await Wait(.4);
                    var label = $"{layout}-{language}-{GetTree().Root.Size.X}-" + (touch ? "phone" : "desktop");
                    await VerifyFirstStepsRoute(game, label, layout == "classic", touch);
                }
            }
        }
        finally
        {
            game.Call("CloseHandbook");
            PlayerSettings.FlushPendingWrites();
            if (storedProgress) PlayerSettings.Set("first_steps_done", done);
            else PlayerSettings.Clear("first_steps_done");
            if (storedSteps) SettingsCatalog.Store("show_first_steps", steps);
            else PlayerSettings.Clear("show_first_steps");
            SettingsCatalog.Store("ui_shell", shell);
            Loc.Language = lang;
        }
    }

    private async Task VerifyFirstStepsRoute(DealOrForceGame game, string label, bool classic, bool touch)
    {
        var world = game.VerificationWorld;
        var before = CampaignFingerprint.Of(world);
        T Find<T>(string name) where T : Control => game.FindChild(name, true, false) as T;
        async Task<bool> Press(string name)
        {
            var control = Find<Button>(name);
            Check(control?.IsVisibleInTree() == true && !control.Disabled, label + " available " + name);
            if (control is null || !control.IsVisibleInTree() || control.Disabled) return false;
            for (var parent = control.GetParent(); parent is not null; parent = parent.GetParent())
            {
                if (parent is not ScrollContainer scroll) continue;
                scroll.EnsureControlVisible(control);
                await Wait(.16);
                Check(scroll.GetGlobalRect().Grow(1f).Encloses(control.GetGlobalRect()), label + " reachable " + name);
            }
            if (!touch) return await ClickCampaignIdentity(control, name);
            Check(control.Size.Y * Ui.PixelScale(control) >= 39f, label + " tap target " + name);
            PressEventControl(game, control);
            await Wait(.35);
            return true;
        }

        Check(Find<Button>(classic ? "DatePlatePause" : "ShellDatePauseButton")?.IsVisibleInTree() == true &&
            Find<Button>(classic ? "DatePlateDeals" : touch ? "ShellBriefingMail" : "ShellDiplomaticInboxButton")?.IsVisibleInTree() == true,
            label + " clock and mail are at the documented entry points");
        if (classic)
        {
            foreach (var (id, key) in new[] { ("army", "army"), ("handbook", "help"), ("time", "clock") })
            {
                var step = Find<Button>("FirstStep_" + id);
                Check(step?.AccessibilityName == Loc.Get("handbook.step." + key) &&
                    (!touch || step.CustomMinimumSize.Y >= 44), label + " checklist " + id);
            }
        }
        if (Loc.Language == "russian") await Capture("first-map-" + label);
        if (!await Press(classic ? "OpenPauseMenu" : "ShellMenuButton")) return;
        await Wait(.3);
        if (Loc.Language == "russian") await Capture("first-menu-" + label);
        if (!await Press("PauseOpenHandbook")) return;
        await Wait(.3);
        if (!await Press("Handbook_first_steps")) return;
        await Wait(.25);
        var page = Find<VBoxContainer>("HandbookPage");
        var index = Find<VBoxContainer>("HandbookList");
        var scrollArea = Find<ScrollContainer>("HandbookPageScroll");
        CheckFits(Find<Control>("HandbookPanel"), label + " handbook");
        if (page is null || index is null || scrollArea is null) return;
        var title = Find<Label>("HandbookArticleTitle");
        var text = string.Join(" ", page.FindChildren("*", "Label", true, false).OfType<Label>().Select(l => l.Text));
        Check(title?.Text == Loc.Get("handbook.first_steps.title") && text.Contains(Loc.Get("dispatch.inbox.mail")) &&
            !text.Contains("2024") && !text.Contains("F1") && !text.Contains("Space") && !text.Contains("пробел"),
            label + " opening guidance matches the scenario and works without a keyboard");
        var rows = index.GetChildren().OfType<Button>().ToArray();
        Check(rows.Length == HandbookCatalog.Count && rows.All(b => !b.ClipText &&
            b.AutowrapMode == TextServer.AutowrapMode.WordSmart && (!touch || b.Size.Y >= 44)),
            label + " handbook index keeps all titles and touch targets");
        Check(scrollArea.Size.Y > 230 && scrollArea.GetGlobalRect().Grow(1).Encloses(title.GetGlobalRect()),
            label + " visible article heading and useful reading space");
        await Capture("first-guide-" + label);
        if (!await Press("HandbookRelated_time_and_saves")) return;
        var timing = string.Join(" ", page.FindChildren("*", "Label", true, false).OfType<Label>().Select(l => l.Text));
        Check(timing.Contains("1–8") && scrollArea.ScrollVertical == 0, label + " exact clock guide starts at the top");
        if (!await Press("CloseHandbook")) return;
        Check(!page.IsVisibleInTree() && world.IsPaused && CampaignFingerprint.Of(world) == before,
            label + " reading and closing neither unpause nor issue orders");
    }
}
