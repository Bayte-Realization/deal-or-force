// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyScenarioChooser(MainMenuScene menu, string[] args)
    {
        var tree = GetTree();
        if (Platform.PlatformProfile.Current?.IsTouchPrimary == true)
        {
            var backdrop = menu.FindChild("MenuGlobeView", true, false)?.GetParent() as MenuGlobe;
            Check(backdrop is not null, "mobile menu has a 3D backdrop");
            if (backdrop is not null) VerifyMenuGlobeCadence(backdrop);
        }
        foreach (var language in new[] { "english", "russian" })
        foreach (var size in new[] { new Vector2I(1920, 1080), new Vector2I(1280, 720) })
        {
            await VerifyBackdropResize(menu, size);
            tree.Root.Size = size;
            SettingsCatalog.Store("language", language);
            menu.Call("ApplyMenuSetting", "language");
            await Wait(.25);
            foreach (var way in new[] { "NewCampaign", "ScenariosEditor" })
                await InspectScenarioMenu(menu, way, $"{language}-{size.X}-{way}", args.Contains("--verify-plates"));
        }
        var testStudio = args.Contains("--scenario-open-studio");
        bool verifyCourt = args.Contains("--verify-court");
        var bookmark = verifyCourt ? "1619" : "1986";
        if (testStudio || verifyCourt || args.Contains("--scenario-open-picker"))
            await VerifyDirectEntry(menu, args, bookmark, testStudio, verifyCourt);
    }

    private async Task VerifyBackdropResize(MainMenuScene menu, Vector2I size)
    {
        var tree = GetTree();
        if (DealOrForceGame.IsMobilePlatform &&
            menu.FindChild("MenuGlobeView", true, false) is SubViewport view &&
            view.GetParent() is MenuGlobe globe)
        {
            globe._Notification((int)NotificationApplicationPaused);
            tree.Root.Size = size;
            await Wait(.15);
            Check(view.Size == new Vector2I(2, 2) && view.RenderTargetUpdateMode == SubViewport.UpdateMode.Disabled,
                "menu globe stays suspended through resize " + size.X);
            var before = globe.RequestedFrames;
            for (var i = 0; i < 8; ++i)
            {
                globe._Notification((int)NotificationApplicationResumed);
                globe._Notification((int)NotificationApplicationPaused);
            }
            Check(view.Size == new Vector2I(2, 2) && globe.RequestedFrames == before,
                "repeated pause and resume stays compact until a frame can draw " + size.X);
            globe._Notification((int)NotificationApplicationResumed);
            for (var i = 0; i < 30 && globe.RequestedFrames == before; ++i) await Wait(.05);
            var pixels = tree.Root.Size;
            var cap = Platform.PlatformProfile.Current?.GraphicsQualityTier == Platform.PlatformGraphicsTier.MobileLow
                ? 1280 : Platform.PlatformProfile.Current?.ShouldUseCompactTextureBudget == true ? 1536 : 2048;
            var ratio = Math.Min(1f, (float)cap / Math.Max(1, Math.Max(pixels.X, pixels.Y)));
            var expected = new Vector2I((int)MathF.Round(pixels.X * ratio), (int)MathF.Round(pixels.Y * ratio));
            Check(view.Size == expected && globe.RequestedFrames > before &&
                  view.RenderTargetUpdateMode != SubViewport.UpdateMode.Always,
                "menu globe resumes paced drawing after resize " + size.X);
            globe._Notification((int)NotificationApplicationFocusOut);
            Check(view.Size == expected && view.RenderTargetUpdateMode == SubViewport.UpdateMode.Disabled,
                "temporary dialog keeps the existing menu buffer " + size.X);
            globe._Notification((int)NotificationApplicationFocusIn);
        }
    }

    private async Task InspectScenarioMenu(MainMenuScene menu, string way, string tag, bool plates)
    {
        var tree = GetTree();
        ((Button)menu.FindChild(way, true, false)).EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.25);
        var chooser = menu.FindChild("ScenarioChooser", true, false) as Control;
        Check(tree.CurrentScene == menu && MainMenuScene.Wanted == MenuIntent.None &&
            chooser is { Visible: true } && menu.FindChildren("ScenarioChooser", "", true, false).Count == 1,
            "one scenario library without a campaign " + tag);
        var choices = chooser.FindChild("ScenarioList", true, false).FindChildren("*", "Button", true, false)
            .OfType<Button>().Where(b => b.HasMeta("scenario_id")).ToArray();
        var listed = menu.VerificationScenarioIds();
        Check(listed.Contains("1986") && listed.Contains("2024") &&
            choices.Select(b => b.GetMeta("scenario_id").AsString()).OrderBy(x => x, StringComparer.Ordinal)
                .SequenceEqual(listed), "all listed scenarios and no unlisted ones " + tag);
        var id = way == "NewCampaign" ? "2024" : "1986";
        choices.First(b => b.GetMeta("scenario_id").AsString() == id).EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.18);
        var title = chooser.FindChild("ScenarioName", true, false) as Label;
        Check(title is { Size.Y: >= 20 } && title.Text.Contains(id) &&
            choices.All(b => b.FindChild("ScenarioCardTitle", true, false) is Label { Size.Y: >= 18 }) &&
            (chooser.FindChild("WorkshopActions", true, false)?.GetChildCount() ?? 0) == 9,
            "preview and workshop tools on the same screen " + tag);
        foreach (var name in new[] { "ScenarioMenuPlate", "StartSelectedScenario", "WorkshopActions", "ScenarioBack" })
            CheckFits(chooser.FindChild(name, true, false) as Control, tag + " " + name);
        await Capture("scenario-menu-" + tag);
        if (way == "ScenariosEditor" && plates)
        {
            foreach (var year in new[] { "2024", "1986", "1854", "1619" })
            {
                var card = choices.Single(b => b.GetMeta("scenario_id").AsString() == year);
                card.EmitSignal(BaseButton.SignalName.Pressed);
                await Wait(.28);
                var mini = (TextureRect)card.FindChild("ScenarioMiniature", true, false);
                var plate = (TextureRect)chooser.FindChild("ScenarioPlate", true, false);
                Check(mini.Texture?.GetWidth() == 700 && plate.Texture?.GetWidth() == 1550 &&
                    title.Text.Contains(year) && tree.CurrentScene == menu && MainMenuScene.Wanted == MenuIntent.None,
                    "local preview and thumbnail, no campaign " + year + " " + tag);
                if (year == "1619" || year == "1854") await Capture("plate-" + year + "-" + tag);
            }
        }
        ((Button)chooser.FindChild("ScenarioBack", true, false)).EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.15);
        Check(menu.FindChild("ScenarioChooser", true, false) is null && tree.CurrentScene == menu,
            "back stays in the front menu " + tag);
    }

    private async Task VerifyDirectEntry(MainMenuScene menu, string[] args, string bookmark, bool testStudio, bool verifyCourt)
    {
        var tree = GetTree();
        ((Button)menu.FindChild("ScenariosEditor", true, false)).EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.5);
        var scenarioCards = menu.FindChild("ScenarioList", true, false).FindChildren("*", "Button", true, false);
        scenarioCards.OfType<Button>().First(b => b.HasMeta("scenario_id") &&
            b.GetMeta("scenario_id").AsString() == bookmark).EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.15);
        var targetName = testStudio ? "OpenModContentStudio" : "StartSelectedScenario";
        ((Button)menu.FindChild(targetName, true, false)).EmitSignal(BaseButton.SignalName.Pressed);
        var expected = testStudio ? "ModStudioToolStrip" : "PickerBeginButton";
        var stop = Time.GetTicksMsec() + 420_000;
        Control target = null;
        while (Time.GetTicksMsec() < stop)
        {
            await Wait(.25);
            target = tree.CurrentScene?.FindChild(expected, true, false) as Control;
            if (target?.IsVisibleInTree() == true) break;
        }
        Check(target?.IsVisibleInTree() == true && (testStudio
            ? tree.CurrentScene == menu && menu.FindChild("FrontWorkshop", true, false) is DealOrForceGame { VerificationWorld: null }
            : tree.CurrentScene is DealOrForceGame loadedGame && loadedGame.VerificationWorld.ScenarioId == bookmark) &&
            tree.CurrentScene.FindChild("WorkshopMainMenu", true, false) is null,
            bookmark + " opens the requested destination directly: " + expected);
        await Wait(.4);
        await Capture("scenario-direct-" + expected);
        if (verifyCourt && tree.CurrentScene is DealOrForceGame historical)
            await VerifyCourtRoute(historical, (Button)target, args);
    }

    private async Task VerifyCourtRoute(DealOrForceGame historical, Button target, string[] args)
    {
        if (args.Contains("--verify-levy-harvest"))
        {
            await VerifyLevyHarvest(historical, target);
            return;
        }
        var world = historical.VerificationWorld;
        var rus = world.NationByTag("RUS");
        var verifyBanners = args.Contains("--verify-court-banners");
        if (verifyBanners) await VerifyCourtBannerPicker(historical);
        else historical.VerificationPickerSelect(rus);
        await Wait(.75);
        Check(FlagCatalog.Resolve(world, rus) == "flag_rus_court_1619" &&
              DealOrForceGame.FlagTextureFor("RUS") is { } banner && banner.GetWidth() == 624 && banner.GetHeight() == 480,
              "Russian court banner resolved in picker");
        await Capture("court-picker");
        target.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(1.5);
        if (verifyBanners) await VerifyCourtBannerCampaign(historical);
        if (args.Contains("--verify-frontier")) await VerifyFrontier(historical);
        historical.OpenPoliticalCareers();
        await Wait(.8);
        Check(historical.FindChild("EstateSupport", true, false) is Control { } panel && panel.IsVisibleInTree(),
            "1619 court is visible from state affairs");
        await Capture("court-support");
        if (args.Contains("--verify-estate-budget"))
            await VerifyCourtBudget(historical);
        if (args.Contains("--verify-court-continuity")) await VerifyCrownContinuity(historical);
    }

    private async Task VerifyCourtBudget(DealOrForceGame historical)
    {
        var tree = GetTree();
        var world = historical.VerificationWorld;
        var budget = historical.FindChild("CourtBudget", true, false) as Button;
        Check(budget?.IsVisibleInTree() == true, "budget accessible from court");
        budget?.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.8);
        var strip = tree.Root.FindChild("BudgetEstates", true, false) as HBoxContainer;
        var tax = tree.Root.FindChild("ShellEconomyBudgetRate_income_tax", true, false) as HSlider;
        Check(strip?.IsVisibleInTree() == true && tax?.IsVisibleInTree() == true &&
            tax.Editable && strip.GetChildCount() == 5, "estate preview and tax slider visible");
        if (strip is not null && tax is not null)
        {
            await Capture("court-budget");
            var originalTax = world.Player.TaxRate;
            var before = strip.GetChild<Label>(3).Text;
            var initialRate = tax.Value;
            tax.EmitSignal(Slider.SignalName.DragStarted);
            tax.Value = .32;
            await Wait(.25);
            Check(world.Player.TaxRate == originalTax && strip.GetChild<Label>(3).Text != before,
                "draft tax moves consent without applying a policy");
            await Capture("court-budget-preview");
            tax.Value = initialRate;
            tax.EmitSignal(Slider.SignalName.DragEnded, false);
            await Wait(.25);
            Check(world.Player.TaxRate == originalTax && strip.GetChild<Label>(3).Text == before,
                "returning the slider restores the original verdict");
            var tab = tree.Root.FindChild("ShellMonetaryPolicyTab", true, false) as Button;
            Check(tab?.IsVisibleInTree() == true, "mint tab visible in budget");
            tab?.EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(.85);
            var section = historical.FindChild("MonetaryPolicySection", true, false) as Control;
            var panelRect = ((Control)historical.FindChild("StateAffairsPanel", true, false)).GetGlobalRect();
            Check(section?.IsVisibleInTree() == true && panelRect.HasPoint(section.GetGlobalRect().GetCenter())
                && section.GetGlobalRect().Position.Y < panelRect.Position.Y + panelRect.Size.Y * .3f,
                "mint tab scrolls directly to monetary policy");
            await Capture("court-mint");
            var back = historical.FindChild("MonetaryPolicyBudget", true, false) as Button;
            back?.EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(.45);
            Check(tax.IsVisibleInTree() && world.Player.TaxRate == originalTax, "mint returns to the same budget");
        }
    }
}
