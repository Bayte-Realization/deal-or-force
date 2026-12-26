// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class BrainDrainReviewTests
{
    [TestSuite("--brain-drain-review-only", IncludeInDefaultRun = false,
        Description = "Independent paused campaigns, migration quotas and ordered population accounting.")]
    public static void Run()
    {
        var overdue = Campaign.StageOverdueOverride;
        try
        {
            Campaign.StageOverdueOverride = () => true;
            Interleaved();
            Cancelled();
            Console.WriteLine("PASS brain drain interrupted weeks, reception limits and exact household bytes");
        }
        finally { Campaign.StageOverdueOverride = overdue; }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("brain drain review: " + message);
    }

    private static Campaign World(bool open)
    {
        var c = new Campaign(111);
        DomesticCrisesTests.Day(c, 8);
        c.Defines.BrainDrainMaxIntakeWeeklyShare = .002f;
        for (int id = 0; id < 65; id++)
        {
            bool rich = open && id == 0;
            var country = c.AddNation(new Nation
            {
                Tag = "C" + id, Name = "Country " + id, MapIndex = id + 100, CapitalStateMapIndex = id + 1,
                Population = rich ? 100_000_000 : 1_000_000, Continent = "Europe",
                StandardOfLiving = rich ? .78f : .22f, Productivity = rich ? 1.4f : .8f,
                Literacy = .84f, Stability = rich ? .85f : .25f, Gdp = 100
            });
            var region = new ScenarioState
            {
                Id = "reg" + id, Name = "Region " + id, MapIndex = id + 1,
                NationMapIndex = country.MapIndex, NationId = country.Tag, Population = country.Population,
                StandardOfLiving = country.StandardOfLiving, Literacy = country.Literacy, Stability = country.Stability,
                EmploymentTarget = rich ? .92f : .5f, WarDamage = rich ? 0f : .7f, LivelihoodStress = rich ? 0f : .6f
            };
            region.PopulationGroups.Add(new PopulationGroup
            {
                Culture = "one", Religion = "none", Profession = "work", Size = region.Population,
                Employment = .6f, Wealth = .3f, StandardOfLiving = .4f
            });
            c.States.Add(region);
        }
        c.Population.BindAndImportFromStates(c.States);
        return c;
    }

    private static void Interleaved()
    {
        var control = World(true);
        var trial = World(true);
        var another = World(false);
        long total = trial.States.Sum(s => s.Population);
        BrainDrain.Tick(control);
        using var step = BrainDrain.Stages(trial).GetEnumerator();
        Check(step.MoveNext(), "expected a break at the end of a country window");
        Check(trial.Nations[0].WeeklyNetMigration > 0 && trial.Nations[^1].WeeklyNetMigration == 0,
            "the first group did not move before the pause");
        BrainDrain.Tick(another);
        while (step.MoveNext()) { }
        Check(another.Nations.All(n => n.WeeklyNetMigration == 0), "borrowed a destination from another world");
        Check(trial.Nations[^1].WeeklyNetMigration < 0 && trial.Nations[0].BrainGainSourceId == 1,
            "the last donor or first tied contributor was lost during a pause");
        Check(trial.States.Sum(s => s.Population) == total && trial.Nations.Sum(n => n.WeeklyNetMigration) == 0,
            "population changed in transit");
        Check(Capture(trial).AsSpan().SequenceEqual(Capture(control)), "interleaved migration differs");
    }

    private static void Cancelled()
    {
        var trial = World(true);
        trial.Defines.BrainDrainMaxIntakeWeeklyShare = .00001f;
        using (var step = BrainDrain.Stages(trial).GetEnumerator())
            Check(step.MoveNext() && trial.Nations[0].WeeklyNetMigration > 0, "no initial arrivals");
        DomesticCrisesTests.Day(trial, 15);
        trial.Defines.BrainDrainMaxIntakeWeeklyShare = .002f;
        BrainDrain.Tick(trial);
        Check(trial.Nations[^1].WeeklyNetMigration < 0, "an abandoned week's quota leaked into the next week");
    }

    private static byte[] Capture(Campaign c)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(c.Random.State);
        foreach (var n in c.Nations)
        {
            writer.Write(n.Population);
            writer.Write(n.WeeklyNetMigration);
            writer.Write(n.CumulativeNetMigration);
            writer.Write(n.BrainDrainDestinationId);
            writer.Write(n.BrainGainSourceId);
            writer.Write(n.BrainDrainRate);
            writer.Write(n.Literacy);
            writer.Write(n.Productivity);
        }
        foreach (var s in c.States)
        {
            writer.Write(s.Population);
            writer.Write(s.ReviewNetMigration);
            writer.Write(s.BrainDrainPressure);
            writer.Write(s.Literacy);
        }
        c.Population.FlushExposedStates(c.States);
        SavePopulationTable.Write(writer, c.Population);
        return stream.ToArray();
    }
}
