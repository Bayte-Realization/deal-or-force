// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using DealOrForce.Simulation.Kernels;
using DealOrForce.Simulation;

internal static class BrainDrainReviewTests
{
    private static readonly FieldInfo Unbounded =
        typeof(Campaign).GetField("_unboundedStep", BindingFlags.Static | BindingFlags.NonPublic);

    [TestSuite("--brain-drain-review-only", IncludeInDefaultRun = false,
        Description = "Independent paused campaigns, migration quotas and ordered population accounting.")]
    public static void Run()
    {
        var overdue = Campaign.StageOverdueOverride;
        bool enabled = NativeKernelsLoader.EnableBrainDrain;
        bool missing = NativeKernelsLoader.SimulateUnavailableForTests;
        bool unbounded = (bool)Unbounded.GetValue(null);
        try
        {
            Campaign.StageOverdueOverride = () => true;
            NativeKernelsLoader.EnableBrainDrain = true;
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            bool available = NativeBrainDrain.Available(out _);
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                Check(available, NativeKernelsLoader.Diagnostic);
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Check(!NativeBrainDrain.Available(out _), "cached export bypassed module guard");
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            Unbounded.SetValue(null, false);
            Check(Marshal.SizeOf<NativeBrainDrain.Region>() == 56 && Marshal.SizeOf<NativeBrainDrain.Origin>() == 52 &&
                Marshal.SizeOf<NativeBrainDrain.Host>() == 44 && Marshal.SizeOf<NativeBrainDrain.Link>() == 2,
                "forecast ABI");
            Interleaved();
            Cancelled();
            foreach (var mode in Enum.GetValues<RunMode>()) Compare(mode, available);
            Console.WriteLine($"PASS brain drain native={available}, interrupted weeks, reception limits and exact household bytes. " +
                NativeKernelsLoader.Diagnostic);
        }
        finally
        {
            Campaign.StageOverdueOverride = overdue;
            Unbounded.SetValue(null, unbounded);
            NativeKernelsLoader.EnableBrainDrain = enabled;
            NativeKernelsLoader.SimulateUnavailableForTests = missing;
        }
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

    private enum RunMode { Continuous, Paused, LostLibrary, InvalidInput, Shared, MixedPressure, DenseTrade }

    private static void Compare(RunMode mode, bool available)
    {
        var expected = Simulate(mode, enabled: false, out _);
        var actual = Simulate(mode, enabled: true, out int calls);
        Check(actual.AsSpan().SequenceEqual(expected), "forecast changed " + mode);
        if (!available || mode == RunMode.InvalidInput) Check(calls == 0, "partial forecast survived rejection");
        else if (mode == RunMode.Paused) Check(calls > 1, "the resumed window did not refresh its inputs");
        else Check(calls == 1, "unexpected forecast count: " + calls);
    }

    private static byte[] Simulate(RunMode mode, bool enabled, out int calls)
    {
        var world = Network();
        long people = world.States.Sum(s => s.Population);
        NativeKernelsLoader.EnableBrainDrain = enabled;
        bool whole = mode is not (RunMode.Paused or RunMode.LostLibrary);
        if (mode == RunMode.MixedPressure) MixPressure(world);
        if (mode == RunMode.DenseTrade) ConnectMarkets(world);
        if (mode == RunMode.Shared) world.States[300].PopulationGroups[0] = world.States[0].PopulationGroups[0];
        Unbounded.SetValue(null, whole);
        if (mode == RunMode.InvalidInput) world.States[^2].GovernmentApproval = float.NaN;
        using var step = BrainDrain.Stages(world).GetEnumerator();
        if (!whole)
        {
            Check(step.MoveNext(), "expected a migration window");
            // Live standard of living can change while the country pool is
            // suspended. It must not be read from the previous window.
            world.Nations[2].StandardOfLiving = .12f;
            world.Nations[537].TradePartners[57] = 3f;
        }
        try
        {
            if (mode == RunMode.LostLibrary) NativeKernelsLoader.SimulateUnavailableForTests = true;
            while (step.MoveNext()) { }
        }
        finally { NativeKernelsLoader.SimulateUnavailableForTests = false; }

        calls = BrainDrain.NativeReviews(world);
        if (mode == RunMode.DenseTrade)
            Check(world.Nations[149].BrainDrainDestinationId == 3,
                "lost an eligible trade partner, or an embargo was overwritten");
        Check(world.Nations[0].BrainDrainDestinationId == 1 && world.Nations[1].BrainDrainDestinationId == 2,
            "a country must be able to receive households before becoming a donor itself");
        Check(world.States.Sum(s => s.Population) == people && world.Nations.Sum(n => n.WeeklyNetMigration) == 0,
            "forecast conservation");
        return Capture(world);
    }

    private static void ConnectMarkets(Campaign world)
    {
        // More than 64 live partners, in the opposite order to the pool.
        // An awake pact takes precedence over a stale dormant embargo.
        var links = world.Nations[149].TradePartners;
        for (int id = 128; id > 0; id--) links.Add(id, .12f);
        links[6] = 50f;
        links[3] = 6f;
        links[-1] = 20f;
        links[world.Nations.Count] = 30f;
        world.Relations.Add(((long)6 << 32) | 149, new DiplomaticRelation { A = 6, B = 149, EmbargoByA = true });
        long key = ((long)3 << 32) | 149;
        world.DormantRelations.Add(key, new DiplomaticRelation { A = 3, B = 149, EmbargoByB = true });
        world.Relations.Add(key, new DiplomaticRelation { A = 3, B = 149, Opinion = 16f });
    }

    private static void MixPressure(Campaign world)
    {
        var rng = new Random(90211);
        for (int i = 3; i < world.Nations.Count; i++)
        {
            var n = world.Nations[i];
            n.Inflation = .62f * rng.NextSingle();
            n.Market[Commodity.Food] = new MarketQuote { Satisfaction = rng.NextSingle() };
            var s = world.States[i];
            s.Stability = rng.NextSingle();
            s.GovernmentApproval = rng.NextSingle();
            s.PoliticalDivergence = rng.NextSingle();
            s.Radicalism = rng.NextSingle();
            s.StandardOfLiving = rng.NextSingle();
            s.WarDamage = (i % 5) switch
            {
                0 => .1f, 1 => MathF.BitIncrement(.1f),
                2 => MathF.BitDecrement(.1f), _ => rng.NextSingle()
            };
            s.LivelihoodStress = .3f * rng.NextSingle();
            s.EmploymentTarget = .65f + .35f * rng.NextSingle();
            s.Literacy = rng.NextSingle();
        }
    }

    private static Campaign Network()
    {
        var world = new Campaign(4055);
        DomesticCrisesTests.Day(world, 8);
        world.Defines.BrainDrainMaxIntakeWeeklyShare = .002f;
        for (int id = 0; id < 640; id++)
        {
            var n = world.AddNation(Country(id));
            var state = Region(n);
            world.States.Add(state);
            if (id > 2 && id % 17 == 0) n.Modifiers.Add(new ActiveModifier { Id = "strict_border_controls" });
            if (id > 2 && id % 13 == 0) n.Modifiers.Add(new ActiveModifier { Id = "talent_retention" });
            if (id > 2 && id % 19 == 0) n.Modifiers.Add(new ActiveModifier { Id = "open_migration_doors" });
        }
        world.Nations[0].TradePartners[1] = 8f;
        world.Nations[1].TradePartners[2] = 8f;
        for (int id = 150; id < 640; id++)
        {
            world.Nations[id].TradePartners[2] = 1.75f;
            var pair = new DiplomaticRelation
            {
                A = 2, B = id, EmbargoByA = id % 7 == 0, EmbargoByB = id % 5 == 0,
                Opinion = id % 2 == 0 ? 15f : MathF.BitIncrement(15f),
                Stance = id % 3 == 0 ? DiplomaticStance.Rival : DiplomaticStance.Neutral
            };
            var table = id % 4 == 0 ? world.DormantRelations : world.Relations;
            table.Add(((long)2 << 32) | (uint)id, pair);
        }
        world.Wars.Add(new StrategicWar { Id = 0, AttackerId = 40, DefenderId = 555 });
        world.Population.BindAndImportFromStates(world.States);
        world.States[234].PopulationGroups[0].Religion = "state_atheism";
        return world;
    }

    private static Nation Country(int id)
    {
        bool high = id is >= 1 and <= 128;
        return new Nation
        {
            Tag = "A" + id, Name = "Actor " + id, MapIndex = id + 20, CapitalStateMapIndex = id + 1,
            Population = high ? 10_000_000 : 1_000_000, Continent = id % 2 == 0 ? "Été" : "été",
            Productivity = high ? 1.08f : .89f, Literacy = .84f, Stability = high ? .85f : .25f,
            StandardOfLiving = id switch { 0 => .1f, 1 => .68f, 2 => .96f, _ => high ? .75f : .3f },
            DeclaredCulture = id % 3 == 0 ? "home" : "other",
            DeclaredReligion = id % 2 == 0 ? "atheism" : "state_atheism",
            Inflation = id % 10 == 0 ? .13f : .12f,
            GovernmentFocus = id % 11 == 0 ? GovernmentFocus.SocialCohesion : GovernmentFocus.Balanced
        };
    }

    private static ScenarioState Region(Nation n)
    {
        int id = n.Id;
        bool poor = id <= 1 || id > 128;
        var state = new ScenarioState
        {
            Name = "Region " + id, Id = "R" + id, MapIndex = id + 1, NationMapIndex = n.MapIndex,
            NationId = n.Tag, Population = n.Population, StandardOfLiving = n.StandardOfLiving, Literacy = .68f,
            Stability = poor ? .25f : .8f, EmploymentTarget = poor ? .5f : .92f,
            WarDamage = poor ? .7f : 0f, LivelihoodStress = poor ? .6f : 0f,
            PoliticalDivergence = id % 2 == 0 ? .45f : .44f, GovernmentApproval = .35f,
            Radicalism = id % 3 == 0 ? .3f : .5f
        };
        state.Buildings[BuildingKind.University] = id % 5;
        state.Buildings[BuildingKind.ResearchLab] = id % 3;
        state.PopulationGroups.Add(new PopulationGroup { Culture = "Home", Religion = "atheism", Size = n.Population / 4 });
        state.PopulationGroups.Add(new PopulationGroup { Culture = "other", Religion = "none", Size = n.Population * 3 / 4 });
        return state;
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
