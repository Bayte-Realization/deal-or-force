using System;
using System.Collections.Generic;
using System.Globalization;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

/// <summary>
/// Editorial Sovereign Atlas World Dispatch &amp; Message Preset dossier modal opened from the
/// World/DEFCON well on the Date Plate: framed category header banner, styled preset cards with
/// color-coded consequence pills, Esc/× focus hygiene, bounded scrolling with >= 15px scrollbar
/// clearance, and word-wrapped dispatch cards with category pills and pin toggles.
/// </summary>
internal sealed partial class ShellMessageModalView
{
    private const int ScrollClearanceRight = 15;

    private readonly ShellContext _ctx;
    private readonly List<NewsFeed.Line> _recentNews = new();
    private readonly HashSet<long> _pinnedSeqs = new();

    private PanelContainer _panel;
    private Label _headerTitle;
    private Label _countBadgeLabel;
    private Button _closeBtn;
    private VBoxContainer _newsRows;
    private bool _dispatchRefreshPending;
    private int _activeTab;
    private const int ChaptersTab = 3;
    private static readonly string[] TabKeys = { "Recent world news", "DEFCON", "shell.great_powers", "shell.ws.modal.tab_chapters" };
    private readonly Button[] _tabButtons = new Button[TabKeys.Length];
    private readonly Dictionary<ShellMessagePreset, PresetCardNodes> _presetCards = new();

    private StyleBoxFlat _presetNormal;
    private StyleBoxFlat _presetHover;
    private StyleBoxFlat _presetActive;
    private StyleBoxFlat _tabHover;
    private StyleBoxFlat _closeHover;

    private sealed class PresetCardNodes
    {
        public string TitleKey;
        public string PillKey;
        public string TipKey;
        public string AccentToken;
        public Button Button;
        public Label TitleLabel;
        public Label PillLabel;
        public StyleBoxFlat PillStyle;
    }

    public bool IsVisible => _panel is { Visible: true };

    public ShellMessageModalView(ShellContext ctx)
    {
        _ctx = ctx;
    }

    public ShellMessagePreset CurrentPreset =>
        ShellMessages.ParsePreset(SettingsCatalog.Chosen(ShellMessages.PresetSetting));

    public ShellMessageDelivery Resolve(ShellMessageEvent evt, bool involvesPlayer) =>
        ShellMessages.Resolve(CurrentPreset, evt, involvesPlayer, _ctx.GetSpeed?.Invoke() ?? 1);

    public ShellMessageDelivery Headline(ShellMessageEvent evt, bool direct) =>
        ShellMessages.ResolveHeadline(CurrentPreset, evt, direct, _ctx.IsObserverMode?.Invoke() ?? false,
            SettingsCatalog.Chosen(HeadlinePopups.Setting), _ctx.GetSpeed?.Invoke() ?? 1);

    public void RecordLine(NewsFeed.Line line, bool refresh = true)
    {
        _recentNews.Insert(0, line);
        TrimOldDispatches();
        // The Chapters tab lists the book, not the dispatches: only a chapter closing changes it.
        if (_activeTab == ChaptersTab && line?.Kind != CampaignChronicle.ChapterKind) return;
        if (refresh && IsVisible) Refresh();
    }

    /// <summary>
    /// A closed chapter goes the way of any world news: into the recent list, and onto the news
    /// card when the message preset shows world news there.
    /// </summary>
    public void AnnounceChapter(NewsFeed.Line line, ShellNewsPacer pacer)
    {
        RecordLine(line);
        if (!Headline(ShellMessageEvent.WorldNews, direct: false).ShowNewspaperCard) return;
        pacer.Offer(line, "shell.ws.modal.chapter_pill",
            ShellNewsPacer.ClassifyPriority(line, urgent: false, involvesPlayer: false, NewsFeed.Importance(line.Kind)), urgent: false);
    }

    internal int DispatchCount => _recentNews.Count;

    public void Toggle() => ToggleUnder(_ctx.Root);

    // One archive and set of pins. Classic's map lives outside the inactive Atlas root.
    internal void ToggleUnder(Control root)
    {
        if (!SameReader(_ctx.World)) { Close(); return; }
        EnsureBuilt();
        if (_panel.GetParent() != root) _panel.Reparent(root, false);
        _panel.Visible = !_panel.Visible;
        if (_panel.Visible)
        {
            // Opened from the date plate or an alert, it shows the dispatches, as it always has.
            _activeTab = 0;
            Layout(_journalProfile);
            _panel.MoveToFront();
            _dispatchScroll.ScrollVertical = 0;
            Refresh();
        }
    }

    public void Close()
    {
        if (_panel is not null && GodotObject.IsInstanceValid(_panel))
            _panel.Visible = false;
    }

    public void Layout(ShellLayoutProfile profile)
    {
        _journalProfile = profile;
        if (_panel is null) return;
        var compact = profile.Compact;
        var touch = profile.TouchMode || (DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true);
        if (_closeBtn is not null)
        {
            _closeBtn.CustomMinimumSize = touch ? new Vector2(42, 42) : new Vector2(32, 32);
            _closeBtn.AddThemeFontSizeOverride("font_size", Ui.Text(touch ? 20 : 17));
        }
        var w = touch ? profile.DatePlate.W : compact ? 372f : 464f;
        if (touch && _pinnedHeadline?.IsVisibleInTree() == true)
            w = Math.Min(w, Math.Max(profile.AlertColumn.W, profile.DatePlate.Right - _pinnedHeadline.GetGlobalRect().End.X - 6f));
        var y = profile.DatePlate.Bottom + 4f;
        var maxH = Math.Max(240f, profile.ViewportHeight - y - 16f);
        var h = touch ? Math.Min(566f, profile.MapBar.Y - y - 6f) : Math.Min(compact ? 354f : 444f, maxH);
        var x = Math.Max(12f, profile.DatePlate.Right - w);
        LayoutDispatchTargets(touch, w);
        ShellContext.PlaceRect(_panel, new ShellRect(x, y, w, h));
    }

    private void EnsureBuilt()
    {
        if (_panel is not null && GodotObject.IsInstanceValid(_panel)) return;

        _presetNormal = Ui.ChromeBox("shell.plate_top", 0.72f, "shell.engrave", 0.75f, cornerRadius: 3, borderWidth: 1, padX: 6, padY: 4);
        _presetHover = Ui.ChromeBox("shell.plate_hover", 0.90f, "shell.brass_hi", 0.85f, cornerRadius: 3, borderWidth: 1, padX: 6, padY: 4);
        _presetActive = Ui.ChromeBox("shell.well_top", 0.98f, "shell.brass_hi", 0.95f, cornerRadius: 3, borderWidth: 1, padX: 6, padY: 4, leftBorderWidth: 3);
        _tabHover = Ui.ChromeBox("shell.plate_hover", 0.86f, "shell.brass_hi", 0.80f, cornerRadius: 3, borderWidth: 1, padX: 8, padY: 4);
        _closeHover = Ui.ChromeBox("shell.state.negative", 0.28f, "shell.state.negative", 0.85f, cornerRadius: 3, borderWidth: 1, padX: 6, padY: 2);

        _panel = new PanelContainer
        {
            Name = "ShellRecentNewsModal",
            Visible = false,
            ClipContents = true,
            MouseFilter = Control.MouseFilterEnum.Stop,
            ZIndex = 35
        };
        _panel.AddThemeStyleboxOverride("panel",
            _ctx.NineSlice("plate_brass_9s", 14, 12, 10, 12, 12, "shell.plate_bottom", "shell.brass_hi", 3));
        _panel.GuiInput += ev =>
        {
            if (ev is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape })
            {
                Close();
                _panel.AcceptEvent();
            }
        };
        _ctx.Root.AddChild(_panel);

        var vBox = new VBoxContainer { ClipContents = true };
        vBox.AddThemeConstantOverride("separation", 8);
        _panel.AddChild(vBox);

        BuildHeaderBanner(vBox);
        BuildTabsRow(vBox);
        BuildPresetCards(vBox);

        vBox.AddChild(ShellContext.CreateRuledLine(13, "shell.brass_dim", 1.2f, 3f));

        var scroll = new ScrollContainer
        {
            Name = "ShellDispatchScroll",
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            ClipContents = true
        };
        vBox.AddChild(scroll);
        _dispatchScroll = scroll;

        var pad = new MarginContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            ClipContents = true
        };
        pad.AddThemeConstantOverride("margin_right", ScrollClearanceRight);
        scroll.AddChild(pad);

        _newsRows = new VBoxContainer { Name = "ShellDispatchRows", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        _newsRows.AddThemeConstantOverride("separation", 6);
        pad.AddChild(_newsRows);

        var world = _ctx.World;
        var atWar = world?.Player is { } pl && Warfare.OpenWars(world).Exists(w => !w.Ended && w.Involves(pl.Id));
        Layout(_ctx.ResolveViewportProfile(atWar));
    }

    private void BuildHeaderBanner(VBoxContainer parent)
    {
        var banner = new PanelContainer
        {
            Name = "ShellNewsModalHeader",
            ClipContents = true,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        banner.AddThemeStyleboxOverride("panel",
            Ui.ChromeBox("shell.well_top", 0.94f, "shell.brass", 0.80f, cornerRadius: 3, borderWidth: 1, padX: 10, padY: 6, leftBorderWidth: 3));
        parent.AddChild(banner);

        var row = new HBoxContainer { ClipContents = true };
        row.AddThemeConstantOverride("separation", 8);
        banner.AddChild(row);

        var emblem = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            Texture = _ctx.Icon("icon_shell_tension"),
            CustomMinimumSize = new Vector2(18, 18),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            Modulate = Ui.Colour("shell.brass_hi"),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        row.AddChild(emblem);

        _headerTitle = new Label
        {
            Text = Loc.Get("shell.ws.modal.title"),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            VerticalAlignment = VerticalAlignment.Center,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        _headerTitle.AddThemeFontOverride("font", _ctx.Font("shell.serif_semibold"));
        _headerTitle.AddThemeFontSizeOverride("font_size", Ui.Text(15));
        _headerTitle.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        row.AddChild(_headerTitle);
        BuildCauseLink(row);

        var badge = new PanelContainer
        {
            Name = "ShellNewsCountBadge",
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        badge.AddThemeStyleboxOverride("panel",
            Ui.ChromeBox("shell.plate_top", 0.90f, "shell.brass_dim", 0.85f, cornerRadius: 8, borderWidth: 1, padX: 7, padY: 1));
        row.AddChild(badge);

        _countBadgeLabel = new Label { Text = "0", HorizontalAlignment = HorizontalAlignment.Center };
        _countBadgeLabel.AddThemeFontOverride("font", PresentationFonts.Tabular());
        _countBadgeLabel.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        _countBadgeLabel.AddThemeColorOverride("font_color", Ui.Colour("shell.brass_hi"));
        badge.AddChild(_countBadgeLabel);

        var touchInit = _ctx.IsTouchMode?.Invoke() ?? (DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true);
        _closeBtn = new Button
        {
            Name = "CloseShellNewsModal",
            Text = "×",
            CustomMinimumSize = touchInit ? new Vector2(42, 42) : new Vector2(32, 32),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            FocusMode = Control.FocusModeEnum.None,
            TooltipText = Ui.Tip(Loc.Get("shell.ws.modal.close_tip"))
        };
        _closeBtn.AddThemeFontOverride("font", _ctx.Font("shell.serif_semibold"));
        _closeBtn.AddThemeFontSizeOverride("font_size", Ui.Text(touchInit ? 20 : 17));
        _closeBtn.AddThemeStyleboxOverride("normal", _ctx.NineSlice("button_umber_9s", 8, 6, 2, 6, 2));
        _closeBtn.AddThemeStyleboxOverride("hover", _closeHover);
        _closeBtn.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        _closeBtn.Pressed += Close;
        row.AddChild(_closeBtn);
    }

    private void BuildTabsRow(VBoxContainer parent)
    {
        var tabsRow = new HBoxContainer();
        tabsRow.AddThemeConstantOverride("separation", 4);
        parent.AddChild(tabsRow);

        for (var i = 0; i < TabKeys.Length; i++)
        {
            var idx = i;
            var b = new Button
            {
                Name = "ShellDispatchTab_" + idx,
                Text = Loc.Get(TabKeys[i]),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 28),
                ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                MouseDefaultCursorShape = Control.CursorShape.PointingHand,
                FocusMode = Control.FocusModeEnum.None
            };
            b.AddThemeFontOverride("font", _ctx.Font("shell.serif_semibold"));
            b.AddThemeFontSizeOverride("font_size", Ui.Text(13));
            b.Pressed += () =>
            {
                _ctx.PlayCue?.Invoke("ui_select");
                if (idx == 1) { Close(); _ctx.OpenDefconOverview?.Invoke(); return; }
                if (idx == 2) { Close(); _ctx.OpenCountryRankings?.Invoke(_ctx.World?.Player?.Id ?? -1); return; }
                _activeTab = idx;
                _dispatchScroll.ScrollVertical = 0;
                Refresh();
            };
            b.SizeFlagsStretchRatio = TabWeight(b.Text);
            tabsRow.AddChild(b);
            _tabButtons[i] = b;
        }
    }

    /// <summary>
    /// A tab's part of the row: its words and its padding. Four tabs of one width cut the
    /// longest caption while the short ones stood half empty.
    /// </summary>
    private static float TabWeight(string caption) => Math.Max(4, caption?.Length ?? 0) + 3f;

    private void BuildPresetCards(VBoxContainer parent)
    {
        _presetCaption = new Label
        {
            Name = "ShellDispatchPolicy", Text = Loc.Get("Message preset:"),
            ClipText = true
        };
        _presetCaption.AddThemeFontOverride("font", _ctx.Font("shell.sans"));
        _presetCaption.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        _presetCaption.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
        parent.AddChild(_presetCaption);

        var grid = new HBoxContainer { Name = "ShellMessagePresetCards", ClipContents = true };
        grid.AddThemeConstantOverride("separation", 5);
        parent.AddChild(grid);

        AddPresetCard(grid, ShellMessagePreset.Calm, "calm", "Calm",
            "shell.ws.modal.preset_pill_calm", "shell.ws.modal.preset_tip_calm", "shell.state.positive");
        AddPresetCard(grid, ShellMessagePreset.Focus, "focus", "shell.ws.modal.preset_focus",
            "shell.ws.modal.preset_pill_focus", "shell.ws.modal.preset_tip_focus", "shell.state.warning");
        AddPresetCard(grid, ShellMessagePreset.Dispatch, "dispatch", "shell.ws.modal.preset_dispatch",
            "shell.ws.modal.preset_pill_dispatch", "shell.ws.modal.preset_tip_dispatch", "shell.state.info");
    }

    private void AddPresetCard(HBoxContainer row, ShellMessagePreset preset, string val, string titleKey, string pillKey, string tipKey, string accentTok)
    {
        var btn = new Button
        {
            Name = "ShellPreset_" + val,
            CustomMinimumSize = new Vector2(0, 44),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            ClipContents = true,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            FocusMode = Control.FocusModeEnum.None,
            TooltipText = Ui.Tip(Loc.Get(tipKey), 48)
        };
        btn.AddThemeStyleboxOverride("normal", _presetNormal);
        btn.AddThemeStyleboxOverride("hover", _presetHover);
        btn.Pressed += () =>
        {
            _ctx.PlayCue?.Invoke("ui_select");
            SettingsCatalog.Store(ShellMessages.PresetSetting, val);
            Refresh();
        };

        var col = new VBoxContainer { ClipContents = true, MouseFilter = Control.MouseFilterEnum.Ignore };
        col.AddThemeConstantOverride("separation", 2);
        col.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        col.OffsetLeft = 8; col.OffsetRight = -6; col.OffsetTop = 4; col.OffsetBottom = -4;
        btn.AddChild(col);

        var title = new Label
        {
            Text = Loc.Get(titleKey),
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        title.AddThemeFontOverride("font", _ctx.Font("shell.serif_semibold"));
        title.AddThemeFontSizeOverride("font_size", Ui.Text(12));
        title.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        col.AddChild(title);

        var pillBox = new PanelContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        var pillStyle = Ui.ChromeBox(accentTok, 0.20f, accentTok, 0.72f, cornerRadius: 2, borderWidth: 1, padX: 5, padY: 0);
        pillBox.AddThemeStyleboxOverride("panel", pillStyle);
        col.AddChild(pillBox);

        var pillLbl = new Label
        {
            Text = Loc.Get(pillKey),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        pillLbl.AddThemeFontOverride("font", _ctx.Font("shell.sans"));
        pillLbl.AddThemeFontSizeOverride("font_size", Ui.Text(10));
        pillLbl.AddThemeColorOverride("font_color", Ui.Colour(accentTok));
        pillBox.AddChild(pillLbl);

        row.AddChild(btn);
        _presetCards[preset] = new PresetCardNodes
        {
            TitleKey = titleKey,
            PillKey = pillKey,
            TipKey = tipKey,
            AccentToken = accentTok,
            Button = btn,
            TitleLabel = title,
            PillLabel = pillLbl,
            PillStyle = pillStyle
        };
    }

    private int _lastChromeSig;
    private bool _hasChromeSig;

    // Pressing a link can span several news deliveries. Keep its original target
    // until release, then coalesce the waiting updates into a single refresh.
    internal void RetryDispatchRefresh()
    {
        if (_dispatchRefreshPending && IsVisible) Refresh();
    }

    public void Refresh()
    {
        if (_panel is null || !_panel.Visible) return;
        _dispatchRefreshPending = InterfaceInteractionGuard.PressIn(_newsRows);
        if (_dispatchRefreshPending) return;
        if (!SameReader(_ctx.World)) { Close(); return; }
        RefreshCauseLink();

        var curPreset = CurrentPreset;
        var closedChapters = _ctx.World?.Chronicle.Chapters;
        var listed = _activeTab == ChaptersTab ? closedChapters?.Count ?? 0 : _recentNews.Count;
        var newestChapter = closedChapters is { Count: > 0 } ? closedChapters[^1].Number : 0;
        var defcon = _ctx.HudSnapshot is { Version: > 0 } hs ? hs.DefconEnabled : DefconSystem.Enabled(_ctx.World);
        var chromeSig = HashCode.Combine((int)curPreset, _activeTab, listed, newestChapter, Loc.Language, defcon,
            _causeLink.Visible, _touchDispatch);
        if (!_hasChromeSig || _lastChromeSig != chromeSig)
        {
            _hasChromeSig = true;
            _lastChromeSig = chromeSig;
            var title = Loc.Get(_causeLink.Visible && _touchDispatch ? "clock.dispatch.header" : "shell.ws.modal.title");
            if (_headerTitle.Text != title) _headerTitle.Text = title;
            var cntStr = listed.ToString(CultureInfo.InvariantCulture);
            if (_countBadgeLabel.Text != cntStr) _countBadgeLabel.Text = cntStr;

            foreach (var (p, card) in _presetCards)
            {
                var on = p == curPreset;
                card.TitleLabel.Text = Loc.Get(card.TitleKey);
                card.PillLabel.Text = Loc.Get(p == ShellMessagePreset.Calm && Loc.IsTranslated("clock.dispatch.quiet")
                    ? "clock.dispatch.quiet" : card.PillKey);
                card.Button.TooltipText = Ui.Tip(Loc.Get(card.TipKey), 48);
                card.Button.AddThemeStyleboxOverride("normal", on ? _presetActive : _presetNormal);
                card.Button.AddThemeStyleboxOverride("hover", on ? _presetActive : _presetHover);
                card.TitleLabel.AddThemeColorOverride("font_color", Ui.Colour(on ? "shell.paper" : "shell.paper_muted"));
                card.PillStyle.BgColor = Ui.Colour(card.AccentToken, on ? 0.30f : 0.14f);
                card.PillStyle.BorderColor = Ui.Colour(card.AccentToken, on ? 0.92f : 0.55f);
            }

            for (var i = 0; i < _tabButtons.Length; i++)
            {
                var on = i == _activeTab;
                var tb = _tabButtons[i];
                if (i == 1) tb.Visible = defcon;
                tb.Text = Loc.Get(_touchDispatch && i == 0 ? "clock.dispatch.news" :
                    _touchDispatch && i == 2 ? "clock.dispatch.powers" : TabKeys[i]);
                tb.SizeFlagsStretchRatio = _touchDispatch
                    ? tb.GetThemeFont("font").GetStringSize(tb.Text, fontSize: tb.GetThemeFontSize("font_size")).X + 18f
                    : TabWeight(tb.Text);
                var normalTab = on
                    ? _ctx.NineSlice("tab_folder_9s", 10, 8, 4, 8, 4)
                    : _ctx.PressedWellStyle(padX: 8, padY: 4);
                tb.AddThemeStyleboxOverride("normal", normalTab);
                tb.AddThemeStyleboxOverride("hover", on ? normalTab : _tabHover);
                tb.AddThemeColorOverride("font_color", Ui.Colour(on ? "shell.paper" : "shell.paper_faint"));
            }
        }

        foreach (var ch in _newsRows.GetChildren()) { _newsRows.RemoveChild(ch); ch.QueueFree(); }
        _stopCard = null;
        _stopTag = null;
        var world = _ctx.World;
        if (_activeTab == ChaptersTab)
        {
            ShowChapters(world);
            return;
        }
        if (_recentNews.Count == 0)
        {
            AddEmptyCard(Loc.Get("No dispatches recorded yet."));
            return;
        }

        ListDispatches(world);
    }

    private void AddEmptyCard(string text)
    {
        var emptyCard = new PanelContainer { ClipContents = true };
        emptyCard.AddThemeStyleboxOverride("panel",
            Ui.ChromeBox("shell.well", 0.65f, "shell.engrave", 0.65f, cornerRadius: 3, borderWidth: 1, padX: 12, padY: 14));
        var empty = new Label
        {
            Text = text,
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        empty.AddThemeFontOverride("font", _ctx.Font("shell.serif"));
        empty.AddThemeFontSizeOverride("font_size", Ui.Text(13));
        empty.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
        emptyCard.AddChild(empty);
        _newsRows.AddChild(emptyCard);
    }

    /// <summary>
    /// The chronicle's closed chapters, newest first, each a card of the same make as a dispatch.
    /// They are read from the campaign, so a loaded world shows the chapters it was saved with.
    /// </summary>
    private void ShowChapters(Campaign world)
    {
        var chapters = ChapterTexts(world, out var missed);
        if (missed)
        {
            // The simulation was mid-step: leave the list as it is for this frame and read again.
            if (_chapterRetries++ < 8) Callable.From(Refresh).CallDeferred();
            return;
        }
        _chapterRetries = 0;
        if (_ctx.OpenMapFilm is not null) _newsRows.AddChild(ShellFilmButton.Create(_ctx));
        if (chapters.Count == 0)
        {
            var none = Loc.Get("shell.ws.modal.chapters_none");
            var years = world?.Defines?.ChapterYears ?? 0;
            if (years > 0 && world.Chronicle.OpenChapterYear is { } opened)
                none += " " + Loc.Format("shell.ws.modal.chapters_next_fmt", new GameDate(opened + years, 1, 1).DisplayYear);
            AddEmptyCard(none);
            return;
        }
        foreach (var chapter in chapters) AddChapterCard(chapter);
    }

    private IReadOnlyList<CampaignChronicle.ChapterText> _chapterTexts = Array.Empty<CampaignChronicle.ChapterText>();
    private Campaign _chapterWorld;
    private int _chapterNewest = -1;
    private string _chapterLanguage;
    private int _chapterRetries;

    /// <summary>
    /// The chapters as sentences, made once for each newest chapter and language. Making them
    /// reads the war list and the countries, so it is done inside the read gate like the dossier;
    /// <paramref name="missed"/> says the gate was shut and nothing made earlier can stand in.
    /// </summary>
    private IReadOnlyList<CampaignChronicle.ChapterText> ChapterTexts(Campaign world, out bool missed)
    {
        missed = false;
        if (world is null) return Array.Empty<CampaignChronicle.ChapterText>();
        var closed = world.Chronicle.Chapters;
        var newest = closed.Count == 0 ? 0 : closed[^1].Number;
        var language = Loc.Language;
        if (ReferenceEquals(_chapterWorld, world) && _chapterNewest == newest && _chapterLanguage == language)
            return _chapterTexts;
        if (!world.TryEnterRead(100, true))
        {
            missed = true;
            return Array.Empty<CampaignChronicle.ChapterText>();
        }
        try
        {
            _chapterTexts = CampaignChronicle.Chapters(world);
            _chapterWorld = world;
            _chapterNewest = newest;
            _chapterLanguage = language;
        }
        finally { world.ExitRead(); }
        return _chapterTexts;
    }

    private void AddChapterCard(CampaignChronicle.ChapterText chapter)
    {
        const string accentTok = "shell.brass_hi";
        var card = new PanelContainer
        {
            Name = "ShellChapterCard" + chapter.Number.ToString(CultureInfo.InvariantCulture),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            ClipContents = true
        };
        card.AddThemeStyleboxOverride("panel",
            Ui.ChromeBox("shell.well", 0.72f, accentTok, 0.68f, cornerRadius: 3, borderWidth: 1, padX: 9, padY: 6, leftBorderWidth: 3));

        var col = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        col.AddThemeConstantOverride("separation", 4);
        card.AddChild(col);

        var metaRow = new HBoxContainer { ClipContents = true };
        metaRow.AddThemeConstantOverride("separation", 6);
        col.AddChild(metaRow);

        var pill = new PanelContainer { SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
        pill.AddThemeStyleboxOverride("panel",
            Ui.ChromeBox(accentTok, 0.20f, accentTok, 0.75f, cornerRadius: 2, borderWidth: 1, padX: 5, padY: 0));
        var pillLbl = new Label { Text = Loc.Format("shell.ws.modal.chapter_pill_fmt", chapter.Number) };
        pillLbl.AddThemeFontOverride("font", _ctx.Font("shell.sans"));
        pillLbl.AddThemeFontSizeOverride("font_size", Ui.Text(10));
        pillLbl.AddThemeColorOverride("font_color", Ui.Colour(accentTok));
        pill.AddChild(pillLbl);
        metaRow.AddChild(pill);

        var years = new Label
        {
            Text = chapter.Years,
            VerticalAlignment = VerticalAlignment.Center,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            ClipText = true
        };
        years.AddThemeFontOverride("font", PresentationFonts.Tabular());
        years.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        years.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
        metaRow.AddChild(years);

        AddChapterLine(col, chapter.Lead);
        foreach (var line in chapter.Lines) AddChapterLine(col, line);
        _newsRows.AddChild(card);
    }

    private void AddChapterLine(VBoxContainer col, string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var label = new Label
        {
            Text = text,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        label.AddThemeFontOverride("font", _ctx.Font("shell.serif"));
        label.AddThemeFontSizeOverride("font_size", Ui.Text(13));
        label.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        col.AddChild(label);
    }

    private void AddDispatchRow(Campaign world, NewsFeed.Line line, bool pinned)
    {
        var (catKey, accentTok) = ResolveCategoryVisual(ShellMessages.ClassifyNewsKind(line.Kind));
        var card = new PanelContainer
        {
            Name = "ShellDispatch_" + line.Sequence,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            ClipContents = true
        };
        card.AddThemeStyleboxOverride("panel",
            Ui.ChromeBox(pinned ? "shell.plate_top" : "shell.well", pinned ? 0.84f : 0.72f,
                pinned ? "shell.brass_hi" : accentTok, pinned ? 0.85f : 0.68f,
                cornerRadius: 3, borderWidth: 1, padX: 9, padY: 6, leftBorderWidth: 3));

        var col = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        col.AddThemeConstantOverride("separation", 4);
        card.AddChild(col);

        var metaRow = new HBoxContainer { ClipContents = true };
        metaRow.AddThemeConstantOverride("separation", 6);
        col.AddChild(metaRow);

        var catPill = new PanelContainer { SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
        catPill.AddThemeStyleboxOverride("panel",
            Ui.ChromeBox(accentTok, 0.20f, accentTok, 0.75f, cornerRadius: 2, borderWidth: 1, padX: 5, padY: 0));
        var catLbl = new Label { Name = "ShellDispatchCategory", Text = Loc.Get(catKey) };
        catLbl.AddThemeFontOverride("font", _ctx.Font("shell.sans"));
        catLbl.AddThemeFontSizeOverride("font_size", _touchDispatch ? Ui.ChromeText(14) : Ui.Text(10));
        catLbl.AddThemeColorOverride("font_color", Ui.Colour(accentTok));
        catPill.AddChild(catLbl);
        metaRow.AddChild(catPill);

        var dt = new Label
        {
            Name = "ShellDispatchDate", Text = DispatchDate(world, line.Day),
            VerticalAlignment = VerticalAlignment.Center,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            ClipText = true
        };
        dt.AddThemeFontOverride("font", PresentationFonts.Tabular());
        dt.AddThemeFontSizeOverride("font_size", _touchDispatch ? Ui.ChromeText(14) : Ui.Text(11));
        dt.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
        metaRow.AddChild(dt);

        var seq = line.Sequence;
        var pinBtn = new Button
        {
            Name = "ShellDispatchPin_" + line.Sequence,
            CustomMinimumSize = _touchDispatch ? new Vector2(44, 44) : new Vector2(22, 20),
            AccessibilityName = Loc.Get(pinned ? "shell.ws.modal.unpin_tip" : "shell.ws.modal.pin_tip"),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            FocusMode = Control.FocusModeEnum.None,
            TooltipText = Ui.Tip(Loc.Get(pinned ? "shell.ws.modal.unpin_tip" : "shell.ws.modal.pin_tip"))
        };
        pinBtn.AddThemeStyleboxOverride("normal",
            Ui.ChromeBox(pinned ? "shell.brass_shadow" : "shell.well", pinned ? 0.85f : 0f,
                pinned ? "shell.brass_hi" : "shell.engrave", pinned ? 0.90f : 0.45f, cornerRadius: 2, borderWidth: 1));
        pinBtn.AddThemeStyleboxOverride("hover", _presetHover);
        pinBtn.Pressed += () =>
        {
            _ctx.PlayCue?.Invoke("ui_select");
            if (!_pinnedSeqs.Remove(seq)) _pinnedSeqs.Add(seq);
            Refresh();
        };

        var pinIcon = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            Texture = _ctx.Icon("icon_shell_pin"),
            Modulate = Ui.Colour(pinned ? "shell.brass_hi" : "shell.paper_ghost"),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        pinIcon.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        pinIcon.OffsetLeft = 4; pinIcon.OffsetRight = -4; pinIcon.OffsetTop = 3; pinIcon.OffsetBottom = -3;
        pinBtn.AddChild(pinIcon);
        metaRow.AddChild(pinBtn);

        AddDispatchBody(col, world, line);
        BindStopCard(line, card, catLbl);
        _newsRows.AddChild(card);
    }

    private void AddDispatchBody(VBoxContainer col, Campaign world, NewsFeed.Line line)
    {
        var txt = new Label
        {
            Name = "ShellDispatchText",
            Text = DispatchText.Present(world, line),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        txt.AddThemeFontOverride("font", _ctx.Font("shell.serif"));
        txt.AddThemeFontSizeOverride("font_size", Ui.Text(13));
        txt.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        col.AddChild(txt);
        if (!DealPlaceLinks.AddArchive(col, world, line, ShowDispatchPlace)) _dispatchRefreshPending = true;
    }

    private void ShowDispatchPlace(int province)
    {
        Close();
        _ctx.ShowDealProvince(province);
    }

    private static (string LabelKey, string AccentToken) ResolveCategoryVisual(ShellMessageEvent evt) => evt switch
    {
        ShellMessageEvent.WarDeclared or ShellMessageEvent.NuclearStrike or ShellMessageEvent.ArmyEncircled or ShellMessageEvent.BattleLost
            => ("shell.ws.modal.cat_war", "shell.state.negative"),
        ShellMessageEvent.UltimatumReceived or ShellMessageEvent.DefconChanged or ShellMessageEvent.CommodityShortage
            => ("shell.ws.modal.cat_crisis", "shell.state.warning"),
        ShellMessageEvent.PeaceOffer
            => ("shell.ws.modal.cat_peace", "shell.state.positive"),
        ShellMessageEvent.ElectionSoon or ShellMessageEvent.ResearchFinished or ShellMessageEvent.ConstructionFinished
            => ("shell.ws.modal.cat_state", "shell.state.info"),
        _ => ("shell.ws.modal.cat_world", "shell.brass_hi")
    };
}
