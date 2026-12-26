// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class NativeWarDisplacementTests
{
    private static readonly FieldInfo Unbounded = typeof(Campaign).GetField("_unboundedStep",
        BindingFlags.NonPublic | BindingFlags.Static);

    [TestSuite("--native-war-displacement-only", IncludeInDefaultRun = false,
        Description = "Ordered refugee and return flows, repaired regions, exact resident bytes and fallback.")]
    public static void Run()
    {
        bool enabled = NativeKernelsLoader.EnableWarDisplacement;
        bool missing = NativeKernelsLoader.SimulateUnavailableForTests;
        bool unbounded = (bool)Unbounded.GetValue(null);
        var overdue = Campaign.StageOverdueOverride;
        try
        {
            NativeKernelsLoader.EnableWarDisplacement = true;
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            bool available = NativeWarDisplacement.Available(out _);
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                Check(available, NativeKernelsLoader.Diagnostic);

            Campaign.StageOverdueOverride = () => true;
            var expected = Exercise(false, false, false);
            var whole = Exercise(true, false, available);
            var sliced = Exercise(true, true, available);
            Check(expected.AsSpan().SequenceEqual(whole), "world flow or population bytes differ");
            Check(expected.AsSpan().SequenceEqual(sliced), "sliced flow or population bytes differ");
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Check(expected.AsSpan().SequenceEqual(Exercise(true, false, false)), "unavailable loaded DLL");
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            Aliases();
            Interleaved();
            if (available) MixedWindow();
            Capacity();
            Console.WriteLine($"PASS war displacement native={available}, slices, accounting, exact bytes. " +
                NativeKernelsLoader.Diagnostic);
        }
        finally
        {
            NativeKernelsLoader.EnableWarDisplacement = enabled;
            NativeKernelsLoader.SimulateUnavailableForTests = missing;
            Unbounded.SetValue(null, unbounded);
            Campaign.StageOverdueOverride = overdue;
        }
    }

    private static void Check(bool test, string message)
    {
        if (!test) throw new Exception("war displacement: " + message);
    }

    private static void Day(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(c, day * 24L);

    private const int RegionsPerCountry = 6;
    private static readonly string[] Peoples = { "Été", "été", "Край", "朝" };

    private static Campaign World(bool closed = true)
    {
        var c = new Campaign(20261227);
        Day(c, 140);
        c.Defines.WarDamageFleePerWeek = .004f;
        c.Defines.WarDamageReturnPerWeek = .13f;
        c.Defines.WarDamageRefugeesStayHome = .63f;
        c.Defines.WarDamageAiRebuildAbove = .15f;
        for (int id = 0; id < 40; id++)
        {
            var n = c.AddNation(new Nation
            {
                Tag = "D" + id.ToString("D2"), MapIndex = id + 20, Population = 20_000,
                Treasury = 100f, Gdp = 10f, Stability = .7f
            });
            for (int j = 0; j < RegionsPerCountry; j++) c.States.Add(Region(n, j, c.ElapsedDays));
        }
        AttachBorders(c);
        if (closed)
        {
            var war = new StrategicWar { Id = 0, AttackerId = 2, DefenderId = 3 };
            war.AttackerAllies.Add(4);
            c.Wars.Add(war);
        }
        c.Population.BindAndImportFromStates(c.States);
        for (int i = 0; i < c.States.Count; i++) Edit(c, i);
        return c;
    }

    private static ScenarioState Region(Nation owner, int position, int day)
    {
        int map = owner.Id * RegionsPerCountry + position + 1;
        var state = new ScenarioState
        {
            Id = "reg" + map, MapIndex = map, NationMapIndex = owner.MapIndex, NationId = owner.Tag,
            StandardOfLiving = .83f, DisplacedOwner = position == 2 ? 999 : owner.MapIndex,
            WarDamage = position switch { 0 => .80f, 1 => .07f, 3 => .4f, 4 => .95f, _ => 0f },
            RebuildingUntilDay = position == 3 ? 230 : -1,
            LastFoughtDay = position == 4 && owner.Id % 2 == 1 ? day : -1000
        };
        if (position is 1 or 2 or 5) state.Displaced["Край"] = 825;
        if (position is 1 or 2)
        {
            state.Displaced["été"] = 460;
            state.Displaced["Été"] = 180;
            state.Displaced["absent"] = 1;
        }
        if (position != 5 || owner.Id % 3 != 0) Populate(state, owner.Id, position);
        return state;
    }

    private static void Populate(ScenarioState state, int id, int position)
    {
        for (int gi = 0; gi < 12; gi++)
        {
            int kind = gi == 1 ? 0 : gi;
            long size = gi == 0 ? 0 : 360 + (gi * 41 + id * 17 + position * 7) % 450;
            state.Population += size;
            state.PopulationGroups.Add(new PopulationGroup
            {
                Class = (SocialClass)(kind % 3), Sector = (Sector)(kind % 4),
                Culture = Peoples[kind % 4], Religion = "r" + kind % 2, Profession = "job" + kind,
                Size = size, Wealth = state.MapIndex / 2f, Employment = gi / 15f,
                Radicalism = gi / 12f, StandardOfLiving = position / 9f
            });
        }
    }

    private static void AttachBorders(Campaign c)
    {
        const int cell = 4;
        int width = c.Nations.Count * cell, height = RegionsPerCountry * cell;
        var states = new ushort[width * height];
        var owners = new ushort[width * height];
        for (int i = 0; i < states.Length; i++)
        {
            int id = i % width / cell, region = i / width / cell;
            var state = c.States[id * RegionsPerCountry + region];
            states[i] = (ushort)state.MapIndex;
            owners[i] = (ushort)state.NationMapIndex;
        }
        c.AttachProvinceTopology(ProvinceTopology.Build(states, owners, width, height, _ => false));
    }

    private static void Edit(Campaign c, int i)
    {
        var pop = c.Population;
        var state = c.States[i];
        if (state.PopulationGroupCount == 0) return;
        if (i % 3 == 0)
        {
            pop.Size[pop.StateOffsets[i] + 1] += 5;
            state.Population += 5;
            pop.MarkStateModifiedBySoa(i);
        }
        else if (i % 3 == 1)
        {
            state.PopulationGroups.Add(new PopulationGroup
                { Culture = "new", Religion = "Δ", Profession = "edited", Size = 9999, Employment = -0f });
            state.Population += 9999;
        }
        else
        {
            var oldHandle = state.PopulationGroups[1];
            pop.FlushExposedState(i, state);
            oldHandle.Size += 7;
            state.Population += 7;
        }
    }

    private static byte[] Exercise(bool enabled, bool sliced, bool expectedNative)
    {
        NativeKernelsLoader.EnableWarDisplacement = enabled;
        Unbounded.SetValue(null, !sliced);
        var c = World();
        long people = c.States.Sum(s => s.Population);
        long waiting = c.States.Sum(WarDamage.DisplacedTotal);
        var retained = c.States[1].ReadRawListUnchecked()[0];
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        for (int i = 0; i < 6; i++)
        {
            Day(c, 140 + i * 7);
            WarDamage.Week(c);
            Check(c.States.Sum(s => s.Population) == people, "lost residents in flight");
            Check(ReferenceEquals(retained, c.States[1].ReadRawListUnchecked()[0]), "replaced an existing resident");
            Capture(c, writer);
        }
        Check(c.States.Sum(WarDamage.DisplacedTotal) != waiting, "ledger did not change");
        Check(c.States.Any(s => s.RebuildingUntilDay > 230) && c.Nations.Any(n => n.LedgerWeek is not null),
            "no country paid for rebuilding");
        Check((WarDamage.NativeDisplacementReviews(c) != 0) == expectedNative,
            "unexpected execution path in " + (sliced ? "bounded" : "whole") + " review");
        return output.ToArray();
    }

    private static void Capture(Campaign c, BinaryWriter writer)
    {
        writer.Write(c.Random.State);
        writer.Write(c.StrategicRevision);
        writer.Write(c.MovementPeople.DirtyMaxWord);
        foreach (ulong word in c.MovementPeople.DirtyStateWords) writer.Write(word);
        foreach (var n in c.Nations)
        {
            writer.Write(n.Treasury);
            writer.Write(n.LedgerWeek?.Length ?? 0);
            if (n.LedgerWeek is null) continue;
            foreach (float flow in n.LedgerWeek) writer.Write(flow);
        }
        for (int i = 0; i < c.States.Count; i++) CaptureRegion(c, i, writer);
        c.Population.FlushExposedStates(c.States);
        SavePopulationTable.Write(writer, c.Population);
    }

    private static void CaptureRegion(Campaign c, int i, BinaryWriter writer)
    {
        var pop = c.Population;
        var s = c.States[i];
        writer.Write(s.Population);
        writer.Write(s.WarDamage);
        writer.Write(s.StandardOfLiving);
        writer.Write(s.RebuildingUntilDay);
        writer.Write(s.DisplacedOwner);
        writer.Write(s.Displaced.Count);
        foreach (var (culture, count) in s.Displaced) { writer.Write(culture); writer.Write(count); }
        writer.Write(pop.IsStateExposed(i));
        bool stale = s.HasDetachedOrStaleGroups(pop.GetStateRevision(i));
        writer.Write(stale);
        long total = 0;
        if (stale)
        {
            int offset = pop.StateOffsets[i];
            for (int j = 0; j < pop.StateLengths[i]; j++) total += pop.Size[offset + j];
        }
        else
        {
            foreach (var g in s.ReadRawListUnchecked()) total += g.Size;
        }
        Check(total == s.Population, "region and resident sizes disagree");
    }

    // Large fan-outs force the event log to grow, or require new resident
    // slots in every destination. No attempted prefix may reach the world.
    private static byte[] FanOut(int count, bool distinct, bool native)
    {
        Unbounded.SetValue(null, true);
        NativeKernelsLoader.EnableWarDisplacement = native;
        var c = new Campaign(157);
        Day(c, 21);
        var owner = c.AddNation(new Nation { Tag = "FAN", MapIndex = 12, Population = count * 2_000_000L });
        c.Defines.WarDamageFleePerWeek = .25f;
        c.Defines.WarDamageRefugeesStayHome = 1;
        for (int i = 0; i < count * 2; i++)
        {
            var state = new ScenarioState
            {
                Id = "fan_" + i, MapIndex = i + 1, NationMapIndex = owner.MapIndex,
                Population = 1_000_000, WarDamage = i < count ? 1f : 0f
            };
            state.PopulationGroups.Add(new PopulationGroup { Culture = distinct ? "people" + i : "same", Size = state.Population });
            c.States.Add(state);
        }
        c.Population.BindAndImportFromStates(c.States);
        WarDamage.Week(c);
        Check(c.States.Sum(s => s.Population) == count * 2_000_000L &&
              c.States.Sum(WarDamage.DisplacedTotal) == count * 250_000L, "fan-out changed population or claims");
        if (native && Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
            Check(WarDamage.NativeDisplacementReviews(c) == (count == 32 ? 1 : 0), "unexpected capacity fallback");
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        Capture(c, writer);
        return output.ToArray();
    }

    private static void Capacity()
    {
        foreach (var (count, distinct) in new[] { (8, true), (32, false), (32, true), (96, true) })
        {
            var expected = FanOut(count, distinct, false);
            var actual = FanOut(count, distinct, true);
            Check(expected.AsSpan().SequenceEqual(actual), "capacity retry changed a resident or ledger");
        }
    }

    private static void Aliases()
    {
        Unbounded.SetValue(null, true);
        NativeKernelsLoader.EnableWarDisplacement = true;
        var c = World();
        var shared = c.States[0].PopulationGroups[0];
        c.States[1].PopulationGroups[0] = shared;
        WarDamage.Week(c);
        Check(WarDamage.NativeDisplacementReviews(c) == 0 &&
            ReferenceEquals(shared, c.States[1].PopulationGroups[0]), "shared group must retain managed semantics");
    }

    private static void Interleaved()
    {
        NativeKernelsLoader.EnableWarDisplacement = true;
        Unbounded.SetValue(null, false);
        var expected = World();
        var a = World();
        var b = World(false);
        WarDamage.Week(expected);
        using var iter = WarDamage.WeekStages(a).GetEnumerator();
        Check(iter.MoveNext(), "bounded review should pause");
        WarDamage.Week(b);
        while (iter.MoveNext()) { }
        using var left = new MemoryStream();
        using var right = new MemoryStream();
        using var w1 = new BinaryWriter(left);
        using var w2 = new BinaryWriter(right);
        Capture(expected, w1);
        Capture(a, w2);
        Check(left.ToArray().AsSpan().SequenceEqual(right.ToArray()), "another world opened a closed border");
    }

    private static void MixedWindow()
    {
        Unbounded.SetValue(null, false);
        var control = World();
        var mixed = World();
        NativeKernelsLoader.EnableWarDisplacement = false;
        WarDamage.Week(control);
        NativeKernelsLoader.EnableWarDisplacement = true;
        using var iter = WarDamage.WeekStages(mixed).GetEnumerator();
        Check(iter.MoveNext() && WarDamage.NativeDisplacementReviews(mixed) == 1, "first window did not finish");
        NativeKernelsLoader.SimulateUnavailableForTests = true;
        try { while (iter.MoveNext()) { } }
        finally { NativeKernelsLoader.SimulateUnavailableForTests = false; }
        Check(WarDamage.NativeDisplacementReviews(mixed) == 1, "continued using an unavailable library");
        using var left = new MemoryStream();
        using var right = new MemoryStream();
        using var w1 = new BinaryWriter(left);
        using var w2 = new BinaryWriter(right);
        Capture(control, w1);
        Capture(mixed, w2);
        Check(left.ToArray().AsSpan().SequenceEqual(right.ToArray()), "fallback lost or repeated a prior transfer");
    }
}
