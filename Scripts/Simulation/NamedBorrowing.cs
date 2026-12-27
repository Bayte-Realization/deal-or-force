// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

/// <summary>A read-only quote. The fixed total and weekly payments are locked when these terms are accepted.</summary>
public readonly record struct NamedLoanQuote(string Refusal, float Maximum, int Weeks, float Advance, float Total, float Weekly)
{
    public LoanPlan Plan { get; init; }
    public int FirstDay { get; init; }
    public float PriceCeiling { get; init; }
    public float Condition { get; init; }
    public int TailWeeks { get; init; }
    public bool CanSign => Refusal is { Length: 0 };
}

/// <summary>Borrower-initiated entry to the existing diplomatic development loan, not a sovereign bond.</summary>
public static class NamedBorrowing
{
    public const float Minimum = .001f; // 1 million in the treasury's billion-dollar units.
    public const int ShortWeeks = 26, StandardWeeks = 52, LongWeeks = 104;

    public static bool IsLender(Campaign c, Nation n) => n is not null &&
        (n.Movement is { Dissolved: false } || n.Movement is null && n.Population > 0) &&
        !c.Fallen.Contains(n.Id);

    public static DiplomaticRelation Current(Campaign c, int borrowerId, int lenderId)
    {
        if (c is null) return null;
        var relation = CampaignDiplomacy.Peek(c, borrowerId, lenderId);
        return relation is { LoanOutstanding: > 0f } && relation.LoanLender == lenderId ? relation : null;
    }

    public static NamedLoanQuote Quote(Campaign c, int borrowerId, int lenderId, float amount, int weeks,
        LoanPlan plan = LoanPlan.Fixed) =>
        new LoanRequest(c, borrowerId, lenderId, amount, weeks, plan).Evaluate();

    // Cached for the amount picker only. The host always rechecks live balances.
    internal static NamedLoanQuote Preview(Campaign c, int borrowerId, int lenderId, float amount, int weeks,
        LoanPlan plan, CreditExposure exposure) =>
        new LoanRequest(c, borrowerId, lenderId, amount, weeks, plan).Evaluate(exposure);

    internal static string Sign(Campaign c, NamedBorrowingCommand request)
    {
        var quote = Quote(c, request.IssuerId, request.LenderId, request.Amount, request.Weeks, request.Plan);
        if (!quote.CanSign) return quote.Refusal;
        if (!request.Accepts(quote)) return "named_loan.terms_changed";
        var lender = c.NationById(request.LenderId);
        var borrower = c.NationById(request.IssuerId);
        var pair = CampaignDiplomacy.Get(c, lender.Id, borrower.Id);
        DiplomaticGestures.OpenDevelopmentLoan(c, lender, borrower, pair, quote.Advance,
            quote.Total, quote.Weeks, borrowerFlow: MoneyFlow.Borrowing);
        pair.Schedule = ContractSchedule.Issue(quote, c.ElapsedDays);
        pair.LastActionDay = c.ElapsedDays;
        c.MarkStrategicChange();
        return "";
    }

    internal static string Repay(Campaign c, int borrowerId, int lenderId, float amount, float expectedOutstanding)
    {
        var borrower = c?.NationById(borrowerId);
        var lender = c?.NationById(lenderId);
        if (borrower is null || lender is null || Current(c, borrowerId, lenderId) is not { } pair)
            return "named_loan.no_contract";
        if (pair.LoanOutstanding != expectedOutstanding) return "named_loan.terms_changed";
        if (!float.IsFinite(amount) || amount <= 0f || amount > pair.LoanOutstanding || amount > borrower.Treasury)
            return "named_loan.repay_amount";
        if (!DevelopmentLoans.Pay(c, pair, lender, borrower, amount, scheduled: false))
            return "named_loan.repay_amount";
        c.MarkStrategicChange();
        return "";
    }
}

/// <summary>The request and acceptance are applied atomically against live lender cash, credit and relations.</summary>
public sealed class NamedBorrowingCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int LenderId { get; init; }
    public int Weeks { get; init; }
    public float Amount { get; init; }
    public LoanPlan Plan { get; init; }
    public float AcceptedTotal { get; init; }
    public float AcceptedCeiling { get; init; }
    public float AcceptedCondition { get; init; }
    public int AcceptedTail { get; init; }
    public int AcceptedFirstDay { get; init; }
    public bool IsRepayment { get; init; }
    public float ExpectedOutstanding { get; init; }
    public bool Processed { get; private set; }
    public string Refusal { get; private set; } = "";

    internal bool Accepts(NamedLoanQuote quote)
    {
        if (quote.Total != AcceptedTotal) return false;
        // Pre-schedule clients supplied only the fixed total.
        if (Plan == LoanPlan.Fixed && AcceptedFirstDay == 0) return true;
        return quote.FirstDay == AcceptedFirstDay && quote.PriceCeiling == AcceptedCeiling &&
            quote.Condition == AcceptedCondition && quote.TailWeeks == AcceptedTail;
    }

    public static NamedBorrowingCommand Accept(int borrowerId, int lenderId, NamedLoanQuote quote) => new()
    {
        IssuerId = borrowerId, LenderId = lenderId, Plan = quote.Plan, Weeks = quote.Weeks,
        Amount = quote.Advance, AcceptedTotal = quote.Total, AcceptedCeiling = quote.PriceCeiling,
        AcceptedFirstDay = quote.FirstDay, AcceptedCondition = quote.Condition, AcceptedTail = quote.TailWeeks
    };

    public void Apply(Campaign c)
    {
        Processed = true;
        if (!MechanicFeatures.Allows(c, this)) { Refusal = "named_loan.disabled"; return; }
        Refusal = IsRepayment ? NamedBorrowing.Repay(c, IssuerId, LenderId, Amount, ExpectedOutstanding) :
            NamedBorrowing.Sign(c, this);
    }
}
