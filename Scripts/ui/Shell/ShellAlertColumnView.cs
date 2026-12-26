using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

/// <summary>
/// Unified dark-umber Alert & "Слежу" (Watching) ledger sheet + torn-edge paper.jpg Newspaper
/// Clipping Card (Revision 3). Draws alerts as one cohesive ruled document under the Date Plate
/// rather than floating separate boxes.
/// </summary>
internal sealed partial class ShellAlertColumnView
{
    private readonly ShellContext _ctx;
    private readonly ShellMessageModalView _messages;
    private readonly ShellInboxBarView _inboxBar;

    private PanelContainer _sheet;
    internal Control PlacementObstacle => _sheet;
    private VBoxContainer _sheetStack;
    private VBoxContainer _alertRows;
    private Control _outlinerTopRule;
    private Button _outlinerToggleBtn;
    private Label _outlinerCountLabel;
    private Label _outlinerArrowLabel;
    private PanelContainer _outlinerKbd;
    private ScrollContainer _outlinerScroll;
    private VBoxContainer _outlinerRows;
    private bool _outlinerOpen;

    private readonly HashSet<string> _viewedAlerts = new(StringComparer.Ordinal);
    private readonly CampaignAlertSnoozes _snoozes = new();
    private readonly HashSet<Commodity> _watchedGoods = new();

    // Torn-edge Newspaper Clipping Card (paper.jpg + newspaper_card_9s)
    private PanelContainer _newsCard;
    private BoxContainer _newsCaption;
    private Label _newsKickerLabel;
    private Label _newsDateLabel;
    private Label _newsQueueLabel;
    private TextureRect _newsPinIcon;
    private Label _newsPinText;
    private Button _newsCloseBtn;
    private Control _newsTimerRule;
    private Label _newsHeadlineLabel;
    private Label _newsLeadLabel;
    private readonly ShellNewsPacer _newsPacer = new();
    private readonly ShellChapterWatch _chapterWatch = new();
    private readonly List<NewsFeed.Line> _newsBatchBuffer = new(12);
    private double _newsClock;
    private double _newsRuleClock;
    private long _newsSeenSeq;
    private long _newsDisplayedSeq = -1;
    private int _newsDisplayedQueued = -1;
    private bool _newsDisplayedPinned;
    private bool _modalObscured;
    private bool _placementActive;
    private StyleBoxEmpty _rowEmptyStyle;
    private StyleBoxFlat _rowHoverStyle;

    private ShellLayoutProfile _profile;
    private int _lastSnapHash;
    private int _lastPreSnapHash;
    private bool _hasPreSnapHash;
    private int _localMutationRev;
    private bool _hasSnapHash;
    /// <summary>The change key without what the running world moves on most refreshes: the map and the armies.</summary>
    private int _lastPromptPreSnapHash;
    private ulong _snapshotBuiltMsec;
    private bool _snapshotHeldBack;
    /// <summary>How long a fast world's map and army changes may wait for the next rebuild of the column.</summary>
    private const ulong FastWorldRebuildMsec = 1000;

    public bool NeedsNewsRead(long chronicleLatestSeq, Campaign world) =>
        !_messages.SameReader(world) || chronicleLatestSeq > _newsSeenSeq;

    public void TickNewsCardOnly(double delta)
    {
        if (!_messages.SameReader(_ctx.World)) { _messages.Close(); _newsCard.Visible = false; return; }
        _newsClock += double.IsFinite(delta) && delta > 0.0 ? delta : 0.0;
        StepNewsCardVisuals(delta);
    }

    public ShellAlertColumnView(ShellContext ctx, ShellMessageModalView messages)
    {
        _ctx = ctx;
        _messages = messages;
        _inboxBar = new ShellInboxBarView(ctx);
    }

    public void Build()
    {
        // ONE unified dark-umber sheet holding alerts + hand-ruled ink lines + Watching outliner
        _sheet = new PanelContainer
        {
            Name = "ShellAlertColumn",
            ClipContents = true,
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        _sheet.AddThemeStyleboxOverride("panel",
            _ctx.NineSlice("plate_umber_9s", 14, 0, 6, 0, 6, "shell.plate_bottom", "shell.border", 3));
        _ctx.ReportsRoot.AddChild(_sheet);
        ChromePlateArt.AttachSurfaceTexture(_sheet, "laid_paper", 0.26f);

        var column = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        column.AddThemeConstantOverride("separation", 0);
        _sheet.AddChild(column);
        BuildTouchBriefing(column);
        _sheetStack = new VBoxContainer { Name = "ShellBriefingDetails", MouseFilter = Control.MouseFilterEnum.Pass };
        _sheetStack.AddThemeConstantOverride("separation", 0);
        column.AddChild(_sheetStack);

        _inboxHost = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        _sheetStack.AddChild(_inboxHost);
        _inboxBar.Build(_inboxHost);

        _alertRows = new VBoxContainer { Name = "ShellAlertRows", MouseFilter = Control.MouseFilterEnum.Pass };
        _alertRows.AddThemeConstantOverride("separation", 0);
        _sheetStack.AddChild(_alertRows);

        _outlinerTopRule = ShellContext.CreateRuledLine(23, "shell.ruled_ink", 1.4f, 4f);
        _sheetStack.AddChild(_outlinerTopRule);

        BuildOutlinerSection();
        BuildNewspaperCard();
        _ctx.AttachPlateFrame(_sheet);
    }

    private void EnsureRowStyles()
    {
        _rowEmptyStyle ??= new StyleBoxEmpty();
        _rowHoverStyle ??= new StyleBoxFlat();
        _rowHoverStyle.BgColor = Ui.Colour("shell.paper", 0.06f);
    }

    private Label MakeLabel(string text, string fontKey, int size, string colorKey, bool tabular = false,
        HorizontalAlignment align = HorizontalAlignment.Left, bool clip = false, bool expand = false)
    {
        var lbl = new Label
        {
            Text = text,
            HorizontalAlignment = align,
            VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.Off,
            ClipText = clip,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        if (expand) lbl.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        if (clip) lbl.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        lbl.AddThemeFontOverride("font", _ctx.Font(fontKey, tabular));
        lbl.AddThemeFontSizeOverride("font_size", Ui.Text(size));
        lbl.AddThemeColorOverride("font_color", Ui.Colour(colorKey));
        return lbl;
    }

    private Button MakeRowButton(string name, float height)
    {
        EnsureRowStyles();
        var btn = new Button
        {
            CustomMinimumSize = new Vector2(0, height),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            FocusMode = Control.FocusModeEnum.None
        };
        if (!string.IsNullOrEmpty(name)) btn.Name = name;
        btn.AddThemeStyleboxOverride("normal", _rowEmptyStyle);
        btn.AddThemeStyleboxOverride("hover", _rowHoverStyle);
        btn.AddThemeStyleboxOverride("pressed", _rowHoverStyle);
        return btn;
    }

    private void BuildOutlinerSection()
    {
        _outlinerToggleBtn = MakeRowButton("ShellOutlinerToggle", 30);
        _outlinerToggleBtn.Pressed += ToggleOutliner;
        _outlinerToggleBtn.TooltipText = Ui.Tip(Loc.Get("Toggle Watching outliner (J)"));
        _sheetStack.AddChild(_outlinerToggleBtn);

        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 7);
        row.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        row.OffsetLeft = 12; row.OffsetRight = -12;
        _outlinerToggleBtn.AddChild(row);

        var eyeIcon = new TextureRect
        {
            Texture = _ctx.Icon("icon_shell_eye"), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(15, 15),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, Modulate = Ui.Colour("shell.paper_muted"), MouseFilter = Control.MouseFilterEnum.Ignore
        };
        row.AddChild(eyeIcon);

        _outlinerCountLabel = MakeLabel(Loc.Get("Watching"), "shell.serif_semibold", 13, "shell.paper_muted", tabular: true, clip: true, expand: true);
        row.AddChild(_outlinerCountLabel);
        _outlinerKbd = _ctx.CreateKeycapBadge("J");
        row.AddChild(_outlinerKbd);
        _outlinerArrowLabel = MakeLabel("▸", "shell.sans", 14, "shell.brass_hi");
        row.AddChild(_outlinerArrowLabel);

        _outlinerScroll = new ScrollContainer { Name = "ShellOutlinerScroll", Visible = false, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, VerticalScrollMode = ScrollContainer.ScrollMode.Auto };
        _sheetStack.AddChild(_outlinerScroll);

        var pad = new MarginContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        pad.AddThemeConstantOverride("margin_left", 12); pad.AddThemeConstantOverride("margin_right", 12);
        pad.AddThemeConstantOverride("margin_top", 2); pad.AddThemeConstantOverride("margin_bottom", 6);
        _outlinerScroll.AddChild(pad);

        _outlinerRows = new VBoxContainer { Name = "ShellOutlinerRows", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _outlinerRows.AddThemeConstantOverride("separation", 3);
        pad.AddChild(_outlinerRows);
    }

    private void BuildNewspaperCard()
    {
        _newsCard = new PanelContainer
        {
            Name = "ShellNewspaperCard", Visible = false, ClipContents = true,
            MouseFilter = Control.MouseFilterEnum.Stop, MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            TooltipText = Ui.Tip(Loc.Get("shell.news_card_tip")), ZIndex = 20
        };
        _newsCard.AddThemeStyleboxOverride("panel",
            _ctx.NineSlice("newspaper_card_9s", 16, 18, 9, 18, 16, "shell.news_paper", "shell.paper_tag_edge", 2));
        _newsCard.GuiInput += ev =>
        {
            if (TooltipKeeper.Pressed(ev, _newsCard))
            {
                _ctx.PlayCue?.Invoke("ui_select"); _newsPacer.TogglePinned(); UpdateNewsPinVisual(); _newsCard.AcceptEvent();
            }
            else if (ev is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right })
            {
                DismissNewsCard(clearQueue: false); _newsCard.AcceptEvent();
            }
        };
        _ctx.ReportsRoot.AddChild(_newsCard);
        if (_ctx.PaperTexture() is { } paperGrain)
        {
            var grain = new TextureRect
            {
                Texture = paperGrain, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Tile,
                Modulate = Ui.Colour("shell.paper", 0.16f), MouseFilter = Control.MouseFilterEnum.Ignore
            };
            grain.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            _newsCard.AddChild(grain);
        }

        _newsPrint = new DispatchPrintView(_newsCard);
        var col = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        col.AddThemeConstantOverride("separation", 3);
        _newsCard.AddChild(col);

        var kickRow = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass, ClipContents = true };
        kickRow.AddThemeConstantOverride("separation", 6);
        col.AddChild(kickRow);

        _newsCaption = new BoxContainer
        {
            MouseFilter = Control.MouseFilterEnum.Ignore, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        kickRow.AddChild(_newsCaption);
        _newsKickerLabel = MakeLabel(Loc.Get("Dispatch"), "shell.serif_semibold", 14, "shell.ink", clip: true, expand: true);
        _newsCaption.AddChild(_newsKickerLabel);

        _newsDateLabel = MakeLabel("", "shell.sans", 12, "shell.ink_muted",
            tabular: true, align: HorizontalAlignment.Right, clip: true, expand: true);
        _newsDateLabel.SizeFlagsStretchRatio = 1.08f;
        _newsCaption.AddChild(_newsDateLabel);

        _newsQueueLabel = MakeLabel("", "shell.serif_semibold", 13, "shell.ink",
            tabular: true, align: HorizontalAlignment.Center);
        var queueTag = new StyleBoxFlat
        {
            BgColor = Ui.Colour("shell.ink", 0.10f), ContentMarginLeft = 5, ContentMarginRight = 5
        };
        queueTag.SetCornerRadiusAll(2);
        _newsQueueLabel.AddThemeStyleboxOverride("normal", queueTag);
        _newsQueueLabel.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        _newsQueueLabel.Name = "ShellNewsQueueCount";
        _newsQueueLabel.Visible = false;
        kickRow.AddChild(_newsQueueLabel);

        _newsPinIcon = new TextureRect
        {
            Texture = _ctx.Icon("icon_shell_pin"), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(16, 16),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, Modulate = Ui.Colour("shell.ink_muted"), MouseFilter = Control.MouseFilterEnum.Ignore
        };
        kickRow.AddChild(_newsPinIcon);

        _newsPinText = MakeLabel("", "shell.sans", 12, "shell.ink");
        _newsPinText.Visible = false;
        kickRow.AddChild(_newsPinText);

        var touchInit = _ctx.IsTouchMode?.Invoke() ?? (DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true);
        var closeBtn = new Button
        {
            Name = "ShellNewsCloseButton", CustomMinimumSize = touchInit ? new Vector2(34, 34) : new Vector2(26, 26), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None,
            TooltipText = Ui.Tip(Loc.Get("shell.news_close_tip"))
        };
        var closeHover = new StyleBoxFlat { BgColor = Ui.Colour("shell.ink", 0.12f) };
        closeHover.SetCornerRadiusAll(3);
        closeBtn.AddThemeStyleboxOverride("normal", _rowEmptyStyle ??= new StyleBoxEmpty());
        closeBtn.AddThemeStyleboxOverride("hover", closeHover);
        closeBtn.AddThemeStyleboxOverride("pressed", closeHover);
        closeBtn.Pressed += () => { _ctx.PlayCue?.Invoke("ui_select"); DismissNewsCard(clearQueue: Input.IsKeyPressed(Key.Shift)); };
        var closeIco = new TextureRect
        {
            Texture = _ctx.Icon("icon_shell_close"), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, Modulate = Ui.Colour("shell.ink"), MouseFilter = Control.MouseFilterEnum.Ignore
        };
        closeIco.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var inset = touchInit ? 7f : 5f;
        closeIco.OffsetLeft = inset; closeIco.OffsetRight = -inset; closeIco.OffsetTop = inset; closeIco.OffsetBottom = -inset;
        closeBtn.AddChild(closeIco);
        kickRow.AddChild(closeBtn);
        _newsCloseBtn = closeBtn;

        _newsTimerRule = new Control { CustomMinimumSize = new Vector2(0, 2), MouseFilter = Control.MouseFilterEnum.Ignore };
        _newsTimerRule.Draw += () =>
        {
            var w = _newsTimerRule.Size.X;
            _newsTimerRule.DrawLine(new Vector2(0, 1), new Vector2(w, 1), NewsInk with { A = 0.24f }, 1f);
            if (!_newsPacer.IsPinned && _newsPacer.Active is { } cur)
            {
                var maxLife = Math.Max(ShellNewsPacer.MinDwellSec, ShellNewsPacer.LifetimeSec);
                var frac = Math.Clamp(1f - (float)(cur.Age / Math.Max(1f, maxLife)), 0f, 1f);
                _newsTimerRule.DrawRect(new Rect2(0, 0, w * frac, 2f), NewsAccent);
            }
        };
        col.AddChild(_newsTimerRule);

        _newsHeadlineLabel = new Label
        {
            Text = "",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MaxLinesVisible = 3,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _newsHeadlineLabel.AddThemeFontOverride("font", _ctx.Font("shell.serif_bold"));
        _newsHeadlineLabel.AddThemeFontSizeOverride("font_size", Ui.Text(17));
        _newsHeadlineLabel.AddThemeConstantOverride("line_spacing", 0);
        _newsHeadlineLabel.AddThemeColorOverride("font_color", Ui.Colour("shell.ink"));
        col.AddChild(_newsHeadlineLabel);

        _newsLeadLabel = new Label
        {
            Text = "", AutowrapMode = TextServer.AutowrapMode.WordSmart, MaxLinesVisible = 2,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _newsLeadLabel.AddThemeFontOverride("font", _ctx.Font("shell.serif"));
        _newsLeadLabel.AddThemeFontSizeOverride("font_size", Ui.Text(13));
        _newsLeadLabel.AddThemeConstantOverride("line_spacing", 0);
        _newsLeadLabel.AddThemeColorOverride("font_color", Ui.Colour("shell.ink_muted"));
        col.AddChild(_newsLeadLabel);
        _newsPrint.Include(_newsKickerLabel, DispatchPrintView.Type.Accent);
        _newsPrint.Include(_newsDateLabel, DispatchPrintView.Type.Ink);
        _newsPrint.Include(_newsQueueLabel, DispatchPrintView.Type.Ink);
        _newsPrint.Include(_newsPinText, DispatchPrintView.Type.Ink);
        _newsPrint.Include(_newsHeadlineLabel, DispatchPrintView.Type.Headline);
        _newsPrint.Include(_newsLeadLabel, DispatchPrintView.Type.Body);
    }

    public void ToggleOutliner()
    {
        _briefingOpen = true;
        _outlinerOpen = !_outlinerOpen;
        _hasPreSnapHash = _hasSnapHash = false;
        _ctx.PlayCue?.Invoke("shell_drawer_slide");
        Refresh();
    }

    public void DismissNewsCard() => DismissNewsCard(clearQueue: true);
    public void DismissNewsCard(bool clearQueue)
    {
        if (_newsCard is not null) _newsCard.Visible = false;
        _messages.ReservePinnedHeadline(null);
        _newsPacer.Dismiss(clearQueue);
        _newsDisplayedSeq = -1;
        _newsDisplayedQueued = -1;
    }

    internal void SetPlacementActive(bool active)
    {
        _placementActive = active;
        // Closing the catalogue can restore the clipping in this same frame.
        // On exit let the next tick check for another modal before showing it.
        if (active && _newsCard is { Visible: true }) _newsCard.Visible = false;
    }

    public void SetModalObscured(bool obscured)
    {
        _modalObscured = obscured;
        if (obscured)
        {
            if (_sheet is not null) _sheet.Visible = false;
            if (_newsCard is not null) _newsCard.Visible = false;
            return;
        }
        Refresh();
        if (!_placementActive && _newsPacer.Active is { } cur && _newsCard is not null && _messages.SameReader(_ctx.World))
            PresentActiveNews(cur, playAudioCue: false);
    }

    public void Layout(ShellLayoutProfile profile)
    {
        var compactChanged = _profile is null || _profile.Compact != profile.Compact || _profile.TouchMode != profile.TouchMode;
        _profile = profile;
        _sheet.Position = new Vector2(profile.AlertColumn.X, profile.AlertColumn.Y);
        _sheet.CustomMinimumSize = new Vector2(profile.AlertColumn.W, 0);
        _inboxBar.SetCompact(profile.Compact);
        ApplyBriefingLayout();
        FitSheetBounds();
        PlaceNewsCard();
        if (compactChanged) _hasPreSnapHash = _hasSnapHash = false;
    }

    private void PlaceNewsCard()
    {
        if (_newsCard is null) return;
        var profile = _profile;
        if (profile is null)
        {
            var world = _ctx.World;
            var atWar = world?.Player is { } player && Warfare.OpenWars(world).Any(w => !w.Ended && w.Involves(player.Id));
            profile = _ctx.ResolveViewportProfile(atWar);
            _profile = profile;
        }
        _newsCard.CustomMinimumSize = new Vector2(profile.NewsCard.W, 0f);
        ShellContext.PlaceRect(_newsCard, profile.NewsCard);
        var compact = profile.Compact;
        var touch = profile.TouchMode;
        var stackCaption = compact && (touch || _newsPacer.IsPinned || profile.NewsCard.W < 370f);
        _newsCaption.Vertical = stackCaption;
        _newsCaption.AddThemeConstantOverride("separation", stackCaption ? 0 : 6);
        _newsDateLabel.HorizontalAlignment = stackCaption ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        _newsKickerLabel.AddThemeFontSizeOverride("font_size", Ui.Text(compact ? 13 : 14));
        _newsDateLabel.AddThemeFontSizeOverride("font_size", Ui.Text(12));
        _newsHeadlineLabel.AddThemeFontSizeOverride("font_size", Ui.Text(compact ? 15 : 17));
        _newsLeadLabel.AddThemeFontSizeOverride("font_size", Ui.Text(compact ? 12 : 13));
        if (_newsCloseBtn is not null)
        {
            _newsCloseBtn.CustomMinimumSize = touch ? new Vector2(34, 34) : new Vector2(26, 26);
            if (_newsCloseBtn.GetChildCount() > 0 && _newsCloseBtn.GetChild(0) is TextureRect ico)
            {
                var inset = touch ? 7f : 5f;
                ico.OffsetLeft = inset; ico.OffsetRight = -inset; ico.OffsetTop = inset; ico.OffsetBottom = -inset;
            }
        }
        if (_newsQueueLabel is not null) _newsQueueLabel.AddThemeFontSizeOverride("font_size", Ui.Text(compact ? 12 : 13));
        if (_newsPinIcon is not null) _newsPinIcon.CustomMinimumSize = touch ? new Vector2(18, 18) : new Vector2(16, 16);
        _newsCard.ResetSize();
        var cardHeight = Math.Clamp(_newsCard.GetCombinedMinimumSize().Y, compact ? 84f : 100f, compact ? 124f : 148f);
        _newsCard.Size = new Vector2(profile.NewsCard.W, cardHeight);
        _messages.ReservePinnedHeadline(_newsPacer.IsPinned ? _newsCard : null);
    }

    private void FitSheetBounds()
    {
        if (_sheet is null || _profile is null) return;
        var maxH = ColumnHeight(_profile);
        FitPriorities(maxH);
        _sheet.CustomMinimumSize = new Vector2(_profile.AlertColumn.W, 0f);
        _sheet.ResetSize();
        var targetH = Math.Clamp(_sheet.GetCombinedMinimumSize().Y, 40f, maxH);
        _sheet.OffsetLeft = _profile.AlertColumn.X;
        _sheet.OffsetTop = _profile.AlertColumn.Y;
        _sheet.OffsetRight = _profile.AlertColumn.Right;
        _sheet.OffsetBottom = _profile.AlertColumn.Y + targetH;
        _sheet.Size = new Vector2(_profile.AlertColumn.W, targetH);
    }

    public void Refresh()
    {
        var obscured = _modalObscured || (_ctx.IsAnyModalOpen?.Invoke() ?? false);
        if (_sheet is not null && _sheet.Visible == obscured) _sheet.Visible = !obscured;
        if (obscured) return;

        var world = _ctx.World;
        if (world is null) return;
        var player = world.Player;

        var kbdVis = _ctx.AltKeycapsVisible && _profile?.TouchMode != true;
        if (_outlinerKbd.Visible != kbdVis) _outlinerKbd.Visible = kbdVis;
        var inboxChanged = _inboxBar.Refresh();

        var isObs = ObserverUiRules.IsObserving(world, _ctx.IsObserverMode?.Invoke() ?? false);
        SyncMattersSeat(world, player, isObs);
        var nextHints = SettingsCatalog.Flag("ui_shell_next_hints");
        var movCount = isObs ? ObserverUiRules.ObservedLandlessMovements(world).Count : 0;
        var promptHash = HashCode.Combine(
            HashCode.Combine(player?.Id ?? -1, isObs, _outlinerOpen, nextHints, Loc.Language, _profile?.Compact ?? false, _profile?.TouchMode ?? false, _inboxBar.LastCount),
            HashCode.Combine(world.ElapsedDays, world.WarRevision, world.PendingEvents.Count, _viewedAlerts.Count, _localMutationRev));
        var preHash = HashCode.Combine(promptHash, world.MapRevision, world.Armies.Count, movCount);
        if (!inboxChanged && _hasPreSnapHash && _lastPreSnapHash == preHash) return;
        // In a war at speed 4 and above the map and the armies change on most refreshes, and each rebuild was about a
        // millisecond and 120 KB on a computer. Those two wait up to a second; a new day, a war, an event, anything the
        // player did, and a paused clock still rebuild at once. TickNews does the rebuild that was held back.
        var nowMsec = Time.GetTicksMsec();
        if (!inboxChanged && _hasPreSnapHash && _lastPromptPreSnapHash == promptHash && WorldRunningFast() &&
            nowMsec - _snapshotBuiltMsec < FastWorldRebuildMsec)
        {
            _snapshotHeldBack = true;
            return;
        }
        _hasPreSnapHash = true;
        _lastPreSnapHash = preHash;
        _lastPromptPreSnapHash = promptHash;
        _snapshotBuiltMsec = nowMsec;
        _snapshotHeldBack = false;

        var snap = isObs
            ? ObserverUiRules.BuildWorldObserverSnapshot(world, _outlinerOpen)
            : ShellAlerts.BuildSnapshot(
                world, player, _outlinerOpen, nextHints,
                false, _viewedAlerts, _snoozes, _watchedGoods, _profile?.TouchMode == true);

        var hc = new HashCode();
        hc.Add(player?.Id ?? -1); hc.Add(isObs); hc.Add(_outlinerOpen); hc.Add(Loc.Language);
        hc.Add(_profile?.Compact ?? false); hc.Add(_profile?.TouchMode ?? false); hc.Add(_inboxBar.LastCount);
        HashMatters(snap, ref hc);
        hc.Add(snap.OutlinerGroups.Count);
        for (var gi = 0; gi < snap.OutlinerGroups.Count; gi++)
        {
            var g = snap.OutlinerGroups[gi]; hc.Add(g.Rows.Count);
            for (var ri = 0; ri < g.Rows.Count; ri++)
            { var r = g.Rows[ri]; hc.Add(r.TopicKey); hc.Add(r.Value); }
        }
        var snapHash = hc.ToHashCode();
        if (_hasSnapHash && _lastSnapHash == snapHash)
        {
            if (inboxChanged) FitSheetBounds();
            return;
        }
        _hasSnapHash = true;
        _lastSnapHash = snapHash;

        RefreshTouchBriefing(snap, isObs);
        if (_sheetStack.Visible)
        {
            RebuildAlertRows(snap);
            RebuildOutlinerRows(snap);
        }

        // Fit unified sheet height tightly to its actual contents — zero empty hanging box!
        FitSheetBounds();
    }

    private bool WorldRunningFast() => !(_ctx.IsPaused?.Invoke() ?? true) && (_ctx.GetSpeed?.Invoke() ?? 1) >= 4;

    private void RebuildAlertRows(ShellAlertSnapshot snap)
    {
        foreach (var ch in _alertRows.GetChildren()) { _alertRows.RemoveChild(ch); ch.QueueFree(); }
        EnsureRowStyles();
        BuildMatterRows(snap);
    }

    private void RebuildOutlinerRows(ShellAlertSnapshot snap)
    {
        foreach (var ch in _outlinerRows.GetChildren()) { _outlinerRows.RemoveChild(ch); ch.QueueFree(); }

        var totalRows = 0;
        for (var i = 0; i < snap.OutlinerGroups.Count; i++) totalRows += snap.OutlinerGroups[i].Rows.Count;
        _outlinerTopRule.Visible = _alertRows.GetChildCount() > 0;
        _outlinerCountLabel.Text = totalRows > 0
            ? $"{Loc.Get("Watching")} · {totalRows}"
            : Loc.Get("Watching");
        _outlinerArrowLabel.Text = _outlinerOpen ? "▾" : "▸";

        var showBody = _outlinerOpen && totalRows > 0;
        _outlinerScroll.Visible = showBody;
        if (!showBody) { _outlinerScroll.CustomMinimumSize = Vector2.Zero; return; }

        var compact = _profile?.Compact ?? false;
        EnsureRowStyles();
        var rendered = 0;

        foreach (var grp in snap.OutlinerGroups)
        {
            // Group header with horizontal rule (<h4> in style.css)
            var gHead = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            gHead.AddThemeConstantOverride("separation", 6);
            var gLbl = new Label { Text = grp.Title };
            gLbl.AddThemeFontOverride("font", _ctx.Font("shell.serif_semibold"));
            gLbl.AddThemeFontSizeOverride("font_size", Ui.Text(compact ? 11 : 12));
            gLbl.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
            gHead.AddChild(gLbl);
            var gLine = new ColorRect
            {
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                CustomMinimumSize = new Vector2(12, 1),
                Color = Ui.Colour("shell.engrave"),
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            gHead.AddChild(gLine);
            _outlinerRows.AddChild(gHead);

            foreach (var row in grp.Rows)
            {
                var captured = row;
                var rb = MakeRowButton("", compact ? 24 : 28);
                rb.Pressed += () => { _ctx.PlayCue?.Invoke("ui_select"); RouteTopic(captured.RouteKind, captured.TargetId); };

                var rh = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
                rh.AddThemeConstantOverride("separation", 6);
                rh.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
                rh.OffsetLeft = 4; rh.OffsetRight = -4;
                rb.AddChild(rh);

                rh.AddChild(MakeLabel(row.Title, "shell.sans", compact ? 11 : 13, "shell.paper", clip: true, expand: true));
                rh.AddChild(MakeLabel(row.Value, "shell.sans", compact ? 11 : 12, "shell.paper_muted", tabular: true, align: HorizontalAlignment.Right));
                _outlinerRows.AddChild(rb);
                rendered++;
            }
        }

        // Cap visible scroll viewport height so open Outliner never collides with the bottom-right Minimap or MapBar!
        var prof = _profile ?? _ctx.ResolveViewportProfile(atWar: false);
        var inboxH = BriefingHeight(compact);
        var availBelowAlerts = Math.Max(72f, ColumnHeight(prof) - inboxH - MattersHeight(snap) - 46f);
        var maxVisibleH = Math.Min(prof.TouchMode ? 136f : (compact ? 148f : 196f), availBelowAlerts);
        var estH = Math.Min(maxVisibleH, rendered * (compact ? 26f : 31f) + snap.OutlinerGroups.Count * 22f + 10f);
        _outlinerScroll.CustomMinimumSize = new Vector2(0, estH);
    }

    public void TickNews(double delta)
    {
        var world = _ctx.World;
        if (world is null) return;
        if (_snapshotHeldBack && !_modalObscured &&
            (!WorldRunningFast() || Time.GetTicksMsec() - _snapshotBuiltMsec >= FastWorldRebuildMsec))
            Refresh();
        _newsClock += double.IsFinite(delta) && delta > 0.0 ? delta : 0.0;

        if (!_messages.SameReader(world))
        {
            _messages.BindReader(world);
            _newsPacer.Reset();
            _newsSeenSeq = world.Chronicle.Entries.Count > 0 ? world.Chronicle.Entries[^1].Sequence : 0;
            _newsDisplayedSeq = -1;
            _newsDisplayedQueued = -1;
            if (_newsCard is not null) _newsCard.Visible = false;
        }

        // NewsFeed.Lines yields newest-first; ingest oldest->newest so chronological order stays intact.
        var entries = world.Chronicle.Entries;
        if (entries.Count > 0 && entries[^1].Sequence > _newsSeenSeq)
        {
            _newsBatchBuffer.Clear();
            foreach (var line in NewsFeed.Lines(world, _newsSeenSeq, 12))
                if (_messages.MayRead(line)) _newsBatchBuffer.Add(line);
            // A private entry also advances the source cursor. Otherwise the snapshot
            // asks for a live world read on every frame until the next public entry.
            _newsSeenSeq = entries[^1].Sequence;
            for (var i = _newsBatchBuffer.Count - 1; i >= 0; i--)
            {
                var line = _newsBatchBuffer[i];
                var involvesPlayer = ShellMessages.DirectlyInvolves(line, world.Player);
                var delivery = _messages.Headline(ShellMessages.ClassifyNewsKind(line.Kind), involvesPlayer);
                if (delivery.PauseClock) _messages.PauseFor(line);
                _messages.RecordLine(line, refresh: i == 0);
                if (delivery.ShowNewspaperCard)
                {
                    var urgent = delivery.PauseClock || delivery.Speed5SafetyPause || ShellNewsPacer.IsUrgentKind(line.Kind);
                    _newsPacer.Offer(line, delivery.PauseClock ? "Urgent dispatch" : "Dispatch",
                        ShellNewsPacer.ClassifyPriority(line, urgent, involvesPlayer, NewsFeed.Importance(line.Kind)), urgent);
                }
            }
        }
        // A chapter the chronicle has just closed is world news as well; the book keeps it whatever the preset.
        foreach (var chapter in _chapterWatch.Fresh(world)) _messages.AnnounceChapter(chapter, _newsPacer);
        StepNewsCardVisuals(delta);
    }

    private void StepNewsCardVisuals(double delta)
    {
        // Freeze dwell time on both live and snapshot-only ticks. News ingestion and the inbox stay live.
        var obscured = _placementActive || _modalObscured || (_ctx.IsAnyModalOpen?.Invoke() ?? false);
        if (obscured) { if (_newsCard is { Visible: true }) _newsCard.Visible = false; return; }
        var hovered = _profile?.TouchMode != true && _newsCard is { Visible: true } &&
                      _newsCard.GetViewport() is { } vp && _newsCard.GetGlobalRect().HasPoint(vp.GetMousePosition());
        var step = _newsPacer.Tick(delta, hovered, _ctx.IsPaused?.Invoke() ?? true);
        if (step.Current is null) { if (_newsCard is { Visible: true }) _newsCard.Visible = false; _newsDisplayedSeq = -1; return; }
        if (step.Changed || !_newsCard.Visible || _newsDisplayedSeq != step.Current.Sequence)
            PresentActiveNews(step.Current, playAudioCue: step.Changed);
        else
            SyncQueueLabel(step.QueuedCount);
        if (!step.Frozen)
        {
            _newsRuleClock += double.IsFinite(delta) && delta > 0.0 ? delta : 0.0;
            if (_newsRuleClock >= 0.10) { _newsRuleClock = 0.0; _newsTimerRule.QueueRedraw(); }
        }
    }

    private void PresentActiveNews(ShellNewsItem item, bool playAudioCue)
    {
        var world = _ctx.World;
        var line = item.Line;
        _newsDisplayedSeq = item.Sequence;

        var dateTxt = ShellMessageModalView.DispatchDate(world, line.Day);
        var reasonTxt = string.IsNullOrEmpty(item.ReasonKey) ? Loc.Get("Dispatch") : Loc.Get(item.ReasonKey);
        _newsKickerLabel.Text = reasonTxt;
        _newsDateLabel.Text = dateTxt;
        _newsDateLabel.Visible = dateTxt.Length > 0;

        // Split sentence into crisp headline + detail lead when possible
        var text = line.Text ?? "";
        _newsCard.AccessibilityName = $"{reasonTxt} {dateTxt}\n{text}";
        var splitAt = text.IndexOf(". ", StringComparison.Ordinal);
        if (splitAt > 12 && splitAt < text.Length - 6)
        {
            _newsHeadlineLabel.Text = text[..splitAt];
            _newsLeadLabel.Text = text[(splitAt + 2)..];
            _newsLeadLabel.Visible = true;
        }
        else
        {
            _newsHeadlineLabel.Text = text;
            _newsLeadLabel.Text = "";
            _newsLeadLabel.Visible = false;
        }

        _newsPrint.Present(DispatchPrintStyle.OriginalEra(world, line.Day));
        PaintNewsControls();
        SyncQueueLabel(_newsPacer.QueuedCount);
        UpdateNewsPinVisual(force: true);
        if (playAudioCue && _newsPacer.ShouldPlayNewsCue(_newsClock, item.Urgent))
            _ctx.PlayCue?.Invoke("shell_dispatch_seal");
        _newsCard.Visible = true;
        // Fit after setting the new text and lead visibility, including a longer translated headline.
        PlaceNewsCard();
        _newsTimerRule.QueueRedraw();
    }

    private void SyncQueueLabel(int queued)
    {
        if (_newsQueueLabel is null || _newsDisplayedQueued == queued) return;
        _newsDisplayedQueued = queued;
        _newsQueueLabel.Visible = queued > 0;
        if (queued > 0) _newsQueueLabel.Text = $"+{queued}";
        _newsCard.TooltipText = Ui.Tip(queued > 0
            ? $"{Loc.Format("shell.news_queued_fmt", queued)}\n{Loc.Get("shell.news_card_tip")}"
            : Loc.Get("shell.news_card_tip"));
    }

    private void UpdateNewsPinVisual(bool force = false)
    {
        var pinned = _newsPacer.IsPinned;
        if (!force && _newsDisplayedPinned == pinned) return;
        _newsDisplayedPinned = pinned;
        _newsPinIcon.Modulate = pinned ? NewsInk : NewsAccent;
        _newsPinText.Visible = pinned;
        _newsPinText.Text = Loc.Get("shell.pinned");
        if (!force) PlaceNewsCard();
        _newsTimerRule.QueueRedraw();
    }

    private void RouteTopic(string screen, int targetId)
    {
        if (screen == "Space") { _ctx.TogglePause?.Invoke(); return; }
        if (screen is "Wars" or "War") { _ctx.OpenWarLedger?.Invoke(); if (targetId >= 0) _ctx.ShowWarDetail?.Invoke(targetId); return; }
        if (screen == "Movements") { _ctx.OpenObservedMovement?.Invoke(targetId); return; }
        if (screen == "Defcon") { _ctx.OpenDefconOverview?.Invoke(); return; }
        if (screen == "Place") { _ctx.ShowCountryOnMap?.Invoke(targetId); return; }
        if (screen == "SovereignFinance") { _ctx.OpenSovereignFinance?.Invoke(); return; }
        if (screen == "GrandProjects") { _ctx.OpenGrandProjects?.Invoke(); return; }
        _ctx.OpenScreen?.Invoke(screen);
    }

    private static string RouteOfEntry(CampaignAlertRoute route) => route switch
    {
        CampaignAlertRoute.War or CampaignAlertRoute.Battle => "Wars",
        CampaignAlertRoute.Research => "Research",
        CampaignAlertRoute.Doctrine or CampaignAlertRoute.Army => "Military",
        CampaignAlertRoute.Defcon => "Defcon",
        CampaignAlertRoute.Decisions => "Decisions",
        CampaignAlertRoute.GrandProjects => "GrandProjects",
        _ => "State Affairs"
    };

    private static string ResolveAlertIcon(ShellAlertEntry item) => item.IsNextHint ? "icon_shell_crane" : RouteOfEntry(item.Route) switch
    {
        "Wars" => "icon_alert_battle", "SovereignFinance" => "icon_shell_warning", "Trade" => "icon_shell_nickel",
        "Production" => "icon_industry", "Research" => "icon_research", "Diplomacy" => "icon_shell_treaty",
        "Economy" or "GrandProjects" => "icon_shell_crane", _ => "icon_alert_event"
    };

    private static Color SeverityTint(ShellAlertSeverity sev, bool iconTint) => sev switch
    {
        ShellAlertSeverity.Critical => Ui.Colour(iconTint ? "shell.state.negative_text" : "shell.state.negative"),
        ShellAlertSeverity.Warning => Ui.Colour(iconTint ? "shell.state.warning_text" : "shell.state.warning"),
        _ => Ui.Colour(iconTint ? "shell.icon" : "shell.state.info")
    };
}
