using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

internal sealed partial class ShellDatePlateView
{
    private Label _clockCue;
    private bool _clockCueDirty = true, _pickedSpeedWhilePaused;
    private ShellMessageEvent? _lastClockCause;
    private Campaign _clockWorld;
    private readonly CampaignClockRate _clockRate = new();
    private double? _shownRate;

    private (int Year, int Month, bool TwoDigits, string Language)? _clockMeasure;

    private void LayoutClockLine(bool touch, bool compact)
    {
        _clockMeasure = null;
        _weekdayLabel.Visible = !compact && !touch;
        if (touch) LayoutTouchClockLine();
        else LayoutDesktopClockLine(compact);
    }

    private void SetClockSpacing((int Inset, int Gap) spacing)
    {
        _dateRow.OffsetLeft = spacing.Inset;
        _dateRow.OffsetRight = -spacing.Inset;
        _dateRow.AddThemeConstantOverride("separation", spacing.Gap);
    }

    private void LayoutTouchClockLine()
    {
        SetClockSpacing(Ui.PhoneTextFloor >= 16 ? (6, 4) : (10, 6));
        _weekdayLabel.AddThemeFontSizeOverride("font_size", Ui.Text(11));
        _stateNoteLabel.CustomMinimumSize = new Vector2(100, 0);
        FitClockDate();
        FitClockState();
    }

    private void LayoutDesktopClockLine(bool compact)
    {
        SetClockSpacing((7, 6));
        _weekdayLabel.AddThemeFontSizeOverride("font_size", Ui.Text(compact ? 10 : 12));
        _stateNoteLabel.CustomMinimumSize = new Vector2(compact ? 73 : 98, 0);
        _dateLabel.AddThemeFontSizeOverride("font_size", Ui.Text(compact ? 12 : 16));
        _stateNoteLabel.AddThemeFontSizeOverride("font_size", Ui.Text(compact ? 11 : 13));
    }

    private void FitClockMonth(GameDate date)
    {
        if (_profile?.TouchMode != true) return;
        // The clock uses tabular figures. Its width cannot change on every hour.
        var key = (date.Year, date.Month, date.Day >= 10, Loc.Language);
        if (_clockMeasure == key) return;
        _clockMeasure = key;
        FitClockDate();
    }

    private void FitClockDate()
    {
        var row = _datePauseBtn.Size.X - _dateRow.OffsetLeft + _dateRow.OffsetRight;
        var fixedWidth = _pauseGlyph.CustomMinimumSize.X + _stateNoteLabel.CustomMinimumSize.X +
            2f * _dateRow.GetThemeConstant("separation");
        FitClockLabel(_dateLabel, Ui.Text(16), row - fixedWidth);
    }

    private void FitClockState()
    {
        if (_profile?.TouchMode == true)
            FitClockLabel(_stateNoteLabel, Ui.Text(15), _stateNoteLabel.CustomMinimumSize.X);
    }

    private static void FitClockLabel(Label label, int size, float width)
    {
        var font = label.GetThemeFont("font");
        while (size > 12 && font.GetStringSize(label.Text, fontSize: size).X > width - 2f) size--;
        if (label.GetThemeFontSize("font_size") != size) label.AddThemeFontSizeOverride("font_size", size);
    }

    private void BuildClockCue()
    {
        _clockCue = new Label
        {
            Name = "ShellClockCue", Visible = false, ClipText = true,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
        };
        _clockCue.AddThemeFontOverride("font", _ctx.Font("shell.sans"));
        _clockCue.AddThemeColorOverride("font_color", Ui.Colour("shell.pause_amber"));
        _datePauseBtn.AddChild(_clockCue);
        _clockCue.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.BottomWide);
        _clockCue.OffsetTop = -20;
        _clockCue.OffsetBottom = -1;
        _clockCue.OffsetLeft = 7;
        _clockCue.OffsetRight = -7;
    }

    private void UpdateClockCue(GameDate date, bool paused, int speed, string language)
    {
        var cause = _messages.ClockCause(paused);
        var newWorld = !ReferenceEquals(_clockWorld, _ctx.World);
        var rate = _clockRate.Observe(date, Time.GetTicksMsec(), paused, newWorld || _lastSpeed != speed);
        var unchanged = !newWorld && (_lastPaused, _lastSpeed, _lastStateLang, _lastClockCause, _shownRate) ==
            (paused, speed, language, cause, rate);
        if (!_clockCueDirty && unchanged) return;
        if (_lastSpeed != speed || _lastStateLang != language) _messages.RefreshPauseExample(speed);
        _clockCueDirty = false;
        _clockWorld = _ctx.World;
        _lastClockCause = cause;
        _shownRate = rate;
        var status = new ClockStatus(paused, speed, cause);
        TrackPausedSpeed(status, newWorld);
        RefreshClockCueText(status);
    }

    private readonly record struct ClockStatus(bool Paused, int Speed, ShellMessageEvent? Cause);

    private void TrackPausedSpeed(ClockStatus now, bool newWorld)
    {
        if (!now.Paused || newWorld) _pickedSpeedWhilePaused = false;
        else if (_lastPaused == true && _lastSpeed != now.Speed) _pickedSpeedWhilePaused = true;
    }

    private bool ShowPauseHint(ClockStatus status) =>
        _profile?.TouchMode == true && status.Paused && (status.Cause.HasValue || _pickedSpeedWhilePaused);

    private void RefreshClockCueText(ClockStatus status)
    {
        var show = ShowPauseHint(status);
        _clockCue.Visible = show;
        _dateRow.OffsetBottom = show ? -18f : 0f;
        var cue = show ? ClockCueText(status.Cause) : "";
        _clockCue.Text = cue;
        RefreshClockState(status);
        _datePauseBtn.AccessibilityDescription = show ? cue : Loc.Get("Pause or resume campaign time (Space).");
        if (show) FitClockCue(cue);
    }

    private void RefreshClockState(ClockStatus status)
    {
        var state = Loc.Format(status.Paused ? "hud.clock.paused" : "hud.clock.running", status.Speed);
        _datePauseBtn.AccessibilityName = state;
        if (_shownRate is { } rate)
        {
            var value = rate.ToString(rate < 1 ? "0.00" : "0.0", Loc.InterfaceCulture);
            var measured = Loc.Format("hud.clock.rate", status.Speed, value);
            _datePauseBtn.AccessibilityName = Loc.Format("hud.clock.rate.spoken", status.Speed, value);
            var font = _stateNoteLabel.GetThemeFont("font");
            var size = _stateNoteLabel.GetThemeFontSize("font_size");
            // Never make the date narrower or shrink a player's chosen text size for this detail.
            if (font.GetStringSize(measured, fontSize: size).X <= _stateNoteLabel.CustomMinimumSize.X - 2f)
            {
                _stateNoteLabel.Text = measured;
                return;
            }
        }
        _stateNoteLabel.Text = state;
        FitClockState();
    }

    private void FitClockCue(string cue)
    {
        var font = _clockCue.GetThemeFont("font");
        var size = Ui.ChromeText(13);
        while (size > 11 && font.GetStringSize(cue, fontSize: size).X > _datePauseBtn.Size.X - 16f) size--;
        _clockCue.AddThemeFontSizeOverride("font_size", size);
    }

    private string ClockCueText(ShellMessageEvent? cause) => cause is { } evt
        ? Loc.Format("clock.dispatch.reason", Loc.Get(CauseKey(evt))) : Loc.Get("clock.dispatch.ready");

    private string CauseKey(ShellMessageEvent evt) => evt switch
    {
        ShellMessageEvent.WarDeclared => _messages.WarReasonKey,
        ShellMessageEvent.UltimatumReceived => "clock.dispatch.ultimatum",
        ShellMessageEvent.DefconChanged => "DEFCON",
        ShellMessageEvent.NuclearStrike => "clock.dispatch.nuclear",
        ShellMessageEvent.PeaceOffer => "clock.dispatch.peace",
        ShellMessageEvent.ArmyEncircled => "clock.dispatch.encirclement",
        ShellMessageEvent.BattleLost => "clock.dispatch.battle",
        ShellMessageEvent.ResearchFinished => "clock.dispatch.research",
        _ => "clock.dispatch.news"
    };
}
