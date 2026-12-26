// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class NativeDemographyLayoutTests
{
    [TestSuite("--native-demography-layout-only", IncludeInDefaultRun = false,
        Description = "Stable resident-column relocation, exposed edits, movement coverage and saved population bytes.")]
    public static void Run()
    {
        bool enabled = NativeKernelsLoader.EnablePopulationRelocate;
        bool coverage = NativeKernelsLoader.EnableDemographyProtection;
        bool missing = NativeKernelsLoader.SimulateUnavailableForTests;
        try
        {
            NativeKernelsLoader.EnablePopulationRelocate = NativeKernelsLoader.EnableDemographyProtection = true;
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            var world = World();
            var pop = world.Population;
            var original = Save(pop);
            var active = NativePopulationRelocate.TryMove(pop, pop.Count, pop.StateOffsets, pop.StateLengths);
            var indexed = NativeDemographyProtection.Available(world, out var address);
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                Check(active && indexed, NativeKernelsLoader.Diagnostic);
            Check(original.AsSpan().SequenceEqual(Save(pop)), "identity layout changed data");
            var invalid = pop.StateOffsets.ToArray();
            invalid[^1] = pop.Count;
            Check(!NativePopulationRelocate.TryMove(pop, pop.Count, invalid, pop.StateLengths), "bad late slice");
            Check(!NativePopulationRelocate.TryMove(pop, pop.Count,
                pop.StateMapIndex[..pop.StateCount], pop.StateLengths), "overlap with live columns");
            Check(original.AsSpan().SequenceEqual(Save(pop)), "rejected layout mutated population bytes");
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Check(!NativePopulationRelocate.TryMove(pop, pop.Count, pop.StateOffsets, pop.StateLengths) &&
                  !NativeDemographyProtection.Available(world, out _), "unavailable loaded library");
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            var control = Rebind(World(), false);
            var trial = Rebind(world, true);
            Check(control.SequenceEqual(trial), "binary population and revisions differ from managed rebind");
            Protection(world, indexed, address);
            Console.WriteLine($"PASS demographic layout native={active}, protection={indexed}, exact binary population");
        }
        finally
        {
            NativeKernelsLoader.EnablePopulationRelocate = enabled;
            NativeKernelsLoader.EnableDemographyProtection = coverage;
            NativeKernelsLoader.SimulateUnavailableForTests = missing;
        }
    }

    private static Campaign World()
    {
        var world = new Campaign(1901);
        var owner = world.AddNation(new Nation { Tag = "DMR", MapIndex = 51,
            Population = 1_000_000, DeclaredCulture = "New home" });
        for (int i = 0; i < 80; i++)
        {
            var state = new ScenarioState
            {
                Id = "reg" + i, MapIndex = i + 71, NationMapIndex = owner.MapIndex,
                NationId = owner.Tag, Population = 12_500
            };
            for (int j = 0; j < i % 17 + 10; j++)
            {
                int k = i * 27 + j;
                state.PopulationGroups.Add(new PopulationGroup
                {
                    Size = 30_000_000_000L + k,
                    Culture = j % 3 == 0 ? "Été" : "été",
                    Religion = "faith" + k % 5,
                    Profession = "job" + k % 13,
                    Employment = j == 0 ? -0.0f : k / 3107f,
                    Wealth = k / 11f, StandardOfLiving = k / 3009f,
                    Radicalism = k / 2791f,
                    Class = (SocialClass)(j % 3), Sector = (Sector)(j % 5)
                });
            }
            world.States.Add(state);
        }
        world.Population.BindAndImportFromStates(world.States);
        return world;
    }

    private static byte[] Save(PopulationSoA data)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        SavePopulationTable.Write(writer, data);
        return stream.ToArray();
    }

    private static byte[] Rebind(Campaign world, bool enabled)
    {
        NativeKernelsLoader.EnablePopulationRelocate = enabled;
        var pop = world.Population;
        var rows = world.States;
        var edited = rows[1];
        var list = edited.PopulationGroups;
        pop.FlushExposedStates(rows);
        list[0].Size = 9_876_543_210L;
        var detached = rows[3];
        int first = pop.StateOffsets[3];
        pop.Size[first] = 4_321;
        pop.MarkStateModifiedBySoa(3);
        var seed = rows[79];
        seed.PopulationGroups.Add(null);
        var imported = new ScenarioState { Id = "external", MapIndex = 800 };
        imported.PopulationGroups.Add(new PopulationGroup { Culture = "別", Size = 454, Wealth = 9 });
        var foreign = new PopulationSoA();
        foreign.BindAndImportFromStates(new[] { imported });
        foreign.Size[0] = 456;
        foreign.MarkStateModifiedBySoa(0);
        rows.RemoveAt(5);
        rows.Reverse();
        rows.Insert(13, imported);
        rows.Insert(7, new ScenarioState { Id = "empty", MapIndex = 999 });
        pop.EnsureBound(rows);
        Check(edited.PopulationGroups[0].Size == 9_876_543_210L && ReferenceEquals(list, edited.PopulationGroups),
            "stale exposure stamp hid a list edit");
        Check(detached.PopulationGroups[0].Size == 4_321 && seed.PopulationGroups.All(g => g is not null),
            "detached values and null filtering");
        Check(imported.PopulationGroups.Single().Culture == "別" && imported.PopulationGroups[0].Size == 456,
            "a different intern table");
        var prior = pop.RawSize;
        for (int pass = 0; pass < 13; pass++)
        {
            for (int i = pass % 3; i < rows.Count; i += 3) pop.MarkStateModifiedBySoa(i);
            rows.Insert(0, rows[^1]);
            rows.RemoveAt(rows.Count - 1);
            pop.BindAndImportFromStates(rows);
        }
        Check(ReferenceEquals(prior, pop.RawSize), "a pure reorder discarded growth capacity");
        Check(pop.Count == pop.LiveCount && pop.StateLengths.ToArray().Sum() == pop.Count, "dense population count");
        var bytes = Save(pop);
        using var reader = new BinaryReader(new MemoryStream(bytes));
        var read = SavePopulationTable.Read(reader);
        Check(bytes.AsSpan().SequenceEqual(Save(read)), "population table round trip");
        using var mix = new MemoryStream();
        using var writer = new BinaryWriter(mix);
        writer.Write(bytes);
        writer.Write(pop.GlobalRevision);
        for (int i = 0; i < rows.Count; i++)
        {
            writer.Write(pop.GetStateRevision(i));
            writer.Write(pop.StateOffsets[i]);
            writer.Write(pop.GetStateCapacity(i));
            writer.Write(pop.IsStateExposed(i));
        }
        return mix.ToArray();
    }

    private static void Protection(Campaign c, bool indexed, nint address)
    {
        if (indexed)
        {
            var first = new MovementDefinition();
            first.Peoples.Add("First");
            var second = new MovementDefinition();
            second.Peoples.Add("Second");
            var a = new MovementState { HeadquartersStateMapIndex = 42 };
            a.Support[42] = 1;
            a.Infiltrated[42] = .2f;
            a.Support[int.MaxValue] = 0f;
            var b = new MovementState { HeadquartersStateMapIndex = 42 };
            b.Infiltrated[-9] = .5f;
            var data = new NativeDemographyProtection();
            Check(data.Add(a, first.Peoples) && data.Add(b, second.Peoples) &&
                data.Add(c.Nations[0], new List<int> { 42, 42, int.MinValue }) &&
                data.Build(address, c.States.Count, 0), "coverage construction");
            first.Peoples.Clear();
            a.Support.Clear();
            Check(data.Covers(42, "first", false) && data.Covers(42, "second", false) &&
                data.Covers(-9, "Second", false) && data.Covers(int.MaxValue, "FIRST", false),
                "overlap, case aliases and sparse movement regions");
            Check(data.Covers(int.MinValue, "new home", true) && !data.Covers(42, "New home", false),
                "a homeland does not imply a movement");
            data.Reset();
            Check(data.Add(b, second.Peoples) && data.Build(address, c.States.Count, 0) &&
                !data.Covers(42, "first", true) && !data.Covers(int.MinValue, "new home", true),
                "no stale coverage");
        }
        var exile = new MovementState
        {
            Exile = true, Landless = true, Id = "exile_dm2", HeadquartersStateMapIndex = 74
        };
        exile.Peoples.Add("Community");
        exile.Support[75] = .25f;
        exile.Infiltrated[76] = .5f;
        c.AddNation(new Nation { Tag = "DM2", MapIndex = 952, Name = "Exile", Movement = exile });
        c.Fallen.Add(c.Nations[0].Id);
        c.Homelands[c.Nations[0].Id] = new List<int> { 72, 72 };
        var snapshot = PopulationFolding.Prepare(c);
        Check((snapshot.Coverage?.Ready == true) == indexed, "campaign index selection");
        Check(snapshot.HasMovement(74, "community") && snapshot.HasMovement(75, "COMMUNITY") &&
            snapshot.HasMovement(76, "Community"), "exile reach");
        Check(snapshot.Protected(72, "New home") && !snapshot.Protected(73, "New home"), "initial homeland");
        c.Homelands[c.Nations[0].Id] = new List<int> { 73 };
        exile.Peoples[0] = "Replacement";
        exile.Support.Clear();
        Check(snapshot.HasMovement(75, "Community") && !snapshot.HasMovement(74, "Replacement"),
            "an ongoing review keeps its original snapshot");
        DomesticCrisesTests.Day(c, c.ElapsedDays + 1);
        snapshot = PopulationFolding.Prepare(c);
        Check(!snapshot.Protected(72, "New home") && snapshot.Protected(73, "New home"), "updated homeland");
        Check(!snapshot.HasMovement(75, "Community") && !snapshot.HasMovement(75, "Replacement") &&
            snapshot.HasMovement(74, "Replacement"), "new exile people and footprint on the next day");
    }

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException("demography layout: " + reason);
    }
}
