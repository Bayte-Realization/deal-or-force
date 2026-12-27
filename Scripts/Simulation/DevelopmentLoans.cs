// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

/// <summary>One service path for the existing diplomatic loan and the newer
/// named contracts. Only the latter carry a calendar and conditional terms.</summary>
internal static class DevelopmentLoans
{
    internal static void Service(Campaign c, DiplomaticRelation pair)
    {
        if (pair.LoanLender < 0 || !(pair.LoanOutstanding > 0)) return;
        var lender = c.NationById(pair.LoanLender);
        var borrower = c.NationById(pair.LoanLender == pair.A ? pair.B : pair.A);
        if (lender is null || borrower is null || borrower.Landless || borrower.Population <= 0)
        {
            DiplomaticGestures.CloseLoan(pair);
            return;
        }
        var plan = pair.Schedule;
        if (plan != null)
        {
            if (plan.NextDay > c.ElapsedDays) return;
            plan.NextDay = c.ElapsedDays + 7;
            if (plan.Indexed)
            {
                CollectCustoms(c, pair, lender, borrower, plan);
                return;
            }
            if (plan.Discounted) ReviewEducation(c, pair, lender, borrower, plan);
        }
        float due = NextPayment(pair, borrower);
        if (Pay(c, pair, lender, borrower, due, scheduled: true))
        {
            if (plan != null) plan.PaidWeeks++;
            return;
        }
        if (++pair.LoanMissedWeeks < Math.Max(1, c.Defines.LoanDefaultWeeks)) return;
        OpinionSystem.Remember(c, pair, "defaulted_on_loan");
        c.Chronicle.Record(c, "loan_default", borrower.Id, lender.Id, Fmt.Money(pair.LoanOutstanding));
        DiplomaticGestures.CloseLoan(pair);
    }

    internal static float NextPayment(DiplomaticRelation pair, Nation borrower)
    {
        float balance = pair.LoanOutstanding;
        if (pair.Schedule is { Indexed: true } plan) return CreditTerms.FromCustoms(borrower, plan.Condition, balance);
        // Settle the precise final balance, including rounding error. An
        // absolute tolerance of $100,000 silently forgave small instalments.
        if (pair.Schedule is { PaymentsLeft: 1 } || balance <= pair.LoanWeekly * 1.0002f)
            return balance;
        return MathF.Min(balance, pair.LoanWeekly);
    }

    private static void CollectCustoms(Campaign c, DiplomaticRelation pair, Nation lender,
        Nation borrower, ContractSchedule plan)
    {
        var due = MathF.Min(borrower.Treasury, NextPayment(pair, borrower));
        if (due > 0) Pay(c, pair, lender, borrower, due, scheduled: true);
        plan.PaidWeeks++;
        if (plan.Indexed || pair.Schedule == null) return;
        pair.LoanWeekly = pair.LoanOutstanding / plan.TailWeeks;
        c.Chronicle.Record(c, "credit_customs_tail", borrower.Id, lender.Id, Fmt.Money(pair.LoanWeekly), isPublic: false);
    }

    private static void ReviewEducation(Campaign c, DiplomaticRelation pair, Nation lender,
        Nation borrower, ContractSchedule plan)
    {
        if (borrower.EducationSpending >= plan.Condition)
        {
            if (plan.WarningDay >= 0)
                c.Chronicle.Record(c, "credit_cured", borrower.Id, lender.Id, isPublic: false);
            plan.WarningDay = -1;
            return;
        }
        if (plan.WarningDay < 0)
        {
            plan.WarningDay = c.ElapsedDays;
            c.Chronicle.Record(c, "credit_warning", borrower.Id, lender.Id, Fmt.Percent(plan.Condition), isPublic: false);
            return;
        }
        // The supplement was in the original quote. Recalculate only the
        // unpaid part, leaving every prior and voluntary payment credited.
        pair.LoanOutstanding += plan.Surcharge;
        pair.LoanWeekly = pair.LoanOutstanding / plan.PaymentsLeft;
        plan.Repriced = true;
        plan.WarningDay = -1;
        c.Chronicle.Record(c, "credit_repriced", borrower.Id, lender.Id, Fmt.Money(pair.LoanOutstanding), isPublic: false);
    }

    internal static bool Pay(Campaign c, DiplomaticRelation pair, Nation lender, Nation borrower,
        float due, bool scheduled)
    {
        if (!(due > 0 && due <= borrower.Treasury && due <= pair.LoanOutstanding) ||
            pair.LoanOutstanding - due >= pair.LoanOutstanding ||
            !float.IsFinite(borrower.Treasury) || !float.IsFinite(lender.Treasury + due)) return false;
        var plan = pair.Schedule;
        if (plan != null)
        {
            if (!plan.Valid()) return false;
            plan.BorrowerCarry = Transfer(borrower, -due, plan.BorrowerCarry);
            plan.LenderCarry = Transfer(lender, due, plan.LenderCarry);
            plan.LastPaid = due;
            plan.LastPaidDay = c.ElapsedDays;
        }
        else
        {
            Transfer(borrower, -due, 0f);
            Transfer(lender, due, 0f);
        }
        pair.LoanOutstanding -= due;
        if (scheduled || due >= pair.LoanWeekly) pair.LoanMissedWeeks = 0;
        if (pair.LoanOutstanding > 0) return true;
        if (plan != null) c.Chronicle.Record(c, "credit_settled", borrower.Id, lender.Id, isPublic: false);
        DiplomaticGestures.CloseLoan(pair);
        return true;
    }

    private static float Transfer(Nation party, float amount, float carry)
    {
        float before = party.Treasury;
        double exact = (double)before + amount + carry;
        // A visible payoff of the whole treasury may exceed the unrounded
        // balance by less than half a unit in the last place.
        party.Treasury = before >= 0 ? MathF.Max(0, (float)exact) : (float)exact;
        MoneyLedger.Book(party, MoneyFlow.StateLoans, party.Treasury - before);
        return (float)(exact - party.Treasury);
    }
}
