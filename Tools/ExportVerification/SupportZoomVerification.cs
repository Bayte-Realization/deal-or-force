// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifySupportReturn(DealOrForceGame game, int province)
    {
        var centre = game.VerificationWorld.ProvinceMap.CenterOf(province);
        var opposite = centre.Longitude > 0 ? centre.Longitude - 180 : centre.Longitude + 180;
        game.VerificationContinuityView(false, -centre.Latitude, opposite, 5.35f);
        await Wait(.72);
        Check(game.VerificationSupportSelection() is (true, 1, false, false),
            "turning away hides the range mesh without dropping selection");
        game.VerificationContinuityView(false, centre.Latitude, centre.Longitude, 5.35f);
        await Wait(.72);
        Check(game.VerificationSupportSelection() is (true, 1, true, true),
            "the paused globe restores range ink without another click");
        await Capture("support-reappeared");
    }

    private async Task VerifySupportZoom(GlobePresentation globe, int firstId, float latitude, float longitude)
    {
        // A scale update can arrive between two layout passes. Inspect that frame before
        // the next collision pass can hide a one-frame jump back to the province centre.
        globe.VerificationContinuityView(false, latitude, longitude, 6.60f);
        await Wait(.45);
        globe.VerificationRefreshSupportLayout();
        await Wait(.12);
        var initial = new Dictionary<int, GlobePresentation.SupportTether>();
        var moving = new Dictionary<int, GlobePresentation.SupportTether>();
        globe.VerificationSupportTethers(firstId, initial);
        Check(initial.Count == 3, "three displaced zoom anchors");
        var processing = globe.IsProcessing();
        try
        {
            globe.SetProcess(false);
            foreach (var distance in new[] { 6.40f, 6.60f, 6.40f, 6.60f })
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                globe.VerificationSupportTethers(firstId, initial);
                globe.VerificationScaleSupport(latitude, longitude, distance);
                globe.VerificationSupportTethers(firstId, moving);
                Check(globe.VerificationSupportLens(firstId), "the three plates use the current camera scale before layout");
                Check(initial.Count == 3 && moving.Count == 3, $"every displaced formation has a leader at {distance}");
                CheckSupportSlots(initial, moving, distance);
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            }
            await VerifyZoomLayout(globe, firstId, (latitude, longitude), (Steps: 20, MaxShift: 6));
            await VerifyZoomLayout(globe, firstId, (latitude, longitude), (Steps: 2, MaxShift: 12));
        }
        finally { globe.SetProcess(processing); }
    }

    private async Task VerifyZoomLayout(GlobePresentation globe, int firstId,
        (float Latitude, float Longitude) centre, (int Steps, float MaxShift) sweep)
    {
        var steps = sweep.Steps;
        var prior = new Dictionary<int, GlobePresentation.SupportTether>();
        var current = new Dictionary<int, GlobePresentation.SupportTether>();
        globe.VerificationRepeatSupportLayout();
        globe.VerificationSupportTethers(firstId, prior);
        float worst = 0;
        int pairs = 0;
        for (int step = 1; step <= steps; step++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            float distance = 6.60f - .40f * Math.Min(step, steps - step) / steps;
            globe.VerificationScaleSupport(centre.Latitude, centre.Longitude, distance);
            globe.VerificationRepeatSupportLayout();
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            var audit = globe.VerificationSupportAudit();
            Check(audit is { Visible: >= 3, Misplaced: 0, Crowded: 0, Overlaps: 0, Unpickable: 0 },
                $"support cards remain separate and selectable at {distance:F2} {audit}");
            globe.VerificationSupportTethers(firstId, current);
            foreach (var (id, marker) in current)
            {
                if (!prior.TryGetValue(id, out var from)) continue;
                var shift = (marker.End - marker.Anchor - (from.End - from.Anchor)).Length();
                if (shift > 3 && shift > worst)
                    GD.Print($"SUPPORT_ZOOM_STEP step={step} id={id} shift={shift:F2} slot={from.DisplayOffset} -> {marker.DisplayOffset}");
                worst = Math.Max(shift, worst);
                pairs++;
            }
            (current, prior) = (prior, current);
        }
        GD.Print(FormattableString.Invariant($"SUPPORT_ZOOM steps={steps} pairs={pairs} worst={worst:F3}"));
        Check(pairs == steps * 3 && worst < sweep.MaxShift,
            $"all leaders stay on their side throughout a {steps}-frame zoom reversal");
    }

    private void CheckSupportSlots(Dictionary<int, GlobePresentation.SupportTether> before,
        Dictionary<int, GlobePresentation.SupportTether> after, float distance)
    {
        foreach (var (id, first) in before)
        {
            if (!after.TryGetValue(id, out var current)) continue;
            var proportional = current.Scale * current.PixelsPerUnit / (first.Scale * first.PixelsPerUnit);
            var relative = current.End - current.Anchor - (first.End - first.Anchor) * proportional;
            GD.Print(FormattableString.Invariant(
                $"SUPPORT_SCALE id={id} distance={distance:F2} ratio={proportional:F4} offset={current.DisplayOffset.Length():F2} residual={relative.Length():F3}"));
            Check(first.DisplayOffset.IsEqualApprox(current.DisplayOffset) && current.Local != Vector3.Zero,
                "zoom preserves the displaced slot until layout checks for a collision");
            Check(relative.Length() < 1f, "the connector follows the plate within one projected pixel");
        }
    }
}

public sealed partial class GlobePresentation
{
    internal bool VerificationSupportLens(int firstId)
    {
        for (int id = firstId; id < firstId + 3; id++)
            if (!_supportMapMarkers.TryGetValue(id, out var marker) ||
                MathF.Abs(marker.Node.Scale.X - SurfaceCounterWidth(marker.Node, "support")) > .000012f)
                return false;
        return true;
    }

    internal void VerificationScaleSupport(float lat, float lon, float distance)
    {
        VerificationContinuityView(false, lat, lon, distance);
        SyncCameraLockedMapOverlays(1.0 / 60.0, CurrentRenderSnapshot());
    }
}
