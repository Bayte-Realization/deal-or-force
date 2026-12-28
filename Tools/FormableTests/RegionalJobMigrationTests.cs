using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class RegionalJobMigrationTests
{
    private const int Residents = 4_000_000;
    private const float RefugeeRate = .04f;
    private const float Damage = .12f;
    private const int Home = 0, West = 1, East = 2, Remote = 3;

    private readonly record struct Flow(long Sent, long ToWest, long ToEast, long ToRemote, long WarFlight);

    [TestSuite("--regional-job-migration-only", Order = 3340, IncludeInDefaultRun = false,
        Description = "K14. Domestic moves after a closure, distance, war displacement and opt-out.")]
    public static void Run()
    {
        var baseline = Review(closePlant: false);
        var closure = Review(closePlant: true);
        Check(baseline.Sent == 0 && closure.Sent > 0, "a local loss of jobs starts an outflow");
        Check(closure.ToWest > closure.ToRemote && closure.ToEast > closure.ToRemote &&
              closure.ToRemote > 0 && Math.Abs(closure.ToWest - closure.ToEast) <= 1,
            "both neighbours attract more movers than the distant, richer region");
        var longerReach = Review(closePlant: true, reach: 100_000);
        Check(closure.Sent == longerReach.Sent && longerReach.ToRemote > longerReach.ToWest,
            "longer reach changes the destination without creating extra movers");
        Check(Review(closePlant: true) == closure, "same inputs reproduce every destination count");

        var unsafeWest = Review(closePlant: true, damage: Damage, unsafeWest: true);
        Check(unsafeWest.ToWest == 0 && unsafeWest.ToEast > 0 && unsafeWest.ToRemote > 0,
            "a damaged neighbour receives no movers");
        var hardship = Review(closePlant: true, damage: Damage, refugees: false);
        var withFlight = Review(closePlant: true, damage: Damage);
        long marginal = (long)Math.Round(Residents * (double)((Damage - .10f) * RefugeeRate));
        Check(hardship.Sent > closure.Sent && Math.Abs(withFlight.Sent - hardship.Sent - marginal) <= 1,
            "additional flight is separated from war's effect on jobs and living conditions");
        var capped = Review(closePlant: true, damage: .55f);
        Check(capped.Sent == Residents / 100, "one internal cap covers hardship and displacement");
        var off = Review(closePlant: true, damage: Damage, enabled: false);
        var householdsOff = Review(closePlant: true, damage: Damage, households: false);
        Check(off.Sent == 0 && householdsOff.Sent == 0 && off.WarFlight > 0,
            "disabling domestic migration stops that stream alone");
    }

    private static Flow Review(bool closePlant, float damage = 0f, bool refugees = true,
        bool enabled = true, bool households = true, float reach = 600f, bool unsafeWest = false)
    {
        var c = World(closePlant, damage, unsafeWest);
        var rules = c.Defines;
        rules.InternalRefugeeShare = refugees ? RefugeeRate : 0f;
        rules.InternalMigrationReachKm = reach;
        rules.InternalMigrationEnabled = enabled;
        rules.HouseholdDynamicsEnabled = households;
        var rng = c.Random.State;
        InternalMigration.Tick(c);
        long Delta(int i) => c.States[i].Population - Residents;
        long sent = -Delta(Home);
        Check(sent >= 0 && sent == InternalMigration.MovedToday &&
              sent == Delta(West) + Delta(East) + Delta(Remote), "domestic departures equal arrivals");
        Check(c.States.All(s => s.ReviewInternalMigration == s.Population - Residents &&
              s.ReviewNetMigration == 0 && s.ReviewBirths == 0 && s.ReviewDeaths == 0),
            "domestic flow never enters the foreign migration or vital ledgers");
        Check(c.States.Skip(1).All(s => s.PopulationGroups.Where(g => g.Culture == "source").Sum(g => g.Size)
            == s.ReviewInternalMigration), "destination receives the original people once");
        Check(c.Random.State == rng, "domestic moves leave campaign randomness alone");
        var flow = new Flow(sent, Delta(West), Delta(East), Delta(Remote), 0);
        // As in Campaign.TickStages, the repair/displacement pass follows internal moves.
        if (damage > 0 && !unsafeWest) flow = flow with { WarFlight = Flee(c, sent) };
        Check(c.States.Sum(s => s.Population) == 4L * Residents &&
              c.States.All(s => s.PopulationGroups.Sum(g => g.Size) == s.Population),
            "resident groups and regional totals are conserved");
        Console.WriteLine($"K14 lostJobs={closePlant}, damage={damage}, {flow}");
        return flow;
    }

    private static long Flee(Campaign c, long sent)
    {
        var origin = c.States[Home];
        long before = origin.Population;
        long expected = WarDamage.Leaving(c, origin);
        Check(WarDamage.DisplacedTotal(origin) == 0, "domestic moves do not create a return claim");
        WarDamage.Tick(c);
        long fled = before - origin.Population;
        Check(fled > 0 && fled == expected && WarDamage.DisplacedTotal(origin) == fled &&
              Residents - origin.Population == sent + fled && origin.ReviewInternalMigration == -sent,
            "return claims count subsequent flight, without counting the same people twice");
        return fled;
    }

    private static Campaign World(bool closePlant, float damage, bool unsafeWest)
    {
        var c = new Campaign(42, new Defines
        {
            EconomyTickDays = 7, StaggerWeeklyEconomy = false, EconomyWeekStaggered = false,
            HouseholdDynamicsEnabled = true, AdaptiveBuildingScaleEnabled = false, SettlementAnnual = 0,
            InternalMigrationAnnual = .03f, InternalMigrationMaxShare = .01f,
            WarDamageFleePerWeek = .004f, WarDamageRefugeesStayHome = 1, WarDamageAiRebuildAbove = 2f
        });
        var country = new Nation
        {
            Id = 0, Tag = "POL", MapIndex = 1, Name = "Origin", Population = 4L * Residents,
            CapitalStateMapIndex = -1, Stability = .8f, StandardOfLiving = .60f
        };
        c.Nations.Add(country);
        DomesticCrisesTests.Day(c, 7);
        // A 360-column equatorial map gives neighbours one degree away on either side.
        // The richer region is 36 degrees east. The capital bonus is intentionally absent.
        const int width = 360;
        var regions = new ushort[width * 3];
        var owners = new ushort[regions.Length];
        int[] columns = { 180, 179, 181, 216 };
        string[] names = { "source", "nearWest", "nearEast", "remote" };
        for (int i = 0; i < columns.Length; i++)
        {
            regions[width + columns[i]] = (ushort)(i + 1);
            owners[width + columns[i]] = 1;
            var living = i == Remote ? .63f : i == West && unsafeWest ? .85f : .6f;
            var war = i == Home ? damage : i == West && unsafeWest ? .10f : 0f;
            AddRegion(c, country, names[i], i + 1, living, war, i == Home && closePlant);
        }
        var map = ProvinceTopology.Build(regions, owners, width, 3, _ => false);
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceMap))!.SetValue(c, map);
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceController))!.SetValue(c, (ushort[])map.ProvinceToNation.Clone());
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceOccupation))!.SetValue(c, new float[map.ProvinceCount + 1]);
        return c;
    }

    private static void AddRegion(Campaign c, Nation country, string name, int index, float living, float damage, bool closePlant)
    {
        var s = new ScenarioState
        {
            Id = name, MapIndex = index, NationId = country.Tag, NationMapIndex = country.MapIndex,
            Population = Residents, StandardOfLiving = living, Stability = .8f, WarDamage = damage
        };
        s.PopulationGroups.Add(new PopulationGroup
        {
            Size = Residents, Culture = name, Religion = "secular", Profession = "worker",
            Employment = .9f, Wealth = .5f, StandardOfLiving = living
        });
        c.States.Add(s);
        const BuildingKind kind = BuildingKind.CivilianIndustry;
        s.Buildings[kind] = 16;
        var installed = MarketSystem.RegionalJobDemand(c, country, s);
        s.NonBuildingJobs = .9f * HouseholdEconomy.Labour(s) - installed;
        if (closePlant) s.Buildings[kind] = 3;
        var positions = MarketSystem.RegionalJobDemand(c, country, s);
        // Run precisely the vacancy/household phase. Births and deaths are a separate step.
        if (!HouseholdEconomy.ReviewGroupsForBatch(c, country, s, 0f, 1f, 1f, 1f, positions))
            throw new InvalidOperationException("K14 skipped a household review");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("K14 " + label);
        Console.WriteLine("PASS K14 " + label);
    }
}
