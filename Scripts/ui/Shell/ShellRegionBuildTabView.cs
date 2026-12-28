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
    public static void PopulateBuildRows(
        ShellContext ctx, VBoxContainer bodyRows, Label feedbackLabel,
        Campaign world, Nation owner, ScenarioState state, string queue, Action onQueued)
    {
        var observer = ctx.IsObserverMode?.Invoke() ?? world.ObserverMode;
        if (ShellRegionVisualsView.TouchLayout(ctx) && owner.Treasury > 0f && MarketSystem.HasHouseholdJobs(world, state))
        {
            var staff = MarketSystem.StaffRegion(world, state, nation: owner);
            var available = BuildingEraPresentation.Unemployed(staff);
            queue += "\n" + Loc.Format("works.staff.free", available < 100_000 ? Fmt.PeopleExact(available) : Fmt.People(available));
        }
        AddCategoryAndCatalogBar(ctx, bodyRows, queue, onQueued);

        var activeCat = ctx.RegionBuildCategory;
        foreach (var kind in BuildingCatalog.All)
        {
            if (activeCat != ConstructionCategory.All && ShellConstructionCards.CategoryOf(kind) != activeCat)
                continue;
            AddRegionBuildRow(ctx, bodyRows, feedbackLabel, world, owner, state, kind, observer, onQueued);
        }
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
        Container bar = touch ? new GridContainer { Columns = 2 } : new HBoxContainer();
        bar.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        bar.ClipContents = true;
        if (touch)
        {
            bar.AddThemeConstantOverride("h_separation", 6);
            bar.AddThemeConstantOverride("v_separation", 6);
        }
        else bar.AddThemeConstantOverride("separation", 3);
        var chipNorm = ctx.NineSlice("button_umber_9s", 8, 4, 2, 4, 2, "shell.plate_top", "shell.engrave", 2);
        var chipOn = ctx.PressedWellStyle(underlineBottom: true, padX: 4, padY: 2);
        Container top = touch ? BuildFilterBar(ctx, bodyRows, bar, queue, chipNorm) : bar;
        bodyRows.AddChild(bar);
        foreach (var (cat, locKey) in ShellConstructionCards.Categories)
        {
            var captured = cat;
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
            b.AddThemeStyleboxOverride("normal", on ? chipOn : chipNorm);
            b.AddThemeFontOverride("font", ctx.Font("shell.sans"));
            b.AddThemeFontSizeOverride("font_size", touch ? Math.Max(15, Ui.Text(10)) : Ui.Text(10));
            b.AddThemeColorOverride("font_color", Ui.Colour(on ? "shell.paper" : "shell.paper_faint"));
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

    private static void AddRegionBuildRow(
        ShellContext ctx, VBoxContainer bodyRows, Label feedbackLabel,
        Campaign world, Nation owner, ScenarioState state, BuildingKind kind, bool observer, Action onQueued)
    {
        var def = BuildingEraPresentation.Definition(world, kind);
        var quote = ConstructionCost.Quote(world, owner, state, kind);
        var cost = quote.Cost;
        var days = ConstructionCost.ExpectedDays(world, owner, kind);
        var builtLv = state.Buildings.GetValueOrDefault(kind);
        var blockedReason = ConstructionAdmission.Refusal(world, owner, state, kind);
        var disabled = observer || !string.IsNullOrEmpty(blockedReason);
        var lowFunds = owner.Treasury < MathF.Min(0.05f, cost);

        var tipText = $"{Loc.Get(def.Name)} ({Fmt.Money(cost)} · {days} {Loc.Get("days")})\n{Loc.Get(def.Description)}";
        tipText += ConstructionRoiHelper.LocalWorks(quote);
        var jobs = ConstructionRoiHelper.Jobs(world, owner, state, kind);
        var yard = BuildingEraPresentation.ShipyardPreview(world, state, kind);
        if (yard.Detail.Length > 0) tipText += "\n" + yard.Detail;
        if (jobs.Detail.Length > 0) tipText += "\n" + jobs.Detail;
        if (!string.IsNullOrEmpty(blockedReason)) tipText += "\n" + Loc.Format("shell.ws.reg.build_blocked_fmt", blockedReason);

        var touch = ShellRegionVisualsView.TouchLayout(ctx);
        var card = new PanelContainer { Name = "RegionBuilding_" + kind, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            ClipContents = true, TooltipText = Ui.Tip(tipText) };
        int pad = touch ? 1 : 4;
        int inset = touch ? 2 : 5;
        card.AddThemeStyleboxOverride("panel", ctx.BorderedBox("shell.plate_bottom", disabled ? "shell.rule" : "shell.engrave", 1, 3, inset, pad, inset, pad));
        bodyRows.AddChild(card);

        // Prices use the flexible left column, orders retain their fixed tap
        // targets on the right. Refusals get the entire width underneath.
        var row = new HBoxContainer { ClipContents = true };
        row.AddThemeConstantOverride("separation", touch ? 3 : 5);
        var controls = row;
        VBoxContainer column = null;
        if (touch && !string.IsNullOrEmpty(blockedReason))
        {
            column = new VBoxContainer();
            column.AddThemeConstantOverride("separation", 2);
            card.AddChild(column);
            column.AddChild(row);
        }
        else card.AddChild(row);

        if (!touch && ShellConstructionCards.BuildingIcon(ctx, kind) is { } bldIco)
        {
            row.AddChild(new TextureRect
            {
                Texture = bldIco, CustomMinimumSize = new Vector2(20, 20),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, Modulate = Ui.Colour(disabled ? "shell.paper_ghost" : "shell.icon"),
                MouseFilter = Control.MouseFilterEnum.Ignore
            });
        }

        var infoCol = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        infoCol.AddThemeConstantOverride("separation", 0);
        row.AddChild(infoCol);

        var nm = new Label { Text = Loc.Get(def.Name), VerticalAlignment = VerticalAlignment.Center, ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        nm.AddThemeFontOverride("font", ctx.Font("shell.sans"));
        nm.AddThemeFontSizeOverride("font_size", touch ? Math.Max(16, Ui.Text(12)) : Ui.Text(12));
        nm.AddThemeColorOverride("font_color", Ui.Colour(disabled ? touch ? "shell.paper_muted" : "shell.paper_faint" : "shell.paper"));
        infoCol.AddChild(nm);

        var meta = new Label { Text = Loc.Format("shell.ws.reg.build_meta_fmt", builtLv, Fmt.Money(cost), days), VerticalAlignment = VerticalAlignment.Center, ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        meta.AddThemeFontOverride("font", ctx.Font("shell.sans", tabular: true));
        meta.AddThemeFontSizeOverride("font_size", touch ? Math.Max(14, Ui.Text(10)) : Ui.Text(10));
        meta.AddThemeColorOverride("font_color", Ui.Colour(lowFunds ? "shell.state.warning_text" : "shell.paper_faint"));
        if (touch)
        {
            // Reserve the existing price line for cost, days and the extra posts.
            // A small workshop also shows the local filling estimate here.
            if (builtLv > 0) nm.Text += " · " + Loc.Format("works.staff.level", builtLv);
            meta.Text = Loc.Format("works.staff.price", Fmt.Money(cost), days);
            if (!disabled && jobs.Added.Length > 0)
                meta.Text += quote.LevelSize is > 0f and < 1f ? "\n" + jobs.Brief : " " + jobs.Added;
        }
        else if (!disabled && jobs.Brief.Length > 0) meta.Text += " · " + jobs.Brief;
        meta.Text += ConstructionRoiHelper.LocalWorks(quote, brief: true);
        infoCol.AddChild(meta);
        if (touch)
        {
            nm.Name = "RegionBuildingName";
            meta.Name = "RegionBuildingPrice";
            ShellRegionVisualsView.WrapLabel(nm);
            ShellRegionVisualsView.WrapLabel(meta);
            infoCol.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
            if (column is not null)
            {
                var why = ShellRegionVisualsView.MakeLabel(ctx, blockedReason, "shell.sans", 11, "shell.state.warning_text");
                why.Name = "RegionBuildingRefusal";
                ShellRegionVisualsView.WrapLabel(why);
                column.AddChild(why);
                // The refusal replaces only unavailable purchase buttons.
                // An existing building can still be demolished.
                if (builtLv == 0 || observer) return;
            }
            controls = new HBoxContainer { Name = "RegionBuildControls", SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
            controls.AddThemeConstantOverride("separation", builtLv > 0 ? 2 : 4);
            row.AddChild(controls);
        }

        if (yard.Amount.Length > 0)
        {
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

        var chipNormal = ctx.NineSlice("button_umber_9s", 8, 5, 2, 5, 2, "shell.plate_top", "shell.engrave", 2);
        var chipHover = ctx.BorderedBox("shell.plate_hover", "shell.brass_hi", 1, 2, 5, 2, 5, 2);
        var chipDisabled = ctx.BorderedBox("shell.well_bottom", "shell.rule", 1, 2, 5, 2, 5, 2);

        if (builtLv > 0 && !observer)
        {
            var refund = ConstructionCost.DemolitionProceeds(world, owner, state, kind);
            var dem = MakeChip(ctx, "−", false, 24, Loc.Format("shell.ws.build.demolish_tip_fmt", state.DisplayName, Fmt.Money(refund)), chipNormal, chipHover, chipDisabled);
            if (touch) dem.AddThemeColorOverride("font_color", Ui.Colour("shell.state.negative_text"));
            dem.Pressed += () => { ctx.PlayCue?.Invoke("ui_select"); ImmediateCampaignCommands.Commit(world, new DemolishBuildingCommand { IssuerId = owner.Id, StateMapIndex = state.MapIndex, Building = kind }); onQueued?.Invoke(); ctx.RefreshAll?.Invoke(); };
            controls.AddChild(dem);
        }

        if (touch && column is not null) return;
        foreach (var (chipText, count) in new[] { ("+1", 1), ("×3", 3), (Loc.Get("shell.chip_all"), 99) })
        {
            var cCount = count;
            var chip = MakeChip(ctx, chipText, disabled, 30, tipText, chipNormal, chipHover, chipDisabled);
            chip.Pressed += () => QueueRegionalBuild(ctx, feedbackLabel, world, owner, state, kind, cCount, Input.IsKeyPressed(Key.Shift), onQueued);
            controls.AddChild(chip);
        }
    }

    private static Button MakeChip(ShellContext ctx, string text, bool disabled, int minW, string tip, StyleBox norm, StyleBox hov, StyleBox dis)
    {
        var touch = ShellRegionVisualsView.TouchLayout(ctx);
        var chip = new Button
        {
            Text = text, Disabled = disabled, CustomMinimumSize = touch ? new Vector2(46, 44) : new Vector2(minW, 24),
            SizeFlagsHorizontal = touch ? Control.SizeFlags.ExpandFill : Control.SizeFlags.Fill,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, TooltipText = Ui.Tip(tip),
            MouseDefaultCursorShape = disabled ? Control.CursorShape.Arrow : Control.CursorShape.PointingHand,
            FocusMode = Control.FocusModeEnum.None
        };
        chip.AddThemeStyleboxOverride("normal", norm);
        chip.AddThemeStyleboxOverride("hover", hov);
        chip.AddThemeStyleboxOverride("disabled", dis);
        chip.AddThemeFontOverride("font", ctx.Font("shell.sans", tabular: true));
        chip.AddThemeFontSizeOverride("font_size", touch ? Math.Max(16, Ui.Text(10)) : Ui.Text(10));
        chip.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        chip.AddThemeColorOverride("font_disabled_color", Ui.Colour("shell.paper_ghost"));
        return chip;
    }

    private static void QueueRegionalBuild(
        ShellContext ctx, Label feedbackLabel, Campaign world, Nation owner,
        ScenarioState state, BuildingKind kind, int count, bool everywhere, Action onQueued)
    {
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
