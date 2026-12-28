// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyLeaseExit(DealOrForceGame game)
    {
        await ConfigureVerificationWindow();
        game.VerificationPause();
        Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") == "russian" ? "russian" : "english";
        game.Call("RefreshLocalisedText");
        var shell = System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") == "classic" ? "classic" : "new";
        SettingsCatalog.Store("ui_shell", shell);
        game.Call("ApplySetting", "ui_shell");
        await Wait(.3);
        Check(game.IsNewShellActive == (shell == "new"), "the selected interface is active " + shell + " " + Loc.Language);
        var c = game.VerificationWorld;
        var owner = c.NationByTag("RUS");
        var tenant = c.NationByTag("KAZ");
        var map = c.ProvinceMap;
        var first = c.StateByMapIndex(1580);
        var second = c.StateByMapIndex(1581);
        var province = map.ProvincesOfState(first.MapIndex).ToArray().First(p => map.ProvinceToNation[p] == owner.MapIndex);
        var pos = map.CenterOf(province);
        LandArrangement agreement = null;
        game.CommitImmediateCampaignWrite(w =>
        {
            w.FinishStep();
            w.ConfigureSinglePlayer(owner.Id);
            agreement = LandArrangementSystem.Grant(w, owner, tenant, new[] { first.MapIndex, second.MapIndex },
                10, 0.125f, "military_base", "agreed");
        });
        Check(c.ProvinceController[province] == tenant.MapIndex, "lease active on a real campaign map");
        game.VerificationOrderObserver(false);

        async Task Open()
        {
            CloseTourScreens(game);
            game.Call("CloseSidePanel");
            game.Call("CloseMapSelection");
            await Wait(.15);
            game.VerificationContinuityView(false, pos.Latitude, pos.Longitude, 5.4f);
            game.VerificationInspectPick(new GlobePick(owner, first, province, pos.Latitude, pos.Longitude));
            await Wait(.48);
            if (!game.IsNewShellActive)
            {
                var details = game.FindChild("RegionDossierLink", true, false) as Button;
                await ClickCampaignIdentity(details, "region details");
                await Wait(.35);
            }
        }

        Label[] TextRows() => game.FindChildren("*", "Label", true, false).OfType<Label>()
            .Where(l => l.IsVisibleInTree() && !l.IsQueuedForDeletion()).ToArray();

        async Task<bool> Press(string action)
        {
            var text = Loc.Get(action);
            var button = game.FindChildren("*", "Button", true, false).OfType<Button>()
                .FirstOrDefault(b => b.IsVisibleInTree() && !b.IsQueuedForDeletion() && b.Text.Contains(text, StringComparison.OrdinalIgnoreCase));
            return await ClickCampaignIdentity(button, action);
        }

        Button ReviewButton(string name) => game.FindChildren(name, "Button", true, false).OfType<Button>()
            .FirstOrDefault(b => b.IsVisibleInTree() && !b.IsQueuedForDeletion());
        static bool FullyVisible(Control control)
        {
            if (control is null) return false;
            var box = control.GetGlobalRect();
            if (!control.GetViewport().GetVisibleRect().Grow(1).Encloses(box)) return false;
            for (var node = control.GetParent(); node is not null; node = node.GetParent())
                if (node is Control { ClipContents: true } clip && !clip.GetGlobalRect().Grow(1).Encloses(box)) return false;
            return true;
        }

        async Task CheckAdvice(string title, string action)
        {
            var scope = LandArrangementSystem.AgreementScope(c, agreement);
            var text = LandArrangementSystem.ExitPreview(c, agreement, action, first);
            var rows = TextRows();
            var preview = rows.FirstOrDefault(l => l.Text.Contains(text));
            Check(scope.Contains(first.DisplayName) && scope.Contains(second.DisplayName) &&
                rows.Any(l => l.Text.Contains(scope)), "the two affected regions are named");
            Check(preview is not null && text.Length > 10, "consequences before confirmation " + title);
            await Wait(.2);
            foreach (var name in new[] { "ConfirmLandArrangement", "CancelLandArrangement" })
                Check(FullyVisible(ReviewButton(name)), name + " fully visible without a second scroll " + title);
            string key = title switch
            {
                "notice" => "lease.confirm_notice",
                "stay" => "lease.confirm_stay",
                _ => "lease.confirm_return"
            };
            Check(ReviewButton("ConfirmLandArrangement")?.Text == Loc.Get(key), "specific action on confirmation " + title);
            await Capture("lease-" + title);
        }

        await Open();
        await Capture("lease-owner");
        if (!await Press("End the lease")) return;
        Check(agreement.LeavingOnDay < 0, "first click on notice changes nothing");
        await CheckAdvice("notice", "end_lease");
        if (!await ClickCampaignIdentity(ReviewButton("CancelLandArrangement"), "cancel notice")) return;
        Check(agreement.LeavingOnDay < 0 && c.LandArrangements.Contains(agreement) &&
            ReviewButton("ConfirmLandArrangement") is null, "cancel dismisses the notice and keeps the agreement");
        if (!await Press("End the lease")) return;
        if (!await Press("lease.confirm_notice")) return;
        Check(agreement.LeavingOnDay == c.ElapsedDays + LandArrangementSystem.NoticeDays(c) &&
            c.ProvinceController[province] == tenant.MapIndex, "notice sets the agreed date without a teleport");
        await Wait(.3);
        Check(TextRows().Any(l => l.Text.Contains(LandArrangementSystem.Describe(c, first))),
            "owner can still read the departure date after serving notice");

        game.CommitImmediateCampaignWrite(w => w.ConfigureSinglePlayer(tenant.Id));
        game.VerificationOrderObserver(false);
        await Open();
        if (!await Press("Keep the troops there")) return;
        await CheckAdvice("stay", "stay");
        if (!await ClickCampaignIdentity(ReviewButton("CancelLandArrangement"), "cancel staying")) return;
        Check(c.LandArrangements.Contains(agreement) && agreement.LeavingOnDay >= 0,
            "cancelling the armed stay keeps the original notice");
        if (!await Press("Give up the lease")) return;
        Check(c.LandArrangements.Contains(agreement), "the first click does not return land");
        await CheckAdvice("tenant", "withdraw");
        if (!await Press("lease.confirm_return")) return;
        Check(!c.LandArrangements.Contains(agreement) && c.ProvinceController[province] == owner.MapIndex &&
            LandArrangementSystem.Covering(c, second.MapIndex) is null, "both leased regions returned immediately");
        if (c.LandArrangements.Contains(agreement)) return;
        await VerifyDepartureMail(game, owner, tenant, first, second, province);
    }

    private async Task VerifyDepartureMail(DealOrForceGame game, Nation owner, Nation tenant,
        ScenarioState first, ScenarioState second, int province)
    {
        var c = game.VerificationWorld;
        bool touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        string tray = game.IsNewShellActive ? touch ? "ShellBriefingMail" : "ShellDiplomaticInboxButton" : "DatePlateDeals";
        CloseTourScreens(game);
        game.Call("CloseSidePanel");
        game.Call("CloseMapSelection");
        var count = game.CountIncomingDiplomaticInbox();
        foreach (bool withdraw in new[] { true, false })
        {
            LandArrangement lease = null;
            game.CommitImmediateCampaignWrite(w =>
            {
                lease = LandArrangementSystem.Grant(w, owner, tenant, new[] { first.MapIndex, second.MapIndex },
                    10, .125f, "military_base", "agreed");
                LandArrangementSystem.EndLease(w, owner, lease, out _);
            });
            game.Call("Refresh");
            await Wait(.42);
            Check(game.CountIncomingDiplomaticInbox() == count + 1, "one tray item for a two-region notice");
            if (!await PressDispatch(game, tray, touch)) return;
            await Wait(.25);
            var id = lease.Id;
            var before = CampaignFingerprint.ForNetwork(c);
            if (!await PressDispatch(game, "Letter_LeaseNotice_" + id, touch)) return;
            var due = game.FindChild("LeaseDepartureDate", true, false) as Label;
            var names = game.FindChild("LeaseDepartureRegions", true, false) as Label;
            Check(due is not null && due.Text.Contains(LandArrangementSystem.DateOfDay(c, lease.LeavingOnDay)) &&
                names is not null && names.Text.Contains(first.DisplayName) && names.Text.Contains(second.DisplayName) &&
                new Control[] { due, names, game.FindChild("AcceptLetter", true, false) as Button,
                    game.FindChild("DeclineLetter", true, false) as Button }.All(CourtVisible),
                "deadline, entire scope and both answers are in view");
            bool Explains(string id) => CourtVisible(game.FindChild(id, true, false) as Label) &&
                CourtVisible(game.FindChild(id + "Effect", true, false) as Label);
            Check(Explains("LeaseChoiceLeave") && Explains("LeaseChoiceStay"),
                "each choice has its own visible consequence");
            if (withdraw) await Capture("lease-letter");
            var button = withdraw ? "AcceptLetter" : "DeclineLetter";
            if (!await PressDispatch(game, button, touch) || !await PressDispatch(game, "ReconsiderLetter", touch) ||
                !await PressDispatch(game, button, touch)) return;
            Check(CampaignFingerprint.ForNetwork(c) == before && lease.Id == id && lease.LeavingOnDay > c.ElapsedDays,
                "reading, cancelling and arming the same answer do not change the agreement");
            Check(Explains("LeaseChoiceLeave") == withdraw && Explains("LeaseChoiceStay") != withdraw,
                "confirmation describes just the chosen outcome");
            if (!withdraw) await Capture("lease-letter-stay");
            if (!await PressDispatch(game, "ConfirmLetter", touch)) return;
            Check(game.CountIncomingDiplomaticInbox() == count && DispatchShown(game, "LetterOutcome") &&
                !DispatchShown(game, "Letter_LeaseNotice_" + id), "notice leaves the inbox exactly once");
            Check(withdraw ? !c.LandArrangements.Contains(lease) && c.ProvinceController[province] == owner.MapIndex :
                lease.Id != id && lease.Kind == LandArrangementSystem.Presence &&
                c.ProvinceController[province] == tenant.MapIndex, "mail and map commands have the same outcome " + button);
            if (!await PressDispatch(game, "CloseDiplomaticInbox", touch)) return;
        }
    }
}
