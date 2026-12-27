// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation;

/// <summary>A common-fund receivable, identified by its parent organization and assembly motion.</summary>
public sealed class OrganizationLoan
{
    public int MotionId, BorrowerId, IssuedDay, NextReviewDay;
    public float Principal, Total, Remaining;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float WrittenOff;
}

public sealed partial class InternationalOrganization
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<OrganizationLoan> Loans;
}

/// <summary>Fixed-term assembly lending, separate from sovereign bonds and bilateral loans.</summary>
public static class OrganizationLoans
{
    public const string Kind = "loan";
    public const int Weeks = 52;
    public const float Minimum = .001f;

    public static float Total(float amount) => StableMath.Round(amount * 1.05f, 6);
    public static bool HasDebt(InternationalOrganization org, int borrowerId = -1) =>
        org.Loans?.Any(l => l.Remaining > 0f && (borrowerId < 0 || l.BorrowerId == borrowerId)) == true;

    public static string Refusal(Campaign c, InternationalOrganization org, Nation borrower, int proposerId, float amount)
    {
        if (!c.FeatureEnabled("public_debt")) return Loc.Get("Organization loans are unavailable in this scenario.");
        if (org.Dissolved || !InternationalOrganizations.Eligible(c, borrower) ||
            borrower.Id != proposerId || !org.Members.Contains(borrower.Id))
            return Loc.Get("Only a seated member can request a loan for itself.");
        if (HasDebt(org, borrower.Id))
            return Loc.Get("Repay the existing common-fund loan before requesting another.");
        if (!float.IsFinite(amount) || amount < Minimum || !float.IsFinite(org.Budget) ||
            amount > org.Budget || org.Budget - amount >= org.Budget ||
            !float.IsFinite(borrower.Treasury + amount) || borrower.Treasury + amount <= borrower.Treasury ||
            !float.IsFinite(Total(amount)))
            return Loc.Get("The loan must fit the existing common fund.");
        return "";
    }

    /// <summary>Called only by the assembly resolver, after the vote and while the motion is still current.</summary>
    internal static bool Issue(Campaign c, InternationalOrganization org, OrganizationMotion m, Nation borrower)
    {
        if (!ReferenceEquals(org.Motion, m) || c.ElapsedDays < m.EndsDay ||
            !m.Votes.GetValueOrDefault(m.TargetId) || org.Loans?.Any(l => l.MotionId == m.Id) == true ||
            Refusal(c, org, borrower, m.ProposerId, m.Amount).Length != 0)
            return false;
        var total = Total(m.Amount);
        (org.Loans ??= new()).Add(new()
        {
            MotionId = m.Id, BorrowerId = borrower.Id, IssuedDay = c.ElapsedDays,
            NextReviewDay = c.ElapsedDays + 7, Principal = m.Amount, Total = total, Remaining = total
        });
        org.Budget -= m.Amount;
        borrower.Treasury += m.Amount;
        MoneyLedger.Book(borrower, MoneyFlow.Borrowing, m.Amount);
        OrganizationLedger.Book(org, OrganizationFlow.LoanDisbursed, -m.Amount);
        return true;
    }

    /// <summary>Missed instalments stay owed, with no compounding. A dissolved fund retains repayments as its estate.</summary>
    internal static void Service(Campaign c, InternationalOrganization org)
    {
        if (org.Loans is not { Count: > 0 }) return;
        foreach (var loan in org.Loans)
        {
            if (!float.IsFinite(loan.Remaining) || loan.Remaining <= 0f || c.ElapsedDays < loan.NextReviewDay) continue;
            var elapsedWeeks = (c.ElapsedDays - loan.IssuedDay) / 7;
            if (elapsedWeeks <= 0) continue;
            loan.NextReviewDay = loan.IssuedDay + (elapsedWeeks + 1) * 7;
            var borrower = c.NationById(loan.BorrowerId);
            if (!InternationalOrganizations.Eligible(c, borrower) || !float.IsFinite(borrower.Treasury)) continue;
            var due = elapsedWeeks >= Weeks
                ? loan.Remaining
                : Math.Clamp(loan.Remaining - loan.Total * (Weeks - elapsedWeeks) / Weeks, 0f, loan.Remaining);
            var payment = Math.Min(Math.Max(0f, borrower.Treasury), due);
            if (payment <= 0f || borrower.Treasury - payment >= borrower.Treasury ||
                !float.IsFinite(org.Budget + payment) || org.Budget + payment <= org.Budget) continue;
            borrower.Treasury -= payment;
            org.Budget += payment;
            loan.Remaining -= payment;
            MoneyLedger.Book(borrower, MoneyFlow.Organizations, -payment);
            OrganizationLedger.Book(org, OrganizationFlow.LoanRepaid, payment);
            c.MarkStrategicChange();
        }
    }
}
