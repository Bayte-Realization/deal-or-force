// SPDX-License-Identifier: GPL-3.0-only
using DealOrForce.Simulation;
using DealOrForce.Simulation.Controls;
using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-scenario-menu-only --verify-court --verify-levy-harvest
    // Select the real 1619 roster and order an affordable company. The isolated
    // calendar advances just recruitment and the appointment desk, not a whole war.
    private async Task VerifyLevyHarvest(DealOrForceGame game, Button start)
    {
        await ConfigureVerificationWindow();
        Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") == "russian" ? "russian" : "english";
        game.Call("RefreshLocalisedText");
        var c = game.VerificationWorld;
        var malta = c.NationByTag("MLT");
        game.VerificationPickerSelect(malta);
        await Wait(.5);
        start.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(1.5);
        game.VerificationPause();
        CloseTourScreens(game);
        var shell = System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") == "classic" ? "classic" : "new";
        game.ApplySettingChoice("ui_shell", shell);
        await Wait(.4);
        Check(c.Player == malta && c.IsPaused && c.ScenarioId == "1619", "levy opens the actual Maltese campaign");
        if (c.Player != malta || !c.IsPaused) return;
        var slug = $"{shell}-{Loc.Language}-{GetTree().Root.Size.X}";
        var treasury = malta.Treasury;
        game.CommitImmediateCampaignWrite(w => OrderMalteseLevy(w, malta));
        var reserve = malta.ManpowerReserve;
        var letter = c.PendingEvents.SingleOrDefault(p => p.NationId == malta.Id && p.Muster is not null);
        Check(malta.Treasury < treasury && letter?.Muster is { Men: 1500, Hands: 500, Choice: -1 },
            "paid service produces one local petition about 500 workers");
        if (letter is null || !await VerifyLevyCard(game, letter, "petition-" + slug)) return;

        var army = c.Armies.Single(a => a.Id == letter.Muster.ArmyId);
        var appointment = c.ScheduledEvents.SingleOrDefault(e => e.Muster?.ArmyId == army.Id);
        Check(army.Personnel == 1000 && army.SowingLeave == 500 && appointment is not null &&
            malta.ManpowerReserve == reserve, "the answer sends 500 home once and reserves their places");
        if (appointment is null) return;
        game.CommitImmediateCampaignWrite(w =>
        {
            AdvanceEventCalendar(w, appointment.Day);
            EventChains.RaiseDue(w);
        });
        Check(army.Personnel == 1500 && army.Sowing is null && malta.ManpowerReserve == reserve,
            "harvest restores the original company without taking replacements");
        var report = c.PendingEvents.SingleOrDefault(p => p.Muster?.Returned == 500);
        Check(report is not null && report.NationId == malta.Id, "one actual harvest return receipt");
        if (report is not null) await VerifyLevyCard(game, report, "return-" + slug);
    }

    private static void OrderMalteseLevy(Campaign c, Nation n)
    {
        var home = QuickAmountRules.EligibleRecruitRegions(c, n, preferBarracks: false).First();
        var reason = RecruitmentSystem.Validate(c, n.Id, home.MapIndex, HistoricalLevy.Id, 1);
        if (reason.Length > 0) throw new InvalidOperationException(reason);
        new RaiseArmyCommand { IssuerId = n.Id, StateMapIndex = home.MapIndex,
            TemplateId = HistoricalLevy.Id, Divisions = 1 }.Apply(c);
        int days = c.Recruitment.Single(o => o.NationId == n.Id).DurationDays;
        for (int day = 0; day < days; ++day)
        {
            AdvanceEventCalendar(c, c.ElapsedDays + 1);
            RecruitmentSystem.Tick(c);
        }
        EventChains.RaiseDue(c);
    }

    private static void AdvanceEventCalendar(Campaign c, int target)
    {
        if (target < c.ElapsedDays) throw new InvalidOperationException("The selected hearing is already in the past.");
        var date = c.Date;
        date.Advance((target - c.ElapsedDays) * 24);
        c.Date = date;
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, 24L * target);
    }

    private async Task<bool> VerifyLevyCard(DealOrForceGame game, PendingCampaignEvent letter, string slug)
    {
        var world = game.VerificationWorld;
        game.Call("RefreshEventInterface");
        await Wait(.4);
        var panel = game.FindChild("EventDialog", true, false) as PanelContainer;
        Check(CourtVisible(panel), slug + " fits on screen");
        if (panel is null) return false;
        var story = (Label)panel.FindChild("EventStory", true, false);
        var article = (ScrollContainer)panel.FindChild("EventArticleScroll", true, false);
        var choices = (ScrollContainer)panel.FindChild("EventChoicesScroll", true, false);
        Check(story.Text == LevyHarvest.Article(world, letter) && story.Text.Contains("500") && !story.ClipText,
            slug + " uses the actual company and local workforce");
        Check(CourtVisible(article) && CourtVisible(choices) && !article.GetGlobalRect().Intersects(choices.GetGlobalRect()),
            slug + " keeps the article separate from the replies");
        var answers = Enumerable.Range(0, letter.Options.Length)
            .Select(i => (Button)panel.FindChild("EventChoice" + i, true, false)).ToArray();
        var before = CampaignFingerprint.ForNetwork(world);
        if (letter.Muster.Choice < 0)
        {
            Check(answers.Length == 3, slug + " offers all three alternatives");
            for (int i = 0; i < answers.Length; ++i)
            {
                var answer = answers[i];
                choices.EnsureControlVisible(answer);
                await Wait(.15);
                var cost = (Label)answer.FindChild("EventCost", true, false);
                Check(CourtVisible(cost) && cost.Text.Contains(LevyHarvest.Summary(world, letter, i)) &&
                    !cost.ClipText && cost.GetLineCount() <= cost.GetVisibleLineCount() &&
                    answer.AccessibilityName.Contains(cost.Text), slug + " readable terms " + i);
            }
        }
        var first = answers[0];
        choices.EnsureControlVisible(first);
        await Wait(.2);
        Check(!first.Disabled && CourtVisible(first) && CampaignFingerprint.ForNetwork(world) == before,
            slug + " reading preserves the choice and campaign");
        await Capture("levy-" + slug);
        PressEventControl(game, first);
        await Wait(.4);
        Check(!world.PendingEvents.Contains(letter), slug + " real button commits only this response");
        return !world.PendingEvents.Contains(letter);
    }
}
