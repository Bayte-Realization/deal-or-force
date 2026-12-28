// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-scenario-menu-only --verify-court --verify-court-continuity
    // Dedicated 1619 verification session. Never read or replace a player's save.
    private static readonly (string Tag, string Court, string Republic)[] CrownPictures =
    {
        ("FRA", "flag_fra_absolute_monarchy", "flag_fra"),
        ("ESP", "flag_esp_traditionalism", "flag_esp_republic_1854"),
        ("RUS", "flag_rus_court_1619", "flag_rus"),
        ("QXM", "flag_prt_court_1619", "flag_prt")
    };

    private static void BindCrownFixture()
    {
        using var doc = JsonDocument.Parse("""
            {"flag_designs":{},"opening_banners":{
                "flag_qxm_1619":{"art":"flag_prt_court_1619"},
                "flag_qxm_1854":{"art":"flag_prt"},
                "flag_qxm_style_republic":{"art":"flag_prt"}}}
            """);
        FlagDesignCatalog.Merge(doc.RootElement);
    }

    private void CrownTransition(DealOrForceGame game, string phase)
    {
        var world = game.VerificationWorld;
        world.AccessGate.EnterWrite();
        try
        {
            world.FinishStep();
            world.IsPaused = true;
            if (phase == "opening")
            {
                var slot = world.NationByTag("PRT");
                slot.Tag = slot.Iso = "QXM";
                slot.CustomFlag = "";
                foreach (var region in world.States.Where(s => s.NationMapIndex == slot.MapIndex)) region.NationId = slot.Tag;
                if (world.ScenarioTerritories.Remove("PRT", out var home)) world.ScenarioTerritories[slot.Tag] = home;
                world.InvalidateStateIndex();
                BindCrownFixture();
                CountryNames.Remember(world);
                StateEvolution.Tick(world);
                world.HistoricalEra = LateModernEra.Restore(world, new EraClock(3, 0, 0, 0, 0));
            }
            else foreach (var (tag, court, republic) in CrownPictures)
            {
                var n = world.NationByTag(tag);
                if (phase == "provisional")
                {
                    var chance = world.Defines.RevolutionCivilWarChance;
                    world.Defines.RevolutionCivilWarChance = 0;
                    try { StateFailure.Revolution(world, n); }
                    finally { world.Defines.RevolutionCivilWarChance = chance; }
                    Check(n.Government == "provisional_government" && n.LastRevolutionDay == world.ElapsedDays &&
                          FlagCatalog.Resolve(world, n) == republic, $"A06 {tag} interim government after revolution");
                    continue;
                }
                var govt = phase switch
                {
                    "charter" => "constitutional_monarchy",
                    "republic" => "parliamentary_republic",
                    _ => n.StartGovernment
                };
                var ideology = phase == "republic" ? "liberalism" : n.StartIdeology;
                var forecast = FlagCatalog.ResolvePreview(world, n, govt, ideology);
                var cause = phase == "republic" ? RegimeCause.ConstituentElection : RegimeCause.Reform;
                var error = PoliticsCore.SetRegime(world, n, govt, ideology, cause);
                Check(error.Length == 0 && forecast == (phase == "republic" ? republic : court) &&
                    FlagCatalog.Resolve(world, n) == forecast, $"A06 {phase} {tag} preview={forecast} {error}");
            }
            StateEvolution.Tick(world);
            world.MarkStrategicChange();
        }
        finally { world.AccessGate.ExitWrite(); }
        game.Call("Refresh");
    }

    private async Task PaintCrownMarkers(Campaign world, GlobePresentation plates, string phase)
    {
        var nations = CrownPictures.Select(row => world.NationByTag(row.Tag)).ToArray();
        var templates = UnitTypeCatalog.All.Select(unit => unit.Id).Take(nations.Length).ToArray();
        // Keep one set of stationary markers alive across both loads. The normal
        // live and snapshot paint paths run even if a country's armies are fogged.
        var settled = await WaitForCounterArt(() => plates.VerificationAssignCards(world, nations, templates));
        Check(settled && plates.VerificationAllCounterCards() && plates.VerificationCardPixels(templates),
            "A06 live, snapshot and compact army cards match their flag art " + phase);
        foreach (var n in nations)
        {
            var id = plates.VerificationFlagId(n.Tag);
            Check(id != 0 && id == DealOrForceGame.FlagTextureFor(n.Tag)?.GetInstanceId(),
                $"A06 {phase} stationary army flag {n.Tag}");
        }
    }

    private async Task CheckCrownArt(DealOrForceGame game, GlobePresentation plates, string phase, bool republic)
    {
        var world = game.VerificationWorld;
        var player = world.Player;
        game.VerificationContinuityView(false, player.CapitalLatitude, player.CapitalLongitude, 5.4f);
        await Wait(.5);
        await PaintCrownMarkers(world, plates, phase);
        await CaptureCourtHud(game, "a06-court-" + phase, republic ? "flag_rus" : "flag_rus_court_1619");
        foreach (var (tag, court, republican) in CrownPictures)
        {
            var n = world.NationByTag(tag);
            var expected = republic ? republican : court;
            var texture = DealOrForceGame.FlagTextureFor(tag);
            var id = texture?.GetInstanceId() ?? 0;
            Check(id != 0 && plates.VerificationFlagId(tag) == id && DealOrForceGame.FlagSpriteFor(tag) == expected &&
                  FlagCatalog.Resolve(world, n) == expected, $"A06 {phase} {tag} army flag {expected}");
            game.VerificationIdentityPanel(n);
            await Wait(.36);
            var host = game.IsNewShellActive ? game.FindChild("ShellDossierEmblem", true, false) : game.VerificationClassicCountryFlag;
            bool mapOk = host?.FindChildren("*", "TextureRect", true, false).OfType<TextureRect>()
                .Any(r => CourtFlagShown(r, texture)) == true;
            Check(mapOk, $"A06 {phase} {tag} map card {expected}");
            if (tag == "FRA") await Capture("a06-map-" + phase);
            if (game.IsNewShellActive) game.CloseNewShellWorkPanel(false);
            else game.Call("CloseMapSelection");
            game.VerificationCrownDiplomacy(n);
            await Wait(.38);
            var dipOk = CourtFlagShown(game.VerificationDiplomacyFlag?.GetChildOrNull<TextureRect>(0), texture);
            Check(dipOk, $"A06 {phase} {tag} diplomacy {expected}");
            if (tag == "FRA") await Capture("a06-diplomacy-" + phase);
            game.Call("CloseDiplomacyScreen");
            GD.Print($"A06_ART {phase} {tag} sprite={expected} map={mapOk} diplomacy={dipOk} army={plates.VerificationFlagId(tag)} expected={id}");
        }
    }

    private async Task ReloadCrown(DealOrForceGame game, GlobePresentation plates, string slot, string opposite)
    {
        var world = game.VerificationWorld;
        await game.VerificationSaveToSlot(slot);
        if (SaveSystem.List(DealOrForceGame.ResolveSaveRoot()).FirstOrDefault()?.Slot != slot)
            throw new InvalidOperationException("A06 save was not written: " + slot);
        // Put the opposite flag on screen before Continue. Equal tags and unit
        // IDs must not cause the previous country's artwork to survive a load.
        var previous = DealOrForceGame.FlagSpriteFor("FRA");
        CrownTransition(game, opposite);
        await Wait(.5);
        await PaintCrownMarkers(world, plates, "before-" + slot);
        Check(previous != DealOrForceGame.FlagSpriteFor("FRA"), "counterfactual court visible before Continue");
        game.VerificationContinueLatestSave();
        var end = Time.GetTicksMsec() + 180_000;
        while (Time.GetTicksMsec() < end && (ReferenceEquals(world, game.VerificationWorld) || game.VerificationLoading))
            await Wait(.15);
        if (ReferenceEquals(world, game.VerificationWorld) || game.VerificationLoading)
            throw new InvalidOperationException("A06 Continue did not replace the campaign");
        game.VerificationPause();
        BindCrownFixture();
        game.Call("Refresh");
        await Wait(.5);
    }

    private async Task VerifyCrownContinuity(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("A06 needs isolated documents.");
        game.VerificationPause();
        CloseTourScreens(game);
        var plates = new GlobePresentation();
        try
        {
            CrownTransition(game, "opening");
            int day = game.VerificationWorld.ElapsedDays;
            CrownTransition(game, "charter");
            await CheckCrownArt(game, plates, "charter", false);
            CrownTransition(game, "repeal");
            CrownTransition(game, "provisional");
            await CheckCrownArt(game, plates, "provisional", true);
            CrownTransition(game, "republic");
            await CheckCrownArt(game, plates, "republic", true);
            await ReloadCrown(game, plates, "verify_a06_republic", "restoration");
            await CheckCrownArt(game, plates, "republic-reloaded", true);
            CrownTransition(game, "restoration");
            await CheckCrownArt(game, plates, "restoration", false);
            await ReloadCrown(game, plates, "verify_a06_restoration", "republic");
            await CheckCrownArt(game, plates, "restoration-reloaded", false);
            Check(game.VerificationWorld.ElapsedDays == day, "A06 all political changes on the same paused day");
        }
        finally { plates.Free(); }
    }
}

public partial class DealOrForceGame
{
    internal void VerificationCrownDiplomacy(Nation n) => OpenDiplomacyScreenFor(n);
}
