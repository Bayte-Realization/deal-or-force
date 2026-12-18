using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-build --verify-kbt-orders --verify-language russian --verify-build-output DIR
    // No synthetic seat, treasury, depot stock, troop reserve or calendar advance.
    private async Task VerifyKbtOrders(MainMenuScene menu)
    {
        var language = Loc.Language;
        SettingsCatalog.Store("language", language);
        menu.Call("ApplyMenuSetting", "language");
        await Wait(.3);
        ((Button)menu.FindChild("NewCampaign", true, false)).EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.6);
        var scenarios = menu.FindChild("ScenarioList", true, false);
        var card = scenarios.FindChildren("*", "Button", true, false).OfType<Button>().Single(b =>
            b.HasMeta("scenario_id") && b.GetMeta("scenario_id").AsString() == "1619");
        card.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.3);
        ((Button)menu.FindChild("StartSelectedScenario", true, false)).EmitSignal(BaseButton.SignalName.Pressed);
        var deadline = Time.GetTicksMsec() + 420_000;
        while (Time.GetTicksMsec() < deadline)
        {
            await Wait(.25);
            if (GetTree().CurrentScene is not DealOrForceGame game ||
                game.VerificationGlobe is not { IsMapPresentationReady: true } ||
                game.FindChild("PickerBeginButton", true, false) is not Button begin || !begin.IsVisibleInTree() ||
                game.FindChild("PickerCountrySearch", true, false) is not LineEdit search || !search.IsVisibleInTree()) continue;
            var world = game.VerificationWorld;
            Check(world.ScenarioId == "1619" && Loc.Language == language, "1619 picker in " + language);
            search.Text = "KBT";
            search.EmitSignal(LineEdit.SignalName.TextChanged, search.Text);
            await Wait(.35);
            var row = game.FindChild("PickerCountryRow0", true, false) as Button;
            if ((row?.FindChild("PickerCountryTag", true, false) as Label)?.Text != "KBT")
            {
                Check(false, "KBT is the first matching country in the picker");
                return;
            }
            if (!await ClickCampaignIdentity(row, "KBT country row")) return;
            await Wait(.5);
            await Capture("kbt-picker-" + language);
            if (!await ClickCampaignIdentity(begin, "begin KBT campaign")) return;
            await Wait(1.5);
            if (world.Player is not { Tag: "KBT", IsHuman: true } || !world.IsPaused || world.ElapsedDays != 0)
            {
                Check(false, $"KBT must open on pause on day zero, got {world.Player?.Tag} day {world.ElapsedDays}");
                return;
            }
            Check(!IsInstanceValid(begin) || !begin.IsVisibleInTree(), "KBT campaign entered from the picker");
            await VerifyKbtLevy(game, language);
            game.VerificationCloseLateDossier();
            CloseTourScreens(game);
            await Wait(.35);
            await VerifyKbtFords(game, language);
            Check(world.IsPaused && world.ElapsedDays == 0 && world.Player?.Tag == "KBT",
                "both orders stayed on the first morning in the same country");
            var funds = world.Player.Treasury;
            var state = world.Random.State;
            game.Call("OpenSovereignFinance");
            await Wait(.5);
            Check(game.FindChild("FinancePrincipal", true, false) is Control principal &&
                principal.IsVisibleInTree(), "KBT debt panel displays public debt");
            Check(world.Random.State == state && world.Player.Treasury == funds, "viewing debt issues no order");
            await Capture("kbt-balance-" + language);
            return;
        }
        Check(false, "1619 picker and map ready before timeout");
    }

    private async Task VerifyKbtLevy(DealOrForceGame game, string language)
    {
        var c = game.VerificationWorld;
        var player = c.Player;
        var cash = player.Treasury;
        var reserve = player.ManpowerReserve;
        var next = c.NextRecruitmentId;
        var orders = c.Recruitment.Count;
        const string id = HistoricalLevy.Id;
        const MobilisationMode mode = MobilisationMode.Standard;
        game.VerificationOpenRecruitmentCatalogue(-1);
        await Wait(.65);
        var page = game.FindChild("RecruitmentPage_army", true, false) as Control;
        if (page?.IsVisibleInTree() != true ||
            page.FindChild("RecruitmentCard_" + id, true, false) is not Button card || !card.IsVisibleInTree())
        {
            Check(false, "land forces catalogue contains the local levy for KBT");
            await Capture("kbt-levy-missing-" + language);
            return;
        }
        await ClickRecruitmentControl(game, card.Name.ToString(), "select the KBT levy card");
        var template = UnitTypeCatalog.Get(id);
        var price = RecruitmentSystem.TotalBatchCost(c, player, template, 1, mode, out var extra);
        var days = RecruitmentSystem.TrainingDaysOf(player, template, mode);
        var region = ((OptionButton)page.FindChild("RecruitmentRegion", true, false)).GetSelectedId();
        var reason = RecruitmentSystem.Validate(c, player.Id, region, id, 1, false, mode);
        var quote = (Label)page.FindChild("RecruitmentOrderPrice", true, false);
        var status = (Label)page.FindChild("RecruitmentOrderStatus", true, false);
        var count = (SpinBox)page.FindChild("RecruitmentCount", true, false);
        var submit = (Button)page.FindChild("RecruitmentSubmit", true, false);
        GD.Print(FormattableString.Invariant($"KBT_QUOTE language={language} region={region} cash={cash:R} reserve={reserve:R} price={price:R} extra={extra:R} days={days} caption={quote.Text} reason={reason}"));
        Check(game.VerificationRecruitmentChoice == (id, 1, mode) && count.Value == 1 && count.MaxValue == 1 &&
              template.RecruitmentPersonnel == 1500 && HistoricalLevy.Is(id), "exactly one standard 1,500-person levy");
        Check(card.Text.Contains(Loc.Get(template.Name)) && card.Text.Contains(Fmt.Money(price)) &&
              quote.IsVisibleInTree() && quote.Text == Loc.Format("{0} · {1} days · {2:N0} recruits", Fmt.Money(price), days, 1500),
              "KBT card and visible price match the actual cost, duration and headcount");
        Check(player.Treasury == cash && player.ManpowerReserve == reserve && c.NextRecruitmentId == next &&
              c.Recruitment.Count == orders, "selecting the card spends nothing");
        var ready = price > 0 && price <= cash && reason.Length == 0 && submit.IsVisibleInTree() && !submit.Disabled &&
            status.IsVisibleInTree() && status.Text == Loc.Get("Ready to begin training.");
        Check(ready, "KBT can afford and submit the live order: " + status.Text);
        await Capture("kbt-levy-" + language);
        if (!ready || game.VerificationRecruitmentChoice != (id, 1, mode)) return;
        await ClickRecruitmentControl(game, "RecruitmentSubmit", "pay for one local levy");
        var order = c.Recruitment.FirstOrDefault(o => o.Id == next);
        Check(c.Recruitment.Count == orders + 1 && c.NextRecruitmentId == next + 1 &&
              order is { Count: 1, PersonnelPerDivision: 1500, TrainedDays: 0 } &&
              order.NationId == player.Id && order.TemplateId == id && order.Mode == mode &&
              order.StateMapIndex == region && order.DurationDays == days && order.PaidCost == price &&
              player.Treasury == cash - price && player.ManpowerReserve == reserve - 1500,
              "one paid order reserves exactly 1,500 people and the quoted cash");
        Check(RecruitmentSystem.Validate(c, player.Id, region, id, 1, false, mode) == Loc.Get("levy.limit") &&
              submit.Disabled, "second local levy refused by both the order rules and the form");
        await ClickRecruitmentControl(game, "RecruitmentTabQueue", "show paid KBT order");
        var queue = game.FindChild("RecruitmentPage_queue", true, false) as Control;
        Check(queue?.IsVisibleInTree() == true && queue.FindChildren("*", "Label", true, false).OfType<Label>().Any(l =>
            l.IsVisibleInTree() && l.Text.Contains(Loc.Get(template.Name)) &&
            l.Text.Contains(Loc.Format("{0}/{1} training days", 0, days))), "queue shows the named levy with initial training progress");
        await Capture("kbt-queue-" + language);
    }

    private async Task VerifyKbtFords(DealOrForceGame game, string language)
    {
        const string id = "h1619_kbt_fords";
        var c = game.VerificationWorld;
        var player = c.Player;
        var cash = player.Treasury;
        game.Call("OpenScreen", "Decisions");
        await Wait(.65);
        if (DecisionCatalog.Find(id) is not { } opening ||
            game.FindChild("AgendaEntries", true, false) is not ItemList entries || !entries.IsVisibleInTree())
        {
            Check(false, "KBT opening decision and player agenda exist");
            await Capture("kbt-agenda-missing-" + language);
            return;
        }
        int index = Enumerable.Range(0, entries.ItemCount).FirstOrDefault(i => entries.GetItemMetadata(i).AsString() == id, -1);
        Check(index >= 0 && DecisionCatalog.Visible(c, player, opening), "KBT fords appear in the opening agenda");
        if (index < 0) return;
        entries.Select(index);
        entries.EnsureCurrentIsVisible();
        entries.EmitSignal(ItemList.SignalName.ItemSelected, index);
        await Wait(.3);
        var detail = game.FindChild("AgendaSelectedDetail", true, false);
        var button = detail?.FindChild("Decision_" + id, true, false) as Button;
        var cost = DecisionCatalog.Cost(player, opening);
        var refusal = DecisionCatalog.BlockReason(c, player, opening);
        Check((detail?.FindChild("AgendaTitle", true, false) as Label)?.Text == Loc.Get(opening.Name) &&
              (detail?.FindChild("AgendaCost", true, false) as Label)?.Text.Contains(Fmt.Money(cost)) == true &&
              cash == player.Treasury && !player.DecisionAvailableDay.ContainsKey(id), "KBT decision title and live cost before enactment");
        Check(button is { Disabled: false } && button.IsVisibleInTree() && cost > 0 && refusal.Length == 0,
            "KBT can pay for the fords after recruitment: " + refusal);
        if (button is null) return;
        for (var parent = button.GetParent(); parent is not null; parent = parent.GetParent())
            if (parent is ScrollContainer scroll) scroll.EnsureControlVisible(button);
        await Wait(.25);
        await Capture("kbt-decision-" + language);
        if (button.Disabled || !await ClickCampaignIdentity(button, "KBT ford decision")) return;
        await Wait(.3);
        Check(player.DecisionAvailableDay.ContainsKey(id) && player.Treasury == cash - cost,
            "opening decision paid once from the remaining treasury");
        foreach (var branch in new[] { "h1619_kbt_approaches", "h1619_kbt_guests" })
            Check(DecisionCatalog.Find(branch) is { } choice && DecisionCatalog.Visible(c, player, choice) &&
                choice.Chapter?.Wait(c, player) == 45 && DecisionCatalog.IsBlocked(c, player, choice),
                branch + " opens with a 45-day wait");
        await Capture("kbt-branches-" + language);
    }
}
