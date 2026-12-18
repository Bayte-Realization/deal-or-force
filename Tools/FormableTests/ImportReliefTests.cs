using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class ImportReliefTests
{
    [TestSuite("--import-relief-only", Order = 3345, IncludeInDefaultRun = false,
        Description = "Import subsidies, post-default negotiations and the visible budget.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        var c = new Campaign(71);
        var n = c.AddNation(new Nation
        {
            Tag = "DBT", Name = "Importer", MapIndex = 1, Population = 1_000_000, Gdp = 52f,
            WeeklyTradeBalance = -1f, PublicDebt = 0f, Treasury = 0f, WeeklyTaxIncome = .18f,
            Stability = .7f, TaxRate = .3f, CreditConfidence = .25f,
            DebtCondition = DebtCondition.Current
        }, player: true);
        SovereignFinance.Prepare(c, n);
        var line = BudgetCore.Find("trade");
        var before = c.Random.State;
        Equal(.1f, line.LossYield, "ordinary import share");
        Equal(.025f, line.CrisisLossYield, "emergency import share");
        Equal(.045f, line.ImportSubsidyOutputShare, "default cap");
        Equal(.1f, BudgetCore.EffectiveYield(n, line, -.03f, 1f), "small import deficit");
        Equal(line.Yield, BudgetCore.EffectiveYield(n, line, 2f, 1f), "export surplus");
        Equal(0f, BudgetCore.EffectiveYield(n, line, -1f, 0f), "no output");
        Equal(.045f, BudgetCore.EffectiveYield(n, line, -1f, 1f), "subsidy ceiling");
        var ordinary = BudgetCore.Evaluate(n, 1f, false);
        n.DebtCondition = DebtCondition.Restructuring;
        var ledger = new float[BudgetCore.All.Count];
        var crisis = BudgetCore.Evaluate(n, 1f, false, ledger);
        Equal(-.025f, BudgetCore.Amount(n, line, 1f, false), "visible outlay");
        Equal(-.025f, BudgetCore.AmountAtRate(n, line, 1f, false, 1f), "preview");
        Equal(-.025f, ledger[BudgetCore.All.ToList().IndexOf(line)], "booked outlay");
        Equal(.02f, crisis.Balance - ordinary.Balance, "outlay difference");
        Equal(.00002f, ordinary.Living - crisis.Living, "burden transferred to households");
        Equal(-1f, n.WeeklyTradeBalance, "national trade untouched");
        var modLine = new BudgetLine { Charge = BudgetBasis.TradeBalance, LossYield = .29f };
        Equal(.29f, BudgetCore.EffectiveYield(n, modLine, -1f, 1f), "legacy authored line");
        n.DebtMechanicActive = false;
        Equal(.045f, BudgetCore.EffectiveYield(n, line, -1f, 1f), "disabled public debt");
        if (before != c.Random.State) throw new Exception("Budget previews changed RNG");
        foreach (var weeks in new[] { 51, 52 })
        foreach (var debt in new[] { 128f, 160f })
        foreach (var balance in new[] { -2.375f, -2.5f })
        {
            var w = new Campaign(44);
            var cost = .125f;
            w.Defines.DebtRestructuringFeeShare = cost / 128;
            var debtor = w.AddNation(new Nation { Tag = "SOV", Name = "Small state", MapIndex = 1,
                Population = 1_000_000, Gdp = 128f, PublicDebt = debt, Treasury = 0f, WeeklyTaxIncome = 1f,
                DebtCrisisWeeks = weeks, DebtCondition = DebtCondition.Restructuring }, player: true);
            DomesticCrisesTests.Day(w, 7);
            SovereignFinance.Prepare(w, debtor);
            SovereignFinance.Settle(w, debtor, balance, 2.5f);
            var funded = weeks >= 52 && debt > 128f && balance > -2.5f;
            Equal(funded ? 1f : 0f, debtor.DebtRestructuringProgress, $"negotiation {weeks} {debt} {balance}");
            Equal(funded ? cost : 0f, debtor.DebtArrears, "no unbooked displaced interest");
            Equal(debt, debtor.PublicDebt, "principal unchanged before agreement");
        }
    }

    private static void Equal(float expected, float actual, string label)
    {
        if (!float.IsFinite(actual) || Math.Abs(expected - actual) > 1e-6f)
            throw new Exception($"{label} expected {expected}, got {actual}");
        Console.WriteLine($"PASS importer {label}");
    }
}
