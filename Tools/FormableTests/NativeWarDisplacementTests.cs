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

    private static Campaign World(bool closed = true)
    {
        var c = new Campaign(20261227);
        Day(c, 140);
        c.Defines.WarDamageFleePerWeek = .004f;
        c.Defines.WarDamageReturnPerWeek = .13f;
        c.Defines.WarDamageRefugeesStayHome = .63f;
        c.Defines.WarDamageAiRebuildAbove = .15f;
        var peoples = new[] { "Été", "été", "Край", "朝" };
        const int nations = 24, perNation = 6, cell = 4;
        const int width = nations * cell, height = perNation * cell;
        var states = new ushort[width * height];
        var owners = new ushort[width * height];
        for (int id = 0; id < nations; id++)
        {
            var n = c.AddNation(new Nation
            {
                Tag = "D" + id.ToString("D2"), MapIndex = id + 20, Population = 20_000,
                Treasury = 100f, Gdp = 10f, Stability = .7f
            });
            for (int j = 0; j < perNation; j++)
            {
                int map = id * perNation + j + 1;
                var r = new ScenarioState
                {
                    Id = "reg" + map, MapIndex = map, NationMapIndex = n.MapIndex, NationId = n.Tag,
                    StandardOfLiving = .83f, DisplacedOwner = j == 2 ? 999 : n.MapIndex,
                    WarDamage = j switch { 0 => .80f, 1 => .07f, 3 => .4f, 4 => .95f, _ => 0f },
                    RebuildingUntilDay = j == 3 ? 230 : -1,
                    LastFoughtDay = j == 4 && id % 2 == 1 ? c.ElapsedDays : -1000
                };
                if (j is 1 or 2 or 5)
                {
                    r.Displaced["Край"] = 825;
                    if (j != 5)
                    {
                        r.Displaced["été"] = 460;
                        r.Displaced["Été"] = 180;
                        r.Displaced["absent"] = 1;
                    }
                }
                for (int gi = 0; gi < 12 && !(j == 5 && id % 3 == 0); gi++)
                {
                    int kind = gi == 1 ? 0 : gi;
                    long size = gi == 0 ? 0 : 360 + (gi * 41 + id * 17 + j * 7) % 450;
                    r.Population += size;
                    r.PopulationGroups.Add(new PopulationGroup
                    {
                        Class = (SocialClass)(kind % 3), Sector = (Sector)(kind % 4),
                        Culture = peoples[kind % 4], Religion = "r" + kind % 2, Profession = "job" + kind,
                        Size = size, Wealth = map / 2f, Employment = gi / 15f,
                        Radicalism = gi / 12f, StandardOfLiving = j / 9f
                    });
                }
                c.States.Add(r);
                for (int y = j * cell; y < (j + 1) * cell; y++)
                    for (int x = id * cell; x < (id + 1) * cell; x++)
                    {
                        int pos = y * width + x;
                        states[pos] = (ushort)map;
                        owners[pos] = (ushort)n.MapIndex;
                    }
            }
        }
        c.AttachProvinceTopology(ProvinceTopology.Build(states, owners, width, height, _ => false));
        if (closed)
        {
            var war = new StrategicWar { Id = 0, AttackerId = 2, DefenderId = 3 };
            war.AttackerAllies.Add(4);
            c.Wars.Add(war);
        }
        var pop = c.Population;
        pop.BindAndImportFromStates(c.States);
        for (int i = 0; i < c.States.Count; i++)
        {
            var state = c.States[i];
            if (state.PopulationGroupCount == 0) continue;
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
        return c;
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
            if (n.LedgerWeek is not null)
                foreach (float flow in n.LedgerWeek) writer.Write(flow);
        }
        var pop = c.Population;
        for (int i = 0; i < c.States.Count; i++)
        {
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
            long groupTotal = 0;
            if (stale)
            {
                int offset = pop.StateOffsets[i];
                for (int j = 0; j < pop.StateLengths[i]; j++) groupTotal += pop.Size[offset + j];
            }
            else
            {
                foreach (var g in s.ReadRawListUnchecked()) groupTotal += g.Size;
            }
            Check(groupTotal == s.Population, "region and resident sizes disagree");
        }
        pop.FlushExposedStates(c.States);
        SavePopulationTable.Write(writer, pop);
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
