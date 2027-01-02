using DealOrForce.Platform;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

internal sealed partial class ShellTouchModeBarView
{
    private Button _guideToggle, _guideNext;
    private Control _outputNote;
    private static readonly string[] GuideTopics = { "mobile.guide.hold", "mobile.guide.roster", "mobile.guide.scroll",
        "mobile.guide.cancel", "mobile.guide.series", "mobile.guide.pause" };
    private bool _guidePinned, _guideMuted, _firstStep, _introduced, _guideLayoutDirty, _guideBelowXp;
    private int _guidePage;
    private Army _pausedMarch;
    private (TouchTapMode Mode, bool Sticky, int Count, bool Paused, bool Navigation, bool Choosing, bool Route, string Language) _guideState;

    private void BuildGuideControls()
    {
        _outputNote = _ctx.NavigationRoot.GetNodeOrNull<Control>("ShellOutputNote");
        _toastLabel.AddThemeConstantOverride("line_spacing", 0);
        _guideToggle = GuideButton("ShellTouchGuide", "?");
        _guideToggle.Pressed += () =>
        {
            _ctx.PlayCue?.Invoke("ui_select");
            // Closing a hint silences the automatic ones for this session.
            // Reopening with ? pins the help without changing the tap mode.
            _guideMuted = _toastPanel.Visible;
            _guidePinned = !_guideMuted;
            _firstStep = false;
            _toastRemaining = 0;
            _guidePage = 0;
            _toastLabel.LinesSkipped = 0;
            _guideLayoutDirty = true;
            RefreshGuide();
        };
        _guideNext = GuideButton("ShellTouchGuideNext", "›");
        _guideNext.Pressed += () =>
        {
            _ctx.PlayCue?.Invoke("ui_select");
            _guidePinned = true;
            _toastRemaining = 0;
            // Finish a long translation before advancing to the next topic.
            var nextLine = _toastLabel.LinesSkipped + System.Math.Max(1, _toastLabel.GetVisibleLineCount());
            if (nextLine < _toastLabel.GetLineCount())
                _toastLabel.LinesSkipped = nextLine;
            else
            {
                _toastLabel.LinesSkipped = 0;
                _guidePage = (_guidePage + 1) % (GuideTopics.Length + 1);
            }
            _guideLayoutDirty = true;
            RefreshGuide();
        };
    }

    private Button GuideButton(string name, string text)
    {
        var btn = new Button
        {
            Name = name, Text = text, Visible = false, ZIndex = 13,
            FocusMode = Control.FocusModeEnum.None, MouseFilter = Control.MouseFilterEnum.Stop,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        btn.AddThemeFontOverride("font", _ctx.Font("shell.sans"));
        btn.AddThemeFontSizeOverride("font_size", Ui.ChromeText(20));
        btn.AddThemeColorOverride("font_color", Ui.Colour("shell.brass_hi"));
        btn.AddThemeStyleboxOverride("normal", _ctx.BorderedBox("shell.plate_bottom", "shell.brass_dim", 1, 3, 2, 1, 2, 1));
        btn.AddThemeStyleboxOverride("hover", _ctx.BorderedBox("shell.plate_hover", "shell.brass_hi", 1, 3, 2, 1, 2, 1));
        btn.AddThemeStyleboxOverride("pressed", _ctx.BorderedBox("shell.well_top", "shell.brass_hi", 1, 3, 2, 1, 2, 1));
        _ctx.Root.AddChild(btn);
        return btn;
    }

    private bool GuideRowCovered(int count)
    {
        if (_outputNote?.IsVisibleInTree() == true) return true;
        if (!_guideBelowXp || !_ctx.NavigationRoot.Visible) return false;
        return count > 0 || _ctx.IsSidePanelOpen?.Invoke() == true;
    }

    private bool CanIntroduceGuide(TouchTapMode mode, int count, int day)
    {
        if (_guideMuted || _guidePinned) return false;
        if (_toastRemaining > 0) return false;
        if (mode != TouchTapMode.Select || count > 0) return false;
        return day < InterfaceSkin.Metric("shell.next_hint_days", 60f) && SettingsCatalog.Flag("ui_shell_next_hints");
    }

    private bool RefreshGuide()
    {
        var units = _ctx.GetSelectedArmies?.Invoke();
        var count = units?.Count ?? 0;
        var choosing = count > 0 && _ctx.IsChoosingArmies?.Invoke() == true;
        if (_lastProfile is not { TouchMode: true } || !_panel.IsVisibleInTree()
            || _observing || GuideRowCovered(count)
            || count > 0 && !choosing && _ctx.CanTouchMarch?.Invoke() == false)
        {
            if (_guideToggle.Visible || _toastPanel.Visible) HideToast();
            return false;
        }

        var mode = _lastMode ?? TouchTapMode.Select;
        if (!_introduced && CampaignDay() is int day)
        {
            _introduced = true;
            if (CanIntroduceGuide(mode, count, day))
            {
                _firstStep = true;
                _toastRemaining = 7.0;
                _guideLayoutDirty = true;
            }
        }

        // The adapter also returns to Select after a cancelled or rejected
        // target. Confirm a route only from an actual order under a live read.
        var paused = _ctx.IsPaused?.Invoke() == true;
        var single = paused && count == 1 && (_guidePinned || _toastRemaining > 0) ? units[0] : null;
        if (single is null || !ReferenceEquals(_pausedMarch, single)) _pausedMarch = null;
        if (single is not null && _ctx.CanReadCampaignLive?.Invoke() == true)
            _pausedMarch = single.DirectOrder && single.OrderProvinceId > 0 && !single.InBattle &&
                single.OrderProvinceId != single.ProvinceId ? single : null;
        var state = (mode, _lastSticky == true, count, paused,
            _ctx.NavigationRoot.Visible, choosing, _pausedMarch is not null, _lastLang);
        if (!_guideLayoutDirty && _guideState == state) return _toastPanel.Visible;
        if (_guideState.Mode != mode || _guideState.Choosing != choosing || _guideState.Count != count)
            _guidePage = 0;
        _guideState = state;
        _guideLayoutDirty = false;
        LayoutGuide();
        return _toastPanel.Visible;
    }

    private int? CampaignDay()
    {
        if (_ctx.HudSnapshot is { Version: > 0, PlayerId: >= 0 } snapshot)
            return snapshot.ElapsedDays;
        if (_ctx.CanReadCampaignLive?.Invoke() == true && _ctx.World is { Player: not null } world)
            return world.ElapsedDays;
        return null;
    }

    private string GuideText()
    {
        if (_preview) return Loc.Get("army.preview.aim") + "\n" + Loc.Get("army.preview.no_order");
        if (_guidePage > 0) return Loc.Get(GuideTopics[_guidePage - 1]);
        var (mode, sticky, count, _, _, choosing, _, _) = _guideState;
        if (choosing) return Loc.Get("mobile.guide.draft");
        return mode switch
        {
            TouchTapMode.Select => SelectionGuide(),
            TouchTapMode.Order when !sticky && count == 0 => Loc.Get("mobile.guide.no_army"),
            _ => ToastFor(mode, sticky)
        };
    }

    private string SelectionGuide()
    {
        var (mode, sticky, count, paused, _, _, route, _) = _guideState;
        if (route) return Loc.Get("mobile.guide.route");
        if (count > 0) return Loc.Format(paused ? "mobile.guide.selected.paused" : "mobile.guide.selected", count);
        return _firstStep ? Loc.Get("mobile.guide.first") : ToastFor(mode, sticky);
    }

    private void LayoutGuide()
    {
        var profile = _lastProfile;
        var xp = ShellXpStripView.ResolveStripRect(profile);
        var guide = TouchGuideLayout.Fit(profile, xp, _guideState.Navigation, _guidePinned);
        var show = _guidePinned || _toastRemaining > 0;
        _guideToggle.Text = show ? "×" : "?";
        _guideToggle.TooltipText = _guideToggle.AccessibilityName =
            Loc.Get(show ? "mobile.guide.close" : "mobile.guide.open");
        _guideNext.TooltipText = _guideNext.AccessibilityName = Loc.Get("mobile.guide.next");
        _guideToggle.Visible = true;
        _guideNext.Visible = _guidePinned;
        _toastPanel.Visible = show;
        ShellContext.PlaceRect(_guideToggle, guide.Toggle);
        if (!show) return;

        var message = GuideText();
        if (guide.Hint.H < TouchGuideLayout.ButtonSize) message = message.Replace('\n', ' ');
        var font = _toastLabel.GetThemeFont("font");
        var size = Ui.ChromeText(profile.Compact ? 13 : 14);
        bool Fits() => font.GetMultilineStringSize(message, HorizontalAlignment.Center,
            System.Math.Max(1, guide.Hint.W - 12), size).Y <= guide.Hint.H - 2;
        while (size > 11 && !Fits())
            size--;
        if (!_guidePinned && !Fits())
        {
            // Even an automatic hint can be pinned at its next line.
            guide = TouchGuideLayout.Fit(profile, xp, _guideState.Navigation, true);
            _guideNext.Visible = true;
        }
        ShellContext.PlaceRect(_guideNext, guide.Next);
        // A clipped, wrapping Label reports 1 px of minimum height. Reserve
        // the actual inner row, including when switching to the army header.
        _toastLabel.CustomMinimumSize = new Vector2(0, guide.Hint.H - 2f);
        _toastLabel.MaxLinesVisible = guide.Hint.H < TouchGuideLayout.ButtonSize ? 1 : 2;
        _toastLabel.AddThemeFontSizeOverride("font_size", size);
        if (_toastLabel.Text != message)
        {
            _toastLabel.LinesSkipped = 0;
            _toastLabel.Text = message;
        }
        _toastPanel.Modulate = Colors.White;
        // Keep the text beside the controls. On a wide phone the available
        // gap can be several times as long as a short route confirmation.
        var inkWidth = font.GetMultilineStringSize(message, HorizontalAlignment.Left, -1, size).X;
        var width = System.Math.Min(guide.Hint.W, System.Math.Max(184f, Mathf.Ceil(inkWidth) + 32f));
        _toastLabel.AutowrapMode = inkWidth > width - 12f
            ? TextServer.AutowrapMode.WordSmart : TextServer.AutowrapMode.Off;
        ShellContext.PlaceRect(_toastPanel, guide.Hint with { X = guide.Hint.Right - width, W = width });
    }
}
