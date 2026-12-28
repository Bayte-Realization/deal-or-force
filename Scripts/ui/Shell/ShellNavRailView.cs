using System;
using System.Collections.Generic;
using System.Globalization;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Controls;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

/// <summary>
/// 64px vertical navigation rail along the left arm of the L-corner: 12 workspace doors grouped by
/// engraved hairline dividers, Sovereign Brass active indicator &amp; 1px hover framing, semantic
/// badge pills, and viewport-clamped slide-out hover tag.
/// </summary>
internal sealed class ShellNavRailView
{
    private readonly ShellContext _ctx;
    private readonly List<RailItemNodes> _railItems = new();
    private readonly List<Control> _railRules = new();
    private readonly List<PanelContainer> _keycaps = new();

    private PanelContainer _hoverTag;
    private Control _hoverKeyBox;
    private Label _hoverTitle;
    private Label _hoverKey;
    private Label _hoverSubtitle;
    private ShellLayoutProfile _profile;
    private StyleBoxEmpty _emptyStyle;
    private StyleBoxFlat _hoverStyle;
    private StyleBoxFlat _activeStyle;
    private StyleBoxFlat _livingPressedStyle, _livingDisabledStyle;
    private (Campaign World, int Week, int MapRev, int WarRev, int PlayerId, int PpFloor, int Count) _decisionsCache;

    private sealed class RailItemNodes
    {
        public string Screen;
        public string TitleKey;
        public string SubKey;
        public string Hotkey;
        public Button Button;
        public TextureRect Icon;
        public ColorRect ActiveBar;
        public PanelContainer Badge;
        public StyleBoxFlat BadgeStyle;
        public Label BadgeText;
        public PanelContainer Keycap;
        public int GroupBreakAfter;
        public bool? LastActive;
        public int LastBadgeCount = -1;
        public bool LastBadgeDot;
        public string LastLang = "";
    }

    public ShellNavRailView(ShellContext ctx)
    {
        _ctx = ctx;
    }

    public void Build()
    {
        _emptyStyle ??= new StyleBoxEmpty();
        _hoverStyle ??= LivingAtlasChrome.Enabled
            ? LivingAtlasChrome.Tile(LivingAtlasChrome.Hover, LivingAtlasChrome.Edge)
            : Ui.ChromeBox("shell.plate_hover", 0.90f, "shell.brass_hi", 0.82f, cornerRadius: 3, borderWidth: 1);
        _activeStyle ??= LivingAtlasChrome.Enabled
            ? LivingAtlasChrome.Tile(LivingAtlasChrome.Selected, LivingAtlasChrome.Accent)
            : Ui.ChromeBox("shell.well_top", 0.96f, "shell.brass_hi", 0.90f, cornerRadius: 3, borderWidth: 1);
        if (LivingAtlasChrome.Enabled)
        {
            _livingPressedStyle = LivingAtlasChrome.Tile(LivingAtlasChrome.Pressed, LivingAtlasChrome.Accent);
            _livingDisabledStyle = LivingAtlasChrome.Tile(LivingAtlasChrome.Shell, LivingAtlasChrome.Divider);
        }

        var specs = new (string Screen, string Title, string Sub, string Key, string Icon, int BreakAfter)[]
        {
            ("State Affairs", "shell.rail_gov", "shell.sub_gov", "E", "icon_laws", 0),
            ("Decisions", "Decisions", "shell.sub_decisions", "", "icon_decisions", 1),
            ("Economy", "Economy", "shell.sub_eco", "R", "icon_economy", 0),
            ("Trade", "Trade", "shell.sub_trade", "T", "icon_trade", 0),
            ("Production", "Industry", "shell.sub_ind", "Y", "icon_industry", 0),
            ("Research", "Science", "shell.sub_sci", "U", "icon_research", 1),
            ("Military", "Army", "shell.sub_army", "I", "icon_military", 0),
            ("Support", "shell.rail_support", "shell.sub_support", "", "icon_artillery", 0),
            ("Diplomacy", "Diplomacy", "shell.sub_dip", "O", "icon_diplomacy", 0),
            ("Wars", "Wars", "shell.sub_wars", "P", "icon_wars", 1),
            ("Ledger", "Reports", "shell.sub_reports", "L", "icon_ledger", 1),
            ("Search", "Search", "shell.sub_search", "Ctrl+K", "icon_search", 0)
        };

        foreach (var s in specs)
        {
            var capturedScreen = s.Screen;
            var btn = new Button
            {
                Name = "ShellRail_" + s.Screen.Replace(" ", "", StringComparison.Ordinal),
                ClipContents = true,
                MouseDefaultCursorShape = Control.CursorShape.PointingHand,
                FocusMode = Control.FocusModeEnum.None
            };
            btn.AddThemeStyleboxOverride("normal", _emptyStyle);
            btn.AddThemeStyleboxOverride("hover", _hoverStyle);
            btn.AddThemeStyleboxOverride("pressed", LivingAtlasChrome.Enabled ? _livingPressedStyle : _ctx.PressedWellStyle(underlineLeft: true));
            if (LivingAtlasChrome.Enabled)
            {
                btn.AddThemeStyleboxOverride("hover_pressed", _livingPressedStyle);
                btn.AddThemeStyleboxOverride("disabled", _livingDisabledStyle);
                btn.AccessibilityName = Loc.Get(s.Title);
            }

            btn.Pressed += () =>
            {
                HideHoverTag();
                _ctx.PlayCue?.Invoke("shell_plate_tap");
                if (capturedScreen == "Search") _ctx.ToggleNavigator?.Invoke();
                else _ctx.ToggleScreen?.Invoke(capturedScreen);
            };

            var activeBar = new ColorRect
            {
                Color = LivingAtlasChrome.Enabled ? LivingAtlasChrome.Accent : Ui.Colour("shell.brass_hi"),
                Visible = false,
                ZIndex = 1,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            btn.AddChild(activeBar);

            var icon = new TextureRect
            {
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                Texture = _ctx.Icon(s.Icon),
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            StyleRailIcon(icon, false, false, initial: true);
            btn.AddChild(icon);

            var badge = new PanelContainer
            {
                Visible = false,
                ClipContents = true,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            var badgeBox = Ui.ChromeBox("shell.icon", 1f, "shell.border", 0.95f, cornerRadius: 9, borderWidth: 1, padX: 4, padY: 0);
            badge.AddThemeStyleboxOverride("panel", badgeBox);

            var badgeLbl = new Label
            {
                Text = "1",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            badgeLbl.AddThemeFontOverride("font", PresentationFonts.Tabular());
            badgeLbl.AddThemeFontSizeOverride("font_size", Ui.Text(11));
            badgeLbl.AddThemeColorOverride("font_color", Ui.Colour("shell.ink"));
            badge.AddChild(badgeLbl);
            btn.AddChild(badge);

            PanelContainer kbd = null;
            if (!string.IsNullOrEmpty(s.Key))
            {
                kbd = _ctx.CreateKeycapBadge(s.Key == "Ctrl+K" ? "/" : s.Key);
                btn.AddChild(kbd);
                _keycaps.Add(kbd);
            }

            var item = new RailItemNodes
            {
                Screen = s.Screen,
                TitleKey = s.Title,
                SubKey = s.Sub,
                Hotkey = s.Key,
                Button = btn,
                Icon = icon,
                ActiveBar = activeBar,
                Badge = badge,
                BadgeStyle = badgeBox,
                BadgeText = badgeLbl,
                Keycap = kbd,
                GroupBreakAfter = s.BreakAfter
            };
            btn.MouseEntered += () =>
            {
                if (item.LastActive != true)
                    StyleRailIcon(item.Icon, false, true);
                ShowHoverTag(
                    Loc.Get(item.TitleKey), item.Hotkey, Loc.Get(item.SubKey),
                    btn.Position.Y + (btn.Size.Y >= 40f ? 2f : -2f), _profile.LeftRail.Right + 8f);
            };
            btn.MouseExited += () =>
            {
                var isActive = item.LastActive == true;
                StyleRailIcon(item.Icon, isActive, false);
                HideHoverTag();
            };

            _ctx.NavigationRoot.AddChild(btn);
            _railItems.Add(item);

            if (s.BreakAfter > 0)
            {
                var rule = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
                rule.Draw += () =>
                {
                    var w = rule.Size.X;
                    if (LivingAtlasChrome.Enabled)
                    {
                        rule.DrawLine(new Vector2(0, 0), new Vector2(w, 0), LivingAtlasChrome.Divider, 1f);
                        return;
                    }
                    rule.DrawLine(new Vector2(0, 0), new Vector2(w, 0), Ui.Colour("shell.sep_dark"), 1f);
                    rule.DrawLine(new Vector2(0, 1), new Vector2(w, 1), Ui.Colour("shell.brass_dim", 0.55f), 1f);
                };
                _ctx.NavigationRoot.AddChild(rule);
                _railRules.Add(rule);
            }
        }

        BuildHoverTag();
    }

    private static void StyleRailIcon(TextureRect icon, bool active, bool hover, bool initial = false)
    {
        if (LivingAtlasChrome.Enabled)
        {
            icon.Modulate = active ? LivingAtlasChrome.Accent : hover ? LivingAtlasChrome.Text : LivingAtlasChrome.SecondaryText;
            return;
        }
        ShellContext.ApplyIconRelief(icon, Ui.Colour(active || hover ? "shell.highlight" : "shell.icon"),
            active ? .92f : hover ? .84f : initial ? .65f : .62f);
    }

    private void BuildHoverTag()
    {
        _hoverTag = new PanelContainer
        {
            Name = "ShellRailHoverTag",
            Visible = false,
            ClipContents = true,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            ZIndex = 45
        };
        _hoverTag.AddThemeStyleboxOverride("panel",
            LivingAtlasChrome.Enabled
                ? LivingAtlasChrome.Tile(LivingAtlasChrome.Shell, LivingAtlasChrome.Edge, 12, 8)
                : Ui.ChromeBox("shell.plate_bottom", 0.97f, "shell.brass_hi", 0.85f, cornerRadius: 3, borderWidth: 1, padX: 12, padY: 8, leftBorderWidth: 3));
        _ctx.NavigationRoot.AddChild(_hoverTag);

        var col = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        col.AddThemeConstantOverride("separation", 3);
        _hoverTag.AddChild(col);

        var head = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        head.AddThemeConstantOverride("separation", 10);
        col.AddChild(head);

        _hoverTitle = new Label
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.Off,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        _hoverTitle.AddThemeFontOverride("font", _ctx.Font(LivingAtlasChrome.Enabled ? "shell.sans" : "shell.serif_semibold"));
        _hoverTitle.AddThemeFontSizeOverride("font_size", Ui.Text(15));
        _hoverTitle.AddThemeColorOverride("font_color", LivingAtlasChrome.Enabled ? LivingAtlasChrome.Text : Ui.Colour("shell.paper"));
        head.AddChild(_hoverTitle);

        var keyBox = new PanelContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        keyBox.AddThemeStyleboxOverride("panel",
            Ui.ChromeBox("shell.paper", 1f, "shell.brass_shadow", 0.70f, cornerRadius: 2, borderWidth: 1, padX: 5, padY: 1));
        head.AddChild(keyBox);
        _hoverKeyBox = keyBox;

        _hoverKey = new Label();
        _hoverKey.AddThemeFontOverride("font", PresentationFonts.Tabular());
        _hoverKey.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        _hoverKey.AddThemeColorOverride("font_color", Ui.Colour("shell.ink"));
        keyBox.AddChild(_hoverKey);

        _hoverSubtitle = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(220, 0)
        };
        _hoverSubtitle.AddThemeFontOverride("font", _ctx.Font("shell.sans"));
        _hoverSubtitle.AddThemeFontSizeOverride("font_size", Ui.Text(12));
        _hoverSubtitle.AddThemeColorOverride("font_color", LivingAtlasChrome.Enabled ? LivingAtlasChrome.SecondaryText : Ui.Colour("shell.paper_muted"));
        col.AddChild(_hoverSubtitle);
    }

    public void ShowHoverTag(string title, string hotkey, string subtitle, float globalY, float globalX)
    {
        if (_profile?.TouchMode == true || _ctx.IsTouchMode?.Invoke() == true) return;
        var vp = _ctx.GetViewportSize();
        _hoverSubtitle.CustomMinimumSize = new Vector2(MathF.Min(232f, MathF.Max(180f, vp.X * 0.18f)), 0f);
        _hoverTitle.Text = title;
        var hasKey = !string.IsNullOrEmpty(hotkey);
        _hoverKeyBox.Visible = hasKey;
        if (hasKey) _hoverKey.Text = hotkey;
        _hoverSubtitle.Text = subtitle;
        _hoverSubtitle.Visible = !string.IsNullOrWhiteSpace(subtitle);
        _hoverTag.ResetSize();

        var tagSize = _hoverTag.GetCombinedMinimumSize();
        var tagW = Math.Max(248f, Math.Max(tagSize.X, _hoverTag.Size.X));
        var tagH = Math.Max(52f, Math.Max(tagSize.Y, _hoverTag.Size.Y));
        var maxY = Math.Max(8f, vp.Y - tagH - 10f);
        var maxX = Math.Max(8f, vp.X - tagW - 10f);
        _hoverTag.Position = new Vector2(Math.Clamp(globalX, 8f, maxX), Math.Clamp(globalY, 8f, maxY));
        _hoverTag.Visible = true;
        _hoverTag.MoveToFront();
    }

    public void HideHoverTag()
    {
        if (_hoverTag is not null) _hoverTag.Visible = false;
    }

    public void Layout(ShellLayoutProfile profile)
    {
        _profile = profile;
        var compact = profile.Compact;
        var touch = profile.TouchMode;
        var visibleCount = 0;
        for (var i = 0; i < _railItems.Count; i++)
            if (_railItems[i].Button.Visible) visibleCount++;
        if (visibleCount <= 0) visibleCount = _railItems.Count;

        var curY = touch ? Math.Max(profile.CornerNode.Bottom + 4f, profile.TopPlate.Y + 92f) : (profile.TopPlate.Y + (compact ? 92f : 136f));
        var railBottomLimit = Math.Min(profile.ViewportHeight, profile.LeftRail.Bottom);
        var btnH = touch ? Math.Min(profile.RailButtonSize, MathF.Floor((railBottomLimit - curY - 26f) / Math.Max(1, visibleCount))) : (compact ? 34f : 49f);
        if (touch) btnH = Math.Clamp(btnH, 38f, 48f);
        var btnW = touch ? Math.Max(48f, profile.LeftRail.W - 8f) : (compact ? 42f : 56f);
        var btnX = profile.LeftRail.X + 4f;
        var iconDim = touch ? 24f : (compact ? 20f : 26f);
        var gap = touch ? 2f : (compact ? 2f : 3f);
        var ruleStep = compact ? 4f : 6f;
        var ruleIdx = 0;
        var hadVisibleSinceRule = false;

        for (var i = 0; i < _railItems.Count; i++)
        {
            var it = _railItems[i];
            if (it.Button.Visible)
            {
                ShellContext.PlaceRect(it.Button, new ShellRect(btnX, curY, btnW, btnH));
                it.ActiveBar.Position = new Vector2(2f, 4f);
                it.ActiveBar.Size = new Vector2(3f, Math.Max(12f, btnH - 8f));
                it.Icon.Position = new Vector2((btnW - iconDim) * 0.5f, (btnH - iconDim) * 0.5f);
                it.Icon.Size = new Vector2(iconDim, iconDim);
                it.Badge.Position = new Vector2(btnW - (compact ? 17f : 21f), compact ? 2f : 3f);
                if (it.Keycap is not null) it.Keycap.Position = new Vector2(btnW - 20f, btnH - 18f);
                curY += btnH + gap;
                hadVisibleSinceRule = true;
            }
            if (it.GroupBreakAfter > 0 && ruleIdx < _railRules.Count)
            {
                var rule = _railRules[ruleIdx++];
                var hasMoreVisible = false;
                for (var j = i + 1; j < _railItems.Count; j++)
                    if (_railItems[j].Button.Visible) { hasMoreVisible = true; break; }
                rule.Visible = hadVisibleSinceRule && hasMoreVisible;
                if (rule.Visible)
                {
                    ShellContext.PlaceRect(rule, new ShellRect(profile.LeftRail.X + (compact ? 6f : 8f), curY + (compact ? 1f : 2f), profile.LeftRail.W - (compact ? 12f : 16f), 2f));
                    rule.QueueRedraw();
                    curY += ruleStep;
                    hadVisibleSinceRule = false;
                }
            }
        }
    }

    public void Refresh(Campaign world, Nation player, IReadOnlyList<StrategicWar> openWars, string openScreen)
    {
        if (world is null) return;
        var hs = player is not null && _ctx.HudSnapshot is { Version: > 0 } snap && snap.PlayerId == player.Id ? snap : null;
        int incomingDeals, pendingEvents, idleArmies, idleSupport;
        bool researchIdle, supportEnabled, doctrineReady;
        var warCount = hs?.OpenPlayerWars.Length ?? (openWars?.Count ?? 0);
        if (player is null)
        {
            incomingDeals = 0;
            pendingEvents = 0;
            researchIdle = false;
            idleArmies = 0;
            idleSupport = 0;
            supportEnabled = MechanicFeatures.ScreenEnabled(world, "Support");
            doctrineReady = false;
        }
        else if (hs is not null)
        {
            incomingDeals = _ctx.GetIncomingDiplomaticCount is not null && _ctx.CanReadCampaignLive?.Invoke() == true
                ? Math.Max(0, _ctx.GetIncomingDiplomaticCount())
                : hs.IncomingDiplomaticCount;
            pendingEvents = hs.PendingEventCount;
            researchIdle = hs.PlayerResearchEmpty;
            idleArmies = hs.PlayerIdleArmies;
            idleSupport = hs.PlayerIdleSupport;
            supportEnabled = hs.SupportScreenEnabled;
            doctrineReady = hs.ArmyExperience >= 20f || hs.NavalExperience >= 20f ||
                (hs.AviationEnabled && hs.AirExperience >= 20f);
        }
        else
        {
            incomingDeals = _ctx.GetIncomingDiplomaticCount?.Invoke() ?? 0;
            if (_ctx.GetIncomingDiplomaticCount is null)
            {
                for (var i = 0; i < world.DealOffers.Count; i++)
                {
                    var d = world.DealOffers[i];
                    if (d.Pending && d.ToId == player.Id) incomingDeals++;
                }
            }
            pendingEvents = 0;
            for (var i = 0; i < world.PendingEvents.Count; i++)
                if (world.PendingEvents[i].NationId == player.Id) pendingEvents++;

            researchIdle = string.IsNullOrEmpty(player.CurrentResearch);
            idleArmies = 0;
            idleSupport = 0;
            if (warCount > 0)
            {
                for (var i = 0; i < world.Armies.Count; i++)
                {
                    var a = world.Armies[i];
                    if (a.NationId == player.Id && a.FrontLineId < 0 && a.AssignedWarId < 0 && !a.DirectOrder && !a.Training && !a.InBattle)
                        idleArmies++;
                }
                for (var i = 0; i < world.SupportFormations.Count; i++)
                {
                    var f = world.SupportFormations[i];
                    if (f.NationId == player.Id && !f.CutOff && f.Route.Count == 0 &&
                        string.Equals(f.Mission, "standby", StringComparison.Ordinal))
                        idleSupport++;
                }
            }
            supportEnabled = MechanicFeatures.ScreenEnabled(world, "Support");
            doctrineReady = player.ArmyExperience >= 20f || player.NavalExperience >= 20f ||
                (player.AirExperience >= 20f && world.FeatureEnabled("aviation"));
        }
        var availDecisions = ResolveAvailableDecisionsCount(world, player, hs);
        var lang = Loc.Language;
        _emptyStyle ??= new StyleBoxEmpty();

        var visChanged = false;
        for (var i = 0; i < _railItems.Count; i++)
        {
            var it = _railItems[i];
            if (it.Screen == "Support" && it.Button.Visible != supportEnabled)
            {
                it.Button.Visible = supportEnabled;
                visChanged = true;
            }
            var active = string.Equals(openScreen, it.Screen, StringComparison.Ordinal);
            if (it.LastActive != active)
            {
                it.LastActive = active;
                it.Button.AddThemeStyleboxOverride("normal", active ? _activeStyle : _emptyStyle);
                it.ActiveBar.Visible = active;
                StyleRailIcon(it.Icon, active, false);
            }
            if (it.LastLang != lang)
            {
                it.LastLang = lang;
                if (LivingAtlasChrome.Enabled) it.Button.AccessibilityName = Loc.Get(it.TitleKey);
                var keySuffix = string.IsNullOrEmpty(it.Hotkey) ? "" : $" ({it.Hotkey})";
                it.Button.TooltipText = Ui.Tip(it.Screen == "Search"
                    ? HotkeyCatalog.TipWithShortcut("navigator", it.SubKey)
                    : $"{Loc.Get(it.TitleKey)}{keySuffix}\n{Loc.Get(it.SubKey)}");
            }

            var count = it.Screen switch
            {
                "Wars" => warCount,
                "Diplomacy" => incomingDeals,
                "State Affairs" => pendingEvents,
                "Decisions" => availDecisions,
                "Military" when warCount > 0 => idleArmies,
                "Support" when warCount > 0 => idleSupport,
                _ => 0
            };
            var dot = (it.Screen == "Research" && researchIdle) || (it.Screen == "Military" && count == 0 && doctrineReady);
            if (it.LastBadgeCount != count || it.LastBadgeDot != dot)
            {
                var prevCount = it.LastBadgeCount;
                it.LastBadgeCount = count;
                it.LastBadgeDot = dot;
                var wantVis = count > 0 || dot;
                if (it.Badge.Visible != wantVis) it.Badge.Visible = wantVis;
                if (count > 0)
                {
                    if (prevCount <= 0) ApplySemanticBadgeStyle(it, count);
                    if (!it.BadgeText.Visible) it.BadgeText.Visible = true;
                    var countTxt = count > 9 ? "9+" : count.ToString(CultureInfo.InvariantCulture);
                    if (it.BadgeText.Text != countTxt) it.BadgeText.Text = countTxt;
                    if (it.Badge.CustomMinimumSize != new Vector2(18, 18)) it.Badge.CustomMinimumSize = new Vector2(18, 18);
                }
                else if (dot)
                {
                    it.BadgeStyle.BgColor = Ui.Colour(it.Screen == "Research" ? "shell.state.info" : "shell.brass_hi");
                    it.BadgeStyle.BorderColor = Ui.Colour("shell.border");
                    // A vacancy or an available doctrine is a status, never an empty count.
                    it.BadgeText.AddThemeColorOverride("font_color", Ui.Colour("shell.ink"));
                    it.BadgeText.Text = "!";
                    it.BadgeText.Visible = true;
                    it.Badge.CustomMinimumSize = new Vector2(18, 18);
                }
            }
        }
        if (visChanged && _profile is not null) Layout(_profile);
    }

    private static void ApplySemanticBadgeStyle(RailItemNodes item, int count)
    {
        var (bgTok, fgTok) = item.Screen switch
        {
            "Wars" => ("shell.state.negative", "shell.paper"),
            "Diplomacy" or "State Affairs" or "Decisions" => ("shell.state.warning", "shell.ink"),
            "Military" or "Support" => ("shell.state.info", "shell.paper"),
            _ => ("shell.brass_hi", "shell.ink")
        };
        item.BadgeStyle.BgColor = Ui.Colour(bgTok);
        item.BadgeStyle.BorderColor = Ui.Colour("shell.border");
        item.BadgeText.AddThemeColorOverride("font_color", Ui.Colour(fgTok));
    }

    private int ResolveAvailableDecisionsCount(Campaign world, Nation player, CampaignHudSnapshot hs = null)
    {
        if (world is null || player is null) return 0;
        var ppFloor = (int)MathF.Floor(hs?.PoliticalPoints ?? player.PoliticalPoints);
        var week = (hs?.ElapsedDays ?? world.ElapsedDays) / 7;
        var mapRev = hs?.MapRevision ?? world.MapRevision;
        var warRev = hs?.WarRevision ?? world.WarRevision;
        if (ReferenceEquals(_decisionsCache.World, world) &&
            _decisionsCache.Week == week &&
            _decisionsCache.MapRev == mapRev &&
            _decisionsCache.WarRev == warRev &&
            _decisionsCache.PlayerId == player.Id &&
            _decisionsCache.PpFloor == ppFloor)
            return _decisionsCache.Count;

        var count = 0;
        var all = DecisionCatalog.All;
        for (var i = 0; i < all.Count; i++)
        {
            if (!DecisionCatalog.IsBlocked(world, player, all[i]))
                count++;
        }
        _decisionsCache = (world, week, mapRev, warRev, player.Id, ppFloor, count);
        return count;
    }

    public void SyncKeycapVisibility(bool visible)
    {
        for (var i = 0; i < _keycaps.Count; i++)
        {
            var k = _keycaps[i];
            if (k.Visible != visible) k.Visible = visible;
        }
    }
}
