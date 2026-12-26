using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>
/// Independent check on the old cheapest-province comparison. The AI and this
/// verifier share the rules at signature, never the AI's short list or ranking.
/// Only a complete search can prove that a fragmented target was unattainable.
/// </summary>
internal static class PeaceFrontierOracle
{
    internal sealed record Witness(string Recipient, int[] Regions, int[] Provinces, float Cost, long People)
    {
        internal long Density => People / Provinces.Length;
        public override string ToString() =>
            $"receiver={Recipient} regions={string.Join(",", Regions)} provinces={string.Join(",", Provinces)} " +
            $"cost={Cost:R} people={People} density={Density}";
    }

    internal sealed class Result
    {
        internal Witness Best;
        internal int Regions, Recipients, Tried, Orders, Feasible;
        internal int RequiredGoal = -1;
        internal double GoalFloor = double.PositiveInfinity;
        internal string Incomplete = "";
    }

    // Keep exactly the per-province integer arithmetic used for the old rule.
    internal static long Population(Campaign c, PeaceLedger ledger, PeaceDemand draft)
    {
        long people = 0;
        foreach (var p in draft.Provinces)
        {
            var region = (int)c.ProvinceMap.ProvinceToState[p];
            var count = ledger.ProvincesPerState.GetValueOrDefault(region, 1);
            if (count > 0 && c.StateByMapIndex(region) is { } state) people += state.Population / count;
        }
        return people;
    }

    internal static string Check(Campaign c, StrategicWar war, Nation winner, PeaceLedger ledger,
        PeaceDemand written, float shaping, int maxStranded, long legacy, bool trace, int limit = 4096)
    {
        var density = Population(c, ledger, written) / Math.Max(1, written.Provinces.Count);
        var budget = Math.Min(shaping, ledger.Budget);
        if (density >= legacy)
        {
            // A dense border bought with more than the caller offered cannot
            // win the comparison, even if it fits the wider held-land ceiling.
            if (Ordinary(c, war, winner))
            {
                var invalid = VerifyBill(c, war, winner, ledger, written, budget, maxStranded);
                if (invalid.Length > 0) return $"invalid comparison draft ({invalid})";
            }
            if (!trace) return "";
        }
        var started = Stopwatch.GetTimestamp();
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        var result = Search(c, war, winner, budget, maxStranded, limit);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        var elapsed = Stopwatch.GetElapsedTime(started);
        var best = result.Best;
        Console.WriteLine($"PEACE_FRONTIER complete={result.Incomplete.Length == 0} cap={budget:R} " +
            $"legacy={legacy} actual={density} regions={result.Regions} recipients={result.Recipients} " +
            $"tried={result.Tried} orders={result.Orders} legal={result.Feasible} us={elapsed.TotalMicroseconds:0} bytes={bytes} " +
            $"witness=[{best?.ToString() ?? "none"}] {result.Incomplete}");
        // A diagnostic trace on a passing comparison never changes that verdict.
        if (density >= legacy) return "";
        var miss = $"{density:N0} people per province against cheapest-first's {legacy:N0} for {budget:R}";
        if (result.Incomplete.Length > 0) return $"{miss}, search incomplete ({result.Incomplete})";
        if (best is null) return $"{miss}, no signable whole-region witness";
        if (best.Density >= legacy || density < best.Density)
            return $"{miss}, attainable [{best}]";

        // The fragment target is impossible. A draft can only match the legal
        // optimum if it too is signed unchanged, with all its terms inside the cap.
        var refusal = VerifyBill(c, war, winner, ledger, written, budget, maxStranded, result.RequiredGoal);
        if (refusal.Length > 0 || density != best.Density)
            return $"{miss}, draft does not match the signable frontier [{best}] {refusal}";
        return "";
    }

    private static bool Within(float price, float budget) => float.IsFinite(price) && price >= 0f && price <= budget;

    internal static bool Ordinary(Campaign c, StrategicWar war, Nation winner) =>
        c.Defines.PeaceWholeRegions && !war.CivilConflict && !WarAims.IsRebel(winner) && !winner.IsHuman &&
        (war.IsAttacking(winner.Id) ? war.WarScore : -war.WarScore) > 0f;

    internal static string VerifyBill(Campaign c, StrategicWar war, Nation winner, PeaceLedger ledger,
        PeaceDemand written, float budget, int maxStranded, int requiredGoal = -1)
    {
        if (written.HasOffers || written.IsSeparate || written.ReleaseRegions || written.Unconditional)
            return "requires an ordinary one-sided offer";
        var quoted = ledger.Cost(written);
        if (!Within(quoted, budget)) return $"quoted {quoted:R} against {budget:R}";
        var refusal = PeaceConference.BlockReason(c, war, written, out var signed);
        if (refusal.Length > 0) return refusal;
        if (signed is null || !signed.Provinces.SetEquals(written.Provinces)) return "the signed border differs";
        var cost = ledger.Cost(signed);
        if (!Within(cost, budget)) return $"signed {cost:R} against {budget:R}";
        if (BenchChecks.StrandedProvinces(c, winner, signed.Provinces) > maxStranded)
            return "more stranded provinces than cheapest-first";
        if (requiredGoal > 0 && !signed.Provinces.Any(p => c.ProvinceMap.ProvinceToState[p] == requiredGoal))
            return $"missing occupied war goal {requiredGoal}";
        return "";
    }

    internal static Result Search(Campaign c, StrategicWar war, Nation winner, float budget,
        int maxStranded, int limit)
    {
        if (!c.Defines.PeaceWholeRegions || winner.IsHuman || !float.IsFinite(budget) || budget <= 0f)
            return new Result { Incomplete = "requires an AI whole-region budget" };
        var map = c.ProvinceMap;
        var all = PeaceConference.Claimable(c, war, winner.Id);
        var regions = all.GroupBy(p => (int)map.ProvinceToState[p]).ToDictionary(g => g.Key, g => g.ToArray());
        var result = new Result { Regions = regions.Count };
        if (regions.ContainsKey(0)) return new Result { Incomplete = "unmapped province" };
        if (regions.TryGetValue(war.ClaimedStateMapIndex, out var objective) &&
            objective.Any(p => c.ProvinceController[p] == winner.MapIndex))
            result.RequiredGoal = war.ClaimedStateMapIndex;
        var goal = result.RequiredGoal;
        var recipients = PeaceConference.Beneficiaries(c, war, winner.Id);
        if (!recipients.Contains(winner)) return new Result { Incomplete = "ineligible proposer" };
        foreach (var receiver in recipients)
        {
            result.Recipients++;
            var draft = new PeaceDemand { WarId = war.Id, ProposerId = winner.Id,
                BeneficiaryId = receiver == winner ? -1 : receiver.Id };
            var ledger = new PeaceLedger(c, war, winner.Id, draft.BeneficiaryId);

            // Give every controlled province the held-land discount, even
            // before finding a corridor, waive all resistance and allow the
            // annexation cap on every bill. This can only underprice land.
            // Leave an additional float ulp per sum for different addition
            // orders. Only the exact signed bill can qualify a witness.
            var guard = Math.Max(0d, 1d - (all.Count + 12d) * 1.2e-7);
            var ceiling = ledger.Budget * Math.Clamp(c.Defines.AiPeaceBudgetShare, .05f, 1f);
            double Floor(double held, double other) =>
                Math.Min(ledger.Budget, Math.Min(held, ceiling) + other) * guard;
            var rows = regions.Select(pair =>
            {
                double held = 0, other = 0;
                foreach (var p in pair.Value)
                {
                    var price = ledger.Price(p).Cost;
                    if (!float.IsFinite(price) || price < 0f) result.Incomplete = "invalid list price";
                    if (c.ProvinceController[p] == winner.MapIndex) held += price;
                    else other += price;
                }
                return (Id: pair.Key, Provinces: pair.Value, Held: held, Other: other);
            }).OrderBy(row => row.Held + row.Other).ThenBy(row => row.Id).ToArray();
            if (result.Incomplete.Length > 0) break;
            var selected = new List<int[]>();
            var initial = rows.FirstOrDefault(row => row.Id == goal);
            if (goal > 0)
            {
                selected.Add(initial.Provinces);
                result.GoalFloor = Math.Min(result.GoalFloor, Floor(initial.Held, initial.Other));
            }
            Visit(0, initial.Held, initial.Other);
            if (result.Incomplete.Length > 0) break;

            bool Evaluate()
            {
                if (result.Orders >= limit)
                {
                    result.Incomplete = "exhaustive search limit";
                    return false;
                }
                result.Orders++;
                draft.Provinces.Clear();
                foreach (var group in selected) draft.Provinces.UnionWith(group);
                if (!Within(ledger.Cost(draft), budget) ||
                    PeaceConference.BlockReason(c, war, draft, out var signed).Length > 0 ||
                    signed is null || !signed.Provinces.SetEquals(draft.Provinces) ||
                    BenchChecks.StrandedProvinces(c, winner, signed.Provinces) > maxStranded) return false;
                var price = ledger.Cost(signed);
                if (!Within(price, budget)) return false;
                var people = Population(c, ledger, signed);
                var density = people / signed.Provinces.Count;
                if (result.Best is null || density > result.Best.Density ||
                    (density == result.Best.Density && price < result.Best.Cost))
                    result.Best = new Witness(receiver.Tag,
                        selected.Select(group => (int)map.ProvinceToState[group[0]]).ToArray(),
                        draft.Provinces.ToArray(), price, people);
                return true;
            }

            // Signing groups provinces by region. First-encounter order can
            // change a float bill by one ulp. One accepted order proves the
            // set attainable, but a rejection must hold for every order.
            bool SignableOrder(int first)
            {
                if (first == selected.Count) return Evaluate();
                for (int i = first; i < selected.Count; i++)
                {
                    (selected[i], selected[first]) = (selected[first], selected[i]);
                    bool ok = SignableOrder(first + 1);
                    (selected[i], selected[first]) = (selected[first], selected[i]);
                    if (ok || result.Incomplete.Length > 0) return ok;
                }
                return false;
            }

            void Visit(int start, double held, double other)
            {
                if (Floor(held, other) > budget) return;
                if (selected.Count > 64)
                {
                    result.Incomplete = "exhaustive search limit";
                    return;
                }
                if (selected.Count > 0)
                {
                    result.Tried++;
                    if (SignableOrder(0)) result.Feasible++;
                }
                for (int i = start; i < rows.Length && result.Incomplete.Length == 0; i++)
                {
                    var row = rows[i];
                    if (row.Id == goal) continue;
                    selected.Add(row.Provinces);
                    Visit(i + 1, held + row.Held, other + row.Other);
                    selected.RemoveAt(selected.Count - 1);
                }
            }
        }
        return result;
    }
}
