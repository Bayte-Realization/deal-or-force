// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Threading.Tasks;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private readonly record struct DiplomacyPressResult(int Presses, bool ReadyAtRelease, bool RemovedBeforeRelease);

    // One gesture only. The callback runs between the real input edges, before
    // Godot frees queued controls. A replacement must never receive a new down.
    private sealed class DiplomacyGesture : IDisposable
    {
        private readonly Button _button;
        private readonly ulong _id;
        private readonly bool _touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        private int _down, _up;
        private int _presses;
        private bool _ready, _leftTree, _removedBeforeRelease;
        public DiplomacyPressResult Result => new(_presses, _ready, _removedBeforeRelease);

        public DiplomacyGesture(Button button)
        {
            _button = button;
            _id = button.GetInstanceId();
            button.ButtonDown += Down;
            button.ButtonUp += Up;
            button.Pressed += Accepted;
            button.TreeExiting += Exit;
        }

        private void Down() => _down++;
        private void Up() => _up++;
        private void Accepted() => _presses++;
        private void Exit() => _leftTree = true;

        public void Dispose()
        {
            if (!GodotObject.IsInstanceValid(_button)) return;
            _button.ButtonDown -= Down;
            _button.ButtonUp -= Up;
            _button.Pressed -= Accepted;
            _button.TreeExiting -= Exit;
        }

        public async Task Send(string name, Vector2 windowPoint, Func<Task> between)
        {
            var viewport = _button.GetViewport();
            var start = Time.GetTicksMsec();
            var cancel = true;
            try
            {
                Edge(windowPoint, true);
                if (_down != 1 || _presses != 0)
                    throw new InvalidOperationException($"{name}: no unique down before refresh, down={_down} pressed={_presses}");
                GD.Print($"LIVE_PRESS {name} down id={_id} touch={_touch} mouse={Input.IsMouseButtonPressed(MouseButton.Left)} focus={viewport.GuiGetFocusOwner()?.Name}");
                await between();
                _removedBeforeRelease = _leftTree;
                _ready = !_leftTree && _button.IsVisibleInTree() && !_button.Disabled;
                cancel = false;
            }
            finally
            {
                var elapsed = Time.GetTicksMsec() - start;
                Edge(windowPoint, false, cancel);
                GD.Print($"LIVE_PRESS {name} before_up_ms={elapsed} ready={_ready} exit_before_up={_removedBeforeRelease} down={_down} up={_up} pressed={_presses}");
            }
        }

        private void Edge(Vector2 point, bool down, bool cancel = false)
        {
            InputEvent edge = _touch
                ? new InputEventScreenTouch { Index = 0, Position = point, Pressed = down, Canceled = cancel }
                : new InputEventMouseButton
                {
                    Position = point, GlobalPosition = point, ButtonIndex = MouseButton.Left,
                    ButtonMask = down ? MouseButtonMask.Left : 0, Pressed = down, Canceled = cancel
                };
            Input.ParseInputEvent(edge);
            Input.FlushBufferedEvents();
        }
    }

    private async Task CheckTouchHoldTiming(DealOrForceGame game)
    {
        if (Platform.PlatformProfile.Current?.IsTouchPrimary != true) return;
        game.VerificationOpenDiplomacy("DEU");
        await Wait(.4);
        var (row, _) = game.PressTestRankPair();
        await RevealDiplomacyButton(row.Select);
        var point = DiplomacyPressPoint(row.Select);
        TooltipKeeper.DismissFor(game);
        using (var hold = new DiplomacyGesture(row.Select))
        {
            await hold.Send("deliberate-hold", point, () => Wait(.95));
            Check(hold.Result.Presses == 0 && !string.IsNullOrEmpty(TooltipKeeper.VisibleTextFor(game)),
                "a deliberate sustained hold shows the hint without selecting a country");
        }
        TooltipKeeper.DismissFor(game);
        // A single blocked frame between the two input edges. Only in this
        // isolated export probe. No polling, second press or replay.
        var tap = await HoldDiplomacyButton(game, row.Select, "delayed-release", () => System.Threading.Thread.Sleep(560));
        Check(tap.Presses == 1, "a queued release after a stall remains one tap");
        game.Call("CloseDiplomacyScreen");
    }

    private async Task<DiplomacyPressResult> HoldDiplomacyButton(DealOrForceGame game, Button button, string name, Action tick = null)
    {
        TooltipKeeper.DismissFor(game);
        await RevealDiplomacyButton(button);
        var point = DiplomacyPressPoint(button);
        using var gesture = new DiplomacyGesture(button);
        await gesture.Send(name, point, () =>
        {
            if (tick is null) return Wait(.14);
            tick();
            return Task.CompletedTask;
        });
        await Wait(.18);
        var tooltip = !string.IsNullOrEmpty(TooltipKeeper.VisibleTextFor(game));
        GD.Print($"LIVE_PRESS {name} settled pressed={gesture.Result.Presses} tooltip={tooltip}");
        return gesture.Result;
    }

    private async Task RevealDiplomacyButton(Button button)
    {
        for (var parent = button.GetParent(); parent != null; parent = parent.GetParent())
        {
            if (parent is not ScrollContainer scroll) continue;
            if (scroll.GetGlobalRect().Grow(1).Encloses(button.GetGlobalRect())) continue;
            scroll.EnsureControlVisible(button);
            await Wait(.08);
            if (!GodotObject.IsInstanceValid(button))
                throw new InvalidOperationException("The selected control was replaced during scrolling before the first press.");
            if (!scroll.GetGlobalRect().Grow(1).Encloses(button.GetGlobalRect()))
                throw new InvalidOperationException($"{button.Name}: clipped by {scroll.Name}");
        }
    }

    private Vector2 DiplomacyPressPoint(Button button)
    {
        var root = GetTree().Root;
        if (!button.IsVisibleInTree() || button.Disabled)
            throw new InvalidOperationException($"{button.Name}: no active button, visible={button.IsVisibleInTree()} disabled={button.Disabled} reason={button.TooltipText}");
        if (button.GetViewport() != root)
            throw new InvalidOperationException($"{button.Name}: embedded viewport requires a different transform");
        var local = button.Size * .5f;
        // Desktop rows have a nested flag and labels, inset by nine pixels.
        if (button.Name.ToString().StartsWith("DiplomacyRow", StringComparison.Ordinal)) local.X = 4;
        var point = button.GetGlobalTransformWithCanvas() * local;
        root.PushInput(new InputEventMouseMotion { Position = point }, true);
        if (root.GuiGetHoveredControl() != button)
            throw new InvalidOperationException($"{button.Name}: covered by {root.GuiGetHoveredControl()?.Name}");
        return root.GetFinalTransform() * point;
    }
}
