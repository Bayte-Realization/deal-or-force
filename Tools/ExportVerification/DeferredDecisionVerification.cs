using DealOrForce.Simulation;
using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyDeferredDecisions(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("Decision history requires isolated documents.");
        Check(DisplayServer.GetName() != "headless", "the decision history probe has a rendered viewport");
        if (DisplayServer.GetName() == "headless") return;
        var world = game.VerificationWorld;
        var language = Loc.Language;
        var window = GetTree().Root;
        var initialSize = window.Size;
        var initialMode = window.Mode;
        var phone = Platform.GodotPlatformBridge.EmulatedPhone;
        try
        {
            await ConfigureVerificationWindow();
            if (phone)
            {
                window.Mode = Window.ModeEnum.Windowed;
                window.Size = Platform.GodotPlatformBridge.EmulatedCanvas;
                await Wait(.25);
            }
            game.VerificationPause();
            game.VerificationOrderObserver(false);
            CloseTourScreens(game);
            var nation = world.NationByTag("POL") ?? world.Player;
            var story = EventCatalog.Find("era_late_cold_war_last_hour");
            world.AccessGate.EnterWrite();
            try
            {
                world.FinishStep();
                world.ConfigureSinglePlayer(nation.Id);
                world.IsPaused = true;
                Delegation.Set(nation, Delegation.Cabinet, false);
                nation.PoliticalPoints = 20;
                // Exercise the real historical card, command and queue in an
                // isolated UI fixture independent of the selected bookmark.
                var pending = EventSystem.RaiseEraChoice(world, nation, story);
                Check(pending is not null, "radio question offered");
                if (pending is null) return;
                new ResolveCampaignEventCommand { IssuerId = nation.Id, EventId = pending.Id, OptionIndex = 0 }.Apply(world);
            }
            finally { world.AccessGate.ExitWrite(); }

            var queued = world.ScheduledEvents.SingleOrDefault(e => e.NationId == nation.Id && e.EventId == story.Options[0].Next);
            Check(queued is not null, "actual delayed chapter scheduled");
            if (queued is null) return;
            game.Call("Refresh");
            game.Call("OpenScreen", "Decisions");
            await Wait(.3);
            var sections = game.FindChild("AgendaSection", true, false) as OptionButton;
            var picker = game.FindChild("AgendaHistoryCase", true, false) as OptionButton;
            var list = game.FindChild("AgendaEntries", true, false) as ItemList;
            var scroll = game.FindChild("DossierScroll", true, false) as ScrollContainer;
            var details = game.FindChild("AgendaSelectedDetail", true, false) as Control;
            Check(sections?.IsVisibleInTree() == true && list is not null && details is not null && picker is not null && scroll is not null,
                "decision history available in the normal dossier");
            if (sections is null || list is null || details is null || picker is null || scroll is null) return;
            var before = CampaignFingerprint.Of(world);
            void Select(AgendaWorkspace.Section section)
            {
                sections.Select((int)section);
                sections.EmitSignal(OptionButton.SignalName.ItemSelected, (int)section);
            }
            Select(AgendaWorkspace.Section.History);
            foreach (var lang in new[] { "russian", "english" })
            {
                Loc.Language = lang;
                game.Call("RefreshLocalisedText");
                game.Call("ShowDecisionsScreen");
                await Wait(.3);
                var slug = lang + "-" + window.Size.X + (phone ? "-phone" : "-desktop");
                var title = details.FindChild("AgendaTitle", true, false) as Label;
                var choice = details.FindChild("AgendaDescription", true, false) as Label;
                var timing = details.FindChild("AgendaEffects", true, false) as Label;
                var forms = game.VerificationFormationTab;
                Check(forms?.IsVisibleInTree() == true && forms.AccessibilityName == Loc.Get("Formable nations") &&
                    forms.GetThemeFont("font").GetStringSize(forms.Text, fontSize: forms.GetThemeFontSize("font_size")).X <=
                        forms.Size.X - forms.GetThemeStylebox("normal").GetMinimumSize().X + 1f,
                    slug + " adjacent formation tab fits and retains its full accessible name");
                if (game.FindChild("DatePlateDeals", true, false) is Button mail && mail.IsVisibleInTree())
                    Check((mail.FindChild("InboxTitle", true, false) as Label)?.Text == Loc.Get("dispatch.inbox.mail"),
                        slug + " paused Classic envelope follows a live language change");
                Check(sections.Text == Loc.Get("history.decision.tab") && list.ItemCount == 1 &&
                    list.GetItemText(0).Contains(Loc.Get("history.decision.active")) &&
                    title?.Text == Loc.Get(story.Title) && choice?.Text.Contains(Loc.Get(story.Options[0].Title)) == true &&
                    timing?.Text.Contains(ShellMessageModalView.DispatchDate(world, queued.Day)) == true,
                    slug + " question, recorded choice and exact review date");
                var hidden = EventCatalog.Find(queued.EventId);
                var text = string.Join(" ", details.FindChildren("*", "Label", true, false).OfType<Label>().Select(label => label.Text));
                Check(!details.FindChildren("*", "Button", true, false).OfType<Button>().Any(b => b.IsVisibleInTree()) &&
                    !text.Contains(queued.EventId) && !text.Contains(Loc.Get(hidden.Title)) &&
                    !list.GetItemTooltip(0).Contains(Loc.Get(hidden.Title)), slug + " no action, unseen title or future ID");
                CheckFits(game.FindChild("CampaignDossier", true, false) as Control, slug + " history dossier");
                CheckFits(sections, slug + " available history");
                if (list.IsVisibleInTree()) CheckFits(list, slug + " available history list");
                if (timing is not null)
                {
                    Check(timing.IsVisibleInTree() && timing.Size.Y + 1f >= timing.GetMinimumSize().Y,
                        slug + " readable review timing");
                    CheckFits(timing, slug + " review line");
                    var area = scroll.GetGlobalRect().Grow(1f);
                    Check(area.Encloses(timing.GetGlobalRect()) && area.Encloses(title.GetGlobalRect()) &&
                        area.Encloses(choice.GetGlobalRect()) && area.Encloses(sections.GetGlobalRect()),
                        $"{slug} history and controls inside {area}, reason {timing.GetGlobalRect()}");
                }
                await Capture("decision-history-" + slug);
                Check(before == CampaignFingerprint.Of(world), slug + " changing language and viewing does not issue orders");
            }
            await VerifyHistorySelection(game, story, picker, list, details);
            Select(AgendaWorkspace.Section.Decisions);
            await Wait(.2);
            if (phone)
            {
                var button = game.FindChild("AgendaChoice_0", true, false) as Button;
                Check(button?.IsVisibleInTree() == true, "returning from history restores the touch list");
                if (button is not null) PressEventControl(game, button);
                await Wait(.25);
                Check(game.VerificationPhoneAction?.IsVisibleInTree() == true, "a touch after history opens the selected action");
            }
            else Check(list.ItemCount > 1 && details.FindChildren("*", "Button", true, false).OfType<Button>().Any(b => b.IsVisibleInTree()),
                "the decisions list still offers its own action after reading history");
            Select(AgendaWorkspace.Section.History);
            game.VerificationOrderObserver(true);
            game.Call("ShowDecisionsScreen");
            Select(AgendaWorkspace.Section.History);
            await Wait(.3);
            Check(list.ItemCount == 0 && picker.ItemCount == 0 &&
                (details.FindChild("AgendaDescription", true, false) as Label)?.Text.Length == 0,
                "observer switch removes the private decision list and selected answer");
        }
        finally
        {
            Loc.Language = language;
            window.Size = initialSize;
            window.Mode = initialMode;
        }
    }

    private async Task VerifyHistorySelection(DealOrForceGame game, CampaignEventDefinition first,
        OptionButton picker, ItemList list, Control detail)
    {
        var world = game.VerificationWorld;
        var second = EventCatalog.Find("era_industrial_valve_drawing");
        var pending = EventSystem.RaiseEraChoice(world, world.Player, second);
        Check(pending is not null, "second history case offered in isolated fixture");
        if (pending is null) return;
        EventSystem.Resolve(world, pending, 0);
        game.Call("ShowDecisionsScreen");
        await Wait(.25);
        var compact = picker.IsVisibleInTree();
        Check(compact ? picker.ItemCount == 2 : list.IsVisibleInTree() && list.ItemCount == 2, "both history entries accessible");
        CheckFits(compact ? picker : list, "history case selection");
        var before = CampaignFingerprint.Of(world);
        foreach (var index in new[] { 0, 1 })
        {
            if (compact)
            {
                Check(picker.GetItemText(index).Contains(Loc.Get("history.decision.active")),
                    "compact history shows status beside each case");
                picker.Select(index);
                picker.EmitSignal(OptionButton.SignalName.ItemSelected, index);
            }
            else
            {
                list.Select(index);
                list.EmitSignal(ItemList.SignalName.ItemSelected, index);
            }
            await Wait(.2);
            var title = detail.FindChild("AgendaTitle", true, false) as Label;
            Check(title?.Text == Loc.Get(index == 0 ? second.Title : first.Title) && CampaignFingerprint.Of(world) == before,
                "choosing a past case reads exactly that record without acting " + index);
        }
    }
}
