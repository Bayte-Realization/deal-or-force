// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class InternalAgeTransferTests
{
    [TestSuite("--internal-age-transfer-only", IncludeInDefaultRun = false,
        Description = "Domestic moves preserve the origin age mix, workers and service headroom")]
    public static void Run()
    {
        MoveAndReload();
        Settlement();
        CheckDisabled("define", c => c.Defines.DemographyAgeStructureEnabled = false, 1_010_000);
        CheckDisabled("feature", c => c.SetFeature("demographic_cycle", false), 1_010_000);
        CheckDisabled("internal", c => c.SetFeature("internal_migration", false), 1_000_000);
    }

    private static void MoveAndReload()
    {
        var c = World();
        var original = Totals(c);
        var reserve = c.Nations[0].ManpowerReserve;
        long available = ServiceEligibility.Evaluate(c, c.Nations[0]).WorkingAge;
        var rng = c.Random.State;
        Move(c, 7);
        var beforeLoad = Totals(c);
        CheckArrival(c);
        Check(Math.Abs(beforeLoad.Young - original.Young) < 1 && Math.Abs(beforeLoad.Old - original.Old) < 1 &&
            Math.Abs(beforeLoad.Labour - original.Labour) < 1 && c.Random.State == rng,
            "one move alone changes neither age counts nor labour supply");
        Check(Math.Abs(ServiceEligibility.Evaluate(c, c.Nations[0]).WorkingAge - available) <= 1 &&
            c.Nations[0].ManpowerReserve == reserve, "no extra service pool or issued reserve");
        var copy = Reload(c);
        Check(copy.States.Select(x => (x.Population, x.YoungShare, x.OldShare))
            .SequenceEqual(c.States.Select(x => (x.Population, x.YoungShare, x.OldShare))), "ages survive a binary save");
        for (int day = 14; day <= 56; day += 7)
        {
            Move(c, day);
            Move(copy, day);
        }
        Check(copy.States.Select(x => (x.Population, x.YoungShare, x.OldShare, x.ReviewInternalMigration))
            .SequenceEqual(c.States.Select(x => (x.Population, x.YoungShare, x.OldShare, x.ReviewInternalMigration))) &&
            copy.Random.State == c.Random.State, "seven more moves agree after reload");
    }

    private static void CheckArrival(Campaign c)
    {
        Check(c.States[0].ReviewInternalMigration == -10000 && c.States[1].ReviewInternalMigration == 10000 &&
            c.States[1].PopulationGroups.Where(p => p.Culture == "source").Sum(p => p.Size) == 10000,
            "the same 10,000 villagers arrive");
        Check(c.States[0].YoungShare == .42f && c.States[0].OldShare == .07f &&
            c.States[1].YoungShare > .12f && c.States[1].OldShare < .35f,
            "the receiving district absorbs the origin mix");
    }

    private static void CheckDisabled(string gate, Action<Campaign> disable, long expectedPopulation)
    {
        var c = World();
        disable(c);
        DomesticCrisesTests.Day(c, 7);
        InternalMigration.Tick(c);
        var destination = c.States[1];
        Check(destination.YoungShare == .12f && destination.OldShare == .35f &&
            destination.Population == expectedPopulation, gate + " off");
    }

    private static void Settlement()
    {
        var c = World();
        c.Defines.InternalMigrationAnnual = c.Defines.InternalRefugeeShare = 0;
        c.Defines.SettlementAnnual = .008f;
        var n = c.Nations[0];
        var law = PoliticalPolicyCatalog.Find("nationalities_settlement") ?? throw new Exception("Missing settlement law");
        n.Laws[PoliticalPolicies.Slot(law)] = new AdoptedLaw { Id = law.Id };
        NationalModifiers.Invalidate(n);
        c.States[0].PopulationGroups[0].Culture = DemographyCatalog.PrimaryCulture(n.Tag);
        c.States[0].WarDamage = 0;
        var before = Totals(c);
        Move(c, 7);
        var after = Totals(c);
        Check(c.States[1].ReviewInternalMigration == 153 && c.States[1].YoungShare > .12f &&
            Math.Abs(before.Young - after.Young) < 1 && Math.Abs(before.Old - after.Old) < 1,
            "a cultural settlement also carries the origin age mix");
    }

    private static Campaign World()
    {
        var c = new Campaign(42) { ScenarioId = "age_transfer" };
        c.Defines.StaggerWeeklyEconomy = c.Defines.EconomyWeekStaggered = false;
        c.Defines.EconomyTickDays = 7;
        c.Defines.ServicePoolEnabled = true;
        c.Defines.InternalMigrationMaxShare = .01f;
        c.Defines.SettlementAnnual = 0;
        var n = new Nation { Id = 0, MapIndex = 1, Tag = "POL", Name = "Country", Population = 2_000_000, ManpowerReserve = 4000 };
        c.Nations.Add(n);
        for (int i = 0; i < 2; i++)
        {
            var s = new ScenarioState { Id = i == 0 ? "source" : "destination", MapIndex = i + 1,
                NationId = n.Tag, NationMapIndex = n.MapIndex, Population = 1_000_000, Stability = .8f,
                StandardOfLiving = i == 0 ? .4f : .8f, WarDamage = i == 0 ? .55f : 0f,
                YoungShare = i == 0 ? .42f : .12f, OldShare = i == 0 ? .07f : .35f };
            s.PopulationGroups.Add(new PopulationGroup { Size = s.Population, Culture = s.Id, Religion = "secular", Profession = "worker" });
            c.States.Add(s);
        }
        c.ConfigureSinglePlayer(n.Id);
        DemographicCycle.Aggregate(c);
        return c;
    }

    private static void Move(Campaign c, int day)
    {
        DomesticCrisesTests.Day(c, day);
        InternalMigration.Tick(c);
        DemographicCycle.Aggregate(c);
    }

    private static (double Young, double Old, double Labour) Totals(Campaign c) =>
        (c.States.Sum(s => s.Population * (double)s.YoungShare), c.States.Sum(s => s.Population * (double)s.OldShare),
            c.States.Sum(s => HouseholdEconomy.Labour(s) * 1_000_000d));

    private static Campaign Reload(Campaign c)
    {
        using var buffer = new MemoryStream();
        SaveSystem.WriteBinary(buffer, SaveSystem.CampaignSave.Capture(c, ""), null, SaveContainer.BrotliCodec, 1);
        buffer.Position = 0;
        return SaveSystem.ReadBinary(buffer).Restore();
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Age transfer " + detail);
        Console.WriteLine("PASS age transfer " + detail);
    }
}
