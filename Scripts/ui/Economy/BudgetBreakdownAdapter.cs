using System;
using System.Collections.Generic;
using DealOrForce.Simulation;

namespace DealOrForce;

/// <summary>
/// Presentation adapter reading itemized weekly revenue and expense rows for the Budget workspace,
/// National Ledger, and Treasury corner cell tooltip.
/// Settled totals come from <see cref="BudgetReading.Of"/>. One ledger pass supplies the row values.
/// </summary>
internal static class BudgetBreakdownAdapter
{
    public readonly record struct BreakdownLine(string Id, string LabelKey, float WeeklyAmount, float Rate, bool IsTax, float Compliance);

    public sealed record FiscalBreakdown(
        IReadOnlyList<BreakdownLine> Revenues,
        IReadOnlyList<BreakdownLine> Expenses,
        float PlannedRevenue,
        float PlannedExpenses,
        float SettledRevenue,
        float SettledExpenses,
        float SettledBalance,
        float PlannedBalance,
        bool PlannedDiffers,
        float TaxCompliance);

    // Chart deltas intentionally hide changes below $5M. A small country's weekly
    // budget needs those figures, including amounts that round to zero on the chart.
    internal static string WeeklyMoney(float billions, bool signed = false, bool full = false)
    {
        var amount = Math.Round(Math.Abs((double)billions) * 1_000_000_000d);
        var sign = amount == 0 ? "" : billions < 0f ? "−" : signed ? "+" : "";
        if (!full && amount >= 1_000d) return sign + Fmt.Money(MathF.Abs(billions));
        var unit = Loc.Get("fmt.money.zero");
        if (string.IsNullOrEmpty(unit) || !unit.Contains("{0}")) unit = "${0}";
        return sign + unit.Replace("{0}", amount.ToString("N0", Loc.Culture));
    }

    public static FiscalBreakdown ReadBreakdown(Campaign world, Nation nation)
    {
        if (world is null || nation is null)
            return new FiscalBreakdown(Array.Empty<BreakdownLine>(), Array.Empty<BreakdownLine>(),
                0f, 0f, 0f, 0f, 0f, 0f, false, 1f);

        var weeklyOut = MathF.Max(0f, nation.Gdp) / 52f;
        var atWar = IsAtWar(world, nation.Id);
        return ReadBreakdown(nation, atWar, BudgetReading.Of(nation, weeklyOut, atWar), world);
    }

    public static FiscalBreakdown ReadBreakdown(Nation nation, bool atWar, BudgetReading reading, Campaign world = null)
    {
        var weeklyOut = MathF.Max(0f, nation.Gdp) / 52f;
        var lines = BudgetCore.All;
        var amounts = new float[lines.Count];
        var plan = BudgetCore.Evaluate(nation, weeklyOut, atWar, amounts);
        var compliance = BudgetCore.ComplianceAt(nation, weeklyOut, atWar);
        var revenues = new List<BreakdownLine>(10);
        var expenses = new List<BreakdownLine>(10);

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var revenue = line.Side == BudgetSide.Revenue;
            var amt = revenue ? amounts[i] : -amounts[i];
            if (MathF.Abs(amt) < 1e-6f && !line.PlayerSet && !line.IsDebtInterest) continue;

            // Interest is a payment here, even though its policy rate belongs to the central bank.
            var bankRate = BudgetCore.IsKeyRate(line);
            var isTax = revenue && line.Charge == BudgetBasis.Output;
            var row = new BreakdownLine(line.Id, bankRate ? "Debt interest" : line.NameFor(world), amt,
                bankRate ? 0f : BudgetCore.RateOf(nation, line), isTax, isTax ? compliance : 1f);
            (revenue ? revenues : expenses).Add(row);
        }
        if (plan.IncomePenalty > 0f)
            revenues.Add(new BreakdownLine("", "Income penalties", -plan.IncomePenalty, 0f, false, 1f));

        // Sort largest contributors first within each group while keeping zero lines at end.
        revenues.Sort((a, b) => MathF.Abs(b.WeeklyAmount).CompareTo(MathF.Abs(a.WeeklyAmount)));
        expenses.Sort((a, b) => MathF.Abs(b.WeeklyAmount).CompareTo(MathF.Abs(a.WeeklyAmount)));

        return new FiscalBreakdown(
            revenues,
            expenses,
            plan.Revenue,
            plan.Expenses,
            reading.Revenue,
            reading.Expenses,
            reading.Balance,
            reading.PlannedBalance,
            reading.PlannedDiffers,
            compliance);
    }

    private static bool IsAtWar(Campaign world, int nationId)
    {
        var open = Warfare.OpenWars(world);
        for (var i = 0; i < open.Count; i++)
            if (!open[i].Ended && open[i].Involves(nationId)) return true;
        return false;
    }
}
