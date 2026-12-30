using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-dispatch-style-only. Load the packaged, disabled template only
    // inside this disposable verification session. No news is written to history.
    private async Task VerifyDispatchStyle(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("Dispatch verification requires isolated documents.");
        Check(DisplayServer.GetName() != "headless", "dispatches need a rendered viewport");
        if (DisplayServer.GetName() == "headless") return;
        var world = game.VerificationWorld;
        var nation = world.NationByTag("POL") ?? world.Player;
        var language = Loc.Language;
        var shell = SettingsCatalog.Chosen("ui_shell");
        var selected = SettingsCatalog.Chosen(DispatchPrintStyle.Setting);
        var window = GetTree().Root;
        var oldSize = window.Size;
        var oldMode = window.Mode;
        var touch = Platform.GodotPlatformBridge.EmulatedPhone;
        try
        {
            await ConfigureVerificationWindow();
            if (touch)
            {
                window.Mode = Window.ModeEnum.Windowed;
                window.Size = Platform.GodotPlatformBridge.EmulatedCanvas;
                await Wait(.2);
            }
            game.VerificationPause();
            game.VerificationOrderObserver(false);
            CloseTourScreens(game);
            world.ConfigureSinglePlayer(nation.Id);
            world.IsPaused = true;
            Delegation.Set(nation, Delegation.Cabinet, false);
            var card = EventCatalog.Find("era_industrial_valve_drawing");
            Check(card is not null && card.Era == "industrial" && card.Options.Length == 3,
                "dispatch verification found the three authored options");
            if (card is null) return;
            Check(DispatchPrintStyle.Resolve(card.Era, "period", "scenario") is { Id: "press", Frame: 4 } &&
                DispatchPrintStyle.Resolve("imperialism", "period", "scenario").Id == "press" &&
                DispatchPrintStyle.Resolve("confessional", "period", "scenario").Id == "folio" &&
                DispatchPrintStyle.Resolve("total_war", "period", "scenario").Id == "cable",
                "the newspaper era sits between the folio and the cable bulletin");
            var mod = Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath())!, "mods", "_templates", "dispatch_print");
            var errors = new List<string>();
            SettingsCatalog.Merge(File.ReadAllText(Path.Combine(mod, "common", "settings", "99_dispatch_print.json")), errors);
            InterfaceSkin.LoadDirectory(Path.Combine(mod, "interface"), errors);
            foreach (var lang in new[] { "english", "russian" })
                Loc.Merge(lang, File.ReadAllText(Path.Combine(mod, "localization", lang + ".json")), errors);
            Check(errors.Count == 0 && DispatchPrintStyle.Resolve(card.Era, "period", "scenario").Id == "gazette",
                "the installed template can retheme an industrial dispatch " + string.Join(" / ", errors));
            foreach (var lang in new[] { "english", "russian" })
            {
                Loc.Language = lang;
                game.Call("RefreshLocalisedText");
                var slug = lang + "-" + window.Size.X + (touch ? "-phone" : "-desktop");
                await CompareDispatchEvent(game, nation, card, slug);
                await VerifyPressReview(game, nation, slug);
                await CompareDispatchClipping(game, nation, card, slug, lang == "russian");
            }
        }
        finally
        {
            Loc.Language = language;
            SettingsCatalog.Store("ui_shell", shell);
            SettingsCatalog.Store(DispatchPrintStyle.Setting, selected);
            SettingsCatalog.ResetCatalog();
            InterfaceSkin.ResetCatalog();
            Loc.ResetCatalog();
            window.Size = oldSize;
            window.Mode = oldMode;
        }
    }

    private static void SetDispatchPrint(DealOrForceGame game, string id) =>
        game.ApplySettingChoice(DispatchPrintStyle.Setting, id);

    private static bool SameTarget(Control item, Rect2 prior) =>
        GodotObject.IsInstanceValid(item) && item.GetGlobalRect().Position.DistanceTo(prior.Position) < 1f &&
        item.GetGlobalRect().Size.DistanceTo(prior.Size) < 1f;

    private async Task CompareDispatchEvent(DealOrForceGame game, Nation nation, CampaignEventDefinition card, string slug)
    {
        var world = game.VerificationWorld;
        world.PendingEvents.RemoveAll(e => e.NationId == nation.Id);
        world.ScheduledEvents.RemoveAll(e => e.NationId == nation.Id && card.Options.Any(o => o.Next == e.EventId));
        nation.EventMemory.Remove(card.Id);
        nation.Treasury = 100;
        nation.PoliticalPoints = 20;
        SetDispatchPrint(game, "neutral");
        var pending = EventSystem.RaiseEraChoice(world, nation, card);
        Check(pending is not null, slug + " same live card queued");
        if (pending is null) return;
        game.Call("RefreshEventInterface");
        await Wait(.35);
        var panel = (PanelContainer)game.FindChild("EventDialog", true, false);
        var heading = (Label)panel.FindChild("EventHeadline", true, false);
        var story = (Label)panel.FindChild("EventStory", true, false);
        var paper = (Control)panel.FindChild("DispatchPaper", true, false);
        var deadline = (Label)panel.FindChild("EventDeadline", true, false);
        var choices = (ScrollContainer)panel.FindChild("EventChoicesScroll", true, false);
        var buttons = Enumerable.Range(0, card.Options.Length).Select(i =>
            (Button)panel.FindChild("EventChoice" + i, true, false)).ToArray();
        buttons[0].GrabFocus();
        await Wait(.12);
        var bounds = panel.FindChildren("*", "Button", true, false).OfType<Button>().Where(b => b.IsVisibleInTree())
            .ToDictionary(b => b, b => b.GetGlobalRect());
        var stamp = CampaignFingerprint.Of(world);
        var paused = world.IsPaused;
        var originalFont = heading.GetThemeFont("font");
        foreach (var id in new[] { "period", "folio", "press", "cable", "gazette", "neutral" })
        {
            SetDispatchPrint(game, id);
            await Wait(.21);
            var style = DispatchPrintStyle.Current(card.Era);
            string caption = $"dispatch-{id}-{slug}";
            var expected = id != "period" ? id :
                SettingsCatalog.Chosen(SkinOverlays.SettingKey) == "none" ? "neutral" : "gazette";
            Check(!style.Styled ? expected == "neutral" && !paper.Visible && heading.GetThemeFont("font") == originalFont :
                expected == style.Id && paper.IsVisibleInTree() && heading.Uppercase == style.Capitals &&
                heading.GetThemeColor("font_color").IsEqualApprox(new Color(style.Accent)) &&
                story.GetThemeColor("font_color").IsEqualApprox(new Color(style.Ink)), caption + " frame, type and colour");
            Check(paper.MouseFilter == Control.MouseFilterEnum.Ignore && bounds.Count >= 4 &&
                bounds.All(p => p.Key.IsVisibleInTree() && SameTarget(p.Key, p.Value)) && buttons[0].HasFocus(),
                caption + " buttons stay fixed and focus survives");
            Check(heading.Text == Loc.Get(card.Title) && story.Text == Loc.Get(card.Description) &&
                !heading.ClipText && !story.ClipText && deadline.IsVisibleInTree() &&
                deadline.Text == Loc.Format("event.read.deadline", card.DecisionDays) &&
                panel.GetGlobalRect().Encloses(deadline.GetGlobalRect()), caption + " intact story and response period");
            for (int i = 0; i < buttons.Length; i++)
            {
                var cost = (Label)buttons[i].FindChild("EventCost", true, false);
                var title = (Label)buttons[i].FindChild("EventAnswer", true, false);
                var prose = (Label)buttons[i].FindChild("EventConsequence", true, false);
                var floor = Platform.GodotPlatformBridge.EmulatedPhone ? 16f : 14f;
                Check(cost.Text.Contains(card.Options[i].NextDays.ToString(), StringComparison.Ordinal) &&
                    cost.Text.Contains(ScriptedEffects.InlineSummary(world, nation, card.Options[i].Effect)) &&
                    title.Text == Loc.Get(card.Options[i].Title) && prose.Text == Loc.Get(card.Options[i].Consequence) &&
                    buttons[i].AccessibilityName.Contains(cost.Text) &&
                    new[] { title, prose, cost }.All(label => !label.ClipText &&
                        label.GetThemeFontSize("font_size") * Ui.PixelScale(label) >= floor - .1f &&
                        label.GetLineCount() <= label.GetVisibleLineCount() &&
                        buttons[i].GetGlobalRect().Grow(1).Encloses(label.GetGlobalRect())),
                    caption + " complete cost, consequence and delay " + i);
            }
            Check(CampaignFingerprint.Of(world) == stamp && world.IsPaused == paused &&
                world.PendingEvents.Contains(pending), caption + " reading is presentation only");
            if (style.Styled && id != "period") await Capture(caption);
            if (id == "press") await VerifyBroadsheet(game, panel, caption, bounds);
            else Check(!game.VerificationMasthead.HasArea(), caption + " does not retain the newspaper title");
        }
        SetDispatchPrint(game, "gazette");
        choices.EnsureControlVisible(buttons[1]);
        await Wait(.12);
        PressEventControl(game, buttons[1]);
        await Wait(.25);
        Check(!world.PendingEvents.Contains(pending) && world.ScheduledEvents.Count(e =>
            e.NationId == nation.Id && e.EventId == card.Options[1].Next &&
            e.Day == world.ElapsedDays + card.Options[1].NextDays) == 1, slug + " actual tap follows the selected branch once");
    }

    private async Task VerifyBroadsheet(DealOrForceGame game, PanelContainer panel, string caption,
        Dictionary<Button, Rect2> bounds)
    {
        var handle = panel.FindChild("EventHeader", true, false).GetChild<Label>(0);
        var heading = (Label)panel.FindChild("EventHeadline", true, false);
        var body = (Label)panel.FindChild("EventStory", true, false);
        var deadline = (Label)panel.FindChild("EventDeadline", true, false);
        var article = (ScrollContainer)panel.FindChild("EventArticleScroll", true, false);
        var masthead = game.VerificationMasthead;
        var hintWidth = handle.GetThemeFont("font").GetStringSize(handle.Text,
            fontSize: handle.GetThemeFontSize("font_size")).X;
        var grip = handle.GetGlobalRect();
        var row = handle.GetParent<Control>().GetGlobalRect();
        var room = new Rect2(grip.Position.X, row.Position.Y, grip.Size.X, row.Size.Y);
        var fold = (Button)panel.FindChild("EventFold", true, false);
        Check(masthead.HasArea() && room.Grow(1).Encloses(masthead) &&
            fold.IsVisibleInTree() && !masthead.Intersects(fold.GetGlobalRect()) &&
            masthead.Position.X > grip.Position.X + hintWidth && masthead.End.X < deadline.GetGlobalRect().Position.X,
            caption + " masthead clears both drag hint and deadline");
        GD.Print($"DISPATCH_PRESS {caption} grip={grip} row={row} masthead={masthead} deadline={deadline.GetGlobalRect()}");
        var headline = heading.Text;
        var story = body.Text;
        var deadlineBox = deadline.GetGlobalRect();
        var errors = new List<string>();
        const string key = "dispatch.press.masthead";
        string language = Loc.Language;
        string original = Loc.TextIn(language, key);
        void SetName(string title)
        {
            Loc.Merge(language, System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { [key] = title }), errors);
            game.Call("RefreshDispatchPrints");
        }
        try
        {
            // Stress a translated newspaper's name and the longest reading column independently
            // of the campaign. Do not edit the live decision, price or its source catalogue.
            SetName(string.Join(" ", Enumerable.Repeat(original, 128)));
            heading.Text = string.Join(" ", Enumerable.Repeat(headline, 5));
            body.Text = string.Join("\n\n", Enumerable.Repeat(story, 16));
            await Wait(.2);
            var bar = article.GetVScrollBar();
            Check(errors.Count == 0 && !game.VerificationMasthead.HasArea() && SameTarget(deadline, deadlineBox) &&
                bar.MaxValue > bar.Page && bounds.All(t => SameTarget(t.Key, t.Value)),
                caption + " oversized name yields to the deadline and options");
            await Capture(caption + "-long");
            article.ScrollVertical = (int)Math.Ceiling(bar.MaxValue);
            await Wait(.16);
            float last = body.GetGlobalRect().End.Y;
            Check(last <= article.GetGlobalRect().End.Y + 2 && last > article.GetGlobalRect().Position.Y &&
                SameTarget(deadline, deadlineBox) && bounds.All(t => SameTarget(t.Key, t.Value)),
                caption + " end of the translated story is reachable beside fixed actions");
        }
        finally
        {
            SetName(original);
            heading.Text = headline;
            body.Text = story;
            article.ScrollVertical = 0;
        }
        await Wait(.16);
        Check(game.VerificationMasthead.HasArea() && errors.Count == 0, caption + " restores the translated masthead");
    }

    private async Task VerifyPressReview(DealOrForceGame game, Nation nation, string slug)
    {
        var world = game.VerificationWorld;
        var card = EventCatalog.Find("era_imperialism_cable");
        Check(card is { Era: "imperialism", ChronicleKind: "historical_event" }, slug + " ordinary era feature available");
        if (card is null) return;
        nation.EventMemory.Remove(card.Id);
        var pending = EventSystem.RaiseEraChoice(world, nation, card);
        Check(pending is not null, slug + " ordinary feature queued");
        if (pending is null) return;
        game.Call("RefreshEventInterface");
        await Wait(.25);
        var stamp = CampaignFingerprint.Of(world);
        SetDispatchPrint(game, SettingsCatalog.Chosen(SkinOverlays.SettingKey) == "none" ? "press" : "period");
        await Wait(.2);
        var panel = (PanelContainer)game.FindChild("EventDialog", true, false);
        var choice = (Button)panel.FindChild("EventChoice0", true, false);
        var title = (Label)panel.FindChild("EventHeadline", true, false);
        Check(DispatchPrintStyle.Current(card.Era).Id == "press" && game.VerificationMasthead.HasArea() &&
            title.Text == Loc.Get(card.Title) && choice.IsVisibleInTree() && CampaignFingerprint.Of(world) == stamp,
            slug + " the review keeps its headline and action under the template");
        await Capture("dispatch-press-review-" + slug);
        PressEventControl(game, choice);
        await Wait(.25);
        Check(!world.PendingEvents.Contains(pending), slug + " decision accepted from the broadsheet");
    }

    private async Task CompareDispatchClipping(DealOrForceGame game, Nation nation, CampaignEventDefinition card,
        string slug, bool modern)
    {
        var world = game.VerificationWorld;
        game.ApplySettingChoice("ui_shell", modern ? "new" : "classic");
        await Wait(.4);
        SetDispatchPrint(game, "neutral");
        var stamp = CampaignFingerprint.Of(world);
        var messages = world.Chronicle.Entries.Count;
        var line = new NewsFeed.Line(901, world.ElapsedDays, "historical_event", Loc.Get(card.Title), nation.Id, -1);
        var clipping = game.VerificationDispatchClipping(line);
        await Wait(.22);
        Check(clipping?.IsVisibleInTree() == true, slug + " live clipping visible");
        if (clipping is null) return;
        var targets = clipping.FindChildren("*", "Button", true, false).OfType<Button>()
            .ToDictionary(b => b, b => b.GetGlobalRect());
        foreach (var id in new[] { "folio", "press", "cable", "gazette" })
        {
            SetDispatchPrint(game, id);
            await Wait(.16);
            Check(clipping.IsVisibleInTree() && (clipping.FindChild("DispatchPaper", true, false) as Control)?.Visible == true &&
                targets.Count > 0 && targets.All(t => SameTarget(t.Key, t.Value)) &&
                clipping.FindChildren("*", "Label", true, false).OfType<Label>().Any(l => l.Text == line.Text),
                slug + " unchanged clipping controls and words " + id);
            if (id == "press" || id == (modern ? "cable" : "folio"))
                await Capture("dispatch-clipping-" + id + "-" + slug);
        }
        Check(world.IsPaused && CampaignFingerprint.Of(world) == stamp && messages == world.Chronicle.Entries.Count,
            slug + " reading the preview has no clock, campaign or news-history effects");
        game.VerificationDismissClipping(clipping);
        await Wait(.1);
    }
}

public partial class DealOrForceGame
{
    internal Rect2 VerificationMasthead => _eventPrint?.Masthead ?? default;

    internal PanelContainer VerificationDispatchClipping(NewsFeed.Line line)
    {
        if (IsNewShellActive) return _shell?.Alerts.VerificationDispatchClipping(line);
        if (_headlineStack is null || !IsInstanceValid(_headlineStack)) BuildHeadlineStack();
        _headlineStack.Visible = true;
        ShowHeadline(new HeadlineQueue.Card { Line = line, Tie = HeadlineTie.Own, Importance = 2 });
        return _headlineCards[^1].Card;
    }

    internal void VerificationDismissClipping(PanelContainer card)
    {
        if (IsNewShellActive) _shell?.Alerts.DismissNewsCard();
        else if (IsInstanceValid(card)) card.QueueFree();
    }
}

internal sealed partial class ShellAlertColumnView
{
    internal PanelContainer VerificationDispatchClipping(NewsFeed.Line line)
    {
        EnsureNewsReader(_ctx.World);
        _newsPacer.Dismiss(clearQueue: true);
        _newsPacer.Offer(line, "Dispatch");
        var item = _newsPacer.Tick(0, false, paused: true).Current;
        PresentActiveNews(item, playAudioCue: false);
        return _newsCard;
    }
}
