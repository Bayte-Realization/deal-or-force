// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Runtime.InteropServices;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;
using Count = DealOrForce.Simulation.PopulationFolding.CultureCount;
using Row = DealOrForce.Simulation.PopulationSoA.PendingSoaRow;

static class CultureCountTests
{
    [TestSuite("--culture-count-only", IncludeInDefaultRun = false,
        Description = "Require native culture counting and verify totals, logical order, ties and invalid slices.")]
    public static void Run()
    {
        Require(NativeKernelsLoader.IsAvailable,
            $"native dof_kernels library unavailable. {NativeKernelsLoader.Diagnostic}");
        Console.WriteLine($"Testing native culture counting in {NativeKernelsLoader.LoadedPath}");

        CheckStore();
        // Gaps contain positive rows. The earlier logical slot wins despite its higher address.
        CheckReference("gaps and ties", 5, [6, 10, 1], [4, 0, 4],
            [4, 3, 1, 2, 0, 4, 2, 3, 8, 1], [999, 44, 13, 31, 8, 999, 31, 44, 7, 0]);
        CheckReference("signed limits", 4, [0, 5], [5, 5],
            [1, 1, 2, 3, 2, 1, 2, 2, 3, 65535],
            [long.MaxValue, 1, long.MinValue, -1, long.MaxValue, 5, long.MaxValue, 2, 0, 1]);
        CheckReference("no live groups", 3, [0, 1, 3], [0, 2, 0], [1, 2, 0], [99, -1, 0]);
        CheckLargeInputs();
        CheckInvalidInputs();
        Console.WriteLine("PASS native culture counts, order, overflow, slot relocation and rejected inputs");
    }

    private static void CheckStore()
    {
        var store = new PopulationSoA();
        store.BindAndImportFromStates(new[]
        {
            new ScenarioState { MapIndex = 41 }, new ScenarioState { MapIndex = 7 },
            new ScenarioState { MapIndex = 13 }, new ScenarioState { MapIndex = 1 }
        });
        store.SetStringTables(["", "A", "a", "C"], [""], [""]);
        static Row Group(ushort id, long size) => new() { CultureId = id, Size = size };
        store.ReplaceStateSliceFromRows(3, [Group(1, 50), Group(3, 100), Group(1, -1)]);
        store.ReplaceStateSliceFromRows(0, [Group(1, 1)]);
        store.ReplaceStateSliceFromRows(2, [Group(2, 50), Group(8, 3)]);
        store.ReplaceStateSliceFromRows(0, [Group(1, 1), Group(3, 100)]);
        CompareStore("relocated");
        store.Compact();
        CompareStore("compacted");

        void CompareStore(string name)
        {
            var offsets = new int[store.StateCount];
            var lengths = new int[store.StateCount];
            for (int i = 0; i < offsets.Length; i++)
                Require(store.TryGetStateSlice(i, out offsets[i], out lengths[i]), $"missing slot {i}");
            var expected = new Count[store.Cultures.Count];
            var order = new ushort[expected.Length];
            int seen = PopulationFolding.CountManaged(store, expected, order);
            Require(seen == 4 && order.AsSpan().SequenceEqual(new ushort[] { 1, 3, 2, 0 }) &&
                    expected[3].Slot == 0 && expected[3].People == 200 && expected[0].People == 3,
                $"{name} managed fixture changed");
            Compare(name, offsets, lengths, store.CultureId, store.Size, expected, order.AsSpan(0, seen));
        }
    }

    private static void CheckLargeInputs()
    {
        const int slots = 257, stride = 71;
        var offsets = Enumerable.Range(0, slots).Select(i => (slots - 1 - i) * stride).ToArray();
        var lengths = Enumerable.Range(0, slots).Select(i => i % 17 == 0 ? 0 : 65).ToArray();
        var ids = new ushort[slots * stride];
        var sizes = new long[ids.Length];
        for (int i = 0; i < ids.Length; i++)
        {
            ids[i] = (ushort)((i * 181 + 37) % 4099);
            sizes[i] = i % 13 == 0 ? -i : (long)(i % 251) * 1_000_000_000;
        }
        foreach (int capacity in new[] { 1, 63, 64, 65, 4096 })
            CheckReference($"sparse slots with {capacity} counters", capacity, offsets, lengths, ids, sizes);

        // Exercise both u16 endpoints and a result length which cannot fit in a u16.
        const int all = 1 << 16;
        CheckReference("all 65536 IDs", all, [0], [all],
            Enumerable.Range(0, all).Select(i => (ushort)(ushort.MaxValue - i)).ToArray(),
            Enumerable.Repeat(1L, all).ToArray());
    }

    private static void CheckReference(string name, int capacity, int[] offsets, int[] lengths,
        ushort[] ids, long[] sizes)
    {
        // GroupBy preserves first occurrence. MaxBy retains the first equal maximum.
        var groups = Enumerable.Range(0, offsets.Length)
            .SelectMany(slot => Enumerable.Range(offsets[slot], lengths[slot])
                .Select(i => (Slot: slot, Id: ids[i], Size: sizes[i])))
            .Where(row => row.Size > 0)
            .GroupBy(row => row.Id < capacity ? row.Id : (ushort)0);
        var expected = new Count[capacity];
        var order = new ushort[capacity];
        int seen = 0;
        foreach (var group in groups)
        {
            var max = group.MaxBy(row => row.Size);
            expected[group.Key] = new Count
            {
                People = group.Aggregate(0L, (sum, row) => unchecked(sum + row.Size)),
                Largest = max.Size, Slot = max.Slot
            };
            order[seen++] = group.Key;
        }
        Compare(name, offsets, lengths, ids, sizes, expected, order.AsSpan(0, seen));
    }

    private static void Compare(string name, int[] offsets, int[] lengths, ReadOnlySpan<ushort> ids,
        ReadOnlySpan<long> sizes, Count[] expected, ReadOnlySpan<ushort> expectedOrder)
    {
        var counts = new Count[expected.Length];
        var order = new ushort[expected.Length];
        MemoryMarshal.AsBytes(counts.AsSpan()).Fill(0xA5);
        Array.Fill(order, ushort.MaxValue);
        Require(NativeCultureCounts.TryCount(offsets, lengths, ids, sizes, counts, order, out int seen),
            $"{name} native count failed. {NativeKernelsLoader.Diagnostic}");
        Require(seen == expectedOrder.Length, $"{name} returned {seen} IDs, expected {expectedOrder.Length}");
        for (int i = 0; i < seen; i++)
            if (order[i] != expectedOrder[i])
                throw new InvalidOperationException($"{name} order[{i}] was {order[i]}, expected {expectedOrder[i]}");
        for (int i = 0; i < counts.Length; i++)
        {
            var a = counts[i];
            var b = expected[i];
            if (a.People != b.People || a.Largest != b.Largest || a.Slot != b.Slot)
                throw new InvalidOperationException($"{name} ID {i} returned ({a.People}, {a.Largest}, {a.Slot}), " +
                    $"expected ({b.People}, {b.Largest}, {b.Slot})");
        }
        Console.WriteLine($"PASS culture counts {name}, {seen} IDs");
    }

    private static void CheckInvalidInputs()
    {
        // A valid first slice catches implementations that start writing before checking the last slot.
        Reject("negative offset", [0, -1], [1, 2]);
        Reject("negative length", [0, 2], [1, -1]);
        Reject("offset underflow", [0, int.MinValue], [1, 0]);
        Reject("end overflow", [0, int.MaxValue], [1, 1]);
        Reject("length overflow", [0, 2], [1, int.MaxValue]);
        Reject("late overrun", [0, 2], [1, 2]);
        Reject("empty slice past end", [0, 4], [1, 0]);
        Reject("missing length", [0, 1], [1]);
        Reject("short sizes", [0], [3], sizeLength: 2);
        Reject("short order", [0], [3], orderLength: 2);

        static void Reject(string name, int[] offsets, int[] lengths, int sizeLength = 3, int orderLength = 3)
        {
            var counts = new Count[3];
            var order = new ushort[orderLength];
            MemoryMarshal.AsBytes(counts.AsSpan()).Fill(0xA5);
            Array.Fill(order, (ushort)0x55AA);
            var before = MemoryMarshal.AsBytes(counts.AsSpan()).ToArray();
            var previousOrder = order.ToArray();
            long[] sizes = [4, 5, 6];
            Require(!NativeCultureCounts.TryCount(offsets, lengths, [0, 1, 2], sizes.AsSpan(0, sizeLength),
                counts, order, out _), $"{name} was accepted");
            Require(MemoryMarshal.AsBytes(counts.AsSpan()).SequenceEqual(before) &&
                order.AsSpan().SequenceEqual(previousOrder), $"{name} changed output buffers");
        }
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("FAIL culture counts. " + detail);
    }
}
