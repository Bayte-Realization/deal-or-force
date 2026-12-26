// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class NativeResearchWeekTests
{
    [TestSuite("--native-research-week-only", IncludeInDefaultRun = false,
        Description = "Weekly research survey, ordered practice, discoveries and live changes at a budget yield.")]
    public static void Run()
    {
        var oldEnabled = NativeResearchWeek.Enabled;
        var oldMissing = NativeKernelsLoader.SimulateUnavailableForTests;
        var oldBudget = Campaign.StageOverdueOverride;
        try
        {
            NativeResearchWeek.Enabled = true;
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            // Drive the unconditional four-country boundary. The frame clock
            // can otherwise request an earlier yield on a busy test machine.
            Campaign.StageOverdueOverride = static () => false;
            var available = NativeKernelsLoader.TryOptionalExport(NativeKernelsLoader.CapAbiV1Base,
                "dof_research_survey_v1", out _);
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                Require(available, NativeKernelsLoader.Diagnostic);
            Require(NativeResearchWeek.CompatibleLayout, "ABI layout");
            Define();
            TestBonusOrder();
            TestSurvey(available);
            TestPractice(available);
            DiscoveryModifiers(false);
            DiscoveryModifiers(true);
            var expected = Week(false, false);
            var actual = Week(true, false);
            Compare(expected, actual, "direct settlement");
            expected = Week(false, true);
            actual = Week(true, true);
            Compare(expected, actual, "changed armies, projects and trade after pause");

            var disabled = Day(false);
            var enabled = Day(true);
            Compare(disabled, enabled, "full day and unbounded discovery");
            Require(enabled.Nations[0].HasTechnology("rw_project"), "discovery was applied");
            ContinueAfterSnapshot(enabled);
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            TestSurvey(false);
            Compare(disabled, Day(true), "missing library");
            Console.WriteLine($"PASS research week native={available}, surveys, practice order, discoveries and live edits");
        }
        finally
        {
            NativeResearchWeek.Enabled = oldEnabled;
            NativeKernelsLoader.SimulateUnavailableForTests = oldMissing;
            Campaign.StageOverdueOverride = oldBudget;
            TechnologyCatalog.ResetCatalog();
        }
    }

    private static void Define()
    {
        using var doc = JsonDocument.Parse("""
            {"rw_defence":{"category":"military","cost":9},
             "rw_shipping":{"category":"logistics","cost":17},
             "rw_machinery":{"category":"industry","icon":"icon_good_machinery","cost":31},
             "rw_school":{"category":"society","cost":8},
             "rw_other":{"category":"industry","icon":"unmapped","cost":13},
             "rw_project":{"category":"industry","cost":2,"effects":{"construction_speed":0.25}}}
            """);
        var errors = new List<string>();
        TechnologyCatalog.Merge(doc.RootElement, errors);
        Require(errors.Count == 0, string.Join("; ", errors));
    }

    private static void TestBonusOrder()
    {
        var n = new Nation();
        n.Technologies.AddRange(new[] { "rw_defence", "rw_school", "rw_machinery" });
        var a = TechnologyCatalog.Of("rw_defence");
        var b = TechnologyCatalog.Of("rw_school");
        var c = TechnologyCatalog.Of("rw_machinery");
        try
        {
            foreach (var key in new[] { "Deterrence", "rw_custom_mod" })
            {
                a.Effects[key] = 16_777_216f;
                b.Effects[key] = -16_777_216f;
                c.Effects[key] = .25f;
            }
            Exact(.25f, ResearchSystem.Bonus(n, "deterrence"), "ordered built-in bonus");
            Exact(.25f, ResearchSystem.Bonus(n, "RW_CUSTOM_MOD"), "script bonus");
            n.Technologies.Add("RW_MACHINERY");
            Exact(.5f, ResearchSystem.Bonus(n, "Deterrence"), "second grant in ordered bonus");
            Exact(.5f, ResearchSystem.Bonus(n, "rw_custom_mod"), "second scripted grant");
            Exact(0f, ResearchSystem.Bonus(n, "missing"), "absent bonus");
        }
        finally
        {
            a.Effects.Clear();
            b.Effects.Clear();
            c.Effects.Clear();
        }
    }

    private static Campaign World(bool extra)
    {
        var c = ExclaveSupplyTests.Rack();
        c.Defines.ResearchBasePerWeek = 10f;
        c.Defines.ResearchUseShare = .25f;
        c.Defines.ResearchUseCeiling = .20f;
        c.States[0].Buildings[BuildingKind.CivilianIndustry] = 2;
        if (extra)
            for (int i = 2; i < 7; i++)
                c.AddNation(new Nation { Tag = "RW" + i, MapIndex = 100 + i,
                    Population = 10_000, Gdp = i * 7f + .5f });
        foreach (var n in c.Nations)
        {
            n.Technologies.AddRange(new[] { "rw_shipping", "rw_school", "rw_machinery", "rw_defence",
                "RW_DEFENCE", "rw_other" });
            n.CurrentResearch = "rw_project";
            n.TechnologyFamiliarity["rw_shipping"] = 17f * .20f;
            n.TechnologyFamiliarity["rw_defence"] = 1.64f;
        }
        MarketSystem.Seed(c);
        EconomySystem.CalibrateOutput(c);
        foreach (var n in c.Nations)
            n.Market.TryAdd(Commodity.Machinery, new MarketQuote { Commodity = Commodity.Machinery });
        DomesticCrisesTests.Day(c, ResearchSystem.WeeklySlot);
        return c;
    }

    private static void TestSurvey(bool available)
    {
        var c = World(true);
        var week = new NativeResearchWeek();
        var output = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        c.Nations[0].Gdp = 1f;
        c.Nations[1].Gdp = 16_777_216f;
        c.Nations[2].Gdp = -1f;
        c.Nations[3].Technologies.Clear();
        Require(week.TrySurvey(c, output, out var world) == available, "survey loader status");
        if (!available) return;
        float expected = 0f, learned = 0f;
        foreach (var nation in c.Nations)
        {
            if (nation.Gdp <= 0f) continue;
            expected += nation.Gdp;
            if (nation.HasTechnology("rw_defence")) learned += nation.Gdp;
        }
        Exact(expected, world, "world GDP");
        Exact(learned, output["RW_DEFENCE"], "duplicate grant GDP");
        Require(!week.TryLearned(c, 3, "rw_defence", out _), "paused survey cannot reuse stale GDP");
        c.Nations[4].Gdp = 0f;
        c.Nations[4].Population = 0;
        c.Nations[4].Technologies.Add("retired_unknown_id");
        output.Clear();
        Require(week.TrySurvey(c, output, out _) && !output.ContainsKey("retired_unknown_id"),
            "an unpopulated country with zero output does not participate");
        c.Nations[3].Technologies.Add("unknown_live_id");
        output.Clear();
        Require(!week.TrySurvey(c, output, out _) && output.Count == 0, "unknown mod ID falls back as a whole");
    }

    private static void TestPractice(bool available)
    {
        if (!available) return;
        var a = World(false);
        var b = World(false);
        var week = new NativeResearchWeek();
        var output = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        Require(week.TrySurvey(b, output, out _), "practice survey");
        foreach (var points in new[] { 10f, 4.875f, 0f, float.NaN, 400f })
        {
            foreach (var c in new[] { a, b })
            {
                c.Armies[0].BattleId = 0;
                c.Nations[0].Market[Commodity.Machinery].Exports = 1f;
            }
            var expected = ResearchSystem.ApplyFieldUse(a, a.Nations[0], points);
            Require(week.TryPractice(b, b.Nations[0], 0, points, out var actual), "practice status");
            Exact(expected, actual, "practice points with a full ceiling");
            Compare(a, b, "active practice");
        }
        TechnologyCatalog.Of("rw_school").Category = "military";
        try
        {
            var expected = ResearchSystem.ApplyFieldUse(a, a.Nations[0], 12f);
            Require(week.TryPractice(b, b.Nations[0], 0, 12f, out var spent), "live category status");
            Exact(expected, spent, "in-place category edit");
            Compare(a, b, "live category");
        }
        finally { TechnologyCatalog.Of("rw_school").Category = "society"; }
        Define();
        Require(!week.TryPractice(b, b.Nations[0], 0, 12f, out _), "catalogue overlay retires an older snapshot");
    }

    private static Campaign Week(bool enabled, bool edit)
    {
        NativeResearchWeek.Enabled = enabled;
        var c = World(true);
        using var pass = ResearchSystem.TickStages(c).GetEnumerator();
        Require(pass.MoveNext() && c.Nations[2].HasTechnology("rw_project") &&
            !c.Nations[3].HasTechnology("rw_project"), "yield before fourth country");
        if (edit)
        {
            var n = c.Nations[3];
            c.Armies[0].NationId = n.Id;
            c.Armies[0].BattleId = 0;
            n.Market[Commodity.Machinery].Exports = 3f;
            n.TechnologyFamiliarity.Remove("rw_shipping");
            n.Technologies.Remove("rw_defence");
            n.Gdp = 7_000f;
            c.Defines.ResearchUseShare = .515f;
        }
        while (pass.MoveNext()) { }
        if (edit) Require(ResearchSystem.Familiarity(c.Nations[3], "rw_shipping") > 0, "live shipment");
        return c;
    }

    private static void DiscoveryModifiers(bool enabled)
    {
        NativeResearchWeek.Enabled = enabled;
        var c = World(false);
        c.SetPlayer(0);
        var owner = c.Nations[0];
        const string key = "construction_speed";
        float initial = NationalModifiers.Factor(owner, key);
        ResearchSystem.Tick(c);
        float current = NationalModifiers.Factor(owner, key);
        Require(owner.HasTechnology("rw_project") && MathF.Abs(current - initial - .25f) < .00001f,
            "same-day construction effect after a discovery");

        var restored = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, "research"), "research");
        Require(restored.Success, restored.Warning);
        restored.Campaign.AttachProvinceTopology(c.ProvinceMap.CloneForOverrides());
        Exact(current, NationalModifiers.Factor(restored.Campaign.Nations[0], key), "same-day save and restore");
    }

    private static Campaign Day(bool enabled)
    {
        NativeResearchWeek.Enabled = enabled;
        var c = World(false);
        c.SetPlayer(0);
        c.IsPaused = false;
        DomesticCrisesTests.Day(c, ResearchSystem.WeeklySlot - 1);
        c.TickDay();
        Require(c.SimulationFault.Length == 0 && c.ElapsedDays == ResearchSystem.WeeklySlot,
            "full unbounded research day");
        return c;
    }

    private static void ContinueAfterSnapshot(Campaign source)
    {
        var saved = SaveSystem.ExportNetworkSnapshot(source, "research");
        Campaign Restore()
        {
            var result = SaveSystem.ImportNetworkSnapshot(saved, "research");
            Require(result.Success, result.Warning);
            var back = result.Campaign;
            back.AttachProvinceTopology(source.ProvinceMap.CloneForOverrides());
            Require(back.Nations[0].HasTechnology("rw_project"), "saved discovery");
            foreach (var (id, value) in source.Nations[0].TechnologyFamiliarity)
                Exact(value, back.Nations[0].TechnologyFamiliarity[id], "saved familiarity " + id);
            DomesticCrisesTests.Day(back, ResearchSystem.WeeklySlot + 7);
            return back;
        }
        var managed = Restore();
        var candidate = Restore();
        NativeResearchWeek.Enabled = false;
        ResearchSystem.Tick(managed);
        NativeResearchWeek.Enabled = true;
        ResearchSystem.Tick(candidate);
        Compare(managed, candidate, "following week after restore");
    }

    private static void Compare(Campaign expected, Campaign actual, string label)
    {
        Require(expected.Random.State == actual.Random.State, label + " RNG");
        Require(CampaignFingerprint.Of(expected) == CampaignFingerprint.Of(actual), label + " fingerprint");
        foreach (var nation in expected.Nations)
        {
            var other = actual.NationById(nation.Id);
            Require(nation.Technologies.SequenceEqual(other.Technologies), label + " acquired order");
            Require(nation.TechnologyFamiliarity.Keys.SequenceEqual(other.TechnologyFamiliarity.Keys),
                label + " familiarity order");
            foreach (var (id, value) in nation.TechnologyFamiliarity)
                Exact(value, other.TechnologyFamiliarity[id], label + " " + id);
            Exact(nation.ResearchPerWeek, other.ResearchPerWeek, label + " points");
        }
    }

    private static void Exact(float expected, float actual, string label)
    {
        if (BitConverter.SingleToInt32Bits(expected) != BitConverter.SingleToInt32Bits(actual))
            throw new InvalidOperationException($"{label} {expected:R} vs {actual:R}");
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("research week " + detail);
    }
}
