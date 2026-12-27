// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

namespace DealOrForce.Simulation.Kernels;

/// <summary>
/// Fixed kernel identifiers for zero-allocation, thread-safe opt-in FFI telemetry.
/// </summary>
internal enum KernelId
{
    // NativeDiplomacyKernels
    DipScorePairs = 0,
    DipEvalReasonDecay,
    DipEvalPartners,
    DipAiPairScore,

    // NativeEconomyDemoKernels
    DemoStepCohorts,
    DemoAggregateNations,
    EconHouseholdGroups,
    EconVitalRates,
    EconPrepareSoA,
    DemoAggregateSoAStates,
    DemoRunSoADemography,

    // NativeMarketKernels
    MarketSettlePrices,
    MarketClearNations,
    MarketWeeklySupplyDemand,
    ProductionStage,

    // NativeCombatSupportKernels
    CombatLineProfile,
    CombatSideTotals,
    SupportAttrition,
    SupportReach,
    EconStateWeekPost,
    CombatFrontageStep,

    // NativeProvinceGraph
    GraphDistanceField,
    GraphFillDistanceField,
    GraphSolveSupply,
    GraphOwnerComponents,
    GraphBorderPairs,
    GraphOccupationCensus,
    GraphFloodVision,
    GraphSeedTerritoryVision,
    GraphHierarchicalPath,
    GraphFrontCandidates,
    GraphSupplyReach,

    // NativePoliticalKernels
    PoliticalDriftCohorts,

    // NativeTradeArena
    TradeUpdateDistances,
    TradeComputeAffinity,
    TradeOffers,
    FormableReview,
    TradeRouteMatrix,

    // NativeDistanceKernels
    DistanceHaversine,
    DistanceWithinRange,
    DistancePairwiseMatrix,
    CultureCounts,
    DemographyCensus,
    CohortShift,
    CohortMerge,
    RegionAlienation,
    MovementSupport,
    MovementDealings,
    GraphPocketBreakout,
    GraphKindredRegions,
    LogisticsCoasts,
    LogisticsNetwork,
    LogisticsDepots,
    SeaGraphBuild,
    OpinionReview,
    PeaceAnchors,
    Stockpiles,
    SocialPlan,
    SocialAudience,
    HomelandReview,
    BrainDrain,
    Passage,
    EquipmentAllocate,
    DipAiPrecheck,
    MarketWeek,
    EscalationReview,
    FrontPassage,
    Secession,
    EconStability,
    OpinionDisputes,
    WarRescue,
    OpinionSeaZones,
    OpinionNotoriety,
    NationalModifiers,
    ProvinceIndex,
    TerritoryLabels,
    PopulationRelocate,
    ResearchWeek,
    DemographyProtection,
    StaffPaths,
    KinStatecraft,
    RegionInk,
    RiverSurface,
    WarDisplacement,
    ControlTally,
    TradeSettlement,
    AllianceReview,
    AllianceShifts,

    Count
}

/// <summary>
/// Reason a native kernel attempt fell back to managed C# (or was skipped).
/// </summary>
internal enum KernelFallbackReason
{
    FlagDisabled = 0,
    NoCapability,
    InvalidArgs,
    NativeError,
    ScratchMissing,
    ThresholdSkipped,
    Count
}

/// <summary>SimBench only. Intervals overlap across workers and may include simulation work.</summary>
internal static class KernelTelemetry
{
    [Conditional("DOF_KERNEL_TELEMETRY")]
    public static void RecordPopulationDisabled(KernelId id, PopulationSoA? population) =>
        RecordFallback(id, KernelFallbackReason.FlagDisabled, elements: population?.Count ?? 0);

    [Conditional("DOF_KERNEL_TELEMETRY")]
    public static void EndHouseholdPack(long startTimestamp, bool fromSoa)
    {
#if DOF_KERNEL_TELEMETRY
        if (startTimestamp == 0) return;
        EndPack(KernelId.EconHouseholdGroups, startTimestamp);
        if (fromSoa) Interlocked.Increment(ref _householdSlices);
        else Interlocked.Increment(ref _householdLists);
#endif
    }

#if !DOF_KERNEL_TELEMETRY
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Begin() => 0;

    [Conditional("DOF_KERNEL_TELEMETRY")]
    public static void EndPack(KernelId id, long startTimestamp) { }
    [Conditional("DOF_KERNEL_TELEMETRY")]
    public static void EndApply(KernelId id, long startTimestamp) { }
    [Conditional("DOF_KERNEL_TELEMETRY")]
    public static void RecordSuccess(KernelId id, long startTimestamp, long elements) { }
    [Conditional("DOF_KERNEL_TELEMETRY")]
    public static void RecordFallback(KernelId id, KernelFallbackReason reason, long startTimestamp = 0, long elements = 0) { }
#else
    public static bool Enabled = string.Equals(
        Environment.GetEnvironmentVariable("DOF_KERNEL_TELEMETRY"), "1", StringComparison.Ordinal);

    private static long _householdSlices, _householdLists;
    private const int KernelCount = (int)KernelId.Count;
    private const int ReasonCount = (int)KernelFallbackReason.Count;

    private static readonly string[] KernelNames =
    {
        "dip.score_pairs",
        "dip.reason_decay",
        "dip.partner_eval",
        "dip.ai_pair_score",

        "demo.step_cohorts",
        "demo.aggregate_nations",
        "econ.household_groups",
        "econ.vital_rates",
        "econ.prepare_soa",
        "demo.aggregate_soa_states",
        "demo.run_soa_demography",

        "market.settle_prices",
        "market.clear_nations",
        "market.weekly_supply_demand",
        "production.eval_chunk",

        "combat.line_profile",
        "combat.side_totals",
        "support.attrition",
        "support.reach",
        "econ.state_week_post",
        "combat.frontage_step",

        "graph.distance_field",
        "graph.fill_distance_field",
        "graph.solve_supply",
        "graph.owner_components",
        "graph.border_pairs",
        "graph.occupation_census",
        "graph.flood_vision",
        "graph.seed_territory_vision",
        "graph.hierarchical_path",
        "graph.front_candidates",
        "graph.supply_reach",

        "political.drift_cohorts",

        "trade.update_distances",
        "trade.compute_affinity",
        "trade.offers",
        "ai.formable_review",
        "trade.route_matrix",

        "distance.haversine",
        "distance.within_range",
        "distance.pairwise_matrix",
        "demo.culture_counts",
        "demo.census",
        "demo.shift_cohorts",
        "demo.merge_cohorts",
        "political.region_alienation",
        "movement.support",
        "movement.dealings",
        "graph.pocket_breakout",
        "graph.kindred_regions",
        "graph.logistics_coasts",
        "graph.logistics_network",
        "graph.logistics_depots",
        "graph.sea_build",
        "dip.review",
        "dip.peace_anchors",
        "stockpiles.daily",
        "social.plan",
        "social.audience",
        "social.homeland",
        "brain.drain",
        "war.passage",
        "equipment.allocate",
        "dip.ai_precheck",
        "market.week",
        "escalation.review",
        "war.front_passage",
        "secession",
        "econ.stability",
        "dip.disputes",
        "war.rescue",
        "dip.sea_zones",
        "dip.notoriety",
        "national.modifiers",
        "map.province_index",
        "map.territory_labels",
        "demo.relocate",
        "research.week",
        "demo.protection",
        "war.staff_paths",
        "kin.statecraft",
        "map.region_ink",
        "map.river_surface",
        "war.displacement",
        "war.control_tally",
        "trade.settlement",
        "alliance.review",
        "alliance.shifts",
    };

    private static readonly string[] ReasonNames =
    {
        "flag_off",
        "no_cap",
        "invalid_args",
        "native_err",
        "no_scratch",
        "below_thresh",
    };

    public readonly struct KernelSnapshot
    {
        public readonly KernelId Id;
        public readonly string Name;
        public readonly long Attempts;
        public readonly long Successes;
        public readonly long Fallbacks;
        public readonly long Elements;
        public readonly long PackTicks;
        public readonly long FfiTicks;
        public readonly long ApplyTicks;
        public readonly long[] FallbackReasons;

        public KernelSnapshot(
            KernelId id, string name,
            long attempts, long successes, long fallbacks, long elements,
            long packTicks, long ffiTicks, long applyTicks, long[] fallbackReasons)
        {
            Id = id;
            Name = name;
            Attempts = attempts;
            Successes = successes;
            Fallbacks = fallbacks;
            Elements = elements;
            PackTicks = packTicks;
            FfiTicks = ffiTicks;
            ApplyTicks = applyTicks;
            FallbackReasons = fallbackReasons;
        }

        public double PackMs => PackTicks * (1000.0 / Stopwatch.Frequency);
        public double FfiMs => FfiTicks * (1000.0 / Stopwatch.Frequency);
        public double ApplyMs => ApplyTicks * (1000.0 / Stopwatch.Frequency);
        public double TotalMs => (PackTicks + FfiTicks + ApplyTicks) * (1000.0 / Stopwatch.Frequency);
    }

    private struct Slot
    {
        public long Successes;
        public long Fallbacks;
        public long Elements;
        public long PackTicks;
        public long FfiTicks;
        public long ApplyTicks;
        public long[] FallbackReasons;
    }

    private static readonly Slot[] Slots = InitSlots();

    private static Slot[] InitSlots()
    {
        var arr = new Slot[KernelCount];
        for (var i = 0; i < arr.Length; i++)
            arr[i].FallbackReasons = new long[ReasonCount];
        return arr;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Begin() => Enabled ? Stopwatch.GetTimestamp() : 0L;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void EndPack(KernelId id, long startTimestamp)
    {
        if (!Enabled || startTimestamp == 0L) return;
        var elapsed = Stopwatch.GetTimestamp() - startTimestamp;
        if (elapsed > 0) Interlocked.Add(ref Slots[(int)id].PackTicks, elapsed);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void EndApply(KernelId id, long startTimestamp)
    {
        if (!Enabled || startTimestamp == 0L) return;
        var elapsed = Stopwatch.GetTimestamp() - startTimestamp;
        if (elapsed > 0) Interlocked.Add(ref Slots[(int)id].ApplyTicks, elapsed);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordSuccess(KernelId id, long startTimestamp, long elements)
    {
        // A successful no-op (empty input) did not cross the ABI.
        if (startTimestamp == 0) return;
        long elapsed = Stopwatch.GetTimestamp() - startTimestamp;
        ref var slot = ref Slots[(int)id];
        Interlocked.Increment(ref slot.Successes);
        if (elements > 0) Interlocked.Add(ref slot.Elements, elements);
        Interlocked.Add(ref slot.FfiTicks, elapsed);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RecordFallback(KernelId id, KernelFallbackReason reason, long startTimestamp = 0, long elements = 0)
    {
        if (!Enabled) return;
        long elapsed = startTimestamp == 0 ? 0 : Stopwatch.GetTimestamp() - startTimestamp;
        ref var slot = ref Slots[(int)id];
        Interlocked.Increment(ref slot.Fallbacks);
        Interlocked.Increment(ref slot.FallbackReasons[(int)reason]);
        if (elements > 0) Interlocked.Add(ref slot.Elements, elements);
        if (startTimestamp != 0) Interlocked.Add(ref slot.FfiTicks, elapsed);
    }

    public static void Reset()
    {
        Interlocked.Exchange(ref _householdSlices, 0);
        Interlocked.Exchange(ref _householdLists, 0);
        for (var i = 0; i < Slots.Length; i++)
        {
            Interlocked.Exchange(ref Slots[i].Successes, 0);
            Interlocked.Exchange(ref Slots[i].Fallbacks, 0);
            Interlocked.Exchange(ref Slots[i].Elements, 0);
            Interlocked.Exchange(ref Slots[i].PackTicks, 0);
            Interlocked.Exchange(ref Slots[i].FfiTicks, 0);
            Interlocked.Exchange(ref Slots[i].ApplyTicks, 0);
            var reasons = Slots[i].FallbackReasons;
            for (var r = 0; r < reasons.Length; r++)
                Interlocked.Exchange(ref reasons[r], 0);
        }
    }

    public static KernelSnapshot[] Snapshot()
    {
        var list = new KernelSnapshot[KernelCount];
        for (var i = 0; i < KernelCount; i++)
        {
            var reasons = new long[ReasonCount];
            var srcReasons = Slots[i].FallbackReasons;
            for (var r = 0; r < ReasonCount; r++)
                reasons[r] = Volatile.Read(ref srcReasons[r]);
            list[i] = new KernelSnapshot(
                (KernelId)i,
                KernelNames[i],
                Volatile.Read(ref Slots[i].Successes) + Volatile.Read(ref Slots[i].Fallbacks),
                Volatile.Read(ref Slots[i].Successes),
                Volatile.Read(ref Slots[i].Fallbacks),
                Volatile.Read(ref Slots[i].Elements),
                Volatile.Read(ref Slots[i].PackTicks),
                Volatile.Read(ref Slots[i].FfiTicks),
                Volatile.Read(ref Slots[i].ApplyTicks),
                reasons);
        }
        return list;
    }

    public static string FormatReport(int measuredDays = 0, bool includeIdle = false)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder(2048);

        sb.AppendLine("=== KERNEL TELEMETRY ===");
        sb.AppendLine("Attempts = completed native calls + recorded fallbacks (including skips). Elements include skipped work.");
        sb.AppendLine("Prep and Apply include game logic. FFI includes interop. Timers may overlap across workers. Totals are NOT elapsed day time.");
        sb.AppendLine(string.Format(inv,
            "LOADER available={0} abi={1} simd={2} caps=0x{3:X} path={4}",
            NativeKernelsLoader.IsAvailable,
            NativeKernelsLoader.AbiVersion,
            NativeKernelsLoader.SimdLevel,
            NativeKernelsLoader.Capabilities,
            string.IsNullOrEmpty(NativeKernelsLoader.LoadedPath) ? "<none>" : NativeKernelsLoader.LoadedPath));
        sb.AppendLine(string.Format(inv,
            "LOADER_DIAG {0}",
            NativeKernelsLoader.Diagnostic));
        sb.AppendLine(string.Format(inv,
            "FLAGS Raster={0} DistField={1} Trade={2} Diplomacy={3} Market={4} Distance={5} EconDemo={6} DemoAgg={7} IncRaster={8} WartimeGraph={9} PolCohorts={10} EconCombat={11} WideMig={12} ProdStage={13} AiPrecheck={14}",
            B(NativeKernelsLoader.EnableRasterDefault),
            B(NativeKernelsLoader.EnableDistanceFieldDefault),
            B(NativeKernelsLoader.EnableTradeDefault),
            B(NativeKernelsLoader.EnableDiplomacyDefault),
            B(NativeKernelsLoader.EnableMarketDefault),
            B(NativeKernelsLoader.EnableDistanceDefault),
            B(NativeKernelsLoader.EnableEconomyDemoDefault),
            B(NativeKernelsLoader.EnableDemoAggregateDefault),
            B(NativeKernelsLoader.EnableIncrementalRasterDefault),
            B(NativeKernelsLoader.EnableWartimeGraphDefault),
            B(NativeKernelsLoader.EnablePoliticalCohortsDefault),
            B(NativeKernelsLoader.EnableEconCombatDefault),
            B(NativeKernelsLoader.EnableWideMigrationDefault),
            B(NativeKernelsLoader.EnableProductionStageDefault),
            B(NativeKernelsLoader.EnableAiPrecheck)));

        sb.AppendLine($"REGION_WEEK fuse_when_parallel={B(NativeKernelsLoader.FuseRegionWeek)}");
        sb.AppendLine($"HOUSEHOLD_PACK lists={Volatile.Read(ref _householdLists)} slices={Volatile.Read(ref _householdSlices)}");
        var snaps = Snapshot();
        Array.Sort(snaps, static (a, b) =>
        {
            var c = b.TotalMs.CompareTo(a.TotalMs);
            if (c != 0) return c;
            return b.Attempts.CompareTo(a.Attempts);
        });

        sb.AppendLine(string.Format(inv,
            "{0,-28} | {1,9} | {2,9} | {3,9} | {4,12} | {5,9} | {6,9} | {7,9} | {8,9} | {9}",
            "Kernel", "Attempts", "Successes", "Fallbacks", "Elements", "Prep ms", "FFI ms", "Apply ms", "Total ms", "FallbackReasons"));
        sb.AppendLine(new string('-', 140));

        long totAtt = 0, totSuc = 0, totFb = 0, totElem = 0;
        double totPack = 0, totFfi = 0, totApply = 0;

        for (var i = 0; i < snaps.Length; i++)
        {
            var s = snaps[i];
            if (!includeIdle && s.Attempts == 0 && s.PackTicks == 0 && s.ApplyTicks == 0)
                continue;

            totAtt += s.Attempts;
            totSuc += s.Successes;
            totFb += s.Fallbacks;
            totElem += s.Elements;
            totPack += s.PackMs;
            totFfi += s.FfiMs;
            totApply += s.ApplyMs;

            var reasonStr = FormatReasons(s.FallbackReasons);
            sb.AppendLine(string.Format(inv,
                "{0,-28} | {1,9:N0} | {2,9:N0} | {3,9:N0} | {4,12:N0} | {5,9:F3} | {6,9:F3} | {7,9:F3} | {8,9:F3} | {9}",
                s.Name, s.Attempts, s.Successes, s.Fallbacks, s.Elements,
                s.PackMs, s.FfiMs, s.ApplyMs, s.TotalMs, reasonStr));
        }

        sb.AppendLine(new string('-', 140));
        var totMs = totPack + totFfi + totApply;
        sb.AppendLine(string.Format(inv,
            "{0,-28} | {1,9:N0} | {2,9:N0} | {3,9:N0} | {4,12:N0} | {5,9:F3} | {6,9:F3} | {7,9:F3} | {8,9:F3} |",
            "TOTAL", totAtt, totSuc, totFb, totElem, totPack, totFfi, totApply, totMs));

        if (measuredDays > 0)
        {
            double d = measuredDays;
            sb.AppendLine(string.Format(inv,
                "{0,-28} | {1,9:F1} | {2,9:F1} | {3,9:F1} | {4,12:F0} | {5,9:F3} | {6,9:F3} | {7,9:F3} | {8,9:F3} | (per day, {9}d)",
                "PER_DAY", totAtt / d, totSuc / d, totFb / d, totElem / d,
                totPack / d, totFfi / d, totApply / d, totMs / d, measuredDays));
        }

        return sb.ToString();
    }

    private static string FormatReasons(long[] reasons)
    {
        var sb = new StringBuilder();
        for (var r = 0; r < reasons.Length; r++)
        {
            if (reasons[r] <= 0) continue;
            if (sb.Length > 0) sb.Append(", ");
            sb.Append(ReasonNames[r]).Append('=').Append(reasons[r]);
        }
        return sb.Length == 0 ? "-" : sb.ToString();
    }

    private static string B(bool v) => v ? "1" : "0";
#endif
}
