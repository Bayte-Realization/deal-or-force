// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation.Shell;

/// <summary>Creditors and debtors see their own outstanding contracts. Calculations
/// use the same schedule as settlement and never advance it to the next date.</summary>
internal static class CreditWatch
{
    internal static ShellOutlinerRow Between(Campaign c, Nation owner, Nation other, DiplomaticRelation pair)
    {
        bool incoming = pair.LoanLender == owner.Id;
        var borrower = incoming ? other : owner;
        var plan = pair.Schedule;
        int next = plan?.NextDay ?? CreditTerms.FirstDay(c.ElapsedDays, LoanPlan.Fixed);
        int days = Math.Max(0, next - c.ElapsedDays);
        float due = DevelopmentLoans.NextPayment(pair, borrower);
        string line = Loc.Format(incoming ? "credit.collect" : "credit.week", Fmt.Money(due), days);
        bool warning = pair.LoanMissedWeeks > 0;
        if (warning) line = Loc.Format("credit.missed", pair.LoanMissedWeeks,
            Math.Max(1, c.Defines.LoanDefaultWeeks), Fmt.Money(due));
        if (plan is { Discounted: true, WarningDay: >= 0 })
        {
            warning = true;
            line = Loc.Format("credit.ed_due", Fmt.Percent(plan.Condition), days);
        }
        float total = plan == null ? 0f : plan.Repriced ? plan.PriceCeiling : plan.Total;
        string topic = "loan:" + other.Id;
        return new("outliner:" + topic, topic, other.DisplayName,
            Loc.Format(incoming ? "credit.owed_by" : "credit.balance_remaining", Fmt.Money(pair.LoanOutstanding)),
            warning ? ShellAlertSeverity.Warning : ShellAlertSeverity.Important, "ContractLoan", other.Id)
        {
            Detail = line,
            Fraction = total > 0 ? Math.Clamp(1f - pair.LoanOutstanding / total, 0, 1) : 0f,
            Hint = total > 0 ? Loc.Format("credit.owe_tip", Fmt.ContractMoney(pair.LoanOutstanding),
                Fmt.ContractMoney(total)) : line
        };
    }

    internal static void AddFunds(Campaign c, Nation owner, ref List<ShellOutlinerRow> rows)
    {
        foreach (var org in c.Organizations)
        {
            if (org.Loans == null) continue;
            foreach (var loan in org.Loans)
            {
                if (loan.BorrowerId != owner.Id || !(loan.Remaining > 0)) continue;
                int next = Math.Max(loan.NextReviewDay, c.ElapsedDays);
                float due = FundTerms.From(loan).Due(loan, next);
                var topic = $"fund_loan:{org.Id}:{loan.MotionId}";
                var title = Loc.Format("credit.fund", InternationalOrganizations.DisplayName(c, org));
                (rows ??= new()).Add(new ShellOutlinerRow("outliner:" + topic, topic, title, Fmt.Money(loan.Remaining),
                    due > owner.Treasury ? ShellAlertSeverity.Warning : ShellAlertSeverity.Important,
                    "ContractFund", org.Id)
                {
                    Detail = Loc.Format("credit.week", Fmt.Money(due), next - c.ElapsedDays),
                    Hint = Loc.Format("credit.owe_tip", Fmt.ContractMoney(loan.Remaining), Fmt.ContractMoney(loan.Total)),
                    Fraction = loan.Total > 0 ? Math.Clamp(1f - loan.Remaining / loan.Total, 0, 1) : 0f
                });
            }
        }
    }
}
