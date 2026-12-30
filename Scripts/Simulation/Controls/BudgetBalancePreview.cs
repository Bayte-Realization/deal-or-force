// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation.Controls;

internal sealed class BudgetBalancePreview
{
    private readonly record struct Slider(BudgetLine Line, float From, float Limit)
    {
        public float At(float t)
        {
            const float step = .005f;
            if (t == 0f) return From;
            var rounded = MathF.Round((From + (Limit - From) * t) / step) * step;
            var rate = Math.Clamp(rounded, Line.Minimum, Line.Maximum);
            return MathF.Abs(rate - From) < .0001f ? From : rate;
        }
    }

    private readonly Nation _nation;
    private readonly bool _taxes, _atWar;
    private readonly float _weeklyOutput, _start;
    private readonly Slider[] _sliders;
    private readonly Dictionary<BudgetLine, float> _proposal = new();

    internal BudgetBalancePreview(Campaign campaign, Nation nation, bool taxes)
    {
        _nation = nation;
        _taxes = taxes;
        _atWar = Warfare.LiveWars(campaign).Any(w => w.Involves(nation.Id));
        _weeklyOutput = nation.Gdp / 52f;
        _start = BudgetCore.Evaluate(nation, _weeklyOutput, _atWar).Balance;
        var raise = taxes ? _start < 0f : _start > 0f;
        var candidates = BudgetCore.FiscalLines;
        if (!taxes && nation.TreasuryHolds is not null)
            candidates = candidates.Where(line => !TreasuryInstructions.Protected(campaign, nation, line.Id));
        _sliders = candidates
            .Where(l => taxes ? l.Side == BudgetSide.Revenue && l.Charge == BudgetBasis.Output : l.Side == BudgetSide.Expense)
            .Select(l => new Slider(l, BudgetCore.RateOf(nation, l), raise ? l.Maximum : l.Minimum))
            .ToArray();
    }

    internal ZeroBudgetPlan Plan()
    {
        var changes = new List<PolicyRateChange>();
        if (MathF.Abs(_start) < .0005f)
            return new(changes, _start, _start, _taxes, Loc.Get("Budget is already balanced."));

        var best = ClosestBalance();
        var after = Evaluate(best);
        foreach (var (line, from, _) in _sliders)
        {
            var next = _proposal[line];
            if (from != next) changes.Add(new(line.Id, line.Name, from, next));
        }

        var summary = changes.Count == 0
            ? Loc.Get("No adjustable lines can move the balance further.")
            : Loc.Format("{0} line(s) adjusted · projected balance {1}", changes.Count, Fmt.MoneyDelta(after));
        return new(changes, _start, after, _taxes, summary);
    }

    private float Evaluate(float t)
    {
        foreach (var slider in _sliders) _proposal[slider.Line] = slider.At(t);
        return BudgetCore.ProjectBalance(_nation, _weeklyOutput, _atWar, _proposal);
    }

    // Tax compliance can make revenue fall as rates rise. Sample the full range
    // before refining the first crossing, and keep the original rates on ties.
    private float ClosestBalance()
    {
        const int steps = 32;
        var best = 0f;
        var distance = MathF.Abs(_start);
        var crossing = 0;
        float Sample(float t)
        {
            var balance = Evaluate(t);
            if (MathF.Abs(balance) < distance) (best, distance) = (t, MathF.Abs(balance));
            return balance;
        }

        for (var i = 1; i <= steps; i++)
        {
            var balance = Sample(i / (float)steps);
            if (crossing == 0 && Math.Sign(balance) != Math.Sign(_start)) crossing = i;
        }
        if (crossing == 0 || distance == 0f) return best;

        var lo = (crossing - 1f) / steps;
        var hi = crossing / (float)steps;
        for (var i = 0; i < 16; i++)
        {
            var mid = (lo + hi) * .5f;
            if (Math.Sign(Sample(mid)) == Math.Sign(_start)) lo = mid;
            else hi = mid;
        }
        return best;
    }
}
