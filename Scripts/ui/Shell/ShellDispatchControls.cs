using System;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

internal sealed partial class ShellAlertColumnView
{
    internal const string FoldPreference = "dispatch_cards_folded";
    private const int DispatchGap = 4;
    internal bool DispatchFolded { get; private set; } = PlayerSettings.Bool(FoldPreference, false);
    private Button _foldNews;
    private (Color Ink, Color Accent)? _dispatchColours;

    internal void SetDispatchFolded(bool folded)
    {
        if (DispatchFolded == folded) return;
        DispatchFolded = folded;
        PlayerSettings.Set(FoldPreference, folded);
        // Keep the pacer's current story, queue and pin. The journal and any
        // policy that stops the clock continue to receive dispatches.
        if (folded)
        {
            _newsCard.Visible = false;
            _messages.ReservePinnedHeadline(null);
        }
        ApplyBriefingLayout();
        RefreshArchiveCount();
        FitSheetBounds();
        _hasSnapHash = _hasPreSnapHash = false;
    }

    private void AddNewspaperFold(HBoxContainer header)
    {
        _foldNews = MakeRowButton("ShellHideDispatch", 32);
        _foldNews.FocusMode = Control.FocusModeEnum.All;
        _foldNews.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        _foldNews.AddThemeFontOverride("font", PresentationFonts.For("shell.serif_semibold"));
        _foldNews.AddThemeFontSizeOverride("font_size", Ui.Text(13));
        _foldNews.Pressed += () =>
        {
            _ctx.PlayCue?.Invoke("ui_select");
            SetDispatchFolded(true);
        };
        header.AddChild(_foldNews);
        RefreshFoldCaption();
    }

    private void PaintDispatchButtons()
    {
        var ink = NewsInk;
        var accent = NewsAccent;
        if (_dispatchColours == (ink, accent)) return;
        _dispatchColours = (ink, accent);
        var tag = DispatchTint(accent, .14f);
        tag.SetCornerRadiusAll(8);
        _newsQueueLabel.AddThemeStyleboxOverride("normal", tag);
        _newsDateLabel.AddThemeColorOverride("font_color", ink with { A = .8f });
        foreach (var key in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_focus_color" })
            _foldNews.AddThemeColorOverride(key, ink);
        var normal = DispatchTint(ink, .06f);
        normal.BorderColor = ink with { A = .22f };
        normal.SetBorderWidthAll(1);
        _foldNews.AddThemeStyleboxOverride("normal", normal);
        var hover = DispatchTint(accent, .18f);
        _foldNews.AddThemeStyleboxOverride("hover", hover);
        _foldNews.AddThemeStyleboxOverride("pressed", hover);
        _newsCloseBtn.AddThemeStyleboxOverride("hover", hover);
        _newsCloseBtn.AddThemeStyleboxOverride("pressed", hover);
    }

    private static StyleBoxFlat DispatchTint(Color colour, float opacity)
    {
        var box = new StyleBoxFlat
        {
            BgColor = colour with { A = opacity }, ContentMarginLeft = 6, ContentMarginRight = 6,
            ContentMarginTop = 0, ContentMarginBottom = 0
        };
        box.SetCornerRadiusAll(4);
        return box;
    }

    private void RefreshFoldCaption()
    {
        if (_foldNews is null) return;
        _foldNews.Text = Loc.Get("dispatch.inbox.hide");
        _foldNews.AccessibilityName = Loc.Get("dispatch.inbox.hide.name");
        _foldNews.TooltipText = Ui.Tip(Loc.Get("dispatch.inbox.hide.tip"));
    }

    private void FitClippingHeader(bool touch)
    {
        _foldNews.CustomMinimumSize = touch ? new Vector2(44, 44) : new Vector2(0, 32);
        _newsCloseBtn.CustomMinimumSize = touch ? new Vector2(44, 44) : new Vector2(32, 32);
        if (_newsCloseBtn.GetChildCount() > 0 && _newsCloseBtn.GetChild(0) is TextureRect ico)
        {
            var inset = touch ? 10f : 7f;
            ico.OffsetLeft = inset;
            ico.OffsetRight = -inset;
            ico.OffsetTop = inset;
            ico.OffsetBottom = -inset;
        }
        _newsPinIcon.CustomMinimumSize = touch ? new Vector2(18, 18) : new Vector2(16, 16);
    }

    private void FitDispatchCaption(float width)
    {
        static float TextWidth(Label label) => MathF.Ceiling(label.GetThemeFont("font")
            .GetStringSize(label.Text, fontSize: label.GetThemeFontSize("font_size")).X) + 2;

        // Keep space for a queued item so a new arrival cannot shift the headline.
        var actions = _foldNews.GetCombinedMinimumSize().X + _newsCloseBtn.CustomMinimumSize.X +
            _newsPinIcon.CustomMinimumSize.X + Math.Max(32f, _newsQueueLabel.GetCombinedMinimumSize().X);
        var available = width - _newsCard.GetThemeStylebox("panel").GetMinimumSize().X - actions - 4 * DispatchGap;
        var title = TextWidth(_newsKickerLabel);
        var date = TextWidth(_newsDateLabel);
        var stacked = _newsPacer.IsPinned || title + date + 10 > available;
        if (date > available)
        {
            var size = _newsDateLabel.GetThemeFontSize("font_size");
            _newsDateLabel.AddThemeFontSizeOverride("font_size", Math.Max(Ui.ChromeText(12), (int)(size * available / date)));
        }
        _newsCaption.Vertical = stacked;
        _newsCaption.AddThemeConstantOverride("separation", stacked ? 0 : 10);
        _newsKickerLabel.SizeFlagsHorizontal = stacked ? Control.SizeFlags.ExpandFill : Control.SizeFlags.Fill;
        _newsKickerLabel.CustomMinimumSize = new Vector2(stacked ? 0 : title, 0);
        _newsDateLabel.HorizontalAlignment = HorizontalAlignment.Left;
    }

    // Classic has its own headline timing. Feed the same archive without
    // delivering an Atlas card or applying a second pause policy.
    internal void CollectClassicDispatches(Campaign world)
    {
        EnsureNewsReader(world);
        CollectDispatches(world, classic: true);
        RefreshArchiveCount();
    }

    private void EnsureNewsReader(Campaign world)
    {
        if (_messages.SameReader(world)) return;
        _messages.BindReader(world);
        _newsPacer.Reset();
        _newsSeenSeq = world.Chronicle.Entries.Count > 0 ? world.Chronicle.Entries[^1].Sequence : 0;
        _newsDisplayedSeq = -1;
        _newsDisplayedQueued = -1;
        _newsCard.Visible = false;
    }

    private void CollectDispatches(Campaign world, bool classic)
    {
        var entries = world.Chronicle.Entries;
        if (entries.Count == 0 || entries[^1].Sequence <= _newsSeenSeq) return;
        _newsBatchBuffer.Clear();
        foreach (var line in NewsFeed.Lines(world, _newsSeenSeq, classic ? 24 : 12))
            if (_messages.MayRead(line)) _newsBatchBuffer.Add(line);
        // Advance over private entries without disclosing their presence.
        _newsSeenSeq = entries[^1].Sequence;
        for (int i = _newsBatchBuffer.Count - 1; i >= 0; --i)
        {
            var line = _newsBatchBuffer[i];
            if (classic) _messages.RecordLine(line, refresh: i == 0);
            else DeliverDispatch(world, line, refresh: i == 0);
        }
    }

    private void DeliverDispatch(Campaign world, NewsFeed.Line line, bool refresh)
    {
        var involvesPlayer = ShellMessages.DirectlyInvolves(line, world.Player);
        var delivery = _messages.Headline(ShellMessages.ClassifyNewsKind(line.Kind), involvesPlayer);
        if (delivery.PauseClock) _messages.PauseFor(line);
        _messages.RecordLine(line, refresh);
        if (!delivery.ShowNewspaperCard) return;
        var urgent = delivery.PauseClock || delivery.Speed5SafetyPause || ShellNewsPacer.IsUrgentKind(line.Kind);
        _newsPacer.Offer(line, delivery.PauseClock ? "Urgent dispatch" : "Dispatch",
            ShellNewsPacer.ClassifyPriority(line, urgent, involvesPlayer, NewsFeed.Importance(line.Kind)), urgent);
    }
}
