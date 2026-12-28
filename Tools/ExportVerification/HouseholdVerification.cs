using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-households-only. Open both metric links, review a real weekly pass,
    // then change country in-place with the household view still on screen.
    private async Task VerifyHouseholds(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("Household verification needs isolated documents.");
        await ConfigureVerificationWindow();
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") is "english" or "russian")
        {
            Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
            game.Call("RefreshLocalisedText");
        }
        var world = game.VerificationWorld;
        game.VerificationPause();
        var poland = world.NationByTag("POL");
        world.AccessGate.EnterWrite();
        try
        {
            world.FinishStep();
            world.ConfigureSinglePlayer(poland.Id);
            world.Defines.HouseholdDynamicsEnabled = true;
            foreach (var state in world.StatesOf(poland)) state.LastHouseholdReviewDay = -1;
        }
        finally { world.AccessGate.ExitWrite(); }
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        game.VerificationSelectPlayerCountry();
        SettingsCatalog.Store("ui_shell", "new");
        game.Call("ApplySetting", "ui_shell");
        await Wait(.35);
        game.OpenNewShellEconomyWorkspace();
        await Wait(.4);
        var touch = PlatformProfile.Current?.IsTouchPrimary == true;
        var panel = game.FindChild("ShellEconomyWorkspacePanel", true, false) as Control;
        Check(panel?.IsVisibleInTree() == true && world.IsPaused, "paused economy opens for household inspection");
        if (panel is null) return;
        Control Find(string name) => panel.FindChild(name, true, false) as Control;
        string Text(string name) => Find(name) is Label label && label.IsVisibleInTree() ? label.Text : "";
        var left = Find("ShellEconomyLeftScroll") as ScrollContainer;
        if (left is null) { Check(false, "economy scroll available"); return; }
        const string output = "ShellEconomyGdpLink", needs = "ShellEconomyNeedsLink", market = "ShellHouseholdMarket";
        async Task Press(string name)
        {
            if (touch) await PressRosterTarget(Find(name) as Button, name, true);
            else await ClickCampaignIdentity(Find(name) as Button, name);
            await Wait(.15);
        }
        void CheckPlates(string stage)
        {
            CheckFits(panel, stage);
            Check(left.Size.Y >= 160 && left.GetChild<Control>(0).Size.X <= left.Size.X + 1,
                stage + " preserves the usable scroll width and height");
            var nation = world.Player;
            var slots = ConstructionCost.Limit(world, nation, world.Defines.MaxConstructionProjects);
            var sites = world.Construction.Count(p => p.NationId == nation.Id);
            var perHead = ShellCornerTelemetry.FormatGdpPerCapita(nation.Gdp, nation.Population);
            var summary = Loc.Format("shell.aaa.eco_sub_base_fmt", Fmt.Money(nation.Gdp), Fmt.People(nation.Population),
                perHead, sites, slots);
            Check(Find("ShellEconomyCountry") is Label country && country.Text == nation.DisplayName &&
                country.GetLineCount() <= country.GetVisibleLineCount() && country.AccessibilityName == nation.DisplayName &&
                country.AccessibilityDescription == summary && country.TooltipText == Ui.Tip(nation.DisplayName + "\n" + summary),
                stage + " current country and complete accessible summary");
            Check(Text(output + "Value") == Fmt.Money(nation.Gdp) && Text(needs + "Value") == perHead &&
                Text("ShellEconomyResidents") == Fmt.People(nation.Population) && Text("ShellEconomyBaseSites") == $"{sites}/{slots}",
                stage + " all four summary figures are visible without hovering");
            foreach (var id in new[] { output, needs })
            {
                var button = Find(id) as Button;
                Check(button is not null && button.IsVisibleInTree() && button.Size.Y >= 44 &&
                    button.AccessibilityName == Loc.Get(id == output ? "eco.hh.open_gdp" : "eco.hh.open_needs") &&
                    button.AccessibilityDescription.Length > button.AccessibilityName.Length &&
                    button.FocusMode == Control.FocusModeEnum.All, stage + " accessible full plate " + id);
                if (button is null) continue;
                foreach (var suffix in new[] { "Caption", "Value", "Detail" })
                {
                    var label = Find(id + suffix) as Label;
                    Check(label is not null && label.Text.Length > 0 && button.GetGlobalRect().Grow(1).Encloses(label.GetGlobalRect()) &&
                        label.GetThemeFont("font").GetStringSize(label.Text, fontSize: label.GetThemeFontSize("font_size")).X <= label.Size.X + 1,
                        $"{stage} {id} {suffix} fits: {label?.Text} bounds={label?.GetGlobalRect()}");
                }
            }
        }
        void CheckNation(Nation nation, string stage)
        {
            CheckPlates(stage);
            var data = HouseholdReading.Read(world, nation);
            var perHead = ShellCornerTelemetry.FormatGdpPerCapita(nation.Gdp, nation.Population);
            Check(Text("ShellHouseholdNation") == Loc.Format("eco.hh.title", nation.DisplayName) &&
                Text(needs + "Value") == perHead && Text("ShellHouseholdPerHead") == perHead &&
                Text("ShellHouseholdLiving") == Fmt.Percent(nation.StandardOfLiving), stage + " inspects the active country");
            string basis = !data.Coverage.HasValue ? Loc.Get("eco.hh.pending")
                : data.ReviewedResidents == data.Residents ? Loc.Format("eco.hh.review_all", Fmt.PeopleExact(data.Residents))
                : Loc.Format("eco.hh.review", Fmt.PeopleExact(data.ReviewedResidents), Fmt.PeopleExact(data.Residents));
            Check(Text("ShellHouseholdCoverage") == (data.Coverage.HasValue ? Fmt.Percent(data.Coverage.Value) : "—") &&
                Text("ShellHouseholdReview") == basis, stage + " only reports reviewed residents");
            foreach (var need in new[] { data.Food, data.Energy, data.Medicine })
                Check(Text("ShellHouseholdSupply_" + need.Good) == (need.Satisfied is float value ? Fmt.Percent(value) : "—"),
                    stage + " market satisfaction " + need.Good);
            var advice = data.MainShortage is Commodity good ? Loc.Format("eco.hh.shortage", Loc.Get(CommodityCatalog.Get(good).Name))
                : Loc.Get(data.HasMarket ? "eco.hh.ok" : "eco.hh.no_market");
            string caption = data.MainShortage is Commodity target
                ? Loc.Format("eco.hh.trade_good", Loc.Get(CommodityCatalog.Get(target).Name)) : Loc.Get("eco.hh.trade");
            Check(Text("ShellHouseholdShortage") == advice && Find(market) is Button link && link.IsVisibleInTree() &&
                link.Text == caption && link.AccessibilityName == caption && link.Size.Y >= (touch ? 44 : 32),
                stage + " remedy and market route");
            Check(Find("ShellHouseholdReport") is GridContainer grid && grid.IsVisibleInTree() &&
                grid.FindChildren("*", "Label", true, false).OfType<Label>().All(l => !l.IsVisibleInTree() ||
                    (l.GetVisibleLineCount() >= l.GetLineCount() && grid.GetGlobalRect().Grow(1).Encloses(l.GetGlobalRect()))),
                stage + " all household lines fit without clipping");
            GD.Print($"HOUSEHOLD stage={stage} tag={nation.Tag} day={world.ElapsedDays} reviewed={data.ReviewedResidents}/{data.Residents} coverage={data.Coverage} shortage={data.MainShortage} screen={game.GetViewport().GetVisibleRect().Size}");
        }

        var opening = CampaignFingerprint.Of(world);
        CheckPlates("budget");
        await Press(output);
        Check(Text("ShellEconomyWeeklyBase") == Fmt.Money(poland.Gdp / 52f) &&
            Text("ShellEconomyIncomeEstimate").Length > 0 && left.ScrollVertical == 0,
            "GDP links directly to the calculation and tax estimate");
        await Capture("household-output");
        await Press(needs);
        CheckNation(poland, "pending");
        Check(Text("ShellHouseholdCoverage") == "—", "before a review there is no invented 100% reading");
        await Capture("household-pending");
        if (touch)
        {
            var view = game.GetViewport();
            var start = left.GetGlobalTransformWithCanvas() * (left.Size * .5f);
            view.PushInput(new InputEventScreenTouch { Index = 0, Position = start, Pressed = true }, true);
            var step = new Vector2(0, -left.Size.Y * .06f);
            for (int i = 1; i <= 6; i++)
                view.PushInput(new InputEventScreenDrag { Index = 0, Position = start + step * i, Relative = step }, true);
            view.PushInput(new InputEventScreenTouch { Index = 0, Position = start + step * 6 }, true);
            await Wait(.3);
            Check(left.ScrollVertical > 0 && game.IsNewShellEconomyOpen, "swiping the report scrolls the GDP page");
        }
        await Press(output);
        Check(left.ScrollVertical == 0 && Find("ShellHouseholdReport")?.IsVisibleInTree() == false,
            "GDP plate returns to the calculation from a scrolled household report");
        await Press(needs);
        Check(CampaignFingerprint.Of(world) == opening && world.Commands.Count == 0, "reading and swiping do not alter the economy");

        async Task AdvanceDay()
        {
            world.AccessGate.EnterWrite();
            try { world.IsPaused = false; world.TickDay(); world.FinishStep(); }
            finally { world.IsPaused = true; world.AccessGate.ExitWrite(); }
            await Wait(.04);
        }
        int limit = Math.Clamp(world.Defines.EconomyTickDays + 2, 2, 30);
        for (int i = 0; i < limit && !HouseholdReading.Read(world, poland).Coverage.HasValue; i++)
            await AdvanceDay();
        game.Call("Refresh");
        await Wait(.4);
        Check(world.SimulationFault.Length == 0 && HouseholdReading.Read(world, poland).Coverage.HasValue,
            "the first real household review reached the report");
        CheckNation(poland, "reviewed");
        await Capture("household-reviewed");
        var other = world.NationByTag("DEU");
        world.AccessGate.EnterWrite();
        try { world.ConfigureSinglePlayer(other.Id); }
        finally { world.AccessGate.ExitWrite(); }
        game.VerificationSelectPlayerCountry();
        game.Call("Refresh");
        await Wait(.4);
        CheckNation(other, "switched");
        await Capture("household-switched");
        var shortageTarget = HouseholdReading.Read(world, other).MainShortage;
        Check(shortageTarget.HasValue, "the second country has a real household shortage");
        if (shortageTarget is not Commodity requested) return;
        var beforeMarket = CampaignFingerprint.Of(world);
        await Press(market);
        await Wait(.35);
        Check(!game.IsNewShellEconomyOpen && game.VerificationConstructionScreen == "Trade" &&
            world.Commands.Count == 0 && CampaignFingerprint.Of(world) == beforeMarket, "market route inspects the existing trade screen without placing orders");
        Control Trade(string name) => game.FindChild(name, true, false) as Control;
        var picker = Trade("TradeGoodPicker") as OptionButton;
        var picked = Trade("TradeSelectedGood")?.GetParent() as Control;
        var matrix = Trade("TradeMatrixScroll") as ScrollContainer;
        var details = Trade("TradeInstructionScroll") as ScrollContainer;
        var quote = other.Market[requested];
        Check(picker?.IsVisibleInTree() == true && picker.Selected >= 0 &&
            picker.GetItemText(picker.Selected) == Loc.Get(CommodityCatalog.Get(requested).Name),
            "the picker immediately displays the good named on the household button");
        Check(picked is not null && picked.GetIndex() == Array.IndexOf(CommodityCatalog.Snapshot.AllGoods, requested) &&
            matrix is not null && matrix.GetGlobalRect().Grow(1).Encloses(picked.GetGlobalRect()),
            $"the matching market row is in view: row={picked?.GetGlobalRect()} matrix={matrix?.GetGlobalRect()}");
        Check(details is not null && Trade("TradeGoodBalance") is Label balance && Trade("TradeGoodFlow") is Label flow &&
            balance.Text == TradeReading.Domestic(quote) && flow.Text == TradeReading.Foreign(quote) &&
            new Control[] { picker, balance, flow }.All(c => c is not null && c.IsVisibleInTree() &&
                details.GetGlobalRect().Grow(1).Encloses(c.GetGlobalRect())),
            $"production, demand and imports immediately visible: picker={picker?.GetGlobalRect()} flow={Trade("TradeGoodFlow")?.GetGlobalRect()} desk={details?.GetGlobalRect()}");
        Check(game.VerificationTradeReadout(out var reading), reading);
        await Capture("household-market");

        world.AccessGate.EnterWrite();
        try { world.ConfigureSinglePlayer(poland.Id); }
        finally { world.AccessGate.ExitWrite(); }
        game.VerificationSelectPlayerCountry();
        game.OpenNewShellEconomyWorkspace();
        await Wait(.3);
        await Press(needs);
        Check(HouseholdReading.Read(world, poland).MainShortage is null && Find(market) is Button general &&
            general.Text == Loc.Get("eco.hh.trade"), "returning to a supplied country clears the previous shortage link");
        var supplied = CampaignFingerprint.Of(world);
        await Press(market);
        Check(game.VerificationConstructionScreen == "Trade" && !game.IsNewShellEconomyOpen &&
            CampaignFingerprint.Of(world) == supplied && world.Commands.Count == 0, "the generic market route still works with no shortage");

        // A household can report on day five, before the first full trading week.
        // Exercise the longer summary and its budget explanation on a real settlement.
        CloseTourScreens(game);
        world.AccessGate.EnterWrite();
        try { world.ConfigureSinglePlayer(other.Id); }
        finally { world.AccessGate.ExitWrite(); }
        game.VerificationSelectPlayerCountry();
        for (int i = 0; i < limit && world.ElapsedDays < world.Defines.EconomyTickDays; i++)
            await AdvanceDay();
        Check(world.SimulationFault.Length == 0 && world.ElapsedDays >= world.Defines.EconomyTickDays &&
            other.ExportValue + other.ImportValue > 0, "a completed trading week has real route values");
        game.Call("Refresh");
        var settled = CampaignFingerprint.Of(world);
        game.Call("OpenTradeScreen");
        await Wait(.45);
        Check(game.VerificationConstructionScreen == "Trade" && CampaignFingerprint.Of(world) == settled &&
            world.Commands.Count == 0, "opening a settled market is read-only");
        Check(game.VerificationTradeReadout(out var week), week);
        await Capture("household-trade-week");
    }
}
