using System;
using DealOrForce.Simulation;

internal static class MovementHomelandScanTests
{
    [TestSuite("--movement-homeland-scan-only", Order = 3301, IncludeInDefaultRun = false,
        Description = "A single support scan matches direct homeland checks for splits and repeated ids.")]
    public static void Run()
    {
        var world = new Campaign(20260830);
        for (int i = 0; i < 10; ++i)
            world.States.Add(new ScenarioState
            {
                Id = "reg" + i, Name = "Region " + i, MapIndex = i + 1,
                ParentMapIndex = i < 5 ? 0 : i - 4
            });
        var definition = new MovementDefinition();
        var scan = new MovementReach.HomelandScan();
        foreach (var homes in new[]
        {
            Array.Empty<string>(), new[] { "gone", "reg1", "reg1", "reg7" },
            new[] { "reg3", "reg4", "reg6", "missing" }, new[] { "reg4" },
            new[] { "reg2" }, Array.Empty<string>()
        })
        {
            definition.Homeland.Clear();
            definition.Homeland.AddRange(homes);
            scan.Reset();
            for (int i = 0; i < 30; i++)
            {
                var place = world.States[(3 + i * 7) % 10];
                if (MovementReach.IsHomeland(world, definition, place) !=
                    MovementReach.IsHomeland(world, definition, place, scan))
                    throw new InvalidOperationException("Origin differs for " + place.Id);
            }
            Console.WriteLine("PASS movement scan matches direct lookup for " + homes.Length + " ids");
        }
    }
}
