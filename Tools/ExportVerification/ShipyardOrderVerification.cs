// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // PrivateLateCopy has already isolated the save and paused the loaded game.
    private async Task VerifyLateShipyard(DealOrForceGame game, Campaign world)
    {
        if (world.Player is not { IsHuman: true } owner || !HasIsolatedDocuments)
            throw new InvalidOperationException("The shipyard requires a private played campaign.");
        using var shell = new UiShellScope(SettingsCatalog.Chosen("ui_shell"));
        ConfigureYardView(game);
        await CheckFleetMap(game, world);
        game.VerificationOpenRecruitmentCatalogue(-1);
        await Wait(.5);
        await ClickRecruitmentControl(game, "RecruitmentTabNavy", "naval shipyards");
        var cash = owner.Treasury;
        var count = world.Fleets.Count;
        var quote = FleetQuote.For(world, owner, new CommissionNewFleetCommand
        {
            IssuerId = owner.Id, Hulls = 5, ProvinceId = -1, Mode = MobilisationMode.Standard
        });
        Check(quote.Refusal(owner) == "" && quote.Total > quote.Advance,
            "actual cash, harbour and capacity admit the opening order");
        await CheckYardSizes(game, quote);
        Check(world.Fleets.Count == count && owner.Treasury == cash, "selecting a size only changes the quote");
        quote = await PickAnotherHomePort(game, world, owner, quote);
        CheckYardPrice(game, quote, owner);
        var credit = owner.YardPrepaid;
        await Capture("shipyard-quote");
        await ClickRecruitmentControl(game, "ShipyardCommission", "commission a squadron");
        Check(world.Fleets.Count == count + 1, "one press buys one squadron");
        if (world.Fleets.Count != count + 1) return;
        var fleet = world.Fleets.Last();
        Check(fleet.NationId == owner.Id, "squadron belongs to the buyer");
        CheckYardDelivery(fleet, quote);
        Check(owner.Treasury == cash - quote.CashNow, "only the quoted cash leaves the treasury");
        Check(Math.Abs((double)cash - owner.Treasury + credit - owner.YardPrepaid - quote.Advance) < 1e-12,
            "the first payment and the retained change reconcile with the advance");
        GD.Print(FormattableString.Invariant($"YARD_RECEIPT year={world.Date.Year} cash={cash:R} ready={quote.Ready} ordered={quote.Ordered} now={quote.CashNow:R} advance={quote.Advance:R} credit={owner.YardPrepaid:R} total={quote.Total:R} slips={quote.Rate.Slipways:R}"));
        await Capture("shipyard-fleet");
        CheckYardLaunch(game, owner, fleet);
    }

    private static void ConfigureYardView(DealOrForceGame game)
    {
        var language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") ?? "english";
        Loc.Language = language;
        SettingsCatalog.Store("language", language);
        game.Call("RefreshLocalisedText");
        game.ApplySettingChoice("ui_shell", System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") ?? "new");
    }

    private T VisibleYardControl<T>(DealOrForceGame game, string name) where T : Control
    {
        var control = game.FindChild(name, true, false) as T ?? throw new InvalidOperationException(name);
        Check(VisibleWithoutScroll(control), "visible order information: " + name);
        return control;
    }

    private async Task CheckYardSizes(DealOrForceGame game, FleetQuote quote)
    {
        await ClickRecruitmentControl(game, "ShipyardSize1", "one vessel");
        var terms = Loc.Format("yards.summary", 1, 0, Fmt.Money(quote.Advance));
        var stock = Loc.Format("yards.in_reserve", quote.ReadyInReserve);
        var single = VisibleYardControl<Label>(game, "ShipyardSummary");
        Check(quote.ReadyInReserve > 0, "a charter is available");
        Check(single.Text == terms + " · " + stock, "single ship price, zero queued and reserve count");
        await CheckPriorityOrder(game, MobilisationMode.RapidCallUp, 15, .0225f);
        await CheckPriorityOrder(game, MobilisationMode.TotalMobilisation, 30, .09f);
        await ClickRecruitmentControl(game, "RecruitmentModeStandard", "return to regular yards");
        await ClickRecruitmentControl(game, "ShipyardSize5", "five vessels");
    }

    private async Task CheckPriorityOrder(DealOrForceGame game, MobilisationMode mode, int count, float cost)
    {
        await ClickRecruitmentControl(game, "RecruitmentMode" + mode, mode.ToString());
        await ClickRecruitmentControl(game, "ShipyardSize" + count, "size " + count);
        var materials = VisibleYardControl<Label>(game, "ShipyardMaterials");
        var price = Loc.Format("yards.stability", NavalMobilisation.Percent(cost));
        Check(materials.Text.Contains(price), $"stability bill visible for {count} ships in {mode}");
        if (count == 30) await Capture("shipyard-emergency");
    }

    private async Task<FleetQuote> PickAnotherHomePort(DealOrForceGame game, Campaign world, Nation owner, FleetQuote quote)
    {
        var picker = game.FindChild("ShipyardPort", true, false) as OptionButton;
        Check(picker != null && picker.GetSelectedId() == quote.Harbour, "current home port is shown");
        if (world.ScenarioId == "1854" && owner.Tag == "PRU") return await ChooseDanzig(game, world, quote);
        if (picker == null || picker.ItemCount < 2) return quote;
        picker.Select(1);
        picker.EmitSignal(OptionButton.SignalName.ItemSelected, 1L);
        await Wait(.25);
        var selected = picker.GetSelectedId();
        Check(selected != quote.Harbour && FleetQuote.OwnPort(world, owner, selected), "second port is a controlled home harbour");
        return quote with { Harbour = selected };
    }

    private void CheckYardDelivery(Fleet fleet, FleetQuote quote)
    {
        Check(fleet.Hulls == quote.Ready, "only the ships bought up front go to sea");
        Check(fleet.HullsOrdered == quote.Ordered, "the rest enter the construction queue");
        Check(fleet.HomeProvinceId == quote.Harbour, "the selected port receives the squadron");
    }

    private void CheckYardPrice(DealOrForceGame game, FleetQuote quote, Nation owner)
    {
        var order = VisibleYardControl<Button>(game, "ShipyardCommission");
        var plan = VisibleYardControl<Label>(game, "ShipyardSummary");
        var due = VisibleYardControl<Label>(game, "ShipyardRemaining");
        Check(!order.Disabled, "order is affordable");
        Check(order.Text.Contains(Fmt.Money(quote.CashNow)), "first payment is visible");
        Check(plan.Text.Contains(Fmt.Money(quote.Total)), "total is visible before purchase");
        Check(due.Text.Contains(Fmt.Money(quote.DueLater(owner))), "remaining bill is visible before purchase");
    }

    private void CheckYardLaunch(DealOrForceGame game, Nation owner, Fleet fleet)
    {
        // Exercise actual yard debits at the saved date, without advancing an unrelated war.
        game.CommitImmediateCampaignWrite(c =>
        {
            var days = Shipbuilding.DaysToNextHull(c, fleet);
            var prior = fleet.Hulls;
            var exact = true;
            int worked = 0;
            while (worked < Math.Min(days + 1, 2000) && prior == fleet.Hulls)
            {
                var before = owner.Treasury;
                var bill = Shipbuilding.DailyCost(c, owner);
                Shipbuilding.Tick(c);
                exact &= owner.Treasury == before - bill;
                worked++;
            }
            Check(exact && fleet.Hulls > prior && days > 0 && Math.Abs(worked - days) <= 1,
                $"first paid hull joins on schedule ({worked} yard ticks, forecast {days})");
        }, refreshHud: false);
    }
}
