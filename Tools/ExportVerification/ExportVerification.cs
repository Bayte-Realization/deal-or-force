using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Opt-in verification of the shipped executable, not an editor-only script.
/// Official release templates disable external script/scene overrides. Keep the
/// probe built in so CI can test the actual pack, assembly and loose data together.
/// Normal launches do nothing. A development-only late-save probe accepts only an
/// explicit temporary copy and redirects all saves away from the player's archive.
/// </summary>
public partial class ExportVerification : Node
{
    private int _failures;
    private string _captureDirectory = "";

    public static void AttachIfRequested(MainMenuScene menu)
    {
        var args = OS.GetCmdlineUserArgs();
        if (!args.Contains("--verify-build")) return;
        var tree = menu.GetTree();
        if (tree.Root.GetNodeOrNull("ExportVerification") is not null) return;
        var captureAt = Array.IndexOf(args, "--verify-build-output");
        var probe = new ExportVerification { Name = "ExportVerification", ProcessMode = ProcessModeEnum.Always };
        if (captureAt >= 0 && captureAt + 1 < args.Length)
            probe._captureDirectory = args[captureAt + 1];
        tree.Root.CallDeferred(Node.MethodName.AddChild, probe);
    }

    private async Task VerifyPresentationFontRefresh()
    {
        using var custom = new FontVariation { BaseFont = PresentationFonts.For("ui.default") };
        using var theme = new Theme { DefaultFont = custom, DefaultFontSize = 23 };
        theme.SetConstant("probe", "Panel", 34);
        theme.SetFont("font", "Button", custom);
        var panel = new Control { Visible = false, Theme = theme };
        var button = new Button();
        var label = new Label();
        label.AddThemeFontOverride("font", custom);
        panel.AddChild(button);
        panel.AddChild(label);
        AddChild(panel);
        try
        {
            int changes = 0;
            theme.Changed += () => changes++;
            var revision = PresentationFonts.ApplyTheme(panel);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(changes == 1 && revision == PresentationFonts.Revision &&
                panel.Theme == theme && theme.DefaultFont == PresentationFonts.For("ui.default") &&
                button.GetThemeFont("font") == PresentationFonts.For("ui.buttons") &&
                theme.GetFont("bold_font", "RichTextLabel") == PresentationFonts.For("shell.serif_bold") &&
                label.GetThemeFont("font") == custom && theme.DefaultFontSize == 23 &&
                theme.GetConstant("probe", "Panel") == 34,
                $"font refresh preserves the theme and local overrides with one change (observed {changes})");
        }
        finally { panel.Free(); }
    }

    // Exercise the real viewport scheduling at a deterministic cadence, independently of
    // the machine running the export check. These are redraw requests, not GPU timings.
    private void VerifyMenuGlobeCadence(MenuGlobe globe)
    {
        var frozen = MenuGlobe.Frozen;
        using var press = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true };
        try
        {
            MenuGlobe.Frozen = false;
            for (var i = 0; i < 180; i++) globe._Process(1d / 60);
            var baseline = globe.RequestedFrames;
            for (var i = 0; i < 120; i++) globe._Process(1d / 60);
            var idle = globe.RequestedFrames - baseline;
            Check(idle is >= 39 and <= 41, "mobile globe requests 20 redraws/s at idle");
            globe._GuiInput(press);
            baseline = globe.RequestedFrames;
            for (var i = 0; i < 120; i++) globe._Process(1d / 60);
            var active = globe.RequestedFrames - baseline;
            Check(active == 120, "dragging the menu globe requests every display frame");
            GD.Print($"MENU_GLOBE samples=120 idle={idle} dragging={active}");
        }
        finally
        {
            press.Pressed = false;
            globe._GuiInput(press);
            MenuGlobe.Frozen = frozen;
        }
    }

    public override async void _Ready()
    {
        try
        {
            // Bypass release checks and the tour so the first campaign tick has not been exercised.
            var firstPlayArgs = OS.GetCmdlineUserArgs();
            if (firstPlayArgs.Contains("--verify-session-soak"))
            {
                await VerifySessionSoak(firstPlayArgs);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (firstPlayArgs.Contains("--verify-first-play"))
            {
                await VerifyFirstPlay(firstPlayArgs);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            AudioServer.SetBusMute(0, true);
            var pureRule = Rules.AssaultRules.Assess(true, true, true, true, false, 0, 0, 1, 1, .16f, .20f);
            Check(pureRule.Ready && typeof(Rules.AssaultRules).Assembly.GetName().Name == "DealOrForce.Rules",
                "production F# rules load and execute inside Godot");
            var tree = GetTree();
            Check(ProjectSettings.GetSetting("application/config/version").AsString() == GameBuildInfo.Version &&
                SaveSystem.GameVersion == GameBuildInfo.Version,
                "project, menu and new-save release versions agree: " + GameBuildInfo.Version);
            // Compared as versions, not as text: an assembly always carries four numbers, so the
            // release 0.6.6 is 0.6.6.0 inside a DLL, and the text comparison that held for
            // 0.6.3.1 failed the first three-part release for no fault of the build.
            static bool Carries(System.Reflection.Assembly assembly, string release) =>
                assembly.GetName().Version is { } built && System.Version.TryParse(release, out var wanted) &&
                built.Major == wanted.Major && built.Minor == wanted.Minor &&
                Math.Max(0, built.Build) == Math.Max(0, wanted.Build) &&
                Math.Max(0, built.Revision) == Math.Max(0, wanted.Revision);
            Check(Carries(typeof(GameBuildInfo).Assembly, GameBuildInfo.Version) &&
                Carries(typeof(Rules.AssaultRules).Assembly, GameBuildInfo.Version),
                "game and production rules assembly versions agree");
            await Wait(DisplayServer.GetName() == "headless" ? .25 : 6);
            var args = OS.GetCmdlineUserArgs();
            var languageAt = Array.IndexOf(args, "--verify-language");
            if (languageAt >= 0 && languageAt + 1 < args.Length)
                Loc.Language = args[languageAt + 1];
            Check(tree.CurrentScene is MainMenuScene && tree.CurrentScene.FindChildren("*", "Button", true, false).Count > 3,
                "managed main menu and its controls load");
            await VerifyPresentationFontRefresh();
            VerifyReleaseDoctrineContent();
            // The F# pure-rule library is an optional dependency, and the hook that reaches it
            // is deliberately forgiving: on its first exception it answers with the managed
            // implementation from then on and writes one line to the log, so a pack that cannot
            // load the assembly still plays perfectly - on different code than the one that was
            // verified. The editor and the test stand prove the fallback does not happen there
            // (AssaultRulesBackendTests checks the installed hook); nothing proved it about the
            // shipped pack, which is exactly where FSharp.Core is the kind of dependency that
            // goes missing. Checked here, before the campaign, because loadability is a property
            // of the pack and not of a world. The call is what makes the check mean anything:
            // UsingFSharp reads true before the first call ever happens.
            AssaultRulesHook.TryAssess(true, true, true, false, false, 0, 0, 1f, 1f, 0.5f, 0.2f, out _);
            Check(AssaultRulesHook.UsingFSharp, "assault readiness resolves through the shipped F# rules library");
            // Source-only UI probes may explicitly permit locally installed tooling.
            // Shipped-executable verification never supplies this flag.
            var developmentProbe = OS.GetCmdlineUserArgs().Contains("--verify-development");
            foreach (var property in ProjectSettings.Singleton.GetPropertyList())
            {
                var key = property["name"].AsString();
                if (!developmentProbe && key.StartsWith("autoload/", StringComparison.Ordinal))
                    Check(!ProjectSettings.GetSetting(key).AsString().TrimStart('*').StartsWith("res://addons/", StringComparison.Ordinal),
                        "export autoload is not editor tooling: " + key);
            }
            if (developmentProbe && args.Contains("--verify-application-exit-only"))
            {
                await VerifyApplicationExit((MainMenuScene)tree.CurrentScene, args);
                return;
            }
            if (args.Contains("--verify-mobile-overlap"))
            {
                var ready = HasIsolatedDocuments && DisplayServer.GetName() != "headless" && Platform.GodotPlatformBridge.EmulatedPhone;
                Check(ready, "Mobile overlap requires DOF_VERIFICATION_DOCUMENTS, DOF_EMULATE_PHONE and a rendered window");
                if (ready) await VerifyMobileOverlap((MainMenuScene)tree.CurrentScene);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (args.Contains("--verify-placement-marks"))
            {
                var ready = HasIsolatedDocuments && DisplayServer.GetName() != "headless" &&
                    !string.IsNullOrWhiteSpace(_captureDirectory);
                Check(ready, "Placement marks require isolated documents, a rendered window and --verify-build-output");
                if (ready) await VerifyPlacementMarks((MainMenuScene)tree.CurrentScene);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (args.Contains("--verify-portugal-play"))
            {
                var ready = HasIsolatedDocuments && DisplayServer.GetName() != "headless" &&
                    !string.IsNullOrWhiteSpace(_captureDirectory);
                Check(ready, "Portugal play requires isolated documents, a rendered window and --verify-build-output");
                if (ready) await VerifyPortugalPlay((MainMenuScene)tree.CurrentScene);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (args.Contains("--verify-historical-flags"))
            {
                var at = Array.IndexOf(args, "--verify-historical-flags");
                var period = at + 1 < args.Length ? args[at + 1] : "";
                var ready = period is "1619" or "1854" && HasIsolatedDocuments &&
                    DisplayServer.GetName() != "headless" && !string.IsNullOrWhiteSpace(_captureDirectory);
                Check(ready, "historical flags need 1619 or 1854, isolated documents, a rendered window and --verify-build-output");
                if (ready) await VerifyHistoricalFlagPicker((MainMenuScene)tree.CurrentScene, period);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (args.Contains("--verify-kbt-orders"))
            {
                var ready = HasIsolatedDocuments && DisplayServer.GetName() != "headless";
                Check(ready, "KBT orders require isolated DOF_VERIFICATION_DOCUMENTS and a rendered window");
                if (ready) await VerifyKbtOrders((MainMenuScene)tree.CurrentScene);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (args.Contains("--verify-unclaimed"))
            {
                Check(HasIsolatedDocuments, "unclaimed verification uses DOF_VERIFICATION_DOCUMENTS");
                if (HasIsolatedDocuments) await VerifyUnclaimedLand((MainMenuScene)tree.CurrentScene);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (args.Contains("--verify-country-outline-only") && HasIsolatedDocuments)
            {
                await VerifyCountryOutline((MainMenuScene)tree.CurrentScene);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (developmentProbe && args.Contains("--verify-river-surface-only"))
            {
                if (!HasIsolatedDocuments) throw new InvalidOperationException("River surface checks require isolated settings.");
                VerifyRiverSurface();
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (developmentProbe && args.Contains("--verify-province-index-only"))
            {
                if (!HasIsolatedDocuments) throw new InvalidOperationException("Map index checks require isolated settings.");
                VerifyProvinceIndex();
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (args.Contains("--verify-mod-studio-touch-only"))
            {
                if (!HasIsolatedDocuments) throw new InvalidOperationException("Workshop checks require an isolated documents profile.");
                await VerifyModStudioTouch((MainMenuScene)tree.CurrentScene);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (args.Contains("--verify-one-reform-only"))
            {
                if (!HasIsolatedDocuments) throw new InvalidOperationException("Reform editing requires an isolated documents profile.");
                await VerifyOneReform((MainMenuScene)tree.CurrentScene);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (args.Contains("--verify-scenario-borders-only"))
            {
                if (!HasIsolatedDocuments) throw new InvalidOperationException("Scenario border editing requires an isolated documents profile.");
                await VerifyScenarioBorders((MainMenuScene)tree.CurrentScene);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (args.Contains("--verify-mechanics-return-only"))
            {
                if (!HasIsolatedDocuments) throw new InvalidOperationException("Mechanics navigation test requires an isolated documents profile.");
                await VerifyMechanicsReturn((MainMenuScene)tree.CurrentScene);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (args.Contains("--verify-campaign-archive-only"))
            {
                if (!HasIsolatedDocuments) throw new InvalidOperationException("The archive check requires an isolated documents profile.");
                await VerifyArchive((MainMenuScene)tree.CurrentScene);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (args.Contains("--verify-restore-path-only"))
            {
                if (!HasIsolatedDocuments) throw new InvalidOperationException("Restore path verification requires an isolated documents profile.");
                await VerifyRestorePath((MainMenuScene)tree.CurrentScene);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (args.Contains("--verify-campaign-buttons-only"))
            {
                if (!HasIsolatedDocuments) throw new InvalidOperationException("Campaign button verification requires an isolated documents profile.");
                await VerifyCampaignButtons((MainMenuScene)tree.CurrentScene);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (args.Contains("--verify-scenario-workshop-only"))
            {
                if (!HasIsolatedDocuments) throw new InvalidOperationException("Scenario workshop requires an isolated documents profile.");
                await VerifyScenarioWorkshop((MainMenuScene)tree.CurrentScene);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (args.Contains("--verify-scenario-source-only"))
            {
                if (!HasIsolatedDocuments) throw new InvalidOperationException("Scenario editor checks require an isolated documents profile.");
                await VerifyScenarioSourceEditor((MainMenuScene)tree.CurrentScene);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (args.Contains("--verify-mod-history-only") && HasIsolatedDocuments)
            {
                await VerifyScenarioHistoryEditor((MainMenuScene)tree.CurrentScene);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (args.Contains("--verify-editor-entry-only") && HasIsolatedDocuments)
            {
                await VerifyMenuMapEntry((MainMenuScene)tree.CurrentScene);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (args.Contains("--verify-scenario-menu-only") && HasIsolatedDocuments)
            {
                var menu = (MainMenuScene)tree.CurrentScene;
                if (Platform.PlatformProfile.Current?.IsTouchPrimary == true)
                {
                    var backdrop = menu.FindChild("MenuGlobeView", true, false)?.GetParent() as MenuGlobe;
                    Check(backdrop is not null, "mobile menu has a 3D backdrop");
                    if (backdrop is not null) VerifyMenuGlobeCadence(backdrop);
                }
                foreach (var language in new[] { "english", "russian" })
                foreach (var size in new[] { new Vector2I(1920, 1080), new Vector2I(1280, 720) })
                {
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
                    tree.Root.Size = size;
                    SettingsCatalog.Store("language", language);
                    menu.Call("ApplyMenuSetting", "language");
                    await Wait(.25);
                    foreach (var way in new[] { "NewCampaign", "ScenariosEditor" })
                    {
                        var tag = $"{language}-{size.X}-{way}";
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
                        if (way == "ScenariosEditor" && args.Contains("--verify-plates"))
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
                }
                var testStudio = args.Contains("--scenario-open-studio");
                bool verifyCourt = args.Contains("--verify-court");
                var bookmark = verifyCourt ? "1619" : "1986";
                if (testStudio || verifyCourt || args.Contains("--scenario-open-picker"))
                {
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
                    {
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
                        ((Button)target).EmitSignal(BaseButton.SignalName.Pressed);
                        await Wait(1.5);
                        if (verifyBanners) await VerifyCourtBannerCampaign(historical);
                        if (args.Contains("--verify-frontier")) await VerifyFrontier(historical);
                        historical.OpenPoliticalCareers();
                        await Wait(.8);
                        Check(historical.FindChild("EstateSupport", true, false) is Control { } panel && panel.IsVisibleInTree(),
                            "1619 court is visible from state affairs");
                        await Capture("court-support");
                        if (args.Contains("--verify-estate-budget"))
                        {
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
                }
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (args.Contains("--verify-release-only"))
            {
                await VerifyReleaseMenu((MainMenuScene)tree.CurrentScene, developmentProbe);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (developmentProbe && args.Contains("--verify-branding-only"))
            {
                await VerifyBranding((MainMenuScene)tree.CurrentScene);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            // The tour photographs the menu too: its language (DOF_TOUR_LANGUAGE) goes on first, so no picture is in the wrong one.
            if ((args.Contains("--verify-tour-only") || args.Contains("--verify-settings-gestures-only") ||
                 args.Contains("--verify-menu-music-only")) && HasIsolatedDocuments &&
                System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") is { Length: > 0 } tourLanguage)
            {
                SettingsCatalog.Store("language", tourLanguage);
                tree.CurrentScene.Call("ApplyMenuSetting", "language");
                await Wait(.3);
            }
            await Capture("menu");
            if (args.Contains("--verify-menu-music-only"))
            {
                Check(HasIsolatedDocuments && DisplayServer.GetName() != "headless", "Menu player needs an isolated rendered menu");
                if (_failures == 0) await VerifyMenuMusic((MainMenuScene)tree.CurrentScene);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (args.Contains("--verify-settings-gestures-only"))
            {
                Check(HasIsolatedDocuments && DisplayServer.GetName() != "headless", "Settings gestures require an isolated rendered menu");
                if (_failures == 0) await VerifyMenuSettingsGestures((MainMenuScene)tree.CurrentScene);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (args.Contains("--verify-credits-only") && HasIsolatedDocuments)
            {
                await VerifyCreditsGestures((MainMenuScene)tree.CurrentScene);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (developmentProbe && args.Contains("--verify-mod-scalars-only"))
            {
                VerifyModScalars();
                VerifyMusicExitResources();
                // Dispose scoped Callable owners before the engine tears down the
                // script resources used by the bridge and this headless menu probe.
                await Wait(.1);
                System.GC.Collect();
                System.GC.WaitForPendingFinalizers();
                await Wait(.1);
                GD.Print($"EXPORT_VERIFY failures={_failures}");
                ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                return;
            }
            if (args.Contains("--verify-map-styles") || args.Contains("--verify-player-feedback-only") || args.Contains("--verify-scenario-peer") || args.Contains("--verify-decision-documents-only") || args.Contains("--verify-nuclear-target-only") || args.Contains("--verify-construction-placement-only") || args.Contains("--verify-nuclear-alert-only") || args.Contains("--verify-character-modding-only") || args.Contains("--verify-workshop-materials-only") || args.Contains("--verify-river-continuity-only") || args.Contains("--verify-country-rankings-only"))
            {
                if (string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("DOF_VERIFICATION_DOCUMENTS")))
                    throw new InvalidOperationException("Style verification requires an isolated documents profile.");
                SettingsCatalog.Store("fresh_world_each_game", false);
            }
            if (args.Contains("--verify-recruitment-placement-only") || args.Contains("--verify-alliance-review-only") ||
                args.Contains("--verify-placement-resources-only"))
            {
                if (string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("DOF_VERIFICATION_DOCUMENTS")))
                    throw new InvalidOperationException("Recruitment, alliance and placement resource verification require an isolated documents profile.");
                SettingsCatalog.Store("fresh_world_each_game", false);
            }
            if (args.Contains("--verify-map-film-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Map film verification writes films: it requires an isolated documents profile.");
            if (args.Contains("--verify-three-matters-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Three-matters verification switches settings and watches the world: it requires an isolated documents profile.");
            if (args.Contains("--verify-region-touch-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Region interaction checks require an isolated documents profile.");
            if (args.Contains("--verify-economy-cause-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Budget checks require an isolated documents profile.");
            if (args.Contains("--verify-era-choices-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Era choices require an isolated documents profile.");
            if (args.Contains("--verify-mod-recovery-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Mod profile recovery requires an isolated documents profile.");
            if (args.Contains("--verify-input-routing-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Keyboard dispatch requires an isolated documents profile.");
            if (args.Contains("--verify-blocked-actions-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Blocked orders help requires an isolated documents profile.");
            if (args.Contains("--verify-dispatch-style-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Dispatch styling requires an isolated documents profile.");
            if (args.Contains("--verify-region-ink-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Regional lettering requires an isolated documents profile.");
            if (args.Contains("--verify-households-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Household verification requires an isolated documents profile.");
            if (args.Contains("--verify-army-strip-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Army bar verification requires an isolated documents profile.");
            if (args.Contains("--verify-plan-removal-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Plan review requires an isolated documents profile.");
            if (args.Contains("--verify-army-workspace-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Army workspace checks requires an isolated documents profile.");
            if (args.Contains("--verify-dispatch-inbox-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Dispatch and diplomatic inbox requires an isolated documents profile.");
            if (args.Contains("--verify-deferred-decisions-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Decision history requires an isolated documents profile.");
            if (args.Contains("--verify-room-menu-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Network menu checks require an isolated documents profile.");
            if (args.Contains("--verify-local-relief-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Local relief requires an isolated documents profile.");
            if (args.Contains("--verify-battle-workspace-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Battle workspace requires an isolated documents profile.");
            if (args.Contains("--verify-first-steps-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("First steps requires an isolated documents profile.");
            if (args.Contains("--verify-phone-agenda-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Phone decisions requires an isolated documents profile.");
            if (args.Contains("--verify-formation-seat-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Nation formation permissions requires an isolated documents profile.");
            if (args.Contains("--verify-diplomacy-phone-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Mobile diplomacy checks requires an isolated documents profile.");
            if (args.Contains("--verify-phone-formations-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Mobile nation formation checks requires an isolated documents profile.");
            if (args.Contains("--verify-phone-support-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Mobile long-range unit controls requires an isolated documents profile.");
            if (args.Contains("--verify-map-legibility-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Map label and fog verification requires an isolated documents profile.");
            if (args.Contains("--verify-landless-debt-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Landless debt verification requires an isolated documents profile.");
            if (args.Contains("--verify-mission-watch-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Diplomatic mission watch requires an isolated documents profile.");
            if (args.Contains("--verify-country-brief-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Country and movement headings requires an isolated documents profile.");
            if (args.Contains("--verify-sway-response-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Influence response check requires an isolated documents profile.");
            if (args.Contains("--verify-small-economy-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Small economy checks requires an isolated documents profile.");
            if (args.Contains("--verify-peace-review-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Peace review verification requires an isolated documents profile.");
            if (args.Contains("--verify-succession-brief-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Succession history verification requires an isolated documents profile.");
            if (args.Contains("--verify-touch-guide-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Touch orders require an isolated documents profile.");
            if (args.Contains("--verify-clock-dispatch-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Clock and journal verification requires an isolated documents profile.");
            if (args.Contains("--verify-observer-saved-world-only") && !HasIsolatedDocuments)
                throw new InvalidOperationException("Observer saved-world verification writes and loads a save: it requires an isolated documents profile.");
            if (args.Contains("--verify-release-0530-only")) MainMenuScene.Wanted = MenuIntent.Multiplayer;
            var atlas1854 = args.Contains("--verify-atlas-1854-only");
            var form1854 = args.Contains("--verify-formations-1854-only");
            if (atlas1854 || form1854)
                await OpenAtlas1854((MainMenuScene)tree.CurrentScene, args);
            else
                Check(tree.ChangeSceneToFile("res://Scenes/Main.tscn") == Error.Ok, "campaign scene opens from the pack");
            // How long the world may take to appear before the gate calls it a hang.
            //
            // Measured on a loaded developer machine: 285 seconds to "political map now holds
            // 323 countries" - the map is a few hundred megabytes of raster, 35 295 provinces of
            // topology and a shader compiled on first use, and the first load after an import
            // cache rebuild pays for all of it. Two minutes was too short and four still failed,
            // because the loop itself loses wall-clock time while the main thread is loading.
            // The check exists to catch a scene that never arrives, not to police a slow disk,
            // and a gate that fails for being busy is a gate people learn to ignore. Seven
            // minutes is a ceiling, and the failure prints how long it actually waited.
            const ulong loadBudgetMilliseconds = 420_000;
            var startedLoading = Time.GetTicksMsec();
            var deadline = startedLoading + loadBudgetMilliseconds;
            DealOrForceGame game = null;
            while (Time.GetTicksMsec() < deadline)
            {
                await Wait(.25);
                game = tree.CurrentScene as DealOrForceGame;
                var loading = game?.FindChild("LoadingScreen", true, false) as Control;
                // Ready means the campaign exists and the cover is gone.
                //
                // It used to also require a node called `MapModePolitical`, and that node is not
                // there when the map is rebuilt: the world loaded in fifteen seconds and the
                // probe then waited four more minutes for a button that had been replaced. The
                // game already exposes the campaign to this probe for exactly this reason -
                // `VerificationWorld` - so ask that.
                if (game?.VerificationWorld is not null && (loading is null || !loading.Visible)) break;
                game = null;
            }
            if (game is null)
                GD.Print($"[verify] world did not finish loading in {Time.GetTicksMsec() - startedLoading} ms");
            Check(game is not null, "world, loose data and managed campaign finish loading");
            if (game is not null)
            {
                if (args.Contains("--verify-release-0530-only"))
                    Check(game.FindChild("NetworkMultiplayer", true, false) is Control { Visible: true },
                        "real cold main-menu multiplayer intent reaches the lobby without a picker null reference");
                using var _uiShellScope = atlas1854 || form1854 ? null : EnterClassicUiShellAndBeginSession(game);
                if (developmentProbe && args.Contains("--verify-named-loans-ui-only") && HasIsolatedDocuments)
                {
                    await VerifyNamedLoansUi(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-map-scaling-only") && HasIsolatedDocuments)
                {
                    await VerifyMapScaling(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (form1854)
                {
                    await VerifyFormations1854(game, args);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (atlas1854)
                {
                    await VerifyAtlas1854(game, args);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-political-careers-only") && HasIsolatedDocuments)
                {
                    await VerifyPoliticalCareers(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-country-map-only") && HasIsolatedDocuments)
                {
                    await VerifyCountryMap(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-appearance-only") && HasIsolatedDocuments)
                {
                    await VerifyAppearanceEditor(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-menu-latency-only") && HasIsolatedDocuments)
                {
                    await VerifyMenuLatency(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && args.Contains("--verify-relief-shots-only"))
                {
                    await CaptureReliefShots(game, args);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-economy-cause-only"))
                {
                    await VerifyEconomyCause(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-clock-dispatch-only"))
                {
                    await VerifyClockDispatch(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-touch-guide-only"))
                {
                    await VerifyTouchGuide(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-mod-recovery-only"))
                {
                    await RunModRecoveryVerificationAsync(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-input-routing-only"))
                {
                    await VerifyInputRouting(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-blocked-actions-only"))
                {
                    await VerifyBlockedActions(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-dispatch-style-only"))
                {
                    await VerifyDispatchStyle(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-region-ink-only"))
                {
                    await VerifyRegionInk(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-households-only"))
                {
                    await VerifyHouseholds(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-army-strip-only"))
                {
                    await VerifyArmyStrip(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-plan-removal-only"))
                {
                    await VerifyPlanRemoval(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-army-workspace-only"))
                {
                    await VerifyArmyWorkspace(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-dispatch-inbox-only"))
                {
                    await VerifyDispatchInbox(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-deferred-decisions-only"))
                {
                    await VerifyDeferredDecisions(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-room-menu-only"))
                {
                    await VerifyRoomMenu(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-local-relief-only"))
                {
                    await VerifyLocalRelief(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-battle-workspace-only"))
                {
                    await VerifyBattleWorkspace(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-first-steps-only"))
                {
                    await VerifyFirstSteps(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-phone-agenda-only"))
                {
                    await VerifyPhoneAgenda(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-formation-seat-only"))
                {
                    await VerifyFormationSeat(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-diplomacy-phone-only"))
                {
                    await VerifyDiplomacyPhone(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-phone-formations-only"))
                {
                    await VerifyPhoneFormations(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-phone-support-only"))
                {
                    await VerifyPhoneSupport(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-map-legibility-only"))
                {
                    await VerifyMapLegibility(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-landless-debt-only"))
                {
                    await VerifyLandlessDebt(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-mission-watch-only"))
                {
                    await VerifyMissionWatch(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-country-brief-only"))
                {
                    await VerifyCountryBrief(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-sway-response-only"))
                {
                    await VerifySwayResponse(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-small-economy-only"))
                {
                    await VerifySmallEconomy(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-peace-review-only"))
                {
                    await VerifyPeaceReview(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-succession-brief-only"))
                {
                    await VerifySuccessionBrief(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-era-choices-only"))
                {
                    await VerifyEraChoices(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-region-touch-only"))
                {
                    await VerifyRegionTouch(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-three-matters-only"))
                {
                    await VerifyThreeMatters(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-bench-only"))
                {
                    await VerifyBench(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, 0); return;
                }
                if (args.Contains("--verify-observer-saved-world-only"))
                {
                    await VerifyObserverSavedWorld(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-map-film-only"))
                {
                    await VerifyMapFilm(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-map-selection-contention-only"))
                {
                    await VerifyMapSelectionContention(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-placement-resources-only"))
                {
                    await VerifyPlacementResources(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-campaign-topbar-only"))
                {
                    await VerifyCampaignTopBar(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-menu-layering-only"))
                {
                    await VerifyMenuLayering(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-world-ground-only"))
                {
                    await VerifyWorldGround(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-army-horizon-only"))
                {
                    await VerifyArmyCounterHorizon(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-region-selection-close-only"))
                {
                    await VerifyRegionSelectionClose(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-recruitment-placement-only") || args.Contains("--verify-alliance-review-only"))
                {
                    Check(DisplayServer.GetName() != "headless", "recruitment/alliance verification uses a real rendered viewport");
                    if (args.Contains("--verify-recruitment-placement-only"))
                    { await VerifyRecruitmentWorkbench(game); await VerifyRecruitmentPlacement(game); }
                    else { await VerifyDiplomacyComfort(game); await VerifyAllianceProposalReview(game); }
                    game = null; GC.Collect(); GC.WaitForPendingFinalizers(); await Wait(.3);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1); return;
                }
                if (args.Contains("--verify-country-rankings-only"))
                {
                    Check(DisplayServer.GetName() != "headless", "country rankings verification uses a real rendered viewport");
                    await VerifyCountryRankings(game);
                    game = null; GC.Collect(); GC.WaitForPendingFinalizers(); await Wait(.3);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1); return;
                }
                if (args.Contains("--verify-river-continuity-only"))
                {
                    await VerifyRiverContinuity(game);
                    game = null; GC.Collect(); GC.WaitForPendingFinalizers(); await Wait(.3);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1); return;
                }
                if (args.Contains("--verify-tour-only"))
                {
                    await VerifyTour(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1); return;
                }
                if (args.Contains("--verify-workshop-materials-only"))
                {
                    Check(DisplayServer.GetName() != "headless", "workshop/material verification uses a real rendered viewport");
                    await VerifyWorkshopMaterials(game);
                    game = null; GC.Collect(); GC.WaitForPendingFinalizers(); await Wait(.3);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1); return;
                }
                if (args.Contains("--verify-character-modding-only"))
                {
                    await VerifyCharacterPortraits(game);
                    game = null; GC.Collect(); GC.WaitForPendingFinalizers(); await Wait(.3);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1); return;
                }
                if (args.Contains("--verify-nuclear-alert-only"))
                {
                    await VerifyNuclearAlertLayout(game);
                    game = null; GC.Collect(); GC.WaitForPendingFinalizers(); await Wait(.3);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1); return;
                }
                if (args.Contains("--verify-construction-placement-only"))
                {
                    await VerifyConstructionPlacement(game);
                    game = null; GC.Collect(); GC.WaitForPendingFinalizers(); await Wait(.3);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1); return;
                }
                if (args.Contains("--verify-nuclear-target-only"))
                {
                    await VerifyNuclearTargetSelection(game);
                    game = null; GC.Collect(); GC.WaitForPendingFinalizers(); await Wait(.3);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1); return;
                }
                if (args.Contains("--verify-decision-documents-only"))
                {
                    Check(DisplayServer.GetName() != "headless", "decision readability requires a real rendered viewport");
                    await VerifyDecisionDocuments(game);
                    game = null;
                    GC.Collect(); GC.WaitForPendingFinalizers();
                    await Wait(.3);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-scenario-peer"))
                {
                    await VerifyScenarioPeer(game, args);
                    if (developmentProbe && args.Contains("--verify-network-recovery"))
                        await VerifyNetworkRecoveryPeer(game, args);
                    if (developmentProbe && args.Contains("--verify-network-catchup"))
                        await VerifyNetworkCatchUpPeer(game, args);
                    if (developmentProbe && HasIsolatedDocuments && args.Contains("--verify-network-diplomacy"))
                        await VerifyCabinetPeer(game, args);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && HasIsolatedDocuments && args.Contains("--verify-sea-badges-only"))
                {
                    await VerifySeaLiftBadges(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && HasIsolatedDocuments && args.Contains("--verify-label-batch-only"))
                {
                    await VerifyCountryWords(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && HasIsolatedDocuments && args.Contains("--verify-counter-flags-only"))
                {
                    await VerifyColdCounterFlags(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && HasIsolatedDocuments && args.Contains("--verify-desktop-resume-only"))
                {
                    await VerifyDesktopResume(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-army-counter-scale-only"))
                {
                    await VerifyArmyCounterScale(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (DisplayServer.GetName() != "headless") await VerifyMapSurface(game);
                if (args.Contains("--verify-player-feedback-only"))
                {
                    Check(DisplayServer.GetName() != "headless", "player feedback verification uses a real GPU viewport");
                    await VerifyPlayerFeedback(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-map-render-only"))
                {
                    if (args.Contains("--verify-map-styles")) await VerifyMapStyles(game);
                    Check(DisplayServer.GetName() != "headless", "map-render verification requires a real GPU viewport");
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-release-0530-only"))
                {
                    await VerifyRelease0530(game, args);
                    game.Call("OpenScenarioLibrary");
                    await Wait(.15);
                    using (var escape = new InputEventKey { Pressed = true, Keycode = Key.Escape }) game._Input(escape);
                    await Wait(.3);
                    Check(tree.CurrentScene is MainMenuScene, "workshop Escape returns to the main menu without using a detached viewport");
                    await Capture("workshop-escape-main-menu");
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && args.Contains("--verify-campaign-exit-only"))
                {
                    VerifyCampaignApplicationExit(game);
                    return;
                }
                // Startup reapplies the user's saved language. Verification must override
                // only this isolated process, never write its choice to user preferences.
                if (languageAt >= 0 && languageAt + 1 < args.Length)
                {
                    Loc.Language = args[languageAt + 1];
                    game.Call("RefreshLocalisedText");
                    Check(Loc.Language == args[languageAt + 1], "requested verification language is active");
                }
                if (args.Contains("--verify-political-appointments-only"))
                {
                    await VerifyPoliticalAppointments(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-campaign-alerts-only"))
                {
                    await VerifyCampaignAlerts(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                var lateSaveAt = Array.IndexOf(args, "--verify-late-save");
                if (developmentProbe && args.Contains("--verify-negotiation-workspace-only"))
                {
                    await VerifyNegotiationWorkspace(game);
                    await VerifyPeaceBeneficiary(game);
                    await VerifyDeskSelectionClearance(game);
                    await VerifyAtheistChoice(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && args.Contains("--verify-diplomatic-participation-only"))
                {
                    await VerifyDiplomaticParticipation(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && args.Contains("--verify-secession-response-only"))
                {
                    await VerifySecessionResponse(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && args.Contains("--verify-government-supply-only"))
                {
                    await VerifyGovernmentSupply(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && args.Contains("--verify-isolated-depot-only"))
                {
                    await VerifyIsolatedDepot(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && args.Contains("--verify-equipment-replenishment-only"))
                {
                    await VerifyEquipmentReplenishment(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && args.Contains("--verify-battle-orders-only"))
                {
                    await VerifyBattleOrderSafety(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && args.Contains("--verify-pocket-resistance-only"))
                {
                    await VerifyPocketResistance(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && args.Contains("--verify-military-access-only"))
                {
                    await VerifyMilitaryAccess(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-paused-doctrines-only"))
                {
                    await VerifyPausedDoctrines(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && args.Contains("--verify-campaign-identity-only"))
                {
                    await VerifyCampaignIdentity(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && args.Contains("--verify-research-route-only"))
                {
                    await VerifyResearchRoute(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && args.Contains("--verify-enemy-readiness-only"))
                {
                    await VerifyEnemyReadiness(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && lateSaveAt >= 0 && lateSaveAt + 1 < args.Length)
                {
                    var soakDaysAt = Array.IndexOf(args, "--verify-late-save-days");
                    var soakDays = soakDaysAt >= 0 && soakDaysAt + 1 < args.Length && int.TryParse(args[soakDaysAt + 1], out var parsedDays)
                        ? Math.Clamp(parsedDays, 1, 365) : 30;
                    await VerifyLateSaveStability(game, args[lateSaveAt + 1], soakDays);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-counter-textures-only"))
                {
                    VerifyCounterTextureLifetime(game);
                    if (!args.Contains("--verify-partial-withdrawal-only"))
                    {
                        GD.Print($"EXPORT_VERIFY failures={_failures}");
                        ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                        return;
                    }
                }
                if (args.Contains("--verify-peace-beneficiary-only"))
                {
                    await VerifyPeaceBeneficiary(game);
                    if (args.Contains("--verify-benelux-motto")) await VerifyBeneluxMotto(game);
                    if (args.Contains("--verify-capital-loss")) await VerifyCapitalLoss(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-benelux-motto"))
                {
                    await VerifyBeneluxMotto(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-capital-loss"))
                {
                    await VerifyCapitalLoss(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-partial-withdrawal-only"))
                {
                    await VerifyPartialWithdrawal(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-portraits-front-only"))
                {
                    await VerifyPoliticalAppointments(game);
                    VerifyLeaderPhotoFormats();
                    await VerifyFrontOverlay(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-institutions-only"))
                {
                    await VerifyPoliticalAppointments(game);
                    VerifyLeaderPhotoFormats();
                    await VerifyInstitutions(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-country-dossier-only"))
                {
                    await VerifyCountryDossier(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && args.Contains("--verify-stability-outlook-only"))
                {
                    await VerifyStabilityOutlook(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && args.Contains("--verify-soundtrack-player-only"))
                {
                    await VerifySoundtrackPlayer(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && args.Contains("--verify-player-comfort-only"))
                {
                    await VerifyMapLayerGuide(game);
                    await VerifyEnemyReadiness(game);
                    await VerifySoundtrackPlayer(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && args.Contains("--verify-map-layer-guide-only"))
                {
                    await VerifyMapLayerGuide(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && args.Contains("--verify-cartography-only"))
                {
                    await VerifyCartography(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && args.Contains("--verify-yaml-workbench-only"))
                {
                    await VerifyYamlWorkbench(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && args.Contains("--verify-visual-continuity-only"))
                {
                    await VerifyVisualContinuity(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures==0?0:1);return;
                }
                if (developmentProbe && args.Contains("--verify-support-anchors-only"))
                {
                    await VerifySupportProvinceAnchors(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures==0?0:1);return;
                }
                if (args.Contains("--verify-occupation-map-only"))
                {
                    await VerifyOccupationMap(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && args.Contains("--verify-cabinet-sound-only"))
                {
                    if (!HasIsolatedDocuments) throw new InvalidOperationException("Mix checks require isolated settings.");
                    await VerifyCabinetSound(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-audio-focus-only"))
                {
                    await VerifyAudioFocus(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (developmentProbe && args.Contains("--verify-policy-workspace-only"))
                {
                    await VerifyPolicyWorkspace(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-policy-programmes-only"))
                {
                    await VerifyPolicyProgrammes(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-decision-resources-only"))
                {
                    await VerifyDecisionResources(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-hud-only"))
                {
                    await VerifyHudText(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-war-score-scale-only"))
                {
                    await VerifyWarScoreScale(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-diplomacy-only"))
                {
                    await VerifyDiplomacyLayout(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-army-activity-only"))
                {
                    await VerifyArmyActivity(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                if (args.Contains("--verify-movement-only"))
                {
                    VerifyCivilWarBanners(game);
                    await VerifyMovementDiplomacy(game);
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                await VerifyAgendaWorkspace(game);
                if (args.Contains("--verify-agenda-only"))
                {
                    GD.Print($"EXPORT_VERIFY failures={_failures}");
                    ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
                    return;
                }
                await VerifyDiplomacyLayout(game);
                await VerifySovereignFinance(game);
                await VerifyReligionAndOccupation(game);
                await VerifyGarrison(game);
                await VerifyDevelop(game);
                game.Call("OpenScreen", "Laws");
                await Wait(.25);
                Check(game.FindChild("PolicySearch", true, false) is not null, "laws workspace is available");
                await Capture("laws");
                game.Call("SelectDossierTab", "Course");
                await Wait(.25);
                Check(game.FindChildren("Course_*", "PanelContainer", true, false).Count == 8, "national course definitions and cards load");
                await Capture("course");
                await VerifyDomesticWorkspace(game);
                (game.FindChild("ClosePolicyWorkspace", true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
                await VerifyDealWorkspace(game);
                await VerifyConflictWorkspaces(game);
                await VerifyTerritorialMovementRepresentation(game);
                await VerifyMovementBanners(game);
                await VerifyMovementDiplomacy(game);
                VerifyCivilWarBanners(game);
                GD.Print(game.Call("ConsoleAdvance", "7").AsString());
                foreach (var flag in new[] { "roman_empire_v2", "eastern_roman_empire_v2", "western_roman_empire" })
                {
                    var texture = GD.Load<Texture2D>("res://game/gfx/flags/flag_" + flag + ".png");
                    Check(texture?.GetWidth() == 384 && texture.GetHeight() == 256, "Roman flag imports: " + flag);
                }
                Check(Loc.Get("chronicle.denunciation") != "chronicle.denunciation", "chronicle caption has a translation");
                await Capture("map");
                await VerifyLedgerAndNewShell(game);
                await VerifyWindowsFit(game);
                await VerifyThreeMatters(game);
                // Last: it replaces the campaign with a save of its own.
                await VerifyObserverSavedWorld(game);
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError("EXPORT_VERIFY " + error);
        }
        GD.Print("EXPORT_VERIFY failures=" + _failures);
        ApplicationExit.Request(this, _failures == 0 ? 0 : 1);
    }

    private async Task VerifyReligionAndOccupation(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        world.IsPaused = true;
        var originalLanguage = Loc.Language;
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language;
            game.Call("RefreshLocalisedText");
            game.Call("OpenStateAffairs");
            await Wait(.2);
            var before = CampaignFingerprint.Of(world);
            var buttons = game.FindChildren("StateReligion_*", "Button", true, false).OfType<Button>().ToArray();
            Check(buttons.Count(b => b.Name == "StateReligion_irreligion") == 1,
                language + " has exactly one irreligion option");
            Check(buttons.Select(b => b.Name.ToString()).Distinct().Count() == buttons.Length,
                language + " religion choices have unique identities");
            foreach (var size in new[] { new Vector2I(1920, 1080), new Vector2I(1280, 720) })
            {
                GetTree().Root.Size = size; await Wait(.2);
                game.VerificationRevealReligion(); await Wait(.15);
                await Capture("religion-single-" + language + "-" + size.X);
            }
            Check(before == CampaignFingerprint.Of(world), "religion inspection changes no campaign state");
            game.Call("CloseStateAffairs");
        }
        Loc.Language = originalLanguage; game.Call("RefreshLocalisedText");
        GetTree().Root.Size = new(1920, 1080);
        var map = world.ProvinceMap;
        var owner = world.NationByTag("UKR");
        var occupier = world.NationByTag("RUS");
        var province = Enumerable.Range(1, map.ProvinceCount).First(p =>
            map.ProvinceToNation[p] == owner.MapIndex && !map.IsWater(p) &&
            world.Armies.All(a => a.ProvinceId != p) &&
            CityCatalog.ProvinceUnder(map, map.CenterOf(p).Latitude, map.CenterOf(p).Longitude) == p);
        var oldControl = world.ProvinceController[province];
        world.SetProvinceController(province, (ushort)occupier.MapIndex);
        var occupationBefore = CampaignFingerprint.Of(world);
        game.VerificationFocusProvince(province); await Wait(1);
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language; game.Call("RefreshLocalisedText");
            foreach (var size in new[] { new Vector2I(1920, 1080), new Vector2I(1280, 720) })
            {
                GetTree().Root.Size = size; await Wait(.4);
                var pick = game.VerificationCentrePick();
                Check(pick.ProvinceId == province && pick.Nation?.Id == owner.Id,
                    language + " actual map hit keeps Ukrainian ownership under Russian occupation");
                var tooltip = game.VerificationCentreTooltip();
                // This check is named for a distinction, so it asserts the distinction rather
                // than a sentence. The occupation line was rewritten by the state-identity
                // readability pass into something that names the occupier, names the owner and
                // says an occupation is not an annexation - strictly better for the player - and
                // a check pinned to the old wording started failing on a tooltip that had
                // improved. Requiring both countries to appear, and to be different countries,
                // keeps the check answering the question it was written for.
                Check(occupier.DisplayName != owner.DisplayName &&
                      tooltip.Contains(occupier.DisplayName) && tooltip.Contains(owner.DisplayName),
                    language + " actual map tooltip distinguishes occupier from owner");
                game.VerificationInspectPick(pick); await Wait(.15);
                await Capture("occupation-not-title-" + language + "-" + size.X);
            }
        }
        Check(map.ProvinceToNation[province] == owner.MapIndex && occupationBefore == CampaignFingerprint.Of(world),
            "occupied map inspection never transfers title or alters the campaign");
        world.SetProvinceController(province, oldControl);
        Loc.Language = originalLanguage; game.Call("RefreshLocalisedText");
        GetTree().Root.Size = new(1920, 1080);
        game.Call("OpenScreen", "Nation");
    }

    private async Task VerifyGarrison(DealOrForceGame game)
    {
        var ordered = game.VerificationGarrison(out var report);
        Check(ordered, "province card garrison order reaches a real division: " + report);
        await Wait(.1);
    }

    private async Task VerifyDevelop(DealOrForceGame game)
    {
        var opened = game.VerificationDevelop(out var report);
        Check(opened, "province card development opens construction on that region: " + report);
        await Wait(.1);
    }

    private async Task VerifyDomesticWorkspace(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        world.IsPaused = true;
        var before = CampaignFingerprint.Of(world);
        game.Call("SelectDossierTab", "Crises");
        await Wait(.15);
        Check(game.FindChild("CrisisGauge_couppressure", true, false) is ProgressBar, "actual crisis gauges render");
        Check(before == CampaignFingerprint.Of(world), "inspecting crises changes no simulation state");
        var search = game.FindChild("PolicySearch", true, false) as LineEdit;
        search.Text = "__no_region__";
        search.EmitSignal(LineEdit.SignalName.TextChanged, search.Text);
        await Wait(.1);
        Check(game.FindChildren("CrisisRegion_*", "PanelContainer", true, false).Count == 0,
            "crisis region search exposes an empty state without stale cards");
        search.Text = ""; search.EmitSignal(LineEdit.SignalName.TextChanged, "");
        foreach (var size in new[] { new Vector2I(1920, 1080), new Vector2I(1280, 720) })
        {
            GetTree().Root.Size = size; await Wait(.25);
            CheckFits(game.FindChild("PolicyPanel", true, false) as Control, "crises " + size.X);
            await Capture("crises-" + size.X);
        }
        var player = world.Player;
        var treasury = player.Treasury;
        var action = game.FindChild("CrisisResponse_public_dialogue", true, false) as Button;
        Check(action is { Disabled: false }, "fresh solvent country can review dialogue");
        if (action is { Disabled: false })
        {
            action.EmitSignal(BaseButton.SignalName.Pressed); await Wait(.1);
            Check(player.Treasury == treasury, "reviewing dialogue charges nothing");
            action = game.FindChild("CrisisResponse_public_dialogue", true, false) as Button;
            action?.EmitSignal(BaseButton.SignalName.Pressed); await Wait(.1);
            Check(player.Treasury < treasury && player.DomesticCrisis.ResponseId == "public_dialogue",
                "confirming dialogue starts the real paid response");
            Check((game.FindChild("CrisisResponse_public_dialogue", true, false) as Button)?.Disabled == true,
                "active response cannot be bought repeatedly");
        }
        GetTree().Root.Size = new(1920, 1080);
    }

    private async Task VerifySovereignFinance(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        world.IsPaused = true;
        game.VerificationEnableFinancialOrders();
        var n = world.Player;
        n.PublicDebt = 33; n.DebtArrears = .03f; n.PaymentArrears = .02f;
        game.Call("Refresh"); await Wait(.15);
        var unmigrated = world.Nations.Where(x => x.Movement is null && (!x.DebtInitialized || x.Treasury < 0)).ToArray();
        Check(unmigrated.Length == 0,
            "initial nonplayer sovereign accounts contain no unmigrated overdrafts: " +
            string.Join(", ", unmigrated.Select(x => x.Tag)));
        foreach (var size in new[] { new Vector2I(1920, 1080), new Vector2I(1280, 720) })
        {
            GetTree().Root.Size = size; game.Call("Refresh"); await Wait(.2); game.Call("Refresh"); await Wait(.1);
            var debt = game.FindChild("HudStat_DEBT", true, false) as Control;
            Check(debt is { Visible: true, FocusMode: Control.FocusModeEnum.All }, "public debt headline is visible and keyboard reachable");
            CheckFits(game.FindChild("CampaignTopBar", true, false) as Control, "resource plate " + size.X);
            // The debt waits behind "…" unless it is in trouble; either way it must be on screen once reached.
            var opened = await OpenFiguresDrawerFor(game, debt);
            if (debt is not null)
                Check(GetTree().Root.GetVisibleRect().Encloses(debt.GetGlobalRect()), "debt amount stays on screen at " + size.X);
            if (opened) (game.FindChild("HudResourceDrawer", true, false) as Control)?.Hide();
            await Capture("debt-hud-" + size.X);
        }
        var headline = game.FindChild("HudStat_DEBT", true, false) as Control;
        if (!headline.IsVisibleInTree())
        {
            // The keyboard path a player has: focus "…", Enter, and the drawer hands focus to its first figure.
            (game.FindChild("HudMoreFigures", true, false) as Control)?.GrabFocus();
            Input.ParseInputEvent(new InputEventKey { Keycode = Key.Enter, Pressed = true });
            Input.ParseInputEvent(new InputEventKey { Keycode = Key.Enter, Pressed = false }); await Wait(.15);
            Check(headline.IsVisibleInTree() && GetViewport().GuiGetFocusOwner() is Control focused &&
                  focused.GetParent() == headline.GetParent(), "Enter on \"…\" opens the drawer with focus on its figures");
        }
        headline.GrabFocus();
        Input.ParseInputEvent(new InputEventKey { Keycode = Key.Enter, Pressed = true }); await Wait(.15);
        Check((game.FindChild("SovereignFinanceWorkspace", true, false) as Control)?.Visible == true,
            "Enter on the debt headline opens the financial workspace");
        var before = CampaignFingerprint.Of(world);
        foreach (var size in new[] { new Vector2I(1920, 1080), new Vector2I(1280, 720) })
        {
            GetTree().Root.Size = size; await Wait(.2);
            CheckFits(game.FindChild("SovereignFinancePanel", true, false) as Control, "financial workspace " + size.X);
            var title = game.FindChild("FinanceTitle", true, false) as Label;
            Check(title is { Text.Length: > 0 } && title.GetGlobalRect().Size.Y >= 20 &&
                title.GetGlobalRect().Size.X >= 200 && title.IsVisibleInTree(),
                "financial workspace title has readable geometry at " + size.X);
            Check((game.FindChild("FinancePrincipal", true, false) as Label)?.Text == Fmt.Money(33), "workspace reports the actual saved principal");
            await Capture("sovereign-finance-" + size.X);
        }
        Check(before == CampaignFingerprint.Of(world), "reading debt, limits and forecasts changes no campaign state");
        Input.ParseInputEvent(new InputEventKey { Keycode = Key.Space, Pressed = true }); await Wait(.1);
        Check(world.IsPaused, "the finance modal blocks the map's time hotkey");
        var amount = game.FindChild("FinanceAmount", true, false) as SpinBox;
        var issue = game.FindChild("FinanceAction_borrow", true, false) as Button;
        amount.Value = .01; await Wait(.1);
        var cash = n.Treasury; var principal = n.PublicDebt; var issued = n.DebtIssuedWeekly;
        Check(issue is { Disabled: false }, "solvent country can review an affordable bond issue");
        issue?.EmitSignal(BaseButton.SignalName.Pressed); await Wait(.1);
        Check(n.Treasury == cash && n.PublicDebt == principal, "first issue click only reviews the operation");
        issue?.EmitSignal(BaseButton.SignalName.Pressed); await Wait(.1);
        Check(Math.Abs(n.Treasury - cash - .01f) < .0001f && Math.Abs(n.PublicDebt - principal - .01f) < .0001f &&
            n.DebtIssuedWeekly > issued, "confirmed bond issue raises cash and principal through the real bounded command");
        amount.Value = Math.Max(1, n.Gdp); await Wait(.1);
        Check(issue.Disabled, "an oversized issue is disabled with an explicit reason");
        amount.Value = .01; await Wait(.1);
        var pay = game.FindChild("FinanceAction_arrears", true, false) as Button;
        var debtArrears = n.DebtArrears; var spendingArrears = n.PaymentArrears; cash = n.Treasury;
        pay.EmitSignal(BaseButton.SignalName.Pressed); pay.EmitSignal(BaseButton.SignalName.Pressed); await Wait(.1);
        Check(Math.Abs(n.DebtArrears - debtArrears + .01f) < .0001f && n.PaymentArrears == spendingArrears &&
            Math.Abs(n.Treasury - cash + .01f) < .0001f, "the UI services overdue interest before primary bills");
        (game.FindChild("CloseSovereignFinance", true, false) as Button)?.GrabFocus();
        Input.ParseInputEvent(new InputEventKey { Keycode = Key.Escape, Pressed = true }); await Wait(.1);
        Check((game.FindChild("SovereignFinanceWorkspace", true, false) as Control)?.Visible == false,
            "Escape closes the financial modal");
        game.Call("OpenScreen", "State Affairs"); await Wait(.1);
        (game.FindChild("BudgetOpenSovereignFinance", true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed); await Wait(.1);
        Input.ParseInputEvent(new InputEventKey { Keycode = Key.Escape, Pressed = true }); await Wait(.1);
        Check((game.FindChild("StateAffairs", true, false) as Control)?.Visible == true,
            "finance opened from the budget returns to the budget on Escape");
        game.Call("OpenScreen", "Nation");
        GetTree().Root.Size = new(1920, 1080);
    }

    private async Task VerifyDealWorkspace(DealOrForceGame game)
    {
        game.Call("ConsoleTag", "USA");
        // Changing the player reapplies their saved UI preferences. A language probe
        // overrides those in this process only, without changing the preference file.
        var args = OS.GetCmdlineUserArgs();
        var languageAt = Array.IndexOf(args, "--verify-language");
        if (languageAt >= 0 && languageAt + 1 < args.Length)
        { Loc.Language = args[languageAt + 1]; game.Call("RefreshLocalisedText"); }
        var world = game.VerificationWorld;
        world.IsPaused = true;
        var player = world.Player;
        var partner = world.Nations.First(n => n.Tag == "GBR");
        var fingerprint = CampaignFingerprint.Of(world);
        game.OpenDealComposer(partner); await Wait(.15);
        Check(fingerprint == CampaignFingerprint.Of(world), "opening a peaceful deal is read-only");
        var send = game.FindChild("SendComposedDeal", true, false) as Button;
        Check(send?.Disabled == true, "empty deal cannot be sent");
        var give = game.FindChild("DealGiveCash", true, false) as SpinBox;
        give.Value = Math.Min(.1, give.MaxValue); await Wait(.1);
        Check(send is { Disabled: false } && give.Value > 0, "cash offer between existing allies is allowed");
        var release = game.FindChild("DealGiveRelease", true, false) as CheckBox;
        var region = game.FindChildren("DealGiveRegion_*", "CheckBox", true, false).OfType<CheckBox>().FirstOrDefault();
        Check(release is not null && region is not null, "independence is a visible deal term");
        release.ButtonPressed = true; region.ButtonPressed = true; await Wait(.1);
        Check(send is { Disabled: false }, "whole populated region can be offered as an independent settlement");
        var preview = game.FindChild("DealTerritoryPreview", true, false) as TextureRect;
        Check(preview is { Visible: true, Texture: not null }, "selected territorial package renders its real-map preview");
        var search = game.FindChild("DealAskRegionSearch", true, false) as LineEdit;
        search.Text = "__no_region__"; search.EmitSignal(LineEdit.SignalName.TextChanged, search.Text);
        await Wait(.1);
        Check((game.FindChild("DealAskEmpty", true, false) as Control)?.Visible == true,
            "deal search explains no matching regions");
        var pause = new InputEventKey { Keycode = Key.Space, Pressed = true };
        Input.ParseInputEvent(pause); await Wait(.1);
        Check(world.IsPaused, "deal modal blocks the map's time hotkey");
        foreach (var size in new[] { new Vector2I(1920, 1080), new Vector2I(1280, 720) })
        {
            GetTree().Root.Size = size; await Wait(.25);
            CheckFits(game.FindChild("DealPanel", true, false) as Control, "deal " + size.X);
            await Capture("deal-" + size.X);
        }
        var cash = player.Treasury; var partnerCash = partner.Treasury;
        var countryCount = world.Nations.Count;
        send?.EmitSignal(BaseButton.SignalName.Pressed);
        Check(player.Treasury == cash && partner.Treasury == partnerCash, "first deal click only requests confirmation");
        send?.EmitSignal(BaseButton.SignalName.Pressed); await Wait(.1);
        Check(player.Treasury < cash && partner.Treasury > partnerCash && send?.Disabled == true,
            "second click settles through the command and blocks repeat sending");
        Check(world.Nations.Count == countryCount + 1 && Math.Abs(player.Treasury + partner.Treasury + world.Nations.Last().Treasury - cash - partnerCash) < .01f,
            "the real UI establishes a third country and conserves all three treasuries");
        Input.ParseInputEvent(new InputEventKey { Keycode = Key.Escape, Pressed = true }); await Wait(.1);
        Check(game.FindChild("DealComposer", true, false) is null, "Escape closes and detaches the deal modal");
        GetTree().Root.Size = new(1920, 1080);
    }

    private void CheckFits(Control panel, string caption)
    {
        var viewport = GetTree().Root.GetVisibleRect();
        Check(panel is not null && viewport.Encloses(panel.GetGlobalRect()), caption + " panel remains inside the viewport");
    }

    private async Task VerifyConflictWorkspaces(DealOrForceGame game)
    {
        game.Call("OpenScreen", "Conflicts"); await Wait(.1);
        var world = game.VerificationWorld;
        Check(world.Organizations.Any(o => o.Name == "NATO" && o.Members.Count > 20), "named defence organizations load as separate institutions");
        foreach (var tab in new[] { 3, 4 })
        {
            (game.FindChild("ConflictTab" + tab, true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(.1);
            if (tab == 3 && game.FindChildren("TerritoryDispute_*", "Button", true, false).FirstOrDefault() is Button dispute)
                dispute.EmitSignal(BaseButton.SignalName.Pressed);
            if (tab == 4 && world.Organizations.FirstOrDefault(o => !o.Dissolved) is { } first)
                (game.FindChild("Organization_" + first.Id, true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
            var before = CampaignFingerprint.Of(world);
            foreach (var size in new[] { new Vector2I(1920,1080), new Vector2I(1280,720) })
            {
                GetTree().Root.Size = size; await Wait(.2);
                CheckFits(game.FindChild("ConflictsPanel", true, false) as Control, "conflicts " + tab + " at " + size.X);
                await Capture((tab == 3 ? "territories-" : "organizations-") + size.X);
            }
            Check(before == CampaignFingerprint.Of(world), "conflict workspace inspection does not modify institutions or titles");
        }
        game.Call("OpenScreen", "Nation");
    }

    private async Task VerifyTerritorialMovementRepresentation(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        world.IsPaused = true;
        var actor = world.NationByTag("HTH");
        Check(actor?.FactionId == "ansar_allah" && world.StatesOf(actor).Length > 0 &&
            world.Armies.Any(a => a.NationId == actor.Id), "Ansar Allah retains its territorial administration and army");
        Check(world.NationByTag("HOU") is null, "no duplicate Ansar Allah movement is founded");
        if (actor is null) return;
        var before = CampaignFingerprint.Of(world);
        game.VerificationFocusAdministration(actor);
        await Wait(.8);
        Check(game.FindChild("Headquarters_HOU", true, false) is null,
            "the rendered movement layer contains no duplicate HOU headquarters");
        var language = Loc.Language;
        foreach (var locale in new[] { "english", "russian" })
        {
            Loc.Language = locale;
            foreach (var size in new[] { new Vector2I(1920, 1080), new Vector2I(1280, 720) })
            {
                GetTree().Root.Size = size; await Wait(.3);
                await Capture("yemen-territorial-" + locale + "-" + size.X);
            }
        }
        Loc.Language = language;
        GetTree().Root.Size = new(1920, 1080);
        Check(before == CampaignFingerprint.Of(world), "inspecting Yemen does not change the campaign");
    }

    private async Task VerifyMovementBanners(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        world.IsPaused = true;
        var before = CampaignFingerprint.Of(world);
        foreach (var tag in new[] { "HMS", "BVC" })
        {
            var movement = world.NationByTag(tag);
            Check(movement?.Movement is not null, tag + " exists for the real flag presentation check");
            if (movement is null) continue;
            var stem = "flag_" + tag.ToLowerInvariant();
            var expected = SettingsCatalog.Flag("movement_flags") && SpriteCatalog.Has(stem + "_insignia")
                ? stem + "_insignia" : stem;
            Check(DealOrForceGame.FlagSpriteFor(tag) == expected, tag + " map/profile resolve the authored banner");
            Check(DealOrForceGame.FlagTextureFor(tag) is not null, tag + " real flag texture loads");
            game.VerificationShowMovement(movement);
            foreach (var size in new[] { new Vector2I(1920, 1080), new Vector2I(1280, 720) })
            {
                GetTree().Root.Size = size; await Wait(.2);
                await Capture("restored-flag-" + tag.ToLowerInvariant() + "-" + size.X);
            }
            game.VerificationCloseMovement();
        }
        Check(before == CampaignFingerprint.Of(world), "movement flag inspection changes no simulation state");
        GetTree().Root.Size = new(1920, 1080);
    }

    private async Task VerifyMovementDiplomacy(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        world.IsPaused = true;
        var designated = world.Nations.First(n => n.Tag == "TTP" && n.Movement is { Dissolved: false });
        // A real action in this disposable verification campaign, not an invented
        // historical designation or a change to the player's saved campaign.
        world.Commands.Enqueue(new MovementDealingCommand { IssuerId = world.Player.Id, MovementId = designated.Id, Action = "designate" });
        world.Commands.ApplyAll(world);
        Check(designated.Movement.DesignatedBy.Contains(world.Player.Id), "the movement designation action records its actual issuer");
        var recognised = world.Nations.Where(n => n.Movement is { Dissolved: false } && n.Movement.RecognisedBy.Count > 0)
            .OrderByDescending(n => n.Movement.RecognisedBy.Count).First();
        foreach (var movement in new[] { designated, recognised }.Distinct())
        {
            var before = CampaignFingerprint.Of(world);
            game.VerificationShowMovement(movement); await Wait(.15);
            foreach (var prefix in new[] { "MovementRecognition", "MovementDesignation" })
            {
                var toggle = game.FindChild(prefix + "Toggle", true, false) as Button;
                Check(toggle is not null, prefix + " countries can be inspected");
                toggle?.EmitSignal(BaseButton.SignalName.Pressed); await Wait(.1);
                var expected = (prefix == "MovementRecognition" ? movement.Movement.RecognisedBy : movement.Movement.DesignatedBy)
                    .Count(id => world.NationById(id) is not null);
                Check(game.FindChildren(prefix + "Country_*", "Button", true, false).Count == expected,
                    prefix + " list reflects exact living records, not an invented count");
            }
            var scroll = game.FindChild("MovementScroll", true, false) as ScrollContainer;
            if (scroll is not null) scroll.ScrollVertical = 120;
            await Wait(.1);
            var position = scroll?.ScrollVertical ?? 0;
            // Run actual campaign time, then force a fresh UI snapshot as the periodic
            // driver does. Do not merely check the old, still-alive Control instances.
            world.TickDay();
            game.VerificationRefreshMovement();
            await Wait(.2);
            foreach (var prefix in new[] { "MovementRecognition", "MovementDesignation" })
                Check((game.FindChild(prefix + "List", true, false) as Control)?.Visible == true,
                    prefix + " remains expanded across a simulation day and rebuilt rows");
            Check(scroll is not null && Math.Abs(scroll.ScrollVertical - position) <= 2,
                "movement scrolling survives the same tick refresh");
            var designation = game.FindChild("MovementDesignationToggle", true, false) as Button;
            designation?.EmitSignal(BaseButton.SignalName.Pressed);
            game.VerificationRefreshMovement(true); await Wait(.15);
            Check((game.FindChild("MovementDesignationList", true, false) as Control)?.Visible == false &&
                (game.FindChild("MovementRecognitionList", true, false) as Control)?.Visible == true,
                "an explicitly collapsed section stays collapsed independently of the other section");
            game.VerificationCloseMovement();
            game.VerificationShowMovement(movement); await Wait(.15);
            Check((game.FindChild("MovementDesignationList", true, false) as Control)?.Visible == false &&
                (game.FindChild("MovementRecognitionList", true, false) as Control)?.Visible == true,
                "closing and reopening the same movement preserves the user's disclosures");
            var otherMovement = world.Nations.First(n => n.Id != movement.Id && n.Movement is { Dissolved: false });
            game.VerificationShowMovement(otherMovement); await Wait(.1);
            game.VerificationShowMovement(movement); await Wait(.15);
            Check((game.FindChild("MovementDesignationList", true, false) as Control)?.Visible == false &&
                (game.FindChild("MovementRecognitionList", true, false) as Control)?.Visible == true,
                "another movement's rebuilt card does not overwrite these disclosure choices");
            before = CampaignFingerprint.Of(world);
            foreach (var size in new[] { new Vector2I(1920,1080), new Vector2I(1280,720) })
            {
                GetTree().Root.Size = size; await Wait(.2);
                CheckFits(game.FindChild("MovementPanel", true, false) as Control, "movement at " + size.X);
                await Capture("movement-" + movement.Tag.ToLowerInvariant() + "-" + size.X);
            }
            Check(before == CampaignFingerprint.Of(world), "movement diplomacy inspection changes no simulation state");
            var countryLink = game.FindChildren("Movement*Country_*", "Button", true, false).OfType<Button>().FirstOrDefault();
            Check(countryLink is not null, "non-empty movement record exposes a country diplomacy link");
            countryLink?.EmitSignal(BaseButton.SignalName.Pressed); await Wait(.1);
            Check((game.FindChild("Diplomacy", true, false) as Control)?.Visible == true,
                "movement country link opens the full diplomacy workspace");
            game.Call("OpenScreen", "Nation");
            game.VerificationCloseMovement();
        }
        GetTree().Root.Size = new(1920,1080);
    }

    private void VerifyCivilWarBanners(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        var opposition = world.AddNation(new Nation { Tag = "XCV", Name = "rising:transitional_council:RUS:Russia",
            Government = "provisional_government", Ideology = "social_democracy", MapIndex = 60000 });
        DemographyCatalog.Declare(opposition.Tag, new[] { "ukrainian" });
        var ordinary = DealOrForceGame.FlagSpriteFor(opposition.Tag);
        Check(ordinary.Length > 0 && SpriteCatalog.TextureOf(ordinary) != SpriteCatalog.TextureOf("flag_ukr"),
            "a nationwide civil-war side does not fly its seed region's foreign flag in the real UI");
        opposition.SubjectType = "puppet"; opposition.OverlordId = world.NationByTag("UKR").Id;
        Check(DealOrForceGame.FlagSpriteFor(opposition.Tag) == "flag_rus_civil_war_ukr_social_democracy",
            "real UI flag cache notices actual foreign dependence");
        var texture = DealOrForceGame.FlagTextureFor(opposition.Tag);
        using var image = texture?.GetImage();
        Check(image is not null && image.GetWidth() == 300 && image.GetPixel(150,20).R > .9f &&
            image.GetPixel(150,100).B > .9f && image.GetPixel(150,180).R > .9f,
            "the dependent-opposition white-blue-white PNG imports and renders as a real texture");
        opposition.SubjectType = "";
        Check(DealOrForceGame.FlagSpriteFor(opposition.Tag) == ordinary,
            "ending dependence immediately restores the ordinary civil-war banner");
        var diaspora = world.AddNation(new Nation { Tag = "XCD", Name = "Regional government",
            Government = "provisional_government", Ideology = "nationalism", MapIndex = 60001 });
        DemographyCatalog.Declare(diaspora.Tag,new[]{"indian_diaspora"});
        Check(DealOrForceGame.FlagSpriteFor(diaspora.Tag) == "flag_culture_hindustani",
            "the independent diaspora provisional government does not display a British-style cross");
        diaspora.SubjectType = "puppet"; diaspora.OverlordId = world.NationByTag("GBR").Id;
        Check(DealOrForceGame.FlagSpriteFor(diaspora.Tag) == "flag_culture_indian_diaspora",
            "a restricted colonial-style banner is enabled only by actual British dependence");
        diaspora.SubjectType = "";
    }

    /// <summary>
    /// The ledger's two history charts as a reader meets them: a curve of recorded weeks, the
    /// chronicle's marks along it, and the caption underneath that says what one point is.
    ///
    /// The headless stand proves where a mark falls on an unevenly sampled series and what the
    /// caption says about a forty-year window, and that is where those rules belong. What it
    /// cannot say is whether the screen a player opens carries either of them, because the
    /// drawing is the interface and the stand never runs it. So this walks the campaign forward
    /// until history holds more than one point, opens the screen the Ledger button opens, and
    /// asks two questions of it: is the curve drawn from many weeks rather than one, and is
    /// every fact the chronicle recorded inside this window drawn as a mark.
    ///
    /// The step is deliberately short. A forty-year window would also exercise the three-speed
    /// caption the stand already covers, but every day here is added to the release gate's own
    /// clock, and a check that makes the gate slower is a check somebody disables.
    /// </summary>
    private async Task VerifyLedgerCharts(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        var wasPaused = world.IsPaused;
        world.IsPaused = true;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        game.Call("ConsoleAdvance", "60");
        clock.Stop();
        game.VerificationOpenLedger();
        await Wait(.35);
        var samples = world.History.ForNation(world.Player.Id);
        var days = samples.Select(sample => sample.Day).ToArray();
        GD.Print("EXPORT_VERIFY history: 60 days took " + clock.ElapsedMilliseconds + " ms, " +
                 samples.Count + " weekly observation(s)");
        Check(samples.Count > 1, "the ledger chart is drawn from more than one recorded week");
        Check(game.VerificationLedgerChartsShown(), "both history charts are on the ledger's overview");
        var expected = days.Length == 0 ? 0 : world.Chronicle
            .Read(world.Player.Id, world.Player.Id, world: false)
            .Count(entry => entry.Day >= days[0] && entry.Day <= days[^1] &&
                            NewsFeed.Importance(entry.Kind) > 0);
        var marks = ChartMarkers.For(world, world.Player.Id, days);
        Check(marks.Count == Math.Min(expected, ChartMarkers.DefaultLimit),
            "every recorded fact in the chart's window is a mark on it (" + marks.Count + " of " +
            expected + ")");
        await Capture("ledger-charts");
        game.VerificationCloseLedger();
        await Wait(.2);
        world.IsPaused = wasPaused;
    }

    private void Check(bool condition, string caption)
    {
        GD.Print((condition ? "PASS " : "FAIL ") + "EXPORT_VERIFY " + caption);
        if (!condition) _failures++;
    }

    private async Task Wait(double seconds) => await ToSignal(GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);

    private Task Capture(string label) => CaptureAtSize(label, null);

    private async Task CaptureAtSize(string label, Vector2I? expectedSize)
    {
        if (_captureDirectory.Length == 0 || DisplayServer.GetName() == "headless") return;
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        // Screenshots are generated output in the explicitly requested directory.
        Check(DirAccess.MakeDirRecursiveAbsolute(_captureDirectory) == Error.Ok, "capture directory is available");
        using var image = GetTree().Root.GetTexture().GetImage();
        // ViewportTexture.GetSize() can include canvas stretch. Verify the actual pixels saved.
        if (expectedSize is { } pixels)
            Check(GetTree().Root.Size == pixels && image.GetSize() == pixels,
                $"{label} requested {pixels}, window {GetTree().Root.Size}, pixels {image.GetSize()}");
        Check(image.SavePng(System.IO.Path.Combine(_captureDirectory, "export-" + label + ".png")) == Error.Ok,
            "capture " + label);
    }
}

public partial class DealOrForceGame
{
    // A narrow internal test seam; not a script-callable command or saved state.
    internal Campaign VerificationWorld => _campaign;
    // The ledger's own screen and visibility, so the probe can photograph the history charts the
    // Ledger button opens. Direct calls rather than `Call` names: a probe that reaches a private
    // C# method by string turns a typo into a runtime error and then into a failed release gate.
    internal void VerificationOpenLedger() => OpenLedger();
    internal void VerificationCloseLedger() => CloseLedger();
    internal bool VerificationLedgerChartsShown() =>
        _ledgerLayer.Visible && _ledgerLineA.Visible && _ledgerLineB.Visible;
    internal void VerificationEnableFinancialOrders() { if (_observerMode) ToggleObserverMode(); }
    internal void VerificationShowMovement(Nation movement) => ShowMovement(movement);
    internal void VerificationCloseMovement() => _movementPanel.Visible = false;
    internal void VerificationRefreshMovement(bool force = false)
    { if (force) _movementBuiltFrom = ""; RefreshMovementPanel(); }
    internal void VerificationFocusAdministration(Nation nation) =>
        _globe.FocusOn(nation.CapitalLatitude, nation.CapitalLongitude, 5.5f);
    internal void VerificationRevealReligion()
    {
        for (Node parent = _religionButtons.GetParent(); parent is not null; parent = parent.GetParent())
            if (parent is ScrollContainer scroll) { scroll.EnsureControlVisible(_religionButtons); break; }
    }
    internal void VerificationFocusProvince(int province)
    {
        var point = _campaign.ProvinceMap.CenterOf(province);
        _globe.FocusOn(point.Latitude, point.Longitude, 5.5f);
    }
    internal GlobePick VerificationCentrePick()
    {
        _globe.VerificationPickAt(GetViewport().GetVisibleRect().Size / 2, out var pick);
        return pick;
    }
    internal string VerificationCentreTooltip() => _globe._GetTooltip(GetViewport().GetVisibleRect().Size / 2);
    internal void VerificationInspectPick(GlobePick pick) => ShowMapSelection(pick);
}
