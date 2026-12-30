using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private VBoxContainer _economyBuildRows;
    private VBoxContainer _economyMarketRows;
    private VBoxContainer _buildingCatalogRows;
    private VBoxContainer _constructionQueueRows;
    private VBoxContainer _marketTableRows;
    private OptionButton _constructionRegion;
    private HFlowContainer _economyDesk;
    private Button _deskWeek;
    private Button _deskTreasury;
    private Button _deskGood;
    private Button _deskSites;
    private Commodity _deskGoodId;
    private bool _deskHasGood;
    private LineEdit _buildingSearch;
    private LineEdit _marketSearch;
    private CheckButton _shortagesOnly;
    private bool _updatingConstructionRegion;

    private void BuildEconomyWorkbench(VBoxContainer parent)
    {
        _economyControls = new VBoxContainer { Visible = false };
        parent.AddChild(_economyControls);
        _economyBuildRows = new VBoxContainer();
        _economyBuildRows.AddThemeConstantOverride("separation", 10);
        _economyControls.AddChild(_economyBuildRows);
        SectionRule(_economyBuildRows, "Build in region");
        _constructionRegion = new OptionButton { Name = "ConstructionRegion", FitToLongestItem = false, CustomMinimumSize = new Vector2(0, 36) };
        _constructionRegion.ItemSelected += index =>
        {
            if (_updatingConstructionRegion) return;
            _selectedState = _campaign.States.FirstOrDefault(state => state.MapIndex == _constructionRegion.GetItemId((int)index));
            RefreshBuildingCatalog();
        };
        _economyBuildRows.AddChild(_constructionRegion);
        _constructionStatus = Title("", 13, Ui.Colour("text.body_soft"));
        _economyBuildRows.AddChild(_constructionStatus);
        var queueFrame = new PanelContainer
        {
            Name = "ConstructionQueueFrame",
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        queueFrame.SetMeta("atlas_section_ground", "surface.inset");
        queueFrame.AddThemeStyleboxOverride("panel", AtlasSurfaceSkin.Section("surface.inset"));
        AtlasSurfaceSkin.Attach(queueFrame, AtlasSurfaceSkin.Level.Inset, "surface.inset");
        _economyBuildRows.AddChild(queueFrame);
        var queueScroll = new ScrollContainer
        {
            Name = "ConstructionQueueScroll", SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, Math.Clamp(InterfaceSkin.Metric("construction.queue_height", 190), 100, 360)),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        queueFrame.AddChild(queueScroll);
        _constructionQueueRows = new VBoxContainer { Name = "ConstructionQueue", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        queueScroll.AddChild(_constructionQueueRows);
        _buildingSearch = ShellSearch("Search buildings…", "BuildingSearch");
        _buildingSearch.TextChanged += _ => RefreshBuildingCatalog();
        _economyBuildRows.AddChild(_buildingSearch);
        _buildingCatalogRows = new VBoxContainer { Name = "BuildingCatalog" };
        _buildingCatalogRows.AddThemeConstantOverride("separation", 6);
        _economyBuildRows.AddChild(_buildingCatalogRows);

        _economyMarketRows = new VBoxContainer();
        _economyMarketRows.AddThemeConstantOverride("separation", 10);
        _economyControls.AddChild(_economyMarketRows);
        _marketStatus = Title("", 13, Ui.Colour("text.body_soft"));
        _economyMarketRows.AddChild(_marketStatus);
        _marketSearch = ShellSearch("Search goods…", "MarketSearch");
        _marketSearch.TextChanged += _ => RefreshMarketTable();
        _economyMarketRows.AddChild(_marketSearch);
        _shortagesOnly = new CheckButton { Name = "ShortagesOnly", Text = Tr("Shortages only") };
        _shortagesOnly.SetMeta(LocSourceMeta, "Shortages only");
        _shortagesOnly.SetMeta(LocAppliedMeta, _shortagesOnly.Text);
        _shortagesOnly.Toggled += _ => RefreshMarketTable();
        _economyMarketRows.AddChild(_shortagesOnly);
        _marketTableRows = new VBoxContainer { Name = "MarketTable" };
        _marketTableRows.AddThemeConstantOverride("separation", 6);
        _economyMarketRows.AddChild(_marketTableRows);

        _economyDesk = new HFlowContainer
        {
            Name = "EconomyDesk", Visible = false, SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _economyDesk.AddThemeConstantOverride("h_separation", 6);
        _economyDesk.AddThemeConstantOverride("v_separation", 6);
        _deskWeek = DeskButton("Week", () => OpenEconomyTab("Budget"), "Open the week's taxes and spending.");
        _deskTreasury = DeskButton("Treasury", () => OpenEconomyTab("Finance"), "Open the treasury and the debt.");
        _deskGood = DeskButton("Market", OpenDeskGood, "Open this good on the market.");
        _deskSites = DeskButton("Sites", () => OpenEconomyTab("Construction"), "Open the construction queue.");
        parent.AddChild(_economyDesk);
        parent.MoveChild(_economyDesk, _economyControls.GetIndex());
    }

    private Button DeskButton(string label, System.Action open, string tip)
    {
        var button = ActionButton(label, () =>
        {
            open();
            if (label != "Market") PlayStrategicCue("ui_select");
        }, 0, 34);
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        button.ClipText = true;
        button.AddThemeFontSizeOverride("font_size", Ui.Text((int)Ui.Metric("ui.font.button", 12)));
        button.AddThemeFontOverride("font", PresentationFonts.Tabular());
        Tip(button, tip);
        _economyDesk.AddChild(button);
        return button;
    }

    private void OpenDeskGood()
    {
        OpenEconomyTab("Market");
        if (_deskHasGood && _marketSearch is not null)
        {
            var name = Tr(CommodityCatalog.Get(_deskGoodId).Name);
            _marketSearch.Text = name;
            _marketSearch.CaretColumn = name.Length;
            _shortagesOnly.ButtonPressed = false;
            RefreshMarketTable();
        }
        var shortOf = _deskHasGood && _campaign?.Player?.Market.GetValueOrDefault(_deskGoodId) is { IsShortage: true };
        PlayStrategicCue(shortOf ? "event_alert" : "ui_select");
    }

    private Nation InspectedEconomyWorkbenchNation() =>
        ObserverUiRules.ResolveInspectedNation(_campaign, _selectedNation, preferLanded: true);

    private void RefreshEconomyDesk()
    {
        if (_economyDesk is null || InspectedEconomyWorkbenchNation() is not { } player) return;
        var settled = _campaign.ElapsedDays >= _campaign.Defines.EconomyTickDays || player.Budget.HasEntries;
        SetDeskCaption(_deskWeek, Simulation.Loc.Format("Week {0}", settled ? SignedMoney(player.WeeklyBalance) : "—"));
        SetDeskCaption(_deskTreasury, Simulation.Loc.Format("Treasury {0}", Fmt.Money(player.Treasury)));
        var worst = HistoricalMarkets.Quotes(_campaign, player).OrderBy(quote => quote.Satisfaction).ThenBy(quote => quote.Commodity).FirstOrDefault();
        _deskHasGood = worst is not null;
        if (worst is not null)
        {
            _deskGoodId = worst.Commodity;
            SetDeskCaption(_deskGood, Simulation.Loc.Format("{0} {1:P0}", Tr(CommodityCatalog.Get(worst.Commodity).Name), worst.Satisfaction));
        }
        else SetDeskCaption(_deskGood, Tr("Market"));
        var sites = _campaign.Construction.Count(project => project.NationId == player.Id);
        SetDeskCaption(_deskSites, Simulation.Loc.Format("Sites {0}/{1}", sites, ConstructionCost.Limit(_campaign, player, _campaign.Defines.MaxConstructionProjects)));
    }

    /// <summary>
    /// A desk button's caption is a NUMBER - a treasury, a weekly balance, a market share - and
    /// a clipped number is not a shortened number, it is a different one: "$184.8B" cut to fit a
    /// narrow button reads "$18". So the button is measured against the text it actually holds
    /// and given that width, rather than clipped to whatever the row happened to leave it. A row
    /// that then does not fit wraps, because the desk is a flow container - which is the honest
    /// way to run out of room, instead of quietly changing what the figure says.
    /// </summary>
    private static void SetDeskCaption(Button button, string caption)
    {
        if (button is null) return;
        button.Text = caption;
        button.SetMeta(LocAppliedMeta, caption);
        var font = button.GetThemeFont("font");
        if (font is null) return;
        var fontSize = button.GetThemeFontSize("font_size");
        var width = font.GetStringSize(caption, HorizontalAlignment.Left, -1, fontSize).X;
        button.ClipText = false;
        button.CustomMinimumSize = new Vector2(MathF.Ceiling(width) + 22f, button.CustomMinimumSize.Y);
    }

    private LineEdit ShellSearch(string hint, string name)
    {
        var field = new LineEdit { Name = name, PlaceholderText = Tr(hint), CustomMinimumSize = new Vector2(0, 34) };
        field.SetMeta(LocHintMeta, hint);
        return field;
    }

    private void RefreshEconomyWorkbench()
    {
        if (InspectedEconomyWorkbenchNation() is not { } player) return;
        RefreshEconomyDesk();
        _marketStatus.Text = Simulation.Loc.Format("Market access {0:P0} · trade {1}", player.MarketAccess, SignedMoney(player.WeeklyTradeBalance));
        _updatingConstructionRegion = true;
        _constructionRegion.Clear();
        foreach (var region in _campaign.StatesOf(player).Where(region => !LakeRegions.IsWaterState(region))
                     .OrderBy(region => region.DisplayName, StringComparer.CurrentCultureIgnoreCase).ThenBy(region => region.MapIndex))
            _constructionRegion.AddItem(region.DisplayName, region.MapIndex);
        var index = _selectedState is null ? -1 : _constructionRegion.GetItemIndex(_selectedState.MapIndex);
        _constructionRegion.Select(index);
        _updatingConstructionRegion = false;
        if (_dossierTab == "Construction") RefreshBuildingCatalog();
        if (_dossierTab == "Market") RefreshMarketTable();
    }

    private void RefreshBuildingCatalog()
    {
        if (InspectedEconomyWorkbenchNation() is not { } player || _buildingCatalogRows is null) return;
        RefreshConstructionQueue();
        ClearRuntimeChildren(_buildingCatalogRows);
        var hasRegion = _selectedState is not null && _selectedState.NationMapIndex == player.MapIndex
            && !LakeRegions.IsWaterState(_selectedState);
        // What a building would do is a question about a place - what lies under it, whether it
        // is on the water - so with no region of one's own selected the cards answer for the
        // capital, and say so.
        var where = hasRegion ? _selectedState : _campaign.States.FirstOrDefault(state =>
            state.MapIndex == player.CapitalStateMapIndex && state.NationMapIndex == player.MapIndex);
        var outputFactor = where is null ? 1f : MarketSystem.RegionOutputFactor(_campaign, player, where);
        foreach (var kind in BuildingCatalog.All)
        {
            var definition = BuildingEraPresentation.Definition(_campaign, kind);
            var query = _buildingSearch.Text.Trim();
            if (!Tr(definition.Name).Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !Tr(BuildingCatalog.Get(kind).Name).Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            var rows = WorkbenchCard(_buildingCatalogRows);
            var title = new HBoxContainer();
            title.AddThemeConstantOverride("separation", 7);
            rows.AddChild(title);
            if (Symbol(BuildingIcon(kind), 22, "text.accent_dim") is { } mark)
                title.AddChild(mark);
            var name = Title(definition.Name, 15, Ui.Colour("text.bright"));
            name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            // Nothing in a crowded row may wrap. A label with word wrap left on, in a box
            // where something else has already claimed the width, gets no width of its own
            // and wraps to one character per line - which turned a card two rows tall into
            // one the height of the panel, with the buttons stretched down its side.
            name.AutowrapMode = TextServer.AutowrapMode.Off;
            name.ClipText = true;
            title.AddChild(name);

            // How many are standing here, beside the name, where "what this region has"
            // reads as part of what the building IS rather than as part of its price.
            var standing = hasRegion ? _selectedState.Buildings.GetValueOrDefault(kind) : 0;
            if (standing > 0)
            {
                var have = Title(ConstructionRoiHelper.Standing(_campaign, player, where, kind, standing), 12, Ui.Colour("text.accent"));
                have.AutowrapMode = TextServer.AutowrapMode.Off;
                have.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
                title.AddChild(have);
            }

            var line = new HBoxContainer();
            // The price, the time, and what the site will draw a week while it is built: the weekly
            // figure is the one a treasury feels.
            var quote = ConstructionCost.Quote(_campaign, player, where, kind);
            var cost = Title(Simulation.Loc.Format("{0} · {1} days · {2} a week",
                Fmt.Money(quote.Cost), ConstructionCost.ExpectedDays(_campaign, player, kind),
                Fmt.Money(ConstructionCost.WeeklyPayment(_campaign, player, where, kind))) +
                ConstructionRoiHelper.LocalWorks(quote, brief: true), 12, Ui.Colour("text.caption"));
            cost.Name = "BuildCost_" + kind;
            cost.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            cost.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            rows.AddChild(cost);
            rows.AddChild(line);
            line.Alignment = BoxContainer.AlignmentMode.End;
            var captured = kind;

            // What it is for, in one line under the price, and in full under the cursor: the
            // goods it makes and the jobs it asks for, or its special effect when it makes none.
            var outlook = where is null ? default : BuildingEffects(where, kind, outputFactor, yardInTitle: true);
            // The title already clips to one line. Keep the wrapping jobs and return lines intact.
            if (!string.IsNullOrEmpty(outlook.Yard)) name.Text += " · " + outlook.Yard;
            var outlookTip = Tr(definition.Description) + ConstructionRoiHelper.LocalWorks(quote) +
                             (string.IsNullOrEmpty(outlook.Text) ? "" : "\n\n" +
                              (hasRegion ? "" : Simulation.Loc.Format("In {0}, the capital:", where.DisplayName) + "\n") + outlook.Text);
            var roi = ConstructionRoiHelper.Evaluate(_campaign, player, where, kind);
            var gistSummary = string.IsNullOrEmpty(outlook.Summary) ? Tr(definition.Description) : outlook.Summary;
            var gist = Title(string.IsNullOrEmpty(roi.CompactLine) ? gistSummary : gistSummary + "\n" + roi.CompactLine, 12,
                Ui.Colour("text.body_soft"));
            if (!string.IsNullOrEmpty(roi.CompactLine))
                outlookTip = string.IsNullOrEmpty(roi.DetailedTip) ? outlookTip : outlookTip + "\n\n" + roi.DetailedTip;
            gist.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            gist.MouseFilter = MouseFilterEnum.Pass;
            Tip(gist, outlookTip);
            rows.AddChild(gist);

            var observing = ObserverUiRules.IsObserving(_campaign, _observerMode);
            var remove = ActionButton("−", () => DemolishBuilding(captured), 36, 32);
            remove.Name = "Demolish" + kind;
            remove.Disabled = observing || standing <= 0;
            Tip(remove, observing ? Tr("obs.ui.action.readonly") : standing <= 0
                ? Tr("Nothing of this kind is standing in the selected region.")
                : Simulation.Loc.Format(
                    "Pull one down in {0}. Its contribution goes with it and {1} comes back as scrap.",
                    _selectedState.DisplayName,
                    Fmt.Money(ConstructionCost.DemolitionProceeds(_campaign, player, where, kind))));
            line.AddChild(remove);

            var refusal = observing ? Tr("obs.ui.action.readonly") : ConstructionAdmission.Refusal(_campaign, player, hasRegion ? _selectedState : null, kind);
            var place = ActionButton("On map", () => BeginConstructionPlacement(captured), 76, 32);
            place.Name = "PlaceBuilding" + BuildingCatalog.IdOf(kind);
            place.Disabled = observing || BuildingRules.Refusal(_campaign, player, kind).Length > 0 || !_campaign.FeatureEnabled("construction");
            Tip(place, observing ? Tr("obs.ui.action.readonly") : place.Disabled ? BuildingRules.Refusal(_campaign, player, kind)
                : Tr("Choose this building, then click the map to place a regional construction project."));
            line.AddChild(place);
            var add = ActionButton("+", () => QueueBuilding(captured), 36, 32);
            add.Name = "Build" + kind;
            // Mirror admission, not the full project price: the economy pays it over time.
            add.Disabled = observing || refusal.Length > 0;
            EverywhereButtonHelper.Attach(add, null, () => ExecuteEverywhereConstructionAction(captured, 1), () =>
            {
                if (refusal.Length > 0) return refusal;
                var plan = Simulation.Controls.QuickAmountRules.PlanEverywhereConstruction(_campaign, player, null, captured, 1);
                var baseTip = Simulation.Loc.Format("Queue in {0}", _selectedState.DisplayName) + "\n\n" + outlookTip;
                if (plan.Items.Count == 0) return baseTip;
                var every = Simulation.Loc.Format(
                    Simulation.Controls.ControlSchemeRules.RmbEverywhereEnabled
                        ? "Click: apply to active region\nShift+click / Right-click: apply Everywhere ({0} region(s), {1} total, {2})"
                        : "Click: apply to active region\nShift+click: apply Everywhere ({0} region(s), {1} total, {2})",
                    plan.Items.Count, plan.TotalBuildings, Fmt.Money(plan.TotalCost));
                return baseTip + "\n\n" + every;
            });
            line.AddChild(add);

            var batch3 = ActionButton("×3", () =>
            {
                for (var n = 0; n < 3; n++) QueueBuilding(captured);
            }, 40, 32);
            batch3.Name = "Build3_" + kind;
            batch3.Disabled = observing || refusal.Length > 0;
            EverywhereButtonHelper.Attach(batch3, null, () => ExecuteEverywhereConstructionAction(captured, 3), () =>
            {
                if (refusal.Length > 0) return refusal;
                var plan = Simulation.Controls.QuickAmountRules.PlanEverywhereConstruction(_campaign, player, null, captured, 3);
                if (plan.Items.Count == 0) return plan.Refusal;
                return ConstructionRoiHelper.BatchTip(quote, 3, ConstructionAdmission.OpenSlots(_campaign, player), player) +
                    "\n\n" + Simulation.Loc.Format(
                    Simulation.Controls.ControlSchemeRules.RmbEverywhereEnabled
                        ? "Click: apply to active region\nShift+click / Right-click: apply Everywhere ({0} region(s), {1} total, {2})"
                        : "Click: apply to active region\nShift+click: apply Everywhere ({0} region(s), {1} total, {2})",
                    plan.Items.Count, plan.TotalBuildings, Fmt.Money(plan.TotalCost));
            });
            line.AddChild(batch3);
        }
        if (_buildingCatalogRows.GetChildCount() == 0)
            _buildingCatalogRows.AddChild(Title("No matches", 13, Ui.Colour("text.muted")));
    }

    private void RefreshConstructionQueue()
    {
        if (_constructionQueueRows is null || InspectedEconomyWorkbenchNation() is not { } player) return;
        var observing = ObserverUiRules.IsObserving(_campaign, _observerMode);
        ClearRuntimeChildren(_constructionQueueRows);
        // Each site with what it did today and a queue-aware start and finish (ConstructionQueue).
        var queue = ConstructionQueue.Schedule(_campaign, player);
        _constructionQueueRows.GetParent<Control>().Visible = queue.Count > 0;
        foreach (var estimate in queue)
        {
            var project = estimate.Project;
            var region = _campaign.States.FirstOrDefault(s => s.MapIndex == project.StateMapIndex);
            var card = WorkbenchCard(_constructionQueueRows);
            var title = Title(Simulation.Loc.Format("{0} — {1}", Tr(BuildingEraPresentation.Definition(_campaign, project.Building).Name), region?.DisplayName ?? "—"), 13, Ui.Colour("text.bright"));
            title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            card.AddChild(title);
            var row = new HBoxContainer();
            card.AddChild(row);
            var progress = new ProgressBar
            {
                Value = project.Progress * 100, SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(90, 28)
            };
            row.AddChild(progress);
            var id = project.Id;
            var cancel = ActionButton("Cancel", () => CancelConstruction(id), 92, 28);
            cancel.Name = "CancelConstruction" + id;
            cancel.Disabled = observing;
            cancel.TooltipText = Ui.Tip(observing ? Tr("obs.ui.action.readonly") : Simulation.Loc.Format(
                "Cancel only this project. Spent: {0} (not refunded). Remaining: {1} (will not be charged).",
                Fmt.Money(project.Paid), Fmt.Money(Math.Max(0, project.Cost - project.Paid))));
            row.AddChild(cancel);
            var status = Title(ConstructionQueue.Describe(_campaign, project) + " · " + ConstructionQueue.When(estimate), 12,
                Ui.Colour(project.Waiting == ConstructionQueue.Treasury || !estimate.Funded ? "state.negative" : "text.caption"));
            status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            card.AddChild(status);
        }
    }

    private VBoxContainer WorkbenchCard(Container parent)
    {
        var card = new PanelContainer();
        card.AddThemeStyleboxOverride("panel", AtlasSurfaceSkin.Section("surface.inset"));
        AtlasSurfaceSkin.Attach(card, AtlasSurfaceSkin.Level.Inset, "surface.inset");
        parent.AddChild(card);
        var rows = new VBoxContainer();
        rows.AddThemeConstantOverride("separation", 6);
        card.AddChild(rows);
        return rows;
    }

    private void RefreshMarketTable()
    {
        if (InspectedEconomyWorkbenchNation() is not { } player || _marketTableRows is null) return;
        ClearRuntimeChildren(_marketTableRows);
        var quotes = HistoricalMarkets.Quotes(_campaign, player)
            .Where(quote => !_shortagesOnly.ButtonPressed || quote.IsShortage)
            .Where(quote => Tr(CommodityCatalog.Get(quote.Commodity).Name).Contains(_marketSearch.Text.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderBy(quote => quote.Satisfaction).ThenBy(quote => quote.Commodity).ToArray();
        foreach (var quote in quotes)
        {
            var definition = CommodityCatalog.Get(quote.Commodity);
            var rows = WorkbenchCard(_marketTableRows);
            var heading = new HBoxContainer();
            heading.AddThemeConstantOverride("separation", 7);
            rows.AddChild(heading);
            // Twenty goods in one scrolling list, told apart by reading twenty names. A mark
            // per good is what makes the market scannable rather than searchable.
            if (Symbol(GoodIcon(quote.Commodity), 22, "icon.commodity") is { } mark)
                heading.AddChild(mark);
            var label = Title(definition.Name, 15, Ui.Colour("text.bright"));
            label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            label.AutowrapMode = TextServer.AutowrapMode.Off;
            label.ClipText = true;
            heading.AddChild(label);
            var commodity = quote.Commodity;
            var watching = PlayerSettings.Bool("watch.good." + commodity, false);
            var watch = ActionButton(watching ? "★" : "☆", () => ToggleMarketWatch(commodity), 34, 30, watching);
            watch.Name = "Watch" + commodity;
            Tip(watch, watching ? "Stop tracking this good" : "Track this good in the outliner");
            heading.AddChild(watch);
            var numbers = new HBoxContainer();
            rows.AddChild(numbers);
            var supply = Title(Simulation.Loc.Format("Supply {0:P0}", quote.Satisfaction), 13,
                Ui.Colour(quote.IsShortage ? "state.warning" : "state.positive"));
            supply.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            supply.AddThemeFontOverride("font", PresentationFonts.Tabular());
            numbers.AddChild(supply);
            var price = Title(Fmt.Money(quote.Price), 14, Ui.Colour("text.bright"));
            price.AutowrapMode = TextServer.AutowrapMode.Off;
            price.HorizontalAlignment = HorizontalAlignment.Right;
            price.AddThemeFontOverride("font", PresentationFonts.Tabular());
            numbers.AddChild(price);
            var bar = new ProgressBar { MinValue = 0, MaxValue = 100, Value = quote.Satisfaction * 100,
                ShowPercentage = false, CustomMinimumSize = new Vector2(0, 4), MouseFilter = MouseFilterEnum.Ignore };
            bar.AddThemeStyleboxOverride("fill", new StyleBoxFlat { BgColor = Ui.Colour(quote.IsShortage ? "state.warning" : "state.positive"), ContentMarginTop = 2, ContentMarginBottom = 2 });
            bar.AddThemeStyleboxOverride("background", new StyleBoxFlat { BgColor = Ui.Colour("surface.inset") });
            rows.AddChild(bar);
            var flow = Title(Simulation.Loc.Format("Output {0:0.#} · demand {1:0.#} · net {2:+0.#;-0.#;0}", quote.Production, quote.Demand, quote.Net),
                12, Ui.Colour("text.caption"));
            Tip(flow, Simulation.Loc.Format("Imports {0:0.#} · exports {1:0.#}", quote.Imports, quote.Exports));
            flow.MouseFilter = MouseFilterEnum.Stop;
            rows.AddChild(flow);
        }
        if (quotes.Length == 0) _marketTableRows.AddChild(Title("No matches", 13, Ui.Colour("text.muted")));
    }

    private void ToggleMarketWatch(Commodity commodity)
    {
        var key = "watch.good." + commodity;
        PlayerSettings.Set(key, !PlayerSettings.Bool(key, false));
        _strategicHudFingerprint = int.MinValue;
        RefreshMarketTable();
        RefreshStrategicHud();
    }
}
