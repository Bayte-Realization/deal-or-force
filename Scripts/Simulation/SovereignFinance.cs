using System;

namespace DealOrForce.Simulation;

public enum DebtCondition { Current, Stressed, Default, Insolvent, Restructuring }

public sealed partial class Defines
{
    public float DebtBaseCapacity { get; set; } = .35f;
    public float DebtConfidenceCapacity { get; set; } = 1.1f;
    public float DebtWeeklyIssueShare { get; set; } = .0015f;
    public float DebtMaximumSpread { get; set; } = .16f;
    public int DebtDefaultGraceWeeks { get; set; } = 2;
    public int DebtInsolvencyWeeks { get; set; } = 12;
    public int DebtRestructuringWeeks { get; set; } = 26;
    public float DebtHaircut { get; set; } = .30f;
    public float DebtRestructuringFeeShare { get; set; } = .00002f;
    /// <summary>Whether a government nobody plays borrows to keep its operating reserve (SovereignFinance.ManageLiquidity).</summary>
    public bool AiLiquidityBorrowing { get; set; } = true;
    /// <summary>How far above the bare reserve that cash is kept, so the door is not shut by one week's bill.</summary>
    public float AiLiquidityMargin { get; set; } = 1.15f;
}

public sealed partial class Nation
{
    public bool DebtInitialized;
    public bool DebtMechanicActive;
    public float PublicDebt;
    public float DebtArrears;
    public float PaymentArrears;
    public float CreditConfidence = .75f;
    public float DebtSpreadAnnual;
    public float DebtIssuedWeekly;
    public float DebtInterestWeekly;
    public int DebtMissedWeeks;
    public int DebtCrisisWeeks;
    public int DebtRestructuringProgress;
    public int DebtRestructuringLastDay = -9999;
    public DebtCondition DebtCondition;
}

/// <summary>A deliberately aggregate sovereign balance sheet, not a bond-by-bond market.</summary>
public static class SovereignFinance
{
    /// <summary>Import an overdraft as already-incurred principal, without advancing the credit review.</summary>
    public static void NormalizeAccounts(Campaign c, Nation n)
    {
        n.DebtMechanicActive = c.FeatureEnabled("public_debt");
        if (!n.DebtMechanicActive) return;
        // A previously initialized save can also contain a legacy scripted cash charge,
        // or an overdraft accumulated while this feature was disabled. Clearing the cash
        // balance, not just an initialization flag, makes the conversion idempotent.
        if (n.Treasury < 0 && float.IsFinite(n.Treasury) &&
            float.IsFinite(n.PublicDebt) && float.IsFinite(n.PublicDebt - n.Treasury))
        {
            MoneyLedger.Book(n, MoneyFlow.OverdraftFunded, -n.Treasury);
            n.PublicDebt -= n.Treasury;
            n.Treasury = 0;
        }
        n.DebtInitialized = true;
    }

    public static void NormalizeAccounts(Campaign c)
    {
        foreach (var n in c.Nations) NormalizeAccounts(c, n);
    }

    public static void Prepare(Campaign c, Nation n, bool review = true)
    {
        // Explaining the budget to a player (review: false) reads the books as they stand. It
        // used to open them as well - booking an overdraft as debt - and to set the week's
        // spread, so the world depended on when the interface last drew: in multiplayer, on
        // whose screen. The week's own review does both.
        if (!review) return;
        NormalizeAccounts(c, n);
        if (!n.DebtMechanicActive) return;
        EconomyRulesHook.EvaluateCreditTerms(
            n.PublicDebt, n.Gdp, n.Stability, n.Inflation,
            n.DebtArrears, n.PaymentArrears,
            n.DebtCondition >= DebtCondition.Default,
            n.CreditConfidence,
            NationalModifiers.Factor(n, "borrowing_cost"),
            c.Defines.DebtMaximumSpread,
            out _, out var nextConfidence, out var annualSpread);
        if (review) n.CreditConfidence = nextConfidence;
        n.DebtSpreadAnnual = annualSpread;
        if (review) n.DebtIssuedWeekly = 0;
    }

    // Disabled mechanics keep the saved principal. An overdraft is additional exposure,
    // not an alternative value that hides the bonds issued before the switch was changed.
    public static float Outstanding(Nation n) => MathF.Max(0, n.PublicDebt) + MathF.Max(0, -n.Treasury);

    public static float Capacity(Campaign c, Nation n) =>
        EconomyRulesHook.DebtCapacity(
            n.Gdp, c.Defines.DebtBaseCapacity, c.Defines.DebtConfidenceCapacity,
            n.CreditConfidence, NationalModifiers.Factor(n, "credit_capacity"));

    public static float AvailableCredit(Campaign c, Nation n)
    {
        if (!c.FeatureEnabled("public_debt") || n.DebtCondition >= DebtCondition.Default) return 0;
        return EconomyRulesHook.AvailableCredit(
            Capacity(c, n), n.PublicDebt, n.Gdp,
            c.Defines.DebtWeeklyIssueShare, n.DebtIssuedWeekly);
    }

    public static float Borrow(Campaign c, Nation n, float requested)
    {
        if (!float.IsFinite(requested) || requested <= 0) return 0;
        NormalizeAccounts(c, n);
        var raised = MathF.Min(requested, AvailableCredit(c, n));
        n.PublicDebt += raised; n.Treasury += raised; n.DebtIssuedWeekly += raised;
        MoneyLedger.Book(n, MoneyFlow.Borrowing, raised);
        return raised;
    }

    public static void Settle(Campaign c, Nation n, float balance, float interest)
    {
        if (!n.DebtMechanicActive) { n.Treasury += balance; return; }
        n.DebtInterestWeekly = MathF.Max(0, interest);
        n.Treasury += balance;
        // Borrow sees nonnegative cash: this is new spending, not a legacy overdraft.
        // NormalizeAccounts must never turn this week's unfunded bills into unlimited credit.
        if (n.Treasury < 0)
        {
            var shortfall = -n.Treasury;
            n.Treasury = 0;
            Borrow(c, n, shortfall);
            n.Treasury -= shortfall;
        }
        var before = n.DebtCondition;
        var unpaid = MathF.Max(0, -n.Treasury);
        n.Treasury = MathF.Max(0, n.Treasury);
        MoneyLedger.Book(n, MoneyFlow.BillsDeferred, unpaid);
        // Essential primary spending has priority; any unfunded interest becomes contractual arrears.
        // During active DebtCondition.Restructuring, contractual interest arrears are paused under
        // standstill so compounding interest cannot trap the workout at 0 progress forever.
        var missedInterest = MathF.Min(unpaid, n.DebtInterestWeekly);
        if (before != DebtCondition.Restructuring) n.DebtArrears += missedInterest;
        n.PaymentArrears += unpaid - missedInterest;
        var tolerance = MathF.Max(.000001f, n.Gdp * .0000001f);
        var revenue = MathF.Max(tolerance, n.WeeklyTaxIncome + n.WeeklyTariffIncome);
        if (before == DebtCondition.Restructuring)
        {
            var fee = MathF.Max(0, n.Gdp * c.Defines.DebtRestructuringFeeShare);
            // Reserve & pay restructuring fee BEFORE PayArrears so arrears sweeps never drain
            // cash to zero before the workout clock can advance.
            if (n.Treasury >= fee && balance + interest >= -revenue * .15f)
            {
                n.Treasury -= fee;
                MoneyLedger.Book(n, MoneyFlow.RestructuringFee, -fee);
                n.DebtRestructuringProgress++;
            }
            PayArrears(n, n.Treasury);
            n.DebtMissedWeeks = n.DebtArrears > tolerance ? n.DebtMissedWeeks + 1 : 0;
            var crisisDuring = n.DebtArrears + n.PaymentArrears > tolerance;
            n.DebtCrisisWeeks = crisisDuring ? n.DebtCrisisWeeks + 1 : Math.Max(0, n.DebtCrisisWeeks - 2);
            if (n.DebtRestructuringProgress >= Math.Clamp(c.Defines.DebtRestructuringWeeks, 4, 260))
            {
                var haircut = Math.Clamp(c.Defines.DebtHaircut, 0, .7f);
                n.PublicDebt = (n.PublicDebt + n.DebtArrears) * (1f - haircut);
                n.DebtArrears = 0;
                n.PaymentArrears *= (1f - haircut);
                if (n.PaymentArrears <= MathF.Max(tolerance, fee * 4f)) n.PaymentArrears = 0;
                n.DebtMissedWeeks = 0;
                n.DebtCrisisWeeks = 0;
                n.CreditConfidence = MathF.Min(n.CreditConfidence, .35f);
                n.DebtCondition = n.PaymentArrears > tolerance ? DebtCondition.Stressed : DebtCondition.Current;
                n.DebtRestructuringLastDay = c.ElapsedDays;
                c.Chronicle.Record(c, "debt_restructured", n.Id);
            }
        }
        else
        {
            PayArrears(n, n.Treasury);
            n.DebtMissedWeeks = n.DebtArrears > tolerance ? n.DebtMissedWeeks + 1 : 0;
            var crisisNormal = n.DebtArrears + n.PaymentArrears > tolerance;
            n.DebtCrisisWeeks = crisisNormal ? n.DebtCrisisWeeks + 1 : Math.Max(0, n.DebtCrisisWeeks - 2);
            var unsustainable = n.PublicDebt > Capacity(c, n) && n.DebtInterestWeekly > revenue * .30f ||
                n.DebtArrears + n.PaymentArrears > revenue * 4f;
            if (n.DebtCrisisWeeks >= Math.Clamp(c.Defines.DebtInsolvencyWeeks, 4, 104) && unsustainable)
                n.DebtCondition = DebtCondition.Insolvent;
            else if (n.DebtMissedWeeks >= Math.Clamp(c.Defines.DebtDefaultGraceWeeks, 1, 26))
                n.DebtCondition = DebtCondition.Default;
            else n.DebtCondition = crisisNormal || n.CreditConfidence < .4f ? DebtCondition.Stressed : DebtCondition.Current;
        }
        var crisis = n.DebtArrears + n.PaymentArrears > tolerance;
        if (n.DebtCondition != before)
        {
            if (n.DebtCondition == DebtCondition.Default) c.Chronicle.Record(c, "sovereign_default", n.Id);
            if (n.DebtCondition == DebtCondition.Insolvent) c.Chronicle.Record(c, "sovereign_insolvency", n.Id);
        }
        var distress = n.DebtCondition >= DebtCondition.Default ? .002f : crisis ? .0005f : 0;
        n.StabilityGovernance = M.Clamp(n.StabilityGovernance - distress, -.20f, .20f);
        n.Productivity = MathF.Max(.05f, n.Productivity * (1 - distress));
        // A conservative AI negotiates rather than spending a decade in an unresolvable crisis.
        if ((!c.IsHumanControlled(n) || Delegation.Holds(n, Delegation.Budget)) && n.DebtCondition == DebtCondition.Insolvent) StartRestructuring(c, n);
    }

    public static bool StartRestructuring(Campaign c, Nation n)
    {
        if (!c.FeatureEnabled("public_debt") || n.DebtCondition is not (DebtCondition.Default or DebtCondition.Insolvent) ||
            c.ElapsedDays - n.DebtRestructuringLastDay < 365) return false;
        n.DebtCondition = DebtCondition.Restructuring; n.DebtRestructuringProgress = 0;
        n.CreditConfidence = MathF.Min(n.CreditConfidence, .25f);
        c.Chronicle.Record(c, "debt_negotiations", n.Id);
        return true;
    }

    /// <summary>
    /// A treasury that rolls its paper, as every real one does. A government nobody plays
    /// (or a player who handed over the budget) used to spend its opening cash down to nothing
    /// and then borrow only the overdraft of each week, so its cash sat at zero for ever - below
    /// the operating reserve AiFiscalPolicy asks of any discretionary act. Measured on seed 7:
    /// within a year 203 of 255 governments were short of runway and 185 could not consider a war,
    /// build or raise welfare, and the world went quiet from bookkeeping rather than from choice.
    ///
    /// So a government in good standing tops its cash up to that reserve (with a margin) out of
    /// the credit the market still offers it this week. Nothing is conjured: the money is debt,
    /// it pays the spread, it counts against capacity, and a country that leans on it hard enough
    /// is marked Stressed and stops being lent to - which is a debt crisis, not a freeze.
    /// </summary>
    public static float ManageLiquidity(Campaign c, Nation n)
    {
        var d = c.Defines;
        if (!d.AiLiquidityBorrowing || !n.DebtMechanicActive || n.DebtCondition != DebtCondition.Current) return 0;
        var assessment = AiFiscalPolicy.Assess(c, n, d.AiTreasuryFloor);
        if (assessment.Reason is AiFiscalReason.InvalidAccounts or AiFiscalReason.OverdueBills or AiFiscalReason.DebtWorkout) return 0;
        var gap = assessment.Reserve * MathF.Max(1f, d.AiLiquidityMargin) - n.Treasury;
        return gap > 0 && float.IsFinite(gap) ? Borrow(c, n, gap) : 0;
    }

    public static float Repay(Nation n, float requested)
    {
        if (!float.IsFinite(requested) || requested <= 0) return 0;
        var paid = MathF.Min(requested, MathF.Min(MathF.Max(0, n.Treasury), MathF.Max(0, n.PublicDebt)));
        n.PublicDebt -= paid; n.Treasury -= paid;
        MoneyLedger.Book(n, MoneyFlow.DebtRepayment, -paid);
        return paid;
    }

    /// <summary>Service overdue interest first, then unpaid primary bills; never issue cash.</summary>
    public static float PayArrears(Nation n, float requested)
    {
        if (!float.IsFinite(requested) || requested <= 0) return 0;
        var available = MathF.Min(requested, MathF.Max(0, n.Treasury));
        var interest = MathF.Min(available, MathF.Max(0, n.DebtArrears));
        var bills = MathF.Min(available - interest, MathF.Max(0, n.PaymentArrears));
        var paid = interest + bills;
        n.DebtArrears -= interest; n.PaymentArrears -= bills; n.Treasury -= paid;
        MoneyLedger.Book(n, MoneyFlow.ArrearsPaid, -paid);
        return paid;
    }

    /// <summary>A voluntary whole-state union inherits obligations as well as savings.</summary>
    public static void MergeAccounts(Campaign c, Nation successor, Nation absorbed)
    {
        NormalizeAccounts(c, successor); NormalizeAccounts(c, absorbed);
        successor.Treasury += absorbed.Treasury; absorbed.Treasury = 0;
        successor.PublicDebt += absorbed.PublicDebt; absorbed.PublicDebt = 0;
        successor.DebtArrears += absorbed.DebtArrears; absorbed.DebtArrears = 0;
        successor.PaymentArrears += absorbed.PaymentArrears; absorbed.PaymentArrears = 0;
        successor.DebtIssuedWeekly += absorbed.DebtIssuedWeekly; absorbed.DebtIssuedWeekly = 0;
        successor.DebtMissedWeeks = Math.Max(successor.DebtMissedWeeks, absorbed.DebtMissedWeeks);
        successor.DebtCrisisWeeks = Math.Max(successor.DebtCrisisWeeks, absorbed.DebtCrisisWeeks);
        successor.CreditConfidence = MathF.Min(successor.CreditConfidence, absorbed.CreditConfidence);
        successor.DebtSpreadAnnual = MathF.Max(successor.DebtSpreadAnnual, absorbed.DebtSpreadAnnual);
        // A restructuring agreement is specific to its debtor. A union must negotiate
        // its new balance sheet again rather than inheriting nearly-complete free relief.
        var incoming = absorbed.DebtCondition == DebtCondition.Restructuring ? DebtCondition.Default : absorbed.DebtCondition;
        var existing = successor.DebtCondition == DebtCondition.Restructuring ? DebtCondition.Default : successor.DebtCondition;
        successor.DebtCondition = incoming > existing ? incoming : existing;
        successor.DebtRestructuringProgress = 0;
        successor.DebtRestructuringLastDay = Math.Max(successor.DebtRestructuringLastDay, absorbed.DebtRestructuringLastDay);
    }
}

public sealed class ManageDebtCommand : ICampaignCommand
{
    public int IssuerId { get; set; }
    public string Action { get; set; } = "";
    public float Amount { get; set; }
    public void Apply(Campaign c)
    {
        var n = c.NationById(IssuerId);
        if (n is null || n.Movement is { Landless: true } || !c.FeatureEnabled("public_debt") ||
            !MechanicFeatures.Allows(c, this)) return;
        SovereignFinance.NormalizeAccounts(c, n);
        if (Action == "borrow") SovereignFinance.Borrow(c, n, Amount);
        else if (Action == "repay")
        {
            float paid = SovereignFinance.Repay(n, Amount);
            PoliticalMandates.RecordRepayment(c, n, paid);
        }
        else if (Action == "arrears") SovereignFinance.PayArrears(n, Amount);
        else if (Action == "restructure") SovereignFinance.StartRestructuring(c, n);
        c.MarkStrategicChange();
    }
}
