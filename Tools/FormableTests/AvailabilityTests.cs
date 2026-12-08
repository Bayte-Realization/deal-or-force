using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Modding;
using DealOrForce.Simulation;

/// <summary>
/// Step R1 of docs/ERAS_AND_CHARACTERS_DESIGN_RU.md (3.3, 11): <see cref="Availability.Allowed"/>, the central
/// tables <c>common/availability/*.json</c> and the research hooked into them (the core of E5).
///   - 2024 has no table and no set of eras: every question is "yes", the research lists are what they were,
///     the fingerprint is the recorded one;
///   - a rule is an era window, dates, technologies and a trigger; tables merge by key, layer on layer, a null
///     clears a field, a mistake leaves the earlier rule alone;
///   - a world is in its era (a save keeps it), a world with no set is in the last era of the default set,
///     an era the ladder lacks is no rule of that world;
///   - the player's command, the research screen's status, the computer's choice and the alerts ask the same function;
///   - the add-on's own ladder and tables load in a world and are gone from 2024 after it; the question allocates nothing.
/// </summary>
public static class AvailabilityTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("availability: " + label);
        Console.WriteLine("PASS availability: " + label);
    }

    private static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        return document.RootElement.Clone();
    }

    private static void Ladder() => EraSets.Merge(Json("{ \"sets\": { \"probe\": [\"alpha\", \"beta\", \"gamma\", \"delta\"] } }"));

    [TestSuite("--availability-only", Order = 3150, IncludeInDefaultRun = true,
        Description = "R1: Availability.Allowed with central tables (era window, dates, technologies, trigger), the world's era, the research hooked into it, the add-on's ladder and tables; 2024 unchanged")]
    public static void Run()
    {
        try
        {
            TwentyTwentyFourAsksNothing();
            RulesAndMerging();
            TheWorldsEra();
            ResearchAsksTheSameFunction();
            TheLint();
            TheEraSurvivesASave();
            NothingAllocates();
            TheAddOnLayer();
            TheAddOnWorldWithoutAModLoader();
        }
        finally
        {
            Availability.EraSource = null;
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
            EraSets.ResetCatalog();
            Availability.ResetCatalog();
            TechnologyCatalog.ResetCatalog();
            new ModLoader().ApplyCampaignData(Campaign.CreateBootstrap(20261208));
        }
        var expected = Scenario2024GoldenTests.Expected.First(e => e.Seed == 42);
        Check(CampaignFingerprint.Of(Scenario2024GoldenTests.MappedBootstrap(42)) == expected.Day0,
            "after the tables and ladders were laid and taken off in this process, 2024 opens with its recorded fingerprint");
    }

    private static void TwentyTwentyFourAsksNothing()
    {
        Check(!Availability.HasRules && EraSets.Count == 0 && Availability.LoadProblems.Count == 0,
            "the base game has no table of availability and no set of eras");
        var c = Campaign.CreateBootstrap(73);
        Check(c.ScenarioMeta is null, "2024 carries no scenario metadata, so no era either");
        var all = c.Nations.Where(n => n.Movement is null).Take(60).ToList();
        var same = true;
        foreach (var n in all)
        {
            var old = ResearchSystem.AvailableTo(n).Select(t => t.Id).ToArray();
            var now = ResearchSystem.AvailableTo(c, n).Select(t => t.Id).ToArray();
            same &= old.SequenceEqual(now);
            same &= Availability.Allowed(c, n, "units", "armored_corps") && Availability.Allowed(c, n, "buildings", "RailNetwork");
        }
        Check(same, $"for {all.Count} countries the research lists are what they were and every other question is yes");
        Check(Availability.Refusal(c, all[0], "units", "armored_corps") == "" && Availability.WorldEra(c, out var ladder) == -1 && ladder is null,
            "no refusal, and with no set loaded the world has no era to read");
    }

    private static void RulesAndMerging()
    {
        Ladder();
        Availability.ResetCatalog();
        var c = Campaign.CreateBootstrap(73);
        var n = c.NationByTag("POL")!;
        c.ScenarioMeta = new ScenarioMetadata { EraSet = "probe", Era = "gamma" };
        var errors = new List<string>();
        Availability.Merge(Json("""
        {
          "//": "a note",
          "units": {
            "past":    { "until_era": "gamma" },
            "now":     { "from_era": "gamma", "until_era": "delta" },
            "future":  { "from_era": "delta" },
            "off":     { "enabled": false },
            "early":   { "until": "2000-01-01" },
            "late":    { "from": "2100-01-01" },
            "needs":   { "requires_technologies": ["no_such_technology_77"], "upgrades_to": "newer" },
            "calm":    { "trigger": { "min_stability": 0.99 } }
          }
        }
        """), errors);
        Check(errors.Count == 0 && Availability.CountOf("units") == 8, "a table reads: " + string.Join("; ", errors));
        bool Can(string id) => Availability.Allowed(c, n, "units", id);
        n.Stability = 0.3f;
        Check(!Can("past") && Can("now") && !Can("future"), "the era window is from_era inclusive and until_era exclusive, against the world's era");
        Check(!Can("off") && !Can("early") && !Can("late"), "enabled false and the two dates shut it");
        Check(!Can("needs") && !Can("calm") && Can("unlisted_unit"), "a missing technology and a trigger that does not hold shut it; what has no rule is open");
        n.Stability = 1f;
        Check(Can("calm"), "the trigger is asked of the country: a steadier one may");
        Check(Availability.Verdict(c, n, "units", "past", out var era) == AvailabilityVerdict.PastEra && era == "gamma" &&
              Availability.Verdict(c, n, "units", "future", out era) == AvailabilityVerdict.NotYetEra && era == "delta" &&
              Availability.Verdict(c, n, "units", "off", out _) == AvailabilityVerdict.Disabled &&
              Availability.Verdict(c, n, "units", "needs", out var tech) == AvailabilityVerdict.NeedsTechnology && tech == "no_such_technology_77",
            "the verdict says which era or technology shut it");
        Check(Availability.Refusal(c, n, "units", "past").Length > 0 && Availability.Refusal(c, n, "units", "now") == "" &&
              Availability.Allowed(c, null, "units", "needs") && Availability.Allowed(null, n, "units", "past"),
            "the refusal is words, and with no country the technologies and trigger are not asked, with no world the era and the dates are not");
        Check(Availability.RuleOf("units", "needs")!.UpgradesTo == "newer", "upgrades_to is read and kept for the units' step");

        // Layers: a later file changes fields it names and leaves the rest; null clears a field; remove drops the entry.
        errors.Clear();
        Availability.Merge(Json("{ \"units\": { \"past\": { \"until_era\": null }, \"now\": { \"until_era\": \"gamma\" }, \"off\": { \"remove\": true } } }"), errors);
        Check(errors.Count == 0 && Can("past") && !Can("now") && Availability.RuleOf("units", "now")!.FromEra == "gamma" && Availability.RuleOf("units", "off") is null && Can("off"),
            "a later layer patches one field, clears one with null, removes an entry, and keeps the rest of the rule");

        // A mistake is named and costs nothing: the earlier rule stands.
        errors.Clear();
        Availability.Merge(Json("""
        { "units": { "now": { "from_era": 5, "until_era": "delta" }, "tank": { "from_era": "beta", "bogus": 1 } },
          "spaceships": { "x": {} }, "buildings": [] }
        """), errors);
        Check(errors.Count == 4 && Availability.RuleOf("units", "now")!.UntilEra == "gamma" && Availability.RuleOf("units", "tank") is null && Availability.CountOf("spaceships") == 0,
            $"a field of the wrong kind, an unknown field, an unknown kind and a kind that is not an object are named and change nothing ({errors.Count})");

        errors.Clear();
        Availability.Merge(Json("{ \"units\": { \"x\": { \"from\": \"soon\" }, \"y\": { \"requires_technologies\": \"one\" }, \"z\": { \"trigger\": 4 } } }"), errors);
        Check(errors.Count == 3, "a date that is not a date, a technology list that is not a list and a trigger that is not an object are named");
    }

    private static void TheWorldsEra()
    {
        Ladder();
        Availability.ResetCatalog();
        Availability.Merge(Json("{ \"units\": { \"a\": { \"until_era\": \"beta\" }, \"c\": { \"from_era\": \"gamma\" }, \"x\": { \"from_era\": \"nowhere\", \"until_era\": \"elsewhere\" } } }"));
        var n = Campaign.CreateBootstrap(73).NationByTag("POL")!;

        Campaign World(string set, string era) =>
            new Campaign(1) { ScenarioMeta = new ScenarioMetadata { ScenarioName = "probe", EraSet = set, Era = era } };
        bool Can(Campaign w, string id) => Availability.Allowed(w, n, "units", id);

        var alpha = World("probe", "alpha");
        var gamma = World("probe", "gamma");
        Check(Availability.WorldEra(alpha, out var ladder) == 0 && ladder!.Count == 4 && Availability.WorldEra(gamma, out _) == 2, "a world is at the era it opened in");
        Check(Can(alpha, "a") && !Can(alpha, "c") && !Can(gamma, "a") && Can(gamma, "c"), "the same table opens and shuts by the world's era");
        Check(Can(World("probe", ""), "a") && Can(World("probe", "no_such_era"), "a"), "a world that names no era, or one the ladder lacks, is at its first");
        Check(Can(alpha, "x") && Can(gamma, "x"), "an era the ladder does not have is no rule of that world");

        // The era state of step R2 will be this hook; it beats the era the world opened in.
        Availability.EraSource = _ => "delta";
        Check(!Can(alpha, "a") && Can(alpha, "c"), "the era source says where the world is now, over where it began");
        Availability.EraSource = null;

        // A world with no set of its own stands in the last era of the default set.
        EraSets.Merge(Json("{ \"sets\": { \"modern_history\": [\"early\", \"middle\", \"last\"] } }"));
        Availability.Merge(Json("{ \"units\": { \"old\": { \"until_era\": \"last\" }, \"new\": { \"from_era\": \"middle\" } } }"));
        var none = Campaign.CreateBootstrap(73);
        Check(Availability.WorldEra(none, out ladder) == 2 && ladder![2] == "last" && !Availability.Allowed(none, n, "units", "old") && Availability.Allowed(none, n, "units", "new"),
            "with no set the world is in the last era of modern_history, so 2024's questions are the multipolar's");
        Check(!Availability.Allowed(World("modern_history", "early"), n, "units", "new") && Availability.Allowed(World("modern_history", "early"), n, "units", "old"),
            "and a world of that set that is at its beginning is not");
    }

    private static void ResearchAsksTheSameFunction()
    {
        TechnologyCatalog.ResetCatalog();
        Ladder();
        Availability.ResetCatalog();
        var c = Campaign.CreateBootstrap(73);
        var n = c.NationByTag("POL")!;
        c.ConfigureSinglePlayer(n.Id);
        c.ScenarioMeta = new ScenarioMetadata { EraSet = "probe", Era = "alpha" };
        n.Technologies.Clear(); n.ResearchProgress.Clear(); n.CurrentResearch = "";
        var open = ResearchSystem.AvailableTo(n).ToList();
        Check(open.Count > 3 && ResearchSystem.AvailableTo(c, n).Select(t => t.Id).SequenceEqual(open.Select(t => t.Id)), "with no rule the lists are the same");

        var wanted = ResearchSystem.Choose(c, n);
        Check(wanted is not null, "the country chooses something");
        Availability.Merge(Json($"{{ \"technologies\": {{ \"{wanted!.Id}\": {{ \"from_era\": \"delta\" }} }} }}"));
        Check(!ResearchSystem.Available(c, n, wanted) && ResearchSystem.Available(n, wanted),
            "a rule in the central table shuts a technology whose prerequisites are had, and the prerequisites alone do not know it");
        Check(ResearchSystem.AvailableTo(c, n).All(t => t.Id != wanted.Id) && ResearchSystem.AvailableTo(c, n).Count() == open.Count - 1,
            "the list a screen and an alert read has lost exactly it");
        Check(ResearchSystem.Choose(c, n) is { } other && other.Id != wanted.Id, "the computer does not choose it");

        // The player's command, the screen's status, the button and the refusal agree.
        var command = new SetResearchCommand { IssuerId = n.Id, TechnologyId = wanted.Id };
        command.Apply(c);
        Check(!command.Set && n.CurrentResearch == "", "the command refuses it as the computer would");
        Check(ResearchWorkspace.Status(n, wanted, c) == ResearchWorkspace.State.Blocked && !ResearchWorkspace.CanStart(c, n, wanted) &&
              ResearchWorkspace.Status(n, wanted) == ResearchWorkspace.State.Available,
            "the screen shows it blocked (and, asked with no world, as it was)");
        var why = SetResearchCommand.Refusal(c, n, wanted);
        Check(why.Length > 0 && why.Contains("delta", StringComparison.Ordinal), "and the refusal says the era it opens in: " + why);

        // The world moves into the era: the same technology is open.
        c.ScenarioMeta.Era = "delta";
        Check(ResearchSystem.Available(c, n, wanted) && SetResearchCommand.Refusal(c, n, wanted) == "", "in that era it is open and nothing refuses it");
        var again = new SetResearchCommand { IssuerId = n.Id, TechnologyId = wanted.Id };
        again.Apply(c);
        Check(again.Set && n.CurrentResearch == wanted.Id, "and the command starts it");

        // The technology's own block is read by the same parser; a gate and a rule both have to hold.
        TechnologyCatalog.ResetCatalog();
        Availability.ResetCatalog();
        var errors = new List<string>();
        TechnologyCatalog.Merge(Json("""
        { "probe_gated": { "name": "Gated", "cost": 10, "available": { "from_era": "gamma", "requires_technologies": ["no_such_technology_77"] } },
          "probe_broken": { "name": "Broken", "cost": 10, "available": { "from_era": 3 } } }
        """), errors);
        var gated = TechnologyCatalog.Of("probe_gated");
        Check(gated?.Gate is { FromEra: "gamma" } && errors.Count == 1 && TechnologyCatalog.Of("probe_broken")?.Gate is null,
            "the technology's available block is the same parser, and a bad one is named and ignored");
        c.ScenarioMeta.Era = "alpha";
        Check(Availability.Verdict(c, n, gated, out _) == AvailabilityVerdict.NotYetEra, "it is shut before its era");
        c.ScenarioMeta.Era = "gamma";
        Check(Availability.Verdict(c, n, gated, out var missing) == AvailabilityVerdict.NeedsTechnology && missing == "no_such_technology_77",
            "and in it, while the technology it names is not had");
        TechnologyCatalog.Merge(Json("{ \"probe_gated\": { \"available\": { \"requires_technologies\": null } } }"));
        Check(Availability.Allowed(c, n, TechnologyCatalog.Of("probe_gated")), "a later layer clears one field of the block and the rest stands");
        Availability.Merge(Json("{ \"technologies\": { \"probe_gated\": { \"enabled\": false } } }"));
        Check(!Availability.Allowed(c, n, TechnologyCatalog.Of("probe_gated")), "and the central table's rule is asked as well as the block");
    }

    private static void TheLint()
    {
        TechnologyCatalog.ResetCatalog();
        Ladder();
        EraSets.Merge(Json("{ \"sets\": { \"modern_history\": [\"a\", \"b\"] } }"));
        Availability.ResetCatalog();
        Check(Availability.Problems().Count == 0, "the empty tables have nothing wrong");
        var any = TechnologyCatalog.All[0].Id;
        TechnologyCatalog.Merge(Json($"{{ \"{any}\": {{ \"available\": {{ \"from_era\": \"gamma\" }} }} }}"));
        Availability.Merge(Json($$"""
        { "units": { "u1": { "from_era": "nowhere" }, "u2": { "requires_technologies": ["no_such_technology_77"] },
                     "u3": { "from": "2030-01-01", "until": "2020-01-01" }, "u4": { "until_era": "gamma" } },
          "technologies": { "{{any}}": { "until_era": "delta" }, "no_such_tech_77": {} } }
        """));
        var problems = Availability.Problems();
        Check(problems.Count == 5 && problems.Any(p => p.Contains("u1") && p.Contains("nowhere")) && problems.Any(p => p.Contains("u2") && p.Contains("does not exist")) &&
              problems.Any(p => p.Contains("u3") && p.Contains("closes")) && problems.Any(p => p.Contains(any) && p.Contains("as well as")) &&
              problems.Any(p => p.Contains("no_such_tech_77") && p.Contains("not a technology")),
            "the lint names an era in no set, a technology that does not exist, a window that closes before it opens, a technology with both a block and a rule, and a rule for a technology that is not one" +
            $" ({problems.Count}: {string.Join(" | ", problems)})");
        Check(!problems.Any(p => p.Contains("u4")), "an era of any loaded set is known to the lint");
    }

    private static void TheEraSurvivesASave()
    {
        Ladder();
        var c = ExclaveSupplyTests.Rack();
        c.ScenarioId = "availability_fixture";
        c.ScenarioMeta = new ScenarioMetadata { ScenarioName = "Probe", EraSet = "probe", Era = "beta" };
        var folder = Path.Combine(Path.GetTempPath(), "dof-availability-save-" + Guid.NewGuid().ToString("N"));
        try
        {
            SaveSystem.Save(folder, "era", c, "");
            var loaded = SaveSystem.Load(folder, "era", "", c.ProvinceMap.ProvinceCount).Campaign;
            Check(loaded.ScenarioMeta is { EraSet: "probe", Era: "beta" } && Availability.WorldEra(loaded, out _) == 1, "a save keeps the era set and the era the world was in");
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        Check(new ScenarioMetadata().IsEmpty && !new ScenarioMetadata { EraSet = "x" }.IsEmpty && new ScenarioMetadata { Era = "y" }.Clone().Era == "y",
            "the metadata is empty without them, and clones with them");
    }

    private static void NothingAllocates()
    {
        TechnologyCatalog.ResetCatalog();
        Ladder();
        Availability.ResetCatalog();
        Availability.Merge(Json("{ \"units\": { \"u\": { \"from_era\": \"beta\", \"requires_technologies\": [\"x\"], \"trigger\": { \"min_stability\": 0.1 } } }, " +
                                "\"technologies\": { \"t\": { \"until_era\": \"gamma\" } } }"));
        var c = Campaign.CreateBootstrap(73);
        c.ScenarioMeta = new ScenarioMetadata { EraSet = "probe", Era = "beta" };
        var n = c.NationByTag("POL")!;
        n.Technologies.Add("x");
        var tech = TechnologyCatalog.All[0];
        var hits = 0;
        for (var i = 0; i < 100; i++) { if (Availability.Allowed(c, n, "units", "u")) hits++; if (Availability.Allowed(c, n, tech)) hits++; }
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 10_000; i++)
        {
            if (Availability.Allowed(c, n, "units", "u")) hits++;
            if (Availability.Allowed(c, n, tech)) hits++;
            if (!Availability.Allowed(c, n, "units", "unlisted")) hits--;
        }
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(hits > 0 && bytes == 0, $"thirty thousand questions, open and shut, allocate {bytes} bytes");
    }

    /// <summary>The real add-on: its ladder and its table load in a world that lists it, and are gone from 2024 after it.</summary>
    private static void TheAddOnLayer()
    {
        var repo = FindRepo();
        var source = Path.Combine(repo, "game", "scenarios", "_eras", "modern_history", "content", "common");
        Check(Directory.Exists(source), "the add-on's content folder is in the game");
        var root = Path.Combine(Path.GetTempPath(), "dof-availability-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var folder in new[] { "eras", "availability", "technologies" })
            foreach (var file in Directory.GetFiles(Path.Combine(source, folder), "*.json"))
            {
                var target = Path.Combine(root, "scenarios", "_eras", "modern_history", "content", "common", folder, Path.GetFileName(file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
            var manifestFile = Path.Combine(root, "scenarios", "era_probe", "scenario.json");
            Directory.CreateDirectory(Path.GetDirectoryName(manifestFile)!);
            File.WriteAllText(manifestFile, """
            { "id": "era_probe", "name": "Era probe", "history": "2024", "player_country": "SRB", "listed": false,
              "era_set": "modern_history", "era": "industrial",
              "content": ["../_eras/modern_history/content/"] }
            """);
            var world = ScenarioCatalog.CreateBaseCampaign(42, manifestFile);
            Check(ScenarioCatalog.LastWorldErrors.Count == 0 && ScenarioContent.Folders.Count == 1, "the world is built and its one content folder is found: " + string.Join("; ", ScenarioCatalog.LastWorldErrors.Take(3)));
            new ModLoader().ApplyCampaignData(world);
            Check(world.ScenarioMeta is { EraSet: "modern_history", Era: "industrial" }, "the world knows its set and its era from the manifest");
            Check(EraSets.LadderOf("modern_history") is { Count: 10 } ladder && ladder[0] == "confessional" && ladder[9] == "multipolar",
                "the add-on's ladder of ten eras is read from its layer, the oldest first");
            Check(Availability.RuleOf("buildings", "RailNetwork") is { } rail && rail.RequiresTechnologies.SequenceEqual(new[] { "railways" }) &&
                  Availability.RuleOf("units", "armored_corps") is { FromEra: "total_war" } && Availability.RuleOf("governments", "technocracy") is { FromEra: "cold_war" },
                "its central table is read: the rail network wants railways, armoured corps the total war and tracked armour, technocracy the cold war");
            var problems = Availability.Problems();
            Check(problems.Count == 0, "and it has nothing wrong: " + string.Join(" | ", problems.Take(3)));
            var serbia = world.NationByTag("SRB")!;
            serbia.Technologies.Remove("tracked_armour");
            Check(!Availability.Allowed(world, serbia, "units", "armored_corps") && Availability.Refusal(world, serbia, "units", "armored_corps").Length > 0,
                "an industrial world refuses armoured corps");
            world.ScenarioMeta!.Era = "total_war";
            Check(!Availability.Allowed(world, serbia, "units", "armored_corps") && Availability.Verdict(world, serbia, "units", "armored_corps", out var needs) == AvailabilityVerdict.NeedsTechnology && needs == "tracked_armour",
                "in the total war era it wants the technology");
            serbia.Technologies.Add("tracked_armour");
            Check(Availability.Allowed(world, serbia, "units", "armored_corps"), "and with it, has it");
            Check(Availability.Allowed(world, serbia, "governments", "technocracy") == false, "technocracy is a cold war government, and the world is not there yet");
            world.ScenarioMeta.Era = "multipolar";
            Check(Availability.Allowed(world, serbia, "governments", "technocracy"), "and is one in the last era");
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
            new ModLoader().ApplyCampaignData(Campaign.CreateBootstrap(20261208));
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
        Check(!Availability.HasRules && EraSets.Count == 0, "after 2024 is built again the add-on's ladder and table are gone");
        Check(ResearchSystem.AvailableTo(Campaign.CreateBootstrap(73), Campaign.CreateBootstrap(73).NationByTag("POL")!).Count() > 0, "and research is the 2024 research");
    }

    /// <summary>
    /// The entry doors: a world with content is built WITHOUT the mod loader's data pass (the main-menu path of a player
    /// with no mods), saved, the process falls back to 2024 and loads it. Research must answer the same on every door.
    /// </summary>
    private static void TheAddOnWorldWithoutAModLoader()
    {
        var repo = FindRepo();
        var source = Path.Combine(repo, "game", "scenarios", "_eras", "modern_history", "content", "common");
        var root = Path.Combine(Path.GetTempPath(), "dof-availability-door-" + Guid.NewGuid().ToString("N"));
        var saves = Path.Combine(root, "saves");
        try
        {
            foreach (var folder in new[] { "eras", "availability", "technologies" })
            foreach (var file in Directory.GetFiles(Path.Combine(source, folder), "*.json"))
            {
                var target = Path.Combine(root, "scenarios", "_eras", "modern_history", "content", "common", folder, Path.GetFileName(file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
            var manifestFile = Path.Combine(root, "scenarios", "era_door", "scenario.json");
            Directory.CreateDirectory(Path.GetDirectoryName(manifestFile)!);
            File.WriteAllText(manifestFile, """
            { "id": "era_door", "name": "Era door", "history": "2024", "player_country": "SRB", "listed": false,
              "era_set": "modern_history", "era": "industrial",
              "content": ["../_eras/modern_history/content/"] }
            """);
            ScenarioHistory.RegisterScenario("era_door", Path.GetDirectoryName(manifestFile)!);
            var world = ScenarioCatalog.CreateBaseCampaign(42, manifestFile);
            Check(ScenarioContent.Folders.Count == 1 && Availability.HasRules && EraSets.Count > 0,
                "a world entered without the mod loader's data pass has the add-on's ladder and table at once");
            // The saved world is the small rack on the same scenario id: the real world has no tactical map in a test.
            var rack = ExclaveSupplyTests.Rack();
            rack.ScenarioId = "era_door";
            rack.OwnWorld = true;
            rack.ScenarioMeta = world.ScenarioMeta?.Clone();
            var serbia = rack.Nations[0];
            var before = new[]
            {
                Availability.Allowed(rack, serbia, "units", "armored_corps"),
                Availability.Allowed(rack, serbia, "governments", "technocracy"),
                Availability.Allowed(rack, serbia, "buildings", "RailNetwork"),
            };
            Check(before.Contains(false), "and it refuses something an industrial world has not reached: " + string.Join(",", before));
            SaveSystem.Save(saves, "door", rack, "");
            // A fresh process on the 2024 door: nothing of the era world is left in the catalogues.
            ScenarioHistory.UseBase();
            Check(!Availability.HasRules && EraSets.Count == 0, "going back to 2024 drops the ladder and the table without any data pass");
            var loaded = SaveSystem.Load(saves, "door", "", rack.ProvinceMap.ProvinceCount).Campaign;
            Check(Availability.HasRules && EraSets.Count > 0, "loading the save brings the ladder and the table back");
            var again = loaded.Nations[0];
            var after = new[]
            {
                Availability.Allowed(loaded, again, "units", "armored_corps"),
                Availability.Allowed(loaded, again, "governments", "technocracy"),
                Availability.Allowed(loaded, again, "buildings", "RailNetwork"),
            };
            Check(before.SequenceEqual(after), "the loaded world answers as the built one did: " + string.Join(",", after));
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
            new ModLoader().ApplyCampaignData(Campaign.CreateBootstrap(20261208));
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
        }
        Check(!Availability.HasRules && EraSets.Count == 0, "and 2024 afterwards is the plain 2024");
    }

    private static string FindRepo()
    {
        foreach (var seed in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            for (var dir = new DirectoryInfo(seed); dir is not null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "DealOrForce.csproj"))) return dir.FullName;
        throw new Exception("availability: the repository root was not found");
    }
}
