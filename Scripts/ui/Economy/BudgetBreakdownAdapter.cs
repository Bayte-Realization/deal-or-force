using System;
using System.Collections.Generic;
using DealOrForce.Simulation;

namespace DealOrForce;

/// <summary>
/// Presentation adapter reading itemized weekly revenue and expense rows for the Budget workspace,
/// National Ledger, and Treasury corner cell tooltip.
/// Settled totals are read through <see cref="BudgetReading.BreakdownOf"/>.
/// </summary>
internal static class BudgetBreakdownAdapter
{
    public sealed record BreakdownLine(string Id, string LabelKey, float WeeklyAmount, float Rate, bool IsTax, float Compliance);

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

    public static FiscalBreakdown ReadBreakdown(Campaign world, Nation nation)
    {
        if (world is null || nation is null)
            return new FiscalBreakdown(Array.Empty<BreakdownLine>(), Array.Empty<BreakdownLine>(),
                0f, 0f, 0f, 0f, 0f, 0f, false, 1f);

        var weeklyOut = MathF.Max(0f, nation.Gdp) / 52f;
        var atWar = IsAtWar(world, nation.Id);
        // Settled totals come from the simulation's own reconciled breakdown, so the card, the ledger
        // and the treasury tooltip agree with Nation.WeeklyBalance; the rows below are the per-line
        // rates the player can move.
        var reading = BudgetReading.Of(nation, weeklyOut, atWar);
        var settled = BudgetReading.BreakdownOf(nation, weeklyOut, atWar);
        var compliance = BudgetCore.ComplianceAt(nation, weeklyOut, atWar);

        var revenues = new List<BreakdownLine>(10);
        var expenses = new List<BreakdownLine>(10);
        var plannedRev = 0f;
        var plannedExp = 0f;

        foreach (var line in BudgetCore.All)
        {
            if (BudgetCore.IsKeyRate(line)) continue;
            var amt = BudgetCore.Amount(nation, line, weeklyOut, atWar);
            var rate = BudgetCore.RateOf(nation, line);
            if (MathF.Abs(amt) < 1e-6f && !line.PlayerSet && !line.IsDebtInterest) continue;

            var isTax = line.Side == BudgetSide.Revenue && line.Charge == BudgetBasis.Output;
            var row = new BreakdownLine(
                line.Id,
                line.Name,
                amt,
                rate,
                isTax,
                isTax ? compliance : 1f);

            if (line.Side == BudgetSide.Revenue)
            {
                if (amt < -1e-6f)
                {
                    // Negative trade balance / outward revenue loss shows clearly on expenses or as signed revenue.
                    // Keep on revenue list with signed amount unless purely positive accounting is desired; keep sign honest.
                    revenues.Add(row);
                    plannedRev += amt;
                }
                else
                {
                    revenues.Add(row);
                    plannedRev += amt;
                }
            }
            else
            {
                expenses.Add(row);
                plannedExp += amt;
            }
        }

        // Sort largest contributors first within each group while keeping zero lines at end.
        revenues.Sort((a, b) => MathF.Abs(b.WeeklyAmount).CompareTo(MathF.Abs(a.WeeklyAmount)));
        expenses.Sort((a, b) => MathF.Abs(b.WeeklyAmount).CompareTo(MathF.Abs(a.WeeklyAmount)));

        return new FiscalBreakdown(
            revenues,
            expenses,
            plannedRev,
            plannedExp,
            settled.TotalRevenue,
            settled.TotalExpenses,
            settled.NetBalance,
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
