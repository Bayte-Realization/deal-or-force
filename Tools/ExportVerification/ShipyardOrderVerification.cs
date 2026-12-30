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
        var language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") ?? "english";
        Loc.Language = language;
        SettingsCatalog.Store("language", language);
        game.Call("RefreshLocalisedText");
        game.ApplySettingChoice("ui_shell", "new");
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
        CheckYardPrice(game, quote);
        await Capture("shipyard-quote");
        await ClickRecruitmentControl(game, "ShipyardCommission", "commission a squadron");
        var fleet = world.Fleets.LastOrDefault();
        Check(world.Fleets.Count == count + 1 && fleet?.NationId == owner.Id, "one press buys one squadron");
        CheckYardDelivery(fleet, quote);
        Check(owner.Treasury == cash - quote.Advance, "only the advance is paid");
        GD.Print(FormattableString.Invariant($"YARD_RECEIPT year={world.Date.Year} cash={cash:R} ready={quote.Ready} ordered={quote.Ordered} now={quote.Advance:R} total={quote.Total:R} slips={quote.Rate.Slipways:R}"));
        await Capture("shipyard-fleet");
        if (world.Fleets.Count == count + 1) CheckYardLaunch(game, owner, fleet);
    }

    private async Task CheckYardSizes(DealOrForceGame game, FleetQuote quote)
    {
        await ClickRecruitmentControl(game, "ShipyardSize1", "one vessel");
        Check(game.FindChild("ShipyardSummary", true, false) is Label single &&
            single.Text == Loc.Format("yards.summary", 1, 0, Fmt.Money(quote.Advance)), "one ship needs no queue");
        await ClickRecruitmentControl(game, "ShipyardSize5", "five vessels");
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
        Check(fleet != null && fleet.Hulls == quote.Ready && fleet.HullsOrdered == quote.Ordered,
            "only the ships bought up front go to sea");
        Check(fleet?.HomeProvinceId == quote.Harbour, "the selected port receives the squadron");
    }

    private void CheckYardPrice(DealOrForceGame game, FleetQuote quote)
    {
        var order = game.FindChild("ShipyardCommission", true, false) as Button;
        var plan = game.FindChild("ShipyardSummary", true, false) as Label;
        var due = game.FindChild("ShipyardRemaining", true, false) as Label;
        Check(order is { Disabled: false } && order.Text.Contains(Fmt.Money(quote.Advance)) && VisibleWithoutScroll(order),
            "first payment is visible and affordable");
        Check(plan != null && plan.Text.Contains(Fmt.Money(quote.Total)) && VisibleWithoutScroll(plan),
            "total is visible before purchase");
        Check(due != null && due.Text.Contains(Fmt.Money(quote.Remaining)) && VisibleWithoutScroll(due),
            "remaining shipyard bill is visible before purchase");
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
