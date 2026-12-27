// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyMissionWatch(DealOrForceGame game)
    {
        await ConfigureVerificationWindow();
        game.VerificationPause();
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        var shell = System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") == "classic" ? "classic" : "new";
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") is "english" or "russian")
        {
            Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
            game.Call("RefreshLocalisedText");
        }
        var world = game.VerificationWorld;
        var player = world.NationByTag("POL");
        var target = world.NationByTag("DEU");
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        var name = "Watch_mission_" + target.Id;
        game.CommitImmediateCampaignWrite(c =>
        {
            c.FinishStep();
            c.ConfigureSinglePlayer(player.Id);
            c.IsPaused = true;
            player.PoliticalPoints = 200;
            player.Treasury = 100;
        });
        game.ApplySettingChoice("ui_shell", shell);
        await Wait(.6);
        Button Find(string id) => game.FindChildren(id, "Button", true, false).OfType<Button>().FirstOrDefault(b => b.IsVisibleInTree());
        async Task Press(string id)
        {
            var button = Find(id);
            Check(button is { Disabled: false }, "watch target available " + id);
            if (button is not { Disabled:false }) return;
            await PressRosterTarget(button, id, touch);
            await Wait(.24);
        }
        async Task ShowAction()
        {
            if (Find("DiplomacyMobilePaneActions") is not null) await Press("DiplomacyMobilePaneActions");
            Check(Find("DiplomaticMissionOrder") is not null &&
                (game.FindChild("DiplomacyActionTarget", true, false) as Label)?.Text == target.DisplayName,
                "diplomatic action belongs to the intended country");
        }
        game.VerificationOpenDiplomacy(target.Tag);
        await Wait(.55);
        await ShowAction();
        await Press("DiplomaticMissionOrder");
        var sent = DiplomaticOutreach.Forecast(world, player, target);
        Check(sent is { Elapsed: 0, NextPaymentIn:7 }, "the mission starts while paused");
        if (sent is null) return;
        game.Call("CloseDiplomacyScreen");
        await Wait(.45);
        if (shell == "new")
            await Press(touch ? "ShellBriefingToggle" : "ShellOutlinerToggle");
        else if (!(game.FindChild("OutlinerScroll", true, false) as Control).IsVisibleInTree())
            await Press("OutlinerToggle");
        Check(Find(name) is not null, "the current mission is offered without unpausing");
        game.CommitImmediateCampaignWrite(c =>
        {
            c.IsPaused = false;
            for (var day = 0; day < 14; day++) c.TickDay();
            c.IsPaused = true;
        });
        await Wait(.65);
        var quote = DiplomaticOutreach.Forecast(world, player, target);
        var reported = DiplomaticWatch.Rows(world, player).FirstOrDefault(r => r.TargetId == target.Id && r.TopicKey.StartsWith("mission:"));
        var live = Find(name);
        Check(quote is { Elapsed:14, Goodwill: > 0 } && live is not null && reported is not null, "payment weeks advance in the live sheet");
        if (live is null || reported is null) { await Capture("mission-watch-missing"); return; }
        var labels = live.FindChildren("*", "Label", true, false).OfType<Label>().ToArray();
        foreach (var label in labels)
        {
            var width = label.GetThemeFont("font").GetStringSize(label.Text, fontSize:label.GetThemeFontSize("font_size")).X;
            Check(width <= label.Size.X + 1, $"readable watch line {label.Text} needs {width} of {label.Size.X}");
        }
        Check(labels.Any(l => l.Text == reported.Value) && labels.Any(l => l.Text == reported.Detail)
            && live.FindChild("Elapsed", true, false) is Control bar && Math.Abs(bar.AnchorRight - 14f/180) < .001f,
            $"visible opinion, duration, cap and bar match the live forecast {reported.Value} {reported.Detail} " +
            $"anchor={(live.FindChild("Elapsed", true, false) as Control)?.AnchorRight}");
        if (shell == "classic" && game.FindChild("OutlinerScroll", true, false) is ScrollContainer scroll)
        {
            scroll.EnsureControlVisible(live);
            await Wait(.1);
        }
        await Capture("mission-watch");
        await Press(name);
        await ShowAction();
        var recall = Find("DiplomaticMissionOrder");
        Check(recall?.Text == Loc.Get("Recall diplomatic mission"), "selecting the row lands on a live commitment");
        if (recall is null) return;
        await Press("DiplomaticMissionOrder");
        game.Call("CloseDiplomacyScreen");
        await Wait(.5);
        Check(DiplomaticOutreach.Forecast(world, player, target) is null && Find(name) is null,
            "recall clears the row on the paused day");
    }
}
