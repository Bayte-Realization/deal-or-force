using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using ZeroAlloc.Collections;

namespace DealOrForce.Simulation;

/// <summary>
/// The demographic cycle: how a population grows old, moves and changes, and what
/// that does to everything else.
///
/// ═══════════════════════════════════════════════════════════════════════════════
/// FOR MODDERS — what the cycle does and where to bend it:
/// ═══════════════════════════════════════════════════════════════════════════════
///
/// Every region has three cohorts — young, working, old — advanced yearly:
///
///   YOUNG → WORKING  at MaturationAnnual (default 5.5% a year — ~18 years of childhood)
///   WORKING → OLD    at AgeingAnnual (default 1.8% — ~55 years of working life)
///
/// BIRTHS scale with how the young share compares to the reference (28%): more young
/// than that, more births; fewer, fewer. FERTILITY by the F# kernel DemographyRules.
///
/// DEATHS scale with how the old share compares to its reference (10%): more old
/// than that, more deaths — and harder, at the MortalityOldWeight.
///
/// MIGRATION moves people between regions (and countries) by living standard,
/// security and brain-drain factors. A flood is more than FloodShare of a
/// population in a year; it destabilises both ends.
///
/// ASSIMILATION: a minority adopts the culture around it at AssimilationAnnual
/// (default 0.6% a year — generations, not news cycles), weighed by kinship,
/// size, schooling, a kin state, and the country's policy (see the laws).
///
/// WHAT TO CHANGE:
///   • Faster ageing world → raise AgeingAnnual to 0.025 (retirement at ~40).
///   • Population boom → lower ReferenceYoungShare to 0.22 and raise fertility weight.
///   • Rapid assimilation → raise AssimilationAnnual to 0.02 (a generation).
///   • Age structure off entirely → `DemographyAgeStructureEnabled` to false:
///     old saves load with nobody young, nobody old, and the cycle stays quiet.
/// ═══════════════════════════════════════════════════════════════════════════════
/// </summary>
public sealed partial class Defines
{
    /// <summary>Where a region's age structure starts when the scenario says nothing: young, working, old.</summary>
    public float DemographyYoungShareDefault { get; set; } = 0.30f;
    public float DemographyOldShareDefault { get; set; } = 0.09f;

    /// <summary>Share of the young who become workers in a year, and of the workers who grow old.</summary>
    public float DemographyMaturationAnnual { get; set; } = 0.055f;
    public float DemographyAgeingAnnual { get; set; } = 0.018f;

    /// <summary>The young share a country is expected to have; births scale with how it compares.</summary>
    public float DemographyReferenceYoungShare { get; set; } = 0.28f;

    /// <summary>How hard a young population is on births: 1 means the effect is proportional to the shares.</summary>
    public float DemographyFertilityYoungWeight { get; set; } = 1.0f;

    /// <summary>The old share a country is expected to have; deaths past it scale with the excess.</summary>
    public float DemographyReferenceOldShare { get; set; } = 0.10f;

    /// <summary>How hard an old population is on deaths: 1 means the shares speak for themselves.</summary>
    public float DemographyMortalityOldWeight { get; set; } = 1.4f;

    /// <summary>People per thousands per year a country loses to old age at double the reference old share.</summary>
    public float DemographySenescenceDeathAnnual { get; set; } = 0.22f;

    /// <summary>Share of a working population that retires in a year at double the reference old share.</summary>
    public float DemographySenescenceOutputAnnual { get; set; } = 0.10f;

    /// <summary>Net migration as a share of the population that counts as a flood rather than a trickle.</summary>
    public float DemographyFloodShare { get; set; } = 0.012f;

    /// <summary>
    /// Share of a minority who adopt the culture around them in a year, before kinship, size,
    /// schooling, a kin state and the country's policy are weighed (DemographicCycle.Assimilate).
    /// </summary>
    public float DemographyAssimilationAnnual { get; set; } = 0.006f;

    /// <summary>
    /// The share of a region the country's own people must be for minorities there to adopt the
    /// country's culture rather than the region's majority's.
    /// </summary>
    public float DemographyAssimilationNationalShare { get; set; } = 0.10f;

    /// <summary>Where new fields start for a save written before this existed: nobody is old, nobody is young.</summary>
    public bool DemographyAgeStructureEnabled { get; set; } = true;
}

public sealed partial class ScenarioState
{
    /// <summary>How much of this region is too young to work. Read and written by DemographicCycle.</summary>
    public float YoungShare = 0.30f;

    /// <summary>How much of this region is past working age: the dependency a country carries.</summary>
    public float OldShare = 0.09f;

    /// <summary>The household review this region's age structure was last moved on.</summary>
    public int LastDemographyDay = -1;
}

public sealed partial class Nation
{
    /// <summary>Share of the country too young to work, aggregated from its regions.</summary>
    public float YoungShare = 0.30f;

    /// <summary>Share of the country past working age: the dependency it carries.</summary>
    public float OldShare = 0.09f;

    /// <summary>Share of the country of working age, which is what is left.</summary>
    public float WorkingShare = 0.62f;

    /// <summary>How far past the reference old share the country is, kept so a modifier source can read it.</summary>
    public float OldShareExcess;

    /// <summary>Births, deaths and net migration over the country in its latest review.</summary>
    public long ReviewBirths, ReviewDeaths, ReviewNetMigration;
}

/// <summary>
/// The shape of a population: how many are too young to work, how many are past it, and what that
/// does to the country that carries them.
///
/// The game already counted births and deaths (HouseholdEconomy) and already moved people across
/// borders (BrainDrain), but it counted them for a population with no age at all: the share of
/// people of working age was the constant 0.62 in three files, so a country could lose its young
/// for fifty years and be exactly as strong on the fiftieth. This is the missing dimension. Regions
/// carry three bins - young, working, old - moved by the births and deaths that already happen and
/// by two rates of ageing, and then feed back:
///
///   * births scale with how young a country is (a country whose young share has halved has fewer
///     mothers, and that is a spiral rather than a dip),
///   * deaths scale with how old it is, over and above what medicine can do,
///   * output and stability carry the dependency: past the reference old share a country pays for
///     the people it keeps, and it pays in the numbers a player already watches,
///   * and migration is what decides whether any of this can be outrun: an old, rich, stable
///     country pulls people in, a young, unstable one pushes them out, and whoever arrives brings
///     the culture of where they came from.
///
/// That last part is the other half of the user-facing promise: a region flooded by migrants from
/// one place can, over decades, stop being a region of its own culture - while a trickle is
/// absorbed, and a minority that nobody adds to slowly adopts the country around it (assimilation).
/// Nothing here is a real demographic forecast: like the household review, these are aggregate game
/// rates, chosen so that the sum of the parts is what a player sees.
/// </summary>
public static class DemographicCycle
{
    /// <summary>How much of a region is of working age: neither too young nor past it.</summary>
    public static float WorkingShare(ScenarioState state) =>
        state is null ? 0.62f : DemographyRulesHook.WorkingShare(state.YoungShare, state.OldShare);

    /// <summary>
    /// A country's own newborns: the further the young share has fallen below the reference, the
    /// fewer of them there are. 1 at the reference and above, never below a third.
    /// </summary>
    public static float FertilityFactor(ScenarioState state) =>
        state is null ? 1f : DemographyRulesHook.FertilityFactor(state.YoungShare);

    /// <summary>
    /// A country's own deaths: an old population dies at a higher rate even where medicine is good,
    /// because medicine does not make anybody younger. 1 at the reference and below.
    /// </summary>
    public static float MortalityFactor(ScenarioState state, Defines defines) =>
        state is null || defines is null ? 1f :
            DemographyRulesHook.MortalityFactor(state.OldShare, defines.DemographyReferenceOldShare, defines.DemographyMortalityOldWeight);

    /// <summary>
    /// Once per household review, region by region: the bins move. Piggybacking on that review is
    /// deliberate - its births and deaths are the figures this moves on, and a second clock of its
    /// own would drift away from them.
    /// </summary>
    public static void Tick(Campaign campaign)
    {
        foreach (var _ in Stages(campaign)) { }
    }

    // A bounded step checks its time budget between batches. The synchronous path can
    // use larger batches to spread the worker hand-off cost over more regions.
    private const int StageRegions = 64;
    private const int UnboundedStageRegions = 256;
    [ThreadStatic] private static CohortBatchScratch _cohortScratch;

    // At most one overflow per due region. Workers keep their rows until all
    // the disjoint slices have finished. The owner then publishes growth in
    // logical slot order, regardless of which worker finished first.
    private sealed class OverflowBatch : IDisposable
    {
        private readonly record struct Entry(int Slot, PopulationSoA.PendingSoaRow[] Rows, int Count)
            : IComparable<Entry>
        {
            public int CompareTo(Entry other) => Slot.CompareTo(other.Slot);
        }

        private readonly Entry[] _entries;
        private int _count;

        public OverflowBatch(int capacity) => _entries = ArrayPool<Entry>.Shared.Rent(capacity);

        public Span<PopulationSoA.PendingSoaRow> Reserve(int slot, int count)
        {
            var rows = ArrayPool<PopulationSoA.PendingSoaRow>.Shared.Rent(count);
            int index = Interlocked.Increment(ref _count) - 1;
            _entries[index] = new Entry(slot, rows, count);
            return rows.AsSpan(0, count);
        }

        public void Commit(PopulationSoA soa, int liveDelta)
        {
            if (liveDelta != 0) soa.ApplyLiveCountDelta(liveDelta);
            if (_count == 0) return;
            if (_count > 1) Array.Sort(_entries, 0, _count);
            for (int i = 0; i < _count; i++)
            {
                var entry = _entries[i];
                soa.ReplaceStateSliceFromRows(entry.Slot, entry.Rows.AsSpan(0, entry.Count));
                soa.MarkStateModifiedBySoa(entry.Slot);
            }
            Clear();
            soa.CompactIfHighSlackPublic();
        }

        private void Clear()
        {
            for (int i = 0; i < _count; i++)
            {
                ArrayPool<PopulationSoA.PendingSoaRow>.Shared.Return(_entries[i].Rows);
                _entries[i] = default;
            }
            _count = 0;
        }

        public void Dispose()
        {
            Clear();
            ArrayPool<Entry>.Shared.Return(_entries);
        }
    }

    private sealed class CohortBatchScratch
    {
        public ScenarioState[] States = Array.Empty<ScenarioState>();
        public float[] Population = Array.Empty<float>();
        public long[] Births = Array.Empty<long>();
        public long[] Deaths = Array.Empty<long>();
        public float[] Young = Array.Empty<float>();
        public float[] Old = Array.Empty<float>();
        public float[] OutYoung = Array.Empty<float>();
        public float[] OutOld = Array.Empty<float>();
        public float[] OutWorking = Array.Empty<float>();

        public void EnsureCapacity(int count)
        {
            if (States.Length >= count) return;
            var cap = Math.Max(count, States.Length == 0 ? 64 : States.Length * 2);
            States = new ScenarioState[cap];
            Population = new float[cap];
            Births = new long[cap];
            Deaths = new long[cap];
            Young = new float[cap];
            Old = new float[cap];
            OutYoung = new float[cap];
            OutOld = new float[cap];
            OutWorking = new float[cap];
        }
    }

    /// <summary>
    /// The cycle in stages: the same regions in the same order, a pause when a batch crosses frame budget.
    /// </summary>
    public static IEnumerable<int> Stages(Campaign campaign)
    {
        if (!MechanicFeatures.SystemEnabled(campaign, nameof(DemographicCycle)) ||
            !MechanicFeatures.OnUnlessOff(campaign, "demographic_cycle")) yield break;
        var defines = campaign.Defines;
        if (!defines.DemographyAgeStructureEnabled) yield break;
        bool historical = HistoricalPopulation.Active(campaign);
        DemographyCohortStepper stepCohorts = historical ? HistoricalPopulation.StepCohorts : DemographyRulesHook.StepCohorts;
        var interval = Math.Clamp(defines.EconomyTickDays, 1, 365) / 365f;
        var states = campaign.States;
        var stateCount = states.Count;
        // A suspended cycle can share its thread with another campaign, or resume on
        // a different thread. Keep its work list with the iterator until disposal.
        using var dueStates = new HeapPooledList<ScenarioState>(512);
        for (var index = 0; index < stateCount; index++)
        {
            var state = states[index];
            if (state is not null && !state.Unclaimed && state.Population > 0 &&
                state.LastDemographyDay != state.LastHouseholdReviewDay)
            {
                dueStates.Add(state);
            }
        }
        if (dueStates.Count == 0) yield break;
        if (Campaign.StageOverdue()) yield return 0;

        campaign.NationsByMapIndex();
        if (campaign.Nations.Count > 0) campaign.HasOwnedLand(campaign.Nations[0]);
        var soa = campaign.Population;
        soa.EnsureBound(states);
        bool batchCensus = PopulationFolding.Enabled(campaign) &&
            Kernels.NativeDemographyCensus.Available(soa.LiveCount);
        if (Campaign.IsUnboundedStep)
        {
#if DOF_KERNEL_TELEMETRY
            using var flush = SimProfiler.Measure("    demo:flush");
#endif
            if (batchCensus) soa.FlushDemography(campaign);
            else soa.FlushExposedStates(states);
        }
        else
        {
            // A legacy list may require comparing every group. Only yield between
            // complete regions, before the workers start reading population slices.
            for (var first = 0; first < stateCount; first += StageRegions)
            {
                if (Campaign.StageOverdue()) yield return 0;
                soa.FlushExposedRange(states, first, first + StageRegions);
            }
            if (Campaign.StageOverdue()) yield return 0;
        }
        var kinTable = KinTable(campaign, Campaign.IsUnboundedStep && !DemographyRulesHook.IsCustomInstalled);
        kinTable.CultureIds = soa.CaptureCultureIds();
        kinTable.Census?.Reset();
        if (batchCensus)
        {
            var census = kinTable.Census ??= new Kernels.NativeDemographyCensus();
            long pack = Kernels.KernelTelemetry.Begin();
            census.Begin(soa.StateCount);
            for (var i = 0; i < dueStates.Count; i++)
                census.Include(soa, dueStates[i]._populationSoaSlot);
            Kernels.KernelTelemetry.EndPack(Kernels.KernelId.DemographyCensus, pack);
        }
        var nationsByMap = campaign.NationsByMapIndex();
        // A bounded pass can hand the world back between ranges. Recheck
        // exposed lists on that path, since a reader may have edited them.
        var shield = !PopulationFolding.Enabled(campaign) ? null
            : Campaign.IsUnboundedStep ? PopulationFolding.PrepareBound(campaign, soa, batchCensus ? kinTable.Census : null)
            : PopulationFolding.Prepare(campaign, batchCensus ? kinTable.Census : null);
        var useParallel = DeterministicParallel.Enabled(campaign);
        var anyChanged = false;
        var dueCount = dueStates.Count;
        var batchSize = Campaign.IsUnboundedStep ? Math.Max(UnboundedStageRegions, dueCount) : StageRegions;
        using var overflows = new OverflowBatch(Math.Min(batchSize, dueCount));

        for (var first = 0; first < dueCount; first += batchSize)
        {
            if (Campaign.StageOverdue()) yield return 0;
            var last = Math.Min(first + batchSize, dueCount);
            var batchAppliedNative = false;
            var batchLen = last - first;
            var batchLiveDelta = 0;
            if (batchLen >= 16 &&
                !DemographyRulesHook.IsCustomInstalled &&
                Kernels.NativeKernelsLoader.EnableEconomyDemoDefault &&
                Kernels.NativeKernelsLoader.HasCapability(Kernels.NativeKernelsLoader.CapEconomyDemo))
            {
                var tPackCoh = Kernels.KernelTelemetry.Begin();
                var scratch = _cohortScratch ??= new CohortBatchScratch();
                scratch.EnsureCapacity(batchLen);
                var active = 0;
                for (var index = first; index < last; index++)
                {
                    var state = dueStates[index];
                    if (state.Unclaimed || state.Population <= 0 ||
                        state.LastDemographyDay == state.LastHouseholdReviewDay) continue;
                    scratch.States[active] = state;
                    scratch.Population[active] = state.Population;
                    scratch.Births[active] = state.ReviewBirths;
                    scratch.Deaths[active] = state.ReviewDeaths;
                    scratch.Young[active] = state.YoungShare;
                    scratch.Old[active] = state.OldShare;
                    active++;
                }
                Kernels.KernelTelemetry.EndPack(Kernels.KernelId.DemoStepCohorts, tPackCoh);

                try
                {
                    if (active >= 16 && (historical
                        ? Kernels.HistoricalCohortKernels.TryStepCohortsBatch(
                            scratch.Population.AsSpan(0, active),
                            scratch.Births.AsSpan(0, active),
                            scratch.Deaths.AsSpan(0, active),
                            scratch.Young.AsSpan(0, active),
                            scratch.Old.AsSpan(0, active),
                            defines.DemographyMaturationAnnual,
                            defines.DemographyAgeingAnnual,
                            defines.DemographyMortalityOldWeight,
                            interval,
                            scratch.OutYoung.AsSpan(0, active),
                            scratch.OutOld.AsSpan(0, active),
                            scratch.OutWorking.AsSpan(0, active))
                        : Kernels.NativeEconomyDemoKernels.TryStepCohortsBatch(
                            scratch.Population.AsSpan(0, active),
                            scratch.Births.AsSpan(0, active),
                            scratch.Deaths.AsSpan(0, active),
                            scratch.Young.AsSpan(0, active),
                            scratch.Old.AsSpan(0, active),
                            defines.DemographyMaturationAnnual,
                            defines.DemographyAgeingAnnual,
                            defines.DemographyMortalityOldWeight,
                            interval,
                            scratch.OutYoung.AsSpan(0, active),
                            scratch.OutOld.AsSpan(0, active),
                            scratch.OutWorking.AsSpan(0, active))))
                    {
                        batchAppliedNative = true;
                        var bStates = scratch.States;
                        var bYoung = scratch.OutYoung;
                        var bOld = scratch.OutOld;
                        if (active >= DeterministicParallel.MinItems && useParallel)
                        {
                            DeterministicParallel.ForRange(campaign, 0, active, (from, to) =>
                            {
                                var localDelta = 0;
                                for (var k = from; k < to; k++)
                                {
                                    var state = bStates[k];
                                    state.LastDemographyDay = state.LastHouseholdReviewDay;
                                    state.YoungShare = bYoung[k];
                                    state.OldShare = bOld[k];
                                    if (MoveCulturesSoA(campaign, state, soa, shield, kinTable, nationsByMap, ref localDelta, overflows))
                                        MovementRules.MarkPeopleStateDirty(campaign, state);
                                }
                                if (localDelta != 0) Interlocked.Add(ref batchLiveDelta, localDelta);
                            });
                            overflows.Commit(soa, batchLiveDelta);
                            anyChanged = true;
                        }
                        else
                        {
                            for (var k = 0; k < active; k++)
                            {
                                var state = bStates[k];
                                state.LastDemographyDay = state.LastHouseholdReviewDay;
                                anyChanged = true;
                                state.YoungShare = bYoung[k];
                                state.OldShare = bOld[k];
                                if (MoveCulturesSoA(campaign, state, soa, shield, kinTable, nationsByMap, ref batchLiveDelta, overflows))
                                    MovementRules.MarkPeopleStateDirty(campaign, state);
                            }
                            overflows.Commit(soa, batchLiveDelta);
                        }
                    }
                }
                finally
                {
                    if (active > 0) Array.Clear(scratch.States, 0, active);
                }
            }

            if (batchAppliedNative) continue;

            if (last - first >= DeterministicParallel.MinItems && useParallel)
            {
                DeterministicParallel.ForRange(campaign, first, last, (from, to) =>
                {
                    var localDelta = 0;
                    for (var index = from; index < to; index++)
                    {
                        var state = dueStates[index];
                        if (state.Unclaimed || state.Population <= 0 ||
                            state.LastDemographyDay == state.LastHouseholdReviewDay) continue;
                        state.LastDemographyDay = state.LastHouseholdReviewDay;
                        stepCohorts(
                            state.Population, state.ReviewBirths, state.ReviewDeaths,
                            state.YoungShare, state.OldShare,
                            defines.DemographyMaturationAnnual, defines.DemographyAgeingAnnual,
                            defines.DemographyMortalityOldWeight, interval,
                            out var nextYoungShare, out var nextOldShare, out _);
                        state.YoungShare = nextYoungShare;
                        state.OldShare = nextOldShare;
                        if (MoveCulturesSoA(campaign, state, soa, shield, kinTable, nationsByMap, ref localDelta, overflows))
                            MovementRules.MarkPeopleStateDirty(campaign, state);
                    }
                    if (localDelta != 0) Interlocked.Add(ref batchLiveDelta, localDelta);
                });
                overflows.Commit(soa, batchLiveDelta);
                anyChanged = true;
            }
            else
            {
                for (var index = first; index < last; index++)
                {
                    var state = dueStates[index];
                    if (state.Unclaimed || state.Population <= 0 ||
                        state.LastDemographyDay == state.LastHouseholdReviewDay) continue;
                    state.LastDemographyDay = state.LastHouseholdReviewDay;
                    anyChanged = true;
                    stepCohorts(
                        state.Population, state.ReviewBirths, state.ReviewDeaths,
                        state.YoungShare, state.OldShare,
                        defines.DemographyMaturationAnnual, defines.DemographyAgeingAnnual,
                        defines.DemographyMortalityOldWeight, interval,
                        out var nextYoungShare, out var nextOldShare, out _);
                    state.YoungShare = nextYoungShare;
                    state.OldShare = nextOldShare;
                    if (MoveCulturesSoA(campaign, state, soa, shield, kinTable, nationsByMap, ref batchLiveDelta, overflows))
                        MovementRules.MarkPeopleStateDirty(campaign, state);
                }
                overflows.Commit(soa, batchLiveDelta);
            }
        }
        if (Campaign.StageOverdue()) yield return 0;
        soa.CompactIfHighSlackPublic();
        if (anyChanged)
        {
            if (Campaign.StageOverdue()) yield return 0;
            Aggregate(campaign);
        }
    }

    /// <summary>
    /// What happens to a people nobody adds to. Migrants no longer need sorting out here: they
    /// arrive as the people they are, culture and faith and trade (InternalMigration.Move, used
    /// across borders by BrainDrain too). They used to arrive as a copy of the region's own mix
    /// and then be relabelled as its largest minority, so the refugees of South Sudan and Congo
    /// became Ganda in Uganda and Ganda appeared all over Tanzania - five points a year.
    /// </summary>
    private sealed class CoalesceScratch
    {
        public readonly Dictionary<ulong, int> ExactHosts = new(64);
        public readonly Dictionary<uint, int> PairBest = new(32);
        public readonly List<int> GroupPairs = new(64);
        public readonly Dictionary<string, long> PeopleHere = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<PopulationSoA.PendingSoaRow> Appended = new(8);
        public readonly List<int> TargetIndices = new(16);
        public float[] Rates = new float[Kernels.NativeCohortMerge.MaxRows];
        public readonly int[] NewSources = new int[Kernels.NativeCohortMerge.MaxRows];
        public readonly long[] NewSizes = new long[Kernels.NativeCohortMerge.MaxRows];
        public ushort[] WorkCul = new ushort[256];
        public ushort[] WorkRel = new ushort[256];
        public ushort[] WorkPro = new ushort[256];
        public byte[] WorkCs = new byte[256];
        public long[] WorkSize = new long[256];
        public float[] WorkEmp = new float[256];
        public float[] WorkWlth = new float[256];
        public float[] WorkSol = new float[256];
        public float[] WorkRad = new float[256];

        public void EnsureWorkCapacity(int n)
        {
            if (n <= WorkCul.Length) return;
            var cap = Math.Max(n, WorkCul.Length * 2);
            WorkCul = new ushort[cap];
            WorkRel = new ushort[cap];
            WorkPro = new ushort[cap];
            WorkCs = new byte[cap];
            WorkSize = new long[cap];
            WorkEmp = new float[cap];
            WorkWlth = new float[cap];
            WorkSol = new float[cap];
            WorkRad = new float[cap];
        }
    }

    [ThreadStatic] private static CoalesceScratch _coalesceScratch;
    private static CoalesceScratch ThreadScratch => _coalesceScratch ??= new CoalesceScratch();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void MergeArraysWeighted(
        long[] sizeArr, float[] emp, float[] wlth, float[] sol, float[] rad,
        int hostIdx, int goneIdx)
    {
        var hostSize = sizeArr[hostIdx];
        var goneSize = sizeArr[goneIdx];
        var total = hostSize + goneSize;
        if (total > 0)
        {
            var share = goneSize / (double)total;
            emp[hostIdx] = (float)(emp[hostIdx] + (emp[goneIdx] - emp[hostIdx]) * share);
            wlth[hostIdx] = (float)(wlth[hostIdx] + (wlth[goneIdx] - wlth[hostIdx]) * share);
            sol[hostIdx] = (float)(sol[hostIdx] + (sol[goneIdx] - sol[hostIdx]) * share);
            rad[hostIdx] = (float)(rad[hostIdx] + (rad[goneIdx] - rad[hostIdx]) * share);
        }
        sizeArr[hostIdx] = total;
        sizeArr[goneIdx] = 0;
    }

    private static bool MoveCulturesSoA(
        Campaign campaign, ScenarioState state, PopulationSoA soa, PopulationFolding.Shield shield,
        KinCache kinTable, Dictionary<int, Nation> nationsByMap,
        ref int liveDelta, OverflowBatch overflows)
    {
        if (!soa.TryGetStateSliceByMapIndex(state.MapIndex, out var slot, out var offset, out var count) ||
            count == 0 || state.Population <= 0)
            return false;

        var scratch = ThreadScratch;
        scratch.Appended.Clear();
        var changed = AssimilateSoA(campaign, state, soa, slot, offset, count, kinTable, nationsByMap, scratch);

        if (scratch.Appended.Count == 0)
        {
            var cul = soa.RawCultureId;
            var rel = soa.RawReligionId;
            var pro = soa.RawProfessionId;
            var cs = soa.RawClassAndSector;
            var sizeArr = soa.RawSize;
            var emp = soa.RawEmployment;
            var wlth = soa.RawWealth;
            var sol = soa.RawStandardOfLiving;
            var rad = soa.RawRadicalism;

            if (count > 1)
                changed |= CoalesceSoAArrays(cul, rel, pro, cs, sizeArr, emp, wlth, sol, rad, offset, count, scratch);

            var live = count;
            if (shield is not null &&
                PopulationFolding.FoldSliceArrays(campaign, state, shield, PopulationFolding.PeoplesTurn(campaign, state), soa,
                    cul, rel, pro, cs, sizeArr, emp, wlth, sol, rad, offset, count, out var foldedLive))
            {
                live = foldedLive;
                changed = true;
            }
            else
            {
                live = CompactSliceInPlace(cul, rel, pro, cs, sizeArr, emp, wlth, sol, rad, offset, count);
                if (live < count) changed = true;
            }

            if (changed)
                liveDelta += soa.UpdateStateSliceCountParallelSafe(slot, live);
            return changed;
        }

        // Rare path: Assimilate synthesized counterpart cohorts; copy into thread work buffer, coalesce + fold, then store back.
        var total = count + scratch.Appended.Count;
        scratch.EnsureWorkCapacity(total);
        Array.Copy(soa.RawCultureId, offset, scratch.WorkCul, 0, count);
        Array.Copy(soa.RawReligionId, offset, scratch.WorkRel, 0, count);
        Array.Copy(soa.RawProfessionId, offset, scratch.WorkPro, 0, count);
        Array.Copy(soa.RawClassAndSector, offset, scratch.WorkCs, 0, count);
        Array.Copy(soa.RawSize, offset, scratch.WorkSize, 0, count);
        Array.Copy(soa.RawEmployment, offset, scratch.WorkEmp, 0, count);
        Array.Copy(soa.RawWealth, offset, scratch.WorkWlth, 0, count);
        Array.Copy(soa.RawStandardOfLiving, offset, scratch.WorkSol, 0, count);
        Array.Copy(soa.RawRadicalism, offset, scratch.WorkRad, 0, count);
        for (var a = 0; a < scratch.Appended.Count; a++)
        {
            var row = scratch.Appended[a];
            var idx = count + a;
            scratch.WorkCul[idx] = row.CultureId;
            scratch.WorkRel[idx] = row.ReligionId;
            scratch.WorkPro[idx] = row.ProfessionId;
            scratch.WorkCs[idx] = row.ClassAndSector;
            scratch.WorkSize[idx] = row.Size;
            scratch.WorkEmp[idx] = row.Employment;
            scratch.WorkWlth[idx] = row.Wealth;
            scratch.WorkSol[idx] = row.StandardOfLiving;
            scratch.WorkRad[idx] = row.Radicalism;
        }
        scratch.Appended.Clear();

        if (total > 1)
            CoalesceSoAArrays(scratch.WorkCul, scratch.WorkRel, scratch.WorkPro, scratch.WorkCs, scratch.WorkSize,
                scratch.WorkEmp, scratch.WorkWlth, scratch.WorkSol, scratch.WorkRad, 0, total, scratch);

        int finalLive;
        if (shield is not null &&
            PopulationFolding.FoldSliceArrays(campaign, state, shield, PopulationFolding.PeoplesTurn(campaign, state), soa,
                scratch.WorkCul, scratch.WorkRel, scratch.WorkPro, scratch.WorkCs, scratch.WorkSize,
                scratch.WorkEmp, scratch.WorkWlth, scratch.WorkSol, scratch.WorkRad, 0, total, out finalLive))
        {
            // FoldSliceArrays already compacted dead rows into 0..finalLive.
        }
        else
        {
            finalLive = CompactSliceInPlace(scratch.WorkCul, scratch.WorkRel, scratch.WorkPro, scratch.WorkCs,
                scratch.WorkSize, scratch.WorkEmp, scratch.WorkWlth, scratch.WorkSol, scratch.WorkRad, 0, total);
        }

        if (finalLive <= soa.GetStateCapacity(slot))
        {
            soa.RawStateMapIndex.AsSpan(offset, finalLive).Fill(state.MapIndex);
            Array.Copy(scratch.WorkCul, 0, soa.RawCultureId, offset, finalLive);
            Array.Copy(scratch.WorkRel, 0, soa.RawReligionId, offset, finalLive);
            Array.Copy(scratch.WorkPro, 0, soa.RawProfessionId, offset, finalLive);
            Array.Copy(scratch.WorkCs, 0, soa.RawClassAndSector, offset, finalLive);
            Array.Copy(scratch.WorkSize, 0, soa.RawSize, offset, finalLive);
            Array.Copy(scratch.WorkEmp, 0, soa.RawEmployment, offset, finalLive);
            Array.Copy(scratch.WorkWlth, 0, soa.RawWealth, offset, finalLive);
            Array.Copy(scratch.WorkSol, 0, soa.RawStandardOfLiving, offset, finalLive);
            Array.Copy(scratch.WorkRad, 0, soa.RawRadicalism, offset, finalLive);
            liveDelta += soa.UpdateStateSliceCountParallelSafe(slot, finalLive);
        }
        else
        {
            var packed = overflows.Reserve(slot, finalLive);
            for (var i = 0; i < finalLive; i++)
            {
                packed[i] = new PopulationSoA.PendingSoaRow
                {
                    CultureId = scratch.WorkCul[i],
                    ReligionId = scratch.WorkRel[i],
                    ProfessionId = scratch.WorkPro[i],
                    ClassAndSector = scratch.WorkCs[i],
                    Size = scratch.WorkSize[i],
                    Employment = scratch.WorkEmp[i],
                    Wealth = scratch.WorkWlth[i],
                    StandardOfLiving = scratch.WorkSol[i],
                    Radicalism = scratch.WorkRad[i]
                };
            }
            liveDelta += soa.UpdateStateSliceCountParallelSafe(slot, 0);
        }
        return true;
    }

    private static int CompactSliceInPlace(
        ushort[] cul, ushort[] rel, ushort[] pro, byte[] cs, long[] sizeArr,
        float[] emp, float[] wlth, float[] sol, float[] rad,
        int offset, int count)
    {
        var write = 0;
        for (var i = 0; i < count; i++)
        {
            if (sizeArr[offset + i] <= 0) continue;
            if (write != i)
            {
                var dst = offset + write;
                var src = offset + i;
                cul[dst] = cul[src];
                rel[dst] = rel[src];
                pro[dst] = pro[src];
                cs[dst] = cs[src];
                sizeArr[dst] = sizeArr[src];
                emp[dst] = emp[src];
                wlth[dst] = wlth[src];
                sol[dst] = sol[src];
                rad[dst] = rad[src];
            }
            write++;
        }
        return write;
    }

    private static bool CoalesceSoAArrays(
        ushort[] cul, ushort[] rel, ushort[] pro, byte[] cs, long[] sizeArr,
        float[] emp, float[] wlth, float[] sol, float[] rad,
        int offset, int count, CoalesceScratch scratch)
    {
        var merged = Kernels.NativeCohortMerge.Merge(cul.AsSpan(offset, count), rel.AsSpan(offset, count),
            pro.AsSpan(offset, count), cs.AsSpan(offset, count), sizeArr.AsSpan(offset, count),
            emp.AsSpan(offset, count), wlth.AsSpan(offset, count), sol.AsSpan(offset, count), rad.AsSpan(offset, count));
        if (merged >= 0) return merged != 0;

        var checkMicro = false;
        if (count > 16)
        {
            for (var i = 0; i < count; i++)
                if ((uint)(sizeArr[offset + i] - 1) < 250u) { checkMicro = true; break; }
        }
        return checkMicro
            ? CoalesceWithMicroSoA(cul, rel, pro, cs, sizeArr, emp, wlth, sol, rad, offset, count, scratch)
            : CoalesceExactOnlySoA(cul, rel, pro, cs, sizeArr, emp, wlth, sol, rad, offset, count, scratch);
    }

    private static bool CoalesceExactOnlySoA(
        ushort[] cul, ushort[] rel, ushort[] pro, byte[] cs, long[] sizeArr,
        float[] emp, float[] wlth, float[] sol, float[] rad,
        int offset, int count, CoalesceScratch scratch)
    {
        var exactHosts = scratch.ExactHosts;
        exactHosts.Clear();
        var merged = false;

        for (var i = 0; i < count; i++)
        {
            var idx = offset + i;
            if (sizeArr[idx] <= 0) continue;
            var exactKey = ((ulong)cul[idx] << 40) | ((ulong)rel[idx] << 24) | ((ulong)pro[idx] << 8) | cs[idx];
            ref var hostIdx = ref CollectionsMarshal.GetValueRefOrAddDefault(exactHosts, exactKey, out var found);
            if (found)
            {
                MergeArraysWeighted(sizeArr, emp, wlth, sol, rad, hostIdx, idx);
                merged = true;
                continue;
            }
            hostIdx = idx;
        }
        return merged;
    }

    private static bool CoalesceWithMicroSoA(
        ushort[] cul, ushort[] rel, ushort[] pro, byte[] cs, long[] sizeArr,
        float[] emp, float[] wlth, float[] sol, float[] rad,
        int offset, int count, CoalesceScratch scratch)
    {
        var exactHosts = scratch.ExactHosts;
        var pairBest = scratch.PairBest;
        var groupPairs = scratch.GroupPairs;
        exactHosts.Clear();
        pairBest.Clear();
        groupPairs.Clear();
        var merged = false;

        for (var i = 0; i < count; i++)
        {
            var idx = offset + i;
            var sz = sizeArr[idx];
            if (sz <= 0)
            {
                groupPairs.Add(-1);
                continue;
            }

            var c = cul[idx];
            var r = rel[idx];
            var exactKey = ((ulong)c << 40) | ((ulong)r << 24) | ((ulong)pro[idx] << 8) | cs[idx];
            ref var hostIdx = ref CollectionsMarshal.GetValueRefOrAddDefault(exactHosts, exactKey, out var found);
            if (found)
            {
                MergeArraysWeighted(sizeArr, emp, wlth, sol, rad, hostIdx, idx);
                merged = true;
                groupPairs.Add(-1);
                continue;
            }
            hostIdx = idx;

            var pairKey = ((uint)c << 16) | r;
            groupPairs.Add((int)pairKey);
            ref var bestIdx = ref CollectionsMarshal.GetValueRefOrAddDefault(pairBest, pairKey, out var knownPair);
            if (!knownPair || sz > sizeArr[bestIdx]) bestIdx = idx;
        }

        for (var i = 0; i < count; i++)
        {
            var idx = offset + i;
            var sz = sizeArr[idx];
            if (sz <= 0 || sz > 250) continue;
            var pairRaw = groupPairs[i];
            if (pairRaw == -1) continue;
            var pairKey = (uint)pairRaw;
            if (!pairBest.TryGetValue(pairKey, out var hostIdx) || hostIdx == idx) continue;
            if (sizeArr[hostIdx] <= sz) continue;
            MergeArraysWeighted(sizeArr, emp, wlth, sol, rad, hostIdx, idx);
            merged = true;
        }
        return merged;
    }

    private static Dictionary<string, long> PeopleHere => ThreadScratch.PeopleHere;

    /// <summary>
    /// Which countries are for which people, for one campaign's one day: every country under the
    /// first people it is for, in the order of the campaign's list.
    ///
    /// "Does this people have a living state of its own" was SecessionEvents.KinState asked once
    /// per (owner, people) a day and remembered: a walk over all 495 countries, a catalogue lookup
    /// and a comparison of names for each - 232 of the cycle's 472 ms over the 14 late days on
    /// one thread, with a closure allocated for every one of the 157,000 groups a review asks
    /// for. The walk is now over the two or three countries that are for that people; the
    /// tests that depend on the day's world (alive, not a movement, not fallen, holding land) are
    /// still made when the question is asked, in the same order, so the answer is KinState's.
    /// </summary>
    private sealed class KinCache
    {
        public int Day = -1;
        public int Countries = -1;
        public IReadOnlyDictionary<string, ushort> CultureIds;
        public Kernels.NativeDemographyCensus Census;
        public bool Stable;
        public readonly Dictionary<string, (int First, bool More)> Living = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, List<Nation>> ByPrimary = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<List<Nation>> Spare = new();
    }
    // Per campaign, not one static stamped with the last campaign that asked: two worlds in one
    // process took turns clearing it (see KinStatecraft's scan, the same trap).
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Campaign, KinCache> KinCaches = new();

    /// <summary>
    /// The campaign's kin table for today, built again when the day has moved. Called on the
    /// stage's own thread before its regions are worked, so the workers only read it. Nothing
    /// between the stages of one day's cycle founds a country or renames one: orders are carried
    /// out at the top of the step.
    /// </summary>
    private static KinCache KinTable(Campaign campaign, bool stable = false)
    {
        var cache = KinCaches.GetValue(campaign, _ => new KinCache());
        if (!stable && !cache.Stable && cache.Day == campaign.ElapsedDays &&
            cache.Countries == campaign.Nations.Count) return cache;
        cache.Stable = stable;
        cache.Day = campaign.ElapsedDays;
        cache.Countries = campaign.Nations.Count;
        // A synchronous review cannot hand the world back between regions.
        // Only the first eligible holder and whether a second one exists are
        // needed to exclude the country asking. Retain the live checks below
        // for staged turns, mod callbacks and standalone queries.
        if (stable)
        {
            cache.Living.Clear();
            foreach (var nation in campaign.Nations)
            {
                if (nation.Population <= 0 || nation.Movement is not null ||
                    campaign.Fallen.Contains(nation.Id) || !campaign.HasOwnedLand(nation)) continue;
                var name = DemographyCatalog.PrimaryCulture(nation.Tag) ?? "";
                ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(cache.Living, name, out bool known);
                if (!known) entry.First = nation.Id;
                else if (entry.First != nation.Id) entry.More = true;
            }
            return cache;
        }
        foreach (var list in cache.ByPrimary.Values) { list.Clear(); cache.Spare.Add(list); }
        cache.ByPrimary.Clear();
        foreach (var nation in campaign.Nations)
        {
            var primary = DemographyCatalog.PrimaryCulture(nation.Tag) ?? "";
            if (!cache.ByPrimary.TryGetValue(primary, out var list))
            {
                if (cache.Spare.Count > 0) { list = cache.Spare[^1]; cache.Spare.RemoveAt(cache.Spare.Count - 1); }
                else list = new List<Nation>(2);
                cache.ByPrimary[primary] = list;
            }
            list.Add(nation);
        }
        return cache;
    }

    /// <summary>SecessionEvents.KinState(campaign, owner, culture) is not null, read off the day's table.</summary>
    private static bool HasKinState(Campaign campaign, KinCache kin, Nation owner, string culture)
    {
        if (kin.Stable)
            return kin.Living.TryGetValue(culture, out var entry) && (entry.More || entry.First != owner.Id);
        if (!kin.ByPrimary.TryGetValue(culture, out var list)) return false;
        for (var i = 0; i < list.Count; i++)
        {
            var nation = list[i];
            if (nation.Id == owner.Id || nation.Population <= 0 || nation.Movement is not null ||
                campaign.Fallen.Contains(nation.Id) || !campaign.HasOwnedLand(nation)) continue;
            return true;
        }
        return false;
    }

    /// <summary>The same answer for a test, which holds it to the walk it replaced: today's table, read now.</summary>
    internal static bool HasLivingKinState(Campaign campaign, Nation owner, string culture) =>
        HasKinState(campaign, KinTable(campaign), owner, culture);

    // The groups of the region that are already counted under the people everyone is shifting
    // towards, in the region's own order. One per thread: regions are worked side by side.
    private static bool AssimilateSoA(
        Campaign campaign, ScenarioState state, PopulationSoA soa, int slot, int offset, int count,
        KinCache kinTable, Dictionary<int, Nation> nationsByMap, CoalesceScratch scratch)
    {
        var defines = campaign.Defines;
        var annual = defines.DemographyAssimilationAnnual;
        if (annual <= 0f || count < 2) return false;
        var owner = nationsByMap.GetValueOrDefault(state.NationMapIndex);
        if (owner is null) return false;
        var interval = Math.Clamp(defines.EconomyTickDays, 1, 365) / 365f;
        var population = Math.Max(1L, state.Population);

        var cIds = soa.RawCultureId;
        var rIds = soa.RawReligionId;
        var pIds = soa.RawProfessionId;
        var csArr = soa.RawClassAndSector;
        var sizeArr = soa.RawSize;
        var empArr = soa.RawEmployment;
        var wlthArr = soa.RawWealth;
        var solArr = soa.RawStandardOfLiving;
        var radArr = soa.RawRadicalism;

        if (kinTable.Census is null || !kinTable.Census.Read(slot, soa, PeopleHere))
        {
            // Fast-path homogeneous regions using ushort CultureId without string decoding.
            var hasRun = false;
            ushort runCid = 0;
            long runPeople = 0;
            var peoplePopulated = false;
            for (var i = 0; i < count; i++)
            {
                var idx = offset + i;
                var sz = sizeArr[idx];
                var cid = cIds[idx];
                if (sz <= 0 || cid == 0) continue;
                if (hasRun && cid == runCid) { runPeople += sz; continue; }
                if (hasRun)
                {
                    if (!peoplePopulated)
                    {
                        PeopleHere.Clear();
                        peoplePopulated = true;
                    }
                    CollectionsMarshal.GetValueRefOrAddDefault(PeopleHere, soa.GetCulture(runCid), out _) += runPeople;
                }
                hasRun = true;
                runCid = cid;
                runPeople = sz;
            }
            if (!peoplePopulated) return false;
            if (hasRun)
                CollectionsMarshal.GetValueRefOrAddDefault(PeopleHere, soa.GetCulture(runCid), out _) += runPeople;
        }
        if (PeopleHere.Count < 2) return false;

        string majority = null;
        long majorityPeople = 0;
        foreach (var (culture, people) in PeopleHere)
            if (majority is null || people > majorityPeople ||
                people == majorityPeople && string.CompareOrdinal(culture, majority) < 0)
            {
                majority = culture;
                majorityPeople = people;
            }
        var national = DemographyCatalog.PrimaryCulture(owner.Tag);
        var target = !string.IsNullOrEmpty(national) &&
                     PeopleHere.GetValueOrDefault(national) >= population * defines.DemographyAssimilationNationalShare
            ? national
            : majority;
        if (!kinTable.CultureIds.TryGetValue(target, out var targetCid))
            targetCid = soa.InternCulture(target);
        var targetFamily = DemographyCatalog.Culture(target)?.Group ?? "";
        var targetFaiths = DemographyCatalog.FaithOf(target);
        var ownerPrimary = DemographyCatalog.PrimarySet(owner.Tag);
        var schooling = Math.Clamp(0.5f + state.Literacy, 0.5f, 1.5f);
        var calm = Math.Clamp(1f - state.Radicalism, 0.05f, 1f);
        var policy = NationalModifiers.FactorSlot(owner, NationalModifiers.SlotAssimilation);

        var hasLastCid = false;
        ushort lastCid = 0;
        var stays = false;
        float kin = 1f, size = 1f;
        var hasKin = false;
        var hasLastRid = false;
        ushort lastRid = 0;
        var faith = 1f;
        // Keep name matching, religion and all policy rules in one place.
        // -1 marks a destination (including empty groups), 0 an untouched row.
        if (scratch.Rates.Length < count) scratch.Rates = new float[count];
        var rates = scratch.Rates;
        var destination = false;

        for (var i = 0; i < count; i++)
        {
            var idx = offset + i;
            var sz = sizeArr[idx];
            var cid = cIds[idx];
            if (sz <= 0 || cid == 0)
            {
                rates[i] = cid == targetCid || string.Equals(soa.GetCulture(cid), target, StringComparison.OrdinalIgnoreCase) ? -1f : 0f;
                continue;
            }
            if (!hasLastCid || cid != lastCid)
            {
                hasLastCid = true;
                lastCid = cid;
                var cName = soa.GetCulture(cid);
                destination = cid == targetCid || string.Equals(cName, target, StringComparison.OrdinalIgnoreCase);
                stays = destination || (ownerPrimary is not null && ownerPrimary.Contains(cName));
                if (!stays)
                {
                    var family = DemographyCatalog.Culture(cName)?.Group ?? "";
                    kin = family.Length > 0 && (ReferenceEquals(family, targetFamily) ||
                        string.Equals(family, targetFamily, StringComparison.OrdinalIgnoreCase)) ? 2f : 1f;
                    size = Math.Clamp(1f - PeopleHere.GetValueOrDefault(cName) / (float)population, 0.2f, 1f);
                    hasKin = HasKinState(campaign, kinTable, owner, cName);
                }
            }
            if (stays)
            {
                rates[i] = destination ? -1f : 0f;
                continue;
            }
            var rid = rIds[idx];
            if (!hasLastRid || rid != lastRid)
            {
                hasLastRid = true;
                lastRid = rid;
                faith = SharesFaith(soa.GetReligion(rid), targetFaiths) ? 1f : 0.4f;
            }
            var rate = annual * interval * kin * faith * size * schooling * calm * (hasKin ? 0.6f : 1f) * policy;
            rates[i] = rate > 0f ? rate : 0f;
        }

        var appended = scratch.Appended;
        var result = Kernels.NativeCohortMerge.Shift(rIds.AsSpan(offset, count), pIds.AsSpan(offset, count),
            csArr.AsSpan(offset, count), rates, sizeArr.AsSpan(offset, count), scratch.NewSources, scratch.NewSizes);
        void AddGroup(int idx, long moved) => appended.Add(new PopulationSoA.PendingSoaRow
        {
            CultureId = targetCid, ReligionId = rIds[idx], ProfessionId = pIds[idx], ClassAndSector = csArr[idx],
            Size = moved, Employment = empArr[idx], Wealth = wlthArr[idx],
            StandardOfLiving = solArr[idx], Radicalism = radArr[idx]
        });
        if (result >= 0)
        {
            for (int i = 0; i < result - 1; i++)
                AddGroup(offset + scratch.NewSources[i], scratch.NewSizes[i]);
            return result != 0;
        }

        var targetPrepared = false;
        var targetIndices = scratch.TargetIndices;
        var changed = false;
        for (var i = 0; i < count; i++)
        {
            var rate = rates[i];
            if (rate <= 0) continue;
            var idx = offset + i;
            var rid = rIds[idx];
            var sz = sizeArr[idx];
            var moved = Math.Min(sz, (long)Math.Round(sz * (double)rate));
            if (moved <= 0 && rate > 0f && sz <= 10)
                moved = Math.Min(sz, sz <= 3 ? sz : 1L);
            if (moved <= 0) continue;
            sizeArr[idx] = sz - moved;
            changed = true;
            if (!targetPrepared)
            {
                targetPrepared = true;
                targetIndices.Clear();
                for (var ci = 0; ci < count; ci++)
                    if (rates[ci] == -1f) targetIndices.Add(offset + ci);
            }

            var likeCs = csArr[idx];
            var likeClass = likeCs & 0x0F;
            var likeSector = likeCs >> 4;
            var likePro = pIds[idx];
            var matchedIdx = -1;
            for (var ti = 0; ti < targetIndices.Count; ti++)
            {
                var candIdx = targetIndices[ti];
                if ((csArr[candIdx] & 0x0F) == likeClass && (csArr[candIdx] >> 4) == likeSector &&
                    rIds[candIdx] == rid && pIds[candIdx] == likePro)
                {
                    matchedIdx = candIdx;
                    break;
                }
            }
            if (matchedIdx >= 0)
            {
                sizeArr[matchedIdx] += moved;
                continue;
            }
            var matchedAppended = -1;
            var spanApp = CollectionsMarshal.AsSpan(appended);
            for (var ai = 0; ai < spanApp.Length; ai++)
            {
                ref readonly var ar = ref spanApp[ai];
                if ((ar.ClassAndSector & 0x0F) == likeClass && (ar.ClassAndSector >> 4) == likeSector &&
                    ar.ReligionId == rid && ar.ProfessionId == likePro)
                {
                    matchedAppended = ai;
                    break;
                }
            }
            if (matchedAppended >= 0)
            {
                spanApp[matchedAppended].Size += moved;
                continue;
            }
            AddGroup(idx, moved);
        }
        return changed;
    }

    private static bool SharesFaith(string religion, IReadOnlyList<(string Religion, float Share)> faiths)
    {
        if (string.IsNullOrEmpty(religion) || faiths.Count == 0) return true;
        for (var i = 0; i < faiths.Count; i++)
        {
            var r = faiths[i].Religion;
            if (ReferenceEquals(r, religion) || string.Equals(r, religion, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>
    /// The country's age structure, aggregated once per review so that anything that needs it - a
    /// modifier source with no campaign in hand, a tooltip, a chart - reads one number instead of
    /// walking a thousand regions.
    /// </summary>
    [ThreadStatic] private static AggregateScratch _aggregateScratch;

    private sealed class AggregateScratch
    {
        public uint[] StateOffsets = Array.Empty<uint>();
        public float[] OutYoung = Array.Empty<float>();
        public float[] OutOld = Array.Empty<float>();
        public float[] OutWorking = Array.Empty<float>();
        public float[] OutOldExcess = Array.Empty<float>();
        public long[] OutBirths = Array.Empty<long>();
        public long[] OutDeaths = Array.Empty<long>();
        public long[] OutMigration = Array.Empty<long>();

        public long[] StatePop = Array.Empty<long>();
        public float[] StateYoung = Array.Empty<float>();
        public float[] StateOld = Array.Empty<float>();
        public long[] StateBirths = Array.Empty<long>();
        public long[] StateDeaths = Array.Empty<long>();
        public long[] StateMigration = Array.Empty<long>();

        public void EnsureNations(int nationCount)
        {
            if (StateOffsets.Length < nationCount + 1)
                StateOffsets = new uint[Math.Max(nationCount + 1, StateOffsets.Length == 0 ? 128 : StateOffsets.Length * 2)];
            if (OutYoung.Length >= nationCount) return;
            var cap = Math.Max(nationCount, OutYoung.Length == 0 ? 128 : OutYoung.Length * 2);
            OutYoung = new float[cap];
            OutOld = new float[cap];
            OutWorking = new float[cap];
            OutOldExcess = new float[cap];
            OutBirths = new long[cap];
            OutDeaths = new long[cap];
            OutMigration = new long[cap];
        }

        public void EnsureStates(int stateCount)
        {
            if (StatePop.Length >= stateCount) return;
            var cap = Math.Max(stateCount, StatePop.Length == 0 ? 512 : StatePop.Length * 2);
            StatePop = new long[cap];
            StateYoung = new float[cap];
            StateOld = new float[cap];
            StateBirths = new long[cap];
            StateDeaths = new long[cap];
            StateMigration = new long[cap];
        }
    }

    public static void Aggregate(Campaign campaign)
    {
        var nations = campaign.Nations;
        if (nations.Count == 0) return;
        campaign.StatesOf(0);
        var defaultYoung = campaign.Defines.DemographyYoungShareDefault;
        var defaultOld = campaign.Defines.DemographyOldShareDefault;
        var defaultWorking = WorkingShare(null);
        var refOld = campaign.Defines.DemographyReferenceOldShare;

        var nationCount = nations.Count;
        if (!Kernels.NativeKernelsLoader.EnableDemoAggregateDefault)
        {
            Kernels.KernelTelemetry.RecordFallback(Kernels.KernelId.DemoAggregateNations, Kernels.KernelFallbackReason.FlagDisabled, 0, nationCount);
        }
        else if (Kernels.NativeKernelsLoader.HasCapability(Kernels.NativeKernelsLoader.CapEconomyDemo))
        {
            var tPackAgg = Kernels.KernelTelemetry.Begin();
            var scratch = _aggregateScratch ??= new AggregateScratch();
            scratch.EnsureNations(nationCount);
            var offsets = scratch.StateOffsets;
            var totalStates = 0;
            offsets[0] = 0;
            for (var n = 0; n < nationCount; n++)
            {
                var states = campaign.StatesOf(nations[n]);
                totalStates += states.Length;
                offsets[n + 1] = (uint)totalStates;
            }

            scratch.EnsureStates(totalStates);
            var pos = 0;
            for (var n = 0; n < nationCount; n++)
            {
                var states = campaign.StatesOf(nations[n]);
                for (var s = 0; s < states.Length; s++)
                {
                    var state = states[s];
                    scratch.StatePop[pos] = state.Population;
                    scratch.StateYoung[pos] = state.YoungShare;
                    scratch.StateOld[pos] = state.OldShare;
                    scratch.StateBirths[pos] = state.ReviewBirths;
                    scratch.StateDeaths[pos] = state.ReviewDeaths;
                    scratch.StateMigration[pos] = state.ReviewNetMigration;
                    pos++;
                }
            }
            Kernels.KernelTelemetry.EndPack(Kernels.KernelId.DemoAggregateNations, tPackAgg);

            if (Kernels.NativeEconomyDemoKernels.TryAggregateNations(
                    nationCount,
                    offsets.AsSpan(0, nationCount + 1),
                    scratch.StatePop.AsSpan(0, totalStates),
                    scratch.StateYoung.AsSpan(0, totalStates),
                    scratch.StateOld.AsSpan(0, totalStates),
                    scratch.StateBirths.AsSpan(0, totalStates),
                    scratch.StateDeaths.AsSpan(0, totalStates),
                    scratch.StateMigration.AsSpan(0, totalStates),
                    totalStates,
                    defaultYoung,
                    defaultOld,
                    defaultWorking,
                    refOld,
                    scratch.OutYoung.AsSpan(0, nationCount),
                    scratch.OutOld.AsSpan(0, nationCount),
                    scratch.OutWorking.AsSpan(0, nationCount),
                    scratch.OutOldExcess.AsSpan(0, nationCount),
                    scratch.OutBirths.AsSpan(0, nationCount),
                    scratch.OutDeaths.AsSpan(0, nationCount),
                    scratch.OutMigration.AsSpan(0, nationCount)))
            {
                var tApplyAgg = Kernels.KernelTelemetry.Begin();
                for (var n = 0; n < nationCount; n++)
                {
                    var nation = nations[n];
                    var hasStates = offsets[n + 1] > offsets[n];
                    nation.YoungShare = scratch.OutYoung[n];
                    nation.OldShare = scratch.OutOld[n];
                    nation.WorkingShare = scratch.OutWorking[n];
                    if (hasStates) nation.OldShareExcess = scratch.OutOldExcess[n];
                    nation.ReviewBirths = scratch.OutBirths[n];
                    nation.ReviewDeaths = scratch.OutDeaths[n];
                    nation.ReviewNetMigration = scratch.OutMigration[n];
                }
                Kernels.KernelTelemetry.EndApply(Kernels.KernelId.DemoAggregateNations, tApplyAgg);
                return;
            }
        }

        for (var n = 0; n < nationCount; n++)
        {
            var nation = nations[n];
            var states = campaign.StatesOf(nation);
            if (states.Length == 0)
            {
                nation.YoungShare = defaultYoung;
                nation.OldShare = defaultOld;
                nation.ReviewBirths = nation.ReviewDeaths = nation.ReviewNetMigration = 0;
                nation.WorkingShare = defaultWorking;
                continue;
            }
            double people = 0, young = 0, old = 0;
            long births = 0, deaths = 0, migration = 0;
            for (var s = 0; s < states.Length; s++)
            {
                var state = states[s];
                var size = Math.Max(0, state.Population);
                people += size;
                young += size * state.YoungShare;
                old += size * state.OldShare;
                births += state.ReviewBirths;
                deaths += state.ReviewDeaths;
                migration += state.ReviewNetMigration;
            }
            var total = Math.Max(1d, people);
            nation.YoungShare = (float)(young / total);
            nation.OldShare = (float)(old / total);
            nation.WorkingShare = Math.Clamp(1f - nation.YoungShare - nation.OldShare, 0.05f, 0.95f);
            nation.OldShareExcess = Math.Max(0f, nation.OldShare - refOld);
            nation.ReviewBirths = births;
            nation.ReviewDeaths = deaths;
            nation.ReviewNetMigration = migration;
        }
    }

    /// <summary>
    /// What a country's age structure costs it, through the ordinary modifier sources: past the
    /// reference old share a government carries pensions, hospitals and a smaller workforce, and an
    /// unusually young country carries schools instead. Both are paid in the numbers a player already
    /// watches, and neither is a rule of its own.
    /// </summary>
    public static void AddTo(Dictionary<string, float> totals, Nation nation)
    {
        if (nation is null || nation.WorkingShare <= 0f) return;
        var excess = nation.OldShareExcess;
        if (excess > 0.005f)
        {
            CollectionsMarshal.GetValueRefOrAddDefault(totals, "stability_weekly", out _) -= excess * 0.05f;
            CollectionsMarshal.GetValueRefOrAddDefault(totals, "living_weekly", out _) -= excess * 0.04f;
            return;
        }
        if (nation.YoungShare > 0.34f)
        {
            CollectionsMarshal.GetValueRefOrAddDefault(totals, "living_weekly", out _) -= 0.004f;
            CollectionsMarshal.GetValueRefOrAddDefault(totals, "stability_weekly", out _) += 0.003f;
        }
    }

    public static IEnumerable<(string Source, IReadOnlyDictionary<string, float> Modifiers)> Sources(Nation nation)
    {
        if (nation is null || nation.WorkingShare <= 0f) yield break;
        var excess = nation.OldShareExcess;
        if (excess > 0.005f)
        {
            var modifiers = nation.DemographicCycleModifiers ??= new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            modifiers.Clear();
            modifiers["stability_weekly"] = -excess * 0.05f;
            modifiers["living_weekly"] = -excess * 0.04f;
            yield return (Loc.Get("A country growing old"), modifiers);
            yield break;
        }
        if (nation.YoungShare > 0.34f)
        {
            var modifiers = nation.DemographicCycleModifiers ??= new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            modifiers.Clear();
            modifiers["living_weekly"] = -0.004f;
            modifiers["stability_weekly"] = 0.003f;
            yield return (Loc.Get("A country full of young people"), modifiers);
        }
    }

    /// <summary>
    /// Why the population moved, in the words a tooltip shows: births, deaths, who came and who
    /// left, and what the age structure is doing about it. Every figure here is one the simulation
    /// has already worked out for its own reasons.
    /// </summary>
    public static string Explain(Campaign campaign, Nation nation) => Explain(campaign, nation, null);

    // The summary and the tooltip can share the same census within one refresh.
    public static string Explain(Campaign campaign, Nation nation, string vitalStatus)
    {
        if (campaign is null || nation is null) return "";
        var defines = campaign.Defines;
        var young = nation.YoungShare;
        var working = nation.WorkingShare;
        var old = nation.OldShare;
        var net = nation.ReviewBirths - nation.ReviewDeaths + nation.ReviewNetMigration;
        vitalStatus ??= HouseholdEconomy.NationalVitalSummary(campaign, nation).StatusKey;
        var lines = new List<string>
        {
            $"{nation.DisplayName} · {Loc.Get(vitalStatus)}",
            Loc.Format("Births {0}, deaths {1}, migration {2} since the last review: {3}.",
                Fmt.Number(nation.ReviewBirths), Fmt.Number(nation.ReviewDeaths),
                Fmt.Number(nation.ReviewNetMigration), (net >= 0 ? "+" : "−") + Fmt.Number(Math.Abs(net))),
            Loc.Format("Young {0}, of working age {1}, past it {2}.", Fmt.Percent(young),
                Fmt.Percent(working), Fmt.Percent(old))
        };
        if (vitalStatus == "Demographic winter (dying of old age)")
            lines.Add(Loc.Get("Demographic collapse from aging: the shrinking working generation cannot support the retired cohorts."));
        else if (vitalStatus == "Demographic boom")
            lines.Add(Loc.Get("Demographic explosion: abundant youth cohort fuels economic growth but demands schools and employment."));
        else if (old > defines.DemographyReferenceOldShare + 0.02f)
            lines.Add(Loc.Get("The country is growing old: fewer are born, more die, and the workers carry the rest."));
        else if (young > 0.34f)
            lines.Add(Loc.Get("The country is young: births are high and there are more mouths than jobs."));
        else
            lines.Add(Loc.Get("The age structure is close to what the country is used to."));

        var migShare = Math.Abs(nation.ReviewNetMigration) / (double)Math.Max(1, nation.Population);
        if (nation.ReviewNetMigration > 0)
        {
            if (migShare >= defines.DemographyFloodShare)
                lines.Add(Loc.Get("Massive immigration influx: foreign cultures are rapidly growing in host regions."));
            else
                lines.Add(Loc.Get("More people are arriving than leaving, and they bring the culture of where they came from."));
        }
        else if (nation.ReviewNetMigration < 0)
        {
            if (migShare >= defines.DemographyFloodShare)
                lines.Add(Loc.Get("Massive emigration outflow: specialists and workers are fleeing abroad."));
            else
                lines.Add(Loc.Get("More people are leaving than arriving, and they leave with their skills."));
        }
        return string.Join("\n", lines);
    }
}

public sealed partial class Nation
{
    /// <summary>What the age structure adds, kept between asks. Not saved; refilled from scratch.</summary>
    internal Dictionary<string, float> DemographicCycleModifiers;
}

public sealed partial class Defines
{
    /// <summary>Whether regions are worked side by side on the thread pool (demography, regional economy). Off: one at a time.</summary>
    public bool ParallelRegions { get; set; } = true;
}
