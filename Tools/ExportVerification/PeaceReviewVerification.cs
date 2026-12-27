// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyPeaceReview(DealOrForceGame game)
    {
        await ConfigureVerificationWindow();
        game.VerificationPause();
        game.VerificationOrderObserver(false);
        var c = game.VerificationWorld;
        var own = c.NationByTag("ROU");
        var other = c.NationByTag("UKR");
        var region = c.States.Single(s => s.Id == "ua_51");
        var ground = PeaceConference.ProvincesOfState(c.ProvinceMap, region.MapIndex);
        var war = new StrategicWar
        {
            Id = 882695, AttackerId = own.Id, DefenderId = other.Id, WarScore = 100,
            StartedDay = c.ElapsedDays - 1000, ClaimedStateMapIndex = region.MapIndex
        };
        Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") == "russian" ? "russian" : "english";
        SettingsCatalog.Store("ui_shell", System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") == "classic"
            ? "classic" : "new");
        game.Call("ApplySetting", "ui_shell");
        game.Call("RefreshLocalisedText");
        game.CommitImmediateCampaignWrite(world =>
        {
            world.FinishStep();
            world.ConfigureSinglePlayer(own.Id);
            world.Wars.Clear();
            world.Battles.Clear();
            world.Wars.Add(war);
            world.MarkWarsChanged();
            world.Defines.PeaceWholeRegions = true;
            foreach (var p in ground)
            {
                war.OriginalController[p] = (ushort)other.MapIndex;
                world.SetProvinceController(p, (ushort)own.MapIndex);
                world.ProvinceOccupation[p] = 0f;
            }
        }, wakeGlobe: true);
        game.VerificationSelectPlayerCountry();
        game.VerificationContinuityView(false, 46.5f, 30.7f, 6f);
        CloseTourScreens(game);
        await Wait(.3);
        game.Call("OpenWarLedger");
        game.Call("ShowWarLedgerDetail", war.Id);
        await Wait(.4);
        var scroll = game.FindChild("WarLedgerDetailScroll", true, false) as ScrollContainer;
        var button = game.FindChild("PeaceReviewEnforceDemands", true, false) as Button;
        Check(scroll is not null && button?.IsVisibleInTree() == true && !button.Disabled,
            "the occupied land action opens a forecast");
        if (button is null || scroll is null) return;
        scroll.ScrollVertical = 100000;
        await Wait(.25);
        Check(scroll.GetGlobalRect().Grow(1).Encloses(button.GetGlobalRect()),
            "the last row of settlement actions is reachable");
        await Capture("peace-review-choices");
        var annex = game.FindChild("WarQuickAnnex", true, false) as Button;
        var originalLand = c.ProvinceMap.ProvinceToNation.ToArray();
        annex?.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.25);
        Check(game.VerificationPeaceDraft is { } draft && draft.Provinces.Count >= ground.Count &&
            ground.All(draft.Provinces.Contains) && !war.Ended && originalLand.SequenceEqual(c.ProvinceMap.ProvinceToNation),
            "annexation opens a populated draft without signing or resolving a different peace");
        game.VerificationCloseFrontier();
        await Wait(.35);
        button = game.FindChild("PeaceReviewEnforceDemands", true, false) as Button;
        Check(button?.IsVisibleInTree() == true && !war.Ended, "closing annexation returns to the same war");
        if (button is null) return;
        var before = CampaignFingerprint.Of(c);
        button.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.35);
        var body = game.FindChild("PeaceOfferTerms", true, false) as Label;
        var strip = game.FindChild("PeaceForecast", true, false) as Control;
        var confirm = game.VerificationPeaceAccept;
        var cancel = confirm.GetParent().GetChildren().OfType<Button>().Last();
        var amount = game.FindChild("PeaceMetricValue2", true, false) as Label;
        var controls = game.FindChild("PeaceOfferScroll", true, false) as ScrollContainer;
        var deadline = game.FindChild("PeaceReviewStatus", true, false) as Label;
        Check(strip?.IsVisibleInTree() == true && amount?.Text == "0" && body is not null &&
            body.Text.Contains(region.DisplayName) && body.Text.Contains(Loc.Get("peace.review.no_titles")) &&
            body.Text.Contains(Loc.Format("peace.review.unsecured", ground.Count, c.Defines.OccupationSecureThreshold)),
            "securing no land visibly returns Odesa");
        if (strip is null || amount is null || body is null || controls is null) return;
        Check(body.Text.Split('\n')[0].Contains(region.DisplayName) && body.Size.Y <= controls.Size.Y + 1,
            "a single forecast shows the region and its outcome without scrolling");
        Check(!war.Ended && CampaignFingerprint.Of(c) == before && !confirm.Disabled &&
            cancel.HasFocus() && !body.Text.Contains("peace.review."), "reading cannot sign a peace");
        var frame = game.GetViewportRect().Grow(2);
        foreach (var item in new Control[] { strip, confirm, cancel, controls })
            Check(frame.Encloses(item.GetGlobalRect()) && item.Size.Y >= 42, "peace forecast fits " + item.Name);
        Check(!controls.GetGlobalRect().Intersects(cancel.GetGlobalRect()) &&
            !strip.GetGlobalRect().Intersects(controls.GetGlobalRect()), "fixed actions clear the scroll area");
        await Capture("peace-review-return");
        cancel.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.2);
        Check(!strip.IsVisibleInTree() && !war.Ended && CampaignFingerprint.Of(c) == before &&
            button.IsVisibleInTree(), "Back leaves the war, controls and province titles intact");
        button.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.15);
        game.CommitImmediateCampaignWrite(world => world.ProvinceOccupation[ground[0]] = 1f, refreshHud: false);
        confirm.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.3);
        Check(!war.Ended && amount.Text == ground.Count.ToString() &&
            deadline?.Text == Loc.Get("peace.review.changed") && !confirm.Disabled &&
            ground.All(p => c.ProvinceMap.ProvinceToNation[p] == other.MapIndex &&
                game.VerificationGlobe.VerificationPeaceOwnerAt(p) == own.MapIndex),
            "a stale signature shows the new full-region award and waits");
        await Capture("peace-review-award");
        confirm.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.3);
        Check(war.Ended && war.WinnerId == own.Id && war.AnnexedProvinces == ground.Count &&
            ground.All(p => c.ProvinceMap.ProvinceToNation[p] == own.MapIndex &&
                c.ProvinceController[p] == own.MapIndex) && !strip.IsVisibleInTree(),
            "a second confirmation signs exactly the award on the screen");
    }
}
