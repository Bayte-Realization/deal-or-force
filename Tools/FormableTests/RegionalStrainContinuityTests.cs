using System;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class RegionalStrainContinuityTests
{
    [TestSuite("--regional-strain-continuity-only", Order = 3375, IncludeInDefaultRun = false,
        Description = "Regional strain follows people and discontent across the transition to mass politics.")]
    public static void Run()
    {
        var c = new Campaign(42)
        {
            ScenarioMeta = new() { EraSet = EraSets.DefaultSetId, Era = "imperialism" },
            ScenarioFlags = new() { ScenarioWorld.AuthoritativeProvinces }
        };
        LateModernEra.Start(c);
        var owner = new Nation { Id = 0, MapIndex = 1, Tag = "DEU", Population = 33_000_000, CapitalStateMapIndex = 1 };
        c.Nations.Add(owner);
        c.Defines.BaseImperialCapacity = 4;
        const int districts = 33;
        for (int i = 0; i <= districts; i++)
        {
            var region = new ScenarioState { Id = "district_" + i, MapIndex = i + 1,
                NationMapIndex = owner.MapIndex, NationId = owner.Tag, PoliticalDivergence = .65f,
                Population = i == 0 ? owner.Population - districts * 1_000 : 1_000 };
            region.CoreTags.Add(owner.Tag);
            c.States.Add(region);
        }
        Near(StabilityCore.StrainedWeight(c, owner), 0f, "day zero remains free of domestic strain");
        c.RestoreRuntimeState(c.Date, 7, true, c.Random.State, owner.Id, new[] { owner.Id },
            0, c.NextBattleId, c.MapRevision, true, null, null, null, null);
        var before = StabilityCore.StrainedWeight(c, owner);
        Near(before, .005f, "0.1% of residents at half severity");
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(5, 7, 7, 0, 0));
        if (c.HistoricalEra.Id != "total_war") throw new Exception("expected the start of mass politics");
        Near(StabilityCore.StrainedWeight(c, owner), before, "the same residents on the other side of the gate");
        Near(StabilityCore.Overstretch(c, owner), 0f, "no administrative collapse from tiny districts");

        // Mass discontent still reduces the stability target. Settling the same
        // districts then reduces pressure without awarding any stability directly.
        var stability = owner.Stability;
        c.States[0].Population = owner.Population - districts * 900_000;
        for (int i = 1; i <= districts; i++)
        {
            c.States[i].Population = 900_000;
            c.States[i].PoliticalDivergence = .80f;
        }
        Near(StabilityCore.Overstretch(c, owner), .40f, "90% of the population under serious strain");
        for (int i = 1; i <= districts; i++) c.States[i].PoliticalDivergence = .65f;
        Near(StabilityCore.Overstretch(c, owner), .04f, "recovery reflects the depth of the remaining split");
        for (int i = 1; i <= districts; i++) c.States[i].PoliticalDivergence = .50f;
        Near(StabilityCore.StrainedWeight(c, owner), 0f, "return to threshold");
        Near(owner.Stability, stability, "no free stability");

        c.HistoricalEra = null;
        Near(StabilityCore.Overstretch(c, owner), 1f, "standalone scenario retains its previous rule");
    }

    private static void Near(float actual, float expected, string note)
    {
        if (!float.IsFinite(actual) || MathF.Abs(actual - expected) > .00001f)
            throw new Exception($"regional strain: {note}, expected {expected}, got {actual}");
        Console.WriteLine("PASS regional strain: " + note);
    }
}
