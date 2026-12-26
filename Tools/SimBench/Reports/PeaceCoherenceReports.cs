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

    private static void TracePeaceChoice(Campaign c, StrategicWar war, Nation winner, PeaceLedger ledger,
        List<int> held, PeaceDemand cheapest, PeaceDemand written, float shaping)
    {
        var map = c.ProvinceMap;
        Console.WriteLine($"PEACE_WAR id={war.Id} proposer={winner.Tag} other={c.NationById(war.EnemyLeaderOf(winner.Id))?.Tag} " +
            $"score={war.WarScore:0.000} budget={ledger.Budget:0.000} shaping={shaping:0.000} held={held.Count} " +
            $"goal={war.ClaimedStateMapIndex} aim={war.Justification} limited={war.Limited} stalled={war.Stalled} " +
            $"civil={war.CivilConflict} locked={CivilWarPersistence.NegotiationLocked(c, war)} " +
            $"reclaim={Reintegration.Reclaiming(c, war, winner.Id)}");
        var allowance = Math.Min(shaping, ledger.Budget);
        var initial = new PeaceDemand { WarId = war.Id, ProposerId = winner.Id };
        if (allowance > 0) PeaceShape.Write(c, winner, war, ledger, initial, allowance);
        void Describe(string name, PeaceDemand draft, float limit)
        {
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
        void Quote(string name, float limit)
        {
            var draft = new PeaceDemand { WarId = war.Id, ProposerId = winner.Id };
            AiStatecraft.WriteDemand(c, winner, war, ledger, draft, limit);
            Describe(name, draft, limit);
        }
        Describe("cheapest", cheapest, shaping);
        Describe("shape", initial, allowance);
        Describe("rounded", PeaceConference.Round(c, war, initial), allowance);
        Describe("written", written, allowance);
        // The benchmark checks an 80% draft. Play uses the configured share or
        // the full budget depending on the war aim, so log both separately.
        Quote("benchmark_80", ledger.Budget * .8f);
        Quote("standard", ledger.Budget * c.Defines.AiPeaceBudgetShare);
        Quote("full", ledger.Budget);
        if (war.ClaimedStateMapIndex >= 0 && !initial.Provinces.Any(p => map.ProvinceToState[p] == war.ClaimedStateMapIndex))
        {
            var goal = new PeaceDemand { WarId = war.Id, ProposerId = winner.Id };
            goal.Provinces.UnionWith(initial.Provinces);
            foreach (var p in held)
                if (map.ProvinceToState[p] == war.ClaimedStateMapIndex &&
                    map.LandNeighbors[p].Any(n => map.ProvinceToNation[n] == winner.MapIndex || initial.Provinces.Contains(n)))
                    goal.Provinces.Add(p);
            if (goal.Provinces.Count > initial.Provinces.Count)
            {
                Describe("held_goal", goal, allowance);
                Describe("rounded_goal", PeaceConference.Round(c, war, goal), allowance);
            }
        }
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
