using System;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class GovernanceTransitionTests
{
    [TestSuite("--governance-transition-only", Order = 3376, IncludeInDefaultRun = false,
        Description = "Negative governance memory blends over the historical gate and remains recoverable.")]
    public static void Run()
    {
        var world = Start("imperialism");
        const float damage = -.15f;
        var normal = StabilityCore.Weights.GovernanceDecay;
        var historical = world.Defines.HistoricalGrievanceDecay;
        Check(normal > 0f && normal < historical && historical < 1f, "distinct stock rates");
        var before = EstateCouncil.Governance(world, damage);
        Near(before, damage - damage * historical, "pre-transition rate");
        SetWeek(0);
        Near(EstateCouncil.Governance(world, damage), before, "no jump on entering total war");
        Near(EstateCouncil.Governance(world, -damage), -damage + damage * normal, "positive memory unaffected");
        Near(EstateCouncil.Governance(world, 0f), 0f, "no positive grant");

        var remaining = damage;
        var previousRate = historical;
        for (int week = 0; week < 156; week++)
        {
            SetWeek(week);
            var next = EstateCouncil.Governance(world, remaining);
            var rate = 1f - next / remaining;
            Check(next > remaining && next < 0f && rate <= previousRate + .000001f &&
                  rate >= normal - .000001f, "bounded recovery at week " + week);
            if (week == 78) Near(rate, (normal + historical) * .5f, "halfway rate");
            previousRate = rate;
            remaining = next;
        }
        SetWeek(156);
        Near(EstateCouncil.Governance(world, damage), damage - damage * normal, "normal rate after the gate");
        Check(remaining > -.005f && remaining < 0f, "a crisis can recede without crossing zero");
        var endOfTransition = remaining;
        for (int week = 0; week < 520; week++) remaining = EstateCouncil.Governance(world, remaining);
        Check(remaining > endOfTransition && remaining < 0f, "residual damage keeps receding over ten years");

        SetWeek(78);
        world.Defines.HistoricalGrievanceDecay = 0f;
        Near(EstateCouncil.Governance(world, damage), damage - damage * normal, "a mod can disable extra recovery");
        foreach (var other in new[] { Start("total_war"), Start("late_cold_war", LateModernEra.SetId), new Campaign(42) })
            Near(EstateCouncil.Governance(other, damage), damage - damage * normal, "unchanged direct or modern start");
        Console.WriteLine("PASS governance transition and sustained recovery");

        void SetWeek(int week)
        {
            int day = 7 + 7 * week;
            world.RestoreRuntimeState(world.Date, day, true, world.Random.State, 0, Array.Empty<int>(),
                0, world.NextBattleId, world.MapRevision, true, null, null, null, null);
            world.HistoricalEra = LateModernEra.Restore(world, new EraClock(5, 7, day, 0, 0));
        }
    }

    private static Campaign Start(string era, string set = EraSets.DefaultSetId)
    {
        var world = new Campaign(42)
        {
            ScenarioMeta = new() { EraSet = set, Era = era },
            ScenarioFlags = new() { ScenarioWorld.AuthoritativeProvinces }
        };
        LateModernEra.Start(world);
        Check(world.HistoricalEra?.Id == era, "fixture entered " + era);
        return world;
    }

    private static void Near(float actual, float expected, string message) =>
        Check(MathF.Abs(actual - expected) < .000001f, message);

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception("governance transition: " + message);
    }
}
