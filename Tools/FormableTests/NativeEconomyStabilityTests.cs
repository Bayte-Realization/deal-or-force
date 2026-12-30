// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;
using DealOrForce.Simulation.Kernels;

internal static class NativeEconomyStabilityTests
{
    [TestSuite("--native-economy-stability-only", IncludeInDefaultRun = false,
        Description = "Regional stability, exposure, dynamic subject counts and weekly economic settlement.")]
    public static void Run()
    {
        bool oldEconomy = NativeKernelsLoader.EnableEconomyDemoDefault;
        bool oldReview = NativeEconomyStability.Enabled;
        bool oldMissing = NativeKernelsLoader.SimulateUnavailableForTests;
        var oldYield = Campaign.StageOverdueOverride;
        var w = StabilityCore.Weights;
        var oldShare = w.WarAllyShare;
        var oldLiving = w.LivingTolerance;
        try
        {
            Check(NativeEconomyStability.CompatibleLayout, "native row sizes");
            NativeKernelsLoader.EnableEconomyDemoDefault = NativeEconomyStability.Enabled = true;
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            var available = NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapEconomyDemo,
                "dof_economy_stability_soa_v1", out _);
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                Check(available, NativeKernelsLoader.Diagnostic);
            w.WarAllyShare = .173f;
            w.LivingTolerance = .357f;
            DemographyCatalog.Declare("EX0", new[] { "local", "settlers" });
            DemographyCatalog.Declare("EX1", new[] { "neighbour" });
            var modern = World(false);
            var early = World(true);
            var batch = StabilityCore.WeekIndex.Begin(modern).Native;
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Check(!batch.Begin(modern, 2, 3), "missing DLL after probing the export");
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            NativeEconomyStability.Enabled = false;
            Check(!batch.Begin(modern, 2, 3), "feature disabled");
            NativeEconomyStability.Enabled = true;
            Compare(modern, available);
            Compare(early, available);
            Check(ModifierSystem.Grant(modern, modern.Nations[0], "provincial_charters"), "grant temporary strain relief");
            Compare(modern, available);
            Check(ModifierSystem.Revoke(modern, modern.Nations[0], "provincial_charters"), "revoke temporary strain relief");
            Mutate(modern, available);
            Compare(early, available);
            CheckYield(false);
            CheckYield(true);
            CheckYield(true, transfer: true);
            CheckMethodOrder();
            Console.WriteLine($"PASS economy stability native={available}, subjects and peace after yield, edited culture lists and driver parity");
        }
        finally
        {
            NativeKernelsLoader.EnableEconomyDemoDefault = oldEconomy;
            NativeEconomyStability.Enabled = oldReview;
            NativeKernelsLoader.SimulateUnavailableForTests = oldMissing;
            Campaign.StageOverdueOverride = oldYield;
            w.WarAllyShare = oldShare;
            w.LivingTolerance = oldLiving;
            DemographyCatalog.ResetCatalog();
        }
    }

    private static Campaign World(bool historical)
    {
        var c = ExclaveSupplyTests.Rack();
        DomesticCrisesTests.Day(c, historical ? 184 : 2743);
        if (historical)
        {
            c.ScenarioMeta = new ScenarioMetadata { EraSet = EraSets.DefaultSetId, Era = LateModernEra.StageId(0) };
            c.ScenarioFlags = new HashSet<string> { ScenarioWorld.AuthoritativeProvinces };
            c.HistoricalEra = LateModernEra.Restore(c, new EraClock(0, -1, -1, 0, 0), freeProgression: true);
            c.FeatureOverrides["politics"] = true;
        }
        c.Defines.BaseImperialCapacity = 0;
        c.Defines.FrontierStabilityRelief = .71f;
        c.Defines.AutonomyOverstretchWeight = .26f;
        c.Defines.AcceptanceOverstretchRelief = .83f;
        c.Defines.AcceptanceMinorityRelief = .39f;
        for (int i = 0; i < 7; i++)
            c.AddNation(new Nation { Tag = $"SR{i}", MapIndex = i + 130, OverlordId = 0, SubjectType = i < 5 ? "client" : "" });
        var lead = c.Nations[0];
        lead.StabilityGovernance = -.034f;
        lead.LiteracyOffset = .0237f;
        lead.StabilityBias = .118f;
        lead.WarSupport = .82f;
        lead.Population = 4_000_000_000;
        for (int i = 0; i < c.States.Count; i++)
        {
            var s = c.States[i];
            s.StandardOfLiving = .46f + i * .12f;
            s.Literacy = .567f + i * .034f;
            s.Urbanization = .178f + i * .19f;
            s.Radicalism = .114f + .173f * i;
            s.PoliticalDivergence = .645f;
            s.AcceptanceOf = i == 2 ? 0 : lead.Id;
            s.Acceptance = .53f;
            s.PopulationGroups.Clear();
            s.PopulationGroups.Add(new PopulationGroup { Culture = "Local", Size = 30 });
            s.PopulationGroups.Add(new PopulationGroup { Culture = "LOCAL", Size = 35 });
            s.PopulationGroups.Add(new PopulationGroup { Culture = "neighbour", Size = 35 });
            s.PopulationGroups.Add(new PopulationGroup { Culture = "other", Size = -2 });
        }
        c.States[0].Population = 3_900_000_000;
        c.States[0].CoreTags.Add(lead.Tag);
        c.States[1].Population = 100_000_000;
        c.States[1].AutonomousSinceDay = 7;
        c.SetProvinceController(2, 101);
        c.Population.BindAndImportFromStates(c.States);
        Check(c.States[0].TryGetUnexposedSoASlice(out _, out _, out _), "direct cohort columns");
        Exact(.35f, EconomySystem.ForeignShare(c.States[0], lead.Tag), "case-insensitive primary cultures");
        var war = new StrategicWar { Id = 1, AttackerId = 0, DefenderId = 1, StartedDay = c.ElapsedDays - 27,
            Limited = true, Justification = "border_war" };
        war.AttackerAllies.Add(0);
        war.AttackerAllies.Add(2);
        c.Wars.Add(war);
        c.MarkWarsChanged();
        return c;
    }

    private static void Compare(Campaign c, bool available)
    {
        var index = StabilityCore.WeekIndex.Begin(c);
        index.PrepareSettlement(c);
        Check(index.Subjects(c, 0) == SubjectSystem.SubjectCount(c, c.Nations[0]), "country zero and independent states");
        var batch = index.Native;
        var enabled = batch.Begin(c, c.Nations.Count, 0);
        Check(enabled == available, "guarded batch entry");
        if (enabled)
        {
            for (var i = 0; i < c.Nations.Count; i++) batch.Pack(c, c.Nations[i], i, index);
            Check(batch.Evaluate(c.Population), "evaluate weekly batch");
        }
        for (int i = 0; i < c.Nations.Count; i++)
        {
            var n = c.Nations[i];
            var expected = new Breakdown();
            var target = StabilityCore.Target(c, n, expected);
            var stretch = n.ImperialOverstretch;
            var states = c.StatesOf(n);
            var local = states.Select(s => s.Stability).ToArray();
            foreach (var s in states) s.Stability = -1f;
            n.ImperialOverstretch = -1f;
            var actual = new Breakdown();
            var next = enabled ? batch.Apply(c, n, i, actual) : StabilityCore.WeeklyTarget(c, n, actual, index);
            Exact(target, next, $"{n.Tag} target");
            Exact(stretch, n.ImperialOverstretch, $"{n.Tag} overstretch");
            for (int j = 0; j < local.Length; j++) Exact(local[j], states[j].Stability, $"{n.Tag} regional stability");
            Exact(expected.Total, actual.Total, "driver total");
            Check(expected.Entries.SequenceEqual(actual.Entries), $"{n.Tag} stability drivers");
        }
    }

    private static void Mutate(Campaign c, bool available)
    {
        c.Nations[0].GovernmentSeatProvinceId = 1;
        c.Nations[1].CapitalStateMapIndex = -1;
        c.Wars.Add(new StrategicWar { Id = 2, AttackerId = 1, DefenderId = 2, StartedDay = 15 });
        c.MarkWarsChanged();
        c.States[1].Unclaimed = true;
        c.States[2].AcceptanceOf = 1;
        c.States[0].PopulationGroups[0].Culture = "neighbour";
        Check(!c.States[0].TryGetUnexposedSoASlice(out _, out _, out _), "edited list is authoritative");
        Compare(c, available);
        // Same table length, new identity and different meaning for a culture ID.
        var pop = c.Population;
        var cultures = pop.Cultures.ToArray();
        cultures[Array.IndexOf(cultures, "LOCAL")] = "settlers";
        pop.SetStringTables(cultures, pop.Religions.ToArray(), pop.Professions.ToArray());
        c.States[1].Unclaimed = false;
        DemographyCatalog.Declare("EX0", new[] { "other", "Settlers" });
        Compare(c, available);
        DemographyCatalog.Declare("EX0", new[] { "local", "settlers" });
    }

    private static void CheckYield(bool native, bool transfer = false)
    {
        NativeEconomyStability.Enabled = native;
        var c = new Campaign(3734);
        var d = c.Defines;
        d.EconomyTickDays = 2;
        d.StaggerWeeklyEconomy = true;
        d.HouseholdDynamicsEnabled = false;
        d.BaseImperialCapacity = 0;
        d.SecularCycleEnabled = true;
        d.SecularConvergence = d.SecularLeaderDrag = d.SecularWaveAmplitude = 0f;
        d.SecularFortune = d.SecularWarDrag = 0f;
        d.SecularOverstretchDrag = .1f;
        d.SecularFloor = -1f;
        d.SecularCeiling = 1f;
        DomesticCrisesTests.Day(c, 731);
        for (int i = 0; i < 70; i++)
        {
            var n = c.AddNation(new Nation
            {
                Tag = $"EV{i}", Name = $"Economy {i}", MapIndex = i + 1,
                Population = 20_000_000, Treasury = 100f, Gdp = 85f, Productivity = 1f, Stability = .51f
            });
            var s = new ScenarioState
            {
                Id = n.Tag, MapIndex = i + 1, NationMapIndex = n.MapIndex, NationId = n.Tag, Population = n.Population
            };
            s.CoreTags.Add(n.Tag);
            c.States.Add(s);
        }
        c.InvalidateStateIndex();
        var early = c.Nations[1];
        var late = c.Nations[65];
        for (int i = 0; i < 10; i += 2)
        {
            c.Nations[i].OverlordId = early.Id;
            c.Nations[i].SubjectType = "client";
        }
        var war = new StrategicWar { Id = 1, AttackerId = early.Id, DefenderId = late.Id };
        c.Wars.Add(war);
        c.MarkWarsChanged();
        Campaign.StageOverdueOverride = static () => true;
        using var pass = EconomySystem.TickStages(c).GetEnumerator();
        Check(pass.MoveNext() && early.SecularDrift < 0f && late.SecularDrift == 0f, "pause after first 32 reviews");
        for (int i = 0; i < 10; i += 2) c.Nations[i].OverlordId = late.Id;
        war.Ended = true;
        c.MarkWarsChanged();
        if (transfer)
        {
            var moved = c.States[1];
            moved.NationMapIndex = late.MapIndex;
            moved.NationId = late.Tag;
            c.InvalidateStateIndex();
        }
        while (pass.MoveNext()) { }
        Check(late.SecularDrift < 0f, "change of overlord affects remaining reviews");
        Exact(0f, early.ImperialOverstretch, "former overlord at settlement");
        Exact(StabilityCore.Overstretch(c, late), late.ImperialOverstretch, "new overlord at settlement");
        var actual = early.Stability;
        early.Stability = .51f;
        Exact(StabilityCore.NextReview(c, early, StabilityCore.Preview(c, early)), actual, "peace during yield");
    }

    private static void Exact(float expected, float actual, string label)
    {
        if (BitConverter.SingleToInt32Bits(expected) != BitConverter.SingleToInt32Bits(actual))
            throw new InvalidOperationException($"{label} {expected:R} vs {actual:R}");
    }

    private static void CheckMethodOrder()
    {
        var c = ExclaveSupplyTests.Rack();
        var n = c.Nations[1];
        c.ConfigureSinglePlayer(0);
        DomesticCrisesTests.Day(c, 49);
        var state = c.States[2];
        state.Buildings[BuildingKind.Agriculture] = 2;
        state.Buildings[BuildingKind.PowerPlant] = 1;
        n.Literacy = n.Productivity = 1f;
        n.LastProductionMethodAiDay = -1;
        var errors = new List<string>();
        try
        {
            ProductionChains.Merge("""
                {
                  "weekly_power": { "kind":"production_method", "building":"PowerPlant", "output_multiplier":3 },
                  "weekly_farm": { "kind":"production_method", "building":"Agriculture", "output_multiplier":3 }
                }
                """, errors);
            ProductionMethods.EvaluateAi(c, n);
            Check(ProductionMethods.ActiveFor(n, BuildingKind.Agriculture)?.Id == "weekly_farm",
                "first eligible building follows numeric order, independent of registration order");
            ProductionChains.Merge("""{"weekly_farm":{"kind":"production_method","remove":true}}""", errors);
            state.Buildings.Remove(BuildingKind.Agriculture);
            n.LastProductionMethodAiDay = -1;
            ProductionMethods.EvaluateAi(c, n);
            Check(errors.Count == 0 && ProductionMethods.Find("weekly_farm") is null &&
                ProductionMethods.ActiveFor(n, BuildingKind.PowerPlant)?.Id == "weekly_power",
                "method removal and refreshed order");
        }
        finally { ProductionChains.ResetCatalog(); }
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException("Economy stability " + label);
    }
}
