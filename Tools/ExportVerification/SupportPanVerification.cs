using Godot;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DealOrForce;

public partial class ExportVerification
{
    // The normal run isolates cached ink. The optional reflow run also
    // catches slot changes while the camera is in motion.
    private async Task VerifySupportPan(GlobePresentation globe, int firstId, bool flat,
        float latitude, float longitude, float distance)
    {
        var drawn = new Dictionary<int, GlobePresentation.SupportTether>();
        var live = new Dictionary<int, GlobePresentation.SupportTether>();
        var before = new Dictionary<int, GlobePresentation.SupportTether>();
        var idle = globe.IsProcessing();
        int frames = 0, pairs = 0, missed = 0, redraws = 0;
        float worst = 0, drift = 0, movement = 0;
        var repeatLayout = System.Environment.GetEnvironmentVariable("DOF_SUPPORT_REFLOW") == "1";
        void RecordInk()
        {
            globe.VerificationSupportTethers(firstId, drawn);
            redraws++;
        }
        globe.Draw += RecordInk;
        try
        {
            // Isolate the same per-frame pass used when the simulation owns
            // the world. The staggered placement pass can otherwise mask lag.
            globe.SetProcess(false);
            globe.QueueRedraw();
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            globe.VerificationSupportTethers(firstId, before);
            for (int step = 1; step <= 24; ++step)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                float pan = (step <= 12 ? step : 24 - step) * .028f;
                globe.VerificationSupportCamera(latitude + pan * .4f, longitude + pan, distance);
                if (repeatLayout) globe.VerificationRepeatSupportLayout();
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                globe.VerificationSupportTethers(firstId, live);
                frames++;
                foreach (var (id, current) in live)
                {
                    if (!drawn.TryGetValue(id, out var shown) || !before.TryGetValue(id, out var previous))
                    {
                        missed++;
                        continue;
                    }
                    pairs++;
                    var error = Math.Max(current.Anchor.DistanceTo(shown.Anchor), current.End.DistanceTo(shown.End));
                    worst = Math.Max(worst, error);
                    var travel = current.Anchor - previous.Anchor;
                    var shift = (current.End - previous.End - travel).Length();
                    if (shift >= 1 && shift > drift)
                        GD.Print($"SUPPORT_JUMP id={id} step={step} delta={shift:F2} before={previous} after={current}");
                    drift = Math.Max(drift, shift);
                    movement += travel.Length();
                }
                (before, live) = (live, before);
            }
        }
        finally
        {
            globe.Draw -= RecordInk;
            globe.SetProcess(idle);
        }
        GD.Print(FormattableString.Invariant($"SUPPORT_PAN flat={flat} distance={distance} frames={frames} draws={redraws} comparisons={pairs} missing={missed} movement={movement:F2} worst={worst:F3} relative={drift:F3}"));
        Check(pairs == frames * 3 && missed == 0 && movement > 1,
            "all three displaced formations stay visible on every moving frame");
        Check(worst < .5f && drift < 1f, "base and connector meet the projected plate throughout the camera reversal");
    }
}

public sealed partial class GlobePresentation
{
    internal readonly record struct SupportTether(Vector2 Anchor, Vector2 End,
        Vector2 DisplayOffset, Vector3 Local, float Scale, Vector2 Size, float PixelsPerUnit);

    internal void VerificationSupportTethers(int first, Dictionary<int, SupportTether> result)
    {
        result.Clear();
        for (var id = first; id < first + 3; id++)
            if (_supportMapMarkers.TryGetValue(id, out var marker) && _supportLeaders.Contains(marker) &&
                TrySupportLeader(marker, out var anchor, out var end) && anchor.DistanceTo(end) is >= 3 and <= 210)
                result.Add(id, new(anchor, end, marker.DisplayOffset, marker.Plate.Position,
                    marker.Node.Scale.X, marker.Plate.Texture.GetSize(), ProjectedPlateUnit(marker.Plate.GlobalPosition)));
    }

    // Measure the camera, not the tether. Even with unchanged node scale, the same
    // world-space attachment projects to more pixels as the camera moves closer.
    private float ProjectedPlateUnit(Vector3 centre)
    {
        var endpoint = centre + _camera.GlobalTransform.Basis.X * .01f;
        return _camera.UnprojectPosition(endpoint).DistanceTo(_camera.UnprojectPosition(centre)) * 100;
    }

    internal void VerificationSupportCamera(float lat, float lon, float distance)
    {
        FocusOn(lat, lon, distance);
        _yaw = _targetYaw;
        _pitch = _targetPitch;
        _flatX = _targetFlatX;
        _flatY = _targetFlatY;
        ApplyCamera();
        SyncCameraLockedMapOverlays(1.0 / 60.0, CurrentRenderSnapshot());
    }
}
