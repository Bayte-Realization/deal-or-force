using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Regional construction cards (+1 / x3 / All / −, Shift = across all own regions) inside ShellWorkPanelView.
/// Lists every building from <see cref="BuildingCatalog.All"/> with category filters, full
/// <see cref="ConstructionAdmission.Refusal"/> validation, and a one-click jump to the full Construction Workspace.
/// </summary>
internal static class ShellRegionBuildTabView
{
    private readonly record struct RowActions(ShellContext Context, Label Feedback, Action OnQueued, bool Observer)
    {
        internal int OpenSlots { get; init; }
    }

    public static void PopulateBuildRows(
        ShellContext ctx, VBoxContainer bodyRows, Label feedbackLabel,
        Campaign world, Nation owner, ScenarioState state, string queue, Action onQueued)
    {
        var observer = ctx.IsObserverMode?.Invoke() ?? world.ObserverMode;
        var site = new RegionalBuildSite(world, owner, state);
        var panel = new RowActions(ctx, feedbackLabel, onQueued, observer)
        {
            OpenSlots = observer ? 0 : ConstructionAdmission.OpenSlots(world, owner)
        };
        if (ShellRegionVisualsView.TouchLayout(ctx)) queue = QueueWithStaff(queue, site);
        AddCategoryAndCatalogBar(ctx, bodyRows, queue, onQueued);

        var activeCat = ctx.RegionBuildCategory;
        foreach (var kind in BuildingCatalog.All)
            if (activeCat == ConstructionCategory.All || ShellConstructionCards.CategoryOf(kind) == activeCat)
                AddRegionBuildRow(panel, bodyRows, site, kind);
    }

    private static string QueueWithStaff(string queue, RegionalBuildSite site)
    {
        var (world, owner, state) = site;
        if (owner.Treasury > 0f && MarketSystem.HasHouseholdJobs(world, state))
        {
            var staff = MarketSystem.StaffRegion(world, state, nation: owner);
            var available = BuildingEraPresentation.Unemployed(staff);
            queue += "\n" + Loc.Format("works.staff.free", available < 100_000 ? Fmt.PeopleExact(available) : Fmt.People(available));
        }
        return queue;
    }

    private static HBoxContainer BuildFilterBar(ShellContext ctx, VBoxContainer bodyRows,
        Container choices, string queue, StyleBox normal)
    {
        var row = new HBoxContainer { Name = "RegionBuildFilterBar", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 4);
        bodyRows.AddChild(row);
        var key = ShellConstructionCards.Categories.FirstOrDefault(c => c.Category == ctx.RegionBuildCategory).LocKey;
        string current = ctx.RegionBuildCategory == ConstructionCategory.All || key is null
            ? Loc.Get("Buildings") + " · " + Loc.Get("shell.ws.build.cat_all") : Loc.Get(key);
        var filter = new Button
        {
            Name = "RegionBuildFilter", Text = current + " ▼", ToggleMode = true,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsStretchRatio = 2,
            AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(0, 44),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.All
        };
        filter.AddThemeFontOverride("font", ctx.Font("shell.sans"));
        filter.AddThemeFontSizeOverride("font_size", Math.Max(14, Ui.Text(12)));
        filter.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        filter.AddThemeStyleboxOverride("normal", normal);
        filter.AddThemeStyleboxOverride("pressed", ctx.PressedWellStyle(underlineBottom: true, padX: 4, padY: 2));
        choices.Visible = false;
        filter.Toggled += open =>
        {
            ctx.PlayCue?.Invoke("ui_select");
            choices.Visible = open;
            filter.Text = current + (open ? " ▲" : " ▼");
        };
        row.AddChild(filter);
        var count = ShellRegionVisualsView.MakeLabel(ctx, queue, "shell.sans", 12, "shell.paper_muted", tabular: true);
        count.Name = "RegionBuildQueue";
        count.SizeFlagsStretchRatio = queue.Contains('\n') ? 1.6f : .9f;
        ShellRegionVisualsView.WrapLabel(count);
        count.HorizontalAlignment = HorizontalAlignment.Center;
        count.AddThemeFontSizeOverride("font_size", Math.Max(14, Ui.Text(12)));
        row.AddChild(count);
        return row;
    }

    private static void AddCategoryAndCatalogBar(ShellContext ctx, VBoxContainer bodyRows, string queue, Action onQueued)
    {
        var touch = ShellRegionVisualsView.TouchLayout(ctx);
        var bar = CategoryBar(touch);
        var chipNorm = ctx.NineSlice("button_umber_9s", 8, 4, 2, 4, 2, "shell.plate_top", "shell.engrave", 2);
        var chipOn = ctx.PressedWellStyle(underlineBottom: true, padX: 4, padY: 2);
        Container top = touch ? BuildFilterBar(ctx, bodyRows, bar, queue, chipNorm) : bar;
        bodyRows.AddChild(bar);
        foreach (var (cat, locKey) in ShellConstructionCards.Categories)
        {
            var captured = cat;
            var b = CategoryButton(ctx, (cat, locKey), touch, (chipNorm, chipOn));
            b.Pressed += () => { ctx.PlayCue?.Invoke("ui_select"); ctx.RegionBuildCategory = captured; onQueued?.Invoke(); };
            bar.AddChild(b);
        }

        var fullBtn = new Button
        {
            Name = "ShellRegBuildOpenFull", Text = Loc.Get("shell.ws.build.open_catalog"),
            CustomMinimumSize = new Vector2(64, touch ? 44 : 24), ClipText = !touch,
            AutowrapMode = touch ? TextServer.AutowrapMode.WordSmart : TextServer.AutowrapMode.Off,
            SizeFlagsHorizontal = touch ? Control.SizeFlags.ExpandFill : Control.SizeFlags.Fill,
            TooltipText = Ui.Tip(Loc.Get("shell.tab_build")),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None
        };
        fullBtn.AddThemeStyleboxOverride("normal", ctx.NineSlice("button_brass_cta_9s", 8, 6, 2, 6, 2, "shell.plate_top", "shell.brass_hi", 2));
        fullBtn.AddThemeFontOverride("font", ctx.Font("shell.serif_semibold"));
        fullBtn.AddThemeFontSizeOverride("font_size", touch ? Math.Max(15, Ui.Text(10)) : Ui.Text(10));
        fullBtn.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        fullBtn.Pressed += () => { ctx.PlayCue?.Invoke("ui_select"); ctx.OpenConstruction?.Invoke(); };
        top.AddChild(fullBtn);
    }

    private static Container CategoryBar(bool touch)
    {
        Container bar = touch ? new GridContainer { Columns = 2 } : new HBoxContainer();
        bar.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        bar.ClipContents = true;
        if (touch)
        {
            bar.AddThemeConstantOverride("h_separation", 6);
            bar.AddThemeConstantOverride("v_separation", 6);
        }
        else bar.AddThemeConstantOverride("separation", 3);
        return bar;
    }

    private static Button CategoryButton(ShellContext ctx, (ConstructionCategory Category, string LocKey) category,
        bool touch, (StyleBox Normal, StyleBox Active) styles)
    {
        var (cat, locKey) = category;
        var on = ctx.RegionBuildCategory == cat;
        var b = new Button
        {
            Name = "ShellRegBuildCat_" + cat, Text = Loc.Get(locKey),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, touch ? 46 : 24),
            ClipText = !touch,
            AutowrapMode = touch ? TextServer.AutowrapMode.WordSmart : TextServer.AutowrapMode.Off,
            TextOverrunBehavior = touch ? TextServer.OverrunBehavior.NoTrimming : TextServer.OverrunBehavior.TrimEllipsis,
            TooltipText = Ui.Tip(Loc.Get(locKey)),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None
        };
        b.AddThemeStyleboxOverride("normal", on ? styles.Active : styles.Normal);
        b.AddThemeFontOverride("font", ctx.Font("shell.sans"));
        b.AddThemeFontSizeOverride("font_size", touch ? Math.Max(15, Ui.Text(10)) : Ui.Text(10));
        b.AddThemeColorOverride("font_color", Ui.Colour(on ? "shell.paper" : "shell.paper_faint"));
        return b;
    }

    // Keep one price and staffing preview for both the card and its tooltip.
    private readonly struct Offer
    {
        internal readonly BuildingKind Kind;
        internal readonly ConstructionCost.SitePrice Price;
        internal readonly string NameKey, Refusal, Tip;
        internal readonly int Days, Levels;
        internal readonly bool Disabled, LowFunds, Touch;
        internal readonly (string Added, string Brief, string Detail) Jobs;
        internal readonly (string Amount, string Output, string Brief, string Detail) Yard;

        internal Offer(RegionalBuildSite site, BuildingKind kind, RowActions panel)
        {
            var (world, owner, state) = site;
            Kind = kind;
            var def = BuildingEraPresentation.Definition(world, kind);
            NameKey = def.Name;
            Price = ConstructionCost.Quote(world, owner, state, kind);
            Days = ConstructionCost.ExpectedDays(world, owner, kind);
            Levels = state.Buildings.GetValueOrDefault(kind);
            Refusal = ConstructionAdmission.Refusal(world, owner, state, kind);
            Disabled = panel.Observer || !string.IsNullOrEmpty(Refusal);
            LowFunds = owner.Treasury < MathF.Min(0.05f, Price.Cost);

            Tip = $"{Loc.Get(def.Name)} ({ConstructionRoiHelper.SiteMoney(Price.Cost)} · {Days} {Loc.Get("days")})\n{Loc.Get(def.Description)}";
            Tip += ConstructionRoiHelper.LocalWorks(Price);
            Jobs = ConstructionRoiHelper.Jobs(world, owner, state, kind);
            Yard = BuildingEraPresentation.ShipyardPreview(world, state, kind);
            if (Yard.Detail.Length > 0) Tip += "\n" + Yard.Detail;
            if (Jobs.Detail.Length > 0) Tip += "\n" + Jobs.Detail;
            if (!string.IsNullOrEmpty(Refusal)) Tip += "\n" + Loc.Format("shell.ws.reg.build_blocked_fmt", Refusal);
            Touch = ShellRegionVisualsView.TouchLayout(panel.Context);
        }

        internal bool RefusalBelow => Touch && !string.IsNullOrEmpty(Refusal);

        internal (string Text, string Hint, int Quantity) OrderLabel(string text, int requested, int slots, Nation owner)
        {
            if (Disabled || requested == 1) return (text, Tip, requested);
            var (count, total) = ConstructionRoiHelper.BatchOrder(Price, Math.Min(requested, slots), owner);
            if (count < 1) return (text, Tip, requested);
            // A numbered order must never grow beyond the displayed count if a slot
            // opens before the click. "All" still targets the available slots.
            var hint = total + "\n+1 · " + Tip;
            if (requested == 3 && count < 3) return (count == 2 ? "×2" : "×1", hint, count);
            return (text, hint, requested);
        }
    }

    private static void AddRegionBuildRow(RowActions panel, VBoxContainer bodyRows, RegionalBuildSite site, BuildingKind kind)
    {
        var offer = new Offer(site, kind, panel);
        var (row, column) = AddCard(panel.Context, bodyRows, offer);
        var (name, price) = AddLabels(panel.Context, row, offer);
        if (column is not null)
        {
            var why = ShellRegionVisualsView.MakeLabel(panel.Context, offer.Refusal, "shell.sans", 11, "shell.state.warning_text");
            why.Name = "RegionBuildingRefusal";
            ShellRegionVisualsView.WrapLabel(why);
            column.AddChild(why);
            // A refusal replaces purchase controls, but an existing building can still be demolished.
            if (offer.Levels == 0 || panel.Observer) return;
        }

        var controls = offer.Touch ? AddTouchControls(row, offer.Levels) : row;
        if (offer.Yard.Amount.Length > 0) FitShipyard(name, price, offer);
        AddOrderButtons(panel, site, controls, offer);
    }

    private static (HBoxContainer Row, VBoxContainer RefusalColumn) AddCard(
        ShellContext ctx, VBoxContainer bodyRows, in Offer offer)
    {
        var touch = offer.Touch;
        var card = new PanelContainer { Name = "RegionBuilding_" + offer.Kind, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            ClipContents = true, TooltipText = Ui.Tip(offer.Tip) };
        int pad = touch ? 1 : 4;
        int inset = touch ? 2 : 5;
        card.AddThemeStyleboxOverride("panel", ctx.BorderedBox("shell.plate_bottom", offer.Disabled ? "shell.rule" : "shell.engrave", 1, 3, inset, pad, inset, pad));
        bodyRows.AddChild(card);

        // Prices use the flexible left column, orders retain their fixed tap
        // targets on the right. Refusals get the entire width underneath.
        var row = new HBoxContainer { ClipContents = true };
        row.AddThemeConstantOverride("separation", touch ? 3 : 5);
        VBoxContainer column = null;
        if (offer.RefusalBelow)
        {
            column = new VBoxContainer();
            column.AddThemeConstantOverride("separation", 2);
            card.AddChild(column);
            column.AddChild(row);
        }
        else card.AddChild(row);

        if (!touch) AddBuildingIcon(ctx, row, offer);
        return (row, column);
    }

    private static void AddBuildingIcon(ShellContext ctx, HBoxContainer row, in Offer offer)
    {
        if (ShellConstructionCards.BuildingIcon(ctx, offer.Kind) is not { } icon) return;
        row.AddChild(new TextureRect
        {
            Texture = icon, CustomMinimumSize = new Vector2(20, 20),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, Modulate = Ui.Colour(offer.Disabled ? "shell.paper_ghost" : "shell.icon"),
            MouseFilter = Control.MouseFilterEnum.Ignore
        });
    }

    private static (Label Name, Label Price) AddLabels(ShellContext ctx, HBoxContainer row, in Offer offer)
    {
        var touch = offer.Touch;
        var infoCol = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        infoCol.AddThemeConstantOverride("separation", 0);
        row.AddChild(infoCol);

        var nm = new Label { Text = Loc.Get(offer.NameKey), VerticalAlignment = VerticalAlignment.Center, ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        nm.AddThemeFontOverride("font", ctx.Font("shell.sans"));
        nm.AddThemeFontSizeOverride("font_size", touch ? Math.Max(16, Ui.Text(12)) : Ui.Text(12));
        nm.AddThemeColorOverride("font_color", Ui.Colour(offer.Disabled ? touch ? "shell.paper_muted" : "shell.paper_faint" : "shell.paper"));
        infoCol.AddChild(nm);

        var meta = new Label { Text = Loc.Format("shell.ws.reg.build_meta_fmt", offer.Levels, ConstructionRoiHelper.SiteMoney(offer.Price.Cost), offer.Days), VerticalAlignment = VerticalAlignment.Center, ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        meta.AddThemeFontOverride("font", ctx.Font("shell.sans", tabular: true));
        meta.AddThemeFontSizeOverride("font_size", touch ? Math.Max(14, Ui.Text(10)) : Ui.Text(10));
        meta.AddThemeColorOverride("font_color", Ui.Colour(offer.LowFunds ? "shell.state.warning_text" : "shell.paper_faint"));
        FormatPrice(nm, meta, offer);
        infoCol.AddChild(meta);
        if (touch)
        {
            nm.Name = "RegionBuildingName";
            meta.Name = "RegionBuildingPrice";
            ShellRegionVisualsView.WrapLabel(nm);
            ShellRegionVisualsView.WrapLabel(meta);
            infoCol.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        }
        return (nm, meta);
    }

    private static void FormatPrice(Label nm, Label meta, in Offer offer)
    {
        var jobs = offer.Jobs;
        if (offer.Touch)
        {
            // Reserve the existing price line for cost, days and the extra posts.
            // A small workshop also shows the local filling estimate here.
            if (offer.Levels > 0) nm.Text += " · " + Loc.Format("works.staff.level", offer.Levels);
            meta.Text = Loc.Format("works.staff.price", ConstructionRoiHelper.SiteMoney(offer.Price.Cost), offer.Days);
            if (!offer.Disabled && jobs.Added.Length > 0)
                meta.Text += offer.Price.LevelSize is > 0f and < 1f ? "\n" + jobs.Brief : " " + jobs.Added;
        }
        else if (!offer.Disabled && jobs.Brief.Length > 0) meta.Text += " · " + jobs.Brief;
        meta.Text += ConstructionRoiHelper.LocalWorks(offer.Price, brief: true);
    }

    private static HBoxContainer AddTouchControls(HBoxContainer row, int levels)
    {
        var controls = new HBoxContainer { Name = "RegionBuildControls", SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
        controls.AddThemeConstantOverride("separation", levels > 0 ? 2 : 4);
        row.AddChild(controls);
        return controls;
    }

    private static void FitShipyard(Label nm, Label meta, in Offer offer)
    {
        var touch = offer.Touch;
        var yard = offer.Yard;
        // Use existing space only. Long translated names and regional staffing
        // may already wrap on a phone. Preserve the number of lines for both.
        string title = nm.Text, price = meta.Text;
        var options = new[] { yard.Brief, yard.Output, yard.Amount };
        string WithRoom(Label label, string original)
        {
            float width = label.Size.X;
            if (width < 4) return original;
            var font = label.GetThemeFont("font");
            int size = label.GetThemeFontSize("font_size");
            float height = touch ? font.GetMultilineStringSize(original, HorizontalAlignment.Left, width, size).Y : 0;
            foreach (var suffix in options)
            {
                var text = original + " · " + suffix;
                if (touch ? font.GetMultilineStringSize(text, HorizontalAlignment.Left, width - 2, size).Y <= height
                    : font.GetStringSize(text, fontSize: size).X + 2 <= width) return text;
            }
            return original;
        }
        void FitYard()
        {
            var heading = WithRoom(nm, title);
            var terms = heading == title ? WithRoom(meta, price) : price;
            if (nm.Text != heading) nm.Text = heading;
            if (meta.Text != terms) meta.Text = terms;
        }
        nm.Resized += FitYard;
        meta.Resized += FitYard;
        FitYard();
    }

    private static void AddOrderButtons(RowActions panel, RegionalBuildSite site, HBoxContainer controls, in Offer offer)
    {
        var ctx = panel.Context;
        var kind = offer.Kind;
        var chipNormal = ctx.NineSlice("button_umber_9s", 8, 5, 2, 5, 2, "shell.plate_top", "shell.engrave", 2);
        var chipHover = ctx.BorderedBox("shell.plate_hover", "shell.brass_hi", 1, 2, 5, 2, 5, 2);
        var chipDisabled = ctx.BorderedBox("shell.well_bottom", "shell.rule", 1, 2, 5, 2, 5, 2);
        var buttons = new OrderButtons(ctx, chipNormal, chipHover, chipDisabled);

        if (offer.Levels > 0 && !panel.Observer)
        {
            var refund = ConstructionCost.DemolitionProceeds(site.World, site.Owner, site.State, kind);
            var dem = buttons.Create("−", false, 24,
                Loc.Format("shell.ws.build.demolish_tip_fmt", site.State.DisplayName, ConstructionRoiHelper.SiteMoney(refund)));
            if (offer.Touch) dem.AddThemeColorOverride("font_color", Ui.Colour("shell.state.negative_text"));
            dem.Pressed += () => Demolish(panel, site, kind);
            controls.AddChild(dem);
        }

        if (offer.RefusalBelow) return;
        foreach (var (chipText, count) in new[] { ("+1", 1), ("×3", 3), (Loc.Get("shell.chip_all"), 99) })
        {
            var (text, hint, quantity) = offer.OrderLabel(chipText, count, panel.OpenSlots, site.Owner);
            var chip = buttons.Create(text, offer.Disabled, 30, hint);
            chip.Pressed += () => QueueRegionalBuild(panel, site, kind, quantity);
            controls.AddChild(chip);
        }
    }

    private readonly record struct OrderButtons(ShellContext Context, StyleBox Normal, StyleBox Hover, StyleBox Disabled)
    {
        internal Button Create(string text, bool disabled, int minW, string tip)
        {
            var ctx = Context;
            var touch = ShellRegionVisualsView.TouchLayout(ctx);
            var chip = new Button
            {
                Text = text, Disabled = disabled, CustomMinimumSize = touch ? new Vector2(46, 44) : new Vector2(minW, 24),
                SizeFlagsHorizontal = touch ? Control.SizeFlags.ExpandFill : Control.SizeFlags.Fill,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, TooltipText = Ui.Tip(tip),
                MouseDefaultCursorShape = disabled ? Control.CursorShape.Arrow : Control.CursorShape.PointingHand,
                FocusMode = Control.FocusModeEnum.None
            };
            chip.AddThemeStyleboxOverride("normal", Normal);
            chip.AddThemeStyleboxOverride("hover", Hover);
            chip.AddThemeStyleboxOverride("disabled", Disabled);
            chip.AddThemeFontOverride("font", ctx.Font("shell.sans", tabular: true));
            chip.AddThemeFontSizeOverride("font_size", touch ? Math.Max(16, Ui.Text(10)) : Ui.Text(10));
            chip.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
            chip.AddThemeColorOverride("font_disabled_color", Ui.Colour("shell.paper_ghost"));
            return chip;
        }
    }

    private static void Demolish(RowActions panel, RegionalBuildSite site, BuildingKind kind)
    {
        panel.Context.PlayCue?.Invoke("ui_select");
        ImmediateCampaignCommands.Commit(site.World, new DemolishBuildingCommand
        {
            IssuerId = site.Owner.Id, StateMapIndex = site.State.MapIndex, Building = kind
        });
        panel.OnQueued?.Invoke();
        panel.Context.RefreshAll?.Invoke();
    }

    private static void QueueRegionalBuild(RowActions panel, RegionalBuildSite site, BuildingKind kind, int count)
    {
        var everywhere = Input.IsKeyPressed(Key.Shift);
        var (ctx, feedbackLabel, onQueued, _) = panel;
        var (world, owner, state) = site;
        ctx.PlayCue?.Invoke("ui_select");
        var targets = everywhere ? world.StatesOf(owner).ToArray() : new[] { state };
        var queued = 0;
        foreach (var st in targets)
        {
            for (var k = 0; k < count; k++)
            {
                if (ConstructionAdmission.Refusal(world, owner, st, kind).Length > 0) break;
                ImmediateCampaignCommands.Commit(world, new QueueConstructionCommand { IssuerId = owner.Id, StateMapIndex = st.MapIndex, Building = kind });
                queued++;
            }
        }
        feedbackLabel.Visible = true;
        feedbackLabel.Text = queued > 0
            ? Loc.Format("shell.queued_sites_fmt", queued, Loc.Get(BuildingCatalog.Get(kind).Name))
            : Loc.Get("All construction slots are busy or treasury is insufficient.");
        onQueued?.Invoke();
        ctx.RefreshAll?.Invoke();
    }
}
