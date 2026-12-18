using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Rich overview &amp; society telemetry cards for <see cref="ShellCountryDossierView"/>:
/// 6-pill national standing KPI grid, Territory &amp; Industry summary card, and
/// population-weighted National Demography card (exact population, age structure,
/// employment, basic needs coverage, and vital/migration flows). Zero raw Color literals.
/// </summary>
internal static class ShellCountryTelemetryView
{
    public static void AddStandingGrid(
        ShellContext ctx, VBoxContainer parent, Campaign world, Nation nation, bool showTreasury)
    {
        var grid = new GridContainer { Columns = 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        grid.AddThemeConstantOverride("h_separation", 6);
        grid.AddThemeConstantOverride("v_separation", 4);
        parent.AddChild(grid);

        var states = world.StatesOf(nation);
        var regSub = Loc.Format("shell.aaa.regions_count_fmt", states.Length);
        var popTip = $"{Loc.Get("Population")}{DealOrForce.Simulation.Loc.Colon}{Fmt.PeopleExact(nation.Population)}\n{regSub}";
        AddPillCard(ctx, grid, "icon_population", Loc.Get("Population"), Fmt.People(nation.Population),
            "shell.paper", regSub, "shell.paper_faint", popTip);

        var gdpPc = ShellCornerTelemetry.FormatGdpPerCapita(nation.Gdp, nation.Population);
        var gdpSub = Loc.Format("shell.aaa.per_capita_short_fmt", gdpPc);
        var gdpTip = $"{Loc.Get("GDP")}{DealOrForce.Simulation.Loc.Colon}{Fmt.MoneyExact(nation.Gdp)}\n{Loc.Get("GDP per head")}{DealOrForce.Simulation.Loc.Colon}{gdpPc}";
        AddPillCard(ctx, grid, "icon_gdp", Loc.Get("GDP"), Fmt.Money(nation.Gdp),
            "shell.brass_hi", gdpSub, "shell.paper_faint", gdpTip);

        var trVal = showTreasury ? Fmt.Money(nation.Treasury) : "—";
        var trTok = showTreasury && nation.Treasury < 0f ? "shell.state.negative_text" : "shell.paper";
        var balSub = showTreasury
            ? $"{Fmt.MoneyDelta(nation.WeeklyBalance)}/{Loc.Get("week")}"
            : Loc.Get("shell.aaa.intel_hidden");
        var balTok = showTreasury
            ? (nation.WeeklyBalance < -0.0005f ? "shell.state.negative_text" : "shell.state.positive")
            : "shell.paper_faint";
        var trTip = showTreasury
            ? $"{Loc.Get("Treasury")}{DealOrForce.Simulation.Loc.Colon}{Fmt.MoneyExact(nation.Treasury)}\n{Loc.Get("Balance")}{DealOrForce.Simulation.Loc.Colon}{Fmt.MoneyDelta(nation.WeeklyBalance)}/{Loc.Get("week")}"
            : Loc.Get("shell.aaa.intel_hidden");
        AddPillCard(ctx, grid, "icon_treasury", Loc.Get("Treasury"), trVal, trTok, balSub, balTok, trTip);

        var debt = SovereignFinance.Outstanding(nation);
        var debtPct = (debt / MathF.Max(0.01f, nation.Gdp)) * 100f;
        var inflPct = nation.Inflation * 100f;
        var debtInflVal = showTreasury ? Fmt.Pc($"{debtPct:0.#}% · {inflPct:0.0}%") : Fmt.Pc($"— · {inflPct:0.0}%");
        var debtInflTok = (showTreasury && debtPct > 90f) || nation.Inflation > 0.12f
            ? "shell.state.negative_text"
            : (showTreasury && debtPct > 55f) || nation.Inflation > 0.06f
                ? "shell.state.warning_text"
                : "shell.paper";
        var debtInflTip = showTreasury
            ? Loc.Format("shell.aaa.debt_ratio_tip_fmt", Fmt.MoneyExact(debt), Fmt.PercentPoints(debtPct), Fmt.Percent(nation.Inflation))
            : $"{Loc.Get("Inflation")}{DealOrForce.Simulation.Loc.Colon}{Fmt.Percent(nation.Inflation)}";
        AddPillCard(ctx, grid, "icon_inflation", Loc.Get("shell.aaa.debt_and_inflation"),
            debtInflVal, debtInflTok, tooltip: debtInflTip);

        var reinfSub = nation.ReinforcementCapacity > 0
            ? Loc.Format("shell.aaa.reinf_short_fmt", Fmt.People(nation.ReinforcementCapacity))
            : "";
        var free = ServicePoolText.Free(world, nation);
        var manTip = $"{Loc.Get("Manpower")}{DealOrForce.Simulation.Loc.Colon}{Fmt.PeopleExact(free)}" +
            (nation.ReinforcementCapacity > 0
                ? $"\n{Loc.Format("shell.clarity.reinf_rate_fmt", Fmt.People(nation.ReinforcementCapacity))}"
                : "");
        AddPillCard(ctx, grid, "icon_manpower", Loc.Get("Manpower"), Fmt.People(free),
            "shell.paper", reinfSub, "shell.state.positive", manTip);

        var (divs, hulls, wings) = CountArmedForces(world, nation.Id);
        var divInt = (int)MathF.Ceiling(divs);
        var forcesMain = $"{divInt} {Loc.Get("shell.div_short")}";
        var forcesSub = Loc.Format("shell.aaa.forces_sub_fmt", hulls, wings);
        var forcesTip = Loc.Format("shell.aaa.forces_tip_fmt", divInt, hulls, wings);
        AddPillCard(ctx, grid, "icon_military", Loc.Get("Armed forces"), forcesMain,
            "shell.paper", forcesSub, "shell.paper_faint", forcesTip);

        var prestigeVal = MathF.Round(nation.Prestige);
        var eqPrestige = MathF.Round(PrestigeSystem.ComputeEquilibrium(world, nation));
        var prestigeRounded = prestigeVal.ToString("N0", Loc.Culture);
        var eqRounded = eqPrestige.ToString("N0", Loc.Culture);
        var diff = eqPrestige - prestigeVal;
        var eqSubTok = diff > 2f ? "shell.state.positive"
            : diff < -2f ? "shell.state.warning_text"
            : "shell.paper_muted";
        var prestigeSub = diff > 2f
            ? Loc.Format("aaa.ui.prestige_delta_up_fmt", diff.ToString("N0", Loc.Culture), eqRounded)
            : diff < -2f
                ? Loc.Format("aaa.ui.prestige_delta_down_fmt", diff.ToString("N0", Loc.Culture), eqRounded)
                : Loc.Format("aaa.ui.prestige_steady_fmt", eqRounded);
        var prestigeTip = Loc.Format("ui.prestige.dossier_tip_fmt", prestigeRounded, eqRounded);
        AddPillCard(ctx, grid, "icon_victory", Loc.Get("Prestige"), prestigeRounded,
            "shell.brass_hi", prestigeSub, eqSubTok, prestigeTip);

        var totalTechs = TechnologyCatalog.All.Count;
        var activeTech = !string.IsNullOrEmpty(nation.CurrentResearch) ? TechnologyCatalog.Of(nation.CurrentResearch) : null;
        var techSub = activeTech is not null ? Loc.Get(activeTech.Name) : Loc.Get("shell.clarity.no_research");
        AddPillCard(ctx, grid, "icon_research", Loc.Get("Technologies"),
            $"{nation.Technologies.Count}/{totalTechs}",
            "shell.paper", techSub, "shell.paper_faint");
    }

    public static void AddTerritoryIndustryCard(
        ShellContext ctx, VBoxContainer root, Campaign world, Nation nation)
    {
        var states = world.StatesOf(nation);
        var totalBuildings = 0;
        var industryBuildings = 0;
        for (var i = 0; i < states.Length; i++)
        {
            foreach (var (kind, count) in states[i].Buildings)
            {
                if (count <= 0) continue;
                totalBuildings += count;
                if (IsIndustrialBuilding(kind)) industryBuildings += count;
            }
        }

        var running = 0;
        for (var i = 0; i < world.Construction.Count; i++)
            if (world.Construction[i].NationId == nation.Id) running++;
        var slots = ConstructionCost.Limit(world, nation, world.Defines.MaxConstructionProjects);
        var regionBadge = Loc.Format("shell.aaa.regions_count_fmt", states.Length);

        var card = ShellCountryDossierView.MakeSectionCard(
            ctx, root, "ShellOverviewTerritoryIndustryCard", "icon_industry",
            Loc.Get("shell.aaa.territory_industry"), regionBadge, "shell.brass_hi");

        if (card.GetParent<Control>() is { } panel)
        {
            panel.TooltipText = Ui.Tip(Loc.Format("shell.aaa.territory_tip_fmt",
                states.Length, totalBuildings, industryBuildings, running, slots,
                Fmt.Percent(nation.Literacy), Fmt.Percent(nation.StandardOfLiving)));
        }

        var grid = new GridContainer { Columns = 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        grid.AddThemeConstantOverride("h_separation", 6);
        grid.AddThemeConstantOverride("v_separation", 4);
        card.AddChild(grid);

        AddPillCard(ctx, grid, "icon_region", Loc.Get("Regions"),
            states.Length.ToString("N0", Loc.Culture));
        AddPillCard(ctx, grid, "icon_industry", Loc.Get("Buildings"),
            totalBuildings.ToString("N0", Loc.Culture), "shell.paper",
            Loc.Format("shell.aaa.industry_count_fmt", industryBuildings));
        AddPillCard(ctx, grid, "icon_shell_crane", Loc.Get("Construction"),
            Loc.Format("shell.aaa.construction_slots_fmt", running, slots),
            running > 0 ? "shell.state.info" : "shell.paper_muted",
            running == 0 ? Loc.Get("shell.aaa.idle_slots") : "");
        AddPillCard(ctx, grid, "icon_urbanisation", Loc.Get("Urbanisation"),
            Fmt.Percent(nation.Urbanisation), "shell.paper");

        ShellRegionVisualsView.AddMeterRow(ctx, card, "icon_literacy", Loc.Get("Literacy"),
            nation.Literacy, Fmt.Percent(nation.Literacy), Ui.Colour("shell.brass_hi"), Loc.Get("Literacy"));
        ShellRegionVisualsView.AddMeterRow(ctx, card, "icon_living", Loc.Get("Standard of living"),
            nation.StandardOfLiving, Fmt.Percent(nation.StandardOfLiving),
            ShellRegionVisualsView.GoodHighColor(nation.StandardOfLiving), Loc.Get("Standard of living"));
    }

    public static void AddSocietyDemographyCard(
        ShellContext ctx, VBoxContainer root, Campaign world, Nation nation)
    {
        var states = world.StatesOf(nation);
        double popSum = 0, youngSum = 0, workSum = 0, oldSum = 0, empSum = 0, needsSum = 0;
        long births = 0, deaths = 0, migration = 0;
        for (var i = 0; i < states.Length; i++)
        {
            var s = states[i];
            if (s is null || s.Population <= 0) continue;
            var pop = (double)s.Population;
            popSum += pop;
            youngSum += pop * Math.Max(0f, s.YoungShare);
            workSum += pop * Math.Max(0f, DemographicCycle.WorkingShare(s));
            oldSum += pop * Math.Max(0f, s.OldShare);
            empSum += pop * Math.Clamp(HouseholdEconomy.Employment(s), 0f, 1f);
            needsSum += pop * Math.Clamp(s.BasicNeedsCoverage, 0f, 1f);
            births += s.ReviewBirths;
            deaths += s.ReviewDeaths;
            migration += s.ReviewNetMigration;
        }

        float young, working, old, employment, basicNeeds;
        if (popSum > 0.0)
        {
            young = (float)(youngSum / popSum);
            working = (float)(workSum / popSum);
            old = (float)(oldSum / popSum);
            employment = (float)(empSum / popSum);
            basicNeeds = (float)(needsSum / popSum);
        }
        else
        {
            young = Math.Max(0f, nation.YoungShare);
            old = Math.Max(0f, nation.OldShare);
            working = Math.Max(0f, nation.WorkingShare > 0f ? nation.WorkingShare : 1f - young - old);
            employment = 0.9f;
            basicNeeds = 1f;
            births = nation.ReviewBirths;
            deaths = nation.ReviewDeaths;
            migration = nation.ReviewNetMigration;
        }

        var ageSum = young + working + old;
        if (ageSum > 0.001f) { young /= ageSum; working /= ageSum; old /= ageSum; }
        else { young = 0.30f; working = 0.61f; old = 0.09f; }

        var card = ShellCountryDossierView.MakeSectionCard(
            ctx, root, "ShellSocietyDemographyCard", "icon_population",
            Loc.Get("shell.aaa.society_demography"),
            Loc.Format("shell.aaa.regions_count_fmt", states.Length), "shell.brass_hi");

        if (card.GetParent<Control>() is { } panel)
        {
            panel.TooltipText = Ui.Tip(Loc.Format("shell.aaa.demography_tip_fmt",
                Fmt.PeopleExact(nation.Population), states.Length,
                Fmt.Percent(young), Fmt.Percent(working), Fmt.Percent(old),
                Fmt.Percent(employment), Fmt.Percent(basicNeeds)));
        }

        ShellCountryDossierView.AddKvRow(ctx, card, Loc.Get("Population"),
            Fmt.PeopleExact(nation.Population), "shell.paper");
        ShellCountryDossierView.AddKvRow(ctx, card, Loc.Get("Regions"),
            states.Length.ToString("N0", Loc.Culture), "shell.paper_muted");

        card.AddChild(ShellCountryDossierView.MakeLabel(ctx, Loc.Get("shell.aaa.age_structure"),
            "shell.sans", 11, "shell.paper_muted", clip: true));

        var ageSegments = new (string Name, float Share, string Tok)[]
        {
            (Loc.Get("shell.reg_age_young"), young, "shell.state.positive"),
            (Loc.Get("shell.reg_age_work"), working, "shell.state.info"),
            (Loc.Get("shell.reg_age_old"), old, "shell.state.warning")
        };
        AddAgeStackedBar(ctx, card, ageSegments);

        ShellRegionVisualsView.AddMeterRow(ctx, card, "icon_industry", Loc.Get("Employment"),
            employment, Fmt.Percent(employment), ShellRegionVisualsView.GoodHighColor(employment), Loc.Get("Employment"));
        ShellRegionVisualsView.AddMeterRow(ctx, card, "icon_trade", Loc.Get("Basic needs covered"),
            basicNeeds, Fmt.Percent(basicNeeds), ShellRegionVisualsView.GoodHighColor(basicNeeds), Loc.Get("Basic needs covered"));

        var netVital = births - deaths;
        var netVitalStr = netVital == 0 ? "0" : Fmt.PeopleDelta(netVital);
        ShellCountryDossierView.AddKvRow(ctx, card, Loc.Get("shell.aaa.net_vital_label"),
            Loc.Format("shell.aaa.vital_balance_fmt", netVitalStr, Fmt.People(births), Fmt.People(deaths)),
            netVital < 0 ? "shell.state.warning_text" : "shell.state.positive");
        ShellCountryDossierView.AddKvRow(ctx, card, Loc.Get("Net migration"),
            migration == 0 ? "0" : Fmt.PeopleDelta(migration),
            migration < 0 ? "shell.state.warning_text" : "shell.paper");
    }

    internal static void AddPillCard(
        ShellContext ctx, GridContainer parent, string iconName, string label, string value,
        string valTok = "shell.paper", string subValue = "", string subTok = "shell.paper_faint", string tooltip = "")
    {
        var pill = new PanelContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            ClipContents = true,
            TooltipText = string.IsNullOrEmpty(tooltip) ? "" : Ui.Tip(tooltip)
        };
        pill.AddThemeStyleboxOverride("panel", ctx.BorderedBox("shell.well_bottom", "shell.engrave", 1, 2, 7, 5, 7, 5));
        parent.AddChild(pill);

        var row = new HBoxContainer { ClipContents = true };
        row.AddThemeConstantOverride("separation", 6);
        pill.AddChild(row);

        if (ctx.Icon(iconName) is { } tex)
        {
            var ico = new TextureRect
            {
                Texture = tex,
                CustomMinimumSize = new Vector2(16, 16),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            ShellContext.ApplyIconRelief(ico, Ui.Colour("shell.icon"), 0.65f);
            row.AddChild(ico);
        }

        var col = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        col.AddThemeConstantOverride("separation", 1);
        row.AddChild(col);
        col.AddChild(ShellCountryDossierView.MakeLabel(ctx, label, "shell.sans", 10, "shell.paper_muted", clip: true));
        col.AddChild(ShellCountryDossierView.MakeLabel(ctx, value, "shell.sans", 13, valTok, clip: true, tabular: true));
        if (!string.IsNullOrEmpty(subValue))
            col.AddChild(ShellCountryDossierView.MakeLabel(ctx, subValue, "shell.sans", 10, subTok, clip: true, tabular: true));
    }

    internal static void AddCompositionVisual(
        ShellContext ctx, VBoxContainer parent, List<(string Name, float Share, string Tok)> segments)
    {
        var bar = new Control
        {
            CustomMinimumSize = new Vector2(0, 10),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        bar.Draw += () =>
        {
            var sz = bar.Size;
            if (sz.X <= 4f) return;
            bar.DrawRect(new Rect2(0, 0, sz.X, sz.Y), Ui.Colour("shell.well"));
            var x = 0f;
            for (var i = 0; i < segments.Count; i++)
            {
                var w = MathF.Max(1.5f, sz.X * Math.Clamp(segments[i].Share, 0f, 1f));
                if (x + w > sz.X) w = sz.X - x;
                if (w > 0.5f) bar.DrawRect(new Rect2(x, 0, w, sz.Y), Ui.Colour(segments[i].Tok));
                x += w;
                if (x >= sz.X) break;
            }
            bar.DrawRect(new Rect2(0, 0, sz.X, sz.Y), Ui.Colour("shell.engrave"), filled: false, width: 1f);
        };
        parent.AddChild(bar);

        for (var i = 0; i < segments.Count; i++)
        {
            var seg = segments[i];
            var row = new HBoxContainer { ClipContents = true };
            row.AddThemeConstantOverride("separation", 6);
            row.AddChild(new ColorRect
            {
                CustomMinimumSize = new Vector2(8, 8),
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                Color = Ui.Colour(seg.Tok),
                MouseFilter = Control.MouseFilterEnum.Ignore
            });
            row.AddChild(ShellCountryDossierView.MakeLabel(ctx, seg.Name, "shell.sans", 11, "shell.paper_muted", clip: true, expand: true));
            var pct = ShellCountryDossierView.MakeLabel(ctx, $"{seg.Share:P1}", "shell.sans", 11, "shell.paper", tabular: true);
            pct.HorizontalAlignment = HorizontalAlignment.Right;
            row.AddChild(pct);
            parent.AddChild(row);
        }
    }

    internal static void AddProgressBar(VBoxContainer parent, float frac01, string colorTok)
    {
        var bar = new Control
        {
            CustomMinimumSize = new Vector2(0, 6),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        bar.Draw += () =>
        {
            var sz = bar.Size;
            if (sz.X <= 4f) return;
            bar.DrawRect(new Rect2(0, 0, sz.X, sz.Y), Ui.Colour("shell.well"));
            var w = sz.X * Math.Clamp(frac01, 0f, 1f);
            if (w > 0.5f) bar.DrawRect(new Rect2(0, 0, w, sz.Y), Ui.Colour(colorTok));
            bar.DrawRect(new Rect2(0, 0, sz.X, sz.Y), Ui.Colour("shell.engrave"), filled: false, width: 1f);
        };
        parent.AddChild(bar);
    }

    private static void AddAgeStackedBar(
        ShellContext ctx, VBoxContainer parent, (string Name, float Share, string Tok)[] segments)
    {
        var barPanel = new PanelContainer
        {
            CustomMinimumSize = new Vector2(0, 10),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            ClipContents = true
        };
        barPanel.AddThemeStyleboxOverride("panel", ctx.BorderedBox("shell.well", "shell.engrave", 1, 2, 1, 1, 1, 1));
        parent.AddChild(barPanel);

        var row = new HBoxContainer { ClipContents = true };
        row.AddThemeConstantOverride("separation", 1);
        barPanel.AddChild(row);
        for (var i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            if (seg.Share <= 0f) continue;
            row.AddChild(new ColorRect
            {
                Color = Ui.Colour(seg.Tok),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                SizeFlagsStretchRatio = Math.Max(0.01f, seg.Share),
                TooltipText = Ui.Tip(Loc.Format("shell.aaa.age_segment_tip_fmt", seg.Name, Fmt.Percent(seg.Share)))
            });
        }

        var legend = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        legend.AddThemeConstantOverride("h_separation", 8);
        legend.AddThemeConstantOverride("v_separation", 2);
        parent.AddChild(legend);
        for (var i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            var chip = new HBoxContainer { ClipContents = true };
            chip.AddThemeConstantOverride("separation", 4);
            chip.AddChild(new ColorRect
            {
                Color = Ui.Colour(seg.Tok),
                CustomMinimumSize = new Vector2(8, 8),
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                MouseFilter = Control.MouseFilterEnum.Ignore
            });
            chip.AddChild(ShellCountryDossierView.MakeLabel(ctx,
                $"{seg.Name} {Fmt.Percent(seg.Share)}", "shell.sans", 10, "shell.paper_muted", tabular: true));
            legend.AddChild(chip);
        }
    }

    private static (float Divisions, int Hulls, int AirWings) CountArmedForces(Campaign world, int nationId)
    {
        var divs = 0f;
        for (var i = 0; i < world.Armies.Count; i++)
            if (world.Armies[i].NationId == nationId) divs += world.Armies[i].Divisions;

        var hulls = 0;
        for (var i = 0; i < world.Fleets.Count; i++)
            if (world.Fleets[i].NationId == nationId && world.Fleets[i].Hulls > 0) hulls += world.Fleets[i].Hulls;

        var wings = 0;
        for (var i = 0; i < world.SupportFormations.Count; i++)
        {
            var f = world.SupportFormations[i];
            if (f.NationId != nationId || f.Strength <= 0.05f) continue;
            if (SupportTypeCatalog.TryGet(f.TypeId, out var type) && type.Kind == SupportKind.Air)
                wings++;
        }
        return (divs, hulls, wings);
    }

    private static bool IsIndustrialBuilding(BuildingKind kind) => kind switch
    {
        BuildingKind.CivilianIndustry or BuildingKind.ArmsIndustry or BuildingKind.ExtractionIndustry or
        BuildingKind.PowerPlant or BuildingKind.Refinery or BuildingKind.ChemicalPlant or
        BuildingKind.Smelter or BuildingKind.ElectronicsPlant or BuildingKind.Shipyard => true,
        _ => false
    };

    /// <summary>
    /// What the country's people lean towards (PartyPolitics.PopularityOf; docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md,
    /// I.1 and I.6), read-only: one bar in the ideologies' own colours, the five largest named with
    /// their shares. Before a country's first weekly review it shows what it leans towards today.
    /// </summary>
    internal static void AddPopularityBar(ShellContext ctx, VBoxContainer card, Campaign world, Nation nation)
    {
        var shares = PartyPolitics.PopularityOf(world, nation, out _);
        if (shares.Count == 0) return;
        var header = ShellCountryDossierView.MakeLabel(ctx, Loc.Get("shell.ideology_popularity"), "shell.sans", 11, "shell.paper_muted", clip: true);
        header.Name = "ShellSocietyPopularityHeader";
        header.TooltipText = Loc.Get("shell.ideology_popularity_hint");
        header.MouseFilter = Control.MouseFilterEnum.Pass;
        card.AddChild(header);
        var fallback = Ui.Colour("shell.paper_faint");
        var segments = new List<(string Name, float Share, Color Colour)>(shares.Count);
        foreach (var (ideology, share) in shares)
        {
            // The ideology's own colour from data; a colour the data does not spell falls back.
            var colour = string.IsNullOrWhiteSpace(ideology.Colour) ? fallback : Color.FromString(ideology.Colour.Trim(), fallback);
            segments.Add((Loc.Get(ideology.Name), share, colour));
        }
        AddShareBar(ctx, card, segments, legendRows: 5);
    }

    /// <summary>Whether the dossier shows all of a country's parties; kept while it is rebuilt.</summary>
    private static bool _allParties;

    /// <summary>The party whose reasons are open in the dossier, by id; "" for none.</summary>
    private static string _openParty = "";

    /// <summary>
    /// The country's parties under the popularity bar (PartyPolitics; docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md,
    /// I.1 and I.6): the three largest - colour, name, "ideology · form", standing, share, the move
    /// over the month - and one button, "All", for up to six. Tapping a row opens its two reasons,
    /// organisation and cohesion in place; rows are not buttons, so the tab gains one button. Every
    /// text is clipped to the card, so a name of 28 letters fits a phone's 600 px at any size.
    /// Underground and banned parties of a country the player cannot inspect show a range.
    /// </summary>
    internal static void AddPartyRows(ShellContext ctx, VBoxContainer card, Campaign world, Nation nation)
    {
        var parties = PartyPolitics.PartiesOf(nation);
        if (parties.Count == 0) return;
        var header = new HBoxContainer { Name = "ShellSocietyPartiesHeader", ClipContents = true };
        header.AddThemeConstantOverride("separation", 6);
        var title = ShellCountryDossierView.MakeLabel(ctx, Loc.Get("shell.parties"), "shell.sans", 11, "shell.paper_muted", clip: true, expand: true);
        title.TooltipText = Loc.Get("shell.parties_hint");
        title.MouseFilter = Control.MouseFilterEnum.Pass;
        header.AddChild(title);
        var nobody = nation.Parties?.Unrepresented ?? 0f;
        if (nobody >= 0.005f)
            header.AddChild(ShellCountryDossierView.MakeLabel(ctx, Loc.Format("shell.party_unrepresented", Fmt.Percent(nobody)),
                "shell.sans", 10, "shell.paper_faint", tabular: true));
        card.AddChild(header);

        var known = CampaignIntel.PlayerCanInspect(world, nation.Id);
        var fallback = Ui.Colour("shell.paper_faint");
        var hidden = new List<Control>(parties.Count);
        for (var i = 0; i < parties.Count; i++)
        {
            var row = PartyRow(ctx, world, nation, parties[i], known, fallback);
            row.Visible = i < 3 || _allParties;
            if (i >= 3) hidden.Add(row);
            card.AddChild(row);
        }
        if (parties.Count <= 3) return;
        var more = new Button
        {
            Name = "ShellSocietyPartiesAll",
            Text = _allParties ? Loc.Get("shell.parties_fewer") : Loc.Format("shell.parties_all", parties.Count),
            SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            FocusMode = Control.FocusModeEnum.None
        };
        more.AddThemeStyleboxOverride("normal", ctx.BorderedBox("shell.well_bottom", "shell.paper_muted", 1, 2, 7, 2, 7, 2));
        more.AddThemeStyleboxOverride("hover", ctx.BorderedBox("shell.plate_hover", "shell.paper", 1, 2, 7, 2, 7, 2));
        more.AddThemeStyleboxOverride("pressed", ctx.PressedWellStyle(padX: 7, padY: 2));
        more.AddThemeFontOverride("font", ctx.Font("shell.sans"));
        more.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        more.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_muted"));
        var count = parties.Count;
        more.Pressed += () =>
        {
            ctx.PlayCue?.Invoke("ui_select");
            _allParties = !_allParties;
            foreach (var row in hidden) row.Visible = _allParties;
            more.Text = _allParties ? Loc.Get("shell.parties_fewer") : Loc.Format("shell.parties_all", count);
        };
        card.AddChild(more);
    }

    /// <summary>One party: a tappable row and its reasons under it, hidden until tapped.</summary>
    private static VBoxContainer PartyRow(ShellContext ctx, Campaign world, Nation nation, Party party, bool known, Color fallback)
    {
        var box = new VBoxContainer { Name = "ShellSocietyParty", ClipContents = true, MouseFilter = Control.MouseFilterEnum.Stop };
        box.AddThemeConstantOverride("separation", 1);
        var ideology = IdeologyCatalog.Of(party.Ideology);
        var colour = string.IsNullOrWhiteSpace(ideology?.Colour) ? fallback : Color.FromString(ideology.Colour.Trim(), fallback);

        var line = new HBoxContainer { ClipContents = true, MouseFilter = Control.MouseFilterEnum.Ignore };
        line.AddThemeConstantOverride("separation", 6);
        line.AddChild(new ColorRect
        {
            CustomMinimumSize = new Vector2(8, 8),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            Color = colour,
            MouseFilter = Control.MouseFilterEnum.Ignore
        });
        var names = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true, MouseFilter = Control.MouseFilterEnum.Ignore };
        names.AddThemeConstantOverride("separation", 0);
        names.AddChild(Quiet(ShellCountryDossierView.MakeLabel(ctx, Loc.Get(party.NameKey), "shell.sans", 11,
            party.Role == PartyRole.Ruling ? "shell.paper" : "shell.paper_muted", clip: true, expand: true)));
        var platform = GovernmentCatalog.Of(party.Platform);
        var standing = party.Role == PartyRole.Ruling ? Loc.Get("shell.party_ruling")
            : party.Status == PartyStatus.Underground ? Loc.Get("shell.party_underground")
            : party.Status == PartyStatus.Banned ? Loc.Get("shell.party_banned") : "";
        var sub = Loc.Get(ideology?.Name ?? party.Ideology) + " · " + Loc.Get(platform?.Name ?? party.Platform) +
                  (standing.Length > 0 ? " · " + standing : "");
        names.AddChild(Quiet(ShellCountryDossierView.MakeLabel(ctx, sub, "shell.sans", 10, "shell.paper_faint", clip: true, expand: true)));
        line.AddChild(names);

        var veiled = !known && party.Status != PartyStatus.Legal;
        var share = veiled ? Range(party.Support) : Fmt.Percent(party.Support);
        var pct = Quiet(ShellCountryDossierView.MakeLabel(ctx, share, "shell.sans", 11, "shell.paper", tabular: true));
        pct.HorizontalAlignment = HorizontalAlignment.Right;
        line.AddChild(pct);
        if (!veiled)
        {
            var moved = party.Support - PartyPolitics.MonthAgo(party);
            var arrow = moved >= 0.005f ? "▲" : moved <= -0.005f ? "▼" : "·";
            var tone = moved >= 0.005f ? "shell.state.positive" : moved <= -0.005f ? "shell.state.negative" : "shell.paper_faint";
            var mark = Quiet(ShellCountryDossierView.MakeLabel(ctx, arrow, "shell.sans", 10, tone));
            mark.TooltipText = Loc.Format("shell.party_month", Fmt.PercentDelta(moved));
            mark.MouseFilter = Control.MouseFilterEnum.Pass;
            line.AddChild(mark);
        }
        box.AddChild(line);

        var details = new VBoxContainer { Visible = _openParty == party.Id, ClipContents = true, MouseFilter = Control.MouseFilterEnum.Ignore };
        details.AddThemeConstantOverride("separation", 0);
        details.AddChild(Quiet(ShellCountryDossierView.MakeLabel(ctx, Reasons(party, veiled), "shell.sans", 10, "shell.paper_muted", clip: true, expand: true)));
        details.AddChild(Quiet(ShellCountryDossierView.MakeLabel(ctx,
            Loc.Format("shell.party_details", Fmt.Percent(party.Organisation), Fmt.Percent(party.Cohesion)),
            "shell.sans", 10, "shell.paper_faint", clip: true, expand: true)));
        if (LeaderOf(world, nation, party) is { Length: > 0 } leader)
            details.AddChild(Quiet(ShellCountryDossierView.MakeLabel(ctx, leader, "shell.sans", 10, "shell.paper_faint", clip: true, expand: true)));
        if (ForeignLine(world, nation, party, known) is { Length: > 0 } foreign)
            details.AddChild(Quiet(ShellCountryDossierView.MakeLabel(ctx, foreign, "shell.sans", 10, "shell.paper_faint", clip: true, expand: true)));
        box.AddChild(details);
        box.GuiInput += input =>
        {
            if (input is not InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left }) return;
            details.Visible = !details.Visible;
            _openParty = details.Visible ? party.Id : _openParty == party.Id ? "" : _openParty;
            ctx.PlayCue?.Invoke("ui_select");
            box.AcceptEvent();
        };
        return box;
    }

    /// <summary>
    /// "From it: Prime Minister …" for the party the executive comes from (Nation.HeadOfStatePartyId
    /// where one person holds both offices, HeadOfGovernmentPartyId beside a separate head of state;
    /// I.1, I.2); "" for the other parties. Reads the ruler, moves nothing.
    /// </summary>
    private static string LeaderOf(Campaign world, Nation nation, Party party)
    {
        if (world is null || nation is null || string.IsNullOrEmpty(party?.Id)) return "";
        LeaderProfile ruler;
        if (nation.HeadOfStatePartyId == party.Id) ruler = Rulers.HeadOfState(world, nation);
        else if (nation.HeadOfGovernmentPartyId == party.Id) ruler = Rulers.HeadOfGovernment(world, nation);
        else return "";
        return string.IsNullOrWhiteSpace(ruler.Name) || ruler.Name == "—" ? "" : Loc.Format("shell.party_leader", Loc.Get(ruler.Title), ruler.DisplayName);
    }

    /// <summary>
    /// The part of the party made from abroad (step 11, II.1 and II.7): exact, with its main backer, to
    /// a player with a network there that opens the dossier, in their own country, or backing it
    /// themselves; otherwise a range of five points. "" for a party nobody backs.
    /// </summary>
    private static string ForeignLine(Campaign world, Nation nation, Party party, bool known)
    {
        if (world is null || party is null || !(party.ForeignSupport >= 0.0005f)) return "";
        ForeignSway.PartyBacking(world, nation, party, out var lead);
        var backer = world.NationById(lead);
        var player = world.Player;
        var own = player is not null && ForeignSway.StakeOf(nation, player.Id) is { } mine &&
                  (mine.Programmes & ForeignSway.PartyMask()) != 0 && mine.BackedPartyId == party.Id;
        if (known || own)
            return backer is null
                ? Loc.Format("shell.party_foreign_fmt", Fmt.Percent(party.ForeignSupport))
                : Loc.Format("shell.party_foreign_by_fmt", Fmt.Percent(party.ForeignSupport), backer.DisplayName);
        var low = MathF.Floor(Math.Clamp(party.ForeignSupport, 0f, 0.999f) * 20f) / 20f;
        return Loc.Format("shell.party_foreign_range_fmt", (low * 100f).ToString("0", System.Globalization.CultureInfo.InvariantCulture),
            ((low + 0.05f) * 100f).ToString("0", System.Globalization.CultureInfo.InvariantCulture));
    }

    private static Label Quiet(Label label)
    {
        label.MouseFilter = Control.MouseFilterEnum.Ignore;
        return label;
    }

    /// <summary>"≈ 10–20%": a share known only to the nearest tenth.</summary>
    private static string Range(float share)
    {
        var low = MathF.Floor(Math.Clamp(share, 0f, 0.999f) * 10f) / 10f;
        return Loc.Format("shell.party_range", (low * 100f).ToString("0", System.Globalization.CultureInfo.InvariantCulture),
            ((low + 0.1f) * 100f).ToString("0", System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>The party's two reasons as "+3.1% · prices; −1.8% · events"; none for a party the player cannot see into.</summary>
    private static string Reasons(Party party, bool veiled)
    {
        if (veiled || party.CauseKind1 == PartyCause.None) return Loc.Get("shell.party_no_reasons");
        var first = Reason(party.CauseKind1, party.CauseDriver1, party.CauseValue1);
        var text = party.CauseKind2 == PartyCause.None ? first : first + "; " + Reason(party.CauseKind2, party.CauseDriver2, party.CauseValue2);
        return Loc.Format("shell.party_reasons", text);
    }

    private static string Reason(PartyCause kind, string driver, float value)
    {
        var key = "party_cause." + kind.ToString().ToLowerInvariant();
        if (kind == PartyCause.Drivers && !string.IsNullOrEmpty(driver) && Loc.Has("party_cause.driver." + driver))
            key = "party_cause.driver." + driver;
        return Fmt.PercentDelta(value) + " · " + Loc.Get(key);
    }

    /// <summary>
    /// A stacked bar of shares in their own colours (from data, not the palette) with the first
    /// <paramref name="legendRows"/> named under it; the segments come largest first.
    /// </summary>
    private static void AddShareBar(
        ShellContext ctx, VBoxContainer parent, List<(string Name, float Share, Color Colour)> segments, int legendRows)
    {
        var bar = new Control
        {
            Name = "ShellSocietyPopularityBar",
            CustomMinimumSize = new Vector2(0, 10),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        bar.Draw += () =>
        {
            var sz = bar.Size;
            if (sz.X <= 4f) return;
            bar.DrawRect(new Rect2(0, 0, sz.X, sz.Y), Ui.Colour("shell.well"));
            var x = 0f;
            for (var i = 0; i < segments.Count; i++)
            {
                var w = sz.X * Math.Clamp(segments[i].Share, 0f, 1f);
                if (x + w > sz.X) w = sz.X - x;
                if (w > 0.5f) bar.DrawRect(new Rect2(x, 0, w, sz.Y), segments[i].Colour);
                x += w;
                if (x >= sz.X) break;
            }
            bar.DrawRect(new Rect2(0, 0, sz.X, sz.Y), Ui.Colour("shell.engrave"), filled: false, width: 1f);
        };
        parent.AddChild(bar);

        for (var i = 0; i < Math.Min(legendRows, segments.Count); i++)
        {
            var seg = segments[i];
            var row = new HBoxContainer { ClipContents = true };
            row.AddThemeConstantOverride("separation", 6);
            row.AddChild(new ColorRect
            {
                CustomMinimumSize = new Vector2(8, 8),
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                Color = seg.Colour,
                MouseFilter = Control.MouseFilterEnum.Ignore
            });
            row.AddChild(ShellCountryDossierView.MakeLabel(ctx, seg.Name, "shell.sans", 11, "shell.paper_muted", clip: true, expand: true));
            var pct = ShellCountryDossierView.MakeLabel(ctx, Fmt.Percent(seg.Share), "shell.sans", 11, "shell.paper", tabular: true);
            pct.HorizontalAlignment = HorizontalAlignment.Right;
            row.AddChild(pct);
            parent.AddChild(row);
        }
    }
}
