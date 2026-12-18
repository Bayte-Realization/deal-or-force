using System;
using DealOrForce.Simulation;

internal static class TrainingBillTests
{
    [TestSuite("--training-bills-only", IncludeInDefaultRun = true,
        Description = "An unfunded drill earns no training XP and resumes without an overdraft.")]
    public static void Run()
    {
        foreach (var human in new[] { true, false })
        foreach (var hours in new[] { 1, 6, 24 })
        {
            var c = new Campaign(20260830) { IsPaused = false };
            c.Defines.HoursPerTick = hours;
            c.Defines.AiTrainingMaxArmies = 0;
            var n = c.AddNation(new Nation
            {
                Tag = "NER", MapIndex = 501, Population = 10_000_000, Gdp = 13f,
                Treasury = 0, Stability = .6f, MilitarySpending = c.Defines.BaselineMilitarySpending
            }, player: human);
            typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, 24L);
            var a = new Army { Id = 0, NationId = n.Id, Divisions = 1f, BattleId = -1 };
            c.Armies.Add(a);
            MilitaryExperience.Tick(c);
            var ordinaryXp = n.ArmyExperience;
            var bill = c.Defines.TrainingCostPerDivisionWeek / 7f * c.TickScale;
            if (!(bill > 0f)) throw new Exception("training bill fixture");
            a.Training = true;
            foreach (var cash in new[] { 0f, bill / 2f, -bill })
            {
                n.Treasury = cash;
                n.ArmyExperience = 0f;
                MilitaryExperience.Tick(c);
                if (n.Treasury != cash || n.PublicDebt != 0f || n.DebtIssuedWeekly != 0f ||
                    n.ArmyExperience != ordinaryXp || !a.Training)
                    throw new Exception("An unpaid training step spent cash, issued debt, taught drills or lost the order.");
            }
            n.Treasury = bill;
            n.ArmyExperience = 0f;
            MilitaryExperience.Tick(c);
            MoneyLedger.Close(c, n);
            if (n.Treasury != 0f || n.PublicDebt != 0f || n.ArmyExperience <= ordinaryXp ||
                MoneyLedger.LastOut(n, MoneyFlow.Military) != -bill)
                throw new Exception("Expected exactly one paid step and training XP.");
            Console.WriteLine($"PASS training bills human={human} hours={hours} paid={bill:R}");
        }
    }
}
