// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifySwayResponse(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("Isolated profile required.");
        await ConfigureVerificationWindow();
        bool touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        bool classic = System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") == "classic";
        Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") == "russian" ? "russian" : "english";
        game.Call("RefreshLocalisedText");
        game.VerificationPause();
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        var world = game.VerificationWorld;
        var home = world.NationByTag("PSE");
        var power = world.NationByTag("QAT");
        SwayStake stake;
        world.AccessGate.EnterWrite();
        try
        {
            world.FinishStep();
            world.ConfigureSinglePlayer(home.Id);
            world.IsPaused = true;
            ForeignSway.Fill(world);
            home.PoliticalPoints = 40;
            stake = new SwayStake { Actor = power.Id, Stake = 60f, Passive = 10f, Tier = 3,
                Programmes = ForeignSwayCatalog.Programme("presence").Bit, WeeklyDelta = .3f };
            home.SwayStakes = new() { stake, new SwayStake { Actor = world.NationByTag("JOR").Id, Stake = 10f, Passive = 10f } };
            home.SwayStakes.Sort((a, b) => a.Actor.CompareTo(b.Actor));
            world.SwayHeld = null;
        }
        finally { world.AccessGate.ExitWrite(); }
        game.ApplySettingChoice("ui_shell", classic ? "classic" : "new");
        await Wait(.5);
        var before = CampaignFingerprint.Of(world);
        var clock = world.ElapsedHours;
        var seed = world.Random.State;
        var canvas = game.GetViewport().GetVisibleRect();
        Button ButtonIn(Control parent, string name) =>
            parent?.FindChildren(name, "Button", true, false).OfType<Button>().FirstOrDefault(b => b.IsVisibleInTree());
        async Task Press(Button button, string purpose)
        {
            if (button == null) { Check(false, "button found " + purpose); return; }
            int calls = 0;
            void Count() => calls++;
            button.Pressed += Count;
            try
            {
                await PressRosterTarget(button, purpose, touch);
                await Wait(.25);
                Check(calls == 1, $"single activation for {purpose}, got {calls}");
            }
            finally
            {
                if (GodotObject.IsInstanceValid(button)) button.Pressed -= Count;
            }
        }

        game.VerificationOpenDiplomacy(power.Tag);
        await Wait(.45);
        var panel = game.FindChild("DiplomacyWorkspacePanel", true, false) as Control;
        Button Find(string id) => ButtonIn(panel, id);
        await Press(Find("DiplomacyMyCountry"), "my country");
        await Press(Find("DiplomacyPageInfluence"), "my foreign influence");
        var restrict = Find("SwayRestrict_QAT");
        var counter = Find("SwayCounter_QAT");
        Control Terms() => panel?.FindChild("SwayTerms_QAT", true, false) as Control;
        Check(VisibleWithoutScroll(restrict) && VisibleWithoutScroll(counter) && VisibleWithoutScroll(Terms()),
            $"initial buttons and consequences fit before interaction, terms={Terms()?.GetGlobalRect()}");
        Check(restrict != null && counter != null, "inbound responses available");
        if (restrict == null || counter == null) return;
        var height = touch ? 44 : 30;
        Check(restrict.Size.Y >= height && counter.Size.Y >= height && !restrict.GetGlobalRect().Intersects(counter.GetGlobalRect()),
            $"action rows keep their targets {restrict.Size} {counter.Size}");
        var details = panel.FindChild("SwayResponseDetails_QAT", true, false) as VBoxContainer;
        Check(details?.FindChildren("*", "Label", true, false).OfType<Label>().All(t =>
            !t.Text.Contains("sway.") && t.GetLineCount() == t.GetVisibleLineCount() &&
            t.Size.X <= details.Size.X + 1) == true, "localized price and consequences wrap in their column");
        Check(before == CampaignFingerprint.Of(world), "inspecting influence does not change the world");
        await Capture("sway-domestic");
        await Press(restrict, "preview the restriction");
        Check(VisibleWithoutScroll(Find("SwayCancel_QAT")), "cancel visible immediately after opening the quote");
        await Press(Find("SwayCancel_QAT"), "cancel without spending");
        Check(before == CampaignFingerprint.Of(world), "restriction waits for confirmation");
        await Press(Find("SwayCounter_QAT"), "start weekly response");
        Check(stake.CounteredUntilDay >= 0 && home.PoliticalPoints == 39.5f, "first payment charged on pause");
        await Press(Find("SwayEndCounter_QAT"), "stop without second payment");
        Check(stake.CounteredUntilDay == -1 && home.PoliticalPoints == 39.5f, "stopped");
        if (!classic)
        {
            game.Call("CloseDiplomacyScreen");
            await Wait(.35);
            game.OpenNewShellCountryDossier(home);
            await Wait(.45);
            panel = game.FindChild("ShellWorkPanel", true, false) as Control;
            var tab = panel?.FindChild("WorkPanelTabs", true, false)?.GetChildren().OfType<Button>()
                .FirstOrDefault(b => b.Text == Loc.Get("Diplomacy"));
            await Press(tab, "diplomacy in map dossier");
        }
        await Press(Find("SwayRestrict_QAT"), "show the current price");
        Check(VisibleWithoutScroll(Find("SwayConfirm_QAT")) && VisibleWithoutScroll(Terms()),
            "confirm and consequences visible immediately after opening the quote");
        await Capture("sway-confirm");
        await Press(Find("SwayConfirm_QAT"), "confirm the restriction");
        Check(home.PoliticalPoints == 14.5f && stake.Stake == 42 && stake.Programmes == 0 &&
            stake.BlockedUntilDay == world.ElapsedDays + 365, "the selected power alone is restricted");
        Check(Find("SwayRestrict_QAT") is { Disabled: true } feedback && feedback.TooltipText.Contains("365"),
            "remaining time visible and repeat debit disabled");
        Check(world.IsPaused && world.ElapsedHours == clock && world.Random.State == seed, "no time or random draw consumed");
        Check(panel != null && canvas.Grow(1).Encloses(panel.GetGlobalRect()), "influence view fits");
        await Capture("sway-restricted");
        await Press(Find("DomesticMovements"), "local movements");
        var group = world.NationByTag("HMS");
        var local = MovementDealings.StrongestLocal(world, home, group);
        var open = Find("DomesticMovement_HMS");
        Check(local.Region?.Id == "ps_wbk" && local.Residents > 0 && open != null &&
            open.Text.Contains(Fmt.Percent(local.Residents)), "real residents in the West Bank on the local tab");
        if (open == null || local.Region is null) return;
        var rated = CampaignFingerprint.Of(world);
        await Capture("sway-local");
        await Press(open, "open a movement from the domestic tab");
        await Wait(.25);
        panel = game.FindChild("MovementScroll", true, false) as Control;
        var action = Find("MovementDealing_crack_down");
        Check(panel?.IsVisibleInTree() == true && action != null &&
            panel.FindChild("MovementLocalFollowing", true, false) != null,
            "movement dossier shows local audience beside resident share and gives access to decisions");
        if (action == null) return;
        await Capture("sway-movement");
        await Press(action, "read the cost and risks");
        Check(VisibleWithoutScroll(Find("MovementResponseConfirm")) &&
            VisibleWithoutScroll(panel.FindChild("MovementResponseQuote", true, false) as Control),
            $"consequences and final movement confirmation are visible together at {Find("MovementResponseConfirm")?.GetGlobalRect()}");
        await Capture("sway-movement-quote");
        await Press(Find("MovementResponseCancel"), "keep local support");
        Check(rated == CampaignFingerprint.Of(world), "inspecting and cancelling preserves the campaign");
        var cash = home.Treasury;
        var stability = MovementDealings.StabilityAfterResponse(world, home);
        await Press(Find("MovementDealing_crack_down"), "read the terms again");
        await Press(Find("MovementResponseConfirm"), "apply from the movement dossier");
        Check(home.Treasury == cash - MovementDealings.Cost(world, "crack_down") && home.Stability == stability &&
            group.Movement.Support[local.Region.MapIndex] == local.Audience * world.Defines.MovementCrackdownSupportKept,
            $"price and local effects applied exactly once, cash {cash} → {home.Treasury} stability {stability} → {home.Stability}");
        Check(Find("MovementDealing_crack_down") is { Disabled: true } && stake.Stake == 42 &&
            home.PoliticalPoints == 14.5f && world.IsPaused && world.ElapsedHours == clock,
            "cooldown visible and no effect on separate Qatari stake or clock");
        await Capture("sway-movement-result");
        world.AccessGate.EnterWrite();
        try { home.SwayStakes.Clear(); world.SwayHeld = null; }
        finally { world.AccessGate.ExitWrite(); }
        game.Call("CloseMovementPanel");
        game.VerificationOpenDiplomacy(power.Tag);
        await Wait(.4);
        panel = game.FindChild("DiplomacyWorkspacePanel", true, false) as Control;
        await Press(Find("DiplomacyMyCountry"), "my country without incoming stakes");
        await Press(Find("DiplomacyPageInfluence"), "influence without incoming stakes");
        Check(Find("DomesticMovement_HMS") != null && Find("SwayRestrict_QAT") == null,
            "a local movement remains reachable without a direct foreign stake");
        await VerifyInfluenceLaws(game, Find("SwayReviewLaws"), touch);
    }

    private async Task VerifyInfluenceLaws(DealOrForceGame game, Button link, bool touch)
    {
        var world = game.VerificationWorld;
        var home = world.Player;
        var fingerprint = CampaignFingerprint.Of(world);
        var balance = home.Treasury;
        int day = world.ElapsedDays;
        Check(VisibleWithoutScroll(link), "law shortcut is visible without an existing foreign stake");
        if (link == null) return;
        await PressRosterTarget(link, "review domestic rules on foreign programmes", touch);
        await Wait(.5);
        var layer = game.FindChild("PolicyWorkspace", true, false) as Control;
        var options = layer?.FindChild("PolicyOptions", true, false) as Control;
        Check(VisibleWithoutScroll(layer?.FindChild("PolicyPanel", true, false) as Control) &&
            VisibleWithoutScroll(layer?.FindChild("ClosePolicyWorkspace", true, false) as Control),
            "entire policy panel and its close button are reachable");
        var reform = PoliticalPolicyCatalog.Find("party_finance_disclosure");
        var buttons = options?.FindChildren("SelectPolicy_*", "Button", true, false).OfType<Button>()
            .Where(b => b.IsVisibleInTree()).ToArray() ?? Array.Empty<Button>();
        Check(layer?.IsVisibleInTree() == true && buttons.Length == 6 &&
            buttons.All(b => b.Text.Length > 0 && !b.Text.Contains("sway.") && b.Size.Y >= (touch ? 44 : 30)),
            $"all six choices are translated and reachable ({buttons.Length})");
        Check(buttons.Length == 6 && buttons.All(VisibleWithoutScroll),
            $"all six reforms fit at once ({buttons.Count(VisibleWithoutScroll)} visible, {options?.GetGlobalRect()})");
        await Capture("sway-law-menu");
        var button = buttons.FirstOrDefault(b => b.Name == "SelectPolicy_" + reform.Id);
        if (button == null) { Check(false, "disclosure law available"); return; }
        await PressRosterTarget(button, "show party funding terms", touch);
        await Wait(.35);
        var terms = layer.FindChild("PolicyPreview", true, false) as Control;
        var effect = Loc.Format("sway.law.parties_effect", Fmt.Number(reform.SwayGrowth, "0.###"),
            Fmt.Number(reform.SwayExposure, "0.###"));
        Check(terms?.FindChildren("*", "Label", true, false).OfType<Label>().Any(l =>
            l.Text == effect && VisibleWithoutScroll(l)) == true, "current factors are displayed before the vote");
        var action = layer.FindChild("PolicyEnact", true, false) as Button;
        Check(VisibleWithoutScroll(action) && !action.Disabled, "enact action ready");
        if (action == null || action.Disabled) return;
        await Capture("sway-law-review");
        await PressRosterTarget(action, "read the cost", touch);
        await Wait(.25);
        Check(CampaignFingerprint.Of(world) == fingerprint && VisibleWithoutScroll(
            layer.FindChild("PolicyCancelReform", true, false) as Button), "reading does not pass the law");
        await PressRosterTarget(action, "approve disclosure once", touch);
        await Wait(.45);
        Check(world.IsPaused && world.ElapsedDays == day && PoliticalPolicies.Effective(home, reform) == reform &&
            home.Treasury == balance - home.Gdp * reform.CostShare && action.Disabled, "one debit and enacted on pause");
        await Capture("sway-law-active");
    }

    private static bool VisibleWithoutScroll(Control button)
    {
        if (button == null || !button.IsVisibleInTree()) return false;
        for (var node = button.GetParent(); node != null; node = node.GetParent())
            if (node is Control { ClipContents: true } clip && !clip.GetGlobalRect().Grow(1).Encloses(button.GetGlobalRect()))
                return false;
        return button.GetViewport().GetVisibleRect().Grow(1).Encloses(button.GetGlobalRect());
    }
}
