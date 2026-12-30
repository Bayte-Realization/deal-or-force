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
    private async Task<VerificationFinish> TryMenuVerification(SceneTree tree, string[] args, bool development)
    {
        var menu = (MainMenuScene)tree.CurrentScene;
        if (development && args.Contains("--verify-application-exit-only"))
        {
            await VerifyApplicationExit(menu, args);
            return VerificationFinish.OwnExit;
        }
        var result = await RunMatchingProbe(MenuChecks(menu, args, development), args, development);
        if (result != VerificationFinish.Continue) return result;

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
            if (_failures == 0) await VerifyMenuMusic(menu);
        }
        else if (args.Contains("--verify-settings-gestures-only"))
        {
            Check(HasIsolatedDocuments && DisplayServer.GetName() != "headless", "Settings gestures require an isolated rendered menu");
            if (_failures == 0) await VerifyMenuSettingsGestures(menu);
        }
        else if (args.Contains("--verify-credits-only") && HasIsolatedDocuments)
            await VerifyCreditsGestures(menu);
        else if (development && args.Contains("--verify-mod-scalars-only"))
        {
            VerifyModScalars();
            VerifyMusicExitResources();
            // Dispose scoped Callable owners before the engine tears down the
            // script resources used by the bridge and this headless menu probe.
            await Wait(.1);
            await DrainVerificationResources(.1);
        }
        else return VerificationFinish.Continue;
        return VerificationFinish.Report;
    }

    private IEnumerable<Probe> MenuChecks(MainMenuScene menu, string[] args, bool development)
    {
        yield return new("--verify-mobile-overlap", async () =>
        {
            var ready = HasIsolatedDocuments && DisplayServer.GetName() != "headless" && Platform.GodotPlatformBridge.EmulatedPhone;
            Check(ready, "Mobile overlap requires DOF_VERIFICATION_DOCUMENTS, DOF_EMULATE_PHONE and a rendered window");
            if (ready) await VerifyMobileOverlap(menu);
        });
        yield return new("--verify-placement-marks", async () =>
        {
            var ready = HasIsolatedDocuments && DisplayServer.GetName() != "headless" &&
                !string.IsNullOrWhiteSpace(_captureDirectory);
            Check(ready, "Placement marks require isolated documents, a rendered window and --verify-build-output");
            if (ready) await VerifyPlacementMarks(menu);
        });
        yield return new("--verify-portugal-play", async () =>
        {
            var ready = HasIsolatedDocuments && DisplayServer.GetName() != "headless" &&
                !string.IsNullOrWhiteSpace(_captureDirectory);
            Check(ready, "Portugal play requires isolated documents, a rendered window and --verify-build-output");
            if (ready) await VerifyPortugalPlay(menu);
        });
        yield return new("--verify-historical-flags", async () =>
        {
            var at = Array.IndexOf(args, "--verify-historical-flags");
            var period = at + 1 < args.Length ? args[at + 1] : "";
            var ready = period is "1619" or "1854" && HasIsolatedDocuments &&
                DisplayServer.GetName() != "headless" && !string.IsNullOrWhiteSpace(_captureDirectory);
            Check(ready, "historical flags need 1619 or 1854, isolated documents, a rendered window and --verify-build-output");
            if (ready) await VerifyHistoricalFlagPicker(menu, period);
        });
        yield return new("--verify-kbt-orders", async () =>
        {
            var ready = HasIsolatedDocuments && DisplayServer.GetName() != "headless";
            Check(ready, "KBT orders require isolated DOF_VERIFICATION_DOCUMENTS and a rendered window");
            if (ready) await VerifyKbtOrders(menu);
        });
        yield return new("--verify-unclaimed", async () =>
        {
            Check(HasIsolatedDocuments, "unclaimed verification uses DOF_VERIFICATION_DOCUMENTS");
            if (HasIsolatedDocuments) await VerifyUnclaimedLand(menu);
        });
        yield return new("--verify-country-outline-only", () => VerifyCountryOutline(menu), CheckAccess.Isolated);
        yield return new("--verify-river-surface-only", () => { VerifyRiverSurface(); return Task.CompletedTask; }, CheckAccess.Development)
            { ProfileError = "River surface checks require isolated settings." };
        yield return new("--verify-province-index-only", () => { VerifyProvinceIndex(); return Task.CompletedTask; }, CheckAccess.Development)
            { ProfileError = "Map index checks require isolated settings." };
        yield return new("--verify-mod-studio-touch-only", () => VerifyModStudioTouch(menu))
            { ProfileError = "Workshop checks require an isolated documents profile." };
        yield return new("--verify-one-reform-only", () => VerifyOneReform(menu))
            { ProfileError = "Reform editing requires an isolated documents profile." };
        yield return new("--verify-scenario-borders-only", () => VerifyScenarioBorders(menu))
            { ProfileError = "Scenario border editing requires an isolated documents profile." };
        yield return new("--verify-mechanics-return-only", () => VerifyMechanicsReturn(menu))
            { ProfileError = "Mechanics navigation test requires an isolated documents profile." };
        yield return new("--verify-campaign-archive-only", () => VerifyArchive(menu))
            { ProfileError = "The archive check requires an isolated documents profile." };
        yield return new("--verify-campaign-copy-only", () => VerifyCampaignCopy(menu))
            { ProfileError = "Campaign copy checks require an isolated documents profile.",
              RenderingError = "Campaign copy checks require a rendered window." };
        yield return new("--verify-release-notes-only", () => VerifyReleaseNotes(menu))
            { ProfileError = "Release notes require an isolated documents profile.",
              RenderingError = "Release notes require a rendered window." };
        yield return new("--verify-restore-path-only", () => VerifyRestorePath(menu))
            { ProfileError = "Restore path verification requires an isolated documents profile." };
        yield return new("--verify-campaign-buttons-only", () => VerifyCampaignButtons(menu))
            { ProfileError = "Campaign button verification requires an isolated documents profile." };
        yield return new("--verify-scenario-workshop-only", () => VerifyScenarioWorkshop(menu))
            { ProfileError = "Scenario workshop requires an isolated documents profile." };
        yield return new("--verify-scenario-revenue-only", () => VerifyScenarioRevenue(menu))
            { ProfileError = "Revenue checks require an isolated documents profile.",
              RenderingError = "Revenue checks require a rendered window." };
        yield return new("--verify-scenario-source-only", () => VerifyScenarioSourceEditor(menu))
            { ProfileError = "Scenario editor checks require an isolated documents profile." };
        yield return new("--verify-mod-history-only", () => VerifyScenarioHistoryEditor(menu), CheckAccess.Isolated);
        yield return new("--verify-safe-editor-only", () => VerifySafeEditor(menu), CheckAccess.IsolatedDevelopment);
        yield return new("--verify-editor-entry-only", () => VerifyMenuMapEntry(menu), CheckAccess.Isolated);
        yield return new("--verify-scenario-menu-only", () => VerifyScenarioChooser(menu, args), CheckAccess.Isolated);
        yield return new("--verify-release-only", () => VerifyReleaseMenu(menu, development));
        yield return new("--verify-branding-only", () => VerifyBranding(menu), CheckAccess.Development);
    }
}
