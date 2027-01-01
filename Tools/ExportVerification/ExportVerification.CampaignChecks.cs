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
    // These checks need the loaded map but no camera movement or layer tour.
    private IEnumerable<Probe> BeforeMapChecks(DealOrForceGame game, string[] args)
    {
        yield return new(IslandInspectionOption, () => VerifyIslandInspection(game, args), CheckAccess.IsolatedDevelopment);
        yield return new("--verify-named-loans-ui-only", () => VerifyNamedLoansUi(game), CheckAccess.IsolatedDevelopment);
        yield return new("--verify-map-scaling-only", () => VerifyMapScaling(game), CheckAccess.Isolated);
        yield return new("--verify-early-picker-only", () => VerifyEarlyPicker(game), CheckAccess.IsolatedDevelopment);
        yield return new(CoastalUnionOption, () => VerifyCoastalUnion(game, args), CheckAccess.IsolatedDevelopment);
        yield return new("--verify-geographic-picker-only", () => VerifyGeographicPicker(game), CheckAccess.IsolatedDevelopment);
        yield return new("--verify-live-diplomacy-press-only", () => VerifyLiveDiplomacyPress(game), CheckAccess.IsolatedDevelopment);
        yield return new("--verify-formations-1854-only", () => VerifyFormations1854(game, args));
        yield return new("--verify-atlas-1854-only", () => VerifyAtlas1854(game, args));
        yield return new("--verify-political-careers-only", () => VerifyPoliticalCareers(game), CheckAccess.Isolated);
        yield return new("--verify-country-map-only", () => VerifyCountryMap(game), CheckAccess.Isolated);
        yield return new("--verify-appearance-only", () => VerifyAppearanceEditor(game), CheckAccess.Isolated);
        yield return new("--verify-menu-latency-only", () => VerifyMenuLatency(game), CheckAccess.Isolated);
        yield return new("--verify-relief-shots-only", () => CaptureReliefShots(game, args), CheckAccess.Development);
        foreach (var probe in CampaignWorkspaceChecks(game)) yield return probe;
        foreach (var probe in BeforeTourChecks(game, args)) yield return probe;
    }

    private IEnumerable<Probe> CampaignWorkspaceChecks(DealOrForceGame game)
    {
        yield return new("--verify-economy-cause-only", () => VerifyEconomyCause(game));
        yield return new("--verify-clock-dispatch-only", () => VerifyClockDispatch(game));
        yield return new("--verify-touch-guide-only", () => VerifyTouchGuide(game));
        yield return new("--verify-mod-recovery-only", () => RunModRecoveryVerificationAsync(game));
        yield return new("--verify-input-routing-only", () => VerifyInputRouting(game));
        yield return new("--verify-blocked-actions-only", () => VerifyBlockedActions(game));
        yield return new("--verify-dispatch-style-only", () => VerifyDispatchStyle(game));
        yield return new("--verify-region-ink-only", () => VerifyRegionInk(game));
        yield return new("--verify-former-rule-only", () => VerifyFormerRule(game))
            { ProfileError = "Former rule checks require an isolated documents profile.",
              RenderingError = "Former rule checks require a rendered window." };
        yield return new("--verify-households-only", () => VerifyHouseholds(game));
        yield return new("--verify-trade-demand-only", () => VerifyTradeDemand(game), CheckAccess.IsolatedDevelopment);
        yield return new("--verify-army-strip-only", () => VerifyArmyStrip(game));
        yield return new("--verify-plan-removal-only", () => VerifyPlanRemoval(game));
        yield return new("--verify-army-workspace-only", () => VerifyArmyWorkspace(game));
        yield return new("--verify-assault-preview-only", () => VerifyAssaultPreview(game), CheckAccess.IsolatedDevelopment);
        yield return new("--verify-dispatch-inbox-only", () => VerifyDispatchInbox(game));
        yield return new("--verify-player-mail-only", () => VerifyPlayerMail(game), CheckAccess.IsolatedDevelopment);
        yield return new("--verify-inbox-consent-only", () => VerifyInboxConsent(game), CheckAccess.IsolatedDevelopment);
        yield return new("--verify-capital-briefing-only", () => VerifyCapitalBriefing(game), CheckAccess.IsolatedDevelopment);
        yield return new("--verify-deferred-decisions-only", () => VerifyDeferredDecisions(game));
        yield return new("--verify-room-menu-only", () => VerifyRoomMenu(game));
        yield return new("--verify-local-relief-only", () => VerifyLocalRelief(game));
        yield return new("--verify-battle-workspace-only", () => VerifyBattleWorkspace(game));
        yield return new("--verify-first-steps-only", () => VerifyFirstSteps(game));
        yield return new("--verify-phone-agenda-only", () => VerifyPhoneAgenda(game));
        yield return new("--verify-formation-seat-only", () => VerifyFormationSeat(game));
        yield return new("--verify-diplomacy-phone-only", () => VerifyDiplomacyPhone(game));
        yield return new("--verify-phone-formations-only", () => VerifyPhoneFormations(game));
        yield return new("--verify-phone-support-only", () => VerifyPhoneSupport(game));
        yield return new("--verify-map-legibility-only", () => VerifyMapLegibility(game));
        yield return new("--verify-atlas-view-only", () => VerifyAtlasView(game), CheckAccess.Development);
        yield return new("--verify-lease-exit-only", () => VerifyLeaseExit(game), CheckAccess.Development);
        yield return new("--verify-entry-request-only", () => VerifyEntryRequest(game), CheckAccess.IsolatedDevelopment);
        yield return new("--verify-port-court-only", () => VerifyPortCourt(game), CheckAccess.IsolatedDevelopment);
        yield return new("--verify-landless-debt-only", () => VerifyLandlessDebt(game));
        yield return new("--verify-mission-watch-only", () => VerifyMissionWatch(game));
        yield return new("--verify-country-brief-only", () => VerifyCountryBrief(game));
        yield return new("--verify-sway-response-only", () => VerifySwayResponse(game));
        yield return new("--verify-small-economy-only", () => VerifySmallEconomy(game));
        yield return new("--verify-war-continuation-only", () => VerifyWarContinuation(game), CheckAccess.Isolated);
        yield return new("--verify-peace-review-only", () => VerifyRequestedPeaceReview(game));
        yield return new("--verify-succession-brief-only", () => VerifySuccessionBrief(game));
        yield return new("--verify-era-choices-only", () => VerifyEraChoices(game));
        yield return new("--verify-region-touch-only", () => VerifyRegionTouch(game));
    }

    private IEnumerable<Probe> BeforeTourChecks(DealOrForceGame game, string[] args)
    {
        yield return new("--verify-three-matters-only", () => VerifyThreeMatters(game));
        yield return new("--verify-bench-only", () => VerifyBench(game))
            { Finish = VerificationFinish.Benchmark };
        yield return new("--verify-loading-recovery-only", () => VerifyLoadingRecovery(game), CheckAccess.Isolated);
        yield return new("--verify-observer-saved-world-only", () => VerifyObserverSavedWorld(game));
        yield return new("--verify-map-film-only", () => VerifyMapFilm(game));
        yield return new("--verify-map-selection-contention-only", () => VerifyMapSelectionContention(game));
        yield return new("--verify-placement-resources-only", () => VerifyPlacementResources(game));
        yield return new("--verify-campaign-topbar-only", () => VerifyCampaignTopBar(game));
        yield return new("--verify-menu-layering-only", () => VerifyMenuLayering(game));
        yield return new("--verify-world-ground-only", () => VerifyWorldGround(game));
        yield return new("--verify-army-horizon-only", () => VerifyArmyCounterHorizon(game));
        yield return new("--verify-region-selection-close-only", () => VerifyRegionSelectionClose(game));
        yield return new("--verify-recruitment-placement-only", async () => { await VerifyRecruitmentWorkbench(game); await VerifyRecruitmentPlacement(game); })
            { RenderingError = "recruitment/alliance verification uses a real rendered viewport", Drain = true };
        yield return new("--verify-alliance-review-only", async () => { await VerifyDiplomacyComfort(game); await VerifyAllianceProposalReview(game); })
            { RenderingError = "recruitment/alliance verification uses a real rendered viewport", Drain = true };
        yield return new("--verify-country-rankings-only", () => VerifyCountryRankings(game))
            { RenderingError = "country rankings verification uses a real rendered viewport", Drain = true };
        yield return new("--verify-river-continuity-only", () => VerifyRiverContinuity(game))
            { Drain = true };
        yield return new("--verify-tour-only", () => VerifyTour(game));
        yield return new("--verify-workshop-materials-only", () => VerifyWorkshopMaterials(game))
            { RenderingError = "workshop/material verification uses a real rendered viewport", Drain = true };
        yield return new("--verify-character-modding-only", () => VerifyCharacterPortraits(game))
            { Drain = true };
        yield return new("--verify-nuclear-alert-only", () => VerifyNuclearAlertLayout(game))
            { Drain = true };
        yield return new("--verify-construction-placement-only", () => VerifyConstructionPlacement(game))
            { Drain = true };
        yield return new("--verify-nuclear-target-only", () => VerifyNuclearTargetSelection(game))
            { Drain = true };
        yield return new("--verify-decision-documents-only", () => VerifyDecisionDocuments(game))
            { RenderingError = "decision readability requires a real rendered viewport", Drain = true };
        yield return new("--verify-scenario-peer", () => VerifyPeerChecks(game, args));
        yield return new("--verify-sea-badges-only", () => VerifySeaLiftBadges(game), CheckAccess.IsolatedDevelopment);
        yield return new("--verify-label-batch-only", () => VerifyCountryWords(game), CheckAccess.IsolatedDevelopment);
        yield return new("--verify-counter-flags-only", () => VerifyColdCounterFlags(game), CheckAccess.IsolatedDevelopment);
        yield return new("--verify-desktop-resume-only", () => VerifyDesktopResume(game), CheckAccess.IsolatedDevelopment);
        yield return new("--verify-safe-edges-only", () => VerifySafeEdges(game), CheckAccess.IsolatedDevelopment);
        yield return new("--verify-army-counter-scale-only", () => VerifyArmyCounterScale(game));
        yield return new("--verify-counter-dials-only", () => VerifyCounterDials(game), CheckAccess.IsolatedDevelopment);
    }

    private IEnumerable<Probe> AfterMapChecks(DealOrForceGame game, string[] args)
    {
        yield return new("--verify-player-feedback-only", () => VerifyPlayerFeedback(game))
            { RenderingError = "player feedback verification uses a real GPU viewport" };
        yield return new("--verify-map-render-only", () => VerifyRenderedMap(args, game));
        yield return new("--verify-release-0530-only", () => VerifyColdWorkshopReturn(game, args));
        yield return new("--verify-campaign-exit-only", () => { VerifyCampaignApplicationExit(game); return Task.CompletedTask; }, CheckAccess.Development)
            { Finish = VerificationFinish.OwnExit };
    }

    private IEnumerable<Probe> CampaignChecks(DealOrForceGame game, string[] args)
    {
        yield return new("--verify-political-appointments-only", () => VerifyPoliticalAppointments(game));
        yield return new("--verify-campaign-alerts-only", () => VerifyCampaignAlerts(game));
        yield return new("--verify-negotiation-workspace-only", async () =>
        {
            await VerifyNegotiationWorkspace(game);
            await VerifyPeaceBeneficiary(game);
            await VerifyDeskSelectionClearance(game);
            await VerifyAtheistChoice(game);
        }, CheckAccess.Development);
        yield return new("--verify-diplomatic-participation-only", () => VerifyDiplomaticParticipation(game), CheckAccess.Development);
        yield return new("--verify-secession-response-only", () => VerifySecessionResponse(game), CheckAccess.Development);
        yield return new("--verify-government-supply-only", () => VerifyGovernmentSupply(game), CheckAccess.Development);
        yield return new("--verify-isolated-depot-only", () => VerifyIsolatedDepot(game), CheckAccess.Development);
        yield return new("--verify-equipment-replenishment-only", () => VerifyEquipmentReplenishment(game), CheckAccess.Development);
        yield return new("--verify-battle-orders-only", () => VerifyBattleOrderSafety(game), CheckAccess.Development);
        yield return new("--verify-pocket-resistance-only", () => VerifyPocketResistance(game), CheckAccess.Development);
        yield return new("--verify-military-access-only", () => VerifyMilitaryAccess(game), CheckAccess.Development);
        yield return new("--verify-paused-doctrines-only", () => VerifyPausedDoctrines(game));
        yield return new("--verify-campaign-identity-only", () => VerifyCampaignIdentity(game), CheckAccess.Development);
        yield return new("--verify-research-route-only", () => VerifyResearchRoute(game), CheckAccess.Development);
        yield return new("--verify-enemy-readiness-only", () => VerifyEnemyReadiness(game), CheckAccess.Development);
        if (VerificationArgument(args, "--verify-late-save") is { } slot)
            yield return new("--verify-late-save", () => VerifyLateSaveStability(game, slot, VerificationSoakDays(args)), CheckAccess.Development);
        yield return new("--verify-counter-textures-only", () => { VerifyCounterTextureLifetime(game); return Task.CompletedTask; })
            { Finish = args.Contains("--verify-partial-withdrawal-only") ? VerificationFinish.Continue : VerificationFinish.Report };
        yield return new("--verify-peace-beneficiary-only", async () =>
        {
            await VerifyPeaceBeneficiary(game);
            if (args.Contains("--verify-benelux-motto")) await VerifyBeneluxMotto(game);
            if (args.Contains("--verify-capital-loss")) await VerifyCapitalLoss(game);
        });
        yield return new("--verify-benelux-motto", () => VerifyBeneluxMotto(game));
        yield return new("--verify-capital-loss", () => VerifyCapitalLoss(game));
        yield return new("--verify-partial-withdrawal-only", () => VerifyPartialWithdrawal(game));
        foreach (var probe in CampaignPresentationChecks(game)) yield return probe;
    }

    private IEnumerable<Probe> CampaignPresentationChecks(DealOrForceGame game)
    {
        yield return new("--verify-portraits-front-only", async () =>
        {
            await VerifyPoliticalAppointments(game);
            VerifyLeaderPhotoFormats();
            await VerifyFrontOverlay(game);
        });
        yield return new("--verify-institutions-only", async () =>
        {
            await VerifyPoliticalAppointments(game);
            VerifyLeaderPhotoFormats();
            await VerifyInstitutions(game);
        });
        yield return new("--verify-country-dossier-only", () => VerifyCountryDossier(game));
        yield return new("--verify-stability-outlook-only", () => VerifyStabilityOutlook(game), CheckAccess.Development);
        yield return new("--verify-soundtrack-player-only", () => VerifySoundtrackPlayer(game), CheckAccess.Development);
        yield return new("--verify-player-comfort-only", async () =>
        {
            await VerifyMapLayerGuide(game);
            await VerifyEnemyReadiness(game);
            await VerifySoundtrackPlayer(game);
        }, CheckAccess.Development);
        yield return new("--verify-map-layer-guide-only", () => VerifyMapLayerGuide(game), CheckAccess.Development);
        yield return new("--verify-cartography-only", () => VerifyCartography(game), CheckAccess.Development);
        yield return new("--verify-yaml-workbench-only", () => VerifyYamlWorkbench(game), CheckAccess.Development);
        yield return new("--verify-visual-continuity-only", () => VerifyVisualContinuity(game), CheckAccess.Development);
        yield return new("--verify-support-anchors-only", () => VerifySupportProvinceAnchors(game), CheckAccess.Development);
        yield return new("--verify-occupation-map-only", () => VerifyOccupationMap(game));
        yield return new("--verify-cabinet-sound-only", () => VerifyCabinetSound(game), CheckAccess.Development)
            { ProfileError = "Mix checks require isolated settings." };
        yield return new("--verify-audio-focus-only", () => VerifyAudioFocus(game));
        yield return new("--verify-policy-workspace-only", () => VerifyPolicyWorkspace(game), CheckAccess.Development);
        yield return new("--verify-policy-programmes-only", () => VerifyPolicyProgrammes(game));
        yield return new("--verify-decision-resources-only", () => VerifyDecisionResources(game));
        yield return new("--verify-hud-only", () => VerifyHudText(game));
        yield return new("--verify-war-score-scale-only", () => VerifyWarScoreScale(game));
        yield return new("--verify-diplomacy-only", () => VerifyDiplomacyLayout(game));
        yield return new("--verify-army-activity-only", () => VerifyArmyActivity(game));
        yield return new("--verify-movement-only", async () =>
        {
            VerifyCivilWarBanners(game);
            await VerifyMovementDiplomacy(game);
        });
    }

    private async Task VerifyPeerChecks(DealOrForceGame game, string[] args)
    {
        await VerifyScenarioPeer(game, args);
        if (!args.Contains("--verify-development")) return;
        if (args.Contains("--verify-network-recovery"))
            await VerifyNetworkRecoveryPeer(game, args);
        if (args.Contains("--verify-network-catchup"))
            await VerifyNetworkCatchUpPeer(game, args);
        if (HasIsolatedDocuments && args.Contains("--verify-network-diplomacy"))
            await VerifyCabinetPeer(game, args);
    }

    private async Task VerifyRenderedMap(string[] args, DealOrForceGame game)
    {
        if (args.Contains("--verify-map-styles")) await VerifyMapStyles(game);
        Check(DisplayServer.GetName() != "headless", "map-render verification requires a real GPU viewport");
    }

    private async Task VerifyColdWorkshopReturn(DealOrForceGame game, string[] args)
    {
        var tree = GetTree();
        await VerifyRelease0530(game, args);
        game.Call("OpenScenarioLibrary");
        await Wait(.15);
        using (var escape = new InputEventKey { Pressed = true, Keycode = Key.Escape }) game._Input(escape);
        await Wait(.3);
        Check(tree.CurrentScene is MainMenuScene, "workshop Escape returns to the main menu without using a detached viewport");
        await Capture("workshop-escape-main-menu");
    }

    private static int VerificationSoakDays(string[] args) =>
        int.TryParse(VerificationArgument(args, "--verify-late-save-days"), out var days)
            ? Math.Clamp(days, 1, 365) : 30;
}
