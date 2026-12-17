using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class PoliticalAvailabilityTests
{
    [TestSuite("--political-availability-only", Order = 3320, IncludeInDefaultRun = false,
        Description = "Political availability at scenario creation, late mod overlays, direct orders and binary reload.")]
    public static void Run()
    {
        var temp = Directory.CreateTempSubdirectory("dof-political-availability-");
        try
        {
            HistoricalStart(temp.FullName);
            ModernMod(temp.FullName);
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            Availability.ResetCatalog();
            temp.Delete(recursive: true);
        }

        var modern = Campaign.CreateBootstrap(42);
        var pol = modern.NationByTag("POL");
        Check(!HistoricalPolitics.HasLimits(modern) && pol.Government == "parliamentary_republic" &&
            pol.Ideology == "conservatism" && PoliticsCore.Refusal(modern, pol, "military_junta", "communism") == "",
            "vanilla 2024 has no residual restrictions");
        var coldWar = ScenarioLibrary.Create(ScenarioLibrary.Find("1986"), 42);
        try
        {
            var sov = coldWar.NationByTag("SOV");
            Check(!HistoricalPolitics.HasLimits(coldWar) && sov.Government == "one_party_state" &&
                sov.Ideology == "communism", "1986 still opens with the Soviet regime");
        }
        finally { ScenarioHistory.UseBase(); ModOverlayPolicy.SetScenarioLayer(null); }
    }

    private static void HistoricalStart(string root)
    {
        // Reuse the shipped scenario and its real ladder, but append one package-local
        // country entry. The marker proves the extra history was actually applied.
        var original = ScenarioLibrary.Find("1619");
        var package = Path.Combine(root, "scenario");
        var scenarios = GameDataLoader.DataFolder("scenarios");
        var game = Directory.GetParent(scenarios)!.FullName;
        string Copy(string relative)
        {
            var target = Path.Combine(package, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(game, relative), target);
            return target;
        }
        var manifest = Copy("scenarios/1619/scenario.json");
        Copy("history/countries/1619/00_roster.csv");
        Copy("history/provinces/1619/ownership.csv");
        foreach (var folder in new[] { "1619/content", "_eras/modern_history/content" })
            foreach (var file in Directory.EnumerateFiles(Path.Combine(scenarios, folder), "*.json", SearchOption.AllDirectories))
                Copy(Path.GetRelativePath(game, file));
        var countryProbe = Path.Combine(package, "history/countries/1619/zz_probe.json");
        File.WriteAllText(countryProbe,
            """{"RUS":{"ideology":"communism","head_of_state":"Opening probe"}}""");

        var c = ScenarioLibrary.Create(original with { ManifestFile = manifest }, 42);
        var rus = c.NationByTag("RUS");
        Check(rus.HeadOfStateName == "Opening probe" && !HistoricalPolitics.Allows(c, rus, "communism") &&
            rus.Ideology == HistoricalPolitics.Ideology(c, rus, "communism") && rus.Ideology != "communism",
            "1619 package history is corrected before a tick, mod pass or reload");
        Check(ScenarioWorldCheck.AttachMap(c, out _), "1619 map attached");
        CountryNames.Remember(c);
        var title = rus.DisplayName;
        var expected = (rus.Government, rus.Ideology);
        void Opening(Campaign world, string label)
        {
            var n = world.NationByTag("RUS");
            Check((n.Government, n.Ideology) == expected && (n.StartGovernment, n.StartIdeology) == expected &&
                CountryNames.HasOpeningIdentity(n) && n.DisplayName == title, label);
        }
        Opening(Reload(c), "new save preserves opening ideology and title");

        // A pre-fix day-zero save recorded an unavailable ideology as its baseline.
        rus.Ideology = rus.StartIdeology = "communism";
        Opening(Reload(c), "legacy ideology-only mismatch repaired");
        rus.Government = rus.StartGovernment = "military_junta";
        var eng = c.NationByTag("ENG");
        var baseline = (eng.StartGovernment, eng.StartIdeology);
        eng.Ideology = eng.StartIdeology == "traditionalism" ? "liberalism" : "traditionalism";
        var repaired = Reload(c);
        Opening(repaired, "legacy government and ideology repaired together");
        var changed = repaired.NationByTag("ENG");
        Check((changed.StartGovernment, changed.StartIdeology) == baseline && changed.Ideology == eng.Ideology,
            "a genuine change of course keeps its old baseline");
        Opening(Reload(repaired), "repair is idempotent");
        ConditionalStart(original, countryProbe, manifest);
    }

    private static void ConditionalStart(ScenarioEntry source, string countryProbe, string manifest)
    {
        // Reuse only the test's temporary package. Keep its content discoverable during binary restore.
        const string id = "political_war_probe";
        var directory = Path.GetDirectoryName(manifest)!;
        var data = JsonNode.Parse(File.ReadAllText(manifest), documentOptions: GameDataLoader.ForgivingJson)!.AsObject();
        data["id"] = id;
        data["starting_wars"] = JsonNode.Parse("""[{"attacker":"SWE","defender":"DNK"}]""");
        File.WriteAllText(manifest, data.ToJsonString());
        var rules = Path.Combine(directory, "content", "common", "availability");
        Directory.CreateDirectory(rules);
        File.WriteAllText(Path.Combine(rules, "zz_war.json"), """
            {
              "governments": {
                "constitutional_monarchy":{"trigger":{"at_war":true}},
                "parliamentary_republic":{"trigger":{"at_war":false}}
              },
              "ideologies": {
                "liberalism":{"trigger":{"at_war":true}},
                "conservatism":{"trigger":{"at_war":false}}
              }
            }
            """);
        // Replace the previous probe after its last reload. Leaving two RUS patches
        // would make the requested opening ideology depend on filename ordering.
        File.WriteAllText(countryProbe, """
            {
              "BOH":{"government":"constitutional_monarchy","ideology":"liberalism"},
              "SWE":{"government":"constitutional_monarchy","ideology":"liberalism"},
              "FRA":{"government":"constitutional_monarchy","ideology":"liberalism"},
              "HAB":{"government":"parliamentary_republic","ideology":"conservatism"},
              "RUS":{"government":"parliamentary_republic","ideology":"conservatism","head_of_state":"Conditional probe"}
            }
            """);

        ScenarioHistory.UseBase();
        ScenarioHistory.RegisterScenario(id, directory);
        var world = ScenarioLibrary.Create(source with { Id = id, ManifestFile = manifest, Manifest = null }, 42);
        Check(world.NationByTag("RUS")?.HeadOfStateName == "Conditional probe",
            "RUS loaded the conditional history instead of the earlier opening probe");
        void Expect(string tag, bool atWar, string government, string ideology, bool keep)
        {
            var n = world.NationByTag(tag);
            Check(n != null && Warfare.LiveWars(world).Any(w => !w.Ended && w.Involves(n.Id)) == atWar &&
                (n.Government == government) == keep && (n.Ideology == ideology) == keep &&
                HistoricalPolitics.Allows(world, n, n.Ideology) &&
                Availability.Allowed(world, n, Availability.Governments, n.Government),
                $"{tag} at_war={atWar}, keep={keep}, got {n?.Government}/{n?.Ideology}");
        }

        Expect("BOH", true, "constitutional_monarchy", "liberalism", true);  // history/conflicts
        Expect("SWE", true, "constitutional_monarchy", "liberalism", true);  // manifest starting_wars
        Expect("FRA", false, "constitutional_monarchy", "liberalism", false);
        Expect("HAB", true, "parliamentary_republic", "conservatism", false);
        Expect("RUS", false, "parliamentary_republic", "conservatism", true);

        Check(ScenarioWorldCheck.AttachMap(world, out _), "conditional scenario map attached");
        CountryNames.Remember(world);
        static (string, string, string, string, string, int, float) Identity(Nation n) =>
            (n.Government, n.Ideology, n.StartGovernment, n.StartIdeology, n.DisplayName, n.PoliticsChangedDay, n.Stability);
        var before = new[] { "BOH", "SWE", "FRA", "HAB", "RUS" }
            .Select(tag => (tag, identity: Identity(world.NationByTag(tag)))).ToArray();
        var random = world.Random.State;
        var loaded = Reload(world);
        Check(Availability.RuleOf(Availability.Ideologies, "liberalism")?.Trigger != null &&
            world.Random.State == random && loaded.Random.State == random,
            "conditional rules survive binary restore without consuming campaign RNG");
        foreach (var (tag, identity) in before)
        {
            var n = loaded.NationByTag(tag);
            Check(Identity(n) == identity && CountryNames.HasOpeningIdentity(n),
                tag + " binary restore preserves regime, original identity, title, political day and stability");
        }
    }

    private static void ModernMod(string root)
    {
        var c = Campaign.CreateBootstrap(42);
        var mods = Path.Combine(root, "mods");
        void Write(string relative, string body)
        {
            var path = Path.Combine(mods, "policy_probe", relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, body);
        }
        Write("manifest.json", """{"id":"policy_probe","name":"Policy probe","version":"1.0.0","enabled":true}""");
        Write("common/availability/limits.json", """
            { "governments":{"military_junta":{"enabled":false}},
              "ideologies":{"communism":{"enabled":false}} }
            """);
        Write("history/countries/2024/limits.json", """
            {"RUS":{"government":"military_junta","ideology":"communism","head_of_state":"Overlay probe"}}
            """);
        var loader = new ModLoader();
        loader.Discover(new[] { mods }, new ContentSelection(), includeDlc: false);
        loader.ApplyCampaignData(c);
        var mod = loader.Packages.Single(p => p.Manifest.Id == "policy_probe");
        Check(mod.Errors.Count == 0, "package loads cleanly " + string.Join(", ", mod.Errors.Take(2)));
        var rus = c.NationByTag("RUS");
        Check(!HistoricalPolitics.Active(c) && rus.HeadOfStateName == "Overlay probe" &&
            rus.Government != "military_junta" && rus.Ideology != "communism",
            "a late package cannot bypass its own rules in a world without an era clock");

        var n = c.NationByTag("POL");
        var before = (n.Government, n.Ideology, n.Stability, n.PoliticsChangedDay);
        foreach (var (government, ideology, cause) in new[]
        {
            ("military_junta", "", RegimeCause.Reform),
            ("", "communism", RegimeCause.CourseChange),
            ("absolute_monarchy", "communism", RegimeCause.Console)
        })
        {
            var reason = PoliticsCore.Refusal(c, n, government, ideology);
            Check(reason.Length > 0 && !c.ChangePolitics(n.Id, government, ideology, out var denied) && denied == reason &&
                PoliticsCore.SetRegime(c, n, government, ideology, cause) == reason &&
                before == (n.Government, n.Ideology, n.Stability, n.PoliticsChangedDay),
                $"{cause} and preview agree without a partial write or stability cost");
        }
        Check(PoliticsCore.SetRegime(c, n, "military_junta", "communism", RegimeCause.Coup) == "" &&
            n.Government != "military_junta" && n.Ideology != "communism" &&
            PoliticalMood.Shares(c, n).All(x => x.Ideology != "communism"),
            "crisis and popular support respect the same restrictions");
        using var reopen = JsonDocument.Parse("""
            {"governments":{"military_junta":{"enabled":true}},"ideologies":{"communism":{"enabled":true}}}
            """);
        Availability.Merge(reopen.RootElement);
        Check(c.ChangePolitics(n.Id, "military_junta", "communism", out _) &&
            n.Government == "military_junta" && n.Ideology == "communism",
            "later overrides can restore both choices");
    }

    private static Campaign Reload(Campaign c)
    {
        using var stream = new MemoryStream();
        SaveSystem.WriteBinary(stream, SaveSystem.CampaignSave.Capture(c, ""), null, SaveContainer.BrotliCodec, 1);
        stream.Position = 0;
        return SaveSystem.ReadBinary(stream).Restore();
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Political availability: " + label);
        Console.WriteLine("PASS political availability " + label);
    }
}
