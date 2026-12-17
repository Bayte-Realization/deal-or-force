using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>Compare attachment on the same raster, with a freshly built world per pass.</summary>
internal static class HistoricalMapReport
{
    [SimBenchReport("--historical-map-profile", SimBenchPhase.BeforeMap,
        Description = "Compare sequential and indexed historical region cuts, including save/reload. Optional pair count.")]
    public static int Run(SimBenchContext ctx)
    {
        var entry = ScenarioLibrary.Find(ctx.Arg("--scenario") ?? "1619");
        if (entry is null || ctx.Campaign.ScenarioFlags?.Contains(ScenarioWorld.AuthoritativeProvinces) != true ||
            ctx.Has("--load") || ctx.Has("--define") || ctx.Has("--calendar"))
        {
            Console.WriteLine("Use --scenario 1619 or --scenario 1854 with --map-pack <id> on a fresh world.");
            return 2;
        }
        int pairs = Math.Clamp(ctx.IntArg("--historical-map-profile", 1), 1, 10);
        var time = Stopwatch.StartNew();
        MapRasterCatalog.ResetCatalog();
        HydrologyCatalog.ResetCatalog();
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var map, out var error))
            throw new InvalidOperationException(error);
        var wet = MapRasterCatalog.TryLoadHydrology(WorldMapSource.Width, WorldMapSource.Height, out var water, out _);
        Console.WriteLine($"MAP_INPUT map={MapCatalog.ActiveMapId} provinces={map.ProvinceCount} hydrology={wet} load_ms={time.Elapsed.TotalMilliseconds:F2}");
        ProvinceTopology Copy()
        {
            var result = map.CloneForOverrides();
            if (wet) result.AttachHydrology(water);
            return result;
        }

        Snapshot baseline = null;
        ulong? beforeReference = null;
        var previous = ScenarioCatalog.BuildTimings;
        try
        {
            for (int pass = 0; pass < pairs * 2; pass++)
            {
                // ABBA cancels a consistent advantage for the second member of a pair.
                bool indexed = pass % 4 is 1 or 2;
                var phases = new List<(string Phase, double Milliseconds)>();
                ScenarioCatalog.BuildTimings = phases;
                time.Restart();
                var c = ScenarioLibrary.Create(entry, ctx.Seed);
                if (entry.WorldFile.Length == 0) c.MapId = ctx.Campaign.MapId;
                time.Stop();
                ScenarioCatalog.BuildTimings = previous;
                Console.WriteLine($"MAP_BUILD pass={pass + 1} indexed={indexed} ms={time.Elapsed.TotalMilliseconds:F2} " +
                    string.Join(" ", phases.Select(p => $"{p.Phase.Replace(' ', '_')}={p.Milliseconds:F2}")));
                var before = CampaignFingerprint.Of(c);
                beforeReference ??= before;
                c.AttachProvinceTopologyMeasured(Copy(), indexed, Console.WriteLine);
                var picture = new Snapshot(c);
                baseline ??= picture;
                bool same = before == beforeReference && baseline.Same(picture);
                Console.WriteLine($"MAP_RESULT pass={pass + 1} indexed={indexed} before={before:X16} after={picture.Fingerprint:X16} " +
                    $"rng={c.Random.State} regions={c.States.Count} equal={same}");
                if (!same) return 1;
                if (pass != 1) continue;

                var back = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
                if (!back.Success) throw new InvalidOperationException(back.Warning);
                back.Campaign.AttachProvinceTopologyMeasured(Copy(), true, Console.WriteLine);
                var restored = new Snapshot(back.Campaign);
                bool loaded = baseline.Same(restored);
                Console.WriteLine($"MAP_RELOAD map={back.Campaign.MapId} after={restored.Fingerprint:X16} equal={loaded}");
                if (!loaded)
                {
                    Console.WriteLine($"MAP_DIFF {baseline.Difference(restored)} {BenchChecks.WhatDiffers(c, back.Campaign)}");
                    Console.WriteLine($"MAP_SAVE_DIFF {BenchChecks.SnapshotDifferences(c, back.Campaign)}");
                    return 1;
                }
            }
        }
        finally { ScenarioCatalog.BuildTimings = previous; }
        return 0;
    }

    // Include IDs, labels, assignments and raw province maps in addition to
    // the simulation fingerprint. A correct population can hide a renamed cut.
    private sealed class Snapshot(Campaign world)
    {
        public readonly ulong Fingerprint = CampaignFingerprint.Of(world);
        private readonly uint _rng = world.Random.State;
        private readonly ushort[] _regions = world.ProvinceMap.ProvinceToState;
        private readonly ushort[] _owners = world.ProvinceMap.ProvinceToNation;
        private readonly ushort[] _control = world.ProvinceController;
        private readonly (int, int, string, string, long)[] _states = world.States
            .Select(s => (s.MapIndex, s.NationMapIndex, s.Id, s.Name, s.Population)).ToArray();
        private readonly int[] _armies = world.Armies.Select(a => a.StateMapIndex).ToArray();

        public bool Same(Snapshot other) => Fingerprint == other.Fingerprint && _rng == other._rng &&
            _regions.AsSpan().SequenceEqual(other._regions) && _owners.AsSpan().SequenceEqual(other._owners) &&
            _control.AsSpan().SequenceEqual(other._control) && _states.SequenceEqual(other._states) &&
            _armies.AsSpan().SequenceEqual(other._armies);

        public string Difference(Snapshot other) =>
            $"rng={_rng == other._rng} regions={_regions.AsSpan().SequenceEqual(other._regions)} owners={_owners.AsSpan().SequenceEqual(other._owners)} " +
            $"control={_control.AsSpan().SequenceEqual(other._control)} states={_states.SequenceEqual(other._states)} armies={_armies.AsSpan().SequenceEqual(other._armies)}";
    }
}
