using System;
using System.Buffers;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
#if NET9_0_OR_GREATER
using System.Numerics.Tensors;
#endif
using System.Runtime.InteropServices;
using System.Text.Json;
using ZeroAlloc.Collections;

namespace DealOrForce.Simulation;
public static partial class EconomySystem
{
    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign)) { }
    }

    /// <summary>
    /// The week, in stages: the market, then the countries a batch at a time. A smoothed frame
    /// loop (Campaign.StepFor) spreads them over frames; everything else runs them straight
    /// through. Either way they are the same work in the same order - nothing else touches the
    /// campaign between two stages, because orders wait for the next step.
    /// </summary>
    public static IEnumerable<int> TickStages(Campaign campaign)
    {
        if (!MechanicFeatures.SystemEnabled(campaign, nameof(EconomySystem))) yield break;
        if (campaign.ElapsedDays == 0) yield break;
        var every = Math.Max(1, campaign.Defines.EconomyTickDays);
        var marketDay = campaign.ElapsedDays % campaign.Defines.EconomyTickDays == 0;
        var staggered = campaign.Defines.StaggerWeeklyEconomy || campaign.Defines.EconomyWeekStaggered;
        if (!marketDay && !staggered) yield break;

        if (marketDay)
            using (var market = MarketSystem.TickStages(campaign).GetEnumerator())
            {
                while (true)
                {
                    bool more;
                    using (SimProfiler.Measure("market")) more = market.MoveNext();
                    if (!more) break;
                    yield return 0;
                }
            }

        var nationsList = staggered ? (IReadOnlyList<Nation>)campaign.Nations : campaign.ActiveNations;
        var atWarById = BuildAtWarLookup(campaign, nationsList, out var maxNationId, out var atWarOverflow);
        try
        {
            if (nationsList.Count > 0) ControlTally.World(campaign, 0, 0);
            using var prepList = new HeapPooledList<EconomyNationPrep>(64);
            using var workList = new HeapPooledList<(int PrepIndex, ScenarioState State)>(512);
            var gdpRegions = EconomyValueAdded.WeeklyRegions.Begin(campaign);
            var stability = StabilityCore.WeekIndex.Begin(campaign);
            var batchYieldLimit = Campaign.IsUnboundedStep ? int.MaxValue : 32;
            var ranInBatch = 0;
            for (var index = 0; index < nationsList.Count; index++)
            {
                if (staggered && index % every != campaign.ElapsedDays % every) continue;
                var nation = nationsList[index];
                if (staggered && campaign.IsRetired(nation)) continue;
                if (ranInBatch >= batchYieldLimit && Campaign.StageOverdue())
                {
                    // Defer FlushEconomyBatch until every nation has run ProcessNationEconomyWeek so
                    // cross-nation HeldRegions reads never mix flushed batch-1 states with unflushed batch-2 ones.
                    ranInBatch = 0;
                    yield return 0;
                    // Peace or occupation may have changed the committed holders during the pause.
                    gdpRegions.Invalidate();
                    stability.Invalidate();
                }
                ranInBatch++;
                using var stage = SimProfiler.Measure("economy");
                ProcessNationEconomyWeek(campaign, nation, maxNationId, atWarById, atWarOverflow,
                    prepList, workList, gdpRegions, stability);
            }
            if (prepList.Count > 0)
            {
                using var stage = SimProfiler.Measure("economy");
                FlushEconomyBatch(campaign, prepList, workList, stability);
            }
        }
        finally
        {
            if (maxNationId >= 0) ArrayPool<bool>.Shared.Return(atWarById);
        }
    }

    private static bool[] BuildAtWarLookup(
        Campaign campaign,
        IReadOnlyList<Nation> nationsList,
        out int maxNationId,
        out HashSet<int> atWarOverflow)
    {
        maxNationId = -1;
        for (var i = 0; i < nationsList.Count; i++)
            if (nationsList[i].Id > maxNationId) maxNationId = nationsList[i].Id;
        var atWarById = maxNationId >= 0 ? ArrayPool<bool>.Shared.Rent(maxNationId + 1) : Array.Empty<bool>();
        if (maxNationId >= 0) Array.Clear(atWarById, 0, maxNationId + 1);
        atWarOverflow = null;

        var live = Warfare.LiveWars(campaign);
        for (var wi = 0; wi < live.Count; wi++)
        {
            var w = live[wi];
            MarkWarParticipant(w.AttackerId, maxNationId, atWarById, ref atWarOverflow);
            MarkWarParticipant(w.DefenderId, maxNationId, atWarById, ref atWarOverflow);
            foreach (var id in w.AttackerAllies) MarkWarParticipant(id, maxNationId, atWarById, ref atWarOverflow);
            foreach (var id in w.DefenderAllies) MarkWarParticipant(id, maxNationId, atWarById, ref atWarOverflow);
        }
        return atWarById;
    }

    private static void MarkWarParticipant(int id, int maxNationId, bool[] atWarById, ref HashSet<int> overflow)
    {
        if ((uint)id <= (uint)maxNationId) atWarById[id] = true;
        else (overflow ??= new()).Add(id);
    }

    private static void ProcessNationEconomyWeek(
        Campaign campaign,
        Nation nation,
        int maxNationId,
        bool[] atWarById,
        HashSet<int> atWarOverflow,
        HeapPooledList<EconomyNationPrep> prepList,
        HeapPooledList<(int PrepIndex, ScenarioState State)> workList,
        EconomyValueAdded.WeeklyRegions gdpRegions, StabilityCore.WeekIndex stability)
    {
        MoneyLedger.Close(campaign, nation);
        IncomePenalties.Expire(campaign, nation);
        var states = campaign.StatesOf(nation);
        var fallen = campaign.Fallen.Contains(nation.Id) && states.Length == 0;
        if (nation.Movement is null && (states.Length == 0 || fallen))
        {
            nation.Population = fallen ? 0 : nation.Population;
            nation.Gdp = nation.GrossOutput = 0;
            nation.WeeklyCommodityValueAdded = nation.WeeklyServicesValueAdded = nation.WeeklyIntermediateBurn = 0f;
            nation.WeeklyTaxIncome = nation.WeeklyExpenses = nation.WeeklyBalance = 0;
            return;
        }

        var atWar = (uint)nation.Id <= (uint)maxNationId
            ? atWarById[nation.Id]
            : (atWarOverflow is not null && atWarOverflow.Contains(nation.Id));
        SovereignFinance.Prepare(campaign, nation);
        var weeklyOutput = nation.Gdp / 52f;
        var cabinet = GovernmentFocusCatalog.Of(nation.GovernmentFocus);
        var government = PoliticsCore.GovernmentOf(nation);
        var ideology = PoliticsCore.IdeologyOf(nation);
        var mismatch = PoliticsCore.IsMismatched(nation) ? ideology.MismatchStability : 0f;

        var budget = BudgetCore.Evaluate(nation, weeklyOutput, atWar, MoneyLedger.BudgetWeek(nation), out var interest);
        ApplyNationBudgetAndInflation(campaign, nation, weeklyOutput, atWar, budget, interest);

        var industrialSupply = nation.Market.GetValueOrDefault(Commodity.IndustrialMaterials)?.Satisfaction ?? 1f;
        var energySupply = nation.Market.GetValueOrDefault(Commodity.Energy)?.Satisfaction ?? 1f;
        var marketOutput = 0.65f + industrialSupply * 0.18f + energySupply * 0.17f;

        var macroWave = GeopoliticalCycle.MacroEconomicWave(campaign, nation);
        var sclerosis = GeopoliticalCycle.InstitutionalSclerosis(campaign, nation);
        var conditions = 0.006f + (nation.Stability - 0.5f) * 0.018f - (atWar ? 0.018f : 0f) -
                         nation.ShortageIndex * campaign.Defines.ShortageAnnualGrowthPenalty + budget.Growth +
                         GovernmentFocusRules.AnnualGrowth(nation.GovernmentFocus) +
                         government.Growth + ideology.Growth -
                         (1f - marketOutput) * 0.020f +
                         macroWave * 0.024f - sclerosis * 0.010f;
        nation.Productivity = M.Clamp(nation.Productivity * (1f + conditions / 52f), 0.15f, 4f);

        SecularCycle.Week(campaign, nation, atWar, stability);
        UpdateNationGdpFromProduction(campaign, nation, states, gdpRegions);

        var focusRadicalism = cabinet.Radicalism + government.Radicalism + ideology.Radicalism;
        var cycleRadicalism = (macroWave < -0.15f ? (-macroWave - 0.15f) * 0.0022f : 0f) + sclerosis * 0.0010f;
        var foodSupply = nation.Market.TryGetValue(Commodity.Food, out var fq) ? Math.Clamp(fq.Satisfaction, 0f, 1f) : 1f;
        var medSupply = nation.Market.TryGetValue(Commodity.Pharmaceuticals, out var mq) ? Math.Clamp(mq.Satisfaction, 0f, 1f) : 1f;
        var energySupplyClamped = Math.Clamp(energySupply, 0f, 1f);

        var prepIdx = prepList.Count;
        prepList.Add(new EconomyNationPrep(
            nation, states, conditions, atWar,
            budget.Radicalism, focusRadicalism, foodSupply, energySupplyClamped, medSupply,
            cabinet, government, ideology, budget.Living, budget.Stability, mismatch, cycleRadicalism));
        for (var s = 0; s < states.Length; s++)
            workList.Add((prepIdx, states[s]));
    }

    private static void ApplyNationBudgetAndInflation(
        Campaign campaign,
        Nation nation,
        float weeklyOutput,
        bool atWar,
        BudgetOutcome budget,
        float interest)
    {
        nation.WeeklyTaxIncome = budget.Taxation;
        nation.WeeklyExpenses = budget.Expenses;
        var macroWave = GeopoliticalCycle.MacroEconomicWave(campaign, nation);
        var fiscalBalance = budget.Balance;
        if (macroWave < -0.20f)
        {
            var contraction = (-macroWave - 0.20f) * MathF.Max(0f, budget.GrossRevenue) * 0.25f;
            fiscalBalance -= contraction;
        }
        nation.WeeklyBalance = fiscalBalance;
        nation.SettledPlanBalance = budget.Balance;
        nation.SettledPlanKnown = true;
        nation.SettledRatesSignature = BudgetCore.RatesSignature(nation);
        nation.WeeklyGrossIncome = budget.GrossRevenue;
        nation.WeeklyIncomePenalty = budget.IncomePenalty;
        MoneyLedger.BookPenalty(nation, budget.IncomePenalty);

        if (nation.IsHuman)
        {
            BudgetCore.Itemise(nation, weeklyOutput, atWar, campaign);
            nation.Budget.Settle(fiscalBalance, Loc.Get("rounding"));
        }

        RegionalAutonomy.PayWeek(campaign, nation);
        SovereignFinance.Settle(campaign, nation, fiscalBalance, interest);
        if (!nation.IsHuman || Delegation.Holds(nation, Delegation.Budget))
            SovereignFinance.ManageLiquidity(campaign, nation);
        ProductionMethods.EvaluateAi(campaign, nation);
        NationalAmbitions.TickWeekly(campaign, nation);

        var scarcity = MathF.Max(0f, nation.ShortageIndex - campaign.Defines.ScarcityTolerance);
        InflationCore.Tick(campaign, nation, weeklyOutput, atWar, scarcity);
        if (macroWave > 0.45f)
            nation.Inflation = M.Clamp(nation.Inflation + (macroWave - 0.45f) * 0.0028f, InflationCore.Weights.Floor, InflationCore.Weights.Ceiling);
        else if (macroWave < -0.35f && nation.PublicDebt > nation.Gdp * 0.6f)
            nation.Inflation = M.Clamp(nation.Inflation + (-macroWave - 0.35f) * 0.0032f, InflationCore.Weights.Floor, InflationCore.Weights.Ceiling);
    }

    // Organic value-added metrics (WeeklyCommodityValueAdded, WeeklyServicesValueAdded, WeeklyIntermediateBurn,
    // per-state RegionalIntermediateBurn / RegionalValueAdded) are read from buildings and markets, not from
    // cohorts, so they need no PopulationGroup; the cohort side of the week runs on PopulationSoA
    // (EconomyCore.SoA.cs, HouseholdEconomy.SoA.cs).
    private static void UpdateNationGdpFromProduction(Campaign campaign, Nation nation, ScenarioState[] states,
        EconomyValueAdded.WeeklyRegions gdpRegions)
    {
        float commodityVa = 0f, servicesVa = 0f, burn = 0f;
        var weeklyVa = campaign.Defines.OrganicValueAddedGdpEnabled
            ? EconomyValueAdded.ComputeNationWeeklyValueAdded(
                campaign, nation, out commodityVa, out servicesVa, out burn, true, gdpRegions)
            : nation.GrossOutput;
        if (campaign.Defines.OrganicValueAddedGdpEnabled)
        {
            nation.WeeklyCommodityValueAdded = commodityVa;
            nation.WeeklyServicesValueAdded = servicesVa;
            nation.WeeklyIntermediateBurn = burn;
        }

        ApplyWeeklyGdp(campaign, nation, states, weeklyVa);
    }

    internal static void ApplyWeeklyGdp(Campaign campaign, Nation nation, ScenarioState[] states, float weeklyVa)
    {
        // A residual market quote can survive even after the last home region
        // stopped contributing. It cannot price the whole pre-transfer economy.
        // Preserve the last usable scale and let GDP converge to actual output.
        bool calibrating = campaign.ElapsedDays < campaign.Defines.OutputSpinUpDays || nation.RepriceAfterJobChange;
        nation.RepriceAfterJobChange = false;
        if (calibrating && weeklyVa > 0f && nation.Gdp > 0f &&
            HasDomesticOutputBase(campaign, states))
        {
            var spun = nation.Gdp / (weeklyVa * 52d);
            if (double.IsFinite(spun) && spun > 0d && spun < float.MaxValue) nation.OutputScale = (float)spun;
        }
        if (weeklyVa <= 0f || nation.OutputScale <= 0f) return;

        var target = weeklyVa * 52d * nation.OutputScale;
        var next = nation.Gdp + (target - nation.Gdp) * campaign.Defines.GdpConvergenceRate;
        if (!double.IsFinite(target) || !double.IsFinite(next) || next > float.MaxValue || next < -float.MaxValue)
            throw new CampaignIntegrityException("country " + nation.Tag + ".Gdp from production");
        nation.Gdp = (float)Math.Max(Nation.GdpEpsilon, next);
    }

    private static bool HasDomesticOutputBase(Campaign campaign, ScenarioState[] states)
    {
        // A temporary loss of productive regions shrinks weekly VA, not the
        // price of the output. Recalibrating here would multiply the value
        // of the returned regions when their administration changes back.
        if (campaign.Defines.PreserveOccupiedOutputScale)
        {
            foreach (var state in states)
                if (HeldRegions.Administered(campaign, state)) return false;
            return states.Length != 0;
        }
        foreach (var state in states)
            if (!HeldRegions.Administered(campaign, state)) return true;
        return false;
    }

    private readonly record struct EconomyNationPrep(
        Nation Nation,
        ScenarioState[] States,
        float AnnualGrowth,
        bool AtWar,
        float WelfareRadicalism,
        float FocusRadicalism,
        float FoodSupply,
        float EnergySupply,
        float MedSupply,
        GovernmentFocusDefinition Cabinet,
        GovernmentDefinition Government,
        IdeologyDefinition Ideology,
        float BudgetLiving,
        float BudgetStability,
        float Mismatch,
        float CycleRadicalism);

    private sealed class EconomyFlushBatchScratch
    {
        public bool[] HouseholdDone = Array.Empty<bool>();
        public Nation[] VitalNations = Array.Empty<Nation>();
        public ScenarioState[] VitalStates = Array.Empty<ScenarioState>();
        public bool[] VitalAtWar = Array.Empty<bool>();
        public float[] OutBirth = Array.Empty<float>();
        public float[] OutDeath = Array.Empty<float>();
        public float[] OutOldBurden = Array.Empty<float>();
        public long[] OutRb = Array.Empty<long>();
        public long[] OutRd = Array.Empty<long>();

        public float[] NationSol = Array.Empty<float>();
        public float[] WeeklyRadDelta = Array.Empty<float>();
        public float[] CycleRad = Array.Empty<float>();
        public float[] StateSol = Array.Empty<float>();
        public float[] StateRad = Array.Empty<float>();
        public long[] GroupTotals = Array.Empty<long>();
        public int[] GroupTotalRevisions = Array.Empty<int>();
        public readonly SoATotalsScratch SoATotals = new();

        public void EnsureCapacity(int count)
        {
            if (HouseholdDone.Length >= count) return;
            var cap = Math.Max(count + 64, 512);
            HouseholdDone = new bool[cap];
            VitalNations = new Nation[cap];
            VitalStates = new ScenarioState[cap];
            VitalAtWar = new bool[cap];
            OutBirth = new float[cap];
            OutDeath = new float[cap];
            OutOldBurden = new float[cap];
            OutRb = new long[cap];
            OutRd = new long[cap];
            NationSol = new float[cap];
            WeeklyRadDelta = new float[cap];
            CycleRad = new float[cap];
            StateSol = new float[cap];
            StateRad = new float[cap];
            GroupTotals = new long[cap];
            GroupTotalRevisions = new int[cap];
        }
    }

    [ThreadStatic] private static EconomyFlushBatchScratch _flushScratch;

    private static void FlushEconomyBatch(Campaign campaign, HeapPooledList<EconomyNationPrep> preps,
        HeapPooledList<(int PrepIndex, ScenarioState State)> work, StabilityCore.WeekIndex stability)
    {
        const int FlatStateParallelMin = 16;
        using (SimProfiler.Measure("eco:states"))
        {
            var workCount = work.Count;
            var parallel = workCount >= DeterministicParallel.EffectiveMinItems(FlatStateParallelMin) &&
                           DeterministicParallel.Enabled(campaign);
            // The fused path still uses native household kernels. Only the later batch of
            // vital rates and state updates is replaced by the existing per-region pass.
            if (!(parallel && Kernels.NativeKernelsLoader.FuseRegionWeek) &&
                workCount >= 8 &&
                campaign.Defines.HouseholdDynamicsEnabled &&
                Kernels.NativeKernelsLoader.EnableEconomyDemoDefault &&
                Kernels.NativeKernelsLoader.HasCapability(Kernels.NativeKernelsLoader.CapEconomyDemo))
            {
                var scratch = _flushScratch ??= new EconomyFlushBatchScratch();
                scratch.EnsureCapacity(workCount);

                DeterministicParallel.ForRange(campaign, 0, workCount, (from, to) =>
                {
                    for (var i = from; i < to; i++)
                    {
                        var (prepIdx, state) = work[i];
                        var p = preps[prepIdx];
                        scratch.HouseholdDone[i] = HouseholdEconomy.ReviewGroupsForBatch(
                            campaign, p.Nation, state, p.AnnualGrowth,
                            p.FoodSupply, p.EnergySupply, p.MedSupply,
                            MarketSystem.RegionalJobDemand(campaign, p.Nation, state));
                    }
                }, minItems: FlatStateParallelMin);

                var vitalCount = 0;
                for (var i = 0; i < workCount; i++)
                {
                    if (!scratch.HouseholdDone[i]) continue;
                    var (prepIdx, state) = work[i];
                    var p = preps[prepIdx];
                    scratch.VitalNations[vitalCount] = p.Nation;
                    scratch.VitalStates[vitalCount] = state;
                    scratch.VitalAtWar[vitalCount] = p.AtWar;
                    vitalCount++;
                }

                if (vitalCount > 0)
                {
                    var interval = Math.Clamp(campaign.Defines.EconomyTickDays, 1, 365) / 365f;
                    HouseholdEconomy.ComputeVitalRatesBatch(
                        campaign,
                        scratch.VitalNations.AsSpan(0, vitalCount),
                        scratch.VitalStates.AsSpan(0, vitalCount),
                        scratch.VitalAtWar.AsSpan(0, vitalCount),
                        interval,
                        scratch.OutBirth.AsSpan(0, vitalCount),
                        scratch.OutDeath.AsSpan(0, vitalCount),
                        scratch.OutOldBurden.AsSpan(0, vitalCount),
                        scratch.OutRb.AsSpan(0, vitalCount),
                        scratch.OutRd.AsSpan(0, vitalCount));
                    // Every surviving region's cohort total in one pass over the store (native kernel when
                    // loaded), so the births-and-deaths spread below does not re-add each slice.
                    AggregateGroupTotalsSoA(campaign, scratch.VitalStates.AsSpan(0, vitalCount),
                        scratch.GroupTotals.AsSpan(0, vitalCount), scratch.GroupTotalRevisions.AsSpan(0, vitalCount),
                        scratch.SoATotals);
                    for (var vi = 0; vi < vitalCount; vi++)
                    {
                        HouseholdEconomy.FinishBatchedVitalStep(
                            campaign, scratch.VitalNations[vi], scratch.VitalStates[vi],
                            scratch.OutRb[vi], scratch.OutRd[vi],
                            KnownGroupTotal(scratch.VitalStates[vi], scratch.GroupTotals[vi], scratch.GroupTotalRevisions[vi]));
                        scratch.VitalNations[vi] = null;
                        scratch.VitalStates[vi] = null;
                    }
                }

                var tPackWeekPost = Kernels.KernelTelemetry.Begin();
                for (var i = 0; i < workCount; i++)
                {
                    var (prepIdx, state) = work[i];
                    var p = preps[prepIdx];
                    var oldSol = state.StandardOfLiving;
                    scratch.NationSol[i] = p.Nation.StandardOfLiving;
                    scratch.StateSol[i] = oldSol;
                    state.StandardOfLiving = M.Lerp(oldSol, p.Nation.StandardOfLiving, 0.04f);
                    scratch.WeeklyRadDelta[i] = RadicalismCore.WeeklyChange(
                        campaign, p.Nation, state, p.AtWar, p.WelfareRadicalism, p.FocusRadicalism);
                    scratch.CycleRad[i] = p.CycleRadicalism;
                    scratch.StateRad[i] = state.Radicalism;
                }
                Kernels.KernelTelemetry.EndPack(Kernels.KernelId.EconStateWeekPost, tPackWeekPost);

                Kernels.NativeCombatSupportKernels.EconStateWeekPost(
                    scratch.NationSol.AsSpan(0, workCount),
                    scratch.WeeklyRadDelta.AsSpan(0, workCount),
                    scratch.CycleRad.AsSpan(0, workCount),
                    scratch.StateSol.AsSpan(0, workCount),
                    scratch.StateRad.AsSpan(0, workCount));

                var tApplyWeekPost = Kernels.KernelTelemetry.Begin();
                for (var i = 0; i < workCount; i++)
                {
                    var (prepIdx, state) = work[i];
                    var p = preps[prepIdx];
                    state.StandardOfLiving = scratch.StateSol[i];
                    state.Radicalism = scratch.StateRad[i];
                    MinorityPressure(campaign, p.Nation, state);
                    MovementRules.MarkPeopleStateDirty(campaign, state);
                }
                Kernels.KernelTelemetry.EndApply(Kernels.KernelId.EconStateWeekPost, tApplyWeekPost);
            }
            else
            {
                DeterministicParallel.ForRange(campaign, 0, workCount, (from, to) =>
                {
                    for (var i = from; i < to; i++)
                    {
                        var (prepIdx, state) = work[i];
                        WeekState(campaign, preps[prepIdx], state);
                    }
                }, minItems: FlatStateParallelMin);
            }

            stability.PrepareSettlement(campaign);
            // A transfer during a budget yield can leave a region in two
            // countries' earlier work lists. Preserve the old interleaved order
            // for that pass, including the point at which acceptance is read.
            for (var pi = 0; pi < preps.Count; pi++)
            {
                if (ReferenceEquals(preps[pi].States, campaign.StatesOf(preps[pi].Nation))) continue;
                Kernels.KernelTelemetry.RecordFallback(Kernels.KernelId.EconStability,
                    Kernels.KernelFallbackReason.InvalidArgs, 0, preps.Count);
                for (var i = 0; i < preps.Count; i++)
                {
                    PrepareNationSettlement(campaign, preps[i]);
                    SettleNationBatchItem(campaign, preps[i], i, stability, native: false);
                }
                return;
            }

            // Acceptance, population and living standards must be current when
            // the regional targets are calculated. War support moves afterwards.
            // This pass does not yield. Each row reads its own country's inputs.
            for (var pi = 0; pi < preps.Count; pi++)
                PrepareNationSettlement(campaign, preps[pi]);
            var batch = stability.Native;
            var native = batch.Begin(campaign, preps.Count, work.Count);
            if (native)
            {
                for (var pi = 0; pi < preps.Count; pi++)
                    batch.Pack(campaign, preps[pi].Nation, pi, stability);
                native = batch.Evaluate(campaign.Population);
            }
            var started = native ? Kernels.KernelTelemetry.Begin() : 0L;
            for (var pi = 0; pi < preps.Count; pi++)
                SettleNationBatchItem(campaign, preps[pi], pi, stability, native);
            if (native) Kernels.KernelTelemetry.EndApply(Kernels.KernelId.EconStability, started);
        }
    }

    private static void PrepareNationSettlement(Campaign campaign, EconomyNationPrep p)
    {
        var nation = p.Nation;
        var states = p.States;
        long totalPopulation = 0;
        for (var s = 0; s < states.Length; s++)
        {
            var state = states[s];
            totalPopulation += state.Population;
            ConquestAcceptance.Week(campaign, nation, state);
        }
        if (states.Length > 0) nation.Population = totalPopulation;

        var focusSol = p.Cabinet.Living + p.Government.Living + p.Ideology.Living;
        var cycleSol = GeopoliticalCycle.MacroEconomicWave(campaign, nation) * 0.0018f -
                       GeopoliticalCycle.InstitutionalSclerosis(campaign, nation) * 0.0005f;
        nation.StandardOfLiving = M.Clamp01(nation.StandardOfLiving + p.AnnualGrowth * 0.004f -
            MathF.Max(0f, nation.ShortageIndex - campaign.Defines.ScarcityTolerance) * campaign.Defines.ShortageSolWeeklyPenalty +
            p.BudgetLiving + focusSol + cycleSol);
        var anchor = M.Clamp01(EconomicLiving(nation) + nation.LivingOffset);
        nation.StandardOfLiving = M.Clamp01(nation.StandardOfLiving +
            (anchor - nation.StandardOfLiving) * campaign.Defines.LivingReversionPerWeek);

        var highTechModifier = 1f;
        if (nation.Market.TryGetValue(Commodity.Electronics, out var electQuote) && electQuote.Demand > 0.05f)
            highTechModifier *= (0.88f + 0.12f * Math.Clamp(electQuote.Satisfaction, 0f, 1f));
        if (nation.Market.TryGetValue(Commodity.RareEarths, out var reQuote) && reQuote.Demand > 0.05f)
            highTechModifier *= (0.90f + 0.10f * Math.Clamp(reQuote.Satisfaction, 0f, 1f));
        var productivityTarget = (0.72f + nation.HumanCapital * 0.50f + p.Cabinet.ProductivityTarget) * highTechModifier;
        nation.Productivity = M.Lerp(nation.Productivity, productivityTarget, 0.015f);

        var securityStability = p.Cabinet.Stability + p.Government.Stability + p.Ideology.Stability + p.Mismatch;
        var limit = StabilityCore.Weights.GovernanceLimit;
        var governance = nation.StabilityGovernance + securityStability + p.BudgetStability;
        governance = EstateCouncil.Governance(campaign, governance);
        nation.StabilityGovernance = M.Clamp(governance, -limit, limit);

        if (p.AtWar || nation.Stability < 0.42f || nation.DebtCondition >= DebtCondition.Default)
            nation.StabilityBias *= 0.996f;
        else if (nation.StabilityBias > 0.12f)
            nation.StabilityBias = 0.12f + (nation.StabilityBias - 0.12f) * 0.999f;
        else if (nation.StabilityBias < -0.10f)
            nation.StabilityBias = -0.10f + (nation.StabilityBias + 0.10f) * 0.999f;
    }

    private static void SettleNationBatchItem(Campaign campaign, EconomyNationPrep p, int index,
        StabilityCore.WeekIndex stability, bool native)
    {
        var nation = p.Nation;
        var drivers = nation.IsHuman ? nation.StabilityDrivers : null;
        var settledStability = native
            ? stability.Native.Apply(campaign, nation, index, drivers)
            : StabilityCore.WeeklyTarget(campaign, nation, drivers, stability);
        nation.Stability = StabilityCore.NextReview(campaign, nation, settledStability);

        var focusWarSupport = p.Cabinet.WarSupport + p.Government.WarSupport + p.Ideology.WarSupport;
        var settledWarSupport = M.Clamp01(nation.WarSupport + focusWarSupport);
        if (nation.IsHuman)
        {
            nation.WarSupportDrivers.Begin("War support, weekly", "share");
            nation.WarSupportDrivers.Add("Government focus on national security", focusWarSupport);
            nation.WarSupportDrivers.Settle(settledWarSupport - nation.WarSupport, "held at its limit");
        }
        nation.WarSupport = settledWarSupport;
    }

    private static void WeekState(Campaign campaign, in EconomyNationPrep p, ScenarioState state)
    {
        var nation = p.Nation;
        if (campaign.Defines.HouseholdDynamicsEnabled)
            HouseholdEconomy.ReviewFast(campaign, nation, state, p.AnnualGrowth, p.FoodSupply, p.EnergySupply, p.MedSupply, p.AtWar);
        else
        {
            var hospital = state.Buildings.GetValueOrDefault(BuildingKind.Hospital);
            var weeklyGrowth = (0.0035f + (state.StandardOfLiving - .5f) * .006f + hospital * .0005f) / 52f;
            AdjustStatePopulation(state, (long)Math.Round(state.Population * weeklyGrowth));
        }
        state.StandardOfLiving = M.Lerp(state.StandardOfLiving, nation.StandardOfLiving, 0.04f);
        state.Radicalism = M.Clamp01(state.Radicalism +
            RadicalismCore.WeeklyChange(campaign, nation, state, p.AtWar, p.WelfareRadicalism, p.FocusRadicalism) +
            p.CycleRadicalism);
        MinorityPressure(campaign, nation, state);
        MovementRules.MarkPeopleStateDirty(campaign, state);
    }

    private static float StableFraction(int value)
    {
        var x = (uint)value * 747796405u + 2891336453u;
        x = ((x >> ((int)(x >> 28) + 4)) ^ x) * 277803737u;
        x = (x >> 22) ^ x;
        return (x & 0xFFFFFF) / 16777216f;
    }
}

public sealed partial class Nation
{
    public float WeeklyCommodityValueAdded;
    public float WeeklyServicesValueAdded;
    public float WeeklyIntermediateBurn;
}

public sealed partial class ScenarioState
{
    public float RegionalIntermediateBurn;
    public float RegionalValueAdded;
}
