// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class NativeSecessionTests
{
    [TestSuite("--native-secession-only", IncludeInDefaultRun = false,
        Description = "Secession pressure, staged transfers and allocation of generated country identities.")]
    public static void Run()
    {
        bool enabled = NativeKernelsLoader.EnableSecession;
        bool missing = NativeKernelsLoader.SimulateUnavailableForTests;
        var pause = Campaign.StageOverdueOverride;
        try
        {
            NativeKernelsLoader.EnableSecession = true;
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            bool identity = NativeKernelsLoader.TrySecession("dof_secession_identity_v1", out _);
            bool pressure = NativeKernelsLoader.TrySecession("dof_secession_census_v1", out _) &&
                NativeKernelsLoader.TrySecession("dof_secession_advance_v1", out _);
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                Check(identity && pressure, NativeKernelsLoader.Diagnostic);
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Check(!NativeKernelsLoader.TrySecession("dof_secession_identity_v1", out _), "cached export after unload");
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            Identities(identity);
            Naming();
            Campaign.StageOverdueOverride = static () => true;
            Pressure(pressure);
            Console.WriteLine($"PASS secession identity={identity} pressure={pressure}, generated names and staged ownership");
        }
        finally
        {
            NativeKernelsLoader.EnableSecession = enabled;
            NativeKernelsLoader.SimulateUnavailableForTests = missing;
            Campaign.StageOverdueOverride = pause;
            DemographyCatalog.ResetCatalog();
        }
    }

    private static void Identities(bool available)
    {
        var world = new Campaign(2472);
        for (int i = 0; i < 140; i++)
            world.AddNation(new Nation
            {
                Tag = i == 0 ? "rus" : i is >= 1 and <= 99 ? $"R{i:00}" : $"long{i}",
                Iso = i == 1 ? "RsS" : "", MapIndex = i == 64 ? 321 : 1000 + i,
                Population = i < 17 ? 0 : 1_000_000, RetiredDay = i == 0 ? 1 : -1,
            });

        void Compare(string letters, string avoid, string expected)
        {
            NativeKernelsLoader.EnableSecession = false;
            var managed = SecessionEvents.FreeTag(world, letters, avoid);
            Check(managed == expected, "managed candidate " + managed);
            NativeKernelsLoader.EnableSecession = true;
            Check(SecessionEvents.FreeTag(world, letters, avoid) == managed, "tag " + letters);
            bool used = NativeSecession.TryIdentity(world, letters, avoid, out string tag, out int index);
            Check(used == available, "allocation entry");
            if (used) Check(tag == managed && index == 1064 && index == SecessionEvents.FreeMapIndex(world),
                "first map gap and ISO aliases");
        }

        Compare("RUSSIAN", "RA0", "RA1");
        Compare("ENGLISH", "eng", "EGL");
        for (char c = 'A'; c <= 'Z'; c++)
            for (int digit = 0; digit < 10; digit++)
                world.AddNation(new Nation { Tag = $"R{c}{digit}", MapIndex = 1400 + world.Nations.Count });
        Compare("RUSSIAN", "a01", "A02");
        world.Nations[12].Iso = "мод";
        Check(!NativeSecession.TryIdentity(world, "ENGLISH", "eng", out _, out _), "Unicode alias fallback");
        Check(SecessionEvents.FreeTag(world, "модель", "eng") == "МДЕ", "Unicode proposal with a collision");
    }

    private static void Naming()
    {
        var campaign = new Campaign(9123);
        var other = campaign.AddNation(new Nation { Tag = "YX0", CustomName = "First", MapIndex = 10 });
        var born = campaign.AddNation(new Nation { Tag = "YX1", CustomName = "Second", MapIndex = 11 });
        using (var names = new NationNaming.NameScan(campaign, born))
        {
            Check(names.Resolve(born, false) == "Second", "original newborn name");
            born.CustomName = "Renamed";
            Check(names.Resolve(born, false) == "Renamed", "newborn name remains live");
            Check(names.Resolve(other, true) == CountryNames.Resolve(other, true), "map spelling");
            Check(names.Resolve(other, false) == CountryNames.Resolve(other, false), "full spelling");
            other.CustomName = "Reloaded";
            CountryNames.InvalidateDisplayNames();
            Check(names.Resolve(other, true) == "Reloaded", "catalogue invalidation");
        }
        other.CustomName = "New spelling";
        using var next = new NationNaming.NameScan(campaign);
        Check(next.Resolve(other, false) == "New spelling", "no stale peer between foundations");
    }

    private static Campaign World()
    {
        const int nations = 66, perNation = 3, width = nations * perNation * 4, height = 8;
        var c = new Campaign(20261226) { ScenarioId = "secession_review" };
        var states = new ushort[width * height];
        var owners = new ushort[states.Length];
        var rgb = new byte[states.Length * 3];
        foreach (var feature in new[] { "political_cohorts", "secession", "federal_fracture" })
            c.FeatureOverrides[feature] = true;
        for (int i = 0; i < nations; i++)
        {
            var owner = c.AddNation(new Nation
            {
                Tag = $"XZ{i}", Name = $"Country {i}", MapIndex = i + 1, Population = 3_000_000,
                Stability = .19f, ShortageIndex = 1, ImperialOverstretch = i * .013f,
                CapitalStateMapIndex = 1001 + i * perNation, IsHuman = i == 0
            });
            for (int j = 0; j < perNation; j++)
            {
                int n = i * perNation + j;
                var state = new ScenarioState
                {
                    Id = "reg" + n, Name = "Region " + n, MapIndex = n + 1001,
                    NationMapIndex = owner.MapIndex, NationId = owner.Tag, Population = 1_000_000,
                    Stability = .1f + n % 17 * .023f, Radicalism = .3f + n % 7 * .108f,
                    SecessionPressure = n % 15 == 1 ? -.296f : .07f + n * .001f,
                    PoliticalDivergence = .92f, GovernmentApproval = j == 2 ? -1 : .01f,
                    BorderHabit = n % 16 * .1f
                };
                state.PopulationGroups.Add(new PopulationGroup { Culture = "Жители", Size = 480_000 });
                state.PopulationGroups.Add(new PopulationGroup { Culture = "жители", Size = 180_000 });
                state.PopulationGroups.Add(new PopulationGroup { Culture = "shared", Size = 170_000 });
                state.PopulationGroups.Add(new PopulationGroup { Culture = "outside", Size = 170_000 });
                c.States.Add(state);
                for (int y = 0; y < height; y++)
                    for (int x = n * 4; x < (n + 1) * 4; x++)
                    {
                        int p = y * width + x;
                        states[p] = (ushort)state.MapIndex;
                        owners[p] = (ushort)owner.MapIndex;
                        rgb[p * 3 + 2] = (byte)(n + 1);
                    }
            }
        }
        c.AttachProvinceTopology(ProvinceTopology.FromColorRaster(states, owners, width, height,
            new RgbDataMap(width, height, rgb), Enumerable.Range(1, nations * perNation).ToDictionary(n => n)));
        DomesticCrisesTests.Day(c, 73052);
        c.Population.BindAndImportFromStates(c.States);
        c.States[5].PopulationGroups[0].Culture = "outside";
        c.States[6].ParentMapIndex = 5999;
        var ledger = c.Nations[2].DecisionAvailableDay;
        ledger[RevoltRecovery.Prefix + "5999"] = c.ElapsedDays + 2;
        ledger[RevoltRecovery.Prefix + "59990"] = c.ElapsedDays + 3;
        ledger[RevoltRecovery.Prefix + "５９９９"] = c.ElapsedDays + 4;
        Check(RevoltRecovery.DaysLeft(c, c.Nations[2], c.States[6]) == 2, "exact inherited ledger key");
        c.Nations[2].SecededFromId = c.Nations[1].Id;
        c.Wars.Add(new StrategicWar { Id = 1, AttackerId = 1, DefenderId = 2,
            StartedDay = c.ElapsedDays - 17, CivilConflict = true, WarScore = -.25f });
        c.MarkWarsChanged();
        return c;
    }

    private static void Pressure(bool available)
    {
        DemographyCatalog.Declare("XZ0", new[] { "ЖИТЕЛИ", "shared" });
        DemographyCatalog.Declare("XZ1", new[] { "жители" });
        var c = World();
        Check(c.States[0].TryGetUnexposedSoASlice(out _, out _, out _), "borrowed population rows");
        Check(!c.States[5].TryGetUnexposedSoASlice(out _, out _, out _), "list edit remains authoritative");
        Check(SecessionCore.IsFederalBreak(c, c.Nations[0], c.States[1]), "federal branch");
        Check(!SecessionCore.IsFederalBreak(c, c.Nations[0], c.States[2]), "unknown approval");
        var before = c.States.Select(s => s.SecessionPressure).ToArray();
        c.States[9].SecessionPressure = 1.01f;
        c.States[11].SecessionPressure = 1.01f;
        var expected = c.States.Select((state, index) =>
        {
            if (index >= 12) return state.SecessionPressure;
            float gain = SecessionCore.Pressure(c, c.Nations[index / 3], state);
            if (gain > 0) return state.SecessionPressure + gain;
            return state.SecessionPressure > 0
                ? MathF.Max(0, state.SecessionPressure - SecessionCore.Weights.Base) : state.SecessionPressure;
        }).ToArray();
        bool used = NativeSecession.TryAdvance(c, c.ActiveNations, 0, 31, out int last, out var ripe);
        Check(used == available, "pressure export");
        if (used)
        {
            Check(last == 3 && ripe.SequenceEqual(new[] { c.States[9], c.States[11] }), "first pending transfer");
            Same(c, expected);
        }

        float[] Run(bool enable)
        {
            NativeKernelsLoader.EnableSecession = enable;
            DemographyCatalog.Declare("XZ31", new[] { "outside" });
            for (int i = 0; i < c.States.Count; i++) c.States[i].SecessionPressure = before[i];
            int yields = 0;
            foreach (var _ in SecessionEvents.TickStages(c))
                if (++yields == 1) DemographyCatalog.Declare("XZ31", new[] { "Жители", "shared" });
            Check(yields == 2, "two scheduled pauses");
            return c.States.Select(s => s.SecessionPressure).ToArray();
        }
        var baseline = Run(false);
        Run(true);
        Same(c, baseline);

        // The indices keep the same size, but a reload changes what the ids spell.
        var pop = c.Population;
        var names = pop.Cultures.Select(s => string.Equals(s, "жители", StringComparison.OrdinalIgnoreCase)
            ? "new arrivals" : s).ToArray();
        pop.SetStringTables(names, pop.Religions.ToArray(), pop.Professions.ToArray());
        var reloaded = Run(false);
        Check(reloaded[0] != baseline[0], "the changed table alters the capital's foreign share");
        Run(true);
        Same(c, reloaded);

        // A bad row late in either native pass must leave even the early rows untouched.
        Check(c.States[24].TryGetUnexposedSoASlice(out _, out int offset, out _), "late direct slice");
        var old = pop.CultureId[offset];
        pop.CultureId[offset] = ushort.MaxValue;
        Check(!NativeSecession.TryAdvance(c, c.ActiveNations, 0, 31, out _, out _), "invalid culture reference");
        pop.CultureId[offset] = old;
        Same(c, reloaded);
        c.States[24].SecessionPressure = float.NaN;
        Check(!NativeSecession.TryAdvance(c, c.ActiveNations, 0, 31, out _, out _), "nonfinite pressure");
        c.States[24].SecessionPressure = reloaded[24];
        Same(c, reloaded);

        if (!available) return;
        // In cooldown pressure must still move. Exercise modded weights across
        // both sides of the thresholds, without ever transferring a test state.
        foreach (var owner in c.Nations) owner.LastSecessionDay = c.ElapsedDays;
        var random = new Random(73052);
        float Range() => random.NextSingle() * 1.8f - .4f;
        var w = SecessionCore.Weights;
        var original = (w.Base, w.Nationality, w.MinimumForeignShare, w.CooldownDays);
        try
        {
            w.CooldownDays = 30;
            for (int pass = 0; pass < 48; pass++)
            {
                w.Base = pass % 8 == 0 ? 0f : Range() * .035f;
                w.Nationality = Range() * 2.4f;
                w.MinimumForeignShare = pass % 5 == 0 ? .83f : Range();
                c.Defines.FederalPressureScale = Range();
                c.Defines.SecessionOverstretchMultiplier = Range();
                c.FeatureOverrides["federal_fracture"] = pass % 3 != 0;
                c.Wars[0].WarScore = Range();
                for (int i = 0; i < before.Length; i++)
                {
                    var state = c.States[i];
                    state.Stability = Range();
                    state.Radicalism = Range();
                    state.PoliticalDivergence = Range();
                    state.GovernmentApproval = Range();
                    state.BorderHabit = Range();
                    before[i] = Range();
                }
                var reference = Run(false);
                Run(true);
                Same(c, reference);
            }
        }
        finally
        {
            (w.Base, w.Nationality, w.MinimumForeignShare, w.CooldownDays) = original;
        }
    }

    private static void Same(Campaign c, float[] expected)
    {
        for (int i = 0; i < expected.Length; i++)
            Check(BitConverter.SingleToInt32Bits(expected[i]) == BitConverter.SingleToInt32Bits(c.States[i].SecessionPressure),
                $"region {i} pressure {expected[i]:R}/{c.States[i].SecessionPressure:R}");
    }

    private static void Check(bool test, string problem)
    {
        if (!test) throw new Exception("secession review " + problem);
    }
}
