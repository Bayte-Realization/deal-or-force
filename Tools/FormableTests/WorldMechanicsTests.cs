using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

/// <summary>
/// The World mechanics screen's ground: every switch the campaign has is described and placed, reads what its own
/// system does (a switch bound to a define, three systems that run unless switched off), the ready sets hold
/// together, a choice reaches the world through SetFeature and nothing else, and a switch that decides how the world
/// is built goes in before its history. Until 2 December the switches had no names on any screen, three of them
/// (union cohesion, the demographic cycle, crisis diplomacy) changed nothing, and an off switch could be read as on.
/// </summary>
static class WorldMechanicsTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("FAIL world mechanics: " + label);
        Console.WriteLine("PASS world mechanics: " + label);
    }

    [TestSuite("--world-mechanics-only", IncludeInDefaultRun = true,
        Description = "Mechanics catalogue and its words, what each switch reads, ready sets, the plan put into a world, and start switches.")]
    public static void Run()
    {
        MechanicCatalogue.ResetCatalog();
        MechanicPresets.ResetCatalog();
        Catalogue();
        Words();
        Readings();
        Sets();
        Plan();
        StartSwitches();
        Defaults();
    }

    /// <summary>A choice made a mod's or a scenario's own: written where the game reads it, merged into what is there.</summary>
    private static void Defaults()
    {
        var defines = MechanicDefaults.MergeIntoDefines(null, new Dictionary<string, bool> { ["aviation"] = false, ["Elections"] = true });
        using (var doc = System.Text.Json.JsonDocument.Parse(defines))
        {
            var features = doc.RootElement.GetProperty("Features");
            Check(!features.GetProperty("aviation").GetBoolean() && features.GetProperty("elections").GetBoolean(),
                "a mod's mechanics file is a defines file whose Features name each switch true or false");
            var read = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, bool>>(features.GetRawText())!;
            var probe = new Campaign(20261202);
            MechanicFeatures.Merge(probe.Defines.Features, read);
            Check(!probe.FeatureEnabled("aviation") && MechanicCatalogue.IsOn(probe, "elections"),
                "the game reads it as the mod's starting switches");
        }
        var merged = MechanicDefaults.MergeIntoDefines("// the author's note\n{ \"WarWearinessMonthly\": 0.5, \"Features\": { \"navy\": false } }",
            new Dictionary<string, bool> { ["aviation"] = false });
        Check(merged.Contains("\"WarWearinessMonthly\": 0.5") && merged.Contains("\"navy\": false") && merged.Contains("\"aviation\": false"),
            "writing again keeps the file's other defines and the switches it named before");

        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dof-mechanics-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = MechanicDefaults.SaveToMod(root, new Dictionary<string, bool> { ["aviation"] = false });
            MechanicDefaults.SaveToMod(root, new Dictionary<string, bool> { ["navy"] = false });
            var text = System.IO.File.ReadAllText(path);
            Check(path.Replace('\\', '/').EndsWith(MechanicDefaults.ModFile) && text.Contains("\"aviation\": false") && text.Contains("\"navy\": false") &&
                  System.IO.File.Exists(path + ".bak"),
                "saving to a mod writes common/defines/90_world_mechanics.json, merges a second save and keeps a backup");

            var scenarioDir = System.IO.Path.Combine(root, "scenarios", "my_age");
            System.IO.Directory.CreateDirectory(scenarioDir);
            var manifestPath = System.IO.Path.Combine(scenarioDir, "scenario.json");
            System.IO.File.WriteAllText(manifestPath,
                "{ \"id\": \"my_age\", \"name\": \"My age\", \"disabled_features\": [\"aviation\", \"drones\"], \"era_features\": { \"nukes\": \"unavailable\" } }");
            MechanicDefaults.SaveToScenario(root, manifestPath, new Dictionary<string, bool> { ["aviation"] = true, ["organizations"] = false });
            Check(ScenarioManifestLoader.TryParseFile(manifestPath, out var manifest, out var errors) && errors.Count == 0,
                "the scenario manifest still reads after its mechanics are written: " + string.Join("; ", errors ?? new List<string>()));
            var states = EraFeatureRegistry.Resolve(manifest.DisabledFeatures, manifest.EraFeatures, new List<string>());
            Check(states["aviation"] == EraFeatureState.Available && states["organizations"] == EraFeatureState.Unavailable &&
                  states["drones"] == EraFeatureState.Unavailable && states["nuclear_strikes"] == EraFeatureState.Unavailable &&
                  !manifest.DisabledFeatures.Contains("aviation"),
                "saving to a scenario writes its era features, keeps what it said of the rest, and takes the switch out of disabled_features");
            var start = MechanicDefaults.ScenarioStartSwitches(manifest);
            Check(start is { Count: 1 } && start.TryGetValue("organizations", out var orgs) && !orgs,
                "of a scenario's era features, the ones that decide how the world is built are its start switches");
            var outside = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dof-not-mine-" + Guid.NewGuid().ToString("N") + ".json");
            System.IO.File.WriteAllText(outside, "{}");
            var refused = false;
            try { MechanicDefaults.SaveToScenario(root, outside, new Dictionary<string, bool> { ["navy"] = false }); }
            catch (System.IO.InvalidDataException) { refused = true; }
            finally { System.IO.File.Delete(outside); }
            Check(refused, "a scenario outside the mod being edited is not written from the mechanics window");

            var world = ScenarioCatalog.CreateBaseCampaign(20261202, "", null, start);
            Check(world.Organizations.Count == 0 && world.StartChoices is null && !MechanicPlan.Baseline(world, "organizations"),
                "a scenario that does without organizations lays its history without them, and that is the scenario's own, not a player's");
        }
        finally
        {
            if (System.IO.Directory.Exists(root)) System.IO.Directory.Delete(root, true);
        }
    }

    /// <summary>The switches the code knows besides the tables: they too must be on the screen.</summary>
    private static readonly string[] OwnRuleSwitches = { "diseases_and_disasters", "world_situations", "grand_projects", "warfare", "diplomacy" };

    private static void Catalogue()
    {
        var errors = new List<string>();
        MechanicCatalogue.ResetCatalog(errors);
        Check(errors.Count == 0, "common/mechanics reads without complaint: " + string.Join("; ", errors));
        var world = new Campaign(20261202);
        var known = MechanicCatalogue.Known(world);
        var wanted = MechanicFeatures.BuiltIns
            .Concat(MechanicFeatures.DefineDefaults().Keys)
            .Concat(world.Defines.Features.Keys)
            .Concat(OwnRuleSwitches)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(id => MechanicCatalogue.Find(id)?.Hidden != true)
            .ToList();
        var undescribed = wanted.Where(id => MechanicCatalogue.Find(id) is null).ToList();
        Check(undescribed.Count == 0, "every switch of the game is placed in common/mechanics: missing " + string.Join(", ", undescribed));
        Check(wanted.All(id => known.Any(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase))),
            $"the screen lists every switch ({known.Count} of them)");
        Check(known.All(e => MechanicCatalogue.GroupOf(e.Group) is not null), "every switch stands in a group the screen has");
        Check(known.All(e => e.Id != "world_order_emergency"), "a switch that only sets the music is not offered as a mechanic");
        var ids = new HashSet<string>(known.Select(e => e.Id), StringComparer.OrdinalIgnoreCase);
        var badNeeds = known.SelectMany(e => e.Requires.Where(need => !ids.Contains(need)).Select(need => e.Id + "→" + need)).ToList();
        Check(badNeeds.Count == 0, "every switch a mechanic needs is itself on the screen: " + string.Join(", ", badNeeds));
        // No mechanic may need itself through a chain: the warning would never be answerable.
        bool Reaches(string from, string to, HashSet<string> seen) =>
            MechanicCatalogue.Find(from)?.Requires.Any(need => need == to || (seen.Add(need) && Reaches(need, to, seen))) == true;
        var loops = known.Where(e => Reaches(e.Id, e.Id, new HashSet<string>())).Select(e => e.Id).ToList();
        Check(loops.Count == 0, "no mechanic needs itself through others: " + string.Join(", ", loops));
        var atStart = known.Where(e => e.AtStart).Select(e => e.Id).OrderBy(id => id).ToArray();
        Check(atStart.SequenceEqual(new[] { "de_facto_factions", "land_arrangements", "organizations" }),
            "the switches read only while the world is built are marked so: " + string.Join(", ", atStart));
    }

    private static void Words()
    {
        var language = Loc.Language;
        try
        {
            var world = new Campaign(20261202);
            foreach (var lang in new[] { "english", "russian" })
            {
                Loc.Language = lang;
                var known = MechanicCatalogue.Known(world);
                var unnamed = known.Where(e => !Loc.Has("feature." + e.Id + ".name")).Select(e => e.Id).ToList();
                Check(unnamed.Count == 0, $"every mechanic has a name in {lang}: missing " + string.Join(", ", unnamed));
                var undescribed = known.Where(e => e.Description.Length == 0).Select(e => e.Id).ToList();
                Check(undescribed.Count == 0, $"every mechanic says what it adds in {lang}: missing " + string.Join(", ", undescribed));
                var groups = MechanicCatalogue.Groups.Where(g => known.Any(e => e.Group == g.Id)).ToList();
                Check(lang == "english" || groups.All(g => Loc.Get(g.Name) != g.Name), $"every group's name is translated in {lang}");
                Check(lang == "english" || MechanicPresets.All.All(p => Loc.Get(p.Name) != p.Name && Loc.Get(p.Description) != p.Description),
                    $"every ready set's name and description are translated in {lang}");
            }
            Loc.Language = "russian";
            Check(ScriptVocabulary.FeatureName("warfare") == "Передача занятых земель союзникам",
                "the switch named warfare is named for what it does, handing occupied land to allies");
        }
        finally { Loc.Language = language; }
    }

    private static void Readings()
    {
        var world = new Campaign(20261202);
        // A switch bound to a define runs by its define until somebody declares it; FeatureEnabled says off.
        world.Defines.ElectionsEnabled = true;
        Check(!world.FeatureEnabled("elections") && MechanicCatalogue.IsOn(world, "elections"),
            "elections read as on while their define runs them, though nobody declared the switch");
        world.Defines.ElectionsEnabled = false;
        Check(!MechanicCatalogue.IsOn(world, "elections"), "and as off when the define is off");
        world.Defines.ElectionsEnabled = true;
        Check(MechanicCatalogue.IsOn(world, "diseases_and_disasters") == DiseasesAndDisasters.IsEnabled(world) &&
              MechanicCatalogue.IsOn(world, "world_situations") == WorldSituations.IsEnabled(world) &&
              MechanicCatalogue.IsOn(world, "grand_projects") == GrandProjects.IsEnabled(world),
            "the three systems that run unless switched off read as their own systems decide");
        Check(MechanicCatalogue.IsOn(world, "diplomacy") && !world.FeatureEnabled("diplomacy"),
            "calls to war read as on while undeclared, as the two systems that use them treat it");
        world.SetFeature("diseases_and_disasters", false);
        Check(!MechanicCatalogue.IsOn(world, "diseases_and_disasters") && !DiseasesAndDisasters.IsEnabled(world),
            "switching disasters off is read back as off");

        // The three switches whose systems asked a binding that was never written now answer to them.
        foreach (var id in new[] { "union_cohesion", "demographic_cycle", "crisis_ladder" })
        {
            var probe = new Campaign(20261202);
            Check(MechanicFeatures.OnUnlessOff(probe, id), $"{id} runs in a world nobody switched");
            probe.SetFeature(id, false);
            Check(!MechanicFeatures.OnUnlessOff(probe, id), $"{id} stops when switched off");
            probe.Defines.Features.Remove(id);
            probe.FeatureOverrides.Remove(id);
            Check(MechanicFeatures.OnUnlessOff(probe, id), $"{id} keeps running in a save whose table predates it");
        }
    }

    private static void Sets()
    {
        var errors = new List<string>();
        MechanicPresets.ResetCatalog(errors);
        Check(errors.Count == 0, "common/mechanic_presets reads without complaint: " + string.Join("; ", errors));
        Check(MechanicPresets.All.Count >= 6 && MechanicPresets.All[0].Id == MechanicPresets.ScenarioOwn && MechanicPresets.All[0].Features.Count == 0,
            "the ready sets begin with the scenario's own, which changes nothing");
        var world = new Campaign(20261202);
        var ids = new HashSet<string>(MechanicCatalogue.Known(world).Select(e => e.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var preset in MechanicPresets.All)
        {
            var unknown = preset.Features.Keys.Where(id => !ids.Contains(id)).ToList();
            Check(unknown.Count == 0, $"the set {preset.Id} names only switches the screen has: " + string.Join(", ", unknown));
            var plan = new MechanicPlan();
            plan.Choose(world, preset);
            var problems = plan.Problems(world);
            Check(problems.Count == 0, $"the set {preset.Id} leaves no mechanic without one it needs: " +
                string.Join(", ", problems.Select(p => p.Id + "→" + p.Needs)));
            Check(ReferenceEquals(plan.Matching(world), preset), $"the set {preset.Id} is lit once chosen");
        }
        var mine = new MechanicPlan();
        mine.Choose(world, MechanicPresets.Find("no_bomb"));
        mine.Set(world, "weather", false);
        Check(mine.Matching(world) is null, "a set changed by hand is the player's own and lights none");
    }

    private static void Plan()
    {
        var world = Campaign.CreateBootstrap(20261202);
        var before = CampaignFingerprint.Of(world);
        var plan = new MechanicPlan();
        plan.Set(world, "navy", false);
        Check(!plan.IsOn(world, "navy") && world.FeatureEnabled("navy"), "a choice is the plan's alone until the campaign begins");
        plan.Set(world, "navy", true);
        Check(plan.IsEmpty, "choosing what the scenario does forgets the choice");
        Check(plan.Apply(world) == 0 && CampaignFingerprint.Of(world) == before,
            "an empty choice changes nothing in the world, its fingerprint included");

        plan.Set(world, "long_range_forces", false);
        var problems = plan.Problems(world).Select(p => p.Id).OrderBy(id => id).ToArray();
        Check(problems.SequenceEqual(new[] { "air_defence", "artillery", "aviation", "drones" }),
            "switching long-range forces off names the four kinds that cannot work without them: " + string.Join(", ", problems));

        plan.Clear();
        plan.Choose(world, MechanicPresets.Find("ancient_world"));
        plan.Set(world, "elections", true);
        var twin = Campaign.CreateBootstrap(20261202);
        var changed = plan.Apply(world);
        plan.Apply(twin);
        Check(changed > 10 && !world.FeatureEnabled("aviation") && !MechanicCatalogue.IsOn(world, "public_debt") &&
              MechanicCatalogue.IsOn(world, "elections") && !world.Defines.ParliamentEnabled,
            $"the ancient world goes into the campaign through its switches and the defines they drive ({changed} switched)");
        Check(CampaignFingerprint.Of(world) == CampaignFingerprint.Of(twin) && CampaignFingerprint.Of(world) != before,
            "the same choice in two copies of a world makes the same world, and a different one from the untouched");
        Check(plan.Apply(world) == 0, "putting the same choice in twice changes nothing the second time");
    }

    private static void StartSwitches()
    {
        var plain = Campaign.CreateBootstrap(20261202);
        Check(plain.Organizations.Count > 0 && plain.StartChoices is null, "the base world starts with its international organizations");
        var plan = new MechanicPlan();
        plan.Set(plain, "organizations", false);
        Check(plan.NeedsRebuild(plain) && plan.StartSwitches().ContainsKey("organizations"),
            "switching organizations off asks for the world to be built again");
        var without = Campaign.CreateBootstrap(20261202, null, plan.StartSwitches());
        Check(without.Organizations.Count == 0 && !without.FeatureEnabled("organizations"),
            "built with organizations off, the world has no organizations from its first day");
        Check(MechanicPlan.Baseline(without, "organizations") && !plan.NeedsRebuild(without) && !plan.IsOn(without, "organizations"),
            "the rebuilt world still knows the scenario had them, and needs no second rebuild");
        plan.Clear();
        Check(plan.NeedsRebuild(without) && plan.IsOn(without, "organizations"),
            "taking the choice back asks for the world to be built again with them");
        plan.Set(without, "organizations", false);
        plan.Apply(without);
        Check(without.StartChoices is null && !without.FeatureEnabled("organizations"),
            "once the campaign begins, the start choice is an override like any other");
    }
}
