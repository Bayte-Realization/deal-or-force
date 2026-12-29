using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-economy-cause-only. A real order, tax decision and economic
    // closing in an isolated game, without opening settings or writing a save.
    private async Task VerifyEconomyCause(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("Economy verification needs isolated documents.");
        await ConfigureVerificationWindow();
        var language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
        if (language is not null && Loc.Languages.Contains(language, StringComparer.Ordinal))
        {
            Loc.Language = language;
            game.Call("RefreshLocalisedText");
        }
        var world = game.VerificationWorld;
        game.VerificationPause();
        VerifyWorkshopEstimates();
        var n = world.NationByTag("POL");
        var state = world.States.First(s => s.Id == "pl_sl");
        world.AccessGate.EnterWrite();
        try
        {
            world.FinishStep();
            world.ConfigureSinglePlayer(n.Id);
            world.Commands.Enqueue(new QueueConstructionCommand
                { IssuerId = n.Id, StateMapIndex = state.MapIndex, Building = BuildingKind.CivilianIndustry });
            world.Commands.ApplyAll(world);
        }
        finally { world.AccessGate.ExitWrite(); }
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        game.VerificationSelectPlayerCountry();
        SettingsCatalog.Store("ui_shell", "new");
        game.Call("ApplySetting", "ui_shell");
        await Wait(.35);
        Check(world.IsPaused && world.Construction.Any(p => p.NationId == n.Id && p.StateMapIndex == state.MapIndex),
            "paused Poland has a civilian factory under construction in Silesia");
        game.OpenNewShellEconomyWorkspace();
        await Wait(.35);
        var panel = game.FindChild("ShellEconomyWorkspacePanel", true, false) as Control;
        Check(panel?.IsVisibleInTree() == true, "economy workspace opens");
        if (panel is null) return;
        Control Find(string name) => panel.FindChild(name, true, false) as Control;
        string Text(string name) => Find(name) is Label l && l.IsVisibleInTree() ? l.Text : "";
        async Task<bool> Press(string name) => await ClickCampaignIdentity(Find(name) as Button, name);
        bool AtWar() => Warfare.OpenWars(world).Any(w => !w.Ended && w.Involves(n.Id));
        BudgetReading Statement() => BudgetReading.Of(n, n.Gdp / 52f, AtWar());
        static string Amount(float n, bool signed = false) => BudgetBreakdownAdapter.WeeklyMoney(n, signed);
        void CheckLayout(string stage)
        {
            GD.Print($"ECONOMY_LAYOUT stage={stage} canvas={game.GetViewport().GetVisibleRect().Size} " +
                $"panel={panel.GetGlobalRect()} min={panel.GetCombinedMinimumSize()} " +
                $"left={Find("ShellEconomyLeftScroll")?.GetCombinedMinimumSize()} right={Find("ShellEconomyRightScroll")?.GetCombinedMinimumSize()}");
            CheckFits(panel, stage);
            Check(Find("CloseShellEconomyWorkspace") is Button close && game.GetViewport().GetVisibleRect().Encloses(close.GetGlobalRect()),
                stage + " close control is fully on screen");
            foreach (var side in new[] { "Left", "Right" })
            {
                var scroll = Find("ShellEconomy" + side + "Scroll") as ScrollContainer;
                Check(scroll is not null && scroll.Size.Y >= 160 &&
                    panel.GetGlobalRect().Grow(1).Encloses(scroll.GetGlobalRect()) &&
                    scroll.GetChild<Control>(0).Size.X <= scroll.Size.X + 1,
                    stage + " " + side + " column has no horizontal clipping");
            }
        }
        var before = CampaignFingerprint.Of(world);
        var initial = Statement();
        CheckLayout("budget");
        CheckEconomicHeader(panel, "ShellEconomy", 6);
        if (!await Press("ShellEconomyIncomeLink")) return;
        await Wait(.15);
        CheckLayout("output");
        Check(Text("ShellEconomyWeeklyBase") == Fmt.Money(n.Gdp / 52f) &&
            Text("ShellEconomyIncomeEstimate") == Amount(initial.PlannedRevenue) &&
            Text("ShellEconomyIncomeDelta") == Amount(
                BudgetCore.Evaluate(n, n.Gdp / 52f * 1.01f, AtWar()).Revenue - initial.PlannedRevenue, true),
            "the GDP base and one-percent example reconcile to the budget calculation");
        Check(Text("ShellEconomySiteCost").Contains(Amount(ConstructionQueue.Bill(world, n, 1f)), StringComparison.Ordinal),
            "the seven-day construction bill matches the actual queue");
        var siteRow = -1;
        for (var i = 0; i < 3; i++)
        {
            var button = Find("ShellEconomyRegion_" + i) as Button;
            var region = world.StatesOf(n).FirstOrDefault(s => button?.Text == s.DisplayName + " ›");
            Check(region is not null && Text("ShellEconomyRegionGdp_" + i) == Fmt.Money(RegionalStatistics.EstimatedGdp(world, region)),
                "regional GDP agrees with the dossier for " + region?.DisplayName);
            if (region == state) siteRow = i;
        }
        Check(siteRow >= 0, "Silesia is among three regions");
        await Capture("economy-cause");
        if (Find("ShellEconomyLeftScroll") is ScrollContainer left)
        {
            left.EnsureControlVisible(Find("ShellEconomySiteCost"));
            await Wait(.15);
            Check(left.GetGlobalRect().Grow(1).Encloses(Find("ShellEconomySiteCost").GetGlobalRect()),
                "the construction note is reachable below the regions");
            await Capture("economy-regions");
        }
        if (!await Press("ShellEconomyIncomeLink")) return;
        Check(before == CampaignFingerprint.Of(world), "inspecting estimates is read-only");
        var line = BudgetCore.Find("income_tax");
        var original = BudgetCore.RateOf(n, line);
        var rate = Math.Min(line.Maximum, original + .05f);
        var cash = n.Treasury;
        var closedDay = n.LedgerClosedDay;
        if (!await Press("ShellEconomyRateName_income_tax")) return;
        if (Platform.PlatformProfile.Current?.IsTouchPrimary == true)
            Check(panel.FindChildren("ShellEconomyRateName_*", "Button", true, false).OfType<Button>().All(b =>
                b.Size.Y >= 44 && !b.ClipText), "tax and spending captions wrap at touch size");
        var up = panel.FindChildren("*", "Button", true, false).OfType<Button>()
            .FirstOrDefault(b => b.IsVisibleInTree() && b.Text == Fmt.Pc("+5%"));
        if (!await ClickCampaignIdentity(up, "income tax plus five percentage points")) return;
        var changed = Statement();
        var revenueDelta = changed.PlannedRevenue - initial.PlannedRevenue;
        Check(BudgetCore.RateOf(n, line) == rate && rate != original && n.Treasury == cash &&
            Text("ShellEconomyRateImpact").Contains(Amount(revenueDelta, true), StringComparison.Ordinal) &&
            Text("ShellEconomyRateReport") == Loc.Format("eco.cause.waiting", Amount(changed.PlannedRevenue)),
            "one real tax decision changes the estimate and leaves cash untouched");
        CheckLayout("tax change");
        await Capture("economy-rate-change");

        var limit = Math.Clamp(world.Defines.EconomyTickDays + 1, 2, 30);
        for (var i = 0; i < limit && n.LedgerClosedDay == closedDay && world.SimulationFault.Length == 0; i++)
        {
            world.AccessGate.EnterWrite();
            try
            {
                world.IsPaused = false;
                world.TickDay();
                world.FinishStep();
            }
            finally
            {
                world.IsPaused = true;
                world.AccessGate.ExitWrite();
            }
            await Wait(.04);
        }
        game.Call("Refresh");
        await Wait(.4);
        var settled = Statement();
        Check(n.LedgerClosedDay > closedDay && world.SimulationFault.Length == 0,
            "the player's budget really settled");
        Check(Text("ShellEconomyWeeklyRevenue") == BudgetBreakdownAdapter.WeeklyMoney(settled.Revenue, full: true) &&
            Text("ShellEconomyRateReport") == Loc.Format("eco.cause.report", Amount(settled.Revenue),
                Amount(settled.Revenue - changed.PlannedRevenue, true)),
            "the new report shows actual receipts separately from the estimate");
        GD.Print(FormattableString.Invariant(
            $"ECONOMY_CAUSE lang={Loc.Language} canvas={game.GetViewport().GetVisibleRect().Size} day={n.LedgerClosedDay} rate={original:R}->{rate:R} before={initial.PlannedRevenue:R} estimated={changed.PlannedRevenue:R} actual={settled.Revenue:R}"));
        await Capture("economy-rate-report");
        if (!await Press("ShellEconomyIncomeLink")) return;
        var target = panel.FindChildren("ShellEconomyRegion_*", "Button", true, false).OfType<Button>()
            .FirstOrDefault(b => b.Text == state.DisplayName + " ›");
        var projects = world.Construction.Count;
        var funds = n.Treasury;
        if (!await ClickCampaignIdentity(target, "open Silesian construction from the GDP readout")) return;
        await Wait(.25);
        var selector = game.FindChild("ShellConstructionRegionSelect", true, false) as OptionButton;
        CheckEconomicHeader(game, "ShellConstruction", 5);
        Check(selector?.IsVisibleInTree() == true && selector.GetSelectedId() == state.MapIndex &&
            world.Construction.Count == projects && n.Treasury == funds, "region link selects the correct site without ordering another building");
        Check(game.FindChild("ShellConstructionTitle", true, false) is Label title && title.Text == Loc.Get("shell.tab_build") &&
            game.FindChild("ShellBuildCat_Industry", true, false) is Button industry && industry.Text == Loc.Get("shell.ws.build.cat_industry") &&
            game.FindChild("ShellConstructionSearch", true, false) is LineEdit search && search.PlaceholderText == Loc.Get("shell.ws.build.search_placeholder"),
            "construction header, category and search use the active language");
        var result = ConstructionRoiEstimate.Evaluate(world, n, state, BuildingKind.CivilianIndustry);
        if (result.DemandCoverage is < .60f && result.WeeklyCommodityValueAddedDelta > result.WeeklyServicesValueAddedDelta)
        {
            var warning = Loc.Format("works.sales.low", Fmt.Percent(result.DemandCoverage.Value));
            var factory = game.FindChild("ShellBuildCard_CivilianIndustry", true, false);
            Check(factory?.FindChildren("*", "Label", true, false).OfType<Label>().Count(l => l.Text == warning) == 1 &&
                  game.FindChild("ShellFactoryRevenue", true, false) is null,
                "low demand is explained once, without promising tax revenue on unsold goods");
            await Capture("economy-region-demand");
            // Exercise the revenue branch as well, keeping the market change inside this isolated fixture.
            var originalDemand = n.Market.Values.Select(q => (Quote: q, q.Demand)).ToArray();
            try
            {
                game.CommitImmediateCampaignWrite(_ =>
                {
                    foreach (var item in originalDemand) item.Quote.Demand = item.Quote.Made + 1_000_000;
                }, refreshHud: false);
                var industryTab = game.FindChild("ShellBuildCat_Industry", true, false) as Button;
                if (!await ClickCampaignIdentity(industryTab, "show the factory with all marginal output covered")) return;
                await Wait(.3);
                result = ConstructionRoiEstimate.Evaluate(world, n, state, BuildingKind.CivilianIndustry);
                Check(result.DemandCoverage is >= .999f, "the second case has enough buyers for all additional output");
            }
            finally
            {
                game.CommitImmediateCampaignWrite(_ =>
                {
                    foreach (var item in originalDemand) item.Quote.Demand = item.Demand;
                }, refreshHud: false);
            }
        }
        var output = result.WeeklyValueAddedDelta;
        var extra = BudgetCore.Evaluate(n, n.Gdp / 52f + output, AtWar()).Revenue - settled.PlannedRevenue;
        var estimate = game.FindChild("ShellFactoryRevenue", true, false) as Label;
        Check(estimate is not null && estimate.Text == Loc.Format("eco.cause.factory", Amount(extra, true)) &&
            extra > 0 && extra < output, "factory value added is not displayed as tax revenue");
        GD.Print(FormattableString.Invariant($"FACTORY_CAUSE output={output:R} revenue={extra:R}"));
        if (estimate is not null && game.FindChild("ShellConstructionCatalogScroll", true, false) is ScrollContainer catalogue)
        {
            catalogue.EnsureControlVisible(estimate);
            await Wait(.15);
            Check(catalogue.GetGlobalRect().Grow(1).Encloses(estimate.GetGlobalRect()),
                "the complete revenue estimate fits in the construction list");
        }
        await Capture("economy-region-construction");
    }

    private void CheckEconomicHeader(Node root, string prefix, int count)
    {
        var title = root.FindChild(prefix + "Title", true, false) as Label;
        Check(title is not null && title.IsVisibleInTree() && !string.IsNullOrWhiteSpace(title.Text) &&
              title.Size.Y >= title.GetLineHeight() && GetViewport().GetVisibleRect().Grow(1).Encloses(title.GetGlobalRect()),
            $"{prefix} shows the heading '{title?.Text}' at {title?.GetGlobalRect()}");
        CheckEconomicClose(root.FindChild("Close" + prefix + "Workspace", true, false) as Button);
        if (Platform.PlatformProfile.Current?.IsTouchPrimary != true) return;
        var bar = root.FindChild(prefix + "Tabs", true, false) as HBoxContainer;
        var buttons = bar?.GetChildren().OfType<Button>().ToArray() ?? Array.Empty<Button>();
        Check(buttons.Length == count, $"{prefix} has all {count} tabs");
        foreach (var button in buttons) CheckEconomicTab(button);
    }

    private void CheckEconomicClose(Button close)
    {
        var minimum = Platform.PlatformProfile.Current?.IsTouchPrimary == true ? 44 : 34;
        Check(close is { Disabled: false } && close.IsVisibleInTree() &&
            close.Size.X >= minimum && close.Size.Y >= minimum &&
            GetViewport().GetVisibleRect().Grow(1).Encloses(close.GetGlobalRect()),
            $"Close target {close?.Name} fits the screen and measures at least {minimum} on both axes");
    }

    private void CheckEconomicTab(Button tab)
    {
        var text = tab.GetThemeFont("font").GetStringSize(tab.Text, fontSize: tab.GetThemeFontSize("font_size"));
        var expected = text.X + tab.GetThemeStylebox("normal").GetMinimumSize().X;
        Check(tab.IsVisibleInTree() && tab.Size.Y >= 44 && tab.Size.X + 1 >= expected,
            $"economic tab '{tab.Text}' needs {expected:0.#} px at {tab.GetGlobalRect()}");
    }

    // Keep the small-country checks independent of the player's economy and map.
    private void VerifyWorkshopEstimates()
    {
        const BuildingKind plant = BuildingKind.CivilianIndustry;
        var world = new Campaign(5, new Defines
        {
            StartYear = 2024, FirstIndustryGdpShare = .012f, MaxConstructionProjects = 3
        });
        var owner = world.AddNation(new Nation
        {
            Id = 1, MapIndex = 1, Tag = "TST", Name = "Test", Population = 10_000,
            Gdp = 1f, Treasury = .2f, EmployedShare = 1f, OutputScale = .01f
        });
        var state = new ScenarioState
        {
            Id = "test", MapIndex = 1, NationMapIndex = 1, Population = owner.Population, Urbanization = .5f
        };
        world.States.Add(state);
        world.InvalidateStateIndex();
        foreach (var good in CommodityCatalog.All)
            owner.Market[good] = new MarketQuote { Commodity = good, Price = CommodityCatalog.Get(good).BasePrice, Demand = 1000f };

        var site = new RegionalBuildSite(world, owner, state);
        var first = ConstructionCost.Quote(world, owner, state, plant);
        Check(first.LocalContribution > 0 && first.LevelSize is > 0f and < 1f, "a small first site has local funding");
        CheckWorkshopReturn(site);
        CheckRegionalBatch(site, 3, first.Cost + 2f * first.Standard);

        // A partly paid order from a save without a workshop size is a full plant.
        var old = new ConstructionProject
        {
            Id = 1, NationId = owner.Id, StateMapIndex = state.MapIndex, Building = plant,
            Cost = .08f, Paid = .02f, DurationDays = 30, ProgressDays = 8
        };
        world.Construction.Add(old);
        state.Population = owner.Population = 20_000;
        var next = ConstructionCost.Quote(world, owner, state, plant);
        Check(next.LevelSize > first.LevelSize && next.Cost == next.Standard,
            "an unfinished older order reserves the grant while the next site uses current labour");
        CheckWorkshopReturn(site);
        CheckRegionalBatch(site, 2, next.Cost + next.Standard);
        Check(old.Cost == .08f && old.Paid == .02f && old.Size == 1f,
            "quoting the next workshop preserves the older contract");

        state.Population = owner.Population = 20;
        CheckWorkshopReturn(site);
        var tiny = ConstructionRoiHelper.Evaluate(world, owner, state, plant);
        Check(tiny.WeeklyValueAdded is > 0f and <= .0000005f &&
            tiny.CompactLine.Contains(Fmt.ContractMoney(tiny.WeeklyValueAdded), StringComparison.Ordinal),
            "a positive weekly return smaller than the compact currency unit does not read as zero");
    }

    private void CheckWorkshopReturn(RegionalBuildSite site)
    {
        var (world, owner, state) = site;
        const BuildingKind plant = BuildingKind.CivilianIndustry;
        var model = ConstructionRoiEstimate.Evaluate(world, owner, state, plant);
        var card = ConstructionRoiHelper.Evaluate(world, owner, state, plant);
        Check(model.WeeklyValueAddedDelta is > 0f and < .0005f && card.HasMarketValue &&
            card.WeeklyValueAdded == model.WeeklyValueAddedDelta && card.PaybackYears == model.PaybackYears &&
            card.AnnualReturnRate == model.WeeklyValueAddedDelta * 52f / model.ConstructionCost &&
            card.Jobs == BuildingEraPresentation.PreviewJobs(world, owner, state, plant).Added,
            "small workshop earnings, payback and jobs match the simulation");
    }

    private void CheckRegionalBatch(RegionalBuildSite site, int quantity, float expected)
    {
        var (world, owner, state) = site;
        var rows = new VBoxContainer();
        try
        {
            var ctx = new ShellContext { RegionBuildCategory = ConstructionCategory.Industry, IsObserverMode = () => false };
            var feedback = new Label();
            rows.AddChild(feedback);
            ShellRegionBuildTabView.PopulateBuildRows(ctx, rows, feedback, world, owner, state, "", null);
            var card = rows.FindChild("RegionBuilding_CivilianIndustry", true, false);
            var batch = card?.FindChildren("*", "Button", true, false).OfType<Button>()
                .FirstOrDefault(b => b.Text == "×" + quantity);
            string total = Loc.Format("works.batch.total", quantity, Fmt.Money(expected));
            Check(batch is { Disabled: false } && batch.TooltipText.StartsWith(Ui.Tip(total), StringComparison.Ordinal),
                "regional batch button quotes the full order with the grant used at most once");
            if (quantity == 2)
            {
                world.Defines.MaxConstructionProjects++;
                int before = world.Construction.Count;
                batch?.EmitSignal(BaseButton.SignalName.Pressed);
                Check(world.Construction.Count - before == quantity,
                    "opening another slot does not increase the two-site order shown on the button");
            }
        }
        finally { rows.Free(); }
    }
}
