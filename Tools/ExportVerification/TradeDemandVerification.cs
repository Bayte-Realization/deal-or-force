// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Threading.Tasks;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // Use the ordinary starting economy and its first settlement. No edited quotes.
    private async Task VerifyTradeDemand(DealOrForceGame game)
    {
        await ConfigureVerificationWindow();
        await ConfigureTradeProfile(game);
        var world = game.VerificationWorld;
        game.VerificationPause();
        world.AccessGate.EnterWrite();
        try
        {
            world.FinishStep();
            world.ConfigureSinglePlayer(world.NationByTag("PSE").Id);
        }
        finally { world.AccessGate.ExitWrite(); }

        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        game.VerificationSelectPlayerCountry();
        if (!CommodityCatalog.TryParse("NuclearFuel", out var fuel))
        {
            Check(false, "Nuclear fuel exists in the 2024 catalogue");
            return;
        }

        await ReadPowerDemand(game, fuel, "opening");
        CloseTourScreens(game);
        await AdvanceTradeWeek(world);
        game.Call("Refresh");
        await ReadPowerDemand(game, fuel, "settled");
    }

    private async Task ConfigureTradeProfile(DealOrForceGame game)
    {
        var language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") ?? "english";
        Loc.Language = language;
        game.Call("RefreshLocalisedText");
        var shell = System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") == "classic" ? "classic" : "new";
        game.ApplySettingChoice("ui_shell", shell);
        await Wait(.35);
        Check(game.IsNewShellActive == (shell == "new") && Loc.Language == language, $"trade in {shell}, {language}");
    }

    private async Task AdvanceTradeWeek(Campaign world)
    {
        int limit = Math.Clamp(world.Defines.EconomyTickDays + 2, 2, 30);
        for (int i = 0; i < limit && world.TradeRoutesDay <= 0; i++)
        {
            world.AccessGate.EnterWrite();
            try { world.IsPaused = false; world.TickDay(); world.FinishStep(); }
            finally { world.IsPaused = true; world.AccessGate.ExitWrite(); }
            await Wait(.04);
        }
        Check(world.SimulationFault.Length == 0 && world.TradeRoutesDay > 0, "a completed market week supplies the second reading");
    }

    private async Task ReadPowerDemand(DealOrForceGame game, Commodity fuel, string phase)
    {
        var world = game.VerificationWorld;
        var before = CampaignFingerprint.Of(world);
        game.Call("OpenTradeScreen");
        await Wait(.4);
        var picker = game.FindChild("TradeGoodPicker", true, false) as OptionButton;
        if (!await SelectMarketGood(picker, fuel)) return;
        var info = game.FindChild("TradeDemandInfo", true, false) as Button;
        var note = game.FindChild("TradeDemandNote", true, false) as Label;
        var quote = world.Player.Market[fuel];
        if (!CheckDemandControl(info, note, quote)) return;

        var position = picker.GetGlobalRect();
        await PressDemandInfo(info);
        Check(note.IsVisibleInTree() && note.Text == Loc.Get("trade.urban_power." + phase),
            phase + " explains the source and date of demand");
        CheckDemandLayout(game, note, quote);
        CheckTradeFrame(game, info, picker);
        Check(game.VerificationTradeReadout(out var report), report);
        await Capture("urban-power-" + phase);
        await PressDemandInfo(info);
        Check(!note.IsVisibleInTree(), "a second press closes the explanation");
        await PressDemandInfo(info);
        await SelectMarketGood(picker, Commodity.Food);
        Check(!info.IsVisibleInTree() && !note.IsVisibleInTree(), "food leaves no stale explanation");
        Check(picker.GetGlobalRect().IsEqualApprox(position), "changing goods preserves the picker position");
        Check(CampaignFingerprint.Of(world) == before && world.Commands.Count == 0, "reading trade places no order");
    }

    private void CheckTradeFrame(DealOrForceGame game, Button info, OptionButton picker)
    {
        var panel = (Control)game.FindChild("TradeWorkspacePanel", true, false);
        var close = (Control)panel.FindChild("TradeClose", true, false);
        var view = game.GetViewport().GetVisibleRect().Grow(1);
        var scroll = (ScrollContainer)panel.FindChild("TradeInstructionScroll", true, false);
        var area = scroll.GetGlobalRect().Grow(1);
        Check(view.Encloses(panel.GetGlobalRect()), $"trade panel {panel.GetGlobalRect()} fits {view}");
        Check(close.IsVisibleInTree() && view.Encloses(close.GetGlobalRect()), "trade close button fits");
        Check(area.Encloses(info.GetGlobalRect()) && area.Encloses(picker.GetGlobalRect()),
            $"trade help {info.GetGlobalRect()} and picker {picker.GetGlobalRect()} fit in {area}");
    }

    private bool CheckDemandControl(Button info, Label note, MarketQuote quote)
    {
        GD.Print($"POWER_NOTE demand={quote.Demand:G7} imports={quote.Imports:G7} shown={TradeReading.Quantity(quote.Demand)}");
        var ready = info is { Disabled: false, Visible: true } && note is { Visible: false };
        Check(ready, "urban demand has a visible button and a closed explanation");
        if (!ready) return false;
        int target = PlatformProfile.Current?.IsTouchPrimary == true ? 48 : 34;
        Check(info.IsVisibleInTree() && Math.Min(info.Size.X, info.Size.Y) >= target && !string.IsNullOrEmpty(info.AccessibilityDescription),
            $"demand information target fits {target} with accessible text");
        Check(quote.Demand > 0 && TradeReading.Quantity(quote.Demand) != TradeReading.Quantity(0), "the opening demand is visible");
        return true;
    }

    private void CheckDemandLayout(DealOrForceGame game, Label note, MarketQuote quote)
    {
        var scroll = (ScrollContainer)game.FindChild("TradeInstructionScroll", true, false);
        var view = scroll.GetGlobalRect().Grow(1);
        var balance = (Label)game.FindChild("TradeGoodBalance", true, false);
        var flow = (Label)game.FindChild("TradeGoodFlow", true, false);
        Check(balance.Text == TradeReading.Domestic(quote) && flow.Text == TradeReading.Foreign(quote),
            "the explanation leaves quantities and unit price intact");
        foreach (var item in new[] { balance, flow, note })
            Check(view.Encloses(item.GetGlobalRect()), $"{item.Name} at {item.GetGlobalRect()} remains readable in {view}");
    }

    private async Task<bool> SelectMarketGood(OptionButton picker, Commodity good)
    {
        int index = Array.IndexOf(CommodityCatalog.Snapshot.AllGoods, good);
        if (picker == null || (uint)index >= (uint)picker.ItemCount)
        {
            Check(false, "trade picker lists " + good);
            return false;
        }
        picker.Select(index);
        picker.EmitSignal(OptionButton.SignalName.ItemSelected, index);
        await Wait(.2);
        Check(picker.GetItemText(index) == Loc.Get(CommodityCatalog.Get(good).Name), "selected " + good);
        return true;
    }

    private async Task PressDemandInfo(Button button)
    {
        if (PlatformProfile.Current?.IsTouchPrimary == true) await PressRosterTarget(button, "TradeDemandInfo", true);
        else await ClickCampaignIdentity(button, "TradeDemandInfo");
        await Wait(.16);
    }
}
