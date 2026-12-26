using System;
using System.Threading.Tasks;
using DealOrForce.Simulation;

internal static class StateLookupRefreshTests
{
    [TestSuite("--state-lookup-refresh-only", IncludeInDefaultRun = true, Order = 3421,
        Description = "A replacement state can reuse a map id, or replace it without changing the state count.")]
    public static void Run()
    {
        var world = new Campaign(81);
        ScenarioState Region(int id, int owner) => new()
        {
            Id = "reg" + id, Name = "Region " + id, MapIndex = id, NationMapIndex = owner
        };
        var dense = Region(9, 2);
        var sparse = Region(90001, 2);
        world.States.Add(dense);
        world.States.Add(sparse);
        world.InvalidateStateIndex();
        Check(world.StateByMapIndex(9) == dense && world.StateByMapIndex(90001) == sparse,
            "both slots start on the original records");
        var replacement = Region(9, 3);
        var changed = Region(90002, 4);
        world.States[0] = replacement;
        world.States[1] = changed;
        world.InvalidateStateIndex();
        Check(ReferenceEquals(world.StateByMapIndex(9), replacement), "a reused id returns the new region");
        Check(world.StateByMapIndex(90001) is null && world.StateByMapIndex(90002) == changed,
            "an old overflow id disappears on same-count replacement");
        replacement.MapIndex = 83;
        changed.MapIndex = 1;
        world.InvalidateStateIndex();
        Parallel.For(0, 64, _ =>
        {
            if (world.StateByMapIndex(9) is not null || world.StateByMapIndex(90002) is not null ||
                world.StateByMapIndex(83) != replacement || world.StateByMapIndex(1) != changed)
                throw new InvalidOperationException("stale region after id remap");
        });
        Check(world.StateByMapIndex(0) is null && world.StateByMapIndex(-1) is null,
            "parallel readers see the new ids and invalid ids are still empty");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("FAIL state lookup: " + label);
        Console.WriteLine("PASS state lookup: " + label);
    }
}
