// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Threading;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task SelectEventShell(DealOrForceGame game)
    {
        var shell = System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") == "classic" ? "classic" : "new";
        game.ApplySettingChoice("ui_shell", shell);
        await Wait(.35);
        Check(game.IsNewShellActive == (shell == "new"), "decision window in the requested shell " + shell);
    }

    private async Task CheckTeachersEvent(DealOrForceGame game, Nation player, string label)
    {
        var world = game.VerificationWorld;
        var france = world.NationByTag("FRA");
        var card = EventCatalog.Find("teachers_pay_demand");
        Check(france != null && card?.Options.Length == 3, label + " teacher dispute is available");
        if (france == null || card == null) return;
        world.ConfigureSinglePlayer(france.Id);
        var decision = EventSystem.RaiseDefinition(world, france.Id, card);
        try
        {
            Check(decision != null, label + " decision issued to the current player");
            if (decision is null) return;
            game.Call("Refresh");
            await Wait(.36);
            await Capture(label);
            await VerifyEventFold(game, decision, label, true);
            Check(DispatchShown(game, "EventPicture"), label + " the article keeps its illustration");
            CheckShortEventFit(game, label);
            await VerifyFoldWithOrders(game, decision, label);
        }
        finally
        {
            if (decision != null) world.PendingEvents.Remove(decision);
            world.ConfigureSinglePlayer(player.Id);
            game.Call("Refresh");
            await Wait(.16);
        }
    }

    private void CheckShortEventFit(DealOrForceGame game, string label)
    {
        var paper = (PanelContainer)game.FindChild("EventDialog", true, false);
        var screen = paper.GetViewport().GetVisibleRect().Size;
        if (screen.X < 1280 || screen.Y < 720) return;
        var choices = (ScrollContainer)paper.FindChild("EventChoicesScroll", true, false);
        Check(choices.GetVScrollBar().MaxValue <= choices.GetVScrollBar().Page + 1,
            label + " all three choices and their consequences are visible together");
        Check(paper.Size.Y < screen.Y * .70f, label + " short articles give unused space back to the map");
    }

    private Button FindMinimizeButton(PanelContainer panel, string label)
    {
        var fold = panel.FindChild("EventFold", true, false) as Button;
        Check(fold?.IsVisibleInTree() == true && fold.Text == Loc.Get("event.fold.hide") &&
            panel.FindChild("EventFullArt", true, false) is null && panel.FindChild("EventShowArt", true, false) is null,
            label + " minimize replaces the separate image viewer, including text-only decisions");
        return fold;
    }

    private static (int, int) ReadingPosition(PanelContainer panel)
    {
        var article = (ScrollContainer)panel.FindChild("EventArticleScroll", true, false);
        var choices = (ScrollContainer)panel.FindChild("EventChoicesScroll", true, false);
        return (article.ScrollVertical, choices.ScrollVertical);
    }

    private static (ulong, uint, bool, int) EventStamp(Campaign world, PendingCampaignEvent item) =>
        (CampaignFingerprint.Of(world), world.Random.State, world.IsPaused, item.ExpiresDay);

    private async Task VerifyEventFold(DealOrForceGame game, PendingCampaignEvent pending, string label, bool capture)
    {
        var world = game.VerificationWorld;
        var panel = (PanelContainer)game.FindChild("EventDialog", true, false);
        var fold = FindMinimizeButton(panel, label);
        if (fold is null) return;
        CheckEventBounds(panel, fold, label);
        var position = ReadingPosition(panel);
        var before = EventStamp(world, pending);
        int presses = 0;
        void FoldPressed() => presses++;
        fold.Pressed += FoldPressed;
        PressDecisionButton(game, fold);
        await Wait(.15);
        fold.Pressed -= FoldPressed;
        Check(presses == 1, $"{label} one minimize action per press ({presses})");
        for (int i = 0; i < 3; i++) game.Call("RefreshEventInterface");
        game.Call("Refresh");
        await Wait(.22);
        var button = game.FindChild("EventReminder", true, false) as Button;
        if (capture) await Capture(label + "-folded");
        CheckFoldedEvent(game, button, pending, label);
        if (button?.IsVisibleInTree() != true) return;
        PressDecisionButton(game, button);
        await Wait(.22);
        Check(panel.IsVisibleInTree() && !button.IsVisibleInTree() &&
            position == ReadingPosition(panel), label + " returns to the same lines");
        Check(world.PendingEvents.Contains(pending) && EventStamp(world, pending) == before,
            label + " folding and reopening leave time, decision, funds and random sequence alone");
    }

    private void CheckFoldedEvent(DealOrForceGame game, Button button, PendingCampaignEvent pending, string label)
    {
        int left = pending.ExpiresDay - game.VerificationWorld.ElapsedDays;
        Check(!DispatchShown(game, "CampaignEvent") && button?.IsVisibleInTree() == true &&
            button.Text.Contains(Loc.Get(pending.Title)) &&
            button.Text.Contains(Loc.Format(Plural.Key("event.fold.due", left), left)),
            label + " even after HUD refresh the map is open with a dated return button");
        if (button?.IsVisibleInTree() != true) return;
        CheckReminderBounds(game, button, label);
    }

    private void CheckReminderBounds(DealOrForceGame game, Button button, string label)
    {
        CheckFits(button, label + " reminder");
        var slot = game.IsNewShellActive ? "ShellAlertColumn" : "CampaignNavigation";
        var dock = (Control)game.FindChild(slot, true, false);
        var area = button.GetGlobalRect();
        Check(game.IsNewShellActive ? dock.GetGlobalRect().Grow(1).Encloses(area) : !dock.GetGlobalRect().Intersects(area),
            label + " return button clear of the main navigation");
        Check(button.GetGlobalRect().Size.Y >= 46 && button.AccessibilityName == button.Text,
            label + " keyboard and touch reminder");
        var action = button.Text.Split('\n')[0];
        var width = button.GetThemeFont("font").GetStringSize(action, fontSize: button.GetThemeFontSize("font_size")).X;
        Check(width + button.GetThemeStylebox("normal").GetMinimumSize().X <= button.Size.X + 1,
            label + " the restore action and deadline fit without a tooltip");
    }

    private async Task VerifyEventLifecycle(DealOrForceGame game, Nation player)
    {
        if (System.Environment.GetEnvironmentVariable("DOF_VERIFY_EVENT_LANGUAGES") == "1")
            await CheckEventLanguages(game, player);
        var world = game.VerificationWorld;
        var source = EventCatalog.Find("era_industrial_valve_drawing");
        var testCard = new CampaignEventDefinition
        {
            Id = "qa_waiting_respondent", Title = source.Title, Description = source.Description,
            Options = source.Options[..2]
        };
        var item = EventSystem.RaiseDefinition(world, player.Id, testCard);
        Check(item != null, "two-choice letter scheduled");
        if (item == null) return;
        item.ExpiresDay = world.ElapsedDays + 2;
        game.Call("Refresh");
        await Wait(.25);
        var fold = (Button)game.FindChild("EventFold", true, false);
        await Capture("event-short");
        PressDecisionButton(game, fold);
        await Wait(.32);
        var reminder = (Button)game.FindChild("EventReminder", true, false);
        Check(reminder.IsVisibleInTree() && !DispatchShown(game, "CampaignEvent"),
            "map is usable after minimize without a second input");
        AdvanceDecisionDay(world);
        game.Call("Refresh");
        await Wait(.26);
        Check(world.PendingEvents.Contains(item) && reminder.IsVisibleInTree() &&
            reminder.Text.Contains(Loc.Format("event.fold.due", 1)),
            "one day passed, one day left, no automatic reopening");
        await Capture("event-due");
        await ReadEventLetter(game, item);
        if (!fold.IsVisibleInTree()) return;
        await VerifyFoldedExpiry(game, item, testCard);
    }

    private async Task VerifyFoldedExpiry(DealOrForceGame game, PendingCampaignEvent item, CampaignEventDefinition testCard)
    {
        var world = game.VerificationWorld;
        var fold = (Button)game.FindChild("EventFold", true, false);
        var reminder = (Button)game.FindChild("EventReminder", true, false);
        PressDecisionButton(game, fold);
        await Wait(.3);
        AdvanceDecisionDay(world);
        game.Call("Refresh");
        await Wait(.3);
        Check(!world.PendingEvents.Contains(item) && !reminder.IsVisibleInTree() && !fold.IsVisibleInTree(),
            "a folded decision expires under the usual rules");
        var next = EventSystem.RaiseDefinition(world, world.Player.Id, testCard);
        game.Call("Refresh");
        await Wait(.3);
        Check(next != null && next != item && fold.IsVisibleInTree() && !reminder.IsVisibleInTree(),
            "a new decision with the same title still opens normally");
        if (next != null) await CheckUndatedEvent(game, next, fold);
    }

    private async Task CheckUndatedEvent(DealOrForceGame game, PendingCampaignEvent item, Button fold)
    {
        var world = game.VerificationWorld;
        item.ExpiresDay = int.MaxValue;
        game.Call("Refresh");
        await Wait(.2);
        var before = EventStamp(world, item);
        PressDecisionButton(game, fold);
        await Wait(.2);
        var reminder = (Button)game.FindChild("EventReminder", true, false);
        Check(reminder.IsVisibleInTree() && reminder.Text.Split('\n')[0] == Loc.Get("event.fold.open"),
            "an undated decision shows a return action without a fictitious countdown");
        RequestEventDuringWrite(game, world);
        game.Call("Refresh");
        await Wait(.2);
        Check(DispatchShown(game, "CampaignEvent") && !reminder.IsVisibleInTree(),
            "one reopen request survives a busy simulation tick");
        Check(EventStamp(world, item) == before && world.PendingEvents.Contains(item),
            "the delayed request changed no simulation state");
    }

    private void RequestEventDuringWrite(DealOrForceGame game, Campaign world)
    {
        DuringFrameWrite(world, () =>
        {
            game.Call("OpenWaitingEvent");
            Check(!DispatchShown(game, "CampaignEvent"), "the UI did not read an unfinished day");
        });
    }

    private void DuringFrameWrite(Campaign world, System.Action checkOwner)
    {
        // Only the simulation gate crosses threads. All Godot calls stay on the main thread.
        using var locked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var writer = Task.Run(() =>
        {
            if (!SpinWait.SpinUntil(world.AccessGate.TryEnterFrameWrite, 800)) return;
            try { locked.Set(); release.Wait(2000); }
            finally { world.AccessGate.ExitWrite(); }
        });
        try
        {
            Check(locked.Wait(1500), "the test worker holds the campaign");
            checkOwner();
        }
        finally
        {
            release.Set();
            writer.GetAwaiter().GetResult();
        }
    }

    private static void AdvanceDecisionDay(Campaign world)
    {
        world.AccessGate.EnterWrite();
        try { world.IsPaused = false; world.TickDay(); world.FinishStep(); }
        finally { world.IsPaused = true; world.AccessGate.ExitWrite(); }
    }

    private async Task ReadEventLetter(DealOrForceGame game, PendingCampaignEvent item)
    {
        var world = game.VerificationWorld;
        var before = CampaignFingerprint.Of(world);
        game.OpenDealInbox();
        await Wait(.32);
        var entry = game.FindChild($"Letter_Event_{item.Id}", true, false) as Button;
        Check(entry?.IsVisibleInTree() == true, "the folded event remains in the player's inbox");
        if (entry == null) return;
        PressEventControl(game, entry);
        await Wait(.26);
        var read = game.FindChild("ReadDecision", true, false) as Button;
        Check(read?.IsVisibleInTree() == true, "the letter links to the pending decision");
        await Capture("event-inbox");
        if (read == null) return;
        PressEventControl(game, read);
        await Wait(.3);
        Check(world.PendingEvents.Contains(item) && DispatchShown(game, "CampaignEvent") &&
            !DispatchShown(game, "EventReminder") && CampaignFingerprint.Of(world) == before,
            "opening from the inbox spends nothing and opens the same decision");
    }

    private async Task CheckEventLanguages(DealOrForceGame game, Nation player)
    {
        var world = game.VerificationWorld;
        var language = Loc.Language;
        var item = EventSystem.RaiseDefinition(world, player.Id, EventCatalog.Find("teachers_pay_demand"));
        Check(item != null, "one live decision for the language tour");
        if (item is null) return;
        try
        {
            foreach (var target in new[] { "french", "italian", "german", "portuguese", "spanish", "turkish",
                "hindi", "chinese_simplified", "chinese_traditional", "cantonese" })
            {
                Loc.Language = target;
                game.Call("RefreshLocalisedText");
                game.Call("Refresh");
                await Wait(.3);
                var name = "decision-" + target;
                ReportDecisionScroll(game, target);
                await Capture(name);
                await VerifyEventFold(game, item, name, true);
            }
        }
        finally
        {
            world.PendingEvents.Remove(item);
            Loc.Language = language;
            game.Call("RefreshLocalisedText");
            game.Call("Refresh");
            await Wait(.2);
        }
    }

    private void ReportDecisionScroll(DealOrForceGame game, string language)
    {
        float Extra(string name)
        {
            var scroll = (ScrollContainer)game.FindChild(name, true, false);
            var bar = scroll.GetVScrollBar();
            return (float)Math.Max(0, bar.MaxValue - bar.Page);
        }

        var choices = Extra("EventChoicesScroll");
        var article = Extra("EventArticleScroll");
        GD.Print(FormattableString.Invariant($"DECISION_SCROLL lang={language} choices={choices:F1} article={article:F1}"));
        if (!Platform.GodotPlatformBridge.EmulatedPhone) return;
        var size = game.GetViewportRect().Size;
        var landscape = size.X >= 1280 && size.Y >= 720;
        var tablet = size.X >= 1024 && size.Y >= 768;
        if (landscape || tablet)
            Check(choices <= 1 && article <= 1, language + " fits the complete teacher decision at large type");
    }

    private void CheckEventBounds(PanelContainer panel, Button fold, string label)
    {
        var rect = panel.GetGlobalRect();
        var screen = panel.GetViewport().GetVisibleRect();
        var area = rect.Size.X * rect.Size.Y / (screen.Size.X * screen.Size.Y);
        GD.Print($"EVENT_PAPER {label} panel={rect} viewport={screen} area={area:F4}");
        Check(rect.Grow(1).Encloses(fold.GetGlobalRect()) && screen.Grow(1).Encloses(rect),
            label + " window and minimize target fit");
        var textWidth = fold.GetThemeFont("font").GetStringSize(fold.Text, fontSize: fold.GetThemeFontSize("font_size")).X;
        Check(textWidth + fold.GetThemeStylebox("normal").GetMinimumSize().X <= fold.Size.X + 1,
            label + " minimize action fits in the header");
        if (Platform.GodotPlatformBridge.EmulatedPhone)
            Check(area <= .61f && fold.Size.Y * Ui.PixelScale(fold) >= 47.9f,
                label + " visible map around the mobile window and a full-size minimize target");
    }
}
