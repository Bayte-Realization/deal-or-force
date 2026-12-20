using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DealOrForce.Platform;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyMapSelectionContention(DealOrForceGame game)
    {
        // An interactive click requires a visible window. A headless display can
        // report a minimised desktop, where the map correctly holds its last frame.
        GD.Print($"MAP_SELECTION_WINDOW mode={DisplayServer.WindowGetMode()} focused={DisplayServer.WindowIsFocused()} held={game.VerifyWindowHeld} fps={Engine.MaxFps}");
        game.VerifyWindowSample(true, false);
        try { await VerifyVisibleMapSelection(game); }
        finally { game.VerifyWindowClear(); }
    }

    private async Task VerifyVisibleMapSelection(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        var globe = game.VerificationMapControl;
        var player = world.NationByTag("RUS");
        world.ConfigureSinglePlayer(player.Id);
        world.IsPaused = true;
        game.VerificationSelectPlayerCountry();
        game.VerificationContinuityView(false, player.CapitalLatitude, player.CapitalLongitude, 5.4f);
        globe.CountrySelectionOnly = true;
        await Wait(.25);
        Check(!game.VerifyWindowHeld && globe.IsProcessing(), "map processes a visible paused campaign");

        var centre = globe.GetViewport().GetVisibleRect().Size / 2;
        var expected = game.VerificationCentrePick();
        Check(expected.ProvinceId > 0 && expected.Nation is not null, "contention test aims at a real province");
        var dispatches = 0;
        GlobePick selected = default;
        globe.CountryPicked += pick => { dispatches++; selected = pick; };

        // Exercise Godot's normal input routing before opening a selection panel.
        // The synthetic wheel release checks both event shapes without assuming
        // that the host OS sends a release for every notch.
        var viewport = globe.GetViewport();
        void Button(MouseButton button, bool pressed, float factor = 1f, bool shift = false, bool held = false)
        {
            using var ev = new InputEventMouseButton
            {
                Position = centre, GlobalPosition = centre, ButtonIndex = button, Pressed = pressed,
                ButtonMask = held || (button == MouseButton.Left && pressed) ? MouseButtonMask.Left : 0,
                Factor = factor, ShiftPressed = shift
            };
            viewport.PushInput(ev, true);
        }

        using (var hover = new InputEventMouseMotion { Position = centre })
            viewport.PushInput(hover, true);
        Button(MouseButton.Left, true);
        Check(globe.HandOnMap, "viewport sends the press to the map");
        Button(MouseButton.WheelUp, true, held: true);
        var notch = globe.VerificationZoomTarget;
        Check(Mathf.IsEqualApprox(notch, 5.4f - .4f * .22f), "one wheel notch preserves the standard globe step");
        Button(MouseButton.WheelUp, false, held: true);
        Check(globe.VerificationZoomTarget == notch, "wheel release adds no second step");
        Button(MouseButton.Left, false);
        Check(!globe.HandOnMap && dispatches == 0, "zoom during a press cannot select the province on release");
        Button(MouseButton.WheelDown, true, .5f, shift: true);
        Check(Mathf.IsEqualApprox(globe.VerificationZoomTarget, notch + (notch - 5f) * .22f * .5f * .35f),
            "fractional wheel delta and fine zoom compose");
        Button(MouseButton.WheelDown, false);

        game.VerificationContinuityView(true, player.CapitalLatitude, player.CapitalLongitude, 5.4f);
        Button(MouseButton.Left, true);
        var pressedAt = Time.GetTicksUsec();
        do { await Wait(.05); } while (Time.GetTicksUsec() - pressedAt < 50_000);
        var startX = globe.VerificationDragSample.X;
        var travel = new Vector2(30, 0);
        using (var drag = new InputEventMouseMotion { Position = centre + travel, Relative = travel, ButtonMask = MouseButtonMask.Left })
            viewport.PushInput(drag, true);
        var sample = globe.VerificationDragSample;
        var displacement = Math.Abs(sample.X - startX);
        Check(displacement > 0 && Math.Abs(sample.Glide) > 0 && Math.Abs(sample.Glide) < displacement * 12f,
            "slow first drag follows the pointer without a 4 ms velocity spike");
        Button(MouseButton.Left, false);
        Check(dispatches == 0 && !globe.HandOnMap, "ending a drag back at its origin is not a click");
        game.VerificationContinuityView(false, player.CapitalLatitude, player.CapitalLongitude, 5.4f);
        await Wait(.10);

        async Task DispatchWithWriter(string route, Action input, Action after = null)
        {
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var writer = Task.Run(() =>
            {
                world.AccessGate.EnterWrite();
                try { entered.SetResult(); release.Wait(TimeSpan.FromSeconds(4)); }
                finally { world.AccessGate.ExitWrite(); }
            });
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
                var before = dispatches;
                var start = Stopwatch.GetTimestamp();
                input();
                var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                Check(elapsed < 100 && globe.VerificationMapSelectionPending && dispatches == before &&
                    world.AccessGate.IsWriterActive, $"{route} returns without waiting for the held write gate");
                GD.Print(FormattableString.Invariant($"MAP_SELECTION_CONTENTION route={route} dispatch_ms={elapsed:F3}"));
                after?.Invoke();
            }
            finally { release.Set(); }
            await writer;
            // A timer can expire in the very frame that releases the writer.
            // ProcessFrame is emitted *before* node processing, so two boundaries
            // enclose one full opportunity to serve the pick via the real camera.
            var previousFrame = globe.VerificationCameraFrame;
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            GD.Print($"MAP_SELECTION_FRAME route={route} camera={previousFrame}->{globe.VerificationCameraFrame} held={game.VerifyWindowHeld} pending={globe.VerificationMapSelectionPending} priority={globe.VerificationMapPriorityHeld} dispatches={dispatches}");
            Check(!game.VerifyWindowHeld && previousFrame != globe.VerificationCameraFrame,
                $"{route} advances the camera through an actual map frame");
            Check(!globe.VerificationMapSelectionPending && !globe.VerificationMapPriorityHeld,
                $"{route} leaves no pending input or map priority request");
        }

        void MouseClick()
        {
            using var down = new InputEventMouseButton { Position = centre, ButtonIndex = MouseButton.Left, Pressed = true };
            using var up = new InputEventMouseButton { Position = centre, ButtonIndex = MouseButton.Left };
            globe._GuiInput(down);
            globe._GuiInput(up);
        }

        void TouchTap()
        {
            using var down = new InputEventScreenTouch { Index = 0, Position = centre, Pressed = true };
            using var up = new InputEventScreenTouch { Index = 0, Position = centre };
            globe._GuiInput(down);
            globe._GuiInput(up);
        }

        var tooltip = globe._GetTooltip(centre);
        await DispatchWithWriter("mouse", MouseClick, () =>
        {
            using var hover = new InputEventMouseMotion { Position = centre + new Vector2(48, 0) };
            globe._GuiInput(hover);
            Check(!string.IsNullOrEmpty(tooltip) && globe._GetTooltip(hover.Position) == "",
                "busy world never shows a cached tooltip over a different location");
            var start = Stopwatch.GetTimestamp();
            for (var i = 0; i < 6; i++) globe.VerificationRetryMapSelection();
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Check(elapsed < 100 && globe.VerificationMapSelectionPending && world.AccessGate.HasPriorityReaderRequested &&
                world.AccessGate.IsWriterActive, "hover preserves the queued click and retries never wait for the writer");
            GD.Print(FormattableString.Invariant($"MAP_SELECTION_CONTENTION retries=6 elapsed_ms={elapsed:F3}"));
        });
        Check(dispatches == 1 && selected.ProvinceId == expected.ProvinceId && selected.PointerPosition == centre,
            "deferred mouse click opens the original province exactly once");

        await DispatchWithWriter("changed-tool", MouseClick, () => globe.CountrySelectionOnly = false);
        Check(dispatches == 1, "changing tool cancels an already queued primary click");
        globe.CountrySelectionOnly = true;

        await DispatchWithWriter("moved-camera", MouseClick, () => globe.VerificationMapCameraOffset = .2f);
        Check(dispatches == 1, "moving the camera cancels a queued screen coordinate");
        globe.VerificationMapCameraOffset = 0;

        await DispatchWithWriter("panel", MouseClick, () =>
        {
            var covered = globe.IsMapCovered;
            try
            {
                globe.IsMapCovered = () => true;
                globe.VerificationRetryMapSelection();
            }
            finally { globe.IsMapCovered = covered; }
        });
        Check(dispatches == 1, "covering the map cancels the old pick before the panel closes");

        await DispatchWithWriter("zoom", MouseClick, () =>
        {
            using var wheel = new InputEventMouseButton { Position = centre, ButtonIndex = MouseButton.WheelDown, Pressed = true };
            globe._GuiInput(wheel);
            Check(!globe.VerificationMapSelectionPending, "wheel cancels the queued pick before the camera advances");
        });
        Check(dispatches == 1, "zoom does not open an old selection");
        game.VerificationContinuityView(false, player.CapitalLatitude, player.CapitalLongitude, 5.4f);
        await Wait(.10);

        await DispatchWithWriter("same-position", MouseClick, () =>
        {
            world.AccessGate.RequestPriorityRead();
            try
            {
                using var down = new InputEventMouseButton { Position = centre, ButtonIndex = MouseButton.Left, Pressed = true };
                globe._GuiInput(down);
                Check(!globe.VerificationMapSelectionPending && !globe.VerificationMapPriorityHeld &&
                    world.AccessGate.HasPriorityReaderRequested, "a new press supersedes only the old map request");
                using var up = new InputEventMouseButton { Position = centre, ButtonIndex = MouseButton.Left };
                globe._GuiInput(up);
                Check(globe.VerificationMapSelectionPending, "release queues a new click at the same pixel");
            }
            finally { world.AccessGate.ClearPriorityRead(); }
        });
        Check(dispatches == 2 && selected.ProvinceId == expected.ProvinceId && selected.PointerPosition == centre,
            "the replacement click is served exactly once");

        globe.TouchAdapter.SetTapMode(TouchTapMode.Select);
        await DispatchWithWriter("touch", TouchTap);
        Check(dispatches == 3 && selected.ProvinceId == expected.ProvinceId && selected.PointerPosition == centre,
            "deferred touch tap opens the original province exactly once");

        await DispatchWithWriter("escape", TouchTap, () =>
        {
            using var key = new InputEventKey { Pressed = true, Keycode = Key.Escape };
            game._Input(key);
        });
        Check(dispatches == 3, "Escape cancels a queued map tap before it can reopen a panel");

        var army = world.Armies.First(a => a.NationId == player.Id && a.ProvinceId > 0);
        var armySite = world.ProvinceMap.CenterOf(army.ProvinceId);
        game.VerificationContinuityView(false, armySite.Latitude, armySite.Longitude, 5.8f);
        globe.CountrySelectionOnly = false;
        globe.TouchAdapter.SetTapMode(TouchTapMode.BoxSelect);
        await Wait(.35);
        var boxCount = 0;
        var pickedArmy = false;
        globe.SelectionBoxPicked += (armies, _) =>
        {
            boxCount++;
            pickedArmy = armies.Any(candidate => candidate.Id == army.Id);
        };
        await DispatchWithWriter("touch-box", () =>
        {
            var start = centre - new Vector2(145, 100);
            var end = centre + new Vector2(145, 100);
            using var down = new InputEventScreenTouch { Index = 0, Position = start, Pressed = true };
            using var move = new InputEventScreenDrag { Index = 0, Position = end, Relative = end - start };
            using var up = new InputEventScreenTouch { Index = 0, Position = end };
            globe._GuiInput(down);
            globe._GuiInput(move);
            globe._GuiInput(up);
        });
        Check(boxCount == 1 && pickedArmy, "deferred touch rectangle selects the visible army exactly once");
    }
}

public partial class DealOrForceGame
{
    internal GlobePresentation VerificationMapControl => _globe;
}

public sealed partial class GlobePresentation
{
    internal bool VerificationMapSelectionPending => _pendingMapSelection.HasValue;
    internal ulong VerificationCameraFrame => _cameraAdvancedFrame;
    internal bool VerificationMapPriorityHeld => _priorityReadHeld;
    internal void VerificationRetryMapSelection() => RetryMapSelection(inputBlocked: false);
    internal float VerificationZoomTarget => _targetDistance;
    internal (float X, float Glide) VerificationDragSample => (_flatX, _flatGlide.X);
    internal float VerificationMapCameraOffset { set => _camera.HOffset = value; }
}
