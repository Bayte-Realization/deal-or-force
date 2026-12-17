// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

static class PopulationReadTests
{
    [TestSuite("--population-read-only", IncludeInDefaultRun = true, Order = 31872,
        Description = "Population identity reads and movement protection across a daily rebuild")]
    public static void Run()
    {
        var state = new ScenarioState { MapIndex = 42 };
        state.PopulationGroups.Add(new PopulationGroup { Culture = "a", Religion = "r", Size = 30 });
        var definition = new MovementDefinition();
        definition.Peoples.Add("A");
        Check(MovementRules.PeopleOf(state, definition, out _) == 30, "detached groups");

        var store = new PopulationSoA();
        store.BindAndImportFromStates(new[] { state });
        store.FlushExposedStates(new[] { state });
        store.Size[0] = 45;
        store.MarkStateModifiedBySoa(0);
        Check(state.PopulationGroupCount == 1 && MovementRules.PeopleOf(state, definition, out _) == 45 &&
              !store.IsStateExposed(0), "clean groups remain unexposed after reads");

        var list = state.PopulationGroups;
        list[0].Size = 10;
        list.Add(new PopulationGroup { Culture = "A", Religion = "r2", Size = 7 });
        var read = new PopulationIdentityRows(state);
        Check(read.Count == 2 && read.Religion(1) == "r2" && store.IsStateExposed(0) &&
              MovementRules.PeopleOf(state, definition, out _) == 17, "pending list changes are visible");
        Check(store.FlushExposedState(0, state) && store.LiveCount == 2 && !store.IsStateExposed(0),
              "read does not consume pending changes");
        store.Compact();
        Check(MovementRules.PeopleOf(state, definition, out _) == 17 && !store.IsStateExposed(0),
              "compaction preserves the logical region");

        var shield = new PopulationFolding.Shield();
        var regions = shield.StartMovement(definition);
        regions.Add(42);
        regions.Add(42);
        regions.Add(int.MaxValue);
        Check(shield.HasMovement(42, "a") && !shield.HasMovement(42, "b") &&
              shield.HasMovement(int.MaxValue, "A") && !shield.HasMovement(43, "a"), "movement coverage");
        var second = new MovementDefinition();
        second.Peoples.Add("b");
        shield.StartMovement(second).Add(42);
        Check(shield.HasMovement(42, "B") && shield.HasMovement(42, "a"), "overlapping movements");
        shield.BeginMovements();
        shield.StartMovement(second).Add(77);
        Check(!shield.HasMovement(42, "a") && !shield.HasMovement(42, "b") &&
              shield.HasMovement(77, "b"), "no obsolete protection on the next day");

        bool saved = NativeKernelsLoader.SimulateUnavailableForTests;
        NativeKernelsLoader.SimulateUnavailableForTests = true;
        try
        {
            PopulationFolding.CountWorld(store, new[] { state }, shield);
            Check(shield.World.Count == 1 && shield.World["A"].People == 17 && shield.World["a"].Anchor == 42,
                "managed fallback retains case aliases, total and anchor");
        }
        finally { NativeKernelsLoader.SimulateUnavailableForTests = saved; }
    }

    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("FAIL population reads: " + detail);
        Console.WriteLine("PASS population reads: " + detail);
    }
}
