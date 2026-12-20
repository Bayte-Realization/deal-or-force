// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Tools;

/// <summary>Compare the actual settlement gate and the ordered coast survey on a disposable world.</summary>
internal static class PeaceAnchorsReport
{
    [SimBenchReport("--peace-anchors-only", SimBenchPhase.PreWarm, Order = 50,
        Description = "Compare managed and native settlement anchors, occupation thresholds and fallback.")]
    public static int Run(SimBenchContext ctx)
    {
        var c = ctx.Campaign;
        var map = c.ProvinceMap ?? throw new InvalidOperationException("Requires a province map.");
        var control = c.ProvinceController;
        var occupation = c.ProvinceOccupation;
        var threshold = c.Defines.OccupationSecureThreshold;
        var coastal = SeaLanes.CoastalProvinces(map).Where(p => p > 0 && p <= map.ProvinceCount).ToArray();
        if (coastal.Length == 0 || !NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapPeaceAnchors))
            throw new InvalidOperationException("Requires a coastal map and dof_peace_anchors_v1.");
        var flags = new HashSet<ushort>(control);
        var winners = c.Nations.Where(n => n.MapIndex is > 0 and <= ushort.MaxValue &&
            flags.Contains((ushort)n.MapIndex)).ToArray();
        if (winners.Length == 0) throw new InvalidOperationException("No holders on this map.");
        bool previous = NativeKernelsLoader.EnablePeaceAnchors;
        bool unavailable = NativeKernelsLoader.SimulateUnavailableForTests;
        bool telemetry = KernelTelemetry.Enabled;
        bool bridgeheads = c.Defines.PeaceShapeAllowCoastalBridgeheads;
        var held = new int[map.ProvinceToState.Max() + 1];
        var regions = new HashSet<int>();
        var shores = new List<int>();
        var before = CampaignFingerprint.Of(c);
        var rng = c.Random.State;
        long Calls() => KernelTelemetry.Snapshot()[(int)KernelId.PeaceAnchors].Successes;
        void CheckSurvey(Nation winner)
        {
            var owner = winner.MapIndex;
            Array.Clear(held);
            regions.Clear();
            shores.Clear();
            for (int p = 1; p <= map.ProvinceCount; p++)
                if (control[p] == owner) held[map.ProvinceToState[p]]++;
            foreach (int p in coastal)
            {
                if (control[p] == owner && occupation[p] >= threshold)
                    regions.Add(map.ProvinceToState[p]);
                if (map.ProvinceToNation[p] == owner) shores.Add(p);
            }
            var survey = NativePeaceAnchors.Collect(map, owner, control, occupation, threshold, coastal, held.Length);
            if (survey is null || !survey.Held.AsSpan().SequenceEqual(held) ||
                !regions.SequenceEqual(survey.Secured.Take(survey.SecuredCount).Select(n => (int)n)) ||
                !shores.SequenceEqual(survey.Shores.Take(survey.ShoreCount)))
                throw new InvalidOperationException($"Different survey for {owner}.");
        }

        void CheckDecision(Nation winner, int region)
        {
            NativeKernelsLoader.EnablePeaceAnchors = false;
            bool expected = PeaceShape.CanAnchor(c, winner, region);
            NativeKernelsLoader.EnablePeaceAnchors = true;
            if (PeaceShape.CanAnchor(c, winner, region) != expected)
                throw new InvalidOperationException($"Different treaty anchor for {winner.Id} / {region}.");
        }

        try
        {
            c.Defines.PeaceShapeAllowCoastalBridgeheads = true;
            KernelTelemetry.Enabled = true;
            NativeKernelsLoader.EnablePeaceAnchors = true;
            long startCalls = Calls();
            for (int i = 0; i < winners.Length; i++)
            {
                var n = winners[i];
                CheckSurvey(n);
                CheckDecision(n, map.ProvinceToState[coastal[i % coastal.Length]]);
                CheckDecision(n, n.CapitalStateMapIndex);
            }
            if (Calls() - startCalls != 3L * winners.Length)
                throw new InvalidOperationException("Did not execute the native gate for every country.");
            int coast = coastal[0];
            var holder = winners[^1];
            var old = (control[coast], occupation[coast], map.ProvinceToNation[coast]);
            try
            {
                control[coast] = (ushort)holder.MapIndex;
                map.ProvinceToNation[coast] = 0;
                foreach (float value in new[] { MathF.BitDecrement(threshold), threshold, float.NaN })
                {
                    occupation[coast] = value;
                    CheckSurvey(holder);
                    CheckDecision(holder, map.ProvinceToState[coast]);
                }
            }
            finally { (control[coast], occupation[coast], map.ProvinceToNation[coast]) = old; }

            long calls = Calls() - startCalls;
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            CheckDecision(holder, map.ProvinceToState[coast]);
            if (Calls() - startCalls != calls) throw new InvalidOperationException("Missing library ran.");
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            KernelTelemetry.Enabled = false;
            int count = Math.Min(64, winners.Length);
            var times = new[] { new double[11], new double[11] };
            for (int pair = -4; pair < 11; pair++)
            for (int pass = 0; pass < 2; pass++)
            {
                int arm = (pair + pass) & 1;
                NativeKernelsLoader.EnablePeaceAnchors = arm == 1;
                long stamp = Stopwatch.GetTimestamp();
                for (int i = 0; i < count; i++)
                    PeaceShape.CanAnchor(c, winners[i], winners[i].CapitalStateMapIndex);
                if (pair >= 0) times[arm][pair] = Stopwatch.GetElapsedTime(stamp).TotalMicroseconds / count;
            }
            foreach (var timesByArm in times) Array.Sort(timesByArm);
            c.Defines.PeaceShapeAllowCoastalBridgeheads = bridgeheads;
            if (before != CampaignFingerprint.Of(c) || c.Random.State != rng)
                throw new InvalidOperationException("The survey changed the world or RNG.");
            Console.WriteLine(FormattableString.Invariant($"PEACE_ANCHORS_EQUAL map={c.MapId} nations={winners.Length} calls={calls} managed_us={times[0][5]:F2} native_us={times[1][5]:F2}"));
            return 0;
        }
        finally
        {
            c.Defines.PeaceShapeAllowCoastalBridgeheads = bridgeheads;
            NativeKernelsLoader.EnablePeaceAnchors = previous;
            NativeKernelsLoader.SimulateUnavailableForTests = unavailable;
            KernelTelemetry.Enabled = telemetry;
        }
    }
}
