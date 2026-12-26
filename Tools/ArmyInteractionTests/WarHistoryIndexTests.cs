using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;

static class WarHistoryIndexTests
{
    static void Check(bool success, string label)
    {
        if (!success) throw new Exception("FAIL war history: " + label);
        Console.WriteLine("PASS war history: " + label);
    }

    static StrategicWar Record(int id, bool ended = false) =>
        new() { Id = id, AttackerId = 0, DefenderId = 1, Ended = ended };

    static void Verify(Campaign c, string label, params int[] keys)
    {
        var correct = true;
        foreach (var key in keys)
        {
            var wanted = c.Wars.FirstOrDefault(w => w?.Id == key);
            if (!ReferenceEquals(Warfare.WarById(c, key), wanted)) correct = false;
        }
        Check(correct && c.ActiveWars.SequenceEqual(c.Wars.Where(w => w is { Ended: false })), label);
    }

    [TestSuite("--war-history-index-only", Phase = ArmySuitePhase.PreCampaign)]
    public static void Run()
    {
        var c = new Campaign(2054);
        Verify(c, "empty history", -1, 0, 1);
        c.Wars.AddRange([Record(0, true), Record(1), Record(2), Record(3)]);
        Verify(c, "an ended record is still addressable", -1, 0, 1, 2, 3, 4);
        c.Wars[1].Ended = true;
        Verify(c, "direct closure refreshes the active list", 0, 1, 2);
        c.Wars[3].Ended = true;
        Verify(c, "closing the tail retains its history", 3);
        c.Wars[3].Ended = false;
        Verify(c, "reopening the tail restores it", 3);
        var first = c.Wars[0];
        var last = c.Wars[^1];
        c.Wars.Clear();
        c.Wars.AddRange([first, Record(1), Record(2), last]);
        Verify(c, "a reset that retains both endpoints and the length replaces the interior", 0, 1, 2, 3);
        c.Wars[2] = Record(2, true);
        Verify(c, "replacing a middle record at the same id updates both views", 2);
        c.Wars[1] = Record(41);
        Verify(c, "a same-length replacement with a new id invalidates positional access", 1, 41);
        c.Wars[1] = Record(42, true);
        Verify(c, "a legacy sparse id may be replaced at the same length", 41, 42);
        c.Wars.RemoveAt(2);
        c.Wars.Insert(2, Record(42));
        Verify(c, "the first record wins even if a duplicate is active", 0, 2, 42);
        c.Wars[2].Id = -7;
        c.MarkWarsChanged();
        Verify(c, "an explicit revision refreshes an in-place id edit", -7, 42);
        c.Wars.RemoveAt(0);
        Verify(c, "a deletion leaves holes in old saves", 0, 42, -7, 3);
        c.Wars.Add(null);
        c.Wars.Add(Record(int.MaxValue));
        Verify(c, "null entries, large ids and negative ids use the legacy lookup", -7, 42, int.MaxValue, 0);
        c.Wars.Clear();
        for (var i = 0; i < 2048; i++) c.Wars.Add(Record(i, i % 127 != 0));
        c.MarkWarsChanged();
        Verify(c, "a full reset can return to positional ids", 0, 127, 2047, 2048, int.MaxValue);
        var other = new Campaign(2054);
        other.Wars.AddRange([Record(0), Record(1)]);
        Check(!ReferenceEquals(Warfare.WarById(other, 1), Warfare.WarById(c, 1)), "same ids in separate campaigns are independent");
        c.MarkWarsChanged();
        _ = c.ActiveWars;
        var before = GC.GetAllocatedBytesForCurrentThread();
        var found = Warfare.WarById(c, 2001);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(ReferenceEquals(found, c.Wars[2001]) && allocated == 0,
            $"first lookup after an active snapshot allocates {allocated} bytes");
        c.MarkWarsChanged();
        Parallel.For(0, 4096, new ParallelOptions { MaxDegreeOfParallelism = 2 }, i =>
        {
            if (!ReferenceEquals(Warfare.WarById(c, i % 2048), c.Wars[i % 2048]))
                throw new Exception("parallel read returned a different war");
        });
        Check(c.ActiveWars.Count == 17, "two readers see the same active snapshot");

        var legacy = AdvanceTargetTests.Fixture();
        legacy.ConfigureSinglePlayer(0);
        legacy.Wars.Add(Record(40_001, true));
        legacy.MarkWarsChanged();
        var saved = SaveSystem.ExportNetworkSnapshot(legacy, "war-history");
        var result = SaveSystem.ImportNetworkSnapshot(saved, "war-history");
        Check(result.Success, "the fixture produced a loadable campaign snapshot " + result.Warning);
        var restored = result.Campaign;
        Check(Warfare.WarById(restored, 40_001) is { Ended: true } &&
            Warfare.WarById(restored, 884) is { Ended: false } && Warfare.WarById(restored, 0) is null,
            "sparse live and historical ids survive the save codec");
    }
}
