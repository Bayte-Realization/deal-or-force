// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // A hit against the support layer alone does not mean that the player can select it.
    private void CheckSupportImage(GlobePresentation globe, int id, string stage)
    {
        if (!globe.VerificationFrontSupport(id, out var quad))
        {
            Check(false, stage + " support has an unobstructed plate before pixel sampling");
            return;
        }
        using var frame = GetTree().Root.GetTexture().GetImage();
        var ink = SampleSupportInk(frame, quad);
        GD.Print($"SUPPORT_INK {stage} tl={quad[0]} br={quad[3]} {ink}");
        Check(ink.HasFrame, stage + " all four sides of the selected support rim are in the rendered image");
        Check(ink.HasReadout, stage + " the readiness bay has a dark plate and bright lettering");
    }

    private static SupportInk SampleSupportInk(Image frame, Vector2[] quad)
    {
        var ink = new SupportInk();
        var bounds = new Rect2(Vector2.Zero, frame.GetSize());
        for (int j = 0; j < 56; j++)
        for (int i = 0; i < 96; i++)
        {
            // The centre of each texel, interpolated between projected top and bottom edges.
            float u = (i + .5f) / 96f, v = (j + .5f) / 56f;
            var at = quad[0].Lerp(quad[1], u).Lerp(quad[2].Lerp(quad[3], u), v);
            if (bounds.HasPoint(at))
                ink.Add(i, j, frame.GetPixel((int)at.X, (int)at.Y));
        }
        return ink;
    }

    private sealed class SupportInk
    {
        private readonly int[] _gold = new int[4];
        private int _bright, _dark;
        public bool HasFrame => _gold.Min() >= 18;
        public bool HasReadout => _bright >= 18 && _dark >= 350;
        public override string ToString() => $"rim=[{string.Join(",", _gold)}] dark={_dark} bright={_bright}";

        internal void Add(int x, int y, Color colour)
        {
            if (x is >= 40 and < 90 && y is >= 20 and < 48)
            {
                if (colour.V < .314f) _dark++;
                if (colour.V > .659f) _bright++;
            }
            if (RimColour(colour)) CountBorder(new Vector2I(x, y));
        }

        private static bool RimColour(Color c) => c.R >= .61f && c.G >= .458f && c.R > c.B + .094f;

        private void CountBorder(Vector2I texel)
        {
            int side = texel switch
            {
                { X: >= 8 and < 88, Y: < 6 } => 0,
                { X: >= 8 and < 88, Y: >= 50 } => 1,
                { Y: >= 8 and < 48, X: < 6 } => 2,
                { Y: >= 8 and < 48, X: >= 90 } => 3,
                _ => -1
            };
            if (side >= 0) _gold[side]++;
        }
    }

    private readonly record struct SupportPress(DealOrForceGame Game, int Id, bool Touch);

    private async Task VerifySupportAfterPan(DealOrForceGame game, int id, bool touch)
    {
        var globe = game.VerificationGlobe;
        var stage = (globe.VerificationSupportFlat ? "flat" : "globe") + "-support";
        game.ApplySettingChoice(CounterSizes.SupportId, "1.5");
        game.VerificationSelectSupportView(id);
        await Wait(.5);
        var before = globe.VerificationSupportCentre(id);
        CheckSupportImage(globe, id, stage + " settled");
        await VerifyCounterDrag(globe, touch, globe.VerificationDialMotion.HighDetail, stage);
        await Wait(.3);
        await Capture("counter-dials-pan-" + stage);
        var target = globe.VerificationSupportCentre(id);
        Check(before.DistanceTo(target) > 5f, stage + " camera pan changes the projected position");
        CheckSupportImage(globe, id, stage + " after pan");
        await CheckSupportIdle(globe, id, stage);
        var press = new SupportPress(game, id, touch);
        bool desktopMap = !touch && globe.VerificationSupportFlat;
        if (desktopMap) CheckSupportHover(press);
        await TapDisplayedSupport(press, target);
        if (desktopMap) await CheckCoveredSupportHover(game, target);
    }

    private void CheckSupportHover(SupportPress press)
    {
        var globe = press.Game.VerificationGlobe;
        var root = GetTree().Root;
        var panel = root.GetNodeOrNull<PanelContainer>("PersistentHints/PersistentHint");
        var text = TooltipKeeper.VisibleTextFor(globe);
        Check(panel is { Visible: true } && text.Length != 0, "stationary pointer retains the map hint");
        if (panel is null) return;
        var hint = panel.GetGlobalRect();
        if (!globe.VerificationFrontSupport(press.Id, out var quad)) throw new InvalidOperationException("No visible support plate.");
        var toCanvas = root.GetFinalTransform().AffineInverse();
        var counter = new Rect2(toCanvas * quad[0], Vector2.Zero);
        foreach (var corner in quad) counter = counter.Expand(toCanvas * corner);
        var label = panel.GetChild(0) as Label;
        Check(label?.Text == text && label.GetVisibleLineCount() == label.GetLineCount(),
            "the displayed map hint keeps its complete translated text");
        Check(panel.MouseFilter == Control.MouseFilterEnum.Ignore && !hint.Intersects(counter) &&
            root.GetVisibleRect().Grow(1).Encloses(hint), $"support {counter} stays clear of the passive hint {hint}");
    }

    private async Task CheckCoveredSupportHover(DealOrForceGame game, Vector2 target)
    {
        // Leave the pointer still. The top window must own its hover without
        // sending any simulated input through it to a support formation.
        game.VerificationOpenDiplomacy("DEU");
        try
        {
            await Wait(.7);
            var position = game.VerificationGlobe.GetGlobalTransformWithCanvas() * target;
            Check(game.VerificationReadinessPointerTooltip(position).Length == 0 &&
                TooltipKeeper.VisibleTextFor(game.VerificationGlobe).Length == 0,
                "diplomacy blocks the map tooltip at the selected formation");
        }
        finally { game.Call("CloseDiplomacyScreen"); }
    }

    private async Task CheckSupportIdle(GlobePresentation globe, int id, string stage)
    {
        var before = globe.VerificationSupportIdle;
        var centre = globe.VerificationSupportCentre(id);
        // More than four maximum idle redraw periods. No input, explicit redraw or camera snap.
        await Wait(1.2);
        var after = globe.VerificationSupportIdle;
        var frames = after.Frame - before.Frame;
        var redraws = after.Requested - before.Requested;
        var drift = centre.DistanceTo(globe.VerificationSupportCentre(id));
        GD.Print($"SUPPORT_IDLE {stage} frames={frames} redraws={redraws} " +
            $"wake={before.Wake}->{after.Wake} throttled={after.Throttled} pending={after.Pending} drift={drift}");
        Check(!after.Pending && drift < 1f, stage + " settled support plate stays put without input");
        if (after.Throttled && frames >= 20)
            Check(redraws < frames, stage + " support layout does not redraw on every idle frame");
        CheckSupportImage(globe, id, stage + " after idle");
    }

    private async Task TapDisplayedSupport(SupportPress press, Vector2 target)
    {
        var (game, id, touch) = press;
        var globe = game.VerificationGlobe;
        var viewport = globe.GetViewport();
        var position = globe.GetGlobalTransformWithCanvas() * target;
        var picked = -1;
        void Observe(SupportFormation f) => picked = f.Id;
        globe.SupportPicked += Observe;
        try
        {
            viewport.PushInput(new InputEventMouseMotion { Position = position }, true);
            foreach (bool down in new[] { true, false })
            {
                if (touch) Input.ParseInputEvent(new InputEventScreenTouch { Index = 0,
                    Position = viewport.GetFinalTransform() * position, Pressed = down });
                else viewport.PushInput(new InputEventMouseButton { Position = position, ButtonIndex = MouseButton.Left,
                    Pressed = down, ButtonMask = down ? MouseButtonMask.Left : 0 }, true);
            }
            await Wait(.4);
            var view = game.VerificationSupportSelection();
            Check(picked == id && view.Open && view.Selected == 1, $"real input at {position} reaches support {id} got {picked}");
        }
        finally
        {
            globe.SupportPicked -= Observe;
            game.VerificationClearSupport();
            game.VerificationCloseSupport();
            await Wait(.25);
        }
    }
}

public sealed partial class GlobePresentation
{
    internal (ulong Frame, ulong Wake, ulong Requested, bool Throttled, bool Pending) VerificationSupportIdle =>
        (Engine.GetProcessFrames(), _turboLastWakeProcessFrame, MapRedrawsRequested,
            _turboThrottlingActive, _counterLayoutPending);

    internal bool VerificationSupportFlat => _flatMap;
    internal Vector2 VerificationSupportCentre(int id) =>
        _camera.UnprojectPosition(_supportMapMarkers[id].Plate.GlobalPosition);

    private bool IsTopSupport(Vector2 point, int id)
    {
        if (TryPickBattle(point, out _)) return false;
        if (TryPickArmyStack(point, out _) || TryPickFleet(point, out _)) return false;
        return TryPickSupport(point, out var actual) && actual.Id == id;
    }

    private readonly record struct ProjectedSupport(Sprite3D Plate, Camera3D Camera)
    {
        public Vector2 Pixel(Vector2 offset)
        {
            var rect = Plate.GetItemRect();
            var p = (rect.GetCenter() + rect.Size * offset * .5f) * Plate.PixelSize;
            return Camera.UnprojectPosition(Plate.GlobalTransform * new Vector3(p.X, p.Y, 0));
        }

        public Vector2[] Corners(Transform2D frame) => new[]
        {
            frame * Pixel(new Vector2(-1, 1)), frame * Pixel(Vector2.One),
            frame * Pixel(-Vector2.One), frame * Pixel(new Vector2(1, -1))
        };

        public Vector2[] HitPoints(Vector2 centre) => new[]
        {
            centre, Pixel(Vector2.Left * .94f), Pixel(Vector2.Right * .94f),
            Pixel(Vector2.Up * .94f), Pixel(Vector2.Down * .94f)
        };
    }

    private bool ArmyCoversSupport(Rect2 room) =>
        _armyStacks.Values.Any(m => TryCounterScreenRoom(m.Plate, out var at) && at.Intersects(room));

    internal bool VerificationFrontSupport(int id, out Vector2[] quad)
    {
        quad = null;
        if (!_supportMapMarkers.TryGetValue(id, out var marker)) return false;
        var plate = marker.Plate;
        if (!TryCounterScreenRoom(plate, out var room)) return false;
        var view = new ProjectedSupport(plate, _camera);
        quad = view.Corners(GetViewport().GetFinalTransform() * GetGlobalTransformWithCanvas());
        var centre = view.Pixel(Vector2.Zero);
        var anchor = _camera.UnprojectPosition(marker.Node.GlobalPosition);
        bool overlap = ArmyCoversSupport(room);
        var hits = view.HitPoints(centre);
        var first = hits.Count(point => IsTopSupport(point, id));
        bool placed = centre.DistanceTo(anchor + marker.DisplayOffset) < 1;
        bool depth = !plate.NoDepthTest && !marker.Readiness.NoDepthTest;
        GD.Print($"SUPPORT_FRONT flat={_flatMap} room={room} base={anchor} offset={marker.DisplayOffset} top={first}/5 " +
            $"army={overlap} placed={placed} depth={depth} faded={marker.DisplayFaded} draws={MapRedrawsRequested}");
        return !overlap && placed && depth && !marker.DisplayFaded && first == hits.Length;
    }
}
