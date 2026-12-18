using System;
using DealOrForce.Simulation;
using static DealOrForce.BudgetBreakdownAdapter;

namespace DealOrForce;

// Called only by the two workspaces and the classic HUD inside their read fence.
// The balance sheet projects the current rates. Last week's interest must come
// from the same settlement as its balance, even after a policy change.
internal static class FiscalDiagnostics
{
    internal static string Weekly(Campaign world, Nation n, bool includeArrears)
    {
        if (!world.FeatureEnabled("public_debt")) return "";
        var known = world.ElapsedDays > 0 && n.DebtMechanicActive &&
            (n.SettledPlanKnown || n.WeeklyBalance != 0 || n.WeeklyTaxIncome != 0 ||
             n.WeeklyExpenses != 0 || n.DebtInterestWeekly != 0);
        var text = known
            ? Loc.Format("fiscal.week", WeeklyMoney(n.WeeklyBalance + n.DebtInterestWeekly, signed: true),
                WeeklyMoney(n.DebtInterestWeekly), WeeklyMoney(n.WeeklyBalance, signed: true))
            : Loc.Get("fiscal.pending");
        if (includeArrears && (n.DebtArrears > 0f || n.PaymentArrears > 0f))
            text += "\n" + Loc.Format("fiscal.arrears", WeeklyMoney(n.DebtArrears), WeeklyMoney(n.PaymentArrears));
        if (n.DebtCondition == DebtCondition.Restructuring)
        {
            var fee = MathF.Max(0f, n.Gdp * world.Defines.DebtRestructuringFeeShare);
            text += "\n" + Loc.Format("fiscal.workout", WeeklyMoney(fee));
        }
        return text;
    }

    internal static string Outlook(float cash, float balance, float debtPercent, float inflationPercent)
    {
        var projected = cash + balance * 52f;
        var estimate = Loc.Format(projected < 0f ? "fiscal.shortfall" : "fiscal.cash", WeeklyMoney(MathF.Abs(projected)));
        return estimate + "\n" + Loc.Format("fiscal.current", Fmt.PercentPoints(debtPercent), Fmt.PercentPoints(inflationPercent));
    }
}
