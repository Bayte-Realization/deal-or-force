using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace DealOrForce;

/// <summary>Rendered, isolated check of notice delivery, explicit folding and real inbox targets.</summary>
public partial class ExportVerification
{
    private async Task VerifyDispatchInbox(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("Dispatch and inbox verification requires isolated documents.");
        Check(DisplayServer.GetName() != "headless", "the dispatch and inbox probe has a rendered viewport");
        if (DisplayServer.GetName() == "headless") return;
        var world = game.VerificationWorld;
        var previousLanguage = Loc.Language;
        var previousShell = SettingsCatalog.Chosen("ui_shell");
        var previousPreset = SettingsCatalog.Chosen(ShellMessages.PresetSetting);
        var previousHeadlines = SettingsCatalog.Chosen(HeadlinePopups.Setting);
        const string key = ShellAlertColumnView.FoldPreference;
        var hadPreference = PlayerSettings.Has(key);
        var previousFold = PlayerSettings.Bool(key, false);
        var window = GetTree().Root;
        var size = window.Size;
        var mode = window.Mode;
        bool touch = Platform.GodotPlatformBridge.EmulatedPhone;
        try
        {
            await ConfigureVerificationWindow();
            if (touch)
            {
                window.Mode = Window.ModeEnum.Windowed;
                window.Size = Platform.GodotPlatformBridge.EmulatedCanvas;
                await Wait(.25);
            }
            game.VerificationPause();
            game.VerificationOrderObserver(false);
            CloseTourScreens(game);
            var player = world.NationByTag("POL") ?? world.Player;
            var sender = world.NationByTag("DEU");
            world.AccessGate.EnterWrite();
            try
            {
                world.FinishStep();
                world.ConfigureSinglePlayer(player.Id);
                world.IsPaused = true;
            }
            finally { world.AccessGate.ExitWrite(); }
            SettingsCatalog.Store(ShellMessages.PresetSetting, "calm");
            SettingsCatalog.Store(HeadlinePopups.Setting, "all");
            game.ApplySettingChoice("ui_shell", "new");
            await Wait(.4);
            game.VerificationDispatchFold(false);
            var offer = new DealOffer
            {
                FromId = sender.Id, ToId = player.Id, State = DealOfferState.Pending,
                CreatedDay = world.ElapsedDays, ExpiresDay = world.ElapsedDays + 5,
                From = new Ultimatum.Side { Cash = .01f }
            };
            foreach (var language in new[] { "russian", "english" })
            {
                Loc.Language = language;
                game.Call("RefreshLocalisedText");
                foreach (var shell in new[] { "new", "classic" })
                {
                    game.ApplySettingChoice("ui_shell", shell);
                    await Wait(.4);
                    var slug = $"{shell}-{language}-{window.Size.X}-" + (touch ? "phone" : "desktop");
                    await VerifyDispatchDelivery(game, offer, shell == "new", touch, slug);
                }
            }

            game.VerificationOrderObserver(true);
            foreach (var shell in new[] { "new", "classic" })
            {
                game.ApplySettingChoice("ui_shell", shell);
                await Wait(.35);
                game.OpenDealInbox();
                Check(!DispatchShown(game, "ShellDiplomaticInboxButton") && !DispatchShown(game, "ShellBriefingMail") &&
                    !DispatchShown(game, "DatePlateDeals") && !DispatchShown(game, "DiplomaticInboxPanel"),
                    shell + " observers receive no player's badge or private papers");
            }
        }
        finally
        {
            game.VerificationCloseDealInbox();
            game.VerificationDispatchFold(previousFold);
            if (!hadPreference) PlayerSettings.Clear(key);
            Loc.Language = previousLanguage;
            SettingsCatalog.Store("ui_shell", previousShell);
            SettingsCatalog.Store(ShellMessages.PresetSetting, previousPreset);
            SettingsCatalog.Store(HeadlinePopups.Setting, previousHeadlines);
            window.Size = size;
            window.Mode = mode;
        }
    }

    private static bool DispatchShown(DealOrForceGame game, string name) =>
        game.FindChild(name, true, false) is Control item && item.IsVisibleInTree();

    private async Task<bool> PressDispatch(DealOrForceGame game, string name, bool touch)
    {
        var control = game.FindChild(name, true, false) as Button;
        Check(control is { Disabled: false } && control.IsVisibleInTree(), name + " available");
        if (control is not { Disabled: false } || !control.IsVisibleInTree()) return false;
        if (!touch) return await ClickCampaignIdentity(control, name);
        var center = control.GetGlobalTransformWithCanvas() * (control.Size * .5f);
        Check(game.GetViewport().GetVisibleRect().HasPoint(center) && control.Size.Y * Ui.PixelScale(control) >= 39f,
            name + " has an on-screen touch target");
        PressEventControl(game, control);
        await Wait(.27);
        return true;
    }

    private static bool ReadableInboxCaption(Button button, string expected)
    {
        if (button?.IsVisibleInTree() != true) return false;
        if (button.FindChild("InboxEnvelope", true, false) is not Control { Visible: true }) return false;
        if (button.FindChild("InboxTitle", true, false) is not Label title || title.Text != expected) return false;
        var font = title.GetThemeFont("font");
        return font.GetStringSize(title.Text, fontSize: title.GetThemeFontSize("font_size")).X <= title.Size.X + 1;
    }

    private async Task VerifyDispatchDelivery(DealOrForceGame game, DealOffer offer, bool atlas, bool touch, string slug)
    {
        var world = game.VerificationWorld;
        string mail = atlas ? touch ? "ShellBriefingMail" : "ShellDiplomaticInboxButton" : "DatePlateDeals";
        string card = atlas ? "ShellNewspaperCard" : "Headline";
        string fold = atlas ? "ShellHideDispatch" : "ClassicDispatchToggle";
        string show = atlas ? "ShellShowDispatch" : "ClassicDispatchToggle";
        string archive = atlas ? "ShellBriefingNews" : "ClassicDispatchArchive";
        bool Visible(string id) => DispatchShown(game, id);
        long Record(bool secret = false)
        {
            world.AccessGate.EnterWrite();
            try
            {
                world.Chronicle.Record(world, secret ? "covert_coup_done" : "war_started", offer.FromId, offer.ToId, isPublic: !secret);
                return world.Chronicle.Entries[^1].Sequence;
            }
            finally { world.AccessGate.ExitWrite(); }
        }

        var button = (Button)game.FindChild(mail, true, false);
        var badge = button?.FindChild("InboxCount", true, false) as Label;
        var mailTitle = atlas && game.CountIncomingDiplomaticInbox() > 0 ? "capital.briefing.reply" : "dispatch.inbox.mail";
        Check(ReadableInboxCaption(button, Loc.Get(mailTitle)), slug + " labelled envelope and uncut title");
        if (button is null || badge is null) return;
        var initial = button.GetGlobalRect();
        Check(badge.Text == game.CountIncomingDiplomaticInbox().ToString(), slug + " mail count at rest");
        var line = Record();
        await Wait(.55);
        Check(Visible(card) && Visible(fold), slug + " normal clipping offers a distinct collapse action");
        await Capture("dispatch-open-" + slug);
        if (!await PressDispatch(game, fold, touch)) return;
        Check(!Visible(card) && Visible(show) && Visible(archive) && Visible(mail) &&
            PlayerSettings.Bool(ShellAlertColumnView.FoldPreference, false), slug + " one press folds only the dispatch");
        var count = game.VerificationDispatchCount;
        var hidden = Record(secret: true);
        var newer = Record();
        if (offer.Id == 0)
        {
            world.AccessGate.EnterWrite();
            try
            {
                offer.Id = world.NextDealOfferId++;
                world.DealOffers.Add(offer);
                world.DealInboxRevision++;
                game.InvalidateInboxCountCache();
            }
            finally { world.AccessGate.ExitWrite(); }
        }
        game.Call("Refresh");
        await Wait(.5);
        var actual = game.CountIncomingDiplomaticInbox();
        Check(!Visible(card) && Visible(show) && Visible(mail) && !Visible("TeletypeBand") &&
            game.VerificationDispatchCount == count + 1, slug + " a fresh story stays archived and a foreign secret is absent");
        Check(actual > 0 && badge.IsVisibleInTree() && badge.Text == actual.ToString() &&
            button.AccessibilityName == Loc.Format("Diplomatic inbox ({0})", actual), slug + " pending mail keeps its own visible badge");
        var folded = button.GetGlobalRect();
        Check(folded.Size.DistanceTo(initial.Size) < 1f && folded.Position.DistanceTo(initial.Position) < 1f,
            $"{slug} fixed inbox target from {initial} to {folded}");
        var stamp = CampaignFingerprint.Of(world);
        await Capture("dispatch-folded-" + slug);
        if (!await PressDispatch(game, mail, touch)) return;
        Check(Visible("DiplomaticInboxPanel") && Visible("DiplomaticOffer_" + offer.Id) &&
            offer.Pending && CampaignFingerprint.Of(world) == stamp, slug + " opens the actual letter without consenting");
        VerifyDispatchLetter(game, offer, slug);
        if (atlas || Loc.Language == "russian") await Capture("dispatch-letter-" + slug);
        if (!await PressDispatch(game, "CloseDiplomaticInbox", touch)) return;
        if (!await PressDispatch(game, archive, touch)) return;
        Check(Visible("ShellRecentNewsModal") && Visible("ShellDispatch_" + line) && Visible("ShellDispatch_" + newer) &&
            !Visible("ShellDispatch_" + hidden) && !Visible(card), slug + " archive keeps both public stories while folded");
        if (!atlas)
        {
            await AllianceReviewKey(Key.Escape);
            Check(!Visible("ShellRecentNewsModal") && Visible(show) && Visible(mail) && !Visible(card),
                slug + " Escape or Back closes only the Classic archive");
            if (!await PressDispatch(game, archive, touch)) return;
        }
        if (!await PressDispatch(game, "CloseShellNewsModal", touch)) return;
        if (atlas)
        {
            var storedCount = game.VerificationDispatchCount;
            game.ApplySettingChoice("ui_shell", "classic");
            await Wait(.4);
            Check(Visible("ClassicDispatchToggle") && Visible("ClassicDispatchArchive") && Visible("DatePlateDeals") &&
                !Visible("Headline") && game.VerificationDispatchCount == storedCount, slug + " folded state survives the switch to Classic");
            game.ApplySettingChoice("ui_shell", "new");
            await Wait(.4);
            Check(Visible(show) && Visible(mail) && !Visible(card) && game.VerificationDispatchCount == storedCount,
                slug + " returning to Atlas preserves the archive and folded state");
        }
        await VerifyDecisionWithFoldedNews(game, offer, slug);
        if (!await PressDispatch(game, show, touch)) return;
        Record();
        await Wait(.5);
        Check(Visible(card) && !PlayerSettings.Bool(ShellAlertColumnView.FoldPreference, true) &&
            offer.Pending && world.IsPaused, slug + " restoring dispatches is explicit and leaves the decision pending");
    }

    private void VerifyDispatchLetter(DealOrForceGame game, DealOffer offer, string slug)
    {
        var world = game.VerificationWorld;
        var dates = game.FindChild("DiplomaticOfferDates", true, false) as Label;
        var row = game.FindChild("DiplomaticOffer_" + offer.Id, true, false) as Button;
        Check(dates?.IsVisibleInTree() == true && dates.Text.Contains(ShellMessageModalView.DispatchDate(world, offer.CreatedDay)) &&
            dates.Text.Contains(ShellMessageModalView.DispatchDate(world, offer.ExpiresDay)) &&
            dates.Text.Contains(Loc.Language == "russian" ? "5 дней" : "5 days"), slug + " sent and exclusive deadline dates");
        var value = Ultimatum.AssessNegotiatedDeal(world, world.NationById(offer.FromId), world.Player, offer.Terms).ToValue;
        Check(value is > 0 and < .05f && row?.Text.Contains(value.ToString("+0.###", Loc.Culture)) == true &&
            row.Text.Contains(DealAnswer.Margin(world).ToString("+0.###", Loc.Culture)),
            slug + " small positive gift retains its sign and the separate reply threshold");
    }

    private async Task VerifyDecisionWithFoldedNews(DealOrForceGame game, DealOffer offer, string slug)
    {
        // A decision still interrupts the map. Do not select an answer or
        // consume an existing story in this isolated presentation fixture.
        var world = game.VerificationWorld;
        var template = EventCatalog.Find("era_late_cold_war_last_hour");
        var fixture = new CampaignEventDefinition
        {
            Id = "qa_dispatch_decision", Title = template.Title, Description = template.Description, Options = template.Options
        };
        var pending = EventSystem.RaiseDefinition(world, world.Player.Id, fixture);
        try
        {
            game.Call("RefreshEventInterface");
            await Wait(.3);
            Check(pending is not null && DispatchShown(game, "CampaignEvent") && DispatchShown(game, "EventChoice0") &&
                !DispatchShown(game, "ShellNewspaperCard") && !DispatchShown(game, "Headline") && offer.Pending &&
                PlayerSettings.Bool(ShellAlertColumnView.FoldPreference, false), slug + " a pending decision still takes priority");
        }
        finally
        {
            if (pending is not null)
            {
                world.PendingEvents.Remove(pending);
                world.Player.EventMemory.Remove(fixture.Id);
            }
            game.Call("RefreshEventInterface");
            await Wait(.3);
        }
    }
}

public partial class DealOrForceGame
{
    internal int VerificationDispatchCount => _shell.Messages.DispatchCount;
    internal void VerificationDispatchFold(bool folded) => _shell?.Alerts.SetDispatchFolded(folded);
}
