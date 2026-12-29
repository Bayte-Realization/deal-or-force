// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class InternalReviewTests
{
    [TestSuite("--internal-review-only", IncludeInDefaultRun = false,
        Description = "Keep the last domestic review between country turns and clear it when the mechanism stops")]
    public static void Run()
    {
        DisableAndResume(households: false);
        DisableAndResume(households: true);
        ReunifiedDistrict();
        DisabledReload();
        ParallelReviews();
    }

    private static void SetEnabled(Campaign c, bool households, bool enabled)
    {
        if (households) c.Defines.HouseholdDynamicsEnabled = enabled;
        else c.SetFeature("internal_migration", enabled);
    }

    private static void DisableAndResume(bool households)
    {
        var c = World(1);
        var neighbour = World(1);
        Tick(c, 7);
        Tick(neighbour, 7);
        long previous = c.States[0].ReviewInternalMigration;
        Check(previous < 0 && c.States[1].ReviewInternalMigration == -previous, "the current review balances");
        Tick(c, 8);
        Check(c.States[0].ReviewInternalMigration == previous, "off-day keeps the last review");
        SetEnabled(c, households, false);
        var people = c.States.Select(s => s.Population).ToArray();
        DomesticCrisesTests.Day(c, 9);
        var hash = CampaignFingerprint.Of(c);
        var rng = c.Random.State;
        InternalMigration.Tick(c);
        Check(c.States.All(s => s.ReviewInternalMigration == 0) && InternalMigration.MovedToday == 0 &&
            c.Random.State == rng && CampaignFingerprint.Of(c) == hash,
            "disabling clears only published figures, households=" + households);
        Tick(c, 14);
        Check(people.SequenceEqual(c.States.Select(s => s.Population)) &&
            neighbour.States[0].ReviewInternalMigration == previous, "no movement or cross-campaign leak");
        SetEnabled(c, households, true);
        Tick(c, 15);
        Check(c.States[0].ReviewInternalMigration == 0, "no phantom flow on resuming off-day");
        long before = c.States[0].Population;
        Tick(c, 21);
        Check(c.States[0].Population < before && c.States[0].ReviewInternalMigration == c.States[0].Population - before,
            "next real review records only new moves");
    }

    private static void ParallelReviews()
    {
        var a = World(33);
        var b = World(33);
        a.Defines.StaggerWeeklyEconomy = b.Defines.StaggerWeeklyEconomy = false;
        a.Defines.ParallelRegions = false;
        b.Defines.ParallelRegions = true;
        for (int day = 7; day <= 21; day += 7)
        {
            Tick(a, day);
            Tick(b, day);
            Check(a.States.Select(s => (s.Population, s.ReviewInternalMigration))
                .SequenceEqual(b.States.Select(s => (s.Population, s.ReviewInternalMigration))), "serial and worker slots agree");
        }
        b.Defines.InternalMigrationEnabled = false;
        Tick(b, 22);
        Check(b.States.All(s => s.ReviewInternalMigration == 0), "worker batches cleared");
    }

    private static void ReunifiedDistrict()
    {
        var c = World(1);
        var parent = c.States[0];
        var regions = Enumerable.Range(0, 8192).Select(i => (ushort)(i < 4096 ? 1 : 2)).ToArray();
        c.AttachProvinceTopology(ProvinceTopology.Build(regions,
            Enumerable.Repeat((ushort)1, 8192).ToArray(), 128, 64, _ => false));

        // Attachment already reconciles any existing fragments. Create the split afterwards.
        parent.StandardOfLiving = .5f;
        parent.WarDamage = .1f;
        c.States[1].StandardOfLiving = 1;
        c.Nations[0].CapitalStateMapIndex = -1;
        var child = new ScenarioState { Id = "shard", MapIndex = 3, ParentMapIndex = 1,
            NationId = "X0", NationMapIndex = 1, Population = 1_000_000, WarDamage = .2f,
            StandardOfLiving = 0f, Stability = .8f };
        child.PopulationGroups.Add(new PopulationGroup { Size = child.Population, Culture = "test", Religion = "secular" });
        c.Nations[0].Population += child.Population;
        c.States.Add(child);
        c.ProvinceMap.ProvinceToState[1] = 3;
        c.InvalidateStateIndex();
        Tick(c, 7);
        long net = child.ReviewInternalMigration;
        Check(net < 0 && parent.ReviewInternalMigration == 0, "only the shard published departures");
        Check(StatePartition.Reunify(c) == 1 && parent.ReviewInternalMigration == net, "reunion carries the review");
        c.Defines.InternalMigrationEnabled = false;
        Tick(c, 8);
        Check(c.States.All(s => s.ReviewInternalMigration == 0), "reunified district is cleared too");
    }

    private static void DisabledReload()
    {
        var c = World(1);
        c.ScenarioId = "domestic_review";
        c.ConfigureSinglePlayer(0);
        Tick(c, 7);
        c.SetFeature("internal_migration", false);
        using var buffer = new MemoryStream();
        SaveSystem.WriteBinary(buffer, SaveSystem.CampaignSave.Capture(c, ""), null, SaveContainer.BrotliCodec, 1);
        buffer.Position = 0;
        var copy = SaveSystem.ReadBinary(buffer).Restore();
        Check(!copy.Defines.InternalMigrationEnabled && copy.States.All(s => s.ReviewInternalMigration == 0),
            "saving during shutdown stores the switch without a pending readout");
        Tick(c, 8);
        Tick(copy, 8);
        c.SetFeature("internal_migration", true);
        copy.SetFeature("internal_migration", true);
        Tick(c, 14);
        Tick(copy, 14);
        Check(c.States[0].ReviewInternalMigration < 0 && c.States.Select(s => (s.Population, s.ReviewInternalMigration))
            .SequenceEqual(copy.States.Select(s => (s.Population, s.ReviewInternalMigration))), "reload needs no review cache");
    }

    private static Campaign World(int countries)
    {
        var c = new Campaign(42);
        c.Defines.StaggerWeeklyEconomy = true;
        c.Defines.EconomyWeekStaggered = false;
        c.Defines.EconomyTickDays = 7;
        c.Defines.SettlementAnnual = 0;
        for (int i = 0; i < countries; i++)
        {
            var n = new Nation { Id = i, Tag = "X" + i, MapIndex = i + 1, Population = 2_000_000 };
            c.Nations.Add(n);
            for (int j = 0; j < 2; j++)
            {
                var s = new ScenarioState { Id = n.Tag + "_" + j, MapIndex = 2 * i + j + 1, NationId = n.Tag,
                    NationMapIndex = n.MapIndex, Population = 1_000_000, StandardOfLiving = j, Stability = .8f };
                s.PopulationGroups.Add(new PopulationGroup { Size = s.Population, Culture = "test", Religion = "secular" });
                c.States.Add(s);
            }
        }
        return c;
    }

    private static void Tick(Campaign c, int day)
    {
        DomesticCrisesTests.Day(c, day);
        InternalMigration.Tick(c);
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Internal review " + detail);
        Console.WriteLine("PASS internal review " + detail);
    }
}
