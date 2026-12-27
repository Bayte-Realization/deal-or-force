// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using static DealOrForce.Simulation.Fmt;

namespace DealOrForce;

internal static class CreditTermsText
{
    internal static string Plan(LoanPlan plan) => plan switch
    {
        LoanPlan.Education => Loc.Get("credit.schools"),
        LoanPlan.CustomsShare => Loc.Get("credit.customs"),
        LoanPlan.GraceMonth or LoanPlan.GraceQuarter => Loc.Format("credit.delay", CreditTerms.Grace(plan)),
        _ => Loc.Get("credit.fixed")
    };

    private static string Date(Campaign c, int day) => ShellMessageModalView.DispatchDate(c, day);

    internal static string Refused(Campaign c, NamedLoanQuote quote) => quote.Refusal switch
    {
        "credit.need_schools" => Loc.Format(quote.Refusal, Percent(CreditTerms.EducationFloor(c.Defines))),
        "named_loan.amount" => Loc.Format(quote.Refusal, ContractMoney(quote.Maximum)),
        _ => Loc.Get(quote.Refusal ?? "named_loan.no_lender")
    };

    internal static string Offer(Campaign c, NamedLoanQuote q)
    {
        if (!q.CanSign) return Refused(c, q);
        string first = Date(c, q.FirstDay);
        var lines = new List<string>
        {
            Loc.Format("credit.price", ContractMoney(q.Advance), ContractMoney(q.Total - q.Advance)),
            Loc.Format("credit.total", ContractMoney(q.Total))
        };
        if (q.Plan == LoanPlan.CustomsShare)
        {
            lines.Add(Loc.Format("credit.customs_terms", first, Percent(q.Condition), q.Weeks, ContractMoney(q.Weekly)));
            lines.Add(Loc.Format("credit.customs_tail", q.TailWeeks, ContractMoney(q.Total / q.TailWeeks)));
        }
        else
        {
            lines.Add(Loc.Format("credit.payment", first, ContractMoney(q.Weekly), q.Weeks));
            if (CreditTerms.Grace(q.Plan) > 0) lines.Add(Loc.Format("credit.delay_note", CreditTerms.Grace(q.Plan)));
            if (q.Plan == LoanPlan.Education)
                lines.Add(Loc.Format("credit.school_terms", Percent(q.Condition), ContractMoney(q.PriceCeiling)));
        }
        lines.Add(Loc.Format("credit.default", Math.Max(1, c.Defines.LoanDefaultWeeks)));
        return string.Join("\n", lines);
    }

    internal static string Contract(Campaign c, Nation borrower, DiplomaticRelation pair, bool receivable)
    {
        var schedule = pair.Schedule;
        int next = schedule?.NextDay ?? CreditTerms.FirstDay(c.ElapsedDays, LoanPlan.Fixed);
        var lines = new List<string>
        {
            receivable
                ? Loc.Format("credit.receivable", borrower.DisplayName, ContractMoney(pair.LoanOutstanding))
                : Loc.Format("credit.owed", ContractMoney(pair.LoanOutstanding), pair.LoanMissedWeeks,
                    Math.Max(1, c.Defines.LoanDefaultWeeks)),
            Loc.Format("credit.next", Date(c, next), ContractMoney(DevelopmentLoans.NextPayment(pair, borrower)))
        };
        if (schedule == null) return string.Join("\n", lines);
        var paid = (schedule.Repriced ? schedule.PriceCeiling : schedule.Total) - pair.LoanOutstanding;
        lines.Add(Loc.Format("credit.since", Date(c, schedule.IssuedDay), ContractMoney(schedule.Advance), ContractMoney(paid)));
        if (schedule.LastPaidDay >= 0)
            lines.Add(Loc.Format("credit.last", Date(c, schedule.LastPaidDay), ContractMoney(schedule.LastPaid)));
        var status = Conditions(c, schedule);
        if (!string.IsNullOrEmpty(status)) lines.Add(status);
        return string.Join("\n", lines);
    }

    private static string Conditions(Campaign c, ContractSchedule plan)
    {
        if (plan.Indexed) return Loc.Format("credit.customs_live", Percent(plan.Condition),
            plan.Weeks - plan.PaidWeeks, plan.TailWeeks);
        if (plan.Repriced) return Loc.Get("credit.school_lost");
        if (!plan.Discounted) return "";
        return plan.WarningDay < 0
            ? Loc.Format("credit.school_terms", Percent(plan.Condition), ContractMoney(plan.PriceCeiling))
            : Loc.Format("credit.school_warning", Percent(plan.Condition), Date(c, plan.NextDay));
    }

    internal static string Fund(FundTerms terms, float amount)
    {
        float total = terms.Total(amount);
        return Loc.Format("credit.fund_terms", ContractMoney(amount), ContractMoney(total), terms.Term,
            ContractMoney(total / terms.Term), terms.Grace);
    }
}
