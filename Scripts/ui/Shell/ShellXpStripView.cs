using System;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

/// <summary>
/// Recessed Military Experience &amp; Observer status ledge tucked cleanly beneath the Top Plate
/// (x = CornerNode.Right + 6 .. left of NewsCard, strictly above LeftPanel at both 1080p and 720p).
/// Surfaces Army XP, Air XP, and Navy XP with icons, Tabular() numerals, net daily gain, inline
/// progress toward the next doctrine article, 3-level tooltips, and click-through to Doctrines.
/// Also renders the crisp 3-state Observer Mode badge beside the strip when observing.
/// </summary>
internal sealed class ShellXpStripView
{
    private readonly ShellContext _ctx;

    private PanelContainer _strip;
    private readonly XpCellNodes[] _cells = new XpCellNodes[3];
    private Button _observerBadge;
    private TextureRect _observerIcon;
    private Label _observerLabel;

    private ShellLayoutProfile _profile;
    private bool _observerFitsInStrip = true;
    private ShellRect _xpBounds;
    private StyleBoxEmpty _emptyStyle;
    private StyleBoxFlat _hoverStyle;
    private StyleBoxFlat _observerNormalStyle;
    private StyleBoxFlat _observerHoverStyle;
    private (bool WatchingWorld, int WatchedId, int PlayerId, bool Compact, string Lang, string Note) _lastObsSig;
    private bool _hasObsSig;
    private (int PlayerId, int Day, int WarRev, int ArmyHunds, int AirHunds, int NavyHunds, int Engaged, int Drilling, int Flying, int AtSea, bool Compact, string Lang) _lastFullSig;
    private bool _hasFullSig;

    private sealed class XpCellNodes
    {
        public string Id;
        public string Slot;
        public string FallbackScreen;
        public PanelContainer Box;
        public Control Bed;
        public TextureRect Icon;
        public Label Caption;
        public Label Value;
        public Label Rate;
        public Control ProgressBar;
        public Control SepGroove;
        public float FillRatio;
        public bool Ready;
        public bool HasSig;
        public (int Hundredths, int DailyHunds, bool Ready, int RatioPct, bool Compact, string Lang) LastCellSig;
        public int LastTipSig;
        public bool HasTipSig;
    }

    public ShellXpStripView(ShellContext ctx)
    {
        _ctx = ctx;
    }

    public void Build()
    {
        _emptyStyle ??= new StyleBoxEmpty();
        _hoverStyle ??= new StyleBoxFlat { BgColor = Ui.Colour("shell.paper", 0.08f) };

        _strip = new PanelContainer
        {
            Name = "ShellXpStrip",
            ClipContents = true,
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        _strip.AddThemeStyleboxOverride("panel",
            _ctx.NineSlice("well_recessed_9s", 10, 2, 0, 2, 0, "shell.well_top", "shell.border", 2));
        _ctx.NavigationRoot.AddChild(_strip);
        _ctx.AttachPlateFrame(_strip, "shell.brass_dim", "shell.border_width", 1.1f, 1.0f, 3.0f);

        var row = new HBoxContainer { Name = "ShellXpRow", MouseFilter = Control.MouseFilterEnum.Pass };
        row.AddThemeConstantOverride("separation", 0);
        _strip.AddChild(row);

        _cells[0] = BuildCell(row, "Army", DoctrineSlots.Ground, "Military", "icon_military", showSep: true);
        _cells[1] = BuildCell(row, "Air", DoctrineSlots.Air, "Support", "icon_air", showSep: true);
        _cells[2] = BuildCell(row, "Navy", DoctrineSlots.Sea, "Military", "icon_navy", showSep: false);

        BuildObserverBadge();
    }

    private XpCellNodes BuildCell(HBoxContainer parent, string id, string slot, string fallbackScreen, string iconName, bool showSep)
    {
        var box = new PanelContainer
        {
            Name = "ShellXp_" + id,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            ClipContents = true,
            MouseFilter = Control.MouseFilterEnum.Stop,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        box.AddThemeStyleboxOverride("panel", _emptyStyle);

        var cell = new XpCellNodes { Id = id, Slot = slot, FallbackScreen = fallbackScreen, Box = box };
        box.MouseEntered += () => box.AddThemeStyleboxOverride("panel", _hoverStyle);
        box.MouseExited += () => box.AddThemeStyleboxOverride("panel", _emptyStyle);
        box.GuiInput += ev =>
        {
            if (TooltipKeeper.Pressed(ev, box))
            {
                _ctx.PlayCue?.Invoke("ui_select");
                OpenDoctrineOrFallback(fallbackScreen);
                box.AcceptEvent();
            }
        };

        var root = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        box.AddChild(root);
        cell.Bed = root;

        var capKey = id switch { "Army" => "shell.xp.short.army", "Air" => "shell.xp.short.air", _ => "shell.xp.short.navy" };

        var icon = new TextureRect
        {
            Texture = _ctx.Icon(iconName),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        ShellContext.ApplyIconRelief(icon, Ui.Colour("shell.icon"), 0.55f);
        root.AddChild(icon);
        cell.Icon = icon;

        var caption = new Label
        {
            Text = Loc.Get(capKey),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.Off,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        caption.AddThemeFontOverride("font", _ctx.Font("shell.sans"));
        caption.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_muted"));
        caption.SetMeta("shell_xp_cap", capKey);
        root.AddChild(caption);
        cell.Caption = caption;

        var val = new Label
        {
            Text = "0",
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.Off,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        val.AddThemeFontOverride("font", _ctx.Font("shell.sans", tabular: true));
        val.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        root.AddChild(val);
        cell.Value = val;

        var rate = new Label
        {
            Text = "",
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.Off,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        rate.AddThemeFontOverride("font", _ctx.Font("shell.sans", tabular: true));
        rate.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
        root.AddChild(rate);
        cell.Rate = rate;

        var bar = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        bar.AnchorLeft = 0f;
        bar.AnchorRight = 1f;
        bar.AnchorTop = 1f;
        bar.AnchorBottom = 1f;
        bar.OffsetLeft = 6f;
        bar.OffsetRight = -6f;
        bar.OffsetTop = -5f;
        bar.OffsetBottom = -2f;
        bar.Draw += () =>
        {
            var sz = bar.Size;
            if (sz.X <= 4f || sz.Y <= 0.5f) return;
            bar.DrawRect(new Rect2(0f, 0f, sz.X, sz.Y), Ui.Colour("shell.plate_top", 0.85f));
            var ratio = Math.Clamp(cell.FillRatio, 0f, 1f);
            if (ratio > 0.01f)
            {
                var fillCol = Ui.Colour(cell.Ready ? "shell.state.positive" : "shell.brass_hi");
                bar.DrawRect(new Rect2(0f, 0f, sz.X * ratio, sz.Y), fillCol);
            }
            if (cell.Ready)
                bar.DrawCircle(new Vector2(sz.X - 1.5f, sz.Y * .5f), 1.8f, Ui.Colour("shell.paper"));
        };
        root.AddChild(bar);
        cell.ProgressBar = bar;

        if (showSep)
        {
            var sep = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
            sep.AnchorLeft = 1f;
            sep.AnchorRight = 1f;
            sep.AnchorTop = 0f;
            sep.AnchorBottom = 1f;
            sep.OffsetLeft = -2f;
            sep.OffsetRight = 0f;
            sep.Draw += () =>
            {
                var h = sep.Size.Y;
                if (h <= 8f) return;
                sep.DrawLine(new Vector2(0, 5), new Vector2(0, h - 5), Ui.Colour("shell.sep_dark"), 1f);
                sep.DrawLine(new Vector2(1, 5), new Vector2(1, h - 5), Ui.Colour("shell.sep_light"), 1f);
            };
            root.AddChild(sep);
            cell.SepGroove = sep;
        }

        root.Resized += () => ArrangeCell(cell);
        parent.AddChild(box);
        return cell;
    }

    // Centre the icon and branch together beside the two numeric rows. Stack
    // the branch only in narrow custom skins; the daily gain keeps its column.
    private static void ArrangeCell(XpCellNodes cell)
    {
        var size = cell.Bed.Size;
        if (size.X < 8f || size.Y < 8f) return;
        bool compact = size.Y < 37f;
        float line = (size.Y - 6f) * .5f;
        float top = line * .5f + (compact ? 1f : 2.5f);
        float bottom = 1f + line * 1.5f;
        float center = (top + bottom) * .5f;
        bool paired = size.X >= (compact ? 88f : 106f);
        // When aviation is unavailable, centre each remaining group within
        // its wider hit area rather than stretching it to the dividers.
        float inset = paired ? MathF.Max(compact ? 4f : 7f,
            MathF.Round((size.X - (compact ? 84f : 102f)) * .5f)) : 3f;
        float branch = paired ? (compact ? 27f : 29f) : Math.Clamp(MathF.Round((size.X - 11f) * .4f), 1f, 30f);
        float icon = paired ? (compact ? 14f : 18f) : Math.Clamp(MathF.Round(line) - 2f, 1f, MathF.Min(13f, branch));
        float captionX = paired ? inset + icon + (compact ? 2f : 3f) : inset;
        float right = captionX + branch + (compact ? 3f : 5f);
        float width = MathF.Max(1f, size.X - right - inset - 2f);
        cell.Icon.Size = new Vector2(icon, icon);
        cell.Icon.Position = paired
            ? new Vector2(inset, MathF.Round(center - icon * .5f))
            : new Vector2(MathF.Round(inset + (branch - icon) * .5f), 3f);
        Place(cell.Caption, captionX, paired ? center : bottom, branch, compact ? 11 : 12);
        Place(cell.Value, right, cell.Rate.Visible ? top : center, width, compact ? 13 : 17);
        if (cell.Rate.Visible) Place(cell.Rate, right, bottom, width, compact ? 11 : 13);

        static void Place(Label label, float x, float centerY, float available, int wanted)
        {
            var font = label.GetThemeFont("font");
            int px = Ui.ChromeText(wanted);
            float measured = Measure();
            while (measured > available && px > 10) { px--; measured = Measure(); }
            if (label.GetThemeFontSize("font_size") != px) label.AddThemeFontSizeOverride("font_size", px);
            // A long modded figure must not grow the cell into its neighbour.
            float width = MathF.Max(available, measured);
            label.Scale = new Vector2(available / width, 1f);
            label.Size = new Vector2(width, MathF.Ceiling(font.GetHeight(px)));
            label.Position = new Vector2(x, MathF.Round(centerY - label.Size.Y * .5f));

            float Measure() => MathF.Ceiling(font.GetStringSize(label.Text, HorizontalAlignment.Left, -1, px).X) + 1f;
        }
    }

    private void BuildObserverBadge()
    {
        _observerNormalStyle = new StyleBoxFlat
        {
            BgColor = Ui.Colour("shell.plate_top"),
            BorderColor = Ui.Colour("shell.state.info"),
            ContentMarginLeft = 8,
            ContentMarginRight = 8,
            ContentMarginTop = 2,
            ContentMarginBottom = 2
        };
        _observerNormalStyle.SetBorderWidthAll(1);
        _observerNormalStyle.SetCornerRadiusAll(3);

        _observerHoverStyle = new StyleBoxFlat
        {
            BgColor = Ui.Colour("shell.plate_hover"),
            BorderColor = Ui.Colour("shell.paper"),
            ContentMarginLeft = 8,
            ContentMarginRight = 8,
            ContentMarginTop = 2,
            ContentMarginBottom = 2
        };
        _observerHoverStyle.SetBorderWidthAll(1);
        _observerHoverStyle.SetCornerRadiusAll(3);

        _observerBadge = new Button
        {
            Name = "ShellObserverBadge",
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Stop,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            FocusMode = Control.FocusModeEnum.None
        };
        _observerBadge.AddThemeStyleboxOverride("normal", _observerNormalStyle);
        _observerBadge.AddThemeStyleboxOverride("hover", _observerHoverStyle);
        _observerBadge.AddThemeStyleboxOverride("pressed", _ctx.PressedWellStyle(padX: 8, padY: 2));
        _observerBadge.GuiInput += ev =>
        {
            if (ev is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right })
            {
                _ctx.PlayCue?.Invoke("ui_select");
                _ctx.WatchWorld?.Invoke();
                _observerBadge.AcceptEvent();
            }
        };
        _observerBadge.Pressed += () =>
        {
            _ctx.PlayCue?.Invoke("ui_select");
            _ctx.ShowPauseMenu?.Invoke();
        };
        _ctx.NavigationRoot.AddChild(_observerBadge);

        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center, MouseFilter = Control.MouseFilterEnum.Ignore };
        row.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        row.OffsetLeft = 5f;
        row.OffsetRight = -5f;
        row.AddThemeConstantOverride("separation", 4);
        _observerBadge.AddChild(row);

        _observerIcon = new TextureRect
        {
            Texture = _ctx.Icon("icon_shell_eye"),
            CustomMinimumSize = new Vector2(15, 15),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            Modulate = Ui.Colour("shell.state.info"),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        row.AddChild(_observerIcon);

        _observerLabel = new Label
        {
            Name = "ShellObserverCaption",
            Text = "",
            VerticalAlignment = VerticalAlignment.Center,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _observerLabel.AddThemeFontOverride("font", _ctx.Font("shell.sans", tabular: true));
        _observerLabel.AddThemeColorOverride("font_color", Ui.Colour("shell.state.info"));
        row.AddChild(_observerLabel);
    }

    public void Layout(ShellLayoutProfile profile)
    {
        _profile = profile;
        if (_strip is null) return;
        var compact = profile.Compact;
        var rect = ResolveStripRect(profile);
        ShellContext.PlaceRect(_strip, rect);

        for (var i = 0; i < _cells.Length; i++)
        {
            var c = _cells[i];
            ArrangeCell(c);
            c.ProgressBar.QueueRedraw();
            c.SepGroove?.QueueRedraw();
        }

        _xpBounds = rect;
        _observerIcon.CustomMinimumSize = new Vector2(compact ? 12 : 15, compact ? 12 : 15);
        _observerLabel.AddThemeFontSizeOverride("font_size", Ui.ChromeText(compact ? 11 : 13));
        _hasObsSig = false;
        if (_ctx.World is { } world)
            RefreshObserverBadge(world, world.Player, _ctx.IsWatchingWorld?.Invoke() == true || world.Player is null);
    }

    private bool PlaceObserverBadge(bool watchingWorld)
    {
        // World view has no national XP. Reuse its safe row instead of squeezing
        // the caption into the space left between that row and the touch controls.
        var compact = _profile.Compact;
        var obsX = watchingWorld ? _xpBounds.X : _xpBounds.Right + (compact ? 4f : 6f);
        var maxRight = StripRight(_profile, _xpBounds.Y, compact ? 6f : 10f);
        var obsAvail = maxRight - obsX;
        _observerFitsInStrip = obsAvail >= 60f;
        _observerBadge.Visible = _observerFitsInStrip;
        if (!_observerFitsInStrip) return false;
        var preferred = watchingWorld ? MathF.Max(212f, _xpBounds.W) : compact ? 128f : 212f;
        var height = _profile.TouchMode ? MathF.Max(44f, _xpBounds.H) : _xpBounds.H;
        ShellContext.PlaceRect(_observerBadge, new ShellRect(obsX, _xpBounds.Y, MathF.Min(preferred, obsAvail), height));
        return true;
    }

    private bool _showingEconomy;

    public void ShowEconomyInstead(bool economy)
    {
        _showingEconomy = economy;
        if (_strip is not null) _strip.Visible = !economy && _ctx.IsWatchingWorld?.Invoke() != true;
    }

    public void Refresh(Campaign world, Nation player)
    {
        if (_strip is null || world is null) return;
        var compact = _profile?.Compact ?? false;
        var watchingWorld = (_ctx.IsWatchingWorld?.Invoke() ?? false) || player is null;
        RefreshObserverBadge(world, player, watchingWorld);
        var hidden = watchingWorld || _showingEconomy;
        if (_strip.Visible == hidden) _strip.Visible = !hidden;
        if (hidden) return;

        var hs = _ctx.HudSnapshot is { Version: > 0 } snap && snap.PlayerId == player.Id ? snap : null;
        var aviation = hs?.AviationEnabled ?? world.FeatureEnabled("aviation");
        if (_cells[1].Box.Visible != aviation)
        {
            _cells[1].Box.Visible = aviation;
            _hasFullSig = false;
        }

        var day = hs?.ElapsedDays ?? world.ElapsedDays;
        var warRev = hs?.WarRevision ?? world.WarRevision;
        var armyXp = hs?.ArmyExperience ?? player.ArmyExperience;
        var airXp = hs?.AirExperience ?? player.AirExperience;
        var navyXp = hs?.NavalExperience ?? player.NavalExperience;

        int engaged, drilling, flying, atSea;
        if (hs is not null)
        {
            engaged = hs.PlayerEngagedArmies;
            drilling = hs.PlayerDrillingArmies;
            flying = hs.PlayerFlyingAir;
            atSea = hs.PlayerAtSeaFleets;
        }
        else
        {
            engaged = 0;
            drilling = 0;
            for (var i = 0; i < world.Armies.Count; i++)
            {
                var a = world.Armies[i];
                if (a.NationId != player.Id) continue;
                if (a.InBattle) engaged++;
                else if (a.Training) drilling++;
            }
            flying = 0;
            for (var i = 0; aviation && i < world.SupportFormations.Count; i++)
            {
                var f = world.SupportFormations[i];
                if (f.NationId == player.Id && f.Strength > 0.05f &&
                    !string.IsNullOrEmpty(f.Mission) && f.Mission != SupportCore.MissionStandby)
                    flying++;
            }
            atSea = 0;
            for (var i = 0; i < world.Fleets.Count; i++)
            {
                var fl = world.Fleets[i];
                if (fl.NationId == player.Id && fl.Hulls > 0 && (fl.InAction || fl.Mission != FleetMission.Anchored))
                    atSea++;
            }
        }

        var lang = Loc.Language;
        var sig = (player.Id, day, warRev,
            (int)MathF.Round(armyXp * 100f), (int)MathF.Round(airXp * 100f), (int)MathF.Round(navyXp * 100f),
            engaged, drilling, flying, atSea, compact, lang);
        if (_hasFullSig && _lastFullSig.Equals(sig)) return;
        _hasFullSig = true;
        _lastFullSig = sig;

        var d = world.Defines;
        var strategy = StrategicDoctrines.Of(player);
        var peacetimeDay = d.ExperiencePeacetimePerWeek / 7f;
        var baseline = MathF.Max(0.0001f, d.BaselineMilitarySpending);
        var fundingDay = MathF.Max(0f, player.MilitarySpending / baseline - 1f) * d.ArmyExperienceFundingWeight / 7f;

        var armyDaily = peacetimeDay + fundingDay +
            engaged * d.ArmyExperiencePerDivisionDay * (strategy?.BattleExperience ?? 1f) +
            drillsRate(drilling, d.TrainingExperiencePerDivisionDay, strategy?.DrillExperience ?? 1f);
        var airDaily = peacetimeDay + flying * d.AirExperiencePerMissionDay * (strategy?.AirExperience ?? 1f);
        var navyDaily = peacetimeDay + atSea * d.NavalExperiencePerHullDay * (strategy?.NavalExperience ?? 1f);

        UpdateXpCell(_cells[0], world, player, armyXp, armyDaily,
            "shell.xp.army_title", "shell.xp.army_sources_fmt", engaged, drilling,
            "shell.xp.army_unlocks", compact);

        if (aviation)
            UpdateXpCell(_cells[1], world, player, airXp, airDaily,
                "shell.xp.air_title", "shell.xp.air_sources_fmt", flying, -1,
                "shell.xp.air_unlocks", compact);

        UpdateXpCell(_cells[2], world, player, navyXp, navyDaily,
            "shell.xp.navy_title", "shell.xp.navy_sources_fmt", atSea, -1,
            "shell.xp.navy_unlocks", compact);
    }

    private static float drillsRate(int drills, float perDay, float mult) => drills * perDay * mult;

    private void UpdateXpCell(
        XpCellNodes cell, Campaign world, Nation player, float current, float dailyGain,
        string titleKey, string sourcesKey, int srcA, int srcB, string unlocksKey, bool compact)
    {
        var nextCost = NextArticlePrice(world, player, cell.Slot);
        var ready = nextCost > 0f && current >= nextCost;
        var ratio = nextCost > 0f ? Math.Clamp(current / nextCost, 0f, 1f) : (current > 0f ? 1f : 0f);
        var hundredths = (int)MathF.Round(current * 100f);
        var dailyHunds = (int)MathF.Round(dailyGain * 100f);
        var ratioPct = (int)(ratio * 100f);
        var lang = Loc.Language;
        var cellSig = (hundredths, dailyHunds, ready, ratioPct, compact, lang);

        if (!cell.HasSig || !cell.LastCellSig.Equals(cellSig))
        {
            cell.HasSig = true;
            cell.LastCellSig = cellSig;
            var fig = Fmt.Number(current);
            var rateTxt = dailyGain >= 0.005f ? "+" + Fmt.Number(dailyGain) : "";
            if (cell.Caption is not null && cell.Caption.HasMeta("shell_xp_cap"))
            {
                var capTxt = Loc.Get(cell.Caption.GetMeta("shell_xp_cap").AsString());
                if (cell.Caption.Text != capTxt) cell.Caption.Text = capTxt;
            }
            if (cell.Value.Text != fig) cell.Value.Text = fig;
            cell.Value.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
            if (cell.Rate.Text != rateTxt) cell.Rate.Text = rateTxt;
            var showRate = rateTxt.Length > 0;
            if (cell.Rate.Visible != showRate) cell.Rate.Visible = showRate;
            if (showRate)
                cell.Rate.AddThemeColorOverride("font_color", Ui.Colour("shell.state.positive"));
            ArrangeCell(cell);
            cell.FillRatio = ratio;
            cell.Ready = ready;
            cell.ProgressBar.QueueRedraw();
        }

        var tipSig = HashCode.Combine(hundredths, dailyHunds, ready, (int)MathF.Round(nextCost * 10f), srcA, srcB, lang);
        if (!cell.HasTipSig || cell.LastTipSig != tipSig)
        {
            cell.HasTipSig = true;
            cell.LastTipSig = tipSig;
            var title = Loc.Get(titleKey);
            var sourcesLine = srcB >= 0 ? Loc.Format(sourcesKey, srcA, srcB) : Loc.Format(sourcesKey, srcA);
            var unlocksLine = Loc.Get(unlocksKey);
            var nextLine = nextCost <= 0f
                ? Loc.Get("shell.xp.no_doctrine")
                : ready
                    ? Loc.Get("shell.xp.doctrine_ready")
                    : Loc.Format("shell.xp.next_doctrine_fmt", Fmt.Number(nextCost));
            var rateFull = Loc.Format("shell.xp.daily_fmt",
                Fmt.Number(dailyGain), Fmt.Number(dailyGain * 7f, "0.0"));
            var tip = $"{title}{DealOrForce.Simulation.Loc.Colon}{Fmt.Number(current)}\n{rateFull}\n{sourcesLine}\n{nextLine}\n{unlocksLine}\n{Loc.Get("shell.xp.click_doctrines")}";
            cell.Box.TooltipText = Ui.Tip(tip);
        }
    }

    private void RefreshObserverBadge(Campaign world, Nation player, bool watchingWorld)
    {
        if (_observerBadge is null || _profile is null) return;
        var observing = _ctx.IsObserverMode?.Invoke() ?? world.ObserverMode;
        if (!observing)
        {
            if (_observerBadge.Visible) _observerBadge.Visible = false;
            _hasObsSig = false;
            return;
        }
        var watched = _ctx.GetObservedNation?.Invoke();
        var note = _ctx.GetObserverTransientNote?.Invoke() ?? "";
        var sig = (watchingWorld, watched?.Id ?? -1, player?.Id ?? -1, _profile.Compact, Loc.Language, note);
        if (_hasObsSig && _lastObsSig.Equals(sig)) return;
        _hasObsSig = true;
        _lastObsSig = sig;
        // A paused observer can change subjects without a viewport layout.
        if (!PlaceObserverBadge(watchingWorld)) return;

        var subject = watched ?? player;
        if (watchingWorld || subject is null)
        {
            SetObserverCaption(Loc.Get("shell.obs.badge_world"), Loc.Get("shell.obs.badge_world_compact"),
                Loc.Get("shell.obs.corner"));
            var tip = Loc.Get("shell.obs.badge_tip_world");
            _observerBadge.TooltipText = Ui.Tip(string.IsNullOrEmpty(note) ? tip : $"{note}\n{tip}");
        }
        else
        {
            SetObserverCaption(Loc.Format("shell.obs.badge_country_fmt", subject.DisplayName),
                Loc.Format("shell.obs.badge_country_compact_fmt", subject.Tag), subject.Tag);
            var tip = Loc.Format("shell.obs.badge_tip_country_fmt", subject.DisplayName);
            _observerBadge.TooltipText = Ui.Tip(string.IsNullOrEmpty(note) ? tip : $"{note}\n{tip}");
        }
    }

    private void SetObserverCaption(string full, string compact, string narrow)
    {
        var font = _observerLabel.GetThemeFont("font");
        var size = _observerLabel.GetThemeFontSize("font_size");
        // Account for the row's two insets, the icon and the 4 px gap even
        // before the first container layout following a viewport change.
        var room = _observerBadge.Size.X - _observerIcon.CustomMinimumSize.X - 15f;
        bool Fits(string text) => font.GetStringSize(text, fontSize: size).X <= room;
        _observerLabel.Text = Fits(full) ? full : Fits(compact) ? compact : narrow;
        _observerBadge.AccessibilityName = full;
    }

    private void OpenDoctrineOrFallback(string fallbackScreen)
    {
        if (_ctx.World is { } w && w.FeatureEnabled("tactical_doctrines") && _ctx.OpenDoctrineScreen is not null)
        {
            _ctx.OpenDoctrineScreen();
            return;
        }
        _ctx.ToggleScreen?.Invoke(fallbackScreen);
    }

    private static float NextArticlePrice(Campaign world, Nation player, string slot)
    {
        if (!world.FeatureEnabled("tactical_doctrines")) return 0f;
        var book = TacticalDoctrines.BookOn(player, slot);
        var branch = book?.Id ?? TacticalDoctrines.PreferredBranch(world, player, slot);
        var price = 0f;
        foreach (var node in TacticalDoctrines.Available(player, branch))
            if (price == 0f || node.Cost < price) price = node.Cost;
        return price;
    }

    private static float StripRight(ShellLayoutProfile profile, float y, float margin)
    {
        var right = profile.NewsCard.X;
        if (profile.TouchModeBar.W > 0f && profile.TouchModeBar.Bottom > y)
            right = Math.Min(right, profile.TouchModeBar.X);
        return right - margin;
    }

    internal static ShellRect ResolveStripRect(ShellLayoutProfile profile)
    {
        var fallback = ShellLayout.XpStripRect(profile);
        var key = profile.Compact ? "shell.compact.xp_strip" : "shell.xp_strip";
        if (InterfaceSkin.HasLayout(key))
        {
            var r = ShellRect.FromOffsets(InterfaceSkin.Layout(key));
            if (r.W > 40f && r.H > 16f)
            {
                var compact = profile.Compact;
                var x = Math.Max(r.X + profile.TopPlate.X, profile.CornerNode.Right + (compact ? 4f : 6f));
                var y = Math.Max(r.Y + profile.TopPlate.Y, profile.TopPlate.Bottom + (compact ? 2f : 4f));
                var rightLimit = StripRight(profile, y, compact ? 8f : 12f);
                var w = rightLimit > x + 120f ? Math.Min(r.W, rightLimit - x) : Math.Min(r.W, fallback.W);
                return new ShellRect(x, y, w, r.H);
            }
        }
        return fallback;
    }
}
