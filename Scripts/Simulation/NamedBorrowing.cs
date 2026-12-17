// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

/// <summary>A read-only quote. The fixed total and weekly payments are locked when these terms are accepted.</summary>
public readonly record struct NamedLoanQuote(string Refusal, float Maximum, int Weeks, float Advance, float Total, float Weekly)
{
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

    public static NamedLoanQuote Quote(Campaign c, int borrowerId, int lenderId, float amount, int weeks) =>
        QuoteCore(c, borrowerId, lenderId, amount, weeks, null);

    // Used only by the finance panel's amount picker. Signing always scans the live loan balances.
    internal static NamedLoanQuote Preview(Campaign c, int borrowerId, int lenderId, float amount, int weeks, double exposure) =>
        QuoteCore(c, borrowerId, lenderId, amount, weeks, exposure);

    internal static double Exposure(Campaign c, int borrowerId)
    {
        var outstanding = 0d;
        // An open development loan keeps its relationship awake (RelationDormancy).
        foreach (var other in c.Relations.Values)
            if ((other.A == borrowerId || other.B == borrowerId) && other.LoanLender >= 0 &&
                other.LoanLender != borrowerId && other.LoanOutstanding > 0f)
                outstanding += other.LoanOutstanding;
        return outstanding;
    }

    private static NamedLoanQuote QuoteCore(Campaign c, int borrowerId, int lenderId, float amount, int weeks, double? exposure)
    {
        static NamedLoanQuote Denied(string code, float max = 0f) => new(code, max, 0, 0f, 0f, 0f);
        var borrower = c?.NationById(borrowerId);
        var lender = c?.NationById(lenderId);
        if (borrower is null || borrower.Population <= 0 || borrower.Landless || lenderId == borrowerId ||
            !IsLender(c, lender) || c.Fallen.Contains(borrowerId)) return Denied("named_loan.invalid_party");
        if (!c.FeatureEnabled("public_debt")) return Denied("named_loan.disabled");
        if (lender.IsHuman) return Denied("named_loan.human_lender");
        if (weeks is not (ShortWeeks or StandardWeeks or LongWeeks)) return Denied("named_loan.invalid_term");
        if (borrower.DebtCondition >= DebtCondition.Default) return Denied("named_loan.debtor_default");
        if (lender.Movement is null && lender.DebtCondition >= DebtCondition.Default)
            return Denied("named_loan.lender_default");
        if (CampaignDiplomacy.AtWar(c, borrowerId, lenderId)) return Denied("named_loan.war");
        var pair = CampaignDiplomacy.Peek(c, borrowerId, lenderId);
        if (pair is { LoanLender: >= 0, LoanOutstanding: > 0f }) return Denied("named_loan.existing");
        var opinion = (pair?.Opinion ?? 0f);
        if (!float.IsFinite(opinion) || pair?.Stance == DiplomaticStance.Rival)
            return Denied("named_loan.trust");
        if (lender.Movement is { } movement)
        {
            if (movement.DesignatedBy.Contains(borrowerId)) return Denied("named_loan.designated");
            if (opinion < 20f && !movement.RecognisedBy.Contains(borrowerId))
                return Denied("named_loan.movement_trust");
        }
        else if (opinion < 20f)
            return Denied("named_loan.trust");

        if (!float.IsFinite(lender.Treasury) || !float.IsFinite(borrower.Treasury) || borrower.Treasury < 0f ||
            !float.IsFinite(borrower.Gdp) || borrower.Gdp <= 0f || !float.IsFinite(borrower.CreditConfidence) ||
            !float.IsFinite(c.Defines.LoanInterest)) return Denied("named_loan.cash");
        // Build on existing loan scale. Movements lend cash (they need not own taxable land).
        // Terms get more expensive with a longer lock-up or when a lender trusts the debtor less.
        var confidence = Math.Clamp(borrower.CreditConfidence, 0f, 1f);
        var annualRisk = .06f * (1f - confidence) + .04f * (1f - Math.Clamp(opinion / 100f, 0f, 1f));
        var premium = Math.Clamp(c.Defines.LoanInterest, 0f, .50f) * (weeks / 104f) + annualRisk * (weeks / 52f);
        var existingTotal = exposure ?? Exposure(c, borrowerId);
        var debtRoom = Math.Max(0d, borrower.Gdp * .05d - existingTotal) / (1d + premium);
        var ownLimit = lender.Movement is not null ? Math.Max(0f, lender.Treasury) * .10f :
            MathF.Min(DiplomaticGestures.LoanSize(c, lender, borrower), Math.Max(0f, lender.Treasury) * .20f);
        var maximum = (float)(Math.Floor(Math.Min(1_000_000d, Math.Min(debtRoom, ownLimit)) * 1000d) / 1000d);
        if (maximum < Minimum) return Denied("named_loan.cash");
        if (!float.IsFinite(amount) || amount < Minimum || amount > maximum)
            return Denied("named_loan.amount", maximum);
        var total = StableMath.Round(amount * (1f + premium), 6);
        if (!float.IsFinite(total) || total < amount || !float.IsFinite(borrower.Treasury + amount) ||
            borrower.Treasury + amount <= borrower.Treasury || lender.Treasury - amount >= lender.Treasury)
            return Denied("named_loan.cash", maximum);
        return new("", maximum, weeks, amount, total, total / weeks);
    }

    internal static string Sign(Campaign c, int borrowerId, int lenderId, float amount, int weeks, float acceptedTotal)
    {
        var quote = Quote(c, borrowerId, lenderId, amount, weeks);
        if (!quote.CanSign) return quote.Refusal;
        if (quote.Total != acceptedTotal) return "named_loan.terms_changed";
        var lender = c.NationById(lenderId);
        var borrower = c.NationById(borrowerId);
        var pair = CampaignDiplomacy.Get(c, lenderId, borrowerId);
        DiplomaticGestures.OpenDevelopmentLoan(c, lender, borrower, pair, quote.Advance,
            quote.Total, quote.Weeks, borrowerFlow: MoneyFlow.Borrowing);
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
        if (!DiplomaticGestures.PayDevelopmentLoan(pair, lender, borrower, amount, scheduled: false))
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
    public float AcceptedTotal { get; init; }
    public bool IsRepayment { get; init; }
    public float ExpectedOutstanding { get; init; }
    public bool Processed { get; private set; }
    public string Refusal { get; private set; } = "";

    public void Apply(Campaign c)
    {
        Processed = true;
        if (!MechanicFeatures.Allows(c, this)) { Refusal = "named_loan.disabled"; return; }
        Refusal = IsRepayment ? NamedBorrowing.Repay(c, IssuerId, LenderId, Amount, ExpectedOutstanding) :
            NamedBorrowing.Sign(c, IssuerId, LenderId, Amount, Weeks, AcceptedTotal);
    }
}
