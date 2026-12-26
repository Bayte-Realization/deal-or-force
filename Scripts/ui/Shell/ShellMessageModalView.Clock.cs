using System;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

internal sealed partial class ShellMessageModalView
{
    private Campaign _readerWorld;
    private int _readerId;
    private bool _readerWatching;
    private NewsFeed.Line _clockStop;
    private ShellMessageEvent _stopEvent;
    private ScrollContainer _dispatchScroll;
    private PanelContainer _stopCard;
    private Button _causeLink;
    private Label _stopTag, _presetCaption;
    private bool _touchDispatch;
    private ShellLayoutProfile _journalProfile;
    private Control _pinnedHeadline;

    internal event Action ClockStopped;

    internal static string DispatchDate(Campaign world, int day)
    {
        if (world is null) return "";
        var today = world.Date;
        var offset = (int)Math.Clamp((long)day - world.ElapsedDays, -3650000L, 3650000L);
        var date = new HistoricalDate(today.Year, today.Month, today.Day).AddDays(offset);
        return new GameDate(date.Year, date.Month, date.Day).Display(world.Calendar);
    }

    internal void ReservePinnedHeadline(Control headline)
    {
        if (headline is null && _pinnedHeadline is null) return;
        _pinnedHeadline = headline;
        if (IsVisible && _journalProfile is not null) Layout(_journalProfile);
    }

    // A seat change can reuse the same campaign. NewsFeed also delivers
    // some private results to their actor, so never reuse that reader's rows.
    internal bool SameReader(Campaign world)
    {
        if (world is null || !ReferenceEquals(world, _readerWorld) ||
            _readerWatching != (_ctx.IsObserverMode?.Invoke() == true)) return false;
        if (_readerWatching) return true;
        return _ctx.CanReadCampaignLive?.Invoke() == true
            ? _readerId == (world.Player?.Id ?? -1)
            : _ctx.HudSnapshot is { Version: > 0 } hud && hud.PlayerId == _readerId;
    }

    internal void BindReader(Campaign world)
    {
        Close();
        EndReader();
        _readerWorld = world;
        _readerId = world.Player?.Id ?? -1;
        _readerWatching = _ctx.IsObserverMode?.Invoke() == true;
    }

    internal void EndReader()
    {
        _readerWorld = null;
        _chapterWorld = null;
        _chapterTexts = Array.Empty<CampaignChronicle.ChapterText>();
        _clockStop = null;
        _pinnedHeadline = null;
        _stopCard = null;
        _stopTag = null;
        _recentNews.Clear();
        _pinnedSeqs.Clear();
        _hasChromeSig = false;
    }

    // The local observer switch can precede the simulation's next snapshot.
    internal bool MayRead(NewsFeed.Line line) =>
        !_readerWatching || _readerWorld.ObserverMode || !CovertOperations.TellsActor(line.Kind);

    internal string WarReasonKey => !_readerWatching && _clockStop?.TargetId == _readerId
        ? "clock.dispatch.defending"
        : !_readerWatching && _clockStop?.ActorId == _readerId ? "clock.dispatch.attacking" : "clock.dispatch.war";

    internal void PauseFor(NewsFeed.Line line)
    {
        if (_ctx.IsPaused?.Invoke() != false) return;
        _ctx.TogglePause?.Invoke();
        // A manual pause and a client denied control by the host have no automatic cause.
        if (_ctx.IsPaused?.Invoke() != true || !SameReader(_ctx.World)) return;
        _clockStop = line;
        _stopEvent = ShellMessages.ClassifyNewsKind(line.Kind);
        ClockStopped?.Invoke();
    }

    internal ShellMessageEvent? ClockCause(bool paused)
    {
        if (_clockStop is null) return null;
        if (paused && SameReader(_ctx.World)) return _stopEvent;
        _clockStop = null;
        if (_causeLink is not null)
        {
            _causeLink.Visible = false;
            _headerTitle.Text = Loc.Get("shell.ws.modal.title");
        }
        if (_stopTag is not null && GodotObject.IsInstanceValid(_stopTag))
        {
            _stopTag.Name = "ShellDispatchCategory";
            _stopTag.Text = Loc.Get(ResolveCategoryVisual(_stopEvent).LabelKey);
        }
        _stopTag = null;
        _stopCard = null;
        return null;
    }

    private void TrimOldDispatches()
    {
        if (_recentNews.Count <= 24) return;
        // Keep deliberate pins and the current cause ahead of ordinary
        // history. A burst of headlines must not push either out of reach.
        var old = _recentNews.FindLastIndex(l => !_pinnedSeqs.Contains(l.Sequence) && l != _clockStop);
        if (old > 0) _recentNews.RemoveAt(old);
    }

    private void ListDispatches(Campaign world)
    {
        foreach (var line in _recentNews)
            if (_pinnedSeqs.Contains(line.Sequence)) AddDispatchRow(world, line, true);
        if (_clockStop is { } stop && !_pinnedSeqs.Contains(stop.Sequence))
            AddDispatchRow(world, stop, false);
        foreach (var line in _recentNews)
            if (line != _clockStop && !_pinnedSeqs.Contains(line.Sequence)) AddDispatchRow(world, line, false);
    }

    private void BindStopCard(NewsFeed.Line line, PanelContainer card, Label category)
    {
        if (line != _clockStop) return;
        _stopCard = card;
        _stopTag = category;
        category.Name = "ShellDispatchStopped";
        category.Text = Loc.Get("clock.dispatch.auto");
    }

    private void BuildCauseLink(HBoxContainer row)
    {
        _causeLink = new Button
        {
            Name = "ShellClockCause", Visible = false, FocusMode = Control.FocusModeEnum.None,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        _causeLink.AddThemeFontOverride("font", _ctx.Font("shell.serif_semibold"));
        _causeLink.AddThemeFontSizeOverride("font_size", Ui.ChromeText(14));
        _causeLink.AddThemeColorOverride("font_color", Ui.Colour("shell.pause_amber"));
        _causeLink.AddThemeStyleboxOverride("normal", _presetNormal);
        _causeLink.AddThemeStyleboxOverride("hover", _presetHover);
        _causeLink.AddThemeStyleboxOverride("pressed", _presetActive);
        _causeLink.Pressed += () =>
        {
            if (_stopCard is null || !_stopCard.IsVisibleInTree()) return;
            _ctx.PlayCue?.Invoke("ui_select");
            _dispatchScroll.ScrollVertical += Mathf.RoundToInt(_stopCard.GlobalPosition.Y - _dispatchScroll.GlobalPosition.Y);
        };
        row.AddChild(_causeLink);
    }

    private void RefreshCauseLink()
    {
        _causeLink.Visible = _clockStop is not null && _activeTab == 0;
        _causeLink.Text = _causeLink.AccessibilityName = Loc.Get("clock.dispatch.cause");
        RefreshPauseExample(_ctx.GetSpeed?.Invoke() ?? 1);
    }

    // At top speed the dispatch preset also pauses for a direct declaration.
    // Show one concrete consequence, using the same rule as the clock.
    internal void RefreshPauseExample(int speed)
    {
        if (!IsVisible) return;
        if (!_touchDispatch || !Loc.IsTranslated("clock.dispatch.any"))
        {
            _presetCaption.Text = Loc.Get("Message preset:");
            return;
        }
        var preset = CurrentPreset;
        bool Stops(bool ours) => ShellMessages.Resolve(preset, ShellMessageEvent.WarDeclared, ours, speed).PauseClock;
        _presetCaption.Text = Loc.Get(Stops(false) ? "clock.dispatch.any"
            : !_readerWatching && Stops(true) ? "clock.dispatch.ours" : "clock.dispatch.none");
        _presetCaption.AddThemeFontSizeOverride("font_size", Ui.ChromeText(13));
    }

    private void LayoutDispatchTargets(bool touch, float width)
    {
        _touchDispatch = touch;
        var narrow = touch && width < 380f;
        _hasChromeSig = false;
        _headerTitle.AddThemeFontSizeOverride("font_size", narrow ? Ui.ChromeText(14) : Ui.Text(15));
        _causeLink.CustomMinimumSize = new Vector2(0, touch ? 44 : 30);
        _causeLink.AddThemeFontSizeOverride("font_size", Ui.ChromeText(narrow ? 13 : 14));
        foreach (var tab in _tabButtons)
        {
            tab.CustomMinimumSize = new Vector2(0, touch ? 44 : 28);
            tab.AddThemeFontSizeOverride("font_size", touch ? Ui.ChromeText(narrow ? 13 : 15) : Ui.Text(13));
        }
        foreach (var card in _presetCards.Values)
        {
            card.Button.CustomMinimumSize = new Vector2(0, touch ? 56 : 44);
            card.TitleLabel.AddThemeFontSizeOverride("font_size", touch ? Ui.ChromeText(narrow ? 14 : 15) : Ui.Text(12));
            card.PillLabel.AddThemeFontSizeOverride("font_size", touch ? Ui.ChromeText(narrow ? 11 : 13) : Ui.Text(10));
        }
    }
}
