using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class FamilyWorkTests
{
    [TestSuite("--family-work-only", Order = 3341, IncludeInDefaultRun = false,
        Description = "Historical family work, migration, capacity, era boundaries and saved rules.")]
    public static void Run()
    {
        var world = World("1619");
        var rng = world.Random.State;
        Demand(world);
        MoveFamilies(world);
        Check(world.Random.State == rng, "work and migration consume no randomness");
        RulesAndSave(world);
        foreach (var id in new[] { "1619", "1854", "1986", "2024" }) Boundary(World(id), id);
    }

    private static Campaign World(string scenario)
    {
        var world = ScenarioLibrary.Create(ScenarioLibrary.Find(scenario), 42);
        DomesticCrisesTests.Day(world, 7);
        return world;
    }

    private static ScenarioState Area(string profession = "farmers", float town = 0f, float stock = 0f)
    {
        var s = new ScenarioState
        {
            Population = 1_000_000, NonBuildingJobs = stock, Urbanization = town,
            StandardOfLiving = .5f, YoungShare = .25f, OldShare = .10f
        };
        s.PopulationGroups.Add(new PopulationGroup
        {
            Profession = profession, Culture = "local", Religion = "secular", Size = s.Population,
            Employment = .8f, Wealth = .4f, StandardOfLiving = .5f
        });
        return s;
    }

    private static float Review(Campaign world, ScenarioState s, float jobs = 0f, float growth = 0f, float supply = 1f)
    {
        if (!HouseholdEconomy.ReviewGroupsForBatch(world, world.Nations[0], s, growth, supply, supply, supply, jobs))
            throw new InvalidOperationException("Missing household review");
        return s.NonBuildingJobs;
    }

    private static void Demand(Campaign c)
    {
        var d = c.Defines;
        Check(HouseholdEconomy.FamilyWorkActive(c) && d.FamilyWorkRecoveryAnnual == .12f &&
              d.FamilyWorkRecessionShare == .75f, "a new historical start uses the configured family rates");
        var opening = Area(stock: -1f);
        var labour = HouseholdEconomy.Labour(opening);
        Check(Math.Abs(Review(c, opening, jobs: .1f) - (.8f * labour - .1f)) < .000001f,
            "first review still calibrates from group employment");
        var region = Area();
        var capacity = HouseholdEconomy.FamilyWorkCapacity(d, region, 0, 1, 1);
        var restored = Review(c, region);
        Check(capacity <= labour && restored > 0 && restored < capacity / 100,
            "a vacant family occupation can restart gradually from zero");
        Check(!HouseholdEconomy.ReviewGroupsForBatch(c, c.Nations[0], region, 0, 1, 1, 1, 0) &&
              region.NonBuildingJobs == restored, "a second review on the same day creates no jobs");
        Check(Review(c, Area(), jobs: labour) == 0 && Review(c, Area(), jobs: .8f * labour) < restored,
            "installed shifts have priority over new family work");
        var old = Area();
        old.OldShare = .55f;
        Check(Review(c, old) < restored && Review(c, Area(town: 1)) == 0 &&
              Review(c, Area("shopkeepers", 1)) > 0, "age, rural labour and urban shopkeepers matter");
        var damage = Area();
        damage.WarDamage = .5f;
        var after = Review(c, damage);
        Check(Math.Abs(after - restored / 2) < .000001f &&
              Math.Abs(damage.EmploymentTarget - .75f * after / labour) < .000001f &&
              Review(c, Area(), supply: .25f) < restored, "war slows openings, current shifts take one damage loss, goods matter");
        var initial = .1f;
        var step = d.EconomyTickDays / 365f;
        d.FamilyWorkRecoveryAnnual = 0;
        Check(Math.Abs(Review(c, Area(stock: initial), growth: -.08f) - initial * (1f - .06f * step)) < .000001f &&
              Math.Abs(Review(c, Area(stock: initial), growth: .08f) - initial * (1f + .08f * step)) < .000001f,
            "family work bears three quarters of negative growth and all of a positive change");
        d.FamilyWorkRecoveryAnnual = .12f;
        d.HouseholdFamilyWorkEnabled = false;
        Check(Review(c, Area()) == 0 && !new Defines().HouseholdFamilyWorkEnabled,
            "the switch is opt-in in scenario data and off for unmarked old rules");
        d.HouseholdFamilyWorkEnabled = true;
    }

    private static void MoveFamilies(Campaign c)
    {
        var home = Area("labourers");
        var town = Area("labourers", 1f);
        var arrival = Area("labourers");
        home.PopulationGroups.Add(new PopulationGroup
        {
            Culture = "moving", Religion = "secular", Profession = "farmers", Size = 100_000
        });
        home.Population += 100_000;
        float Capacity(ScenarioState s) => HouseholdEconomy.FamilyWorkCapacity(c.Defines, s, 0, 1, 1);
        Check(Capacity(home) > 0 && Capacity(town) == 0 && Capacity(arrival) == 0, "only the farmers' original home has room");
        Check(InternalMigration.Move(home, town, 100_000, culture: "moving") == 100_000 &&
              Capacity(home) == 0 && Capacity(town) == 0, "families leave land behind when moving to an all-urban region");
        Check(InternalMigration.Move(town, arrival, 100_000, culture: "moving") == 100_000 &&
              home.Population + town.Population + arrival.Population == 3_100_000 &&
              home.ReviewInternalMigration == -100_000 && town.ReviewInternalMigration == 0 &&
              arrival.ReviewInternalMigration == 100_000, "a second move preserves the same residents exactly once");
        Check(arrival.NonBuildingJobs == 0 && Review(c, arrival) > 0 && Review(c, home) == 0 && Review(c, town) == 0,
            "work can restart at the new rural destination only on its next review");
    }

    private static void RulesAndSave(Campaign c)
    {
        var errors = new List<string>();
        var before = CampaignFingerprint.Of(c);
        const string patch = "{\"FamilyWorkFarmers\":[\"labourers\"],\"FamilyWorkShopkeepers\":[],\"FamilyWorkRecoveryAnnual\":0.05}";
        DefinesLayers.SetScenarioPatches(c, new[] { patch }, errors);
        Check(errors.Count == 0 && Review(c, Area()) == 0 && Review(c, Area("labourers")) > 0 &&
              Review(c, Area("shopkeepers", 1f)) == 0, "a scenario can replace both lists, including an empty one");
        Check(CampaignFingerprint.Of(c) != before, "different active household rules have different fingerprints");
        var actual = c.States.First(s => s.Population > 0 && !s.Unclaimed);
        actual.NonBuildingJobs = .1234f;
        using var buffer = new MemoryStream();
        SaveSystem.WriteBinary(buffer, SaveSystem.CampaignSave.Capture(c, ""), null, SaveContainer.BrotliCodec, 1);
        buffer.Position = 0;
        var restored = SaveSystem.ReadBinary(buffer).Restore();
        Check(restored.States.First(s => s.MapIndex == actual.MapIndex).NonBuildingJobs == actual.NonBuildingJobs &&
              restored.Defines.FamilyWorkRecoveryAnnual == .05f && restored.Defines.FamilyWorkShopkeepers.Length == 0 &&
              restored.Defines.FamilyWorkFarmers.SequenceEqual(new[] { "labourers" }),
            "binary save retains both the stock and the scenario's family trade rules");
        Check(Review(c, Area("labourers")) == Review(restored, Area("labourers")),
            "a loaded rule gives the same next family opening");
    }

    private static void Boundary(Campaign c, string scenario)
    {
        var historical = scenario is "1619" or "1854";
        Check(HouseholdEconomy.FamilyWorkActive(c) == historical &&
              (Review(c, Area()) > 0) == historical, scenario + " actual opening");
        if (!historical)
        {
            var stamp = CampaignFingerprint.Of(c);
            c.Defines.HouseholdFamilyWorkEnabled = false;
            Check(CampaignFingerprint.Of(c) == stamp && Review(c, Area()) == 0, scenario + " dormant rule is neutral");
            return;
        }
        c.InheritedIdentity = c.HistoryFolder;
        c.HistoryFolder = "regional_custom_start";
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(5, 0, 0, 0, 0));
        Check(Review(c, Area()) > 0, scenario + " inherited history still active in total war");
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(6, 0, 0, 0, 0));
        var existing = Area(stock: .2f);
        Check(Review(c, Area()) == 0 && Review(c, existing) == .2f,
            scenario + " cold war stops new family recovery and retains existing stock");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Family work " + label);
        Console.WriteLine("PASS family work " + label);
    }
}
