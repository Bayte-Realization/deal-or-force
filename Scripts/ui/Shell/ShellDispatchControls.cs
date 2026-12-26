using System;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

internal sealed partial class ShellAlertColumnView
{
    internal const string FoldPreference = "dispatch_cards_folded";
    internal bool DispatchFolded { get; private set; } = PlayerSettings.Bool(FoldPreference, false);
    private Button _foldNews;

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
        _foldNews.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        _foldNews.AddThemeStyleboxOverride("normal",
            Ui.ChromeBox("shell.plate_bottom", .96f, "shell.brass_dim", .86f, cornerRadius: 2, borderWidth: 1, padX: 6, padY: 0));
        var hover = Ui.ChromeBox("shell.plate_hover", 1f, "shell.brass_hi", 1f,
            cornerRadius: 2, borderWidth: 1, padX: 6, padY: 0);
        _foldNews.AddThemeStyleboxOverride("hover", hover);
        _foldNews.AddThemeStyleboxOverride("pressed", hover);
        _foldNews.Pressed += () =>
        {
            _ctx.PlayCue?.Invoke("ui_select");
            SetDispatchFolded(true);
        };
        header.AddChild(_foldNews);
        RefreshFoldCaption();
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
        _foldNews.CustomMinimumSize = new Vector2(0, touch ? 44 : 32);
        _newsCloseBtn.CustomMinimumSize = touch ? new Vector2(40, 44) : new Vector2(30, 32);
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
