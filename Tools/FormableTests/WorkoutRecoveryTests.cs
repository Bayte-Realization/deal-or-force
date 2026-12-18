using System;
using DealOrForce.Simulation;

internal static class WorkoutRecoveryTests
{
    [TestSuite("--workout-recovery-only", Order = 3344, IncludeInDefaultRun = false,
        Description = "Funded workout fees, finite recovery, budget reconciliation and debt service.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        // Fee = 1/8. All boundary inputs are exactly representable in binary32.
        Fee("exact primary cover", -.03125f, .15625f, 1, .125f, .15625f, 0f, 0f);
        Fee("unsustainable base coupon", -.125f, .25f, 0, 0f, .125f, 0f, 0f);
        Fee("just short", MathF.BitDecrement(.125f) - .15625f, .15625f, 0, 0f, .03125f, 0f, 0f);
        Fee("partly displaced", .0625f, .25f, 1, .0625f, .0625f, 0f, 0f);
        Fee("ordinary cover", .25f, .25f, 1, 0f, 0f, 0f, .125f);
        Fee("primary deficit", -.5f, .25f, 0, 0f, .5f, .25f, 0f);
        Fee("balanced primary account", -.25f, .25f, 0, 0f, .25f, 0f, 0f);
        foreach (bool player in new[] { true, false }) Recovery(player);
        Budget();
        Relapse();
    }

    private static (Campaign, Nation) World(bool player = true)
    {
        var c = new Campaign(71);
        c.Defines.DebtRestructuringFeeShare = 1f / 1024;
        c.Defines.DebtRestructuringWeeks = 4;
        c.Defines.DebtHaircut = .25f;
        c.Defines.DebtDefaultGraceWeeks = 2;
        c.Defines.DebtInsolvencyWeeks = 12;
        var n = c.AddNation(new Nation
        {
            Tag = "DBT", Name = "Debtor", MapIndex = 1, Population = 1000000,
            Gdp = 128f, PublicDebt = 20f, Treasury = 0f, WeeklyTaxIncome = 1f,
            Stability = .7f, TaxRate = .3f, CreditConfidence = .25f,
            DebtCondition = DebtCondition.Restructuring
        }, player: player);
        return (c, n);
    }

    private static void Week(Campaign c, Nation n, int day, float balance, float interest)
    {
        DomesticCrisesTests.Day(c, day);
        SovereignFinance.Prepare(c, n);
        MoneyLedger.Close(c, n);
        n.LedgerBudgetWeek = new[] { balance };
        var cash = n.Treasury;
        var rng = c.Random.State;
        SovereignFinance.Settle(c, n, balance, interest);
        MoneyLedger.Close(c, n);
        var net = balance + Line(n, MoneyFlow.BillsDeferred) + Line(n, MoneyFlow.RestructuringFee)
            + Line(n, MoneyFlow.DebtRepayment) + Line(n, MoneyFlow.ArrearsPaid) + Line(n, MoneyFlow.Borrowing);
        if (!Near(cash + net, n.Treasury) || Line(n, MoneyFlow.Other) != 0f || rng != c.Random.State)
            throw new Exception($"Unbalanced workout day {day}, expected {cash + net}, got {n.Treasury}");
    }

    private static void Fee(string label, float balance, float interest, int progress,
        float due, float deferred, float bills, float cash)
    {
        var (c, n) = World();
        Week(c, n, 7, balance, interest);
        Check(n.DebtRestructuringProgress == progress && Near(n.DebtArrears, due) &&
              Near(n.PaymentArrears, bills) && Near(n.Treasury, cash) && n.PublicDebt == 20f &&
              Near(Line(n, MoneyFlow.RestructuringFee), -.125f * progress) &&
              Near(Line(n, MoneyFlow.BillsDeferred), deferred) && Line(n, MoneyFlow.Borrowing) == 0f, label);
    }

    private static void Recovery(bool player)
    {
        var (c, n) = World(player);
        n.PaymentArrears = .25f;
        for (int day = 7; day <= 28; day += 7) Week(c, n, day, -.03125f, .15625f);
        Check(n.DebtRestructuringLastDay == 28 && n.DebtCondition == DebtCondition.Stressed &&
              n.PublicDebt == 15.375f && n.PaymentArrears == .1875f && n.DebtArrears == 0f,
            $"one haircut, including deferred coupons, player={player}");
        for (int day = 35; day <= 112; day += 7) Week(c, n, day, -.125f, .25f);
        Check(n.DebtCondition == DebtCondition.Stressed && n.DebtArrears == 1.5f &&
              n.PublicDebt == 15.375f && n.PaymentArrears == .1875f &&
              SovereignFinance.Borrow(c, n, float.MaxValue) == 0f,
            "a paying country keeps its unpaid coupons and cannot roll them into new loans");
        Week(c, n, 119, 2f, .25f);
        Check(n.DebtArrears == 0f && n.PaymentArrears == 0f && n.PublicDebt == 15.375f &&
              Line(n, MoneyFlow.ArrearsPaid) == -1.6875f && Line(n, MoneyFlow.DebtRepayment) == 0f &&
              n.Treasury == .3125f, "catch up on earlier bills before building the reserve");
        Week(c, n, 126, 1f, .25f);
        Check(n.Treasury == 1f && n.PublicDebt == 15.0625f && Line(n, MoneyFlow.DebtRepayment) == -.3125f,
            "keep one week of receipts before repaying principal");
        n.Treasury = 2f;
        Week(c, n, 133, .25f, .25f);
        Check(n.Treasury == 2f && n.PublicDebt == 14.8125f && Line(n, MoneyFlow.DebtRepayment) == -.25f,
            "the repayment does not spend the old treasury");
        Week(c, n, 392, 0f, .25f);
        Check(n.DebtSpreadAnnual == 0f && SovereignFinance.AvailableCredit(c, n) == 0f,
            "day 364 is still covered");
        Week(c, n, 393, 0f, .25f);
        var credit = SovereignFinance.Borrow(c, n, float.MaxValue);
        Check(n.DebtSpreadAnnual > 0f && credit > 0f && credit <= n.Gdp * c.Defines.DebtWeeklyIssueShare &&
              SovereignFinance.Borrow(c, n, float.MaxValue) == 0f, "day 365 restores spread and only the ordinary credit limit");
    }

    private static void Budget()
    {
        var (c, n) = World();
        n.DebtCondition = DebtCondition.Stressed;
        n.DebtRestructuringLastDay = 7;
        DomesticCrisesTests.Day(c, 14);
        SovereignFinance.Prepare(c, n);
        MoneyLedger.Close(c, n);
        var budget = BudgetCore.Evaluate(n, n.Gdp / 52f, false, MoneyLedger.BudgetWeek(n), out var coupon);
        MoneyLedger.BookPenalty(n, budget.IncomePenalty);
        var cash = n.Treasury;
        SovereignFinance.Settle(c, n, budget.Balance, coupon);
        MoneyLedger.Close(c, n);
        Check(coupon > 0f && n.DebtInterestWeekly == coupon && n.DebtSpreadAnnual == 0 &&
              Near(n.Treasury - cash, budget.Balance + Line(n, MoneyFlow.BillsDeferred) + Line(n, MoneyFlow.DebtRepayment)) &&
              Line(n, MoneyFlow.Other) == 0f && Line(n, MoneyFlow.Borrowing) == 0f,
            "the real budget charges the base rate and closes without unexplained cash");
    }

    private static void Relapse()
    {
        var (c, n) = World();
        n.DebtCondition = DebtCondition.Current;
        n.DebtRestructuringLastDay = 7;
        Week(c, n, 14, -.5f, .25f);
        Week(c, n, 21, -.5f, .25f);
        Check(n.DebtCondition == DebtCondition.Default && n.PaymentArrears == .5f &&
              n.DebtArrears == .5f && n.PublicDebt == 20f && !SovereignFinance.StartRestructuring(c, n),
            "primary deficits can still default and cannot trigger an early second haircut");
    }

    private static float Line(Nation n, MoneyFlow flow) => MoneyLedger.LastWeek(n, flow);
    private static bool Near(float left, float right) => MathF.Abs(left - right) < .00001f;
    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Workout: " + detail);
        Console.WriteLine("PASS workout: " + detail);
    }
}
