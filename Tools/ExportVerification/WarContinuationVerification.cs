// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // Isolated, paused display fixture. Never resolve a proposal or save the altered world.
    private async Task VerifyWarContinuation(DealOrForceGame game)
    {
        await ConfigureVerificationWindow();
        game.VerificationPause();
        game.VerificationOrderObserver(false);
        Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") == "russian" ? "russian" : "english";
        SettingsCatalog.Store("ui_shell", System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") == "classic"
            ? "classic" : "new");
        game.Call("ApplySetting", "ui_shell");
        game.Call("RefreshLocalisedText");
        foreach (var key in new[] { "title", "forces", "owned", "arms", "return", "wait", "deadline", "options", "offer" })
            Check(Loc.Has("war.continue." + key), "war continuation caption " + key + " is installed");
        var world = game.VerificationWorld;
        var own = world.NationByTag("ISL");
        var other = world.NationByTag("IRL");
        var war = new StrategicWar { Id = 882709, AttackerId = other.Id, DefenderId = own.Id,
            StartedDay = world.ElapsedDays - 950, WarScore = 41 };
        var map = world.ProvinceMap;
        var land = Enumerable.Range(1, map.ProvinceCount).Where(p => map.ProvinceToNation[p] == own.MapIndex &&
            !map.IsWater(p)).ToArray();
        game.CommitImmediateCampaignWrite(c =>
        {
            c.FinishStep();
            c.ConfigureSinglePlayer(own.Id);
            c.AddHumanSeat(other.Id);
            c.Wars.Clear();
            c.Battles.Clear();
            c.Armies.RemoveAll(a => a.NationId == own.Id);
            c.Wars.Add(war);
            c.MarkWarsChanged();
            foreach (var p in land)
            {
                war.OriginalController[p] = (ushort)own.MapIndex;
                c.SetProvinceController(p, (ushort)other.MapIndex);
            }
            own.FightersGoneToGround.Clear();
            own.FightersGoneToGround[map.ProvinceToState[land[0]]] = 26042;
            other.FightersGoneToGround[map.ProvinceToState[land[0]]] = 73191;
            c.Defines.GuerrillaGoToGroundEnabled = true;
            c.Defines.GuerrillaReformWeeklyChance = .35f;
        }, wakeGlobe: true);
        game.VerificationSelectPlayerCountry();
        CloseTourScreens(game);
        await Wait(.25);
        game.Call("OpenWarLedger");
        game.Call("ShowWarLedgerDetail", war.Id);
        await Wait(.4);
        T Find<T>(string name) where T : Control => game.FindChild(name, true, false) as T
            ?? throw new InvalidOperationException("Missing war desk control " + name);
        var scroll = Find<ScrollContainer>("WarLedgerDetailScroll");
        var action = Find<Button>("WarContinuationAction");
        var before = CampaignFingerprint.Of(world);
        Check(action.Text == Loc.Get("war.continue.options"), "before an offer, direct access to peace choices");
        action.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.25);
        Check(scroll.GetGlobalRect().Grow(1).Encloses(Find<Button>("PeaceReviewWhitePeace").GetGlobalRect()) &&
            CampaignFingerprint.Of(world) == before && !war.Ended, "peace choices reached without sending or signing anything");
        scroll.ScrollVertical = 0;
        game.CommitImmediateCampaignWrite(c =>
        {
            if (!own.IsHuman || !PeaceOffers.Put(c, war, other, own, PeaceTerms.WhitePeace))
                throw new InvalidOperationException("Could not deliver the test letter to the occupied human seat.");
        }, wakeGlobe: false);
        game.Call("RefreshWarLedger");
        await Wait(.3);
        var forces = Find<Label>("WarContinuationForces");
        var reason = Find<Label>("WarContinuationReason");
        action = Find<Button>("WarContinuationAction");
        Check(forces.Text == Loc.Format("war.continue.forces", 0, Fmt.PeopleExact(26042), Fmt.Percent(own.WarSupport)) &&
            !forces.Text.Contains(Fmt.PeopleExact(73191)), "only fighters belonging to this seat appear");
        Check(reason.Text.Contains(Loc.Format("war.continue.owned", land.Length)) &&
            reason.Text.Contains(Loc.Format("war.continue.return", Partisans.DetachmentsInHiding(world, own))) &&
            reason.Text.Contains(Loc.Format("war.continue.deadline", PeaceOffers.OfferStandsForDays)),
            "occupation, possible return and deadline are visible without hovering");
        foreach (var item in new Control[] { Find<Label>("WarContinuationTitle"), forces, reason, action })
        {
            CheckFits(item, item.Name.ToString());
            Check(item.IsVisibleInTree() && scroll.GetGlobalRect().Grow(1).Encloses(item.GetGlobalRect()),
                item.Name + " fits at the top of the ledger");
        }
        Check(action.Text == Loc.Get("war.continue.offer") && action.Size.Y >= 44, "the current letter is reachable by touch");
        await Capture("war-continuation-" + Loc.Language);
        game.VerificationOrderObserver(true);
        game.Call("RefreshWarLedger");
        await Wait(.2);
        Check(game.FindChild("WarContinuationForces", true, false) is not Control hidden || !hidden.IsVisibleInTree(),
            "observer switch removes private numbers on the same day");
        game.VerificationOrderObserver(false);
        game.Call("RefreshWarLedger");
        await Wait(.2);
        before = CampaignFingerprint.Of(world);
        Find<Button>("WarContinuationAction").EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.35);
        Check(Find<Label>("PeaceOfferTerms").IsVisibleInTree() && PeaceOffers.AwaitingAnswer(war, own.Id) &&
            !war.Ended && CampaignFingerprint.Of(world) == before, "the current offer opens, still unanswered");
        await Capture("war-continuation-letter-" + Loc.Language);
        game.VerificationClosePeaceOffer();
    }
}
