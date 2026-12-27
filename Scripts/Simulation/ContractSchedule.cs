// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

/// <summary>Wire values. Zero also describes the original equal-payment contracts.</summary>
public enum LoanPlan : byte { Fixed, GraceMonth, GraceQuarter, CustomsShare, Education }

public sealed partial class Defines
{
    public float ContractTariffShare { get; set; } = .2f;
    public int ContractTailWeeks { get; set; } = 13;
    public float ContractEducationFloor { get; set; } = .04f;
    public float ContractEducationDiscount { get; set; } = .5f;
    public float ContractCreditLimit { get; set; } = .05f;
}

/// <summary>Fixed at issue. Only an explicit education breach can move the total
/// from the original quote to its ceiling. Old development loans have no schedule.</summary>
public sealed class ContractSchedule
{
    public LoanPlan Plan;
    public int IssuedDay, NextDay, Weeks, PaidWeeks;
    public float Advance, Total, PriceCeiling, Condition;
    public int TailWeeks, WarningDay = -1;
    public bool Repriced;
    public float LastPaid;
    // Small instalments would otherwise vanish when repeatedly added to a large treasury.
    public float BorrowerCarry, LenderCarry;
    public int LastPaidDay = -1;

    internal static ContractSchedule Issue(NamedLoanQuote quote, int day) => new()
    {
        IssuedDay = day, NextDay = quote.FirstDay, Weeks = quote.Weeks, Plan = quote.Plan,
        Advance = quote.Advance, Total = quote.Total, PriceCeiling = quote.PriceCeiling,
        Condition = quote.Condition, TailWeeks = quote.TailWeeks
    };

    internal bool Indexed => Plan == LoanPlan.CustomsShare && PaidWeeks < Weeks;
    internal bool Discounted => Plan == LoanPlan.Education && !Repriced;
    internal float Surcharge => Discounted ? MathF.Max(0, PriceCeiling - Total) : 0f;
    internal int PaymentsLeft => Math.Max(1, Weeks + TailWeeks - PaidWeeks);
    internal int Delay => CreditTerms.Grace(Plan);
    internal bool InGrace => Delay > 0 && PaidWeeks == 0 && NextDay == CreditTerms.FirstDay(IssuedDay, Plan);

    internal bool Valid()
    {
        if (!CreditTerms.Known(Plan) || !CreditTerms.ValidWeeks(Weeks) || NextDay <= IssuedDay || IssuedDay < 0 ||
            PaidWeeks < 0 || PaidWeeks >= Weeks + TailWeeks) return false;
        if (!(Advance > 0 && Total >= Advance && PriceCeiling >= Total && float.IsFinite(PriceCeiling)) ||
            !(LastPaid >= 0 && float.IsFinite(LastPaid))) return false;
        if (!(MathF.Abs(BorrowerCarry) <= PriceCeiling && MathF.Abs(LenderCarry) <= PriceCeiling)) return false;
        if (Plan == LoanPlan.CustomsShare) return TailWeeks is >= 1 and <= 104 && Condition > 0 && Condition <= 1;
        if (TailWeeks != 0) return false;
        return Plan == LoanPlan.Education ? Condition is > 0 and <= 1 : Condition == 0;
    }
}

internal readonly record struct CreditTerms(float Rate, float CeilingRate, float Condition, int TailWeeks)
{
    internal static bool Known(LoanPlan plan) => (byte)plan <= (byte)LoanPlan.Education;
    internal static bool ValidWeeks(int weeks) => weeks is NamedBorrowing.ShortWeeks or
        NamedBorrowing.StandardWeeks or NamedBorrowing.LongWeeks;

    internal static int Grace(LoanPlan plan) => plan switch
    {
        LoanPlan.GraceMonth => 4,
        LoanPlan.GraceQuarter => 13,
        _ => 0
    };

    // The global settlement is day 6 of each seven-day turn. A contract signed
    // on that day cannot be charged in the same frame.
    internal static int FirstDay(int day, LoanPlan plan) =>
        day + 7 - (day + 1) % 7 + 7 * Grace(plan);

    internal static float EducationFloor(Defines d) =>
        float.IsFinite(d.ContractEducationFloor) ? Math.Clamp(d.ContractEducationFloor, 0f, 1f) : 0f;

    internal static float TariffShare(Defines d) =>
        float.IsFinite(d.ContractTariffShare) ? Math.Clamp(d.ContractTariffShare, 0f, 1f) : 0f;

    internal static CreditTerms For(Defines d, Nation borrower, float opinion, LoanPlan plan, int weeks)
    {
        int tail = plan == LoanPlan.CustomsShare ? Math.Clamp(d.ContractTailWeeks, 1, 104) : 0;
        var periods = weeks + Grace(plan) + tail * .5f;
        var confidence = Math.Clamp(borrower.CreditConfidence, 0f, 1f);
        var risk = .06f * (1f - confidence) + .04f * (1f - Math.Clamp(opinion / 100f, 0f, 1f));
        var charge = Math.Clamp(d.LoanInterest, 0f, .50f) * (periods / 104f) + risk * (periods / 52f);
        if (plan == LoanPlan.Education)
        {
            float discount = Math.Clamp(d.ContractEducationDiscount, 0f, 1f);
            return new(charge * (1f - discount), charge, EducationFloor(d), 0);
        }
        return new(charge, charge, plan == LoanPlan.CustomsShare ? TariffShare(d) : 0f, tail);
    }

    internal static float FromCustoms(Nation n, float share, float balance) =>
        float.IsFinite(n.WeeklyTariffIncome)
            ? Math.Clamp(n.WeeklyTariffIncome * share, 0f, balance) : 0f;
}
