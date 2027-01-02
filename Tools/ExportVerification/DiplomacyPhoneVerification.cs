using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-diplomacy-phone-only. Keep the existing desktop keyboard, news-delivery
    // and individual treaty command tests independent. Here we exercise a long live
    // country list and a busy inbox without ever sending a diplomatic answer.
    private async Task VerifyDiplomacyPhone(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("Diplomacy workspace needs isolated documents.");
        await ConfigureVerificationWindow();
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") is "english" or "russian")
        {
            Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
            game.Call("RefreshLocalisedText");
        }
        var world = game.VerificationWorld;
        var touch = PlatformProfile.Current?.IsTouchPrimary == true;
        var shell = System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") == "classic" ? "classic" : "new";
        game.VerificationPause();
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        DealOffer[] offers;
        UltimatumPaper demand;
        world.AccessGate.EnterWrite();
        try
        {
            world.FinishStep();
            world.ConfigureSinglePlayer(world.NationByTag("POL").Id);
            world.IsPaused = true;
            (offers, demand) = SeedDiplomacyMail(world);
            game.InvalidateInboxCountCache();
        }
        finally { world.AccessGate.ExitWrite(); }
        game.ApplySettingChoice("ui_shell", shell);
        await Wait(.45);
        var before = CampaignFingerprint.Of(world);
        var rng = world.Random.State;
        var commands = world.Commands.Count;
        var canvas = game.GetViewport().GetVisibleRect();
        Control Find(string name) => game.FindChild(name, true, false) as Control;
        Button Btn(string name) => Find(name) as Button;
        Rect2 Area(Control c) => c.GetGlobalTransformWithCanvas() * new Rect2(Vector2.Zero, c.Size);
        bool Visible(Control target) => target?.IsVisibleInTree() == true && canvas.Grow(1).Encloses(Area(target));
        bool Inside(Control view, Control item) => Visible(view) && Visible(item) && Area(view).Grow(1).Encloses(Area(item));
        async Task Swipe(Control start)
        {
            var origin = Area(start).GetCenter();
            var viewport = game.GetViewport();
            var step = new Vector2(0, -18);
            viewport.PushInput(new InputEventScreenTouch { Index = 0, Position = origin, Pressed = true }, true);
            for (var i = 1; i <= 6; i++)
                viewport.PushInput(new InputEventScreenDrag { Index = 0, Position = origin + step * i, Relative = step }, true);
            viewport.PushInput(new InputEventScreenTouch { Index = 0, Position = origin + step * 6 }, true);
            await Wait(.3);
        }
        async Task Press(Button button, string name)
        {
            if (touch) await PressRosterTarget(button, name, true);
            else await ClickCampaignIdentity(button, name);
            await Wait(.23);
        }
        game.VerificationOpenDiplomacy("DEU");
        await Wait(.7);
        var panel = Find("DiplomacyWorkspacePanel");
        var list = Find("DiplomacyCountryScroll") as ScrollContainer;
        var rows = Find("DiplomacyListRows");
        var entry = Btn("DiplomacyInbox");
        var loaded = list?.IsVisibleInTree() == true && panel is not null && rows is not null &&
            game.IsNewShellActive == (shell == "new");
        Check(loaded, $"diplomacy loaded {shell} {canvas.Size} {Loc.Language} touch={touch}");
        if (!loaded) return;
        Button[] Countries() => rows.GetChildren().OfType<Button>().Where(b =>
            b.IsVisibleInTree() && Area(list).Encloses(Area(b))).ToArray();
        var visible = Countries();
        GD.Print($"DIPLOMACY_PHONE countries={visible.Length} panel={Area(panel)} scroll={Area(list)} " +
            $"first={visible.FirstOrDefault()?.GetGlobalRect()} shortcuts={Find("DiplomacyShortcuts")?.GetGlobalRect()}");
        Check(Visible(panel) && Visible(entry), "country panel and the inbox command fit together");
        Check(visible.Length >= (touch ? 7 : 9) && visible.All(b => b.Size.Y >= 44),
            $"full country rows with touch targets: {visible.Length}");
        Check(visible.SelectMany(b => b.FindChildren("*", "Label", true, false).OfType<Label>()
            .Where(l => l.IsVisibleInTree() && l.Text.Length > 0).Select(l => Inside(b, l))).All(ok => ok),
            "country labels, demographics and relations stay on their own row");
        await Capture("diplomacy-phone-list");
        if (touch && visible.Length > 2)
        {
            var shortcuts = Find("DiplomacyShortcuts").GetChildren().OfType<Button>().ToArray();
            Check(shortcuts.Length == 7 && shortcuts.All(b => Inside(panel, b) && b.Size.Y >= 44) &&
                entry.Text == Loc.Format("diplomacy.phone.inbox_count", game.CountIncomingDiplomaticInbox()),
                "all seven shortcuts and the live pending mail count remain in reach");
            Check(Find("DiplomacyCountryFilters").GetChildren().OfType<Button>()
                .Count(b => Inside(panel, b) && b.Size.Y >= 44) == 6 && Inside(panel, Find("DiplomacySearch")),
                "six full-size country filters and search are visible together");
            await Swipe(visible[^2]);
            Check(list.ScrollVertical > 0 && list.IsVisibleInTree(), "dragging from inside a country scrolls without opening the dossier");
            await Press(Btn("DiplomacyFilterNeighbours"), "filter the list to neighbours");
            Check(list.ScrollVertical == 0 && Countries().Length > 0, "a country filter resets list position and binds results");
            await Press(Btn("DiplomacyFilterAll"), "restore all countries");
            var country = Countries().FirstOrDefault();
            var countryName = (country?.FindChild("DiplomacyCountryName", true, false) as Label)?.Text;
            await Press(country, "country from the live list");
            Check(Visible(Find("DiplomacyDossierScroll")) && Visible(entry), "country opens a dossier with the inbox available");
            await Capture("diplomacy-phone-country");
            await Press(Btn("DiplomacyMobilePaneActions"), "open diplomatic actions");
            Check(Visible(Find("DiplomacyActionColumn")) && Visible(entry), "actions leave the inbox reachable");
            Check(Find("DiplomacyActionTarget") is Label target && target.Text == countryName && Visible(target),
                "actions show the country actually tapped");
            var commandsView = Find("WideDiplomaticActionScroll");
            var actions = commandsView.FindChildren("*", "Button", true, false).OfType<Button>()
                .Where(b => Inside(commandsView, b)).ToArray();
            GD.Print($"DIPLOMACY_PHONE commands={actions.Length} scroll={Area(commandsView)}");
            Check(actions.Length >= 8 && actions.All(b => b.Size.Y >= 44),
                $"phone shows at least eight full action targets: {actions.Length}");
            await Capture("diplomacy-phone-actions");
            await VerifyWarAndUltimatumRow(game, false);
            await VerifyPhoneActionSearch(commandsView, (LineEdit)Find("DiplomacyActionSearch"), actions);
            await Press(Btn("DiplomacyMobilePaneList"), "return to countries");
        }
        if (entry?.IsVisibleInTree() == true) await Press(entry, "diplomatic inbox");
        var inbox = Find("DiplomaticInboxPanel");
        var letters = Find("DiplomaticPaperScroll") as ScrollContainer;
        var detail = Find("DiplomaticTermsScroll") as ScrollContainer;
        Check(inbox?.IsVisibleInTree() == true && letters is not null && detail is not null, "inbox has letter list and terms");
        if (inbox is null || letters is null || detail is null) return;
        Control[] VisiblePapers() => letters.GetChild<Control>(0).GetChildren().OfType<Control>()
            .Where(item => item.IsVisibleInTree() && Area(letters).Encloses(Area(item))).ToArray();
        var urgent = Btn("Ultimatum_" + demand.Id);
        var first = Btn("DiplomaticOffer_" + offers[0].Id);
        GD.Print($"DIPLOMACY_PHONE letters={VisiblePapers().Length} panel={Area(inbox)} scroll={Area(letters)} " +
            $"first={first?.GetGlobalRect()} detail={Area(detail)} actions={Find("DealInboxActions")?.GetGlobalRect()} " +
            $"urgent={urgent?.GetGlobalRect()} count={game.CountIncomingDiplomaticInbox()}");
        Check(Visible(inbox) && Visible(Btn("CloseDiplomaticInbox")), "mail and its close button fit the viewport");
        Check(urgent is not null && first is not null && game.CountIncomingDiplomaticInbox() >= 11,
            "urgent and ordinary correspondence are present");
        var papers = VisiblePapers();
        Check(papers.Length >= 7 && papers.FirstOrDefault() == urgent && papers.All(p => p.Size.Y >= 48),
            $"urgent demand comes first among {papers.Length} full-size letters");
        await Capture("diplomacy-phone-inbox");
        if (urgent is null || first is null) return;
        if (touch && papers.Length >= 4)
        {
            var header = Btn("ReadUrgentDemand");
            Check(Visible(header) && header.Size.Y >= 48 &&
                header.Text == Loc.Format("diplomacy.phone.demand", demand.ExpiresDay - world.ElapsedDays),
                "fixed urgent shortcut contains the real time left");
            var terms = Find("DiplomaticOfferTerms");
            await Swipe(papers[^2]);
            Check(letters.ScrollVertical > 0 && !Inside(letters, urgent) && Visible(header) &&
                Find("DiplomaticOfferTerms") == terms && first.IsVisibleInTree(),
                "scrolling older mail preserves the current paper and access to urgent mail");
            await Press(header, "jump to the nearest deadline while scrolled down");
            Check(letters.ScrollVertical == 0 && Inside(letters, Btn("Ultimatum_" + demand.Id)),
                "urgent jump reveals its own row");
        }
        else await Press(urgent, "read the urgent demand");
        Check(Visible(Btn("YieldUltimatum")) && Visible(Btn("RefuseUltimatum")) && demand.Pending,
            "both responses to an urgent demand remain reachable without answering");
        if (touch) Check(Btn("YieldUltimatum")?.Size.Y >= 48 && Btn("RefuseUltimatum")?.Size.Y >= 48,
            "urgent answers have full-height touch targets");
        await Capture("diplomacy-phone-urgent");
        await Press(Btn("DiplomaticOffer_" + offers[1].Id), "read the treaty terms");
        Check(Visible(Find("DealInboxActions")) && Inside(detail, Find("DiplomaticOfferDates")) &&
            Inside(detail, Find("DiplomaticOfferTerms")) && Inside(detail, Find("DiplomaticOfferBalance")),
            "dates, full pact terms, resulting treasuries and replies visible together");
        Check(!detail.FindChildren("*", "Label", true, false).OfType<Label>().Any(l =>
            l.IsVisibleInTree() && l.Text == Loc.Get("Gold: you give. Green: you receive. Hatched: becomes independent.")),
            "a treaty without territory has no stray map legend");
        await Capture("diplomacy-phone-terms");
        if (touch)
        {
            detail.ScrollVertical = int.MaxValue;
            await Wait(.15);
            Check(Visible(Btn("AcceptDiplomaticOffer")) && Visible(Btn("CounterDiplomaticOffer")) &&
                !Area(detail).Intersects(Area(Find("DealInboxActions"))), "scrolling the terms leaves the consent bar pinned below them");
        }
        await Press(Btn("StandingAnswersToggle"), "inspect standing answers");
        var rules = Find("StandingAnswersScroll") as ScrollContainer;
        GD.Print($"DIPLOMACY_PHONE rules={rules?.GetGlobalRect()} letters={Area(letters)} detail={Area(detail)} actions={Find("DealInboxActions")?.GetGlobalRect()}");
        Check(Visible(rules) && Visible(Btn("CloseDiplomaticInbox")), "standing rules open without losing close");
        if (touch)
        {
            Check(Inside(inbox, rules) && rules.Size.Y >= 370 && !detail.IsVisibleInTree() &&
                !Find("DealInboxActions").IsVisibleInTree() && Visible(Btn("ReadUrgentDemand")),
                "rules use the whole task area, with urgent mail reachable and signing hidden");
            Check(Btn("StandingAnswersToggle").Text == Loc.Get("diplomacy.phone.letters"),
                "standing answers have an explicit return to mail");
        }
        await Capture("diplomacy-phone-rules");
        await Press(Btn("StandingAnswersToggle"), "close standing answers");
        if (touch)
        {
            Check(Inside(letters, Btn("DiplomaticOffer_" + offers[1].Id)) && Visible(Find("DealInboxActions")),
                "returning from rules restores the selected letter");
            var review = Btn("AcceptDiplomaticOffer");
            Check(review is { Disabled: false } && review.Text == Loc.Get("Review and accept"), "treaty starts unarmed");
            if (review is { Disabled: false } && review.Text == Loc.Get("Review and accept"))
            {
                await Press(review, "inspect the confirmation step without signing");
                Check(Btn("AcceptDiplomaticOffer")?.Text == Loc.Get("CONFIRM SIGNATURE") && offers[1].Pending,
                    "the first press only arms this paper");
            }
        }
        await Press(Btn("DiplomaticOffer_" + offers[0].Id), "read a cash offer");
        Check(Visible(Btn("AcceptDiplomaticOffer")) && Visible(Btn("CounterDiplomaticOffer")) && offers.All(o => o.Pending) &&
            detail.ScrollVertical == 0 && Btn("AcceptDiplomaticOffer").Text == Loc.Get("Review and accept"),
            "a different letter starts at its top with any signature disarmed");
        await Press(Btn("CloseDiplomaticInbox"), "close the inbox");
        await VerifyMapWarAndUltimatum(game);
        Check(!DispatchShown(game, "DiplomaticInboxPanel") && world.IsPaused && world.Commands.Count == commands &&
            CampaignFingerprint.Of(world) == before && world.Random.State == rng,
            "navigation and review preserve every offer, clock and campaign state");
    }

    private async Task VerifyPhoneActionSearch(Control view, LineEdit query, Button[] actions)
    {
        var deal = view.FindChild("ProposeDealWide", true, false) as Button;
        if (deal?.IsVisibleInTree() != true) return;
        query.Text = deal.Text;
        query.EmitSignal(LineEdit.SignalName.TextChanged, query.Text);
        await Wait(.2);
        Check(deal.IsVisibleInTree() && view.GetGlobalRect().Grow(1).Encloses(deal.GetGlobalRect()),
            "search exposes a matching nested command without issuing it");
        query.Clear();
        query.EmitSignal(LineEdit.SignalName.TextChanged, "");
        await Wait(.2);
        Check(actions.All(b => b.IsVisibleInTree()), "clearing action search restores every original choice");
    }

    private async Task VerifyMapWarAndUltimatum(DealOrForceGame game)
    {
        if (PlatformProfile.Current?.IsTouchPrimary != true) return;
        game.Call("CloseDiplomacyScreen");
        game.VerificationShowMapDiplomacyOrders();
        try
        {
            await Wait(.3);
            await VerifyWarAndUltimatumRow(game, true);
        }
        finally { game.Call("CloseMapDiplomacyMenu"); }
    }

    private async Task VerifyWarAndUltimatumRow(DealOrForceGame game, bool map)
    {
        var view = game.FindChild(map ? "MapDiplomacyScroll" : "WideDiplomaticActionScroll", true, false) as ScrollContainer;
        var war = view?.FindChild(map ? "MapDeclareWar" : "DeclareWarWide", true, false) as Button;
        var ultimatum = view?.FindChild(map ? "MapIssueUltimatum" : "IssueUltimatumWide", true, false) as Button;
        var caption = map ? "map" : "country";
        if (war?.IsVisibleInTree() != true || ultimatum?.IsVisibleInTree() != true)
        {
            Check(false, $"{caption} shows both war and ultimatum");
            return;
        }
        view.EnsureControlVisible(war);
        await Wait(.2);
        CheckWarAndUltimatumBounds(view, war, ultimatum, caption);
        await Capture(map ? "diplomacy-phone-map-war-actions" : "diplomacy-phone-war-actions");
    }

    private void CheckWarAndUltimatumBounds(Control view, Button war, Button ultimatum, string caption)
    {
        var a = war.GetGlobalRect();
        var b = ultimatum.GetGlobalRect();
        var bounds = view.GetGlobalRect().Grow(1);
        Check(bounds.Encloses(a) && bounds.Encloses(b) && !a.Intersects(b),
            $"{caption} war and ultimatum fit together: {a} / {b} in {bounds}");
        Check(MathF.Abs(a.Position.Y - b.Position.Y) <= 1 && war.Size.DistanceTo(ultimatum.Size) <= 1 &&
            war.Size.Y >= 44 && ultimatum.Size.Y >= 44,
            $"{caption} war and ultimatum share a row with equal touch targets");
    }

    private static (DealOffer[] Offers, UltimatumPaper Demand) SeedDiplomacyMail(Campaign world)
    {
        var player = world.Player;
        var offers = new[] { "DEU", "FRA", "ITA", "ESP", "USA", "JPN", "UKR", "CHN", "CZE", "SWE", "CHE", "FIN" }
            .Select((tag, i) => new DealOffer
            {
                Id = world.NextDealOfferId++, FromId = world.NationByTag(tag).Id, ToId = player.Id,
                State = DealOfferState.Pending, CreatedDay = world.ElapsedDays, ExpiresDay = world.ElapsedDays + i + 3,
                From = new Ultimatum.Side { Cash = .01f * (i + 1), NonAggression = i == 1, TradeAgreement = i == 1 }
            }).ToArray();
        foreach (var offer in offers) world.DealOffers.Add(offer);
        var urgent = new UltimatumPaper
        {
            Id = world.NextUltimatumId++, FromId = world.NationByTag("RUS").Id, ToId = player.Id,
            CreatedDay = world.ElapsedDays, ExpiresDay = world.ElapsedDays + 1,
            Reparations = .02f, State = UltimatumPaperState.Pending
        };
        world.UltimatumPapers.Add(urgent);
        world.DealInboxRevision++;
        return (offers, urgent);
    }
}

public partial class DealOrForceGame
{
    internal void VerificationShowMapDiplomacyOrders() =>
        ShowMapDiplomacyMenu(_campaign.NationByTag("DEU"), GetViewport().GetVisibleRect().GetCenter());
}
