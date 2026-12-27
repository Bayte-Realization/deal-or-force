// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>Zero in a legacy save means the original 52-week term, paid
/// weekly from day seven. Grace postpones the entire repayment window.</summary>
public readonly record struct FundTerms(int Weeks, int Grace)
{
    internal int Term => Weeks == 0 ? OrganizationLoans.Weeks : Weeks;
    internal bool Valid => CreditTerms.ValidWeeks(Term) && Grace is 0 or 4 or 13;
    internal float Total(float amount) => StableMath.Round(amount * (1f + .05f * (Term + Grace) / 52f), 6);
    internal int FirstDay(int day) => day + (Grace + 1) * 7;

    internal float Due(OrganizationLoan loan, int day)
    {
        int count = (day - loan.IssuedDay) / 7 - Grace;
        if (count <= 0) return 0;
        if (count >= Term) return loan.Remaining;
        return Math.Clamp(loan.Remaining - loan.Total * (Term - count) / Term, 0f, loan.Remaining);
    }

    internal static FundTerms From(OrganizationMotion m) => new(m.LoanWeeks, m.LoanGrace);
    internal static FundTerms From(OrganizationLoan l) => new(l.LoanWeeks, l.LoanGrace);
    internal static FundTerms From(OrganizationCommand cmd) => new(cmd.LoanWeeks, cmd.LoanGrace);
}

public static partial class OrganizationLoans
{
    internal const string Repayment = "repay_loan";

    internal static bool Supports(Campaign c, InternationalOrganization org, Nation voter,
        Nation borrower, OrganizationMotion motion)
    {
        if (CampaignDiplomacy.AtWar(c, voter.Id, borrower.Id) || borrower.DebtCondition >= DebtCondition.Default)
            return false;
        var terms = FundTerms.From(motion);
        bool slow = terms.Term + terms.Grace > Weeks;
        float trust = CampaignDiplomacy.Peek(c, voter.Id, borrower.Id)?.Opinion ?? 0;
        float budgetShare = slow ? .4f : .6f;
        return terms.Valid && trust >= (slow ? 10f : -10f) && motion.Amount <= org.Budget * budgetShare;
    }

    // A former member can still settle its own debt, including to a dissolved
    // fund. Nobody can spend the treasury of a different delegation.
    internal static string Repay(Campaign c, OrganizationCommand cmd, Nation payer, bool commit)
    {
        var org = c.Organizations.FirstOrDefault(o => o.Id == cmd.OrganizationId);
        var loan = org?.Loans?.FirstOrDefault(l => l.MotionId == cmd.MotionId && l.BorrowerId == payer.Id);
        if (loan == null || cmd.TargetId != payer.Id || loan.Remaining <= 0) return Loc.Get("named_loan.no_contract");
        if (loan.Remaining != cmd.ExpectedLoanBalance) return Loc.Get("named_loan.terms_changed");
        return Transfer(c, org, payer, loan, cmd.Amount, commit) ? "" : Loc.Get("named_loan.repay_amount");
    }

    private static bool Transfer(Campaign c, InternationalOrganization org, Nation payer, OrganizationLoan loan,
        float amount, bool commit)
    {
        if (!float.IsFinite(payer.Treasury) || !float.IsFinite(loan.Remaining) ||
            !(amount > 0 && amount <= loan.Remaining && amount <= payer.Treasury)) return false;
        if (payer.Treasury - amount >= payer.Treasury || loan.Remaining - amount >= loan.Remaining ||
            !float.IsFinite(org.Budget + amount) || org.Budget + amount <= org.Budget) return false;
        if (!commit) return true;
        payer.Treasury -= amount;
        org.Budget += amount;
        loan.Remaining -= amount;
        MoneyLedger.Book(payer, MoneyFlow.Organizations, -amount);
        OrganizationLedger.Book(org, OrganizationFlow.LoanRepaid, amount);
        c.MarkStrategicChange();
        return true;
    }
}
