// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;
using Count = DealOrForce.Simulation.PopulationFolding.CultureCount;

internal static class DemographyCensusTests
{
    [TestSuite("--demography-census-only", IncludeInDefaultRun = false,
        Description = "Demography list synchronization, world and local counts. DOF_EXPECT_DEMOGRAPHY_CENSUS=1 or 0 enforces the backend.")]
    public static void Run()
    {
        bool active = NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapDemographyCensus);
        var expected = Environment.GetEnvironmentVariable("DOF_EXPECT_DEMOGRAPHY_CENSUS");
        Require(expected is not ("1" or "0") || active == (expected == "1"), "unexpected native capability");
        var original = MakeWorld();
        var batch = MakeWorld();
        var before = original.Population;
        var after = batch.Population;
        before.FlushExposedStates(original.States);
        after.FlushDemography(batch);
        Require(before.Count == after.Count && before.LiveCount == after.LiveCount &&
                before.GlobalRevision == after.GlobalRevision, "population totals and revision");
        Require(before.StateOffsets.SequenceEqual(after.StateOffsets) && before.StateLengths.SequenceEqual(after.StateLengths) &&
                before.StateMapIndex.SequenceEqual(after.StateMapIndex) && before.Size.SequenceEqual(after.Size) &&
                before.CultureId.SequenceEqual(after.CultureId) && before.ReligionId.SequenceEqual(after.ReligionId) &&
                before.ProfessionId.SequenceEqual(after.ProfessionId) && before.ClassAndSector.SequenceEqual(after.ClassAndSector) &&
                Bits(before.Employment, after.Employment) && Bits(before.Wealth, after.Wealth) &&
                Bits(before.StandardOfLiving, after.StandardOfLiving) && Bits(before.Radicalism, after.Radicalism),
            "relocated rows and exact indicators");
        Require(before.Cultures.SequenceEqual(after.Cultures) && before.Religions.SequenceEqual(after.Religions) &&
                before.Professions.SequenceEqual(after.Professions), "interning order");
        var census = new NativeDemographyCensus();
        census.Begin(after.StateCount);
        for (int i = 0; i < after.StateCount; i++)
        {
            Require(before.GetStateRevision(i) == after.GetStateRevision(i) && !after.IsStateExposed(i), "commit order");
            if (i % 7 != 0) census.Include(after, i);
        }
        var order = new ushort[after.Cultures.Count];
        var totals = new Count[order.Length];
        var actual = new PopulationFolding.Shield();
        int seen = PopulationFolding.CountManaged(before, totals, order);
        PopulationFolding.CountWorld(after, batch.States, actual, census);
        Require(census.Ready == active && order.AsSpan(0, seen).SequenceEqual(actual.Order.AsSpan(0, seen)),
            "global first encounter order or legacy fallback");
        foreach (int id in order.AsSpan(0, seen))
            Require((totals[id].People, totals[id].Largest, totals[id].Slot) ==
                (actual.Counts[id].People, actual.Counts[id].Largest, actual.Counts[id].Slot), "world population or anchor");
        var byName = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < after.StateCount; i++)
        {
            after.TryGetStateSlice(i, out int first, out int length);
            bool included = active && i % 7 != 0 && length >= 2;
            Require(census.Read(i, after, byName) == included, "unrequested district");
            if (!included) continue;
            var oracle = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            for (int j = first; j < first + length; j++)
            {
                if (before.Size[j] <= 0 || before.CultureId[j] == 0) continue;
                string culture = before.GetCulture(before.CultureId[j]);
                oracle[culture] = unchecked(oracle.GetValueOrDefault(culture) + before.Size[j]);
            }
            Require(oracle.SequenceEqual(byName), "case aliases, order and local totals");
        }
        after.MarkStateModifiedBySoa(1);
        Require(!census.Read(1, after, byName), "a changed region cannot reuse an earlier census");
        census.Reset();
        Require(!census.Read(2, after, byName), "a subsequent sweep must not reuse cached districts");
        var shared = new Count[order.Length];
        shared[0].People = 37;
        Require(!census.TryCount(after, shared, MemoryMarshal.Cast<Count, ushort>(shared.AsSpan()).Slice(0, order.Length),
            out _) && shared[0].People == 37, "overlapping outputs");
        Console.WriteLine($"PASS census native={active}, regions={after.StateCount}, groups={after.LiveCount}");
    }

    private static Campaign MakeWorld()
    {
        var c = new Campaign(931, new Defines { ParallelRegions = true });
        for (int i = 0; i < 384; i++)
        {
            var state = new ScenarioState { Id = $"r{i}", MapIndex = i + 1, Population = 70 };
            foreach (string name in new[] { "Север", "b", "СЕВЕР", "b", "", "C", "z" })
                state.PopulationGroups.Add(new PopulationGroup { Culture = name, Religion = "faith", Profession = "p", Size = 10 });
            c.States.Add(state);
        }
        c.Population.BindAndImportFromStates(c.States);
        for (int i = 0; i < c.States.Count; i++)
        {
            var list = c.States[i].PopulationGroups;
            switch (i % 8)
            {
                case 0: list.Add(new PopulationGroup { Culture = "new" + i, Size = 55 }); break;
                case 1: list[1].Size = i; list[4].Wealth = -0f; list[5].Employment = float.NaN; break;
                case 2: list.RemoveAt(2); break;
                case 3: list[2].Culture = "local" + i; list[2].Religion = "other" + i; break;
                case 4: list.Clear(); break;
                case 5: list[0] = null; break;
                case 6: list[3].Size = -1; list[0].Size = long.MaxValue; break;
            }
        }
        return c;
    }

    private static bool Bits(Span<float> a, Span<float> b) =>
        MemoryMarshal.AsBytes(a).SequenceEqual(MemoryMarshal.AsBytes(b));
    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Demography census: " + message);
    }
}
