// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static partial class NativeNationalModifiersTests
{
    [TestSuite("--native-national-modifiers-only", IncludeInDefaultRun = false,
        Description = "Modifier recipes, doctrine stacking, mod reloads and live edits during weekly payments.")]
    public static void Run()
    {
        var enabled = NativeNationalModifiers.Enabled;
        var programs = NativeNationalModifiers.EnablePrograms;
        var unavailable = NativeKernelsLoader.SimulateUnavailableForTests;
        var overdue = Campaign.StageOverdueOverride;
        try
        {
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            NativeNationalModifiers.Enabled = true;
            NativeNationalModifiers.EnablePrograms = true;
            Check(NativeNationalModifiers.CompatibleLayout, "ABI layout");
            var available = NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapAbiV1Base,
                "dof_national_modifiers_v1", out _);
            var v2 = available && NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapAbiV1Base,
                "dof_national_modifiers_v2", out _);
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                Check(available, NativeKernelsLoader.Diagnostic);

            AddRecipes();
            ComparePrograms(available, v2);
            var a = World(.37f);
            var b = World(1f);
            Compare(a, available);
            Compare(b, available);
            var n = a.Nations[0];
            var prior = NationalModifiers.Of(n, "army_attack");
            var ground = n.TacticalDoctrine.Track(DoctrineSlots.Ground);
            ground.Known[1] = "mn_unused";
            n.Technologies[1] = "mn_beta";
            Compare(a, available);
            Check(prior != NationalModifiers.Of(n, "army_attack"), "same-count article and technology replacements");

            // Mod updates keep the original TechnologyDefinition and its dictionary.
            MergeTechnology("""{"mn_beta":{"effects":{"army_attack":-0.037,"naval_speed":0.07}}}""");
            var fromWorldB = NationalModifiers.Of(b.Nations[0], "army_attack");
            foreach (var f in new[] { -1f, 0f, .5f, 1f, 2f, float.NaN })
            {
                a.Defines.DoctrineSameShelfStack = f;
                Compare(a, available);
            }
            Compare(b, available);
            Exact(fromWorldB, NationalModifiers.Of(b.Nations[0], "army_attack"), "campaign-local fractions");
            TechnologyCatalog.Of("mn_alpha").Effects["living_weekly"] = .033f;
            var before = NationalModifiers.Of(n, "output");
            GovernmentCatalog.Of(n.Government).Modifiers["output"] = .231f;
            Compare(a, available);
            Check(before != NationalModifiers.Of(n, "output"), "in-place government dictionary replacement");

            // Raw technologies and script-owned project slices can add custom keys.
            n.Technologies[1] = "mn_script";
            Compare(a, available, expectCustomRecipe: true);
            Exact(.4375f, NationalModifiers.Of(n, "SCRIPT_TEST"), "script key in managed fallback");
            CompareMixedRanges(b);
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Compare(b, false);
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            NativeNationalModifiers.Enabled = false;
            Compare(b, false);
            var oldAttack = NationalModifiers.Of(b.Nations[0], "army_attack");
            MergeTechnology("""{"missing":{"effects":{"army_attack":-0.058}}}""");
            Compare(b, false);
            Check(oldAttack != NationalModifiers.Of(b.Nations[0], "army_attack"),
                "formerly unknown technology in the managed daily table");
            Compare(a, false, expectCustomRecipe: true);

            var managed = Payments(false);
            var accelerated = Payments(true);
            Check(CampaignFingerprint.Of(managed) == CampaignFingerprint.Of(accelerated),
                "live government edit and weekly payments fingerprint");
            Console.WriteLine($"PASS national modifiers native={available} programs={v2}, slot parity, campaign isolation, custom keys and live government edits");
        }
        finally
        {
            NativeNationalModifiers.Enabled = enabled;
            NativeNationalModifiers.EnablePrograms = programs;
            NativeKernelsLoader.SimulateUnavailableForTests = unavailable;
            Campaign.StageOverdueOverride = overdue;
            TacticalDoctrineCatalog.ResetCatalog();
            TechnologyCatalog.ResetCatalog();
            GovernmentCatalog.ResetCatalog();
            IdeologyCatalog.ResetCatalog();
        }
    }

    private static void MergeTechnology(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var errors = new List<string>();
        TechnologyCatalog.Merge(doc.RootElement, errors);
        Check(errors.Count == 0, string.Join("; ", errors));
    }

    private static void AddRecipes()
    {
        MergeTechnology("""
            {"mn_alpha":{"effects":{"army_attack":0.011,"living_weekly":-0.012}},
             "mn_beta":{"effects":{"army_attack":0.089,"army_speed":-0.013}},
             "mn_script":{"effects":{"script_test":0.3125}}}
            """);
        using var doc = JsonDocument.Parse("""
            {"mn_primary":{"experience":"army","nodes":[
               {"id":"mn_a","days":1,"cost":1,"modifiers":{"army_attack":0.17,"output":-0.01}},
               {"id":"mn_b","days":1,"cost":1,"modifiers":{"army_attack":-0.23,"output":0.01}},
               {"id":"mn_unused","days":1,"cost":1,"modifiers":{"army_attack":0.08}}]},
             "mn_companion":{"experience":"army","nodes":[
               {"id":"mn_c","days":1,"cost":1,"modifiers":{"army_attack":-0.41,"output":-0.02,"army_speed":0.1}}]}}
            """);
        var errors = new List<string>();
        TacticalDoctrineCatalog.Merge(doc.RootElement, errors);
        Check(errors.Count == 0, string.Join("; ", errors));
        GovernmentCatalog.Merge("""
            {"mn_government":{"name":"A","modifiers":{"stability_weekly":0.007,"output":-0.2}},
             "mn_changed":{"name":"B","modifiers":{"stability_weekly":-0.21,"output":0.126}}}
            """);
        IdeologyCatalog.Merge("""
            {"mn_ideology":{"name":"C","modifiers":{"stability_weekly":0.011,"war_support_weekly":0.015}}}
            """);
        Check(GovernmentCatalog.Knows("mn_changed") && IdeologyCatalog.Of("mn_ideology").Id == "mn_ideology",
            "government definitions");
    }

    private static Campaign World(float fraction)
    {
        var c = ExclaveSupplyTests.Rack();
        c.Defines.DoctrineSameShelfStack = fraction;
        DomesticCrisesTests.Day(c, 107);
        var n = c.Nations[0];
        n.Government = "mn_government";
        n.Ideology = "mn_ideology";
        n.Technologies = new() { "MN_ALPHA", "missing", "mn_alpha" };
        n.Parliament = new ParliamentState { MilitaryBudgetCutActive = true, PeaceMandateActive = true };
        n.NationalCourse.Initialized = true;
        foreach (var course in NationalCourseCatalog.All.Take(3)) n.NationalCourse.Convictions[course.Id] = .34f;
        n.NationalCourse.LastReviewDay = c.ElapsedDays;
        n.FormedNationId = "mn_union";
        n.UnionCohesion = .418f;
        n.OldShareExcess = .012f;
        n.YoungShare = .5f;
        n.WorkingShare = .64f;
        n.Modifiers.Add(new ActiveModifier { Id = "war_economy", ExpiresDay = 200 });
        n.Modifiers.Add(new ActiveModifier { Id = "provincial_charters", ExpiresDay = 365 });
        n.GrandProjectModifierSlices = new()
        {
            new("project", new ReadOnlyDictionary<string,float>(new Dictionary<string,float>
                { ["output"] = .01f, ["Script_test"] = .125f }))
        };
        var book = n.TacticalDoctrine.Track(DoctrineSlots.Ground);
        book.Branch = "mn_primary";
        book.Known.AddRange(new[] { "mn_b", "mn_a", "mn_b", "MN_UNUSED" });
        book.Companion = new DoctrineTrack { Branch = "mn_companion", Known = new() { "mn_c" } };
        if (PoliticalPolicyCatalog.AllAgendas.FirstOrDefault() is { } agenda)
            n.Agenda = new PoliticalAgenda { Id = agenda.Id, DurationDays = 30 };
        c.Nations[1].YoungShare = .48f;
        c.Nations[1].WorkingShare = .63f;
        c.Nations[1].FormedNationId = "mn_union";
        c.Nations[1].UnionCohesion = .64f;
        TacticalDoctrines.BindHomes(c);
        return c;
    }

    private static void Compare(Campaign c, bool available, bool expectCustomRecipe = false)
    {
        var living = c.ActiveNations;
        foreach (var nation in living) NationalModifiers.Build(nation);
        var expected = living.Select(n => n.ModifierSlots.ToArray()).ToArray();
        var script = NationalModifiers.Of(c.Nations[0], "script_test");
        var table = NativeNationalModifiers.Prepare(living.Count);
        Check((table is not null) == available, "DLL availability");
        if (table is not null)
        {
            var ok = new NativeNationalModifiers.Worker().Build(table, living, 0, living.Count);
            Check(ok != expectCustomRecipe, "native batch status");
        }
        NativeNationalModifiers.BuildRange(table ?? NativeNationalModifiers.PrepareDaily(living.Count), living, 0, living.Count);
        for (int i = 0; i < living.Count; i++)
            for (int slot = 0; slot < NationalModifiers.Keys.Count; slot++)
            {
                var key = NationalModifiers.Keys[slot].Id;
                Exact(expected[i][slot], NationalModifiers.OfSlot(living[i], slot), $"nation={i} slot={key}");
                Exact(expected[i][slot], NationalModifiers.Of(living[i], key.ToUpperInvariant()), key);
            }
        Exact(script, NationalModifiers.Of(c.Nations[0], "script_test"), "script key");
    }

    private static Campaign Payments(bool native)
    {
        var c = World(.62f);
        NativeNationalModifiers.Enabled = native;
        var nation = c.Nations[0];
        nation.Stability = .63f;
        Campaign.StageOverdueOverride = static () => true;
        using var pass = NationalModifiers.TickStages(c).GetEnumerator();
        while (pass.MoveNext() && nation.ModifierTotals is null) { }
        Check(nation.ModifierTotals is not null, "budget yield after daily sum");
        var before = nation.Stability;
        var previously = NationalModifiers.Of(nation, "stability_weekly");
        nation.Government = "mn_changed";
        nation.AgendasActive = false;
        nation.LawsActive = false;
        nation.Parliament ??= new ParliamentState();
        nation.Parliament.PeaceMandateActive = true;
        NationalModifiers.Invalidate(nation);
        while (pass.MoveNext()) { }
        var weekly = NationalModifiers.Of(nation, "stability_weekly");
        Check(previously != weekly, "stacked government change took effect");
        Exact(Math.Clamp(before + weekly / 7f, EstateCouncil.Floor(c), .98f), nation.Stability,
            "payment uses the edited stack");
        return c;
    }

    private static void CompareMixedRanges(Campaign c)
    {
        // The middle range contains a script key and must fall back as a unit.
        // The last country uses empty books after two full worker buffers.
        var nations = new Nation[193];
        var expected = new float[nations.Length][];
        for (int i = 0; i < nations.Length; i++)
        {
            var n = nations[i] = new Nation { Id = i, Government = "mn_government", Ideology = "mn_ideology" };
            TacticalDoctrines.BindHome(c, n);
            if (i % 3 != 0)
                n.TacticalDoctrine.Tracks[DoctrineSlots.Ground] =
                    c.Nations[0].TacticalDoctrine.Track(DoctrineSlots.Ground).Clone();
            if (i == 145) n.Technologies.Add("mn_script");
            else if (i % 2 != 0) n.Technologies.Add("mn_beta");
            NationalModifiers.Build(n);
            expected[i] = n.ModifierSlots.ToArray();
            Array.Fill(n.ModifierSlots, float.NaN);
            NationalModifiers.Invalidate(n);
        }
        NativeNationalModifiers.BuildRange(NativeNationalModifiers.PrepareDaily(nations.Length), nations, 0, nations.Length);
        for (int i = 0; i < nations.Length; i++)
        {
            Check(nations[i].ModifierTotalsVersion == 2 && !nations[i].ModifierTotalsDirty,
                "one committed publication per country");
            for (int slot = 0; slot < expected[i].Length; slot++)
                Exact(expected[i][slot], nations[i].ModifierSlots[slot], $"mixed range nation={i} slot={slot}");
        }
        Exact(.3125f, NationalModifiers.Of(nations[145], "script_test"), "fallback range custom key");
    }

    private static void Exact(float expected, float actual, string label)
    {
        if (BitConverter.SingleToInt32Bits(expected) != BitConverter.SingleToInt32Bits(actual))
            throw new InvalidOperationException($"{label} {expected:R} vs {actual:R}");
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException("national modifiers " + message);
    }
}
