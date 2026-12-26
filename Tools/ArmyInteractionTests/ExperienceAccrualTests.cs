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

    static Nation AddRecord(Campaign c, bool human = true)
    {
        int id = c.Nations.Count;
        var n = new Nation { Id = id, MapIndex = 500 + id, Tag = $"XP{id}", Name = $"Country {id}",
            Population = 0, IsHuman = human, Treasury = 20f, ArmyExperience = 41.75f,
            AirExperience = 5f, NavalExperience = 9f, PoliticalPoints = 365f };
        c.Nations.Add(n);
        c.Fallen.Add(id);
        return n;
    }

    [TestSuite("--experience-fallen-only", Phase = ArmySuitePhase.PreCampaign)]
    public static void Fallen()
    {
        var c = AdvanceTargetTests.Fixture();
        var n = AddRecord(c, false);
        var other = AdvanceTargetTests.Fixture();
        var restored = AddRecord(other);
        other.ProvinceMap.ProvinceToNation[14] = (ushort)restored.MapIndex;
        other.InvalidateStateIndex();
        // These campaigns retain the same nation id, flag and fallen marker.
        MilitaryExperience.Tick(c);
        MilitaryExperience.Tick(other);
        Check(n.ArmyExperience == 41.75f && n.PoliticalPoints == 365f && n.AirExperience == 5f &&
              n.NavalExperience == 9f && n.Treasury == 20f,
            "an integrated government neither earns nor spends during the retirement grace period");
        Check(restored.ArmyExperience > n.ArmyExperience && restored.PoliticalPoints > n.PoliticalPoints,
            "a restored flag with no people yet earns credit in its own world");
        n.IsHuman = true;
        MilitaryExperience.Tick(c);
        Check(n.ArmyExperience == 41.75f && n.PoliticalPoints == 365f,
            "a human seat obeys the same rule as an automated cabinet");

        void Awarded(string label)
        {
            float xp = n.ArmyExperience, credit = n.PoliticalPoints;
            MilitaryExperience.Tick(c);
            Check(n.ArmyExperience > xp && n.PoliticalPoints > credit, label);
        }

        n.Movement = new MovementState { Landless = true, Exile = true };
        Awarded("a government in exile continues working");
        n.Movement.Exile = false;
        Awarded("an underground movement retains its political work");
        n.Movement = null;
        n.Population = 1;
        Awarded("a surviving population keeps the government active");
        n.Population = 0;
        c.ProvinceMap.ProvinceToNation[14] = (ushort)n.MapIndex;
        c.InvalidateStateIndex();
        Awarded("restoring ownership resumes accrual before the fallen marker clears");
        c.ProvinceMap.ProvinceToNation[14] = 500;
        c.InvalidateStateIndex();
        c.Fallen.Remove(n.Id);
        Awarded("a landless government awaiting a fall decision remains active");

        var old = DeterministicParallel.ForceSerial;
        try
        {
            var serial = Rows(true);
            var parallel = Rows(false);
            Check(serial.AsSpan().SequenceEqual(parallel), "cold ownership lookup agrees for 2050 serial and parallel rows");
        }
        finally { DeterministicParallel.ForceSerial = old; }
    }

    static int[] Rows(bool serial)
    {
        var c = AdvanceTargetTests.Fixture();
        c.Defines.ParallelRegions = true;
        DeterministicParallel.ForceSerial = serial;
        for (int i = 2; i < 2050; i++) AddRecord(c);
        var last = c.Nations[^1];
        c.ProvinceMap.ProvinceToNation[14] = (ushort)last.MapIndex;
        c.InvalidateStateIndex();
        var runs = DeterministicParallel.ParallelRuns;
        MilitaryExperience.Tick(c);
        if (!serial && DeterministicParallel.Enabled(c))
            Check(DeterministicParallel.ParallelRuns > runs, "large world actually uses the worker branch");
        Check(last.ArmyExperience > 41.75f && c.Nations[2].ArmyExperience == 41.75f,
            "only the restored government resumes earning");
        var rows = new int[c.Nations.Count * 5];
        for (int i = 0; i < c.Nations.Count; i++)
        {
            var n = c.Nations[i];
            rows[i * 5] = BitConverter.SingleToInt32Bits(n.ArmyExperience);
            rows[i * 5 + 1] = BitConverter.SingleToInt32Bits(n.AirExperience);
            rows[i * 5 + 2] = BitConverter.SingleToInt32Bits(n.NavalExperience);
            rows[i * 5 + 3] = BitConverter.SingleToInt32Bits(n.PoliticalPoints);
            rows[i * 5 + 4] = BitConverter.SingleToInt32Bits(n.Treasury);
        }
        return rows;
    }
}
