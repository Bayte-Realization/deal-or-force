// SPDX-License-Identifier: GPL-3.0-only
using DealOrForce.Simulation;
using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace DealOrForce;

public partial class ExportVerification
{
    private readonly record struct BureauVisit(Campaign World, Nation Buyer, Nation Seller, string Slug);
    private readonly record struct BureauOrder(BureauCase Terms, (float, float) Cash, (float, float) Work);
    private readonly record struct BureauPage(Campaign World, PendingCampaignEvent Item, BureauCase Terms, string Slug);

    // --verify-scenario-menu-only --verify-design-bureau
    // Actual 1986 governments, contract and research. Like the harvest check,
    // the isolated calendar advances only the relevant systems between desks.
    private async Task VerifyDesignBureau(DealOrForceGame game, Button start)
    {
        await ConfigureVerificationWindow();
        Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") == "russian" ? "russian" : "english";
        game.Call("RefreshLocalisedText");
        var c = game.VerificationWorld;
        var buyer = c.NationByTag("AUS");
        var seller = c.NationByTag("NZL");
        game.VerificationPickerSelect(buyer);
        await Wait(.5);
        start.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(1.5);
        game.VerificationPause();
        CloseTourScreens(game);
        var shell = System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") == "classic" ? "classic" : "new";
        game.ApplySettingChoice("ui_shell", shell);
        await Wait(.4);
        var slug = $"{shell}-{Loc.Language}-{GetTree().Root.Size.X}";
        var visit = new BureauVisit(c, buyer, seller, slug);
        if (!CheckBureauOpening(visit)) return;
        game.CommitImmediateCampaignWrite(w => StartBureau(w, buyer, seller));
        var offer = FindBureauOffer(visit);
        if (offer == null) return;
        var p = offer.Bureau;
        var cash = (buyer.Treasury, seller.Treasury);
        var work = (buyer.ResearchProgress[p.Topic], seller.ResearchProgress[p.Topic]);
        var order = new BureauOrder(p, cash, work);
        if (!await VerifyBureauCard(game, offer, "a-" + slug)) return;
        var booking = CheckBureauBooking(visit, order);
        if (booking == null) return;
        game.CommitImmediateCampaignWrite(w =>
        {
            AdvanceEventCalendar(w, booking.Day);
            EventChains.RaiseDue(w);
        });
        await CourtDesk(game, seller);
        var reply = FindBureauReply(visit, p);
        if (reply == null) return;
        await VerifyBureauPurchase(game, visit, order, reply);
    }

    private bool CheckBureauOpening(BureauVisit visit)
    {
        var (c, buyer, seller, slug) = visit;
        bool ready = c is { ScenarioId: "1986", HistoricalEra.Id: "late_cold_war" } &&
            c.Player == buyer && c.IsPaused && CampaignDiplomacy.Peek(c, buyer.Id, seller.Id)?.Stance == DiplomaticStance.Allied;
        Check(ready, slug + " opens the real Australian campaign with New Zealand as an ally");
        return ready;
    }

    private PendingCampaignEvent FindBureauOffer(BureauVisit visit)
    {
        var (c, buyer, _, slug) = visit;
        var offer = c.PendingEvents.SingleOrDefault(x => x.NationId == buyer.Id && x.Bureau != null);
        Check(offer?.Bureau is { Step: BureauRule.Offer, Payment: > 0, Units: > 0 }, slug + " active offer on the original desk");
        return offer;
    }

    private ScheduledCampaignEvent CheckBureauBooking(BureauVisit visit, BureauOrder order)
    {
        var (c, buyer, seller, slug) = visit;
        var (p, cash, work) = order;
        var booking = c.ScheduledEvents.SingleOrDefault(x => x.Bureau?.Step == BureauRule.Sale);
        Check(booking?.NationId == seller.Id && cash == (buyer.Treasury, seller.Treasury) &&
            work == (buyer.ResearchProgress[p.Topic], seller.ResearchProgress[p.Topic]),
            slug + " sending a bid spends neither money nor work");
        return booking;
    }

    private PendingCampaignEvent FindBureauReply(BureauVisit visit, BureauCase p)
    {
        var (c, buyer, seller, slug) = visit;
        var reply = c.PendingEvents.SingleOrDefault(x => x.NationId == seller.Id && x.Bureau != null);
        Check(reply?.Bureau is { Step: BureauRule.Sale } bid && (bid.Payment, bid.Units) == (p.Payment, p.Units) &&
            (bid.Customer, bid.Partner) == (buyer.Id, seller.Id), slug + " same price and work on the seller's desk");
        return reply;
    }

    private async Task VerifyBureauPurchase(DealOrForceGame game, BureauVisit visit, BureauOrder order, PendingCampaignEvent reply)
    {
        var (_, buyer, seller, slug) = visit;
        var (p, cash, _) = order;
        int inn = (int)MoneyFlow.Diplomacy, spent = MoneyLedger.FlowCount + inn;
        float priorDebit = buyer.LedgerWeek?[spent] ?? 0, priorCredit = seller.LedgerWeek?[inn] ?? 0;
        if (!await VerifyBureauCard(game, reply, "b-" + slug)) return;
        Check((double)cash.Item1 - buyer.Treasury == p.Payment && seller.Treasury - (double)cash.Item2 == p.Payment &&
            buyer.LedgerWeek[spent] == priorDebit - p.Payment && seller.LedgerWeek[inn] == priorCredit + p.Payment,
            slug + " mirrored displayed payment " + Fmt.ContractMoney(p.Payment));
        CheckBureauWork(visit, order);
        VerifyBureauReplay(game, visit, order, reply);
    }

    private void CheckBureauWork(BureauVisit visit, BureauOrder order)
    {
        var (_, buyer, seller, slug) = visit;
        var (p, _, work) = order;
        Check((double)buyer.ResearchProgress[p.Topic] - work.Item1 == p.Units &&
            work.Item2 - (double)seller.ResearchProgress[p.Topic] == p.Units &&
            !buyer.HasTechnology(p.Topic) && !seller.HasTechnology(p.Topic) &&
            buyer.ResearchBureau == null && seller.ResearchBureau == null, slug + " exact work, no free discovery");
    }

    private void VerifyBureauReplay(DealOrForceGame game, BureauVisit visit, BureauOrder order, PendingCampaignEvent reply)
    {
        var (c, buyer, seller, slug) = visit;
        var (p, cash, work) = order;
        ulong after = CampaignFingerprint.ForNetwork(c);
        game.CommitImmediateCampaignWrite(w => new ResolveCampaignEventCommand
            { IssuerId = seller.Id, EventId = reply.Id, OptionIndex = 0 }.Apply(w));
        Check(after == CampaignFingerprint.ForNetwork(c) && (double)cash.Item1 - buyer.Treasury == p.Payment &&
            (double)buyer.ResearchProgress[p.Topic] - work.Item1 == p.Units, slug + " no second payment on replay");
        GD.Print($"BUREAU_SETTLED {slug} price={p.Payment:R} paid={cash.Item1 - (double)buyer.Treasury:R} " +
            $"received={seller.Treasury - (double)cash.Item2:R} work={p.Units:R} calendar=research-and-event-queue");
    }

    private static void StartBureau(Campaign c, Nation buyer, Nation seller)
    {
        c.AddHumanSeat(seller.Id);
        void Seat(Nation nation) => c.TakeSeat(c.HumanSeats.IndexOf(nation.Id));
        void BeginResearch(Nation country)
        {
            Seat(country);
            new SetResearchCommand { IssuerId = country.Id, TechnologyId = "industrial_automation" }.Apply(c);
        }
        BeginResearch(seller);
        BeginResearch(buyer);
        new DiplomaticActCommand { IssuerId = buyer.Id, TargetId = seller.Id,
            Act = DiplomaticAct.ResearchCooperation, Step = DiplomaticActStep.Propose }.Apply(c);
        Seat(seller);
        new DiplomaticActCommand { IssuerId = seller.Id, TargetId = buyer.Id,
            Act = DiplomaticAct.ResearchCooperation, Step = DiplomaticActStep.Accept }.Apply(c);
        Seat(buyer);
        int week = c.ElapsedDays + 1;
        while (week % 7 != ResearchSystem.WeeklySlot) week++;
        AdvanceEventCalendar(c, week);
        ResearchSystem.Tick(c);
        if (buyer.ResearchBureau is not { Work: > 0 } || seller.ResearchBureau is not { Work: > 0 })
            throw new InvalidOperationException("The selected signatories did not share this week's project.");
        new BreakAllianceCommand { IssuerId = buyer.Id, TargetId = seller.Id }.Apply(c);
        AdvanceEventCalendar(c, week + 1);
        EventChains.RaiseDue(c);
    }

    private async Task<bool> VerifyBureauCard(DealOrForceGame game, PendingCampaignEvent item, string slug)
    {
        var c = game.VerificationWorld;
        var p = item.Bureau;
        int pick = p.Step == BureauRule.Offer ? 1 : 0;
        var fp = CampaignFingerprint.ForNetwork(c);
        var random = c.Random.State;
        game.Call("RefreshEventInterface");
        await Wait(.4);
        var panel = game.FindChild("EventDialog", true, false) as PanelContainer;
        Check(CourtVisible(panel) && c.Player.Id == item.NationId, slug + " fits on the correct desk");
        if (panel == null) return false;
        var page = new BureauPage(c, item, p, slug);
        var choices = CheckBureauPanes(panel, page);
        var buttons = BureauButtons(panel, item.Options.Length);
        if (!await VerifyBureauOptions(game, page, choices, (buttons, pick, fp))) return false;
        var target = buttons[pick];
        choices.EnsureControlVisible(target);
        await Wait(.2);
        CheckBureauReading(page, target, random, fp);
        await Capture("bureau-" + slug);
        PressEventControl(game, target);
        await Wait(.4);
        bool resolved = !c.PendingEvents.Contains(item);
        Check(resolved, slug + " live button resolved this case once");
        return resolved;
    }

    private static Button[] BureauButtons(PanelContainer panel, int count)
    {
        var buttons = new Button[count];
        for (int i = 0; i < count; i++)
            buttons[i] = (Button)panel.FindChild("EventChoice" + i, true, false);
        return buttons;
    }

    private async Task<bool> VerifyBureauOptions(DealOrForceGame game, BureauPage page, ScrollContainer choices,
        (Button[] Buttons, int Pick, ulong Fingerprint) selection)
    {
        var (c, item, _, slug) = page;
        var (buttons, pick, fp) = selection;
        for (int i = 0; i < buttons.Length; i++)
        {
            var button = buttons[i];
            choices.EnsureControlVisible(button);
            await Wait(.15);
            var cost = CheckBureauAnswer(page, button, i);
            if (i == pick) CheckBureauPrice(page, button, cost);
            if (pick != 1 || i != 0) continue;
            CheckBureauCooldown(page, button, cost);
            await Capture("bureau-locked-" + slug);
            PressEventControl(game, button);
            await Wait(.2);
            bool pending = c.PendingEvents.Contains(item);
            Check(pending && fp == CampaignFingerprint.ForNetwork(c), slug + " disabled press ignored");
            if (!pending) return false;
        }
        return true;
    }

    private void CheckBureauPrice(BureauPage page, Button button, Label cost) =>
        Check(!button.Disabled && cost.Text.Contains(Fmt.ContractMoney(page.Terms.Payment)) &&
            cost.Text.Contains(page.Terms.Units.ToString("G6", Loc.Culture)), page.Slug + " displayed payment and points");

    private ScrollContainer CheckBureauPanes(PanelContainer panel, BureauPage page)
    {
        var (c, _, p, slug) = page;
        var article = (ScrollContainer)panel.FindChild("EventArticleScroll", true, false);
        var choices = (ScrollContainer)panel.FindChild("EventChoicesScroll", true, false);
        var story = (Label)panel.FindChild("EventStory", true, false);
        var deadline = (Label)panel.FindChild("EventDeadline", true, false);
        Check(CourtVisible(article) && CourtVisible(choices) && !article.GetGlobalRect().Intersects(choices.GetGlobalRect()) &&
            CourtVisible(deadline) && deadline.Text == Loc.Format("event.read.deadline", p.Deadline - c.ElapsedDays),
            slug + " visible deadline and separate reading panes");
        CheckBureauStory(page, story);
        return choices;
    }

    private void CheckBureauStory(BureauPage page, Label story)
    {
        var (c, item, p, slug) = page;
        string text = story.Text;
        Check(text == ResearchBureaus.Article(c, item) && !story.ClipText &&
            text.Contains(c.NationById(p.Customer).DisplayName) && text.Contains(c.NationById(p.Partner).DisplayName) &&
            text.Contains(Loc.Get(TechnologyCatalog.Of(p.Topic).Name)) && text.Contains(p.Date.Display(c.Calendar)),
            slug + " both parties, dated work and actual project");
    }

    private Label CheckBureauAnswer(BureauPage page, Button button, int i)
    {
        var (c, item, _, slug) = page;
        var cost = (Label)button.FindChild("EventCost", true, false);
        var name = (Label)button.FindChild("EventAnswer", true, false);
        var note = (Label)button.FindChild("EventConsequence", true, false);
        Check(button.Disabled == (ResearchBureaus.Refusal(c, item, i).Length > 0) &&
            name.Text == Loc.Get(item.Options[i].Title) && note.Text == Loc.Get(item.Options[i].Consequence) &&
            cost.Text.Contains(ResearchBureaus.Summary(c, item, i)) && button.AccessibilityName.Contains(cost.Text) &&
            BureauLinesFit(button, name, note, cost),
            slug + " readable terms and availability " + i);
        return cost;
    }

    private bool BureauLinesFit(Button button, Label name, Label note, Label cost) =>
        BureauLineFits(button, name) && BureauLineFits(button, note) && BureauLineFits(button, cost);

    private bool BureauLineFits(Button button, Label row) =>
        CourtVisible(row) && !row.ClipText &&
        row.GetLineCount() <= row.GetVisibleLineCount() && button.GetGlobalRect().Grow(1).Encloses(row.GetGlobalRect());

    private void CheckBureauCooldown(BureauPage page, Button button, Label cost)
    {
        var (c, _, p, slug) = page;
        int wait = DiplomaticActs.AvailableDay(c.Player, DiplomaticAct.ResearchCooperation, p.Partner) - c.ElapsedDays;
        Check(wait > 0 && button.Disabled && cost.Text.Contains(Loc.Format("bureau.wait", wait)),
            slug + " the real renewal cooldown is visible");
    }

    private void CheckBureauReading(BureauPage page, Button target, uint random, ulong fp)
    {
        var (c, _, _, slug) = page;
        Check(c.IsPaused && CourtVisible(target) && !target.Disabled && random == c.Random.State &&
            fp == CampaignFingerprint.ForNetwork(c), slug + " reading is free");
    }
}
