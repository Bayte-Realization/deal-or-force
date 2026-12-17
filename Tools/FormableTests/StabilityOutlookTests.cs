using System;
using System.Linq;
using DealOrForce.Simulation;

static class StabilityOutlookTests
{
    static void Check(bool ok, string label)
    { if (!ok) throw new Exception("stability outlook: " + label); Console.WriteLine("PASS stability outlook: " + label); }
    public static void Run()
    {
        var (c, nation, other) = TerritorialRecoveryTests.World();
        nation.Stability = .2f; nation.StabilityGovernance = .08f;
        nation.ImperialOverstretch = .73f;
        foreach (var state in c.StatesOf(nation)) state.Stability = .1234f;
        var before = CampaignFingerprint.Of(c); var random = c.Random.State;
        var outlook = StabilityOutlook.Read(c, nation);
        Check(outlook is not null && outlook.Target > outlook.Current && outlook.NextReviewChange > 0,
            "a weakened country can have improving conditions, independent of its tag");
        Check(outlook.Direction == "Conditions favour recovery" && outlook.Tone == "state.positive", "recovery is distinguished from a high current value");
        Check(CampaignFingerprint.Of(c) == before && random == c.Random.State && nation.ImperialOverstretch == .73f &&
            c.StatesOf(nation).All(s => s.Stability == .1234f), "fresh preview writes neither regional stability, overstretch nor random state");
        Check(Math.Abs(outlook.Drivers.Total - outlook.Target) < .00001f, "the explanation adds up to the actual bounded target");
        Check(Math.Abs(StabilityCore.Target(c, nation) - outlook.Target) < .00001f && nation.ImperialOverstretch != .73f,
            "simulation review keeps its old writes and returns exactly the preview's rule");
        nation.Stability = .95f;
        outlook = StabilityOutlook.Read(c, nation);
        Check(outlook.Direction == "Pressure is building" && outlook.NextReviewChange < 0, "a currently strong state can be losing stability");
        nation.Stability = outlook.Target;
        Check(StabilityOutlook.Read(c, nation).Direction == "Holding steady", "a settled country is not forced into a rise or a collapse");
        var peace = StabilityOutlook.Read(c, nation);
        nation.WarSupport = .3f;
        c.Wars.Add(new StrategicWar { Id = 1, AttackerId = nation.Id, DefenderId = other.Id });
        var wartime = StabilityOutlook.Read(c, nation);
        Check(wartime.Target < peace.Target && wartime.MainDrag is { Value: < 0 }, "actual war pressure lowers the target and supplies a named cause");
        Check(wartime.Drivers.Entries.Any(e => e.Source == "The war" && e.Value < 0), "war pressure is the same contribution used by the economic tick");
        c.Wars[0].Ended = true;
        Check(StabilityOutlook.Read(c, nation).Target > wartime.Target, "ending war opens recovery without granting instant stability");
        Check(nation.Stability == peace.Current, "reading postwar recovery never awards a stability bonus");
        var approach = StabilityCore.Weights.Approach;
        try
        {
            StabilityCore.Weights.Approach = 0;
            Check(StabilityOutlook.Read(c, nation).NextReviewChange == 0, "a mod that freezes stability also freezes the shown direction");
        }
        finally { StabilityCore.Weights.Approach = approach; }
        VerifyDeclineAndZero();
        var landless = c.AddNation(new Nation { Tag = "QLO", MapIndex = 599, Stability = .5f });
        Check(StabilityOutlook.Read(c, landless) is null && StabilityOutlook.Read(null, nation) is null,
            "landless and unavailable countries are not given invented domestic outlooks");
        nation.Stability = float.NaN;
        Check(StabilityOutlook.Read(c, nation) is null, "invalid figures are not painted as a reassuring outlook");
    }

    private static void VerifyDeclineAndZero()
    {
        var (world, country, _) = TerritorialRecoveryTests.World();
        Check(StabilityCore.Weights.Floor == 0f && EstateCouncil.Floor(world) == 0f &&
              MathF.Abs(StabilityCore.Weights.DeclineRate - .55f) < .00001f,
            "stock catalog permits a real zero in modern campaigns and separates the decline rate");
        world.ConfigureSinglePlayer(country.Id);
        country.Stability = .10f;
        country.StabilityBias = -2f;
        var before = StabilityOutlook.Read(world, country);
        Check(before.Target == 0f && MathF.Abs(before.NextReviewChange + .0055f) < .00001f,
            "country outlook predicts a softer fall through the old 10% floor, not a 10% plateau");

        world.Defines.StaggerWeeklyEconomy = false;
        world.Defines.EconomyWeekStaggered = false;
        world.RestoreRuntimeState(world.Date, world.Defines.EconomyTickDays, true, world.Random.State, country.Id,
            world.HumanSeats.ToArray(), world.ActiveSeat, world.NextBattleId, world.MapRevision,
            world.InitialDeploymentCompleted, world.ProvinceController, world.ProvinceOccupation,
            world.ProvinceMap.ProvinceToNation, world.ProvinceMap.ProvinceToState);
        EconomySystem.Tick(world);
        Check(MathF.Abs(country.Stability - (before.Current + before.NextReviewChange)) < .00001f &&
            country.Stability < .10f, "actual economic week crosses 10% and agrees with the user's country outlook");

        country.Stability = .60f;
        for (var i = 0; i < 13; i++) country.Stability = StabilityCore.NextReview(world, country, 0f);
        Check(country.Stability > .28f && country.Stability < .30f,
            "a 60% state facing sustained zero-target pressure still has about 29% after a season");
        for (var i = 0; i < 200; i++) country.Stability = StabilityCore.NextReview(world, country, 0f);
        Check(country.Stability == 0f, "a sustained collapse reaches exact zero but never goes negative");
        country.StabilityBias = 0f;
        country.StabilityGovernance = .08f;
        foreach (var state in world.StatesOf(country))
        { state.StandardOfLiving = .65f; state.Radicalism = .01f; }
        var recovery = StabilityOutlook.Read(world, country);
        Check(recovery.Target > .10f && MathF.Abs(recovery.NextReviewChange - recovery.Target * .10f) < .00001f,
            "once causes are lifted, recovery from zero retains the normal 10% of the gap per week");

        var effect = new ScriptedEffects.Effect();
        country.Stability = .04f;
        effect.Add("stability", -.05f);
        effect.Apply(world, country);
        Check(country.Stability == 0f, "a negative scripted event cannot create a hidden 10% rebound");
        var relief = new ScriptedEffects.Effect();
        relief.Add("stability", .02f);
        relief.Apply(world, country);
        Check(country.Stability == .02f, "a small positive scripted event lifts stability by its own size, not to a hidden floor");
    }
}
