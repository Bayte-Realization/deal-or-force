using System;
using System.IO;
using System.Linq;
using System.Text.Json;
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
        File.WriteAllText(Path.Combine(package, "history/countries/1619/zz_probe.json"),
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
