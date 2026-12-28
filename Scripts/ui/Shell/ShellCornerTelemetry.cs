using System;
using System.Text;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

/// <summary>
/// Read-only compact formatting, trend sampling, and rich tooltip builders for
/// <see cref="ShellCornerView"/>. Extracted to keep the L-corner view concise and crisp.
/// </summary>
internal static class ShellCornerTelemetry
{
    /// <summary>
    /// What the corner's flag is chosen by, in one number. A proclaimed country keeps its tag: Vietnam
    /// forming the Indochinese Federation stays VNM, and the corner flew Vietnam's flag over the
    /// federation while its counters flew the new one (the owner's campaign, 5 December 2026), because
    /// the corner redrew its flag only when the tag changed. The same for a new government, a
    /// revolution, a drawn flag or becoming somebody's subject. A few fields, without building a string.
    /// </summary>
    internal static int FlagStamp(Campaign world, Nation player) =>
        HashCode.Combine(OpeningBanners.CollectionStamp(world), player.Tag, player.FormedNationId, player.Ideology,
            player.Government, player.CustomFlag, player.IsSubject ? player.OverlordId : -1,
            HashCode.Combine(DealOrForceGame.FlagArtRevision, StateEvolution.Key(player), OpeningBanners.PeriodFor(world, player),
                player.GovernmentFocus, player.CustomFlagDesignJson is { Length: > 0 } document
                ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(document) : 0));

    public static (string Fig, string Unit) SplitMoney(float billions) => HudMoney.Split(billions);

    public static (string Fig, string Unit) SplitPeople(long count)
    {
        var culture = Loc.Culture;
        if (count < 0) count = 0;
        if (count >= 1_000_000_000)
            return ((count / 1_000_000_000.0).ToString("0.00", culture), Loc.Get("shell.aaa.unit_billion_people"));
        if (count >= 1_000_000)
            return ((count / 1_000_000.0).ToString("0.0", culture), Loc.Get("shell.unit_million"));
        if (count >= 1_000)
            return ((count / 1_000.0).ToString("0.#", culture), Loc.Get("shell.unit_thousand"));
        return (count.ToString(culture), "");
    }

    public static string FormatGdpPerCapita(float gdpBillions, long population)
    {
        if (gdpBillions <= 0f || population <= 0) return Fmt.Money(0f);
        var usd = (gdpBillions * 1_000_000_000.0) / population;
        if (usd >= 1000.0) return Fmt.Money(gdpBillions / population);
        return $"${Math.Round(usd).ToString("N0", Loc.Culture)}";
    }

    [ThreadStatic] private static StringBuilder t_sb;

    private static StringBuilder BorrowSb()
    {
        var sb = t_sb ??= new StringBuilder(256);
        sb.Clear();
        return sb;
    }

    public static int BreakdownHash(Breakdown breakdown)
    {
        if (breakdown is null || !breakdown.HasEntries) return 0;
        var entries = breakdown.Entries;
        var hc = new HashCode();
        hc.Add(entries.Count);
        for (var i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            hc.Add(e.Source, StringComparer.Ordinal);
            hc.Add((int)MathF.Round(e.Value * 1000f));
        }
        return hc.ToHashCode();
    }

    public static string FormatTopDrivers(Breakdown breakdown, bool asPercent)
    {
        if (breakdown is null || !breakdown.HasEntries) return "";
        var entries = breakdown.Entries;
        Span<int> topIdx = stackalloc int[4];
        Span<float> topAbs = stackalloc float[4];
        var count = 0;
        for (var i = 0; i < entries.Count; i++)
        {
            var abs = MathF.Abs(entries[i].Value);
            if (abs < 0.0005f) continue;
            var pos = count;
            if (pos < 4) count++;
            else if (abs <= topAbs[3]) continue;
            else pos = 3;

            while (pos > 0 && abs > topAbs[pos - 1])
            {
                topIdx[pos] = topIdx[pos - 1];
                topAbs[pos] = topAbs[pos - 1];
                pos--;
            }
            topIdx[pos] = i;
            topAbs[pos] = abs;
        }
        if (count == 0) return "";

        var sb = BorrowSb();
        sb.Append('\n').Append(Loc.Get("shell.clarity.drivers_header"));
        for (var i = 0; i < count; i++)
        {
            var e = entries[topIdx[i]];
            var valStr = asPercent
                ? Fmt.Pc($"{(e.Value * 100f):+0.0;-0.0;0.0}%")
                : e.Value.ToString("+0.0;-0.0;0.0", Loc.Culture);
            sb.Append("\n  ").Append(valStr).Append("  ").Append(Loc.Get(e.Source));
        }
        return sb.ToString();
    }

    public static float SampleGdpDeltaPct(
        ref (Campaign World, int NationId, int SampleDay, float SampleGdp, float GrowthPct) sample,
        Campaign world, Nation player)
    {
        if (player.Landless)
        {
            // A movement's funding is not comparable to the territory it lost.
            sample = default;
            return 0f;
        }
        if (!ReferenceEquals(sample.World, world) || sample.NationId != player.Id)
        {
            sample = (world, player.Id, world.ElapsedDays, player.Gdp, 0f);
            return 0f;
        }
        var days = world.ElapsedDays - sample.SampleDay;
        if (days >= 7 && sample.SampleGdp > 0.01f)
        {
            var annualized = ((player.Gdp - sample.SampleGdp) / sample.SampleGdp) * (365f / days) * 100f;
            sample = (world, player.Id, world.ElapsedDays, player.Gdp, annualized);
        }
        return sample.GrowthPct;
    }

    public static string BuildPopulationTooltip(Campaign world, Nation player, int regionCount)
    {
        if (player is null) return "";
        var perCapita = FormatGdpPerCapita(player.Gdp, player.Population);
        var sb = BorrowSb();
        sb.Append(Loc.Get("Population")).Append(": ").Append(Fmt.PeopleExact(player.Population));
        sb.Append('\n').Append(Loc.Format("shell.aaa.tip_regions_gdp_pc_fmt", regionCount, perCapita));
        sb.Append('\n').Append(Loc.Format("shell.aaa.tip_pop_vital_fmt",
            Fmt.Percent(player.Literacy), Fmt.Percent(player.StandardOfLiving)));
        sb.Append('\n').Append(Loc.Get("shell.aaa.tip_click_country"));
        return sb.ToString();
    }

    public static string BuildGdpTooltip(Nation player, float growthPct)
    {
        if (player is null) return "";
        var perCapita = FormatGdpPerCapita(player.Gdp, player.Population);
        var sb = BorrowSb();
        sb.Append(Loc.Get("GDP")).Append(": ").Append(HudMoney.Detail(player.Gdp));
        sb.Append('\n').Append(Loc.Get("hud.economy.output"));
        sb.Append('\n').Append(Loc.Get("GDP per head")).Append(": ").Append(perCapita);
        sb.Append('\n').Append(Loc.Format("shell.aaa.tip_weekly_output_fmt", Fmt.Money(player.Gdp / 52f)));
        if (MathF.Abs(growthPct) >= 0.05f)
            sb.Append('\n').Append(Loc.Format("shell.aaa.tip_gdp_growth_fmt", Fmt.Pc($"{growthPct:+0.0;-0.0;0.0}%")));
        return sb.ToString();
    }

    public static string BuildManpowerTooltip(Campaign world, Nation player, ServiceSnapshot? preview = null)
    {
        if (player is null) return "";
        var sb = BorrowSb();
        var service = ServicePoolText.Active(world, player);
        var pool = service ? preview ?? ServicePool.Read(world, player) : default;
        var free = service ? pool.Available : player.ManpowerReserve;
        if (service)
        {
            sb.Append(ServicePoolText.Brief(pool));
            if (pool.HasWeek) sb.Append('\n').Append(Loc.Format("service_pool.net", ServicePoolText.Signed(pool.WeeklyChange)));
        }
        else sb.Append(Loc.Get("Manpower")).Append(": ").Append(Fmt.PeopleExact(free));
        if (player.ReinforcementCapacity > 0)
            sb.Append('\n').Append(Loc.Format("shell.clarity.reinf_rate_fmt", Fmt.People(player.ReinforcementCapacity)));
        var share = player.Population > 0
            ? Math.Clamp(free / (float)player.Population, 0f, 1f)
            : 0f;
        sb.Append('\n').Append(Loc.Format("shell.aaa.tip_manpower_share_fmt", Fmt.Percent(share)));
        if (service)
            sb.Append('\n').Append(Loc.Format("shell.aaa.tip_manpower_forces_fmt", (int)MathF.Ceiling(pool.Divisions), pool.Batches));
        else if (world is not null)
        {
            var divs = 0f;
            for (var i = 0; i < world.Armies.Count; i++)
                if (world.Armies[i].NationId == player.Id) divs += world.Armies[i].Divisions;
            var training = 0;
            for (var i = 0; i < world.Recruitment.Count; i++)
                if (world.Recruitment[i].NationId == player.Id) training++;
            sb.Append('\n').Append(Loc.Format("shell.aaa.tip_manpower_forces_fmt",
                (int)MathF.Ceiling(divs), training));
        }
        return sb.ToString();
    }

    public static string BuildFlagTooltip(Campaign world, Nation player, int overallRank)
    {
        if (player is null) return "";
        var rankText = overallRank > 0 ? overallRank.ToString(Loc.Culture) : "—";
        var gov = Loc.Get(PoliticsCore.GovernmentOf(player).Name);
        var ideo = Loc.Get(PoliticsCore.IdeologyOf(player).Name);
        var ruler = world is not null ? Rulers.HeadOfState(world, player) : default;
        var sb = BorrowSb();
        sb.Append(Loc.Format("shell.aaa.flag_tip_rank_fmt", player.DisplayName, player.Tag, rankText));
        sb.Append('\n').Append(gov).Append(" · ").Append(ideo);
        if (!string.IsNullOrWhiteSpace(ruler.Name))
            sb.Append('\n').Append(Loc.Get(ruler.Title)).Append(' ').Append(ruler.DisplayName);
        sb.Append('\n').Append(Loc.Format("shell.aaa.flag_tip_stats_fmt",
            Fmt.People(player.Population), Fmt.Money(player.Gdp)));
        sb.Append('\n').Append(Loc.Format("ui.prestige.flag_tip_fmt",
            MathF.Round(player.Prestige).ToString("N0", Loc.Culture)));
        sb.Append('\n').Append(Loc.Get("shell.aaa.tip_flag_open"));
        return sb.ToString();
    }

    public static Vector2[] CloseRing(Vector2[] pts)
    {
        var res = new Vector2[pts.Length + 1];
        Array.Copy(pts, res, pts.Length);
        res[^1] = pts[0];
        return res;
    }

    public static Vector2[] InsetPolygon(Vector2[] pts, float dist)
    {
        var len = pts.Length;
        var res = new Vector2[len];
        for (var i = 0; i < len; i++)
        {
            var prev = pts[(i - 1 + len) % len];
            var cur = pts[i];
            var next = pts[(i + 1) % len];
            var e1 = (cur - prev).Normalized();
            var e2 = (next - cur).Normalized();
            var n1 = new Vector2(-e1.Y, e1.X);
            var n2 = new Vector2(-e2.Y, e2.X);
            var bis = n1 + n2;
            if (bis.LengthSquared() < 1e-4f) res[i] = cur + n1 * dist;
            else
            {
                bis = bis.Normalized();
                res[i] = cur + bis * (dist / Math.Max(0.35f, bis.Dot(n1)));
            }
        }
        return res;
    }

    public static void FitWorldCrest(TextureRect flagTex, Texture2D worldIcon, float wellW, float wellH, bool compact)
    {
        if (flagTex is null) return;
        flagTex.Texture = worldIcon;
        var pad = compact ? 8f : 10f;
        var sz = MathF.Min(Math.Max(8f, wellW - pad), Math.Max(8f, wellH - pad));
        flagTex.Position = new Vector2((wellW - sz) * 0.5f, (wellH - sz) * 0.5f);
        flagTex.Size = new Vector2(sz, sz);
    }

    public static string BuildWorldFlagTooltip(ObserverWorldSummary world)
    {
        var sb = BorrowSb();
        sb.Append(Loc.Get("shell.obs.badge_world"));
        sb.Append('\n').Append(Loc.Format("obs.ui.corner.world_tip_fmt",
            world.CountryCount.ToString("N0", Loc.Culture),
            Fmt.Money((float)world.WorldGdp),
            Fmt.People(world.WorldPopulation),
            world.OpenWarCount.ToString("N0", Loc.Culture),
            world.LandlessMovementCount.ToString("N0", Loc.Culture)));
        sb.Append('\n').Append(Loc.Get("shell.obs.badge_tip_world"));
        return sb.ToString();
    }

    public static (string CapKey, string Fig, string Unit, string ColorTok, string Tip, bool Active) ResolveWorldCell(
        string id, ObserverWorldSummary summary, string openScreen)
    {
        var (gdpFig, gdpUnit) = SplitMoney((float)summary.WorldGdp);
        var (popFig, popUnit) = SplitPeople(summary.WorldPopulation);
        return id switch
        {
            "Treasury" => ("Countries", summary.CountryCount.ToString(System.Globalization.CultureInfo.InvariantCulture), "", "shell.paper", Loc.Get("Countries"), openScreen == "Economy"),
            "GDP" => ("World GDP", gdpFig, gdpUnit, "shell.paper", $"{Loc.Get("World GDP")}{DealOrForce.Simulation.Loc.Colon}{Fmt.MoneyExact((float)summary.WorldGdp)}", openScreen == "Ledger"),
            "Population" => ("World population", popFig, popUnit, "shell.paper", $"{Loc.Get("World population")}{DealOrForce.Simulation.Loc.Colon}{Fmt.PeopleExact(summary.WorldPopulation)}", openScreen == "Nation"),
            "Debt" => ("obs.ui.movements.cap", summary.LandlessMovementCount.ToString(System.Globalization.CultureInfo.InvariantCulture), "", "shell.state.info", Loc.Get("obs.ui.movements.short_heading"), false),
            "Inflation" => ("Wars", summary.OpenWarCount.ToString(System.Globalization.CultureInfo.InvariantCulture), "", summary.OpenWarCount > 0 ? "shell.state.warning_text" : "shell.paper", Loc.Get("Wars"), openScreen == "Wars"),
            "Stability" => ("Average stability", Fmt.Pc($"{(int)MathF.Round(summary.AverageStability * 100f)}%"), "", summary.AverageStability < 0.45f ? "shell.state.warning_text" : "shell.paper", Loc.Get("Average stability"), false),
            "Manpower" => ("Divisions", $"{(int)MathF.Round(summary.TotalDivisions)}", "", "shell.paper", Loc.Get("Divisions"), false),
            "Capital" => ("obs.ui.outliner.standoffs", summary.FlashpointCount.ToString(System.Globalization.CultureInfo.InvariantCulture), "", summary.FlashpointCount > 0 ? "shell.state.warning_text" : "shell.paper", Loc.Get("obs.ui.outliner.standoffs"), openScreen == "Conflicts"),
            _ => ("shell.cap_war", summary.OpenWarCount.ToString(System.Globalization.CultureInfo.InvariantCulture), "", "shell.paper", Loc.Get("Wars"), openScreen == "Wars")
        };
    }

    public static void DrawSeamlessLCorner(Control backdrop, ShellLayoutProfile p)
    {
        if (backdrop is null || p.ViewportWidth <= 0f) return;
        var compact = p.Compact;
        var ox = p.TopPlate.X;
        var oy = p.TopPlate.Y;
        var w = p.TopPlate.Right;
        var h = p.TopPlate.Bottom;
        var rw = p.LeftRail.Right;
        var b = p.LeftRail.Bottom;
        var s = p.CornerNode.Right;
        var n = p.CornerNode.Bottom;
        var ch = compact ? 8f : 12f;
        var nc = compact ? 6f : 8f;

        Vector2[] poly =
        {
            new(ox, oy), new(w, oy), new(w, h - ch), new(w - ch, h), new(s, h),
            new(s, n - nc), new(s - nc, n), new(rw, n), new(rw, b - ch), new(rw - ch, b), new(ox, b)
        };

        if (LivingAtlasChrome.Enabled)
        {
            backdrop.DrawColoredPolygon(poly, LivingAtlasChrome.Shell);
            backdrop.DrawPolyline(CloseRing(poly), LivingAtlasChrome.Divider, 1f, antialiased: true);
            return;
        }

        var shadowPoly = new Vector2[poly.Length];
        for (var i = 0; i < poly.Length; i++) shadowPoly[i] = poly[i] + new Vector2(1.5f, 4f);
        backdrop.DrawColoredPolygon(shadowPoly, Ui.Colour("shell.border", 0.52f));

        var topCol = Ui.Colour("shell.plate_top");
        var botCol = Ui.Colour("shell.plate_bottom");
        var colors = new Color[poly.Length];
        for (var i = 0; i < poly.Length; i++)
            colors[i] = topCol.Lerp(botCol, Math.Clamp(poly[i].Y / Math.Max(1f, b), 0f, 1f));
        backdrop.DrawPolygon(poly, colors);

        backdrop.DrawPolyline(CloseRing(poly), Ui.Colour("shell.border"), 1.2f, antialiased: true);
        backdrop.DrawPolyline(CloseRing(InsetPolygon(poly, compact ? 1.8f : 2.2f)), Ui.Colour("shell.brass_hi"), compact ? 2.0f : 2.6f, antialiased: true);
        backdrop.DrawPolyline(CloseRing(InsetPolygon(poly, compact ? 3.5f : 4.2f)), Ui.Colour("shell.paper", 0.14f), 1.0f, antialiased: true);
    }

    public static Rect2 FitFlagVisual(TextureRect flagTex, Texture2D tex, string tag, Vector2 buttonSize)
    {
        const float rim = 2f;
        flagTex.Texture = tex;
        var fitted = ShellLayout.FitFlag(tex?.GetWidth() ?? 300, tex?.GetHeight() ?? 200,
            buttonSize.X - 2f * rim, buttonSize.Y - 2f * rim, tag);
        flagTex.Size = new Vector2(fitted.Width, fitted.Height);
        flagTex.Position = (buttonSize - flagTex.Size) * 0.5f;
        return fitted.CutoutSilhouette || tex is null ? default : flagTex.GetRect().Grow(rim);
    }

    /// <summary>One readout's controls, displayed values and layout-dependent text fitting.</summary>
    internal sealed class StatCell
    {
        public string Id;
        public string ScreenMatch;
        public PanelContainer Box;
        public TextureRect Icon;
        public HBoxContainer TopLine;
        public HBoxContainer BotLine;
        public Label Figure;
        public Label Unit;
        public Label Caption;
        public Label Delta;
        public int FigureSize, CaptionSize, DeltaSize;
        public ColorRect StatusRule;
        public Control SepGroove;
        public int LastDataSig;
        public bool HasDataSig;
        public bool LastActive { get; private set; }
        private string _lastFig = "", _lastUnit = "", _lastFigColor = "";
        private string _lastDelta = "", _lastDeltaColor = "", _lastTooltip = "";
        private string _lastCaption = "";

        internal void RestoreStyle(ShellContext ctx, StyleBoxEmpty emptyStyle)
        {
            Box.AddThemeStyleboxOverride("panel", LastActive ? ctx.PressedWellStyle(underlineBottom: true) : emptyStyle);
            ShellContext.ApplyIconRelief(Icon, Ui.Colour(LastActive ? "shell.highlight" : "shell.icon"), LastActive ? 0.88f : 0.62f);
        }

        internal void Update(ShellContext ctx, StyleBoxEmpty emptyStyle, string fig, string unit,
            string figColorTok, string delta, string deltaColorTok, string tip, bool active)
        {
            if (_lastFig != fig || _lastUnit != unit || _lastFigColor != figColorTok ||
                _lastDelta != delta || _lastDeltaColor != deltaColorTok || _lastCaption != Caption.Text)
            {
                _lastFig = fig;
                _lastUnit = unit;
                _lastFigColor = figColorTok;
                _lastDelta = delta;
                _lastDeltaColor = deltaColorTok;
                _lastCaption = Caption.Text;
                ApplyCellAppearance(Figure, Unit, Delta, StatusRule, fig, unit, figColorTok, delta, deltaColorTok);
                FitReadout();
            }
            if (_lastTooltip != tip)
            {
                _lastTooltip = tip;
                Box.TooltipText = Ui.Tip(tip);
            }
            if (LastActive == active) return;
            LastActive = active;
            RestoreStyle(ctx, emptyStyle);
        }

        // The HBox can grow past its allocation when a translated unit, large
        // percentage or signed delta changes. Fit both lines to the cell itself.
        internal void FitReadout()
        {
            if (FigureSize == 0) return;
            float right = Box.CustomMinimumSize.X - MathF.Max(5f, BotLine.Position.X);
            float top = MathF.Max(1f, right - TopLine.Position.X);
            float suffix = Unit.Text.Length == 0 ? 0f : TopLine.GetThemeConstant("separation") +
                Measure(Unit, Unit.GetThemeFontSize("font_size"));
            float amount = Fit(Figure, FigureSize, top - suffix);
            Constrain(TopLine, top, suffix + amount);

            float bottom = MathF.Max(1f, right - BotLine.Position.X);
            float gap = Delta.Text.Length == 0 ? 0f : BotLine.GetThemeConstant("separation");
            float reserve = MathF.Min(bottom * .38f, Measure(Caption, CaptionSize));
            float change = Fit(Delta, DeltaSize, bottom - reserve - gap);
            float caption = Fit(Caption, CaptionSize, bottom - change - gap);
            Constrain(BotLine, bottom, caption + gap + change);

            static float Measure(Label label, int size) => MathF.Ceiling(label.GetThemeFont("font")
                .GetStringSize(label.Text, HorizontalAlignment.Left, -1, size).X) + 1f;

            static float Fit(Label label, int size, float available)
            {
                if (label.Text.Length == 0) return 0f;
                float width = Measure(label, size);
                while (size > 10 && width > available) width = Measure(label, --size);
                if (size != label.GetThemeFontSize("font_size")) label.AddThemeFontSizeOverride("font_size", size);
                return width;
            }

            static void Constrain(HBoxContainer line, float width, float required)
            {
                // Retain every digit even when an unusually long unit or a
                // modded value exceeds the line at its minimum type size.
                float natural = MathF.Max(width, required);
                line.Size = new Vector2(natural, line.Size.Y);
                line.Scale = new Vector2(width / natural, 1f);
            }
        }
    }

    private static void ApplyCellAppearance(
        Label figLbl, Label unitLbl, Label deltaLbl, ColorRect statusRule,
        string fig, string unit, string figColorTok, string delta, string deltaColorTok)
    {
        figLbl.Text = fig;
        unitLbl.Text = unit;
        unitLbl.Visible = unit.Length > 0;
        figLbl.AddThemeColorOverride("font_color", Ui.Colour(figColorTok));
        deltaLbl.Text = delta;
        deltaLbl.Visible = delta.Length > 0;
        if (delta.Length > 0) deltaLbl.AddThemeColorOverride("font_color", Ui.Colour(deltaColorTok));
        var warnRule = figColorTok is "shell.state.negative_text" or "shell.state.warning_text";
        statusRule.Visible = warnRule;
        if (warnRule)
            statusRule.Color = Ui.Colour(figColorTok == "shell.state.negative_text" ? "shell.state.negative" : "shell.state.warning", 0.85f);
    }

    public static string BuildTreasuryTooltip(Campaign world, Nation player, float treasury, float balance)
    {
        if (player is null) return "";
        var sb = BorrowSb();
        sb.Append(Loc.Get("Treasury")).Append(DealOrForce.Simulation.Loc.Colon).Append(HudMoney.Detail(treasury));
        var data = BudgetBreakdownAdapter.ReadBreakdown(world, player);
        var rev = data.PlannedDiffers ? data.PlannedRevenue : data.SettledRevenue;
        var exp = data.PlannedDiffers ? data.PlannedExpenses : data.SettledExpenses;
        sb.Append('\n').Append(Loc.Get("Income")).Append(DealOrForce.Simulation.Loc.Colon)
          .Append(HudMoney.Detail(rev)).Append('/').Append(Loc.Get("week"));
        sb.Append('\n').Append(Loc.Get("Expenses")).Append(DealOrForce.Simulation.Loc.Colon)
          .Append(HudMoney.Detail(exp)).Append('/').Append(Loc.Get("week"));
        sb.Append('\n').Append(Loc.Get("Balance")).Append(DealOrForce.Simulation.Loc.Colon)
          .Append(HudMoney.Change(balance)).Append('/').Append(Loc.Get("week"));
        return sb.ToString();
    }
}
