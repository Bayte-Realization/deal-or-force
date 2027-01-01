using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

/// <summary>
/// Headlines that come up as they happen (HeadlinePopups): a card under the top bar with the
/// country's flag, the sentence, why it concerns the player, and a button that shows the place.
///
/// Never a dialog: nothing stops, nothing must be answered. A card stays nine seconds, longer
/// while the mouse is on it, and the queue (HeadlineQueue) decides how often a new one may come.
/// </summary>
public partial class DealOrForceGame
{
    private const double HeadlineFadeSeconds = 0.6;

    private VBoxContainer _headlineStack;
    private readonly HeadlineQueue _headlineQueue = new();
    private readonly ShellNewsPacer _headlinePacer = new();
    private readonly List<(PanelContainer Card, double Age)> _headlineCards = new();
    private long _headlineSeen = -1;
    private Campaign _headlineWorld;
    private double _headlineClock;

    private BoxContainer _classicDispatchBar;
    private Button _classicDispatchToggle, _classicNewsArchive;
    private (bool Folded, int Count, string Language) _classicDispatchStamp;
    private int _headlineSeat = -1;
    private bool _headlineWatching;

    private bool DispatchCardsFolded => _shell?.Alerts.DispatchFolded == true;

    private void BuildClassicDispatchBar()
    {
        _classicDispatchBar = new BoxContainer
        {
            Name = "ClassicDispatchBar", Visible = false, Alignment = BoxContainer.AlignmentMode.Center,
            MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ShrinkCenter
        };
        _classicDispatchBar.AddThemeConstantOverride("separation", 4);
        _headlineStack.AddChild(_classicDispatchBar);
        var height = IsTouchPrimaryUi ? 48 : 34;
        _classicDispatchToggle = ActionButton("", ToggleClassicDispatch, 0, height);
        _classicDispatchToggle.Name = "ClassicDispatchToggle";
        _classicNewsArchive = ActionButton("", OpenClassicDispatches, 0, height);
        _classicNewsArchive.Name = "ClassicDispatchArchive";
        foreach (var button in new[] { _classicDispatchToggle, _classicNewsArchive })
        {
            StyleHudButton(button, false);
            button.FocusMode = FocusModeEnum.All;
            button.AddThemeFontSizeOverride("font_size", Ui.Text(IsTouchPrimaryUi ? 16 : 14));
            _classicDispatchBar.AddChild(button);
        }
        _classicDispatchStamp = default;
    }

    private void OpenClassicDispatches()
    {
        if (_shell is null || IsNewShellActive || _campaign is null || !_campaign.TryEnterRead(50, true)) return;
        try
        {
            _shell.Alerts.CollectClassicDispatches(_campaign);
            _shell.Messages.Layout(_shell.CurrentProfile());
            _shell.Messages.ToggleUnder(_hudLayer);
        }
        finally { _campaign.ExitRead(); }
    }

    // Both keyboard Escape and the phone's Back arrive here as Escape.
    private bool CloseClassicDispatchArchive()
    {
        if (IsNewShellActive || !CampaignHudActive || _shell?.Messages.IsVisible != true) return false;
        if (IsEscapeBlockedBySystemModal() || EvaluateAnyShellModalOpen()) return false;
        _shell.Messages.Close();
        return true;
    }

    private void ToggleClassicDispatch()
    {
        if (_shell is null) return;
        var folded = !DispatchCardsFolded;
        _shell.Alerts.SetDispatchFolded(folded);
        if (folded)
        {
            _teletypeTween?.Kill();
            _teletypeTween = null;
            HideTeletype();
        }
        SyncClassicDispatchBar(folded);
    }

    private void SyncClassicDispatchBar(bool folded)
    {
        if (_classicDispatchBar is null) return;
        _classicDispatchBar.Visible = folded || _headlineCards.Count > 0;
        var count = _shell?.Messages.DispatchCount ?? 0;
        var stamp = (folded, count, Loc.Language);
        if (_classicDispatchStamp != stamp)
        {
            _classicDispatchStamp = stamp;
            _classicDispatchToggle.Text = _classicDispatchToggle.AccessibilityName =
                Loc.Get(folded ? "dispatch.inbox.show" : "dispatch.inbox.hide.name");
            _classicDispatchToggle.TooltipText = Ui.Tip(Loc.Get(folded ? "dispatch.inbox.show.tip" : "dispatch.inbox.hide.tip"));
            _classicNewsArchive.Text = Loc.Format("dispatch.inbox.archive", count);
            _classicNewsArchive.AccessibilityName = Loc.Format("dispatch.inbox.archive.name", count);
        }
        for (int i = 0; i < _headlineCards.Count; i++)
        {
            var card = _headlineCards[i].Card;
            if (IsInstanceValid(card) && card.Visible == folded) card.Visible = !folded;
        }
        PlaceClassicHeadlines(folded);
    }

    // On a two-line resource plate the centre of the first row is free. On
    // a wide one-line plate two short buttons can often fit after Brief.
    // Only dock there if both targets really fit the current skin and text.
    private void PlaceClassicHeadlines(bool folded)
    {
        var header = _hudTopPanel?.GetRect() ?? default;
        var center = _hudLayer.Size.X * .5f;
        var top = Math.Max(Ui.Metric("headline.top", 142f), header.End.Y + 6f);
        var vertical = false;
        if (folded && _hudDatePlate is not null && _hudIdentityBox is not null && _hudStatRow is not null)
        {
            var origin = _hudLayer.GlobalPosition;
            var left = (_hudSecondRow ? _hudIdentityBox.GetGlobalRect().End.X
                : _hudFiguresButton?.GetGlobalRect().End.X ?? _hudStatRow.GetGlobalRect().End.X) - origin.X;
            var right = Math.Min(header.End.X, _hudDatePlate.Position.X);
            var bottom = _hudSecondRow ? _hudStatRow.GetGlobalRect().Position.Y - origin.Y : header.End.Y;
            var first = _classicDispatchToggle.GetCombinedMinimumSize();
            var second = _classicNewsArchive.GetCombinedMinimumSize();
            var width = _hudSecondRow ? first.X + second.X + 4f : Math.Max(first.X, second.X);
            var height = _hudSecondRow ? Math.Max(first.Y, second.Y) : first.Y + second.Y + 4f;
            if (right - left >= width + 6f && bottom - header.Position.Y >= height + 2f)
            {
                vertical = !_hudSecondRow;
                center = (left + right) * .5f;
                top = (header.Position.Y + bottom - height) * .5f;
            }
            else top = header.End.Y + 2f;
        }
        if (_classicDispatchBar.Vertical != vertical) _classicDispatchBar.Vertical = vertical;
        var offset = center - _hudLayer.Size.X * .5f;
        var half = Ui.Metric("headline.width", 480f) * .5f;
        if (Math.Abs(_headlineStack.OffsetLeft - (offset - half)) > .5f)
        {
            _headlineStack.OffsetLeft = offset - half;
            _headlineStack.OffsetRight = offset + half;
        }
        if (Math.Abs(_headlineStack.OffsetTop - top) > .5f) _headlineStack.OffsetTop = top;
    }

    private void KeepHeadlinePopups(double delta)
    {
        if (_campaign is null || _hudLayer is not { Visible: true }) return;
        if (IsNewShellActive)
        {
            if (_headlineStack is not null && IsInstanceValid(_headlineStack)) _headlineStack.Visible = false;
            return;
        }
        if (!_newShellBuilt) BuildNewShell();
        _shell?.Alerts.CollectClassicDispatches(_campaign);
        _shell?.Messages.RetryDispatchRefresh();
        if (IsAnyShellModalOpen() || TouchDossierOpen() || _classicOrdersActive)
        {
            if (_headlineStack is not null && IsInstanceValid(_headlineStack)) _headlineStack.Visible = false;
            return;
        }
        if (_headlineStack is null || !IsInstanceValid(_headlineStack)) BuildHeadlineStack();
        _headlineStack.Visible = true;

        // A loaded or new campaign starts with what is already history, not with a backlog of it.
        var seat = _campaign.Player?.Id ?? -1;
        var watching = _observerMode || _campaign.ObserverMode;
        if (!ReferenceEquals(_headlineWorld, _campaign) || _headlineSeat != seat || _headlineWatching != watching)
        {
            _headlineWorld = _campaign;
            _headlineSeat = seat;
            _headlineWatching = watching;
            _headlineQueue.Clear();
            _headlinePacer.Reset();
            _headlineSeen = _campaign.Chronicle.Entries.Count > 0 ? _campaign.Chronicle.Entries[^1].Sequence : 0;
            foreach (var (card, _) in _headlineCards)
            {
                if (!IsInstanceValid(card)) continue;
                card.Visible = false;
                card.QueueFree();
            }
            _headlineCards.Clear();
        }

        if (DispatchCardsFolded)
        {
            SyncClassicDispatchBar(true);
            return;
        }
        _headlineClock += delta;
        var mode = SettingsCatalog.Chosen(HeadlinePopups.Setting);
        var newest = _headlineSeen;
        foreach (var line in NewsFeed.Lines(_campaign, _headlineSeen, 40))
        {
            if (line.Sequence > newest) newest = line.Sequence;
            if (_shell?.Messages.MayRead(line) == false) continue;
            var tie = HeadlinePopups.TieOf(_campaign, line);
            var importance = NewsFeed.Importance(line.Kind);
            if (!HeadlinePopups.Worth(mode, importance, tie,
                    tie == HeadlineTie.World && HeadlinePopups.InvolvesGreatPower(_campaign, line))) continue;
            _headlineQueue.Offer(line, tie, importance);
        }
        _headlineSeen = newest;
        if (!InterfaceInteractionGuard.PressIn(_headlineStack)) AdvanceHeadlineCards(delta);
        SyncClassicDispatchBar(false);
    }

    private void AdvanceHeadlineCards(double delta)
    {
        var mouse = GetViewport().GetMousePosition();
        var anyHovered = false;
        for (var i = 0; i < _headlineCards.Count; i++)
        {
            var c = _headlineCards[i].Card;
            if (IsInstanceValid(c) && c.GetGlobalRect().HasPoint(mouse)) { anyHovered = true; break; }
        }
        _headlinePacer.Tick(delta, anyHovered, paused: false);

        var maxVisible = Math.Clamp((int)MathF.Round(InterfaceSkin.Metric("shell.news_max_visible", 2f)), 1, 3);
        var canAdvance = _headlineCards.Count == 0 ||
                         (!anyHovered && (_headlinePacer.Active is null || _headlinePacer.Active.Age >= ShellNewsPacer.MinDwellSec));
        if (canAdvance && _headlineQueue.Next(_headlineClock, _headlineCards.Count, maxVisible) is { } next)
        {
            var urgent = ShellNewsPacer.IsUrgentKind(next.Line.Kind) || next.Tie == HeadlineTie.Own && next.Importance >= 3;
            var prio = ShellNewsPacer.ClassifyPriority(next.Line, urgent, next.Tie != HeadlineTie.World, next.Importance);
            _headlinePacer.Offer(next.Line, HeadlinePopups.Reason(next.Tie, ""), prio, urgent);
            ShowHeadline(next);
        }

        var lifeSec = Math.Max(ShellNewsPacer.MinDwellSec, ShellNewsPacer.LifetimeSec);
        for (var index = _headlineCards.Count - 1; index >= 0; index--)
        {
            var (card, age) = _headlineCards[index];
            if (!IsInstanceValid(card)) { _headlineCards.RemoveAt(index); continue; }
            // Read while the mouse is on it: it waits.
            if (!card.GetGlobalRect().HasPoint(mouse)) age += delta;
            _headlineCards[index] = (card, age);
            var left = lifeSec - age;
            card.Modulate = card.Modulate with { A = Mathf.Clamp((float)(left / HeadlineFadeSeconds), 0f, 1f) };
            if (left > 0) continue;
            card.QueueFree();
            _headlineCards.RemoveAt(index);
        }
    }

    private void BuildHeadlineStack()
    {
        _headlineStack = new VBoxContainer { Name = "HeadlinePopups", MouseFilter = MouseFilterEnum.Ignore };
        _headlineStack.AddThemeConstantOverride("separation", 6);
        _headlineStack.SetAnchorsAndOffsetsPreset(LayoutPreset.CenterTop);
        var width = Ui.Metric("headline.width", 480f);
        _headlineStack.OffsetLeft = -width / 2f;
        _headlineStack.OffsetRight = width / 2f;
        _headlineStack.OffsetTop = Ui.Metric("headline.top", 142f);
        _hudLayer.AddChild(_headlineStack);
        BuildClassicDispatchBar();
    }

    private void ShowHeadline(HeadlineQueue.Card next)
    {
        var line = next.Line;
        // The flag of the country the headline is about for this player (HeadlinePopups.Judge).
        var subject = HeadlinePopups.Judge(_campaign, line).Through;

        var card = new PanelContainer { Name = "Headline", MouseFilter = MouseFilterEnum.Stop };
        card.AddThemeStyleboxOverride("panel", ShellPanelStyle());
        var print = new DispatchPrintView(card);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 10);
        card.AddChild(row);
        if (subject is not null) row.AddChild(FlagBadge(subject.Tag, 34, subject.DisplayName));
        var text = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        text.AddThemeConstantOverride("separation", 2);
        row.AddChild(text);
        var reason = HeadlineReason(next.Tie, subject);
        text.AddChild(reason);
        var current = DispatchText.Present(_campaign, line);
        var sentence = next.Count > 1
            ? Simulation.Loc.Format("{0} (and {1} more like it)", current, next.Count - 1)
            : current;
        var headline = Title(sentence, 14, Ui.Colour("text.bright"));
        headline.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        text.AddChild(headline);
        print.Include(reason, next.Tie is HeadlineTie.Enemy or HeadlineTie.Ally or HeadlineTie.Neighbour
            ? DispatchPrintView.Type.Relationship : DispatchPrintView.Type.Accent);
        // The classic stack is sized by each sentence. A rewrap would move the
        // Show and close buttons on every card below it while the player reads.
        print.Include(headline, DispatchPrintView.Type.Ink);
        print.Present(DispatchPrintStyle.OriginalEra(_campaign, line.Day));
        _headlinePrints.Add(print);
        card.TreeExiting += () => _headlinePrints.Remove(print);
        var buttons = new VBoxContainer();
        buttons.AddThemeConstantOverride("separation", 4);
        row.AddChild(buttons);
        var locations = new VBoxContainer { Name = "HeadlinePlaces", Visible = false };
        text.AddChild(locations);
        if (DealPlaceLinks.Fill(locations, _campaign, line, FocusDealProvinceOnMap) == false && subject is not null)
        {
            var place = subject;
            buttons.AddChild(ActionButton("Show", () =>
            {
                FocusNationCapital(place, 9f);
                card.QueueFree();
            }, 64, 26));
        }
        buttons.AddChild(ActionButton("×", () => card.QueueFree(), 64, 26));
        _headlineStack.AddChild(card);
        _headlineCards.Add((card, 0d));
    }

    private static Label HeadlineReason(HeadlineTie tie, Nation subject) =>
        Title(HeadlinePopups.Reason(tie, subject?.DisplayName ?? ""), 11, Ui.Colour(tie switch
        {
            HeadlineTie.Own => "text.accent",
            HeadlineTie.Enemy => "state.negative",
            HeadlineTie.Ally => "state.positive",
            HeadlineTie.Neighbour => "state.warning",
            _ => "text.caption"
        }));
}
