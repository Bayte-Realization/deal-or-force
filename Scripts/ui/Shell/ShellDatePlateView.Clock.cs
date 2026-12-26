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

    private void UpdateClockCue(bool paused, int speed, string language)
    {
        var cause = _messages.ClockCause(paused);
        var newWorld = !ReferenceEquals(_clockWorld, _ctx.World);
        if (!_clockCueDirty && !newWorld && _lastPaused == paused && _lastSpeed == speed &&
            _lastStateLang == language && _lastClockCause == cause) return;
        if (_lastSpeed != speed || _lastStateLang != language) _messages.RefreshPauseExample(speed);
        _clockCueDirty = false;
        _clockWorld = _ctx.World;
        _lastClockCause = cause;
        if (!paused || newWorld) _pickedSpeedWhilePaused = false;
        else if (_lastPaused == true && _lastSpeed != speed) _pickedSpeedWhilePaused = true;
        var show = _profile?.TouchMode == true && paused && (cause.HasValue || _pickedSpeedWhilePaused);
        _clockCue.Visible = show;
        _dateRow.OffsetBottom = show ? -18f : 0f;
        var cue = show ? cause is { } evt ? Loc.Format("clock.dispatch.reason", Loc.Get(CauseKey(evt)))
            : Loc.Get("clock.dispatch.ready") : "";
        _clockCue.Text = cue;
        _datePauseBtn.AccessibilityName = Loc.Format(paused ? "hud.clock.paused" : "hud.clock.running", speed);
        _datePauseBtn.AccessibilityDescription = show ? cue : Loc.Get("Pause or resume campaign time (Space).");
        if (!show) return;
        var font = _clockCue.GetThemeFont("font");
        var size = Ui.ChromeText(13);
        while (size > 11 && font.GetStringSize(cue, fontSize: size).X > _datePauseBtn.Size.X - 16f) size--;
        _clockCue.AddThemeFontSizeOverride("font_size", size);
    }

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
