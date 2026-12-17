using System;
using System.Collections.Generic;
using DealOrForce.Simulation;

internal static class StampSetGrowthTests
{
    [TestSuite("--stamp-growth-only", Order = 3296, IncludeInDefaultRun = false,
        Description = "A cold worker and one with preallocated stamps retain exactly the same members.")]
    public static void Run()
    {
        var cold = new GenerationalStampSet();
        var warm = new GenerationalStampSet();
        warm.EnsureCapacity(5000);
        var expected = new HashSet<int>();
        var ids = new[] { 26, 33, 225, 26, 70, 650, 2001, 2001, 0, 1, 4000, 33 };
        for (var pass = 0; pass < 3; pass++)
        {
            cold.Clear();
            warm.Clear();
            expected.Clear();
            foreach (var id in ids)
                if (cold.Contains(id) || warm.Contains(id)) throw new Exception("Stale stamp after clear.");
            foreach (var id in ids)
            {
                var added = expected.Add(id);
                if (cold.Add(id) != added || warm.Add(id) != added)
                    throw new Exception($"Duplicate mismatch at {id}.");
                foreach (var known in expected)
                    if (!cold.Contains(known) || !warm.Contains(known))
                        throw new Exception($"Adding {id} dropped {known} from the pass.");
            }
            cold.EnsureCapacity(9000 + pass);
            foreach (var id in ids)
                if (!cold.Contains(id)) throw new Exception("Reserving capacity dropped an entry.");
            if (cold.Add(-1) || cold.Contains(-1)) throw new Exception("Negative keys must be ignored.");
            Console.WriteLine($"PASS stamp growth and clear, pass {pass + 1}");
        }
    }
}
