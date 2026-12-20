// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Tools;

/// <summary>Two independent worlds from one save. Alternate the first runner
/// every week to spread clock and GC noise. Do not time map setup, saves,
/// fingerprint calculation or logging as part of a simulation day.</summary>
internal static class IndustryParityReport
{
    [SimBenchReport("--industry-parity", SimBenchPhase.PostOpening, Order = 9380,
        Description = "DAYS SEED --industry-parity. Compare two copies of a save with the new Rust paths off/on, after 14 warm days.")]
    public static int Run(SimBenchContext ctx)
    {
        const uint required = NativeKernelsLoader.CapHarbours | NativeKernelsLoader.CapSeaGraph |
            NativeKernelsLoader.CapLogisticsTrace | NativeKernelsLoader.CapRegionAlienation;
        var map = ctx.Campaign.ProvinceMap;
        if (map is null || !NativeKernelsLoader.HasCapability(required) ||
            !NativeKernelsLoader.EnableSeaGraph || !NativeKernelsLoader.EnableWartimeGraphDefault)
        {
            Console.Error.WriteLine("Requires a province map and Rust with sea, supply and regional identity enabled.");
            return 2;
        }

        var prior = (NativeKernelsLoader.EnableHarbours, NativeKernelsLoader.EnableLogisticsCoasts,
            NativeKernelsLoader.EnableLogisticsTrace, NativeKernelsLoader.EnableRegionAlienation);
        static void Select(bool enabled)
        {
            NativeKernelsLoader.EnableHarbours = enabled;
            NativeKernelsLoader.EnableLogisticsCoasts = enabled;
            NativeKernelsLoader.EnableLogisticsTrace = false;
            NativeKernelsLoader.EnableRegionAlienation = enabled;
        }

        try { return RunPaired(ctx, Select, "INDUSTRY"); }
        finally
        {
            (NativeKernelsLoader.EnableHarbours, NativeKernelsLoader.EnableLogisticsCoasts,
                NativeKernelsLoader.EnableLogisticsTrace, NativeKernelsLoader.EnableRegionAlienation) = prior;
        }
    }

    [SimBenchReport("--simulation-parity", SimBenchPhase.PostOpening, Order = 9391,
        Description = "DAYS SEED --simulation-parity. Replay the same weeks with the configured diplomacy, movement and cohort kernels off/on.")]
    public static int Simulation(SimBenchContext ctx)
    {
        var kindred = NativeKernelsLoader.EnableKindredRegions;
        var people = NativeKernelsLoader.EnableMovementPeople;
        var cohorts = NativeKernelsLoader.EnableCohortMerge;
        var review = NativeKernelsLoader.EnableOpinionReview;
        uint requested = (kindred ? NativeKernelsLoader.CapKindredRegions : 0u)
            | (people ? NativeKernelsLoader.CapMovementPeople : 0u)
            | (cohorts ? NativeKernelsLoader.CapCohortMerge : 0u)
            | (review ? NativeKernelsLoader.CapOpinionReview : 0u);
        if (ctx.Campaign.ProvinceMap == null || requested == 0 || !NativeKernelsLoader.HasCapability(requested))
        {
            Console.Error.WriteLine("Requires a province map and the selected Rust modules.");
            return 2;
        }
        Console.WriteLine($"SIMULATION_KERNELS kindred={kindred} people={people} cohorts={cohorts} review={review}");
        void Select(bool enabled)
        {
            NativeKernelsLoader.EnableKindredRegions = enabled && kindred;
            NativeKernelsLoader.EnableMovementPeople = enabled && people;
            NativeKernelsLoader.EnableCohortMerge = enabled && cohorts;
            NativeKernelsLoader.EnableOpinionReview = enabled && review;
        }
        try { return RunPaired(ctx, Select, "SIMULATION"); }
        finally { Select(true); }
    }

    [SimBenchReport("--diplomacy-census-parity", SimBenchPhase.PostOpening, Order = 9392,
        Description = "DAYS SEED --diplomacy-census-parity. Compare the configured census, peace, passage and social kernels off/on.")]
    public static int DiplomacyCensus(SimBenchContext ctx)
    {
        var census = NativeKernelsLoader.EnableDemographyCensus;
        var peace = NativeKernelsLoader.EnablePeaceAnchors;
        var passage = NativeKernelsLoader.EnablePassage;
        var social = NativeKernelsLoader.EnableSocialPlan;
        uint requested = (census ? NativeKernelsLoader.CapDemographyCensus : 0u)
            | (peace ? NativeKernelsLoader.CapPeaceAnchors : 0u)
            | (passage ? NativeKernelsLoader.CapPassage : 0u)
            | (social ? NativeKernelsLoader.CapSocialPlan : 0u);
        if (ctx.Campaign.ProvinceMap == null || requested == 0 || !NativeKernelsLoader.HasCapability(requested))
        {
            Console.Error.WriteLine("Requires a province map and the selected Rust modules.");
            return 2;
        }
        Console.WriteLine($"DIPLOMACY_CENSUS_KERNELS census={census} peace={peace} passage={passage} social={social}");
        void Select(bool enabled)
        {
            NativeKernelsLoader.EnableDemographyCensus = enabled && census;
            NativeKernelsLoader.EnablePeaceAnchors = enabled && peace;
            NativeKernelsLoader.EnablePassage = enabled && passage;
            NativeKernelsLoader.EnableSocialPlan = enabled && social;
        }
        try { return RunPaired(ctx, Select, "DIPLOMACY_CENSUS"); }
        finally { Select(true); }
    }

    [SimBenchReport("--supply-parity", SimBenchPhase.PostOpening, Order = 9393,
        Description = "DAYS SEED --supply-parity. Compare managed and native stockpiles and equipment on two copies of a campaign.")]
    public static int Supply(SimBenchContext ctx)
    {
        if (ctx.Campaign.ProvinceMap == null || !ctx.Campaign.Defines.StrategicStockpilesEnabled ||
            !NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapStockpiles | NativeKernelsLoader.CapEquipment))
        {
            Console.Error.WriteLine("Requires a map, strategic stockpiles and both Rust supply modules.");
            return 2;
        }
        var prior = (NativeKernelsLoader.EnableStockpiles, NativeKernelsLoader.EnableEquipment, NativeKernelsLoader.StockpilesAllSizes);
        static void Select(bool enabled)
        {
            NativeKernelsLoader.EnableStockpiles = enabled;
            NativeKernelsLoader.StockpilesAllSizes = enabled;
            NativeKernelsLoader.EnableEquipment = enabled;
        }
        try { return RunPaired(ctx, Select, "SUPPLY"); }
        finally
        {
            (NativeKernelsLoader.EnableStockpiles, NativeKernelsLoader.EnableEquipment, NativeKernelsLoader.StockpilesAllSizes) = prior;
        }
    }

    [SimBenchReport("--stockpile-check", SimBenchPhase.PostOpening, Order = 9394,
        Description = "DAYS SEED --stockpile-check. Compare each native gain, burn, next stock and coverage bit for bit.")]
    public static int CheckSupplies(SimBenchContext ctx)
    {
        var prior = NativeKernelsLoader.EnableStockpiles;
        var verify = StrategicStockpiles.CheckNativeStockpiles;
        var before = StrategicStockpiles.CheckedStockpileRows;
        try
        {
            NativeKernelsLoader.EnableStockpiles = true;
            StrategicStockpiles.CheckNativeStockpiles = true;
            var c = ctx.Campaign;
            c.IsPaused = false;
            for (var day = 0; day < Math.Max(ctx.Days, 1); day++)
                if (!SimulationReportProgress.TickDay(c, out var issue))
                    throw new InvalidOperationException(issue);
            var checkedRows = StrategicStockpiles.CheckedStockpileRows - before;
            if (checkedRows == 0)
                throw new InvalidOperationException("No native stockpile calculations. Check the library and scenario.");
            Console.WriteLine($"STOCKPILES_EQUAL goods={checkedRows} day={c.ElapsedDays} fingerprint={CampaignFingerprint.Of(c):X16} rng={c.Random.State}");
            return 0;
        }
        finally
        {
            StrategicStockpiles.CheckNativeStockpiles = verify;
            NativeKernelsLoader.EnableStockpiles = prior;
        }
    }

    private static int RunPaired(SimBenchContext ctx, Action<bool> select, string label)
    {
        if (ctx.Days < 1) return 2;
        var map = ctx.Campaign.ProvinceMap!;
        var original = new DemographyCatalog.PrimarySnapshot();
        var folder = Directory.CreateTempSubdirectory("dof-industry-");
        try
        {
            SaveSystem.Save(folder.FullName, "pair", ctx.Campaign, "bench");
            Campaign Load(bool enabled)
            {
                original.Restore();
                select(enabled);
                var restored = SaveSystem.Load(folder.FullName, "pair", "bench");
                var c = restored.Campaign ?? throw new InvalidDataException(restored.Warning);
                c.AttachProvinceTopology(map.CloneForOverrides());
                c.IsPaused = false;
                return c;
            }
            var a = Load(false);
            var primaryA = new DemographyCatalog.PrimarySnapshot();
            var b = Load(true);
            var primaryB = new DemographyCatalog.PrimarySnapshot();
            var off = new List<double>();
            var on = new List<double>();
            var start = a.ElapsedDays;
            void Compare(int day)
            {
                primaryA.Restore();
                var left = CampaignFingerprint.Of(a);
                primaryB.Restore();
                var right = CampaignFingerprint.Of(b);
                if (a.ElapsedDays != day || b.ElapsedDays != day || left != right || a.Random.State != b.Random.State)
                    throw new InvalidOperationException($"Mismatch at {day}: {left:X16}/{right:X16}, RNG {a.Random.State}/{b.Random.State}");
            }
            double Advance(Campaign c, bool enabled, int days)
            {
                var primary = ReferenceEquals(c, a) ? primaryA : primaryB;
                primary.Restore();
                select(enabled);
                long before = Stopwatch.GetTimestamp();
                for (int i = 0; i < days; i++)
                    if (!SimulationReportProgress.TickDay(c, out var problem))
                        throw new InvalidOperationException(problem);
                double elapsed = Stopwatch.GetElapsedTime(before).TotalMilliseconds / days;
                primary.Capture();
                return elapsed;
            }

            Compare(start);
            Advance(a, false, 14);
            Advance(b, true, 14);
            Compare(start + 14);
            // Exclude warm-up, save/load and setup. Zero calls means fallback
            // or no eligible work, not proof of equivalence of that kernel.
            var observe = KernelTelemetry.Enabled && (label == "DIPLOMACY_CENSUS" || label == "SUPPLY");
            var counts = observe ? KernelTelemetry.Snapshot() : null;
            int measured = 0;
            while (measured < ctx.Days)
            {
                int count = Math.Min(7, ctx.Days - measured);
                bool nativeFirst = on.Count % 2 == 0;
                if (nativeFirst) on.Add(Advance(b, true, count));
                off.Add(Advance(a, false, count));
                if (!nativeFirst) on.Add(Advance(b, true, count));
                measured += count;
                Compare(start + 14 + measured);
                Console.WriteLine(FormattableString.Invariant($"{label}_PAIR day={a.ElapsedDays} n={count} native_first={nativeFirst} off_ms_day={off[^1]:F3} on_ms_day={on[^1]:F3}"));
            }
            static double Median(List<double> list)
            {
                list.Sort();
                return (list[(list.Count - 1) / 2] + list[list.Count / 2]) / 2.0;
            }
            if (counts != null)
            {
                foreach (var k in KernelTelemetry.Snapshot())
                {
                    if (label == "SUPPLY" ? k.Id is not (KernelId.Stockpiles or KernelId.EquipmentAllocate) :
                        k.Id is not (KernelId.DemographyCensus or KernelId.PeaceAnchors or KernelId.Passage or KernelId.SocialPlan))
                        continue;
                    var before = counts[(int)k.Id];
                    Console.WriteLine($"{label}_COVERAGE kernel={k.Id} calls={k.Successes - before.Successes} fallbacks={k.Fallbacks - before.Fallbacks}");
                }
            }
            int wins = off.Zip(on, (x, y) => y < x).Count(faster => faster);
            primaryA.Restore();
            Console.WriteLine(FormattableString.Invariant($"{label}_EQUAL days={measured} checks={on.Count + 2} faster={wins}/{on.Count} median_off={Median(off):F3} median_on={Median(on):F3} fingerprint={CampaignFingerprint.Of(a):X16} rng={a.Random.State}"));
            return 0;
        }
        finally
        {
            original.Restore();
            folder.Delete(recursive: true);
        }
    }
}
