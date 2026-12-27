// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

/// <summary>One read per catalogue refresh, and one fresh read on acceptance.</summary>
internal readonly record struct CreditExposure(double Bilateral, double Funds, double Contingent, bool CustomsPledged)
{
    internal static CreditExposure Read(Campaign c, int borrowerId)
    {
        double bilateral = 0, funds = 0, contingent = 0;
        bool pledged = false;
        // A government has at most one bilateral balance per other party.
        // Do not scan the world's relationship table on every amount change.
        for (int id = 0; id < c.Nations.Count; id++)
        {
            var pair = CampaignDiplomacy.Peek(c, borrowerId, id);
            if (pair == null) continue;
            if (pair.LoanLender < 0 || pair.LoanLender == borrowerId || !(pair.LoanOutstanding > 0)) continue;
            bilateral += pair.LoanOutstanding;
            contingent += pair.Schedule?.Surcharge ?? 0;
            pledged |= pair.Schedule?.Indexed == true;
        }
        foreach (var org in c.Organizations)
        {
            if (org.Loans == null) continue;
            foreach (var loan in org.Loans)
                if (loan.BorrowerId == borrowerId && loan.Remaining > 0) funds += loan.Remaining;
        }
        return new(bilateral, funds, contingent, pledged);
    }
}

/// <summary>Pure quotes. Inspecting another country never creates a diplomatic pair.</summary>
internal readonly record struct LoanRequest(Campaign World, int Borrower, int Lender, float Amount, int Weeks, LoanPlan Plan)
{
    private static NamedLoanQuote Denied(string code, float max = 0f) => new(code, max, 0, 0f, 0f, 0f);

    internal NamedLoanQuote Evaluate(CreditExposure? cached = null)
    {
        var borrower = World?.NationById(Borrower);
        var lender = World?.NationById(Lender);
        string error = Eligibility(borrower, lender);
        if (error != null) return Denied(error);
        var pair = CampaignDiplomacy.Peek(World, Borrower, Lender);
        float opinion = pair?.Opinion ?? 0;
        error = Trust(lender, pair, opinion);
        if (error != null) return Denied(error);
        if (!SoundFinances(borrower, lender)) return Denied("named_loan.cash");
        var exposure = cached ?? CreditExposure.Read(World, Borrower);
        var terms = CreditTerms.For(World.Defines, borrower, opinion, Plan, Weeks);
        error = Condition(borrower, terms, exposure);
        if (error != null) return Denied(error);
        float maximum = Limit(borrower, lender, terms, exposure);
        if (!(maximum >= NamedBorrowing.Minimum)) return Denied("named_loan.cash");
        if (!float.IsFinite(Amount) || Amount < NamedBorrowing.Minimum || Amount > maximum)
            return Denied("named_loan.amount", maximum);
        return Price(borrower, lender, terms, maximum);
    }

    private string Eligibility(Nation borrower, Nation lender)
    {
        if (borrower is null || borrower.Population <= 0 || borrower.Landless || Lender == Borrower ||
            !NamedBorrowing.IsLender(World, lender) || World.Fallen.Contains(Borrower)) return "named_loan.invalid_party";
        if (!World.FeatureEnabled("public_debt")) return "named_loan.disabled";
        if (World.IsHumanControlled(lender) || lender.IsHuman) return "named_loan.human_lender";
        if (!CreditTerms.ValidWeeks(Weeks) || !CreditTerms.Known(Plan)) return "named_loan.invalid_term";
        if (borrower.DebtCondition >= DebtCondition.Default) return "named_loan.debtor_default";
        if (lender.Movement is null && lender.DebtCondition >= DebtCondition.Default) return "named_loan.lender_default";
        return CampaignDiplomacy.AtWar(World, Borrower, Lender) ? "named_loan.war" : null;
    }

    private string Trust(Nation lender, DiplomaticRelation pair, float opinion)
    {
        if (pair is { LoanLender: >= 0, LoanOutstanding: > 0f }) return "named_loan.existing";
        if (!float.IsFinite(opinion) || pair?.Stance == DiplomaticStance.Rival) return "named_loan.trust";
        if (lender.Movement is not { } movement) return opinion < 20f ? "named_loan.trust" : null;
        if (movement.DesignatedBy.Contains(Borrower)) return "named_loan.designated";
        return opinion < 20f && !movement.RecognisedBy.Contains(Borrower) ? "named_loan.movement_trust" : null;
    }

    private bool SoundFinances(Nation n, Nation other) =>
        float.IsFinite(other.Treasury) && float.IsFinite(n.Treasury) && n.Treasury >= 0f &&
        float.IsFinite(n.Gdp) && n.Gdp > 0 && float.IsFinite(n.CreditConfidence) &&
        float.IsFinite(World.Defines.LoanInterest) && float.IsFinite(World.Defines.ContractCreditLimit);

    private string Condition(Nation n, CreditTerms terms, CreditExposure exposure) => Plan switch
    {
        LoanPlan.CustomsShare when exposure.CustomsPledged => "credit.customs_used",
        LoanPlan.CustomsShare when !(terms.Condition > 0) => "named_loan.invalid_term",
        LoanPlan.Education when !(terms.Condition > 0) || !float.IsFinite(terms.Rate) => "named_loan.invalid_term",
        LoanPlan.Education when !float.IsFinite(n.EducationSpending) || n.EducationSpending < terms.Condition => "credit.need_schools",
        _ => null
    };

    private float Limit(Nation borrower, Nation lender, CreditTerms terms, CreditExposure exposure)
    {
        // Reserve room for the entire undiscounted price if a condition can be lost.
        double ratio = Math.Clamp(Math.Round((double)World.Defines.ContractCreditLimit, 7), 0, 1);
        double room = borrower.Gdp * ratio - exposure.Bilateral - exposure.Funds - exposure.Contingent;
        double maxAdvance = Math.Max(0, room) / (1 + (double)terms.CeilingRate);
        float ownLimit = lender.Movement != null ? lender.Treasury * .1f :
            MathF.Min(DiplomaticGestures.LoanSize(World, lender, borrower), lender.Treasury * .2f);
        return (float)(Math.Floor(Math.Min(1_000_000d, Math.Min(maxAdvance, ownLimit)) * 1000d) / 1000d);
    }

    private NamedLoanQuote Price(Nation borrower, Nation lender, CreditTerms terms, float maximum)
    {
        float total = StableMath.Round(Amount * (1f + terms.Rate), 6);
        float ceiling = StableMath.Round(Amount * (1f + terms.CeilingRate), 6);
        if (!(ceiling >= total && total >= Amount) || !float.IsFinite(ceiling) ||
            !float.IsFinite(borrower.Treasury + Amount) || borrower.Treasury + Amount <= borrower.Treasury ||
            lender.Treasury - Amount >= lender.Treasury) return Denied("named_loan.cash", maximum);
        float weekly = Plan == LoanPlan.CustomsShare
            ? CreditTerms.FromCustoms(borrower, terms.Condition, total) : total / Weeks;
        return new("", maximum, Weeks, Amount, total, weekly)
        {
            Plan = Plan, Condition = terms.Condition, PriceCeiling = ceiling,
            FirstDay = CreditTerms.FirstDay(World.ElapsedDays, Plan), TailWeeks = terms.TailWeeks
        };
    }
}
