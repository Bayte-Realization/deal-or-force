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
        await ConfigureVerificationWindow();
        var shell = System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL");
        if (shell is "new" or "classic")
        {
            Simulation.SettingsCatalog.Store("ui_shell", shell);
            game.Call("ApplySetting", "ui_shell");
        }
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
        var orders = 0;
        var delivered = 0L;
        GlobePick selected = default;
        globe.CountryPicked += pick => { delivered = Stopwatch.GetTimestamp(); dispatches++; selected = pick; };
        globe.ProvinceCommanded += _ => orders++;
        globe.AltProvinceSplitCommanded += _ => orders++;
        globe.DesktopArmyPointTargetPicked += _ => orders++;

        // Exercise Godot's normal input routing before opening a selection panel.
        // The synthetic wheel release checks both event shapes without assuming
        // that the host OS sends a release for every notch.
        var viewport = globe.GetViewport();
        void Button(MouseButton button, bool pressed, float factor = 1f, bool shift = false, bool held = false,
            Vector2? at = null)
        {
            using var ev = new InputEventMouseButton
            {
                Position = at ?? centre, GlobalPosition = at ?? centre, ButtonIndex = button, Pressed = pressed,
                ButtonMask = held || (button == MouseButton.Left && pressed) ? MouseButtonMask.Left : 0,
                Factor = factor, ShiftPressed = shift
            };
            viewport.PushInput(ev, true);
        }

        void Click(Vector2 point)
        {
            Button(MouseButton.Left, true, at: point);
            Button(MouseButton.Left, false, at: point);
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

        var writerExited = 0L;
        async Task DispatchWithWriter(string route, Action input, Action after = null,
            Action commit = null, Func<Task> observe = null)
        {
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var writer = Task.Run(() =>
            {
                world.AccessGate.EnterWrite();
                try
                {
                    entered.SetResult();
                    if (!release.Wait(TimeSpan.FromSeconds(4))) throw new TimeoutException("Map probe held the writer too long.");
                    commit?.Invoke();
                }
                finally { world.AccessGate.ExitWrite(); writerExited = Stopwatch.GetTimestamp(); }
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
                Check(globe.VerificationFrameVisible && globe.VerificationSelectionMessage.Length == 0 &&
                    globe.VerificationMapPriorityHeld, $"{route} immediately frames the request without a text flash");
                GD.Print(FormattableString.Invariant($"MAP_SELECTION_CONTENTION route={route} dispatch_ms={elapsed:F3}"));
                after?.Invoke();
                if (observe is not null) await observe();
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
            Check(!globe.VerificationMapSelectionPending && !globe.VerificationMapPriorityHeld && !globe.VerificationFrameVisible,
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

        var firstPress = 0L;
        var frameReady = 0L;
        var firstDraw = 0L;
        void OnMarkerDraw()
        {
            if (firstDraw == 0 && globe.VerificationFrameVisible) firstDraw = Stopwatch.GetTimestamp();
        }
        // A cold, real pointer press, held through several scheduled frames. Observe
        // canvas submission when available. A headless driver need not present a frame.
        await DispatchWithWriter("cancel-button", () =>
        {
            firstPress = Stopwatch.GetTimestamp();
            Click(centre);
            frameReady = Stopwatch.GetTimestamp();
        }, observe: async () =>
        {
            var marker = globe.VerificationSelectionCanvas;
            var status = globe.VerificationSelectionStatus;
            var priorityAtNotice = false;
            var textReady = 0L;
            void ObserveWaitNotice()
            {
                if (!status.IsVisibleInTree() || textReady != 0) return;
                // Measure the lease on the frame that actually shows the text. A
                // slow present may outlast the 120 ms lease before ProcessFrame.
                textReady = Stopwatch.GetTimestamp();
                priorityAtNotice = globe.VerificationMapPriorityHeld &&
                    world.AccessGate.HasPriorityReaderRequested && dispatches == 0;
            }
            marker.Draw += OnMarkerDraw;
            status.VisibilityChanged += ObserveWaitNotice;
            try
            {
                var until = Time.GetTicksMsec() + 850;
                while (globe.VerificationSelectionMessage.Length == 0 && Time.GetTicksMsec() < until)
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                var observed = Stopwatch.GetTimestamp();
                Check(globe.VerificationSelectionMessage == Simulation.Loc.Get("map.pick.waiting") &&
                    priorityAtNotice && globe.VerificationMapPriorityHeld && dispatches == 0,
                    "the waiting explanation appears during contention without a selection or expired priority");
                var canvas = firstDraw == 0 ? "unobserved" :
                    Stopwatch.GetElapsedTime(firstPress, firstDraw).TotalMilliseconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture);
                var noticeMs = textReady == 0 ? -1 : Stopwatch.GetElapsedTime(firstPress, textReady).TotalMilliseconds;
                GD.Print(FormattableString.Invariant($"P04_FIRST input_to_frame_state_ms={Stopwatch.GetElapsedTime(firstPress, frameReady).TotalMilliseconds:F3} input_to_canvas_draw_ms={canvas} input_to_wait_text_ms={noticeMs:F3} input_to_wait_text_observed_ms={Stopwatch.GetElapsedTime(firstPress, observed).TotalMilliseconds:F3} priority_at_notice={priorityAtNotice} priority_after_present={world.AccessGate.HasPriorityReaderRequested}"));
                Click(globe.VerificationSelectionCancelPoint);
                Check(!globe.VerificationMapSelectionPending && !globe.VerificationMapPriorityHeld && !globe.HandOnMap,
                    "cancel button consumes its entire click before it reaches the terrain");
            }
            finally
            {
                status.VisibilityChanged -= ObserveWaitNotice;
                marker.Draw -= OnMarkerDraw;
            }
        });
        Check(dispatches == 0 && orders == 0, "cancelling the frame does not change selection or issue orders");

        game.VerificationContinuityView(true, player.CapitalLatitude, player.CapitalLongitude, 5.4f);
        await DispatchWithWriter("flat-to-globe", () => Click(centre), () =>
            game.VerificationContinuityView(false, player.CapitalLatitude, player.CapitalLongitude, 5.4f));
        Check(dispatches == 0, "switching projection cancels the flat-map pick");
        await Wait(.10);

        var other = centre;
        var secondProvince = -1;
        for (var i = 1; i <= 8; i++)
        {
            var point = centre + new Vector2(centre.X * .06f * i, 0);
            if (!globe.VerificationPickAt(point, out var neighbour) || neighbour.ProvinceId <= 0 ||
                neighbour.ProvinceId == expected.ProvinceId) continue;
            other = point;
            secondProvince = neighbour.ProvinceId;
            break;
        }
        Check(secondProvince > 0, "two visible provinces are available for the repeat test");
        // Mobile intentionally suppresses passive mouse popups. Exercise its
        // actual hover cache below that guard, then verify the public guard too.
        var mobile = PlatformProfile.Current?.IsMobile == true;
        var tooltip = globe._GetTooltip(centre);
        if (mobile)
        {
            Check(tooltip.Length == 0, "a touch phone suppresses passive mouse popups");
            tooltip = globe.VerificationReadMapHover(centre);
        }
        Check(!string.IsNullOrEmpty(tooltip), "the first real province primes a nonempty hover cache");
        var samples = new double[100];
        var queued = 0;
        var lastPress = 0L;
        var revision = world.MapRevision;
        void RepeatClick(int i)
        {
            var alternate = (i & 1) == 0;
            lastPress = Stopwatch.GetTimestamp();
            Click(alternate ? other : centre);
            samples[i] = Stopwatch.GetElapsedTime(lastPress).TotalMilliseconds;
            if (globe.VerificationPendingProvince == (alternate ? secondProvince : expected.ProvinceId) &&
                globe.VerificationFrameVisible && globe.VerificationMapPriorityHeld) queued++;
        }
        await DispatchWithWriter("mouse", () => RepeatClick(0), () =>
        {
            for (var i = 1; i < samples.Length; i++) RepeatClick(i);
            Check(queued == 100 && dispatches == 0 && orders == 0 && world.AccessGate.IsWriterActive,
                "all 100 viewport clicks frame the requested province and none acts during the write");
            using var hover = new InputEventMouseMotion { Position = centre + new Vector2(48, 0) };
            globe._GuiInput(hover);
            Check(!string.IsNullOrEmpty(tooltip) && globe.VerificationReadMapHover(hover.Position) == "" &&
                globe._GetTooltip(hover.Position) == "",
                "busy world never shows a cached tooltip over a different location");
            var start = Stopwatch.GetTimestamp();
            for (var i = 0; i < 6; i++) globe.VerificationRetryMapSelection();
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Check(elapsed < 100 && globe.VerificationMapSelectionPending && world.AccessGate.HasPriorityReaderRequested &&
                world.AccessGate.IsWriterActive, "hover preserves the queued click and retries never wait for the writer");
            GD.Print(FormattableString.Invariant($"MAP_SELECTION_CONTENTION retries=6 elapsed_ms={elapsed:F3}"));
        }, commit: world.MarkMapChanged);
        Array.Sort(samples);
        Check(world.MapRevision > revision && orders == 0 && !world.AccessGate.HasPriorityReaderRequested,
            "an unrelated map revision does not lose the click, generate an order or leak priority");
        Check(dispatches == 1 && selected.ProvinceId == expected.ProvinceId && selected.PointerPosition == centre,
            "deferred mouse click opens the original province exactly once");
        if (delivered > 0)
            GD.Print(FormattableString.Invariant($"P04_BURST framed={queued} deliveries={dispatches} orders={orders} input_to_frame_state_p50_ms={samples[49]:F3} p95_ms={samples[94]:F3} max_ms={samples[99]:F3} last_input_to_selection_ms={Stopwatch.GetElapsedTime(lastPress, delivered).TotalMilliseconds:F3} writer_exit_to_selection_ms={Stopwatch.GetElapsedTime(writerExited, delivered).TotalMilliseconds:F3}"));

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

        // The delivered selection opened its own card. A phone drawer can now
        // cover the target. Expose that same province for the next viewport
        // click instead of sending a synthetic event straight to the map.
        Control HoverAtCentre()
        {
            using var move = new InputEventMouseMotion { Position = centre, GlobalPosition = centre };
            viewport.PushInput(move, true);
            return viewport.GuiGetHoveredControl();
        }
        var above = HoverAtCentre()?.Name.ToString();
        game.VerificationCloseContentionSelection();
        await Wait(.25);
        var hit = HoverAtCentre();
        GD.Print($"P04_TARGET prior={above} now={hit?.Name} point={centre} window={GetTree().Root.Size} mobile={mobile}");
        Check(hit == globe && globe.VerificationPickAt(centre, out var under) && under.ProvinceId == expected.ProvinceId,
            "a viewport click again reaches the original province after closing the previous selection");

        // Move the actual owner under the write gate, leaving the controller
        // unchanged. Restore the fixture before exercising touch and the army box.
        var owners = world.ProvinceMap.ProvinceToNation;
        var province = expected.ProvinceId;
        var original = owners[province];
        var alternateOwner = (ushort)world.Nations.First(n => n.MapIndex > 0 && n.MapIndex != original && !n.Landless).MapIndex;
        try
        {
            await DispatchWithWriter("changed-owner", () => Click(centre), () =>
            {
                Check(globe.VerificationPendingProvince == province && globe.VerificationPendingOwner == original,
                    "the queued identity comes from the presented province owner");
                GD.Print($"P04_OWNER province={province} displayed_revision={globe.VerificationPendingRevision} owner={original} replacement={alternateOwner}");
            }, commit: () =>
            {
                owners[province] = alternateOwner;
                world.MarkMapChanged();
            });
            Check(owners[province] == alternateOwner && dispatches == 2 && orders == 0 &&
                globe.VerificationSelectionMessage == Simulation.Loc.Get("map.pick.owner_changed"),
                "an ownership change refuses the pick with a reason instead of selecting the new owner");
        }
        finally
        {
            world.AccessGate.EnterWrite();
            try { owners[province] = original; world.MarkMapChanged(); }
            finally { world.AccessGate.ExitWrite(); }
        }
        await Wait(.15);

        globe.TouchAdapter.SetTapMode(TouchTapMode.Select);
        await DispatchWithWriter("touch", TouchTap);
        Check(dispatches == 3 && selected.ProvinceId == expected.ProvinceId && selected.PointerPosition == centre,
            "deferred touch tap opens the original province exactly once");

        await DispatchWithWriter("escape", TouchTap, () =>
        {
            using var key = new InputEventKey { Pressed = true, Keycode = Key.Escape };
            viewport.PushInput(key, true);
            using var up = new InputEventKey { Pressed = false, Keycode = Key.Escape };
            viewport.PushInput(up, true);
            Check(!globe.VerificationMapSelectionPending && !globe.VerificationFrameVisible &&
                !globe.CancelPendingMapInput(key), "Escape removes the frame now and the next Escape belongs to the UI");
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
        Check(dispatches == 3 && orders == 0, "map feedback never generates an extra order or terrain selection");
    }
}

public partial class DealOrForceGame
{
    internal GlobePresentation VerificationMapControl => _globe;
    internal void VerificationCloseContentionSelection() => CloseMapSelection();
}

public sealed partial class GlobePresentation
{
    internal bool VerificationMapSelectionPending => _pendingMapSelection.HasValue;
    internal string VerificationReadMapHover(Vector2 at) => ReadMapHover(at);
    internal Control VerificationSelectionCanvas => _selectionFeedback;
    internal Label VerificationSelectionStatus => _selectionText;
    internal int VerificationPendingProvince => _pendingMapSelection?.Province ?? -1;
    internal int VerificationPendingOwner => _pendingMapSelection?.ShownOwner ?? -1;
    internal int VerificationPendingRevision => _pendingMapSelection?.ShownRevision ?? -1;
    internal bool VerificationFrameVisible => _selectionCancel?.IsVisibleInTree() == true;
    internal string VerificationSelectionMessage => _selectionText?.IsVisibleInTree() == true ? _selectionText.Text : "";
    internal Vector2 VerificationSelectionCancelPoint =>
        _selectionCancel.GetGlobalTransformWithCanvas() * (_selectionCancel.Size * .5f);
    internal ulong VerificationCameraFrame => _cameraAdvancedFrame;
    internal bool VerificationMapPriorityHeld => _priorityReadHeld;
    internal void VerificationRetryMapSelection() => RetryMapSelection(inputBlocked: false);
    internal float VerificationZoomTarget => _targetDistance;
    internal (float X, float Glide) VerificationDragSample => (_flatX, _flatGlide.X);
    internal float VerificationMapCameraOffset { set => _camera.HOffset = value; }
}
