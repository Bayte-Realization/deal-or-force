using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal static partial class BenchChecks
{
    [SimBenchReport("--peace-coherence", SimBenchPhase.AfterMap, Order = 294,
        Description = "Check and trace AI borders on --scenario or --load. Use --warm 220 for the default sandbox, --out DIR to save it.")]
    public static int RunPeaceCoherence(SimBenchContext ctx)
    {
        var c = ctx.Campaign;
        if (!ctx.Mapped || c.SimulationFault.Length > 0) return 2;
        var fingerprint = CampaignFingerprint.Of(c);
        Console.WriteLine($"PEACE_WORLD seed={c.Seed} day={c.ElapsedDays} map={c.MapId} fingerprint={fingerprint}");
        if (ctx.Arg("--out") is { Length: > 0 } folder)
        {
            if (File.Exists(Path.Combine(folder, "peace" + SaveSystem.Extension)))
            {
                Console.WriteLine($"A peace snapshot already exists in {folder}");
                return 2;
            }
            Directory.CreateDirectory(folder);
            SaveSystem.Save(folder, "peace", c, "");
        }
        return Check("the peace an AI writes hangs together", ThePeaceAnAiWritesHangsTogether(c, trace: true)) +
               Check("reading proposed peace preserves the campaign", CampaignFingerprint.Of(c) == fingerprint ? "" : "fingerprint changed");
    }

    // The historical comparison spends half the bill for the occupation.
    // If even one whole, signable solution can take the held goal on that
    // allowance, omitting it is still an error. Otherwise prove both that
    // the smaller offer respects the cap and that the ordinary AI draft
    // takes the goal at the actual negotiation budget.
    internal static string CheckHeldPeaceGoal(PeaceFrontierOracle table, PeaceDemand written,
        PeaceFrontierOracle.Limits limits, int held)
    {
        var (_, war, winner, ledger) = table;
        string failure = $"{winner.Tag} occupies {held:N0} province(s) of the region it declared war over " +
            "and demanded none of them";
        if (!table.Ordinary) return failure;
        var cap = Math.Min(limits.Budget, ledger.Budget);
        var search = table.Search(new(cap, int.MaxValue));
        Console.WriteLine($"PEACE_HELD_GOAL original=FAIL {failure}. goal={war.ClaimedStateMapIndex} " +
            $"cap={cap:R} floor={search.GoalFloor:R} recipients={search.Recipients} regions={search.Regions} " +
            $"complete={search.Incomplete.Length == 0} legal={search.Feasible}");
        if (search.Best is not null) return $"{failure}, attainable [{search.Best}]";
        if (search.Incomplete.Length > 0 || search.RequiredGoal <= 0)
            return $"{failure}, no proof of impossibility ({search.Incomplete})";
        var invalid = table.VerifyBill(written, new(cap, limits.MaxStranded));
        if (invalid.Length > 0) return $"{failure}, invalid constrained draft ({invalid})";

        var reason = VerifyOrdinaryGoal(table, written, new(cap, limits.MaxStranded));
        return reason.Length > 0 ? $"{failure}, ordinary draft failed ({reason})" : "";
    }

    private static string VerifyOrdinaryGoal(PeaceFrontierOracle table, PeaceDemand written,
        PeaceFrontierOracle.Limits limits)
    {
        var (c, war, winner, ledger) = table;
        var allowance = AiStatecraft.PeaceDraftBudget(c, war, ledger);
        var ordinary = new PeaceDemand { WarId = war.Id, ProposerId = winner.Id };
        AiStatecraft.WriteDemand(c, winner, war, ledger, ordinary, allowance);
        if (ordinary.BeneficiaryId == -1 && !war.Limited && !war.Stalled)
            AiStatecraft.ConsiderSubjugation(c, winner, war, ledger, ordinary, allowance);
        var cap = Math.Min(ledger.Budget, allowance);
        var reason = table.VerifyBill(ordinary, new(cap, limits.MaxStranded), war.ClaimedStateMapIndex);
        var regions = ordinary.Provinces.Select(p => (int)c.ProvinceMap.ProvinceToState[p]).Distinct();
        Console.WriteLine($"PEACE_HELD_GOAL constrained={ledger.Cost(written):R}/{limits.Budget:R} " +
            $"ordinary={ledger.Cost(ordinary):R}/{allowance:R} receiver={PeaceConference.Beneficiary(c, ordinary)?.Tag} " +
            $"regions={string.Join(",", regions)} provinces={ordinary.Provinces.Count} verified={reason.Length == 0} {reason}");
        if (reason.Length > 0) TraceOrdinaryGoalFailure(table, cap);
        return reason;
    }

    // Keep an omitted ordinary goal red. Show separately whether another
    // unchanged, affordable signing order could have delivered the region.
    private static void TraceOrdinaryGoalFailure(PeaceFrontierOracle table, float cap)
    {
        var proof = table.Search(new(cap, int.MaxValue));
        Console.WriteLine($"PEACE_HELD_GOAL ordinary_proof cap={cap:R} floor={proof.GoalFloor:R} " +
            $"complete={proof.Incomplete.Length == 0} recipients={proof.Recipients} orders={proof.Orders} " +
            $"legal={proof.Feasible} witness=[{proof.Best?.ToString() ?? "none"}] {proof.Incomplete}");
    }

    private static void TracePeaceChoice(PeaceFrontierOracle table, List<int> held,
        (PeaceDemand Cheapest, PeaceDemand Written) drafts, float shaping)
    {
        var (c, war, winner, ledger) = table;
        Console.WriteLine($"PEACE_WAR id={war.Id} proposer={winner.Tag} other={c.NationById(war.EnemyLeaderOf(winner.Id))?.Tag} " +
            $"score={war.WarScore:0.000} budget={ledger.Budget:0.000} shaping={shaping:0.000} held={held.Count} " +
            $"attacking={war.IsAttacking(winner.Id)} goal={war.ClaimedStateMapIndex} aim={war.Justification} limited={war.Limited} stalled={war.Stalled} " +
            $"civil={war.CivilConflict} locked={CivilWarPersistence.NegotiationLocked(c, war)} " +
            $"reclaim={Reintegration.Reclaiming(c, war, winner.Id)}");
        var allowance = Math.Min(shaping, ledger.Budget);
        var initial = new PeaceDemand { WarId = war.Id, ProposerId = winner.Id };
        if (allowance > 0) PeaceShape.Write(c, winner, war, ledger, initial, allowance);
        void Describe(string name, PeaceDemand draft, float limit) => DescribeChoice(table, name, draft, limit);
        void Quote(string name, float limit)
        {
            var draft = new PeaceDemand { WarId = war.Id, ProposerId = winner.Id };
            AiStatecraft.WriteDemand(c, winner, war, ledger, draft, limit);
            Describe(name, draft, limit);
        }
        Describe("cheapest", drafts.Cheapest, shaping);
        Describe("shape", initial, allowance);
        Describe("rounded", PeaceConference.Round(c, war, initial), allowance);
        Describe("written", drafts.Written, allowance);
        // The benchmark checks an 80% draft. Play uses the configured share or
        // the full budget depending on the war aim, so log both separately.
        Quote("benchmark_80", ledger.Budget * .8f);
        Quote("standard", ledger.Budget * c.Defines.AiPeaceBudgetShare);
        Quote("full", ledger.Budget);
        // A decisive settlement is drafted before the ordinary spending step.
        // Quoting each allowance above does not mean the AI sends that offer.
        var verdict = new PeaceDemand { WarId = war.Id, ProposerId = winner.Id };
        var decisive = AiStatecraft.WriteDecisiveSettlement(c, winner, war, ledger, verdict);
        Console.WriteLine($"PEACE_ROUTE defcon={c.DefconLevel} decisive={decisive} ordinary_cap={AiStatecraft.PeaceDraftBudget(c, war, ledger):R} " +
            $"unconditional={verdict.Unconditional} subject={verdict.Subjugate} reparations={verdict.Reparations}");
        if (decisive) Describe("decisive", verdict, ledger.Budget);
        TraceHeldGoal(table, held, initial, allowance);
        TraceOccupiedRegions(table, held);
    }

    private static void DescribeChoice(PeaceFrontierOracle table, string name, PeaceDemand draft, float limit)
    {
        var (c, war, winner, ledger) = table;
        var map = c.ProvinceMap;
        var recipient = PeaceConference.Beneficiary(c, draft);
        var refusal = PeaceConference.BlockReason(c, war, draft, out var approved);
        var rounded = approved ?? PeaceConference.Round(c, war, draft);
        var states = draft.Provinces.GroupBy(p => (int)map.ProvinceToState[p]).OrderBy(g => g.Key)
            .Select(g => $"{c.StateByMapIndex(g.Key)?.Id}[{g.Count()}/{map.ProvincesOfState(g.Key).Length}]");
        Console.WriteLine($"PEACE_CHOICE {name} receiver={recipient?.Tag} cost={ledger.Cost(draft):0.000} " +
            $"rounded={ledger.Cost(rounded):0.000} allowance={limit:0.000} " +
            $"stranded={StrandedProvinces(c, winner, draft.Provinces)} provinces={draft.Provinces.Count} " +
            $"regions={string.Join(",", states)} refusal={refusal}");
    }

    private static void TraceHeldGoal(PeaceFrontierOracle table, List<int> held, PeaceDemand initial, float allowance)
    {
        var (c, war, winner, _) = table;
        var map = c.ProvinceMap;
        if (war.ClaimedStateMapIndex < 0 || initial.Provinces.Any(p => map.ProvinceToState[p] == war.ClaimedStateMapIndex))
            return;
        var goal = new PeaceDemand { WarId = war.Id, ProposerId = winner.Id };
        goal.Provinces.UnionWith(initial.Provinces);
        foreach (var p in held)
        {
            if (map.ProvinceToState[p] != war.ClaimedStateMapIndex) continue;
            if (map.LandNeighbors[p].Any(n => map.ProvinceToNation[n] == winner.MapIndex || initial.Provinces.Contains(n)))
                goal.Provinces.Add(p);
        }
        if (goal.Provinces.Count <= initial.Provinces.Count) return;
        DescribeChoice(table, "held_goal", goal, allowance);
        DescribeChoice(table, "rounded_goal", PeaceConference.Round(c, war, goal), allowance);
    }

    private static void TraceOccupiedRegions(PeaceFrontierOracle table, List<int> held)
    {
        var (c, war, winner, ledger) = table;
        var map = c.ProvinceMap;
        foreach (var group in held.GroupBy(p => (int)map.ProvinceToState[p]).OrderBy(g => g.Key))
        {
            var region = c.StateByMapIndex(group.Key);
            if (region is null) continue;
            var trial = new PeaceDemand { WarId = war.Id, ProposerId = winner.Id };
            trial.Provinces.UnionWith(PeaceConference.ProvincesOfState(map, group.Key));
            var rounded = PeaceConference.Round(c, war, trial);
            Console.WriteLine($"PEACE_REGION {region.Id} map={group.Key} held={group.Count()}/{trial.Provinces.Count} " +
                $"people={region.Population} per={region.Population / Math.Max(1, trial.Provinces.Count)} " +
                $"cost={ledger.Cost(trial):0.00} signed={rounded.Provinces.Count} " +
                $"stranded={StrandedProvinces(c, winner, trial.Provinces)} title={TerritorialClaims.TitleOf(c, winner, region)}");
        }
    }
}
