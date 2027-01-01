// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // One fresh isolated export per device. The existing review flag owns the profile guard.
    private static bool SeparateLandRequested(string[] args) =>
        args.Contains("--verify-peace-review-only") && args.Contains("--verify-separate-land");

    private static void PrepareSeparateLandVerification(string[] args)
    {
        if (!SeparateLandRequested(args)) return;
        SettingsCatalog.Store("map_pack", MapCatalog.StandardId);
        SettingsCatalog.Store("fresh_world_each_game", false);
    }

    private Task VerifyRequestedPeaceReview(DealOrForceGame game) =>
        SeparateLandRequested(OS.GetCmdlineUserArgs()) ? VerifySeparateLand(game) : VerifyPeaceReview(game);

    private sealed record LandReview(DealOrForceGame Game, StrategicWar War, Vector2I Pixels)
    {
        internal Campaign World => Game.VerificationWorld;
        internal bool Phone => Platform.GodotPlatformBridge.EmulatedPhone;

        internal T ControlNamed<T>(string id) where T : Control =>
            Game.FindChild(id, true, false) as T ?? throw new InvalidOperationException("Missing " + id);
    }

    private void RequireLandWorld(Campaign c)
    {
        if (_captureDirectory.Length == 0 || DisplayServer.GetName() == "headless")
            throw new InvalidOperationException("Separate land review requires rendering and --verify-build-output.");
        if (c is not { ScenarioId: "2024", MapId: "world_standard_2024", ProvinceMap.ProvinceCount: 34138 })
            throw new InvalidOperationException("The land control needs the standard 2024 world.");
    }

    private async Task VerifySeparateLand(DealOrForceGame game)
    {
        var c = game.VerificationWorld;
        RequireLandWorld(c);
        game.VerificationPause();
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        var pixels = await ConfigureLandReview(game);
        var war = game.CommitImmediateCampaignWrite<StrategicWar>(SeedLandReview, wakeGlobe: true);
        game.VerificationSelectPlayerCountry();
        await Wait(.4);
        var review = new LandReview(game, war, pixels);
        var before = CampaignFingerprint.Of(c);
        var random = c.Random.State;
        await ReviewOccupiedAlly(review, c.NationByTag("KRG"), 10);
        await ReviewOccupiedAlly(review, c.NationByTag("IRN"), 148);
        await CheckOrdinaryLandReview(review);
        Check(before == CampaignFingerprint.Of(c) && random == c.Random.State,
            "previews preserve campaign authority and random state");
        Check(!war.Ended && war.SeparatePeaces.Count == 0 && war.PendingOffer is null,
            "choosing territory neither submits nor signs a settlement");
    }

    private async Task CheckOrdinaryLandReview(LandReview review)
    {
        review.Game.VerificationOpenPeace(review.War);
        await Wait(.2);
        Check(!review.ControlNamed<Label>("PeaceLandBudget").IsVisibleInTree() &&
            !review.ControlNamed<Button>("ConferenceSelectAffordablePart").IsVisibleInTree(),
            "ordinary peace hides the separate limit and the picker");
        review.Game.VerificationCloseFrontier();
    }

    private async Task<Vector2I> ConfigureLandReview(DealOrForceGame game)
    {
        await ConfigureVerificationWindow();
        bool phone = Platform.GodotPlatformBridge.EmulatedPhone;
        var pixels = phone ? new Vector2I(1280, 720) : new Vector2I(1920, 1080);
        Loc.Language = phone ? "russian" : "english";
        string shell = OS.GetEnvironment("DOF_ORDER_SHELL") == "classic" ? "classic" : "new";
        game.ApplySettingChoice("ui_shell", shell);
        game.Call("RefreshLocalisedText");
        await Wait(.4);
        var root = GetTree().Root;
        Check(root.Size == pixels && Platform.PlatformProfile.Current?.IsTouchPrimary == phone,
            $"land review {Loc.Language} {shell} {pixels} touch={phone}");
        if (phone) Check(root.ContentScaleSize == pixels, "touch preview uses a 1280 by 720 canvas");
        return pixels;
    }

    private static StrategicWar SeedLandReview(Campaign c)
    {
        c.FinishStep();
        var winner = c.NationByTag("DEU");
        c.ConfigureSinglePlayer(winner.Id);
        c.IsPaused = true;
        c.Wars.Clear();
        c.Battles.Clear();
        c.Defines.SeparatePeaceEnabled = true;
        c.Defines.ForcePeaceOnTotalOccupationOrFullScore = true;
        c.Defines.PeaceWholeRegions = true;
        var war = new StrategicWar { Id = 882696, AttackerId = winner.Id, DefenderId = c.NationByTag("FRA").Id,
            StartedDay = c.ElapsedDays - 400, WarScore = 43 };
        foreach (var tag in new[] { "KRG", "IRN" })
        {
            var member = c.NationByTag(tag) ?? throw new InvalidOperationException("Missing " + tag);
            war.DefenderAllies.Add(member.Id);
            foreach (int p in Reintegration.Everything(c, member))
            {
                war.OriginalController[p] = c.ProvinceController[p];
                c.SetProvinceController(p, (ushort)winner.MapIndex);
                c.ProvinceOccupation[p] = 1f;
            }
        }
        c.Wars.Add(war);
        c.MarkWarsChanged();
        foreach (int id in war.Side(false)) CampaignDiplomacy.Get(c, winner.Id, id).Stance = DiplomaticStance.AtWar;
        return war;
    }

    private async Task ReviewOccupiedAlly(LandReview review, Nation member, int points)
    {
        var game = review.Game;
        game.VerificationContinuityView(false, member.CapitalLatitude, member.CapitalLongitude, 5.4f);
        game.VerificationOpenSeparateLand(review.War, member.Id);
        await Wait(.35);
        var body = review.ControlNamed<ScrollContainer>("PeaceBodyScroll");
        body.EnsureControlVisible(review.ControlNamed<Button>("ConferenceClaimHeld"));
        await Wait(.2);
        try
        {
            if (!await PressDispatch(game, "ConferenceClaimHeld", review.Phone)) return;
            game.VerificationPeaceTerm("truce").EmitSignal(BaseButton.SignalName.Pressed);
            body.ScrollVertical = 0;
            await Wait(.35);
            var paper = game.VerificationPeaceDraft;
            var all = Reintegration.Everything(review.World, member);
            Check(paper.Provinces.SetEquals(all) && paper.LongTruce, member.Tag + " full hand-written claim is retained");
            await CheckLandScreen(review, member, points, points > 100 ? "before" : "small");
            if (points > 100) await ApplyLandPicker(review, member);
        }
        finally { game.VerificationCloseFrontier(); }
    }

    private async Task ApplyLandPicker(LandReview review, Nation member)
    {
        var game = review.Game;
        var paper = game.VerificationPeaceDraft;
        var full = paper.Provinces.ToHashSet();
        var expected = SeparatePeace.AffordablePart(review.World, review.War, paper);
        Check(paper.Provinces.SetEquals(full), "previewing the counterproposal changes nothing");
        if (!await PressDispatch(game, "ConferenceSelectAffordablePart", review.Phone)) return;
        await Wait(.25);
        var part = game.VerificationPeaceDraft;
        Check(part.Provinces.IsProperSubsetOf(full) && part.Provinces.SetEquals(expected.Provinces) &&
            paper.Provinces.SetEquals(full), "explicit input applies only the expected connected share");
        Check(part.LongTruce && part.BeneficiaryId == paper.BeneficiaryId && !part.HasOffers,
            "the selected truce and recipient survive the edit");
        await CheckLandScreen(review, member, 100, "after");
    }

    private async Task CheckLandScreen(LandReview review, Nation member, int expected, string stage)
    {
        var game = review.Game;
        var c = review.World;
        var paper = game.VerificationPeaceDraft;
        var signed = SeparatePeace.Round(c, review.War, paper);
        var quote = SeparatePeace.Quote(c, review.War, signed);
        var name = $"separate-land-{Loc.Language}-{review.Pixels.X}-{stage}";
        Check(quote.TotalOccupationRule && quote.LandLimit == 100 && quote.LandPoints == expected,
            $"{name} {member.Tag} {quote.LandPoints}/100, {signed.Provinces.Count} provinces");
        CheckLandReading(review, quote);
        CheckLandReply(review, member, expected);
        CheckLandFooter(review, expected > 100);
        var ground = Reintegration.Everything(c, member);
        Check(ground.All(p => game.VerificationGlobe.VerificationPeaceOwnerAt(p) ==
            (signed.Provinces.Contains(p) ? c.Player.MapIndex : 0)), name + " actual map tint matches the signed border");
        await CaptureAtSize(name, review.Pixels);
    }

    private void CheckLandReading(LandReview review, SeparatePeace.SettlementQuote quote)
    {
        int points = quote.LandPoints;
        var title = Loc.Format("peace.separate.land_taking", points, 100,
            Loc.Format(points > 100 ? "peace.separate.land_over" : "peace.separate.land_left", Math.Abs(100 - points)));
        var size = Loc.Format("peace.separate.land_size", quote.LandKm2.ToString("#,0.##", Loc.InterfaceCulture),
            quote.LandPeople.ToString("N0", Loc.InterfaceCulture));
        var text = review.ControlNamed<Label>("PeaceLandBudget").Text;
        Check(text == title + "\n" + size && !text.Contains("peace.separate."), "live land budget " + title);
    }

    private void CheckLandReply(LandReview review, Nation member, int points)
    {
        var over = points > 100;
        var verdict = review.ControlNamed<Label>("PeaceSigningStatus").Text;
        var propose = review.ControlNamed<Button>("ConferencePropose");
        var reason = over ? Loc.Format("peace.separate.land_limit", points, 100) : "";
        var response = over ? reason : Loc.Format("{0} will sign this.", member.DisplayName);
        Check(!member.IsHuman && verdict == response && propose.Disabled == over,
            "AI verdict and submission agree: " + verdict);
        Check(SeparatePeace.BlockReason(review.World, review.War, review.Game.VerificationPeaceDraft) == reason,
            "signature gate agrees with the screen");
    }

    private void CheckLandFooter(LandReview review, bool over)
    {
        var part = review.ControlNamed<Button>("ConferenceSelectAffordablePart");
        Check(part.IsVisibleInTree() == over && part.Text == Loc.Get("peace.separate.choose_part"),
            "localized picker exists only above the cap");
        var scroll = review.ControlNamed<ScrollContainer>("PeaceBodyScroll");
        var frame = review.Game.GetViewportRect().Grow(1);
        foreach (var id in new[] { "PeaceLandBudget", "PeaceSigningStatus", "ConferencePropose" })
        {
            var control = review.ControlNamed<Control>(id);
            Check(control.IsVisibleInTree() && !scroll.IsAncestorOf(control) && frame.Encloses(control.GetGlobalRect()),
                "visible outside the scrolling pages: " + id);
        }
        if (over) Check(frame.Encloses(part.GetGlobalRect()) && !scroll.IsAncestorOf(part), "picker fits beside the verdict");
    }
}

public partial class DealOrForceGame
{
    internal void VerificationOpenSeparateLand(StrategicWar war, int memberId) => OpenPeaceConference(war, memberId);
}
