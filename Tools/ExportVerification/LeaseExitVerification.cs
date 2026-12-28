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
        if (!await Press("End the lease")) return;
        Check(agreement.LeavingOnDay == c.ElapsedDays + LandArrangementSystem.NoticeDays(c) &&
            c.ProvinceController[province] == tenant.MapIndex, "notice sets the agreed date without a teleport");
        await Wait(.3);
        Check(TextRows().Any(l => l.Text.Contains(LandArrangementSystem.Describe(c, first))),
            "owner can still read the departure date after serving notice");

        game.CommitImmediateCampaignWrite(w => w.ConfigureSinglePlayer(tenant.Id));
        game.VerificationOrderObserver(false);
        await Open();
        if (!await Press("Give up the lease")) return;
        Check(c.LandArrangements.Contains(agreement), "the first click does not return land");
        await CheckAdvice("tenant", "withdraw");
        if (!await Press("Give up the lease")) return;
        Check(!c.LandArrangements.Contains(agreement) && c.ProvinceController[province] == owner.MapIndex &&
            LandArrangementSystem.Covering(c, second.MapIndex) is null, "both leased regions returned immediately");
    }
}
