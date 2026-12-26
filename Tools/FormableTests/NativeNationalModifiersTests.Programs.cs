// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static partial class NativeNationalModifiersTests
{
    private static void ComparePrograms(bool native, bool v2)
    {
        try
        {
            ProgramDefinitions();
            var campaign = World(.5f);
            var nation = campaign.Nations[0];
            nation.GrandProjectModifierSlices = null;
            nation.HeadOfStateTrait = "mn_exec";
            nation.Cabinet["mn_supply"] = "DISTRIBUTE";
            nation.Cabinet["mn_budget"] = "audit";
            nation.Agenda = new PoliticalAgenda { Id = "mn_plan", DurationDays = 30 };
            nation.Laws.Clear();
            // The cabinet and adopted slots were deliberately inserted in
            // reverse catalogue order. Foreign entries do not select a law.
            nation.Laws["nation:mn_c"] = new AdoptedLaw { Id = "mn_changed_c" };
            nation.Laws["nation:mn_b"] = new AdoptedLaw { Id = "mn_changed_b" };
            nation.Laws["foreign:mn_a:QZB"] = new AdoptedLaw { Id = "mn_changed_c" };
            Compare(campaign, native);
            CheckProgramPath(campaign, v2);
            nation.Laws["nation:mn_a"] = new AdoptedLaw { Id = "removed_from_mod" };
            nation.Agenda.Completed = true;
            Compare(campaign, native);
            nation.LawsActive = false;
            nation.Agenda.Completed = false;
            Compare(campaign, native);
            nation.LawsActive = true;
            nation.Laws.Remove("nation:mn_a");
            // Live value edits on the same definition and then a replacement
            // minister with the same id must be visible to the next review.
            var executive = Rulers.TraitOf("mn_exec");
            executive.Modifiers["living_weekly"] = -.025f;
            Rulers.ActiveMinister(nation, "mn_supply").Modifiers["output"] = .1875f;
            Compare(campaign, native);
            using (var overlay = JsonDocument.Parse("""
                {"portfolios":{"mn_supply":{"options":{"distribute":{"modifiers":{"naval_speed":0.04}}}}}}
                """))
                Rulers.MergeCommon(overlay.RootElement, new List<string>());
            MergePrograms("""{"mn_changed_c":{"modifiers":{"output":0.4375}}}""");
            Compare(campaign, native);
            CheckProgramPath(campaign, v2);
            executive.Modifiers["script_cabinet"] = .25f;
            Compare(campaign, native);
            Exact(.25f, NationalModifiers.Of(nation, "script_cabinet"), "custom ruler term");
            CheckProgramPath(campaign, false);
            executive.Modifiers.Remove("script_cabinet");
            nation.Laws = new Dictionary<string, AdoptedLaw>(StringComparer.OrdinalIgnoreCase)
                { ["NATION:MN_B"] = new() { Id = "mn_changed_b" } };
            Compare(campaign, native);
            CheckProgramPath(campaign, false);
            NativeNationalModifiers.EnablePrograms = false;
            Compare(campaign, native);
            NativeNationalModifiers.EnablePrograms = true;
            var extra = Enumerable.Range(0, 65).ToDictionary(i => "mn_extra_" + i,
                i => new { category = "mn_extra_" + i, modifiers = new { stability_weekly = .00001 } });
            MergePrograms(JsonSerializer.Serialize(extra));
            Compare(campaign, native);
            if (native) Check(!NativeNationalModifiers.Prepare(1).UsesPrograms, "wide policy catalogue uses v1");
        }
        finally
        {
            NativeNationalModifiers.EnablePrograms = true;
            PoliticalPolicyCatalog.ResetCatalog();
            Rulers.ResetCatalog();
        }
    }

    private static void CheckProgramPath(Campaign campaign, bool expected)
    {
        var table = NativeNationalModifiers.Prepare(1);
        if (table is null) { Check(!expected, "missing programs host"); return; }
        var worker = new NativeNationalModifiers.Worker();
        Check(worker.Build(table, campaign.Nations, 0, 1), "government row");
        Check(worker.UsesPrograms == expected, "managed or native government path");
    }

    private static void MergePrograms(string text)
    {
        using var document = JsonDocument.Parse(text);
        var errors = new List<string>();
        PoliticalPolicyCatalog.MergeLaws(document.RootElement, errors);
        Check(errors.Count == 0, string.Join("; ", errors));
    }

    private static void ProgramDefinitions()
    {
        MergePrograms("""
            {
              "mn_base_a":{"category":"mn_a","default":true,"modifiers":{"output":10000000000}},
              "mn_base_b":{"category":"mn_b","default":true,"modifiers":{"output":5}},
              "mn_base_c":{"category":"mn_c","default":true,"modifiers":{"output":6}},
              "mn_changed_b":{"category":"mn_b","modifiers":{"output":-10000000000}},
              "mn_changed_c":{"category":"mn_c","modifiers":{"output":1}}
            }
            """);
        var errors = new List<string>();
        using var agenda = JsonDocument.Parse("""{"mn_plan":{"category":"mn_goals","modifiers":{"output":0.125}}}""");
        PoliticalPolicyCatalog.MergeAgendas(agenda.RootElement, errors);
        _ = Rulers.AllTraits;
        using var cabinet = JsonDocument.Parse("""
            {
              "traits":{"mn_exec":{"modifiers":{"output":10000000000,"living_weekly":0.001}}},
              "portfolios":{
                "mn_budget":{"options":{"audit":{"modifiers":{"output":-10000000000}}}},
                "mn_supply":{"options":{"distribute":{"modifiers":{"output":0.25}}}}
              }
            }
            """);
        Rulers.MergeCommon(cabinet.RootElement, errors);
        Check(errors.Count == 0, string.Join("; ", errors));
    }
}
