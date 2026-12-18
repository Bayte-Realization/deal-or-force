using System;
using DealOrForce.Simulation;

internal static class AlertChargeTests
{
    [TestSuite("--alert-charge-only", Order = 3346, IncludeInDefaultRun = false,
        Description = "A military alert cannot turn a cash shortfall into income.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        foreach (var cash in new[] { -.5f, 0f, .125f, 1f })
        {
            var c = new Campaign(1);
            var n = c.AddNation(new Nation { Tag = "BTN", Name = "Treasury", Gdp = 10f, Population = 900000,
                Treasury = 0f, MapIndex = 1 }, player: true);
            DomesticCrisesTests.Day(c, 6);
            MoneyLedger.Close(c, n);
            n.Treasury = cash;
            TreasuryDynamics.ChargeAlertUpkeep(n, .25f);
            var cost = Math.Clamp(cash, 0f, .25f);
            if (n.Treasury != cash - cost) throw new Exception($"cash before financing: {cash}");
            SovereignFinance.NormalizeAccounts(c, n);
            SovereignFinance.NormalizeAccounts(c, n);
            MoneyLedger.Close(c, n);
            if (n.PublicDebt != Math.Max(0f, -cash) || MoneyLedger.LastWeek(n, MoneyFlow.AlertUpkeep) != -cost)
                throw new Exception($"unbalanced alert bill for {cash}");
            Console.WriteLine($"PASS alert starts at {cash} and books {-cost}");
        }
    }
}
