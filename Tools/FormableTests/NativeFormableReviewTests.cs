// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class NativeFormableReviewTests
{
    [TestSuite("--native-formable-review-only", IncludeInDefaultRun = false,
        Description = "Proclamation selectors, successor homelands, localized draft isolation and save continuity.")]
    public static void Run()
    {
        var old = (NativeFormableReview.Enabled, NativeKernelsLoader.SimulateUnavailableForTests,
            Campaign.StageOverdueOverride, Loc.Language);
        try
        {
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            NativeFormableReview.Enabled = true;
            Campaign.StageOverdueOverride = null;
            Require(NativeFormableReview.CompatibleLayout, "ABI layout");
            bool available;
            using (var batch = NativeFormableReview.Rent())
            {
                available = batch != null;
                if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                    Require(available, NativeKernelsLoader.Diagnostic);
                if (available)
                {
                    CompareSelectors(batch);
                    if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                        Require(batch.CanCheckHomeland, "homeland export");
                    if (batch.CanCheckHomeland) CompareControl(batch);
                }
            }
            CatalogueLifetime();
            JointCatalogue();
            CompareSaved();
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            using var unavailable = NativeFormableReview.Rent();
            Require(unavailable is null, "unavailable host");
            CompareSaved();
            Console.WriteLine($"PASS proclamation review native={available}, history, politics, cost, identities, " +
                "authored ground, restoration drafts, languages, forced pauses and save");
        }
        finally
        {
            (NativeFormableReview.Enabled, NativeKernelsLoader.SimulateUnavailableForTests,
                Campaign.StageOverdueOverride, Loc.Language) = old;
        }
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("proclamation review " + detail);
    }

    private static void AtDay(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(c, day * 24L);

    private static Campaign World()
    {
        var c = new Campaign(881915) { ScenarioId = "review" };
        for (int i = 0; i < 10; i++)
        {
            var n = c.AddNation(new Nation
            {
                Tag = "QR" + (char)('A' + i), MapIndex = 901 + i, Name = "Claimant " + i,
                Population = 2_000_000, Treasury = 100, Gdp = 100, Stability = .875f,
                Ideology = "liberalism", Government = "parliamentary_republic"
            });
            n.FoundedCultures.Add(i % 2 == 0 ? "czech" : "slovak");
            for (int j = 0; j < 2; j++)
            {
                var state = new ScenarioState
                {
                    Id = "nr_" + (i * 2 + j), MapIndex = 601 + i * 2 + j, NationMapIndex = n.MapIndex,
                    NationId = n.Tag, Population = 1_000_000, Name = "Region " + i
                };
                state.PopulationGroups.Add(new PopulationGroup
                    { Culture = n.FoundedCultures[0], Religion = "catholic", Size = 1_000_000 });
                c.States.Add(state);
            }
        }
        var original = c.AddNation(new Nation { Tag = "CZE", Name = "Czechia", MapIndex = 911 });
        var states = Enumerable.Range(0, 40).Select(i => (ushort)(601 + i % 20)).ToArray();
        var owners = Enumerable.Range(0, 40).Select(i => (ushort)(901 + i % 20 / 2)).ToArray();
        c.AttachProvinceTopology(ProvinceTopology.Build(states, owners, 20, 2, _ => false));
        c.ScenarioTerritories[original.Tag] = Enumerable.Range(1, c.ProvinceMap.ProvinceCount)
            .Where(p => c.ProvinceMap.ProvinceToState[p] == 601).ToArray();
        Require(c.ScenarioTerritories[original.Tag].Length > 0, "homeland fixture");
        c.Defines.AiFormableEarliestDay = 0;
        c.Defines.AiFormableReviewDays = 1;
        c.Defines.AiFormableMinimumScore = .1f;
        c.ConfigureSinglePlayer(9);
        AtDay(c, 2012);
        return c;
    }

    private static FormableNation Project(int i) =>
        new("proposal_" + i, "Project", "Review", new[] { "qra" }, Array.Empty<string>(), Array.Empty<int>(),
            .875f, .125f, 0, 0, Array.Empty<string>(), Array.Empty<string>(), "")
        { AiFoundation = true };

    private static FormableNation[] Projects()
    {
        var family = DemographyCatalog.Culture("czech")?.Group ?? "";
        var faith = DemographyCatalog.FaithOf("czech").FirstOrDefault().Religion ?? "";
        var proposals = new List<FormableNation>
        {
            Project(0), Project(1) with { AiFoundation = false }, Project(2) with { AliasOf = "proposal_0" },
            Project(3) with { Supersedes = new[] { "OLD" } },
            Project(4) with { MinimumStability = MathF.BitIncrement(.875f) },
            Project(5) with { CostShare = MathF.BitIncrement(.125f) },
            Project(6) with { RequiredGovernment = new[] { "PARLIAMENTARY_REPUBLIC" } },
            Project(7) with { RequiredIdeology = new[] { "LIBERALISM" } },
            Project(8) with { Restores = "CZE" }, Project(9) with { Restores = "QRA" },
            Project(10) with { EligibleTags = new[] { "czech" } },
            Project(11) with { EligibleTags = [], EligibleCultures = new[] { "CZECH" } },
            Project(12) with { EligibleTags = [], EligibleCultureGroups = new[] { family } },
            Project(13) with { EligibleTags = [], EligibleReligions = new[] { faith } },
            Project(14) with { EligibleTags = [], EligibleReligions = new[] { "lutheran", "orthodox" } },
            Project(15) with { RequiredGovernment = new[] { "liberalism" } }
        };
        proposals.AddRange(FormableNations.All);
        return proposals.ToArray();
    }

    private static void CompareSelectors(NativeFormableReview batch)
    {
        var c = World();
        var projects = Projects();
        var first = c.Nations[0];
        bool Check(Nation founder, float cash)
        {
            int count = batch.Select(c, founder, projects, cash);
            Require(count >= 0, "native catalogue entry");
            int next = 0;
            bool restored = false;
            for (int i = 0; i < projects.Length; i++)
            {
                if (!FormableProclamationAi.CanConsider(c, founder, projects[i], cash)) continue;
                Require(next < count && batch.IndexAt(next++) == i, "ordered selectors at " + projects[i].Id);
                restored |= i == 8;
            }
            Require(next == count, "no extra projects");
            return restored;
        }
        Require(Check(first, 12.5f), "own primary culture");
        first.FormedNationHistory.Add("PROPOSAL_0");
        first.FormedNationId = "old";
        Check(first, 12.5f);
        first.FormedNationId = "";
        first.FoundedCultures.Clear();
        first.SecededFromId = 2;
        c.Defines.RestorationGroundShare = .5f;
        Require(Check(first, 100), "exactly half the resident population");
        c.Defines.RestorationGroundShare = MathF.BitIncrement(.5f);
        Require(!Check(first, 100), "just below the residence threshold");
        c.States[1].ParentMapIndex = 601;
        Require(Check(first, 100), "a split region still belongs to the old homeland");
        foreach (var nation in c.Nations)
            foreach (float cash in new[] { 0f, .0005f, MathF.BitDecrement(12.5f), 12.5f, 100f })
                Check(nation, cash);
        first.FormedNationHistory = new HashSet<string>(StringComparer.Ordinal) { "PROPOSAL_0", "proposal_6" };
        Check(first, 12.5f);
        first.FormedNationHistory = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Require(batch.Select(c, first, projects, float.NaN) < 0, "invalid cash falls back");
        batch.Invalidate();
        projects[0] = projects[0] with { CostShare = float.PositiveInfinity };
        Require(batch.Select(c, first, projects, 100f) < 0, "invalid mod share falls back");
    }

    private static void CompareControl(NativeFormableReview batch)
    {
        var c = World();
        var founder = c.Nations[0];
        var definition = Draft(c);
        var original = c.ScenarioTerritories["CZE"][0];
        var foreign = Enumerable.Range(1, c.ProvinceMap.ProvinceCount)
            .First(p => c.ProvinceMap.ProvinceToNation[p] == c.Nations[1].MapIndex);
        c.ScenarioTerritories["CZE"] = new[] { original, foreign, original };
        definition = definition with { RequiredShare = .5f };
        Require(!batch.InsufficientControl(c, founder, definition), "half controlled");
        var higher = definition with { RequiredShare = MathF.BitIncrement(.5f) };
        Require(batch.InsufficientControl(c, founder, higher), "duplicate provinces counted once");
        c.ProvinceMap.WaterByProvince[foreign] = true;
        Require(!batch.InsufficientControl(c, founder, higher), "water ignored");
        c.ProvinceController[original] = (ushort)c.Nations[1].MapIndex;
        Require(batch.InsufficientControl(c, founder, definition), "occupation removes controlled ground");
        Require(!batch.InsufficientControl(c, founder, definition with { PeacefulAccession = true }) &&
            !batch.InsufficientControl(c, founder, definition with { SubjectIntegration = true }),
            "treaty participation remains a live assessment");
        c.ScenarioTerritories["CZE"] = new[] { original, c.ProvinceMap.ProvinceCount + 1 };
        Require(!batch.InsufficientControl(c, founder, definition), "unresolved geography uses host");
        c.ScenarioTerritories["CZE"] = new[] { original };
        c.ProvinceController[original] = (ushort)founder.MapIndex;
        Require(!batch.InsufficientControl(c, founder, definition), "peace returns control");
    }

    private static FormableNation Draft(Campaign campaign)
    {
        var results = new List<FormableNation>();
        FormableRestorations.AppendForReview(campaign, results);
        return results.Single(d => d.Id == "restore_cze");
    }

    private static void CatalogueLifetime()
    {
        var c = World();
        var original = Draft(c);
        Require(!ReferenceEquals(original, Draft(World())), "separate campaign drafts");
        AtDay(c, c.ElapsedDays + 1);
        Require(ReferenceEquals(original, Draft(c)), "reuse untouched unpublished draft");
        var language = Loc.Language;
        Loc.Language = language == "russian" ? "english" : "russian";
        var localized = Draft(c);
        Require(!ReferenceEquals(original, localized) &&
            localized.Description == FormableRestorations.Find(c, localized.Id)?.Description, "live language change");
        Loc.Language = language;
        var published = FormableRestorations.In(c).Single(d => d.Id == original.Id);
        published.RequiredTags[0] = "edited by caller";
        published.EligibleCultures[0] = "edited by caller";
        AtDay(c, c.ElapsedDays + 1);
        var fresh = Draft(c);
        Require(fresh.RequiredTags[0] == "CZE" && fresh.EligibleCultures[0] != "edited by caller",
            "published arrays never become tomorrow's drafts");
        var previous = DemographyCatalog.PrimaryCultures("CZE").ToArray();
        try
        {
            DemographyCatalog.Declare("CZE", new[] { "slovak", "czech" });
            AtDay(c, c.ElapsedDays + 1);
            Require(Draft(c).EligibleCultures.SequenceEqual(new[] { "slovak", "czech" }), "changed primary cultures");
        }
        finally { DemographyCatalog.Declare("CZE", previous); }
        c.Defines.RestorationCostShare += .1f;
        AtDay(c, c.ElapsedDays + 1);
        Require(Draft(c).CostShare == c.Defines.RestorationCostShare, "changed restoration rules");
    }

    private static void JointCatalogue()
    {
        var c = World();
        var authored = FormableNations.All.Where(d => d.AiFoundation && (d.PeacefulAccession || d.SubjectIntegration)).ToArray();
        var selected = new List<FormableNation>();
        var draft = Draft(c);
        PeacefulFormationAi.CollectDefinitions(c, selected);
        Require(authored.Length != 0 && selected.SequenceEqual(authored), "authored joint projects in catalogue order");
        AtDay(c, c.ElapsedDays + 1);
        Require(ReferenceEquals(draft, Draft(c)), "joint review leaves private drafts unpublished");
        var published = (FormableNation[])FormableRestorations.In(c);
        int index = Array.FindIndex(published, d => d.Id == "restore_cze");
        published[index] = published[index] with { PeacefulAccession = true };
        PeacefulFormationAi.CollectDefinitions(c, selected);
        Require(selected.SequenceEqual(authored.Append(published[index])), "published accession appended after authored projects");
        published[index] = published[index] with { PeacefulAccession = false, SubjectIntegration = true };
        PeacefulFormationAi.CollectDefinitions(c, selected);
        Require(selected.SequenceEqual(authored.Append(published[index])), "published subject integration");
        published[index] = published[index] with { AiFoundation = false };
        PeacefulFormationAi.CollectDefinitions(c, selected);
        Require(selected.SequenceEqual(authored), "caller can disable the AI project");
    }

    private static void CompareSaved()
    {
        var source = World();
        var save = SaveSystem.ExportNetworkSnapshot(source, "review");
        Campaign Run(bool enabled, bool paused)
        {
            var result = SaveSystem.ImportNetworkSnapshot(save, "review");
            Require(result.Success, result.Warning);
            var c = result.Campaign;
            c.AttachProvinceTopology(source.ProvinceMap.CloneForOverrides());
            NativeFormableReview.Enabled = enabled;
            if (!paused) FormableProclamationAi.Tick(c);
            else
            {
                Campaign.StageOverdueOverride = static () => true;
                using var first = FormableProclamationAi.TickStages(c).GetEnumerator();
                Require(first.MoveNext(), "suspend after catalogue preparation");
                c.Nations[0].Treasury = 0;
                c.Nations[1].FoundedCultures.Add("czech");
                c.Nations[2].IsHuman = true;
                FormableProclamationAi.Tick(World());
                while (first.MoveNext()) { }
                Campaign.StageOverdueOverride = null;
            }
            Require(c.Nations.Any(n => n.DecisionAvailableDay.ContainsKey(FormableProclamationAi.ReviewKey)), "AI reviewed");
            return c;
        }
        foreach (bool paused in new[] { false, true })
        {
            var expected = Run(false, paused);
            var actual = Run(true, paused);
            Require(CampaignFingerprint.Of(expected) == CampaignFingerprint.Of(actual) &&
                expected.Random.State == actual.Random.State, "saved campaign and continuation");
        }
    }
}
