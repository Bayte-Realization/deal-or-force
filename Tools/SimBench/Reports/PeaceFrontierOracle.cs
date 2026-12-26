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
internal sealed record PeaceFrontierOracle(Campaign Campaign, StrategicWar War, Nation Winner, PeaceLedger Ledger)
{
    internal readonly record struct Limits(float Budget, int MaxStranded, int OrderLimit = 4096);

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

    internal bool Ordinary => Campaign.Defines.PeaceWholeRegions && !War.CivilConflict &&
        !WarAims.IsRebel(Winner) && !Winner.IsHuman && (War.IsAttacking(Winner.Id) ? War.WarScore : -War.WarScore) > 0f;

    // Keep exactly the per-province integer arithmetic used for the old rule.
    internal long Population(PeaceDemand draft)
    {
        long people = 0;
        foreach (var p in draft.Provinces)
        {
            var region = (int)Campaign.ProvinceMap.ProvinceToState[p];
            var count = Ledger.ProvincesPerState.GetValueOrDefault(region, 1);
            if (count > 0 && Campaign.StateByMapIndex(region) is { } state) people += state.Population / count;
        }
        return people;
    }

    internal string Check(PeaceDemand written, Limits limits, long legacy, bool trace)
    {
        var density = Population(written) / Math.Max(1, written.Provinces.Count);
        limits = limits with { Budget = Math.Min(limits.Budget, Ledger.Budget) };
        if (density >= legacy)
        {
            // A dense border bought with more than the caller offered cannot
            // win the comparison, even if it fits the wider held-land ceiling.
            var invalid = Ordinary ? VerifyBill(written, limits) : "";
            if (invalid.Length > 0) return $"invalid comparison draft ({invalid})";
            if (!trace) return "";
        }

        var result = TraceSearch(limits, legacy, density);
        // A diagnostic trace on a passing comparison never changes that verdict.
        if (density >= legacy) return "";
        return CheckShortfall(written, limits, result, (density, legacy));
    }

    private Result TraceSearch(Limits limits, long legacy, long density)
    {
        var started = Stopwatch.GetTimestamp();
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        var result = Search(limits);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        var elapsed = Stopwatch.GetElapsedTime(started);
        var best = result.Best;
        Console.WriteLine($"PEACE_FRONTIER complete={result.Incomplete.Length == 0} cap={limits.Budget:R} " +
            $"legacy={legacy} actual={density} regions={result.Regions} recipients={result.Recipients} " +
            $"tried={result.Tried} orders={result.Orders} legal={result.Feasible} us={elapsed.TotalMicroseconds:0} bytes={bytes} " +
            $"witness=[{best?.ToString() ?? "none"}] {result.Incomplete}");
        return result;
    }

    private string CheckShortfall(PeaceDemand written, Limits limits, Result result, (long Actual, long Legacy) comparison)
    {
        var (density, legacy) = comparison;
        var best = result.Best;
        var miss = $"{density:N0} people per province against cheapest-first's {legacy:N0} for {limits.Budget:R}";
        if (result.Incomplete.Length > 0) return $"{miss}, search incomplete ({result.Incomplete})";
        if (best is null) return $"{miss}, no signable whole-region witness";
        if (best.Density >= legacy || density < best.Density)
            return $"{miss}, attainable [{best}]";

        // The fragment target is impossible. A draft can only match the legal
        // optimum if it too is signed unchanged, with all its terms inside the cap.
        var refusal = VerifyBill(written, limits, result.RequiredGoal);
        if (refusal.Length > 0 || density != best.Density)
            return $"{miss}, draft does not match the signable frontier [{best}] {refusal}";
        return "";
    }

    private static bool Within(float price, float budget) => float.IsFinite(price) && price >= 0f && price <= budget;

    internal string VerifyBill(PeaceDemand written, Limits limits, int requiredGoal = -1)
    {
        if (written.HasOffers || written.IsSeparate || written.ReleaseRegions || written.Unconditional)
            return "requires an ordinary one-sided offer";
        var quote = Quote(written, limits);
        if (quote.Error.Length > 0) return quote.Error;
        if (requiredGoal > 0 && !quote.Signed.Provinces.Any(p => Campaign.ProvinceMap.ProvinceToState[p] == requiredGoal))
            return $"missing occupied war goal {requiredGoal}";
        return "";
    }

    private (PeaceDemand Signed, float Price, string Error) Quote(PeaceDemand written, Limits limits)
    {
        var quoted = Ledger.Cost(written);
        if (!Within(quoted, limits.Budget)) return (null, quoted, $"quoted {quoted:R} against {limits.Budget:R}");
        var refusal = PeaceConference.BlockReason(Campaign, War, written, out var signed);
        if (refusal.Length > 0) return (null, quoted, refusal);
        if (signed is null || !signed.Provinces.SetEquals(written.Provinces)) return (null, quoted, "the signed border differs");
        var price = Ledger.Cost(signed);
        if (!Within(price, limits.Budget)) return (null, price, $"signed {price:R} against {limits.Budget:R}");
        if (BenchChecks.StrandedProvinces(Campaign, Winner, signed.Provinces) > limits.MaxStranded)
            return (null, price, "more stranded provinces than cheapest-first");
        return (signed, price, "");
    }

    internal Result Search(Limits limits)
    {
        if (!Campaign.Defines.PeaceWholeRegions || Winner.IsHuman || !float.IsFinite(limits.Budget) || limits.Budget <= 0f)
            return new Result { Incomplete = "requires an AI whole-region budget" };
        var map = Campaign.ProvinceMap;
        var all = PeaceConference.Claimable(Campaign, War, Winner.Id);
        var regions = all.GroupBy(p => (int)map.ProvinceToState[p]).ToDictionary(g => g.Key, g => g.ToArray());
        var result = new Result { Regions = regions.Count };
        if (regions.ContainsKey(0)) return new Result { Incomplete = "unmapped province" };
        if (regions.TryGetValue(War.ClaimedStateMapIndex, out var objective) &&
            objective.Any(p => Campaign.ProvinceController[p] == Winner.MapIndex))
            result.RequiredGoal = War.ClaimedStateMapIndex;
        var recipients = PeaceConference.Beneficiaries(Campaign, War, Winner.Id);
        if (!recipients.Contains(Winner)) return new Result { Incomplete = "ineligible proposer" };
        foreach (var receiver in recipients)
        {
            result.Recipients++;
            var ledger = new PeaceLedger(Campaign, War, Winner.Id, receiver == Winner ? -1 : receiver.Id);
            var search = new ReceiverSearch(this with { Ledger = ledger }, limits, receiver, result);
            search.Run(regions, all.Count);
            if (result.Incomplete.Length > 0) break;
        }
        return result;
    }

    private readonly record struct Region(int Id, int[] Provinces, double Held, double Other);

    private sealed class ReceiverSearch(PeaceFrontierOracle table, Limits limits, Nation receiver, Result result)
    {
        private readonly List<int[]> _selected = new();
        private readonly PeaceDemand _draft = new() { WarId = table.War.Id, ProposerId = table.Winner.Id,
            BeneficiaryId = receiver == table.Winner ? -1 : receiver.Id };
        private readonly float _ceiling = table.Ledger.Budget *
            Math.Clamp(table.Campaign.Defines.AiPeaceBudgetShare, .05f, 1f);
        private Region[] _rows;
        private double _guard;

        internal void Run(Dictionary<int, int[]> regions, int count)
        {
            _guard = Math.Max(0d, 1d - (count + 12d) * 1.2e-7);
            _rows = regions.Select(Price).OrderBy(row => row.Held + row.Other).ThenBy(row => row.Id).ToArray();
            if (result.Incomplete.Length > 0) return;
            var initial = _rows.FirstOrDefault(row => row.Id == result.RequiredGoal);
            if (result.RequiredGoal > 0)
            {
                _selected.Add(initial.Provinces);
                result.GoalFloor = Math.Min(result.GoalFloor, Floor(initial.Held, initial.Other));
            }
            Visit(0, initial.Held, initial.Other);
        }

        // Give every controlled province the held-land discount, even before
        // finding a corridor, waive resistance and allow the annexation cap
        // on every bill. Leave one extra float ulp per sum for different
        // addition orders. Only the exact signed bill qualifies a witness.
        private double Floor(double held, double other) =>
            Math.Min(table.Ledger.Budget, Math.Min(held, _ceiling) + other) * _guard;

        private Region Price(KeyValuePair<int, int[]> pair)
        {
            double held = 0, other = 0;
            foreach (var p in pair.Value)
            {
                var price = table.Ledger.Price(p).Cost;
                if (!float.IsFinite(price) || price < 0f) result.Incomplete = "invalid list price";
                if (table.Campaign.ProvinceController[p] == table.Winner.MapIndex) held += price;
                else other += price;
            }
            return new Region(pair.Key, pair.Value, held, other);
        }

        private bool Evaluate()
        {
            if (result.Orders >= limits.OrderLimit)
            {
                result.Incomplete = "exhaustive search limit";
                return false;
            }
            result.Orders++;
            _draft.Provinces.Clear();
            foreach (var group in _selected) _draft.Provinces.UnionWith(group);
            var (signed, price, error) = table.Quote(_draft, limits);
            if (error.Length > 0) return false;
            var people = table.Population(signed);
            var density = people / signed.Provinces.Count;
            if (result.Best is null || density > result.Best.Density ||
                (density == result.Best.Density && price < result.Best.Cost))
                result.Best = new Witness(receiver.Tag,
                    _selected.Select(group => (int)table.Campaign.ProvinceMap.ProvinceToState[group[0]]).ToArray(),
                    _draft.Provinces.ToArray(), price, people);
            return true;
        }

        // Signing groups provinces by region. First-encounter order can
        // change a float bill by one ulp. One accepted order proves the
        // set attainable, but a rejection must hold for every order.
        private bool SignableOrder(int first)
        {
            if (first == _selected.Count) return Evaluate();
            for (int i = first; i < _selected.Count; i++)
            {
                (_selected[i], _selected[first]) = (_selected[first], _selected[i]);
                bool ok = SignableOrder(first + 1);
                (_selected[i], _selected[first]) = (_selected[first], _selected[i]);
                if (ok || result.Incomplete.Length > 0) return ok;
            }
            return false;
        }

        private void Visit(int start, double held, double other)
        {
            if (Floor(held, other) > limits.Budget) return;
            if (_selected.Count > 64)
            {
                result.Incomplete = "exhaustive search limit";
                return;
            }
            if (_selected.Count > 0)
            {
                result.Tried++;
                if (SignableOrder(0)) result.Feasible++;
            }
            for (int i = start; i < _rows.Length && result.Incomplete.Length == 0; i++)
            {
                var row = _rows[i];
                if (row.Id == result.RequiredGoal) continue;
                _selected.Add(row.Provinces);
                Visit(i + 1, held + row.Held, other + row.Other);
                _selected.RemoveAt(_selected.Count - 1);
            }
        }
    }
}
