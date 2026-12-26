using System;
using DealOrForce.Simulation;

static class ExperienceAccrualTests
{
    static void Check(bool success, string label)
    {
        if (!success) throw new Exception("FAIL hourly experience: " + label);
        Console.WriteLine("PASS hourly experience: " + label);
    }

    [TestSuite("--experience-hourly-only", Phase = ArmySuitePhase.PreCampaign)]
    public static void Hourly()
    {
        var c = AdvanceTargetTests.Fixture();
        var n = c.Nations[0];
        n.IsHuman = true;
        n.Treasury = 0.5f;
        c.Defines.ExperiencePeacetimePerWeek = 0f;
        c.Defines.ArmyExperienceFundingWeight = 0f;
        c.Defines.TrainingExperiencePerDivisionDay = 2.5f;
        c.Defines.TrainingCostPerDivisionWeek = 7f;
        c.Defines.ArmyExperiencePerDivisionDay = 3f;
        var unit = AdvanceTargetTests.Unit(c, 1400, 0, 14, ArmyOrder.ReserveFront);
        unit.Training = true;
        float start = n.ArmyExperience;
        int random = (int)c.Random.State;
        MilitaryExperience.Tick(c);
        Check(n.ArmyExperience == start && n.Treasury == 0.5f && unit.Training,
            "an unaffordable order waits without XP or billing");
        n.Treasury = 1f;
        MilitaryExperience.Tick(c);
        Check(n.ArmyExperience == start + 2.5f && n.Treasury == 0f &&
              n.LedgerWeek[MoneyLedger.FlowCount + (int)MoneyFlow.Military] == -1f,
            "the first affordable drill credits its XP and books the exact debit");
        unit.BattleId = 51;
        MilitaryExperience.Tick(c);
        Check(!unit.Training && n.ArmyExperience == start + 5.5f && n.Treasury == 0f,
            "engagement interrupts drills and grants only battle experience");
        Check((int)c.Random.State == random, "hourly awards consume no random values");
    }
}
