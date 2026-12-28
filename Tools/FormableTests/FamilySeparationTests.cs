// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class FamilySeparationTests
{
    [TestSuite("--family-separation-only", IncludeInDefaultRun = false,
        Description = "Peaceful households, wartime parents, movements, allies and peace after a war")]
    public static void Run()
    {
        var c = new Campaign(356);
        c.Defines.DemographyBirthBaseAnnual = .03f;
        c.Defines.DemographyAgeStructureEnabled = false;
        for (int id = 0; id < 5; id++)
            c.AddNation(new Nation
            {
                Id = id, MapIndex = id + 1, Tag = $"X{id}", Population = 1000000,
                WarSupport = id == 3 ? 1f : .2f, Stability = .6f,
                Movement = id == 1 ? new MovementState { Landless = false } : null,
            });
        var state = new ScenarioState { Population = 1000000, Literacy = .5f, Urbanization = .4f };
        float Birth(int id) => HouseholdEconomy.VitalRates(c, c.Nations[id], state).BirthAnnual;
        var peace = Birth(3);
        if (Birth(0) != peace || Birth(1) != peace || Birth(2) != peace)
            throw new Exception("Peaceful families pay a mobilisation charge.");

        var war = new StrategicWar { Id = 1, AttackerId = 0, DefenderId = 1 };
        war.AttackerAllies.Add(2);
        war.DefenderAllies.Add(3);
        c.Wars.Add(war);
        c.MarkWarsChanged();
        var low = Birth(0);
        if (Birth(1) != low || Birth(2) != low || Birth(4) != peace ||
            MathF.Abs(peace - low - .0095f) > 1e-6f || MathF.Abs(peace - Birth(3) - .002f) > 1e-6f)
            throw new Exception("The price of an active war must apply to every participating side.");

        var old = NativeKernelsLoader.EnableEconomyDemoDefault;
        try
        {
            foreach (var backend in new[] { false, true })
            {
                NativeKernelsLoader.EnableEconomyDemoDefault = backend;
                var nations = new Nation[40];
                var states = new ScenarioState[40];
                var active = new bool[40];
                var births = new float[40];
                var deaths = new float[40];
                var age = new float[40];
                for (int i = 0; i < states.Length; i++)
                {
                    nations[i] = c.Nations[i % 5];
                    states[i] = state;
                    active[i] = war.Involves(nations[i].Id);
                }
                HouseholdEconomy.ComputeVitalRatesBatch(c, nations, states, active, 7f / 365,
                    births, deaths, age);
                for (int i = 0; i < states.Length; i++)
                {
                    var r = HouseholdEconomy.VitalRates(c, nations[i], state);
                    if (births[i] != r.BirthAnnual || deaths[i] != r.DeathAnnual || age[i] != r.OldAgeBurden)
                        throw new Exception("The family ledger and batch calculation differ.");
                }
            }
        }
        finally { NativeKernelsLoader.EnableEconomyDemoDefault = old; }
        war.Ended = true;
        c.MarkWarsChanged();
        for (int id = 0; id < 5; id++)
            if (Birth(id) != peace || c.Nations[id].WarSupport != (id == 3 ? 1f : .2f))
                throw new Exception("An ended war still charges families or changed national support.");
        Console.WriteLine("PASS family separation in peace, war and recovery");
    }
}
