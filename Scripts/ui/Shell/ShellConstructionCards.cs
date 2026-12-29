using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

internal enum ConstructionCategory { All, Industry, Resources, Infrastructure, MilitaryScience }

internal sealed class ConstructionKpiRibbonNodes
{
    public GridContainer Root;
    public Label SitesVal, SitesSub;
    public Label WeeklyVal, WeeklySub;
    public Label CapVal, CapSub;
    public Label TreasuryVal, TreasurySub;
}

internal readonly record struct ConstructionCardActions(
    Action<BuildingKind> PlaceOnMap,
    Action<BuildingKind> BuildOne,
    Action<BuildingKind> BuildThree,
    Action<BuildingKind> DemolishOne);

/// <summary>
/// Sovereign Brass KPI ribbon, building catalogue cards, and active queue cards for
/// <see cref="ShellConstructionWorkspaceView"/>. Uses palette tokens exclusively (zero raw Color).
/// </summary>
internal static class ShellConstructionCards
{
    public static readonly (ConstructionCategory Category, string LocKey)[] Categories =
    {
        (ConstructionCategory.All, "shell.ws.build.cat_all"),
        (ConstructionCategory.Industry, "shell.ws.build.cat_industry"),
        (ConstructionCategory.Resources, "shell.ws.build.cat_resources"),
        (ConstructionCategory.Infrastructure, "shell.ws.build.cat_infra"),
        (ConstructionCategory.MilitaryScience, "shell.ws.build.cat_military_science")
    };

    public static ConstructionCategory CategoryOf(BuildingKind kind) => kind switch
    {
        BuildingKind.Agriculture or BuildingKind.ExtractionIndustry or BuildingKind.PowerPlant => ConstructionCategory.Resources,
        BuildingKind.Infrastructure or BuildingKind.Port or BuildingKind.RailNetwork or BuildingKind.Hospital => ConstructionCategory.Infrastructure,
        BuildingKind.Barracks or BuildingKind.ArmsIndustry or BuildingKind.Shipyard or BuildingKind.University or BuildingKind.ResearchLab => ConstructionCategory.MilitaryScience,
        _ => ConstructionCategory.Industry
    };

    public static Texture2D BuildingIcon(ShellContext ctx, BuildingKind kind)
    {
        var iconName = DealOrForceGame.BuildingIconName(kind);
        return ctx.Icon(iconName) ?? ctx.Icon("icon_industry");
    }

    public static ConstructionKpiRibbonNodes BuildKpiRibbon(ShellContext ctx, VBoxContainer parent)
    {
        var nodes = new ConstructionKpiRibbonNodes();
        var grid = new GridContainer
        {
            Name = "ShellConstructionKpiRibbon", Columns = 4,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true
        };
        grid.AddThemeConstantOverride("h_separation", 8);
        grid.AddThemeConstantOverride("v_separation", 6);
        parent.AddChild(grid);
        nodes.Root = grid;

        CreateKpiCard(ctx, grid, Loc.Get("shell.ws.build.kpi_sites"), out nodes.SitesVal, out nodes.SitesSub);
        CreateKpiCard(ctx, grid, Loc.Get("shell.ws.build.kpi_weekly"), out nodes.WeeklyVal, out nodes.WeeklySub);
        CreateKpiCard(ctx, grid, Loc.Get("shell.ws.build.kpi_capacity"), out nodes.CapVal, out nodes.CapSub);
        CreateKpiCard(ctx, grid, Loc.Get("shell.ws.build.kpi_treasury"), out nodes.TreasuryVal, out nodes.TreasurySub);
        return nodes;
    }

    public static void RefreshKpiRibbon(
        ConstructionKpiRibbonNodes r, Campaign world, Nation n, CampaignHudSnapshot hud,
        int running, int maxSlots, int workingSlots, float weeklyDraw)
    {
        if (r is null || world is null || n is null) return;
        var workingNow = Math.Min(running, workingSlots);
        var queued = Math.Max(0, running - workingNow);
        r.SitesVal.Text = $"{running}/{maxSlots}";
        r.SitesVal.AddThemeColorOverride("font_color", Ui.Colour(running >= maxSlots ? "shell.state.warning_text" : running > 0 ? "shell.state.info" : "shell.paper"));
        r.SitesSub.Text = Loc.Format("shell.ws.build.kpi_sites_sub_fmt", workingNow, queued);

        var ceiling = ConstructionQueue.WeeklyCeiling(world, n);
        r.WeeklyVal.Text = Fmt.Money(weeklyDraw);
        r.WeeklyVal.AddThemeColorOverride("font_color", Ui.Colour(weeklyDraw > 0.001f ? "shell.paper" : "shell.paper_muted"));
        r.WeeklySub.Text = float.IsFinite(ceiling)
            ? Loc.Format("shell.ws.build.kpi_weekly_sub_fmt", Fmt.Money(ceiling))
            : Loc.Get("shell.ws.build.kpi_weekly_nocap");

        var pacePct = ConstructionCost.Pace(world, n) * 100f;
        r.CapVal.Text = Fmt.Number(n.ConstructionCapacity);
        r.CapVal.AddThemeColorOverride("font_color", Ui.Colour(pacePct >= 105f ? "shell.state.positive" : "shell.paper"));
        r.CapSub.Text = Loc.Format("shell.ws.build.kpi_pace_fmt", pacePct, workingSlots);

        var treasury = hud is { Version: > 0 } && hud.PlayerId == n.Id ? hud.Treasury : n.Treasury;
        var outstanding = ConstructionQueue.Outstanding(world, n);
        r.TreasuryVal.Text = Fmt.Money(treasury);
        r.TreasuryVal.AddThemeColorOverride("font_color", Ui.Colour(treasury < 0f ? "shell.state.negative_text" : "shell.paper"));
        r.TreasurySub.Text = Loc.Format("shell.ws.build.kpi_treasury_sub_fmt", Fmt.Money(outstanding));
    }

    public static PanelContainer BuildBuildingCard(
        ShellContext ctx, Campaign world, Nation nation, ScenarioState targetState, BuildingKind kind,
        int standingHere, int standingNation, (string Text, string Summary) outlook,
        bool observer, bool isTouch, ConstructionCardActions actions)
    {
        var def = BuildingEraPresentation.Definition(world, kind);
        var id = BuildingCatalog.IdOf(kind);
        var card = new PanelContainer
        {
            Name = "ShellBuildCard_" + id,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            ClipContents = true
        };
        var pad = isTouch ? 3 : 8;
        var side = isTouch ? 8 : 10;
        card.AddThemeStyleboxOverride("panel", ctx.BorderedBox("shell.plate_bottom", "shell.engrave", 1, 3, side, pad, side, pad));
        var content = new HBoxContainer { ClipContents = true };
        content.AddThemeConstantOverride("separation", side);
        card.AddChild(content);
        var col = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true,
            SizeFlagsVertical = isTouch ? Control.SizeFlags.ShrinkCenter : Control.SizeFlags.Fill };
        col.AddThemeConstantOverride("separation", isTouch ? 1 : 5);
        content.AddChild(col);

        var top = new HBoxContainer { ClipContents = true };
        top.AddThemeConstantOverride("separation", 7);
        col.AddChild(top);

        if (BuildingIcon(ctx, kind) is { } ico)
        {
            var iconRect = new TextureRect
            {
                Texture = ico, CustomMinimumSize = new Vector2(22, 22),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            ShellContext.ApplyIconRelief(iconRect, Ui.Colour("shell.brass_hi"), 0.5f);
            top.AddChild(iconRect);
        }

        var nameLbl = OfferLabel(ctx, Loc.Get(def.Name), isTouch, heading: true);
        nameLbl.Name = "ShellBuildName_" + id;
        nameLbl.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        nameLbl.VerticalAlignment = VerticalAlignment.Center;
        top.AddChild(nameLbl);

        var badge = new Label
        {
            Text = ConstructionRoiHelper.Standing(world, nation, targetState, kind, standingHere),
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Pass,
            TooltipText = Ui.Tip(Loc.Format("shell.ws.build.standing_tip_fmt",
                standingHere, targetState?.DisplayName ?? "—", standingNation))
        };
        badge.AddThemeFontOverride("font", ctx.Font("shell.sans", tabular: true));
        badge.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        badge.AddThemeColorOverride("font_color", Ui.Colour(standingHere > 0 ? "shell.brass_hi" : "shell.paper_faint"));
        if (!isTouch) top.AddChild(badge);

        var quote = ConstructionCost.Quote(world, nation, targetState, kind);
        var cost = quote.Cost;
        var days = ConstructionCost.ExpectedDays(world, nation, kind);
        var weekly = ConstructionCost.WeeklyPayment(world, nation, targetState, kind);
        var costLbl = new Label
        {
            Name = "ShellBuildCost_" + id,
            Text = Loc.Format("shell.ws.build.cost_line_fmt", Fmt.Money(cost), days, Fmt.Money(weekly)) +
                ConstructionRoiHelper.LocalWorks(quote, brief: true),
            ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        costLbl.AddThemeFontOverride("font", ctx.Font("shell.sans", tabular: true));
        costLbl.AddThemeFontSizeOverride("font_size", Ui.Text(isTouch ? 13 : 11));
        costLbl.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_muted"));
        if (isTouch) AddTouchPrice(col, costLbl, badge);
        else col.AddChild(costLbl);

        var fullTip = Loc.Get(def.Description) + ConstructionRoiHelper.LocalWorks(quote) +
            (string.IsNullOrEmpty(outlook.Text) ? "" : "\n\n" + outlook.Text);
        var effectLbl = OfferLabel(ctx, string.IsNullOrEmpty(outlook.Summary) ? Loc.Get(def.Description) : outlook.Summary, isTouch);
        effectLbl.Name = "ShellBuildSummary_" + id;
        effectLbl.MouseFilter = Control.MouseFilterEnum.Pass;
        effectLbl.TooltipText = Ui.Tip(fullTip);
        col.AddChild(effectLbl);
        var roi = ConstructionRoiHelper.Evaluate(world, nation, targetState, kind);
        if (!string.IsNullOrEmpty(roi.CompactLine))
        {
            var roiLbl = new Label
            {
                Text = roi.CompactLine,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                MouseFilter = Control.MouseFilterEnum.Pass,
                TooltipText = Ui.Tip(roi.DetailedTip)
            };
            roiLbl.AddThemeFontOverride("font", PresentationFonts.Tabular());
            roiLbl.AddThemeFontSizeOverride("font_size", Ui.Text(isTouch ? 12 : 11));
            roiLbl.AddThemeColorOverride("font_color", Ui.Colour(
                !string.IsNullOrEmpty(roi.BottleneckNote) ? "state.warning" :
                roi.HasMarketValue ? "state.positive" : "shell.paper_faint"));
            col.AddChild(roiLbl);
        }
        card.TooltipText = Ui.Tip(string.IsNullOrEmpty(roi.DetailedTip) ? fullTip : fullTip + "\n\n" + roi.DetailedTip);
        if (kind == BuildingKind.CivilianIndustry && targetState is not null && roi.HasMarketValue &&
            EconomyCauseReading.FactoryRevenueChange(world, nation, roi.WeeklyValueAdded) is { } revenue)
        {
            var estimate = new Label
            {
                Name = "ShellFactoryRevenue",
                Text = Loc.Format("eco.cause.factory", BudgetBreakdownAdapter.WeeklyMoney(revenue, signed: true)),
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            };
            estimate.AddThemeFontOverride("font", ctx.Font("shell.sans", tabular: true));
            estimate.AddThemeFontSizeOverride("font_size", isTouch ? Math.Max(14, Ui.Text(12)) : Ui.Text(12));
            estimate.AddThemeColorOverride("font_color", Ui.Colour("shell.brass_hi"));
            col.AddChild(estimate);
        }

        var controls = col;
        if (isTouch)
        {
            controls = new VBoxContainer { SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
            controls.AddThemeConstantOverride("separation", 4);
            content.AddChild(controls);
        }
        BuildCardActionRow(ctx, controls, world, nation, targetState, kind, id, quote, costLbl.Text, standingHere, observer, isTouch, actions);
        return card;
    }

    private static Label OfferLabel(ShellContext ctx, string text, bool touch, bool heading = false)
    {
        var label = new Label
        {
            Text = text, ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        label.AddThemeFontOverride("font", ctx.Font(heading ? "shell.serif_semibold" : "shell.sans"));
        label.AddThemeFontSizeOverride("font_size", Ui.Text(heading ? (touch ? 16 : 14) : (touch ? 12 : 11)));
        var secondary = touch ? "shell.paper_muted" : "shell.paper_faint";
        label.AddThemeColorOverride("font_color", Ui.Colour(heading ? "shell.paper" : secondary));
        WrapTouchLabel(label, touch);
        return label;
    }

    private static void WrapTouchLabel(Label label, bool touch)
    {
        if (!touch) return;
        label.ClipText = false;
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming;
        label.AddThemeConstantOverride("line_spacing", 0);
        label.CustomMinimumSize = new Vector2(0, label.GetLineHeight());
    }

    private static void StyleMapOrCancel(Button button, bool touch)
    {
        button.AddThemeFontSizeOverride("font_size", touch ? Math.Max(14, Ui.Text(12)) : Ui.Text(12));
        if (!touch) return;
        button.ClipText = false;
        button.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        button.TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming;
    }

    // Keep the whole name beside the icon. The local level and workforce fit
    // beside the price without taking a separate line on compact offers.
    private static void AddTouchPrice(VBoxContainer column, Label price, Label standing)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 6);
        price.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        WrapTouchLabel(price, touch: true);
        row.AddChild(price);
        row.AddChild(standing);
        column.AddChild(row);
    }

    private static void BuildCardActionRow(
        ShellContext ctx, VBoxContainer col, Campaign world, Nation nation, ScenarioState targetState,
        BuildingKind kind, string id, ConstructionCost.SitePrice quote, string price, int standingHere, bool observer, bool isTouch, ConstructionCardActions actions)
    {
        HBoxContainer ActionRow()
        {
            var line = new HBoxContainer { ClipContents = true };
            line.AddThemeConstantOverride("separation", 5);
            col.AddChild(line);
            return line;
        }
        var row = ActionRow();

        var btnH = isTouch ? 48 : 34;
        var ruleRefusal = BuildingRules.Refusal(world, nation, kind);
        var admissionRefusal = observer
            ? Loc.Get("obs.ui.action.readonly")
            : ConstructionAdmission.Refusal(world, nation, targetState, kind);
        var canPlace = !observer && ruleRefusal.Length == 0 && world.FeatureEnabled("construction");
        var canBuild = !observer && admissionRefusal.Length == 0 && targetState is not null;

        var placeBtn = new Button
        {
            Name = "ShellPlaceOnMap_" + id,
            Text = Loc.Get("shell.ws.build.on_map"),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(88, btnH),
            ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            Disabled = !canPlace,
            TooltipText = Ui.Tip(observer ? Loc.Get("obs.ui.action.readonly")
                : !canPlace ? ruleRefusal
                : Loc.Get(isTouch ? "shell.ws.build.on_map_tip_touch" : "shell.ws.build.on_map_tip_pc")),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None
        };
        placeBtn.AddThemeStyleboxOverride("normal", ctx.NineSlice("button_brass_cta_9s", 8, 10, 4, 10, 4, "shell.plate_top", "shell.brass_hi", 3));
        placeBtn.AddThemeStyleboxOverride("hover", ctx.NineSlice("button_brass_cta_9s", 8, 10, 4, 10, 4, "shell.plate_hover", "shell.paper", 3));
        placeBtn.AddThemeFontOverride("font", ctx.Font("shell.serif_semibold"));
        StyleMapOrCancel(placeBtn, isTouch);
        placeBtn.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        placeBtn.Pressed += () => { ctx.PlayCue?.Invoke("ui_select"); actions.PlaceOnMap(kind); };
        row.AddChild(placeBtn);

        var amounts = isTouch ? ActionRow() : row;
        var oneBtn = CreateSmallActionBtn(ctx, "ShellBuildOne_" + id, "+1", isTouch ? 48 : 38, btnH, !canBuild,
            canBuild ? Loc.Format("shell.ws.build.build_one_tip_fmt", targetState.DisplayName, Fmt.Money(quote.Cost)) +
                ConstructionRoiHelper.LocalWorks(quote) : admissionRefusal,
            () => actions.BuildOne(kind));
        amounts.AddChild(oneBtn);

        var slots = ConstructionAdmission.OpenSlots(world, nation);
        int quantity = canBuild ? quote.Admitted(Math.Min(3, slots), nation.Treasury) : 0;
        var threeBtn = CreateSmallActionBtn(ctx, "ShellBuildThree_" + id, quantity == 2 ? "×2" : "×3", isTouch ? 50 : 40, btnH, quantity < 2,
            canBuild ? targetState.DisplayName + "\n" + ConstructionRoiHelper.BatchTip(quote, 3, slots, nation) : admissionRefusal,
            () => actions.BuildThree(kind));
        amounts.AddChild(threeBtn);

        if (!canBuild)
        {
            string action = "+1 · " + Loc.Get(BuildingEraPresentation.Definition(world, kind).Name);
            string subject = targetState is null ? action : action + " · " + targetState.DisplayName;
            string hint = observer ? Loc.Get("blocked.build.observer")
                : targetState is null || admissionRefusal == Loc.Get("Select an owned region.") ||
                  admissionRefusal == Loc.Get("Buildings need a land region.") ? Loc.Get("blocked.build.land")
                : !world.FeatureEnabled("construction") ? Loc.Get("blocked.build.scenario")
                : ruleRefusal.Length > 0 ? Loc.Get("blocked.build.rules")
                : admissionRefusal == Loc.Get("The treasury cannot start it.") ? Loc.Get("blocked.build.funds")
                : Loc.Get("blocked.build.queue");
            bool needsSite = !observer && targetState is not null && ruleRefusal.Length == 0 &&
                world.FeatureEnabled("construction") && Waterfront.Refusal(world, targetState.MapIndex, kind).Length > 0;
            row.AddChild(BlockedActionHelp.Why("ShellBuildWhy_" + id, action, btnH, button =>
            {
                if (!ReferenceEquals(ctx.World, world)) return;
                string route = needsSite ? SuggestBuildSite(world, nation, kind) : hint;
                BlockedActionHelp.Show(button, Loc.Get("blocked.build"), subject, Loc.Format("blocked.build.cost", price),
                    new[] { new BlockedActionHelp.Issue(admissionRefusal, route) });
            }));
        }

        var canDemolish = !observer && standingHere > 0 && targetState is not null;
        var demolishTip = observer ? Loc.Get("obs.ui.action.readonly")
            : !canDemolish ? Loc.Get("shell.ws.build.demolish_none")
            : Loc.Format("shell.ws.build.demolish_tip_fmt", targetState.DisplayName, Fmt.Money(ConstructionCost.DemolitionProceeds(world, nation, targetState, kind)));
        var demBtn = CreateSmallActionBtn(ctx, "ShellDemolishOne_" + id, "−", isTouch ? 48 : 34, btnH, !canDemolish,
            demolishTip, () => actions.DemolishOne(kind));
        amounts.AddChild(demBtn);
        StyleAmountButtons(oneBtn, threeBtn, demBtn, isTouch);
    }

    private static void StyleAmountButtons(Button one, Button batch, Button demolish, bool touch)
    {
        var size = Ui.Text(touch ? 16 : 14);
        one.AddThemeFontSizeOverride("font_size", size);
        batch.AddThemeFontSizeOverride("font_size", size);
        if (touch) demolish.AddThemeFontSizeOverride("font_size", size);
        one.AddThemeColorOverride("font_disabled_color", Ui.Colour("shell.paper_faint"));
        batch.AddThemeColorOverride("font_disabled_color", Ui.Colour("shell.paper_faint"));
    }

    // Alternative sites are checked only on inspection. Never pick a new target for the player.
    private static string SuggestBuildSite(Campaign world, Nation nation, BuildingKind kind)
    {
        bool needRead = !world.AccessGate.IsHeldByCurrentThread;
        if (needRead && !world.TryEnterRead(0, requestWindowOnMiss: true)) return Loc.Get("blocked.build.water");
        try
        {
            if (world.Player != nation) return Loc.Get("blocked.build.water");
            ScenarioState inland = null;
            foreach (var site in world.States)
            {
                if (site.NationMapIndex != nation.MapIndex && site.HeldById != nation.Id) continue;
                var water = Waterfront.OfRegion(world, site.MapIndex);
                if (water == WaterAccess.None || (water == WaterAccess.Inland && inland is not null)) continue;
                if (ConstructionAdmission.Refusal(world, nation, site, kind).Length > 0) continue;
                if (water == WaterAccess.Inland) { inland = site; continue; }
                return Loc.Format("blocked.build.site", site.DisplayName, Fmt.Money(ConstructionCost.Of(world, nation, site, kind)));
            }
            if (inland is not null)
                return Loc.Format("blocked.build.inland", inland.DisplayName,
                    Fmt.Money(ConstructionCost.Of(world, nation, inland, kind)),
                    Fmt.Percent(Waterfront.Yield(world, inland.MapIndex, kind)));
            return Loc.Get("blocked.build.no_site");
        }
        finally { if (needRead) world.ExitRead(); }
    }

    public static PanelContainer BuildQueueItemCard(
        ShellContext ctx, Campaign world, ConstructionQueue.Estimate estimate, ScenarioState region,
        bool observer, bool isTouch, Action<ScenarioState> onFocusRegion, Action<int> onCancel)
    {
        var project = estimate.Project;
        var def = BuildingEraPresentation.Definition(world, project.Building);
        var card = new PanelContainer
        {
            Name = "ShellQueueCard_" + project.Id,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            ClipContents = true
        };
        var unfunded = project.Waiting == ConstructionQueue.Treasury || !estimate.Funded;
        card.AddThemeStyleboxOverride("panel", ctx.BorderedBox("shell.well_bottom",
            unfunded ? "shell.state.negative" : "shell.engrave", 1, 3, 9, 7, 9, 7));

        var col = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        col.AddThemeConstantOverride("separation", 4);
        card.AddChild(col);

        var top = new HBoxContainer { ClipContents = true };
        top.AddThemeConstantOverride("separation", 6);
        col.AddChild(top);

        if (BuildingIcon(ctx, project.Building) is { } ico)
        {
            top.AddChild(new TextureRect
            {
                Texture = ico, CustomMinimumSize = new Vector2(18, 18),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                Modulate = Ui.Colour("shell.brass_hi"), MouseFilter = Control.MouseFilterEnum.Ignore
            });
        }

        var bName = new Label
        {
            Text = Loc.Get(def.Name), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.WordSmart, VerticalAlignment = VerticalAlignment.Center
        };
        bName.AddThemeFontOverride("font", ctx.Font("shell.serif_semibold"));
        bName.AddThemeFontSizeOverride("font_size", Ui.Text(13));
        bName.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        top.AddChild(bName);

        var regBtn = new Button
        {
            Text = region?.DisplayName ?? "—",
            Flat = true, AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(80, isTouch ? 44 : 26), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            Disabled = region is null,
            TooltipText = region is null ? "" : Ui.Tip(Loc.Format("shell.ws.build.queue_focus_tip_fmt", region.DisplayName)),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None
        };
        regBtn.AddThemeFontOverride("font", ctx.Font("shell.sans"));
        regBtn.AddThemeFontSizeOverride("font_size", isTouch ? Math.Max(14, Ui.Text(11)) : Ui.Text(11));
        regBtn.AddThemeColorOverride("font_color", Ui.Colour("shell.brass_hi"));
        regBtn.Pressed += () => { if (region is not null) { ctx.PlayCue?.Invoke("ui_select"); onFocusRegion(region); } };
        top.AddChild(regBtn);

        var mid = new HBoxContainer { ClipContents = true };
        mid.AddThemeConstantOverride("separation", 6);
        col.AddChild(mid);

        var progress = new ProgressBar
        {
            MinValue = 0, MaxValue = 100, Value = Math.Clamp(project.Progress * 100f, 0f, 100f),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(80, isTouch ? 28 : 24)
        };
        mid.AddChild(progress);

        var projectId = project.Id;
        var cancelBtn = CreateSmallActionBtn(ctx, "ShellCancelConstruction_" + projectId,
            Loc.Get("shell.ws.build.queue_cancel"), isTouch ? 88 : 76, isTouch ? 44 : 26, observer,
            observer ? Loc.Get("obs.ui.action.readonly")
                : Loc.Format("shell.ws.build.queue_cancel_tip_fmt", Fmt.Money(project.Paid), Fmt.Money(MathF.Max(0f, project.Cost - project.Paid))),
            () => onCancel(projectId));
        StyleMapOrCancel(cancelBtn, isTouch);
        mid.AddChild(cancelBtn);

        var paidLbl = new Label
        {
            Text = Loc.Format("shell.ws.build.queue_paid_fmt", Fmt.Money(project.Paid), Fmt.Money(project.Cost)),
            ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        paidLbl.AddThemeFontOverride("font", ctx.Font("shell.sans", tabular: true));
        paidLbl.AddThemeFontSizeOverride("font_size", Ui.Text(10));
        paidLbl.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
        WrapTouchLabel(paidLbl, isTouch);
        col.AddChild(paidLbl);

        var statusLbl = new Label
        {
            Text = ConstructionQueue.Describe(world, project) + " · " + ConstructionQueue.When(estimate),
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        statusLbl.AddThemeFontOverride("font", ctx.Font("shell.sans"));
        statusLbl.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        statusLbl.AddThemeColorOverride("font_color", Ui.Colour(unfunded ? "shell.state.negative_text" : "shell.paper_muted"));
        col.AddChild(statusLbl);

        return card;
    }

    public static PanelContainer BuildEmptyQueueCard(ShellContext ctx, bool isTouch)
    {
        var card = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        card.AddThemeStyleboxOverride("panel", ctx.BorderedBox("shell.well_bottom", "shell.engrave", 1, 3, 12, 12, 12, 12));
        var col = new VBoxContainer { ClipContents = true };
        col.AddThemeConstantOverride("separation", 6);
        card.AddChild(col);

        var title = new Label { Text = Loc.Get("shell.ws.build.queue_empty_title") };
        title.AddThemeFontOverride("font", ctx.Font("shell.serif_semibold"));
        title.AddThemeFontSizeOverride("font_size", Ui.Text(13));
        title.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        col.AddChild(title);

        var hint = new Label
        {
            Text = Loc.Get(isTouch ? "shell.ws.build.queue_empty_touch" : "shell.ws.build.queue_empty_pc"),
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        hint.AddThemeFontOverride("font", ctx.Font("shell.sans"));
        hint.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        hint.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
        col.AddChild(hint);
        return card;
    }

    private static Button CreateSmallActionBtn(
        ShellContext ctx, string name, string text, int minW, int minH, bool disabled, string tip, Action onClick)
    {
        var b = new Button
        {
            Name = name, Text = text, CustomMinimumSize = new Vector2(minW, minH), Disabled = disabled,
            ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            TooltipText = Ui.Tip(tip),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None
        };
        b.AddThemeStyleboxOverride("normal", ctx.NineSlice("button_umber_9s", 8, 6, 3, 6, 3, "shell.plate_bottom", "shell.engrave", 2));
        b.AddThemeStyleboxOverride("hover", ctx.BorderedBox("shell.plate_hover", "shell.brass_hi", 1, 2, 6, 3, 6, 3));
        b.AddThemeFontOverride("font", ctx.Font("shell.sans", tabular: true));
        b.AddThemeFontSizeOverride("font_size", Ui.Text(12));
        b.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        b.Pressed += () => { ctx.PlayCue?.Invoke("ui_select"); onClick(); };
        return b;
    }

    private static void CreateKpiCard(ShellContext ctx, GridContainer parent, string caption, out Label valLbl, out Label subLbl)
    {
        var card = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        card.AddThemeStyleboxOverride("panel", ctx.BorderedBox("shell.well_bottom", "shell.engrave", 1, 3, 9, 5, 9, 5));
        parent.AddChild(card);

        var col = new VBoxContainer { ClipContents = true };
        col.AddThemeConstantOverride("separation", 2);
        card.AddChild(col);

        var cap = new Label { Text = caption, ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        cap.AddThemeFontOverride("font", ctx.Font("shell.sans"));
        cap.AddThemeFontSizeOverride("font_size", Ui.Text(10));
        cap.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
        col.AddChild(cap);

        var row = new HBoxContainer { ClipContents = true };
        row.AddThemeConstantOverride("separation", 6);
        col.AddChild(row);

        valLbl = new Label { Text = "—" };
        valLbl.AddThemeFontOverride("font", ctx.Font("shell.sans", tabular: true));
        valLbl.AddThemeFontSizeOverride("font_size", Ui.Text(16));
        valLbl.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        row.AddChild(valLbl);

        subLbl = new Label
        {
            Text = "", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        subLbl.AddThemeFontOverride("font", ctx.Font("shell.sans", tabular: true));
        subLbl.AddThemeFontSizeOverride("font_size", Ui.Text(10));
        subLbl.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
        row.AddChild(subLbl);
    }
}
