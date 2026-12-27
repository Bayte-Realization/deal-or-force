// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using DealOrForce.Simulation;
using DealOrForce.Platform;
using Environment = System.Environment;

namespace DealOrForce;

public partial class ExportVerification
{
    // Private player process only: create a mixed inbox in the live 2024 world
    // and use the actual recipients' buttons, never write a player save.
    private async Task VerifyPlayerMail(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments || DisplayServer.GetName() == "headless")
            throw new InvalidOperationException("Mail needs a rendered isolated player.");
        await ConfigureVerificationWindow();
        bool touch = PlatformProfile.Current?.IsTouchPrimary == true;
        bool atlas = Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") != "classic";
        if (touch) GetTree().Root.Size = GodotPlatformBridge.EmulatedCanvas;
        Loc.Language = Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") == "russian" ? "russian" : "english";
        SettingsCatalog.Store("language", Loc.Language);
        game.Call("RefreshLocalisedText");
        game.VerificationPause();
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        var c = game.VerificationWorld;
        var player = c.NationByTag("POL");
        var partner = c.NationByTag("UKR");
        var asking = c.NationByTag("URY");
        var proposals = new List<Nation>();
        var vote = -1;
        var call = -1;
        game.CommitImmediateCampaignWrite(world =>
        {
            world.FinishStep();
            world.ConfigureSinglePlayer(player.Id);
            world.IsPaused = true;
            var bond = CampaignDiplomacy.Get(world, partner.Id, player.Id);
            bond.Stance = DiplomaticStance.Allied;
            var war = world.Wars.First(w => !w.Ended && w.DefenderId == partner.Id);
            var outcome = WarInterventions.Submit(world, partner.Id, player.Id, war.Id);
            if (outcome.State != WarInterventionState.Pending) throw new InvalidOperationException(outcome.Reason);
            call = outcome.RequestId;
            Guarantee.Ask(world, asking, player, out _);
            foreach (var tag in new[] { "JPN", "BRA", "CHL", "AUS", "MEX", "ARG" })
            {
                var country = world.NationByTag(tag);
                if (country is null || !AllianceSystem.CanPropose(world, country, player, out _, preview: true)) continue;
                AllianceSystem.Propose(world, country, player, out _);
                proposals.Add(country);
                if (proposals.Count == 2) break;
            }
            var council = InternationalOrganizations.Seed(world, "Baltic Council", "development",
                new[] { player.Id, world.NationByTag("LTU").Id, world.NationByTag("LVA").Id });
            council.Budget = 2;
            council.Motion = new OrganizationMotion { Id = 17, ProposerId = council.Members[1],
                TargetId = council.Members[1], EndsDay = world.ElapsedDays + 5, Kind = "grant", Amount = .02f };
            vote = council.Id;
            game.InvalidateInboxCountCache();
        }, refreshHud: false);
        game.ApplySettingChoice("ui_shell", atlas ? "new" : "classic");
        game.Call("Refresh");
        await Wait(.65);
        string icon = atlas ? touch ? "ShellBriefingMail" : "ShellDiplomaticInboxButton" : "DatePlateDeals";
        var tray = game.FindChild(icon, true, false) as Button;
        var count = game.CountIncomingDiplomaticInbox();
        Check(count >= 5 && proposals.Count == 2, $"mixed inbox contains call, guarantee, vote and alliances, count={count}");
        if (proposals.Count != 2) return;
        Check(tray?.FindChild("InboxCount", true, false) is Label { Visible: true } badge && badge.Text == count.ToString(),
            $"the map shows the entire count at {icon}");
        var lead = CampaignHudSnapshot.Capture(c, 1).Inbox;
        Check(lead.Urgent && lead.First.Kind == LetterKind.Intervention &&
            tray?.FindChild("InboxDeadline", true, false) is Label { Visible: true } due &&
            due.Text == Loc.Format("mail.badge.days", lead.Days) && tray.GetGlobalRect().Grow(1).Encloses(due.GetGlobalRect()) &&
            tray.AccessibilityDescription.Contains(Loc.Get("mail.kind.Intervention")),
            $"the envelope shows the exact deadline and identifies the first request at {icon}");
        await Capture("mail-on-map");
        if (!await PressDispatch(game, icon, touch)) return;
        Check(game.VerificationMailTreeLive(), "mailbox owns exactly one live list and one details panel");
        await Wait(.2);
        var before = CampaignFingerprint.ForNetwork(c);
        var fixedClock = c.ElapsedHours;
        var state = c.Random.State;
        var request = c.InterventionRequests.Single(p => p.Id == call);
        bool Visible(string id) => game.FindChild(id, true, false) is Control ui && VisibleWithoutScroll(ui);
        async Task Press(string id)
        {
            var button = game.FindChild(id, true, false) as Button;
            Check(button?.IsVisibleInTree() == true && (!touch || button.Size.Y >= 44), "mail target " + id);
            if (button is null) throw new InvalidOperationException("Unavailable mail target " + id);
            await PressRosterTarget(button, id, touch);
            if (id != "CloseDiplomaticInbox")
                Check(game.VerificationMailTreeLive(), "mail controls remain attached after " + id);
            await Wait(.18);
        }
        await Press("Letter_Intervention_" + call);
        Check(Visible("CallOpponents") && Visible("CallRefusal") && Visible("DeclineLetter") && Visible("AcceptLetter"),
            "war participants, cost and both responses fit without scrolling");
        await Capture("call-to-arms");
        await Press("AcceptLetter");
        Check(Visible("ConfirmLetter") && request.State == WarInterventionState.Pending, "entry requires separate confirmation");
        await Press("ReconsiderLetter");
        await Press("DeclineLetter");
        Check(Visible("ConfirmLetter") && request.State == WarInterventionState.Pending, "refusal with a penalty requires confirmation");
        await Press("Letter_Guarantee_" + asking.Id);
        Check(!DispatchShown(game, "ConfirmLetter") && Visible("AcceptLetter"), "switching letters disarms a reviewed refusal");
        await Press("Letter_Vote_" + vote);
        Check(Visible("OpenLetterOrganization") && Visible("AcceptLetter") && Visible("DeclineLetter"),
            "an assembly motion can be inspected and voted on from the letter");
        await Capture("letter-assembly");
        Check(CampaignFingerprint.ForNetwork(c) == before && c.Random.State == state, "reading five times moves no money or orders");
        await Press("DeclineLetter");
        var org = c.Organizations.First(o => o.Id == vote);
        Check(org.Motion?.Votes.TryGetValue(player.Id, out var yes) == true && !yes &&
            game.CountIncomingDiplomaticInbox() == count - 1 && Visible("LetterOutcome"), "vote no once, then show its receipt");
        var chosen = proposals.MaxBy(p => p.Id);
        var untouched = proposals.MinBy(p => p.Id);
        await Press("Letter_Alliance_" + chosen.Id);
        await Press("AcceptLetter");
        await Press("ConfirmLetter");
        Check(CampaignDiplomacy.Peek(c, player.Id, chosen.Id).Stance == DiplomaticStance.Allied &&
            AllianceSystem.HasOffer(c, CampaignDiplomacy.Peek(c, player.Id, untouched.Id), untouched.Id),
            "confirmation signs only the selected partner");
        await Press("Letter_Intervention_" + call);
        await Press("AcceptLetter");
        await Press("ConfirmLetter");
        Check(request.State == WarInterventionState.Joined && Warfare.WarById(c, request.WarId).IsDefending(player.Id) &&
            c.IsPaused && c.ElapsedHours == fixedClock && game.CountIncomingDiplomaticInbox() == count - 3,
            "confirmed call joins the correct side at the original hour");
        await Press("CloseDiplomaticInbox");
        await Wait(.25);
        Check(tray?.FindChild("InboxCount", true, false) is Label current && current.Text == (count - 3).ToString(),
            "clock badge clears answered items while still paused");
    }
}

public partial class DealOrForceGame
{
    internal bool VerificationMailTreeLive() =>
        _dealInboxVisible && IsInstanceValid(_dealComposer) && IsInstanceValid(_dealInboxRows) &&
        IsInstanceValid(_dealInboxTerms) && IsInstanceValid(_dealInboxActions) &&
        _dealComposer.IsAncestorOf(_dealInboxRows) && _dealComposer.IsAncestorOf(_dealInboxActions) &&
        ReferenceEquals(FindChild("DiplomaticTermsScroll", true, false), _dealInboxTerms) &&
        FindChildren("DiplomaticInboxPanel", "Control", true, false).Count == 1;
}
