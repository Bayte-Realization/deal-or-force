using System;
using System.Runtime.InteropServices;
using DealOrForce.Simulation;

static class PopulationCompactionTests
{
    [TestSuite("--population-compaction-only", IncludeInDefaultRun = true,
        Description = "Stable population compaction, tail relocation and steady-state column reuse.")]
    public static void Run()
    {
        var store = new PopulationSoA();
        store.BindAndImportFromStates(new[]
        {
            new ScenarioState { MapIndex = 41 }, new ScenarioState { MapIndex = 7 },
            new ScenarioState { MapIndex = 13 }, new ScenarioState { MapIndex = 1 }
        });
        // A state relocated to the tail can precede its old neighbours in the packed result.
        // The empty state between them must receive the same cursor as its next neighbour.
        store.ReplaceStateSliceFromRows(2, Rows(700, 500));
        store.ReplaceStateSliceFromRows(0, Rows(300, 10));
        store.ReplaceStateSliceFromRows(3, Rows(16, 2000));
        var expected = store.CloneCompactDataOnly();
        var revision = store.GlobalRevision;
        store.Compact();
        Check(store.GlobalRevision == revision && store.LiveCount == 1016 &&
              store.Size.Length == store.LiveCount && SameData(store, expected), "all ten columns match the snapshot");
        for (var i = 0; i < store.StateCount; i++)
        {
            store.TryGetStateSlice(i, out var off, out var count);
            expected.TryGetStateSlice(i, out var expectedOff, out var expectedCount);
            Check(off == expectedOff && count == expectedCount && store.GetStateCapacity(i) == count,
                $"dense offsets and counts for slot {i}");
        }

        var index = GrowFirst(store);
        Check(index == 300 && store.Count == 1017 && store.Size[index] == 9999 &&
              store.StateMapIndex[index] == 41 && store.StateMapIndex[index + 1] == 13,
              "append returns the new index after automatic compaction");
        store.UpdateStateSliceCountAfterInPlaceEdit(0, 300);
        store.Compact();
        var backing = store.RawSize;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var pass = 0; pass < 64; pass++)
        {
            GrowFirst(store);
            store.UpdateStateSliceCountAfterInPlaceEdit(0, 300);
            store.Compact();
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(ReferenceEquals(backing, store.RawSize) && SameData(store, expected),
            "repeated compactions reuse capacity without changing any row");
        Console.WriteLine($"INFO population compaction: 64 growth/shrink cycles, {allocated} allocated bytes");
        for (var slot = 0; slot < store.StateCount; slot++)
            store.UpdateStateSliceCountAfterInPlaceEdit(slot, 0);
        store.Compact();
        Check(store.Count == 0 && store.LiveCount == 0 && store.Size.IsEmpty, "empty store releases all live slices");
        CheckGroupWrites();
        CheckWorldCounts();
        CheckCultureIds();
    }

    private static void CheckCultureIds()
    {
        var store = new PopulationSoA();
        store.SetStringTables(new[] { "", "A", "a", "A" }, new[] { "" }, new[] { "" });
        var snapshot = store.CaptureCultureIds();
        Check(snapshot["A"] == 1 && snapshot["a"] == 2 && ReferenceEquals(snapshot, store.CaptureCultureIds()),
            "assimilation reuses the first ordinal ID for each spelling");
        var added = store.InternCulture("B");
        var next = store.CaptureCultureIds();
        Check(added == 4 && !snapshot.ContainsKey("B") && next["B"] == added,
            "adding a culture leaves the active workers' snapshot intact");
        store.SetStringTables(new[] { "", "B", "a", "A" }, new[] { "" }, new[] { "" });
        Check(store.CaptureCultureIds()["B"] == 1 && next["B"] == 4,
            "reloading an equal-sized index refreshes IDs without mutating earlier snapshots");
    }

    private static void CheckWorldCounts()
    {
        var states = new[] { new ScenarioState { MapIndex = 41 }, new ScenarioState { MapIndex = 7 },
            new ScenarioState { MapIndex = 13 }, new ScenarioState { MapIndex = 1 } };
        var store = new PopulationSoA();
        store.BindAndImportFromStates(states);
        store.SetStringTables(new[] { "", "A", "a", "C" }, new[] { "" }, new[] { "" });
        static PopulationSoA.PendingSoaRow Row(ushort id, long size) => new() { CultureId = id, Size = size };
        store.ReplaceStateSliceFromRows(3, new[] { Row(1, 50), Row(3, 100), Row(1, -1) });
        store.ReplaceStateSliceFromRows(0, new[] { Row(1, 1), Row(3, 100) });
        store.ReplaceStateSliceFromRows(2, new[] { Row(2, 50), Row(8, 3) });
        var shield = new PopulationFolding.Shield();
        PopulationFolding.CountWorld(store, states, shield);
        Check(shield.World.Count == 3 && shield.World["a"].People == 101 && shield.World["a"].Anchor == 13 &&
              shield.World["C"].Anchor == 41 && shield.World[""].People == 3,
              "culture aliases, ties, unknown IDs, empty and relocated states preserve logical order");
        var managed = new PopulationFolding.CultureCount[4];
        var order = new ushort[4];
        var count = PopulationFolding.CountManaged(store, managed, order);
        Check(count == 4 && order.AsSpan().SequenceEqual(new ushort[] { 1, 3, 2, 0 }),
              "culture order follows the first live positive row");
    }

    private static void CheckGroupWrites()
    {
        var state = new ScenarioState { MapIndex = 41 };
        state.PopulationGroups.Add(new PopulationGroup { Culture = "A", Religion = "R", Profession = "P", Size = 34 });
        var store = new PopulationSoA();
        store.BindAndImportFromStates(new[] { state });
        var groups = state.PopulationGroups;
        groups[0].Size++;
        Check(store.FlushExposedState(0, state) && store.Size[0] == 35 && store.CultureId[0] == 1 &&
              store.ReligionId[0] == 1 && store.ProfessionId[0] == 1, "numeric edits preserve identity");
        groups = state.PopulationGroups;
        groups.Insert(0, new PopulationGroup { Culture = "B", Religion = "", Profession = "Q", Size = 21 });
        groups[1].Religion = "S";
        Check(store.FlushExposedState(0, state), "growing a list relocates its rows");
        store.Compact();
        Check(store.CultureId[0] == 2 && store.ReligionId[0] == 0 && store.ProfessionId[0] == 2 &&
              store.CultureId[1] == 1 && store.ReligionId[1] == 2 && store.ProfessionId[1] == 1 &&
              store.GetCulture(2) == "B" && store.GetReligion(2) == "S" && store.GetProfession(2) == "Q",
              "insertion and changed fields follow the original intern order");
        store.SetStringTables(new[] { "", "A", "B", "B" }, new[] { "", "R", "S" }, new[] { "", "P", "Q" });
        store.CultureId[0] = 3;
        state.PopulationGroups[0].Size++;
        Check(store.FlushExposedState(0, state) && store.CultureId[0] == 2,
              "duplicate string-table entries resolve to the first ID on rewrite");
    }

    private static int GrowFirst(PopulationSoA s) => s.AppendRowToState(0, 1, 2, 3, 0, 9999, .8f, .9f, .7f, .2f);

    private static PopulationSoA.PendingSoaRow[] Rows(int count, int start)
    {
        var rows = new PopulationSoA.PendingSoaRow[count];
        for (var i = 0; i < count; i++)
        {
            int n = i + start;
            rows[i] = new PopulationSoA.PendingSoaRow
            {
                CultureId = (ushort)n, ReligionId = (ushort)(n + 1), ProfessionId = (ushort)(n + 2),
                ClassAndSector = (byte)(n % 127), Size = 10000000000L + n, Employment = n * .001f,
                Wealth = n + .5f, StandardOfLiving = n * .02f, Radicalism = -n * .03f
            };
        }
        return rows;
    }

    private static bool SameData(PopulationSoA a, PopulationSoA b) =>
        Equal(a.StateMapIndex, b.StateMapIndex) && Equal(a.CultureId, b.CultureId) &&
        Equal(a.ReligionId, b.ReligionId) && Equal(a.ProfessionId, b.ProfessionId) &&
        Equal(a.ClassAndSector, b.ClassAndSector) && Equal(a.Size, b.Size) &&
        Equal(a.Employment, b.Employment) && Equal(a.Wealth, b.Wealth) &&
        Equal(a.StandardOfLiving, b.StandardOfLiving) && Equal(a.Radicalism, b.Radicalism);

    private static bool Equal<T>(Span<T> a, Span<T> b) where T : unmanaged =>
        MemoryMarshal.AsBytes(a).SequenceEqual(MemoryMarshal.AsBytes(b));

    private static void Check(bool ok, string description)
    {
        if (!ok) throw new Exception("FAIL population compaction: " + description);
        Console.WriteLine("PASS population compaction: " + description);
    }
}
