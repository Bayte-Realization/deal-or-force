// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Tools;

/// <summary>Exercise the same map and offer scan used by the diplomatic AI.</summary>
internal static class KindredRegionsReport
{
    [SimBenchReport("--kindred-regions-only", SimBenchPhase.PreWarm, Order = 50,
        Description = "Compare kindred purchase borders and signed alliances on a disposable campaign.")]
    public static int Run(SimBenchContext ctx)
    {
        var c = ctx.Campaign;
        var map = c.ProvinceMap ?? throw new InvalidOperationException("Requires a province map.");
        bool previous = NativeKernelsLoader.EnableKindredRegions;
        bool unavailable = NativeKernelsLoader.SimulateUnavailableForTests;
        bool telemetry = KernelTelemetry.Enabled;
        try
        {
            if (!NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapKindredRegions))
                throw new InvalidOperationException("Requires dof_graph_kindred_regions_v1.");
            var batches = Enumerable.Range(1, map.ProvinceCount).Where(p => !map.IsWater(p))
                .GroupBy(p => map.ProvinceToNation[p]).Select(g => (Buyer: g.Key, Provinces: g.ToArray())).ToArray();
            var managed = new HashSet<int>();
            var native = new HashSet<int>();
            long Calls() => KernelTelemetry.Snapshot()[(int)KernelId.GraphKindredRegions].Successes;
            void CompareAll()
            {
                foreach (var (buyer, provinces) in batches)
                {
                    managed.Clear();
                    native.Clear();
                    NativeKernelsLoader.EnableKindredRegions = false;
                    AiStatecraft.CollectKindredRegions(map, provinces, buyer, managed);
                    NativeKernelsLoader.EnableKindredRegions = true;
                    AiStatecraft.CollectKindredRegions(map, provinces, buyer, native);
                    if (!managed.SequenceEqual(native))
                        throw new InvalidOperationException($"Different border order for owner {buyer}.");
                }
            }
            KernelTelemetry.Enabled = true;
            long before = Calls();
            CompareAll();
            int required = batches.Count(b => b.Provinces.Length >= 16);
            if (required == 0 || Calls() != before + required)
                throw new InvalidOperationException("Did not execute all native batches.");
            // Change the live data without changing the graph. Same-day
            // province transfers and destruction must be visible immediately.
            int province = batches.First(b => b.Provinces.Length >= 16).Provinces[0];
            var state = map.ProvinceToState[province];
            var country = map.ProvinceToNation[province];
            bool destroyed = map.DestroyedByProvince[province];
            try
            {
                map.ProvinceToState[province] = ushort.MaxValue;
                map.ProvinceToNation[province] = 0;
                CompareAll();
                map.DestroyedByProvince[province] = true;
                CompareAll();
            }
            finally
            {
                map.ProvinceToState[province] = state;
                map.ProvinceToNation[province] = country;
                map.DestroyedByProvince[province] = destroyed;
            }
            long done = Calls();
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            CompareAll();
            if (Calls() != done) throw new InvalidOperationException("Unavailable native kernel ran.");
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            KernelTelemetry.Enabled = false;
            const int pairs = 11, repeat = 10;
            var times = new[] { new double[pairs], new double[pairs] };
            for (int pair = -4; pair < pairs; pair++)
            for (int mode = 0; mode <= 1; mode++)
            {
                int arm = (pair + mode) & 1;
                NativeKernelsLoader.EnableKindredRegions = arm == 1;
                var start = Stopwatch.GetTimestamp();
                for (int i = 0; i < repeat; i++)
                    foreach (var (buyer, provinces) in batches)
                    {
                        native.Clear();
                        AiStatecraft.CollectKindredRegions(map, provinces, buyer, native);
                    }
                if (pair >= 0) times[arm][pair] = Stopwatch.GetElapsedTime(start).TotalMicroseconds / repeat;
            }
            foreach (var row in times) Array.Sort(row);
            Console.WriteLine(FormattableString.Invariant($"KINDRED_EQUAL map={c.MapId} batches={batches.Length} calls={done-before} managed_us={times[0][5]:F2} native_us={times[1][5]:F2}"));
            CheckAlliances(c);
            return 0;
        }
        finally
        {
            NativeKernelsLoader.EnableKindredRegions = previous;
            NativeKernelsLoader.SimulateUnavailableForTests = unavailable;
            KernelTelemetry.Enabled = telemetry;
        }
    }

    private static void CheckAlliances(Campaign c)
    {
        var nations = c.ActiveNations.Where(n => n.Population > 0 && n.Movement is null).OrderBy(n => n.Id).Take(7).ToArray();
        if (nations.Length < 7) throw new InvalidOperationException("Requires seven countries.");
        var actor = nations[0];
        var rows = nations.Skip(1).Select(n => CampaignDiplomacy.Get(c, actor.Id, n.Id)).ToArray();
        foreach (var r in rows) r.Stance = DiplomaticStance.Neutral;
        c.NoteAllianceChange();
        var scan = new AllianceSystem.OfferScan(c);
        void Check()
        {
            var rebuilt = new AllianceSystem.OfferScan(c);
            foreach (var n in nations)
                if (!scan.Allies(c, n).SequenceEqual(rebuilt.Allies(c, n)))
                    throw new InvalidOperationException($"Alliance scan differs for {n.Tag}.");
        }
        Check();
        foreach (int i in new[] { 2, 0, 1 })
        {
            AllianceSystem.Sign(c, rows[i], actor, nations[i+1]);
            scan.RecordSigned(c, rows[i]);
            Check();
        }
        if (scan.FullScans != 1 || scan.SignedUpdates != 3)
            throw new InvalidOperationException("Repeated single signings triggered a full scan.");
        // Two changes with one notification must invalidate the fast path.
        AllianceSystem.Sign(c, rows[3], actor, nations[4]);
        AllianceSystem.Sign(c, rows[4], actor, nations[5]);
        scan.RecordSigned(c, rows[4]);
        Check();
        rows[0].Stance = DiplomaticStance.Neutral;
        Check();
        if (scan.FullScans != 3 || scan.SignedUpdates != 3)
            throw new InvalidOperationException("A stale alliance snapshot was reused.");
        Console.WriteLine($"ALLIANCES_EQUAL full={scan.FullScans} incremental={scan.SignedUpdates}");
    }
}
