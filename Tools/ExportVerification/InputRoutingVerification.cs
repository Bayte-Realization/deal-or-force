using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyInputRouting(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("Input checks require isolated documents.");
        await ConfigureVerificationWindow();
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") is "english" or "russian")
        {
            Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
            game.Call("RefreshLocalisedText");
        }
        game.VerificationPause();
        var viewport = game.GetViewport();
        void Stroke(Key logical, Key physical = Key.None, bool ctrl = false, bool echo = false)
        {
            var scan = physical == Key.None ? logical : physical;
            using var down = new InputEventKey
            {
                Pressed = true, Keycode = logical, PhysicalKeycode = scan, CtrlPressed = ctrl, Echo = echo
            };
            using var up = new InputEventKey { Keycode = logical, PhysicalKeycode = scan, CtrlPressed = ctrl };
            viewport.PushInput(down, true);
            viewport.PushInput(up, true);
        }

        foreach (var shell in new[] { "classic", "new" })
        {
            CloseTourScreens(game);
            SettingsCatalog.Store("ui_shell", shell);
            game.Call("ApplySetting", "ui_shell");
            await Wait(.15);
            viewport.GuiGetFocusOwner()?.ReleaseFocus();
            Check(game.VerificationInputState.NewShell == (shell == "new"), $"{shell} is active");
            Check(game.VerificationInputState.Paused, $"{shell} starts paused");
            if (shell == "classic")
            {
                var previous = Loc.Language;
                foreach (var language in new[] { "russian", "english", previous })
                {
                    Loc.Language = language;
                    game.Call("RefreshLocalisedText");
                    var state = game.VerificationAlertLanguage;
                    Check(state.World && state.Situation && state.Next,
                        $"paused dynamic alerts adopt {language} immediately / {state}");
                }
            }
            Stroke(Key.Key2);
            Check(game.VerificationClockSpeed == 2 && game.VerificationInputState.Paused, $"{shell} speed 2 without resuming");
            Stroke(Key.KpAdd);
            Check(game.VerificationClockSpeed == 3 && game.VerificationInputState.Paused, $"{shell} plus advances one notch");
            Stroke(Key.Key8, echo: true);
            Check(game.VerificationClockSpeed == 3, $"{shell} auto-repeat ignored");
            Stroke(Key.Key7, ctrl: true);
            Check(game.VerificationClockSpeed == 3, $"{shell} modified digit is not a speed");

            var line = new LineEdit { Name = "InputRoutingField", Text = "Warsaw" };
            game.AddChild(line);
            try
            {
                line.GrabFocus();
                Check(line.HasFocus(), $"{shell} editing text");
                Stroke(Key.Key4);
                Stroke(Key.Space);
                Check(game.VerificationClockSpeed == 3 && game.VerificationInputState.Paused,
                    $"{shell} editing owns digits and spaces");
                Stroke(Key.Escape);
                Check(!line.HasFocus() && !game.VerificationInputState.Menu,
                    $"{shell} Escape releases a field without opening a second panel");
            }
            finally { line.QueueFree(); }

            // Russian layout: logical Cyrillic Л, physical K.
            Stroke((Key)0x041B, Key.K, ctrl: true);
            await Wait(.08);
            Check(game.VerificationInputState.Search, $"{shell} physical Ctrl+K reaches the finder on a Russian keyboard");
            Stroke(Key.Key4);
            Stroke(Key.Space);
            Check(game.VerificationClockSpeed == 3 && game.VerificationInputState.Paused,
                $"{shell} the finder keeps text away from time controls");
            Stroke(Key.Escape);
            Check(!game.VerificationInputState.Search && !game.VerificationInputState.Menu,
                $"{shell} one Escape closes just the finder");

            Stroke(Key.F1);
            Check(game.VerificationInputState.Book, $"{shell} F1 opens the handbook");
            Stroke(Key.Escape);
            await Wait(.08);
            Check(!game.VerificationInputState.Book && !game.VerificationInputState.Menu,
                $"{shell} one Escape closes just the handbook");
            Stroke(Key.Space);
            Check(!game.VerificationInputState.Paused, $"{shell} Space runs time");
            Stroke(Key.Space);
            Check(game.VerificationInputState.Paused, $"{shell} Space pauses time");
            Stroke(Key.Escape);
            Check(game.VerificationInputState.Menu, $"{shell} Escape on an empty map opens pause");
            Stroke(Key.Space);
            Stroke(Key.Key6);
            Check(game.VerificationInputState.Menu && game.VerificationInputState.Paused && game.VerificationClockSpeed == 3,
                $"{shell} no clock shortcuts behind pause");
            Stroke(Key.Escape);
            Check(!game.VerificationInputState.Menu, $"{shell} Escape closes pause");
        }
    }
}

public partial class DealOrForceGame
{
    internal (bool World, bool Situation, bool Next) VerificationAlertLanguage =>
        (_worldTension?.Text == Loc.Format("Tension {0}", Mathf.RoundToInt(_worldTensionValue)),
            _situationRailButton?.Text == Loc.Format("Situation room · {0}",
                _situations.Count(item => item.Priority != SituationPriority.Opportunity)),
            _alertNextLine is null || _alertNext.Text == Loc.Format("Next: {0}  →", _alertNextLine.Caption));

    internal (bool NewShell, bool Paused, bool Menu, bool Search, bool Book) VerificationInputState =>
        (IsNewShellActive, _simRunner.IsActive ? _simRunner.DesiredPaused : _campaign.IsPaused,
            _pauseMenuLayer is { Visible: true }, _navigatorLayer is { Visible: true }, _handbookLayer is { Visible: true });
}
