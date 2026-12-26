using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Controls;

internal static class ArmyBarRosterTests
{
    private static void Check(bool ok, string description)
    {
        if (!ok) throw new Exception($"army bar: {description}");
        Console.WriteLine($"PASS army bar: {description}");
    }

    [TestSuite("--army-bar-roster-only", Order = 3589, IncludeInDefaultRun = true)]
    public static void Run()
    {
        var world = new Campaign(20261226);
        var alpha = new ArmyGroup { Id = 3, NationId = 1, Name = "SRB Army 1", Commander = "A" };
        var beta = new ArmyGroup { Id = 2, NationId = 1, Name = "Beta", Commander = "B" };
        world.ArmyGroups.AddRange(new[] { alpha, beta, new ArmyGroup { Id = 5, NationId = 2 } });
        var a = new Army { Id = 9, ArmyGroupId = 3, NationId = 1, Strength = .25f, Personnel = 5000, Longitude = 179 };
        var b = new Army { Id = 6, ArmyGroupId = 3, NationId = 1, Strength = .75f, Personnel = 6000, Longitude = -179 };
        var c = new Army { Id = 2, ArmyGroupId = 2, NationId = 1, FrontLineId = 1 };
        var d = new Army { Id = 1, ArmyGroupId = 5, NationId = 1 };
        world.Armies.AddRange(new[] { a, b, c, d, new Army { Id = 8, NationId = 2, ArmyGroupId = 5 } });
        var tracker = new ControlGroupTracker();
        tracker.Bind(6, new[] { b.Id });
        var selection = new List<Army> { b };
        var ui = new ArmyBarRoster();
        void Refresh() => ui.Update(world, 1, selection, tracker);
        Refresh();
        Check(ui.Count == 3 && ui[0].Id == 2 && ui[1].Id == 3 && ui[2].Id == ArmyBarCard.Reserve,
            "stable order, reserve last, no foreign formations");
        Check(ui[0].Status == ArmyBarStatus.Holding &&
              ui[1] is { Count: 2, Selected: 1, Status: ArmyBarStatus.Idle, Badge: "6", Strength: .5f, Personnel: 5750 },
            "status, selected share, shortcut and strength use the live roster");
        var prior = ui[1];
        alpha.Commander = "New commander";
        alpha.Name = "Edited name";
        tracker.ClearAll();
        Refresh();
        Check(ui[1] != prior && ui[1] is { Badge: "", Commander: "New commander", Title: "Edited name" },
            "same-size changes invalidate the affected card");
        a.OrderKind = ArmyOrder.AdvanceFront;
        b.BattleId = 12;
        Refresh();
        Check(ui[1].Status == ArmyBarStatus.Battle, "battle beats another division's advance");
        world.SeaLifts.Add(new SeaLiftOrder { ArmyIds = { a.Id } });
        Refresh();
        Check(ui[1].Status == ArmyBarStatus.Sea, "a queued crossing beats battle");
        for (int i = 0; i < 50; i++) Refresh();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1024; i++) Refresh();
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(bytes < 4096, $"1,024 warm roster updates reuse scratch ({bytes} bytes)");
        Check(ArmySelectionRules.ComputeCentroid(ArmyBarRoster.Resolve(world, 1, 3), null,
                out _, out float longitude) && Math.Abs(Math.Abs(longitude) - 180) < .001,
            "double-clicking across the dateline centres the Pacific");
        world.ArmyGroups.Remove(alpha);
        Refresh();
        Check(ArmyBarRoster.Resolve(world, 1, 3).Count == 0 &&
              ArmyBarRoster.Resolve(world, 1, -1).Count == 3 && ui.Count == 2,
            "an obsolete card cannot issue orders for a vanished headquarters");
        ui.Update(world, 2, selection, tracker);
        Check(ui.Count == 1 && ui[0] is { Count: 1, Id: 5, Selected: 0 },
            "a country switch clears old selection and formations");
    }
}
