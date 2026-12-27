// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;
using RegionInkKernel = DealOrForce.Simulation.Kernels.NativeRegionInk;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyRegionInk(DealOrForceGame game)
    {
        await ConfigureVerificationWindow();
        game.VerificationPause();
        var globe = game.VerificationMapControl;
        var world = game.VerificationWorld;
        var language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
        if (language is "english" or "russian")
        {
            Loc.Language = language;
            game.Call("RefreshLocalisedText");
        }
        var fingerprint = CampaignFingerprint.Of(world);
        var saved = RegionInkKernel.Enabled;
        var available = RegionInkKernel.Available;
        if (System.Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
            Check(available, "region ink module available");
        try
        {
            var names = 0;
            foreach (var (id, flat, latitude, longitude, distance) in new[]
            {
                ("europe", false, 51f, 19f, 8.3f),
                ("pacific", true, 39f, 172f, 1.8f),
                ("india", false, 22f, 79f, 7.6f),
                ("baltic", true, 55f, 17f, 1.5f),
                ("sahara", false, 22f, 10f, 8f),
                ("africa", true, 13f, 5f, 2.15f)
            })
            {
                game.VerificationContinuityView(flat, latitude, longitude, distance);
                if (flat) globe.VerificationInkZoom(distance);
                await Wait(.7);
                var until = Time.GetTicksMsec() + 12000;
                while (!game.VerificationCountryLabelReady && Time.GetTicksMsec() < until) await Wait(.12);
                Check(game.VerificationCountryLabelReady, id + " country positions have settled");
                var check = globe.VerificationInkTrial(id, available);
                Check(check.Equivalent, id + " selected names, opacity, projection and reserved outlines agree");
                Check(check.Finite, id + " projections stay finite");
                Check(check.Stable, id + " region names keep their label and projected scale after a reordering");
                names += check.Letters;
                await Capture("region-ink-" + id);
            }
            Check(names > 0, "regional labels were actually painted");
            Check(CampaignFingerprint.Of(world) == fingerprint, "projection does not affect the simulation");
        }
        finally { RegionInkKernel.Enabled = saved; }
    }
}

public sealed partial class GlobePresentation
{
    internal void VerificationInkZoom(float distance)
    {
        _targetFlatZoom = _flatZoom = distance;
        ApplyCamera();
    }

    internal (bool Equivalent, bool Finite, int Letters, bool Stable) VerificationInkTrial(string name, bool available)
    {
        void Repaint(double elapsed)
        {
            _regionVisSettled = false;
            _regionLastProcessFrame = ulong.MaxValue;
            _regionLastDeltaFrame = ulong.MaxValue;
            UpdateRegionLabels(elapsed);
        }

        string[] Titles() => _regionSlotStates.Take(_regionLastUsed).Select(item => item.Text).ToArray();
        void Restore(Dictionary<int, float> values)
        {
            _regionAlphas.Clear();
            foreach (var (key, value) in values) _regionAlphas[key] = value;
        }

        // Four independent paths: Godot or a captured camera for the centres,
        // C# or Rust for the bounds, collisions and fade.
        void Lane(int i)
        {
            _verifyEngineRegionProjection = i < 2;
            RegionInkKernel.Enabled = (i & 1) != 0;
        }

        var equivalent = true;
        var finite = true;
        var discrepancy = 0f;
        var calls = RegionInkKernel.Runs;
        var labels = 0;
        var expected = new Dictionary<int, float>(_regionAlphas);
        foreach (var delta in new[] { .0167, .05, .5 })
        {
            Lane(0);
            Restore(expected);
            Repaint(delta);
            var titles = Titles();
            var alpha = _regionAlphas.ToArray();
            var boxes = _regionTaken.ToArray();

            foreach (var lane in new[] { 1, 2, 3 })
            {
                Lane(lane);
                Restore(expected);
                Repaint(delta);
                labels += _regionLastUsed;
                equivalent &= titles.SequenceEqual(Titles()) && alpha.SequenceEqual(_regionAlphas) &&
                    boxes.Length == _regionTaken.Count;
                for (int j = 0; j < Math.Min(boxes.Length, _regionTaken.Count); j++)
                {
                    var rect = _regionTaken[j];
                    finite &= rect.Position.IsFinite() && rect.Size.IsFinite();
                    discrepancy = Math.Max(discrepancy, Math.Max(rect.Position.DistanceTo(boxes[j].Position),
                        rect.Size.DistanceTo(boxes[j].Size)));
                }
                equivalent &= discrepancy <= .02f;
            }
            expected = new Dictionary<int, float>(_regionAlphas);
        }
        if (available && labels > 0) equivalent &= RegionInkKernel.Runs > calls;

        // A change in the visible set shifts most items by one slot in the
        // priority list. Permuting the pool reproduces this without changing
        // the scene, zoom, collisions, or the choice of localized names.
        var stable = true;
        if (_regionLastUsed > 1)
        {
            Repaint(.5);
            var old = _regionLabelPool.Take(_regionLastUsed).ToDictionary(node => node, node => node.Text);
            _regionLabelPool.Reverse(0, _regionLastUsed);
            _regionSlotStates.Reverse(0, _regionLastUsed);
            Repaint(.5);
            var rebound = 0;
            var scaleErrors = 0;
            for (int i = 0; i < _regionLastUsed; i++)
            {
                var label = _regionLabelPool[i];
                var data = _regionSlotStates[i];
                if (!label.Visible || !old.TryGetValue(label, out string title) || title != label.Text) rebound++;
                if (!label.Scale.IsEqualApprox(Vector3.One * data.Scale)) scaleErrors++;
            }
            GD.Print($"REGION_REUSE {name} visible={_regionLastUsed} rebound={rebound} wrong_scale={scaleErrors}");
            stable = _regionLastUsed == old.Count && rebound == 0 && scaleErrors == 0;
        }

        // Rotate a frozen view through all four paths in balanced rounds. Charge the complete region pass,
        // including text lookup, projection buffers, collision and node updates.
        var timings = new List<double>[4] { new(48), new(48), new(48), new(48) };
        var allocated = new long[4];
        foreach (var mode in new[] { 0, 1, 3, 2,   1, 2, 0, 3,   2, 3, 1, 0,   3, 0, 2, 1 })
        {
            Lane(mode);
            Repaint(.05);
            var initial = GC.GetAllocatedBytesForCurrentThread();
            for (var k = 0; k < 12; k++)
            {
                var stamp = Stopwatch.GetTimestamp();
                Repaint(.05);
                var cost = Stopwatch.GetElapsedTime(stamp).TotalMicroseconds;
                var after = GC.GetAllocatedBytesForCurrentThread();
                allocated[mode] += after - initial;
                timings[mode].Add(cost);
                initial = GC.GetAllocatedBytesForCurrentThread();
            }
        }
        _verifyEngineRegionProjection = false;
        for (var lane = 0; lane < timings.Length; lane++)
        {
            var values = timings[lane];
            values.Sort();
            GD.Print(FormattableString.Invariant(
                $"REGION_INK view={name} flat={_flatMap} candidates={_regionFrustumCandidates.Count} shown={_regionLastUsed} requested={lane & 1} sampled={lane >= 2} available={available} total_calls={RegionInkKernel.Runs - calls} samples={values.Count} median_us={(values[23] + values[24]) / 2:F3} p95_us={values[45]:F3} bytes={allocated[lane] / values.Count} worst_pixels={discrepancy:F5}"));
        }
        return (equivalent, finite, labels, stable);
    }
}
