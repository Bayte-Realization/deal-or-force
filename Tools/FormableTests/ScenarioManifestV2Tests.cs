using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using DealOrForce.Modding;
using DealOrForce.Simulation;

/// <summary>
/// Steps E1 and E2 of docs/ERAS_AND_CHARACTERS_DESIGN_RU.md (6, 8.1, 11):
///   E1  the v2 manifest: era_set, era, content as a folder or a list, horizon_days, norms, flags that
///       are known ones; a manifest that names none of them is 2024's and reads as it did;
///   E2  history comes from one resolver (ScenarioHistory), nothing in Scripts spells 2024's folder
///       for a read, the people of one world do not leak into another's (Rulers), and 2024 played
///       under another id for thirty days is 2024 bit for bit once its name is taken back.
/// </summary>
public static class ScenarioManifestV2Tests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("manifest v2: " + label);
        Console.WriteLine("PASS manifest v2: " + label);
    }

    [TestSuite("--manifest-v2-only", Order = 3120, IncludeInDefaultRun = true,
        Description = "E1-E2: manifest v2 fields and their errors, one history resolver, rulers not leaking between worlds, 2024 under id 2024b for 30 days is 2024")]
    public static void Run()
    {
        try
        {
            V2Fields();
            V2Errors();
            ContentFolders();
            Shipped2024IsAV1Manifest();
            OneResolver();
            RulersDoNotLeak();
            CopyOf2024ForThirtyDays();
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
            new ModLoader().ApplyCampaignData(Campaign.CreateBootstrap(20261207));
        }
    }

    private static ScenarioManifest Parse(string json, out List<string> errors)
    {
        ScenarioManifestLoader.TryParseJson(json, "test.json", out var manifest, out errors);
        return manifest;
    }

    /// <summary>The design's own 1854 manifest (section 6).</summary>
    private static void V2Fields()
    {
        const string json = """
        {
          "manifest_version": 2,
          "id": "1854", "name": "1854", "order": 20, "start": "1854-01-01", "player_country": "PRU",
          "history": "1854", "era_set": "modern_history", "era": "industrial",
          "content": ["../_eras/modern_history/content/", "content/"],
          "roster": "history/countries/1854/00_roster.csv",
          "ownership": "history/provinces/1854/ownership.csv",
          "horizon_days": 1095,
          "norms": { "conquest_taboo": 0.15, "colonial_legitimacy": 0.8, "nuclear_taboo": 0 },
          "calendar": { "julian_display": { "RUS": "1918-02-14" } },
          "flags": { "seeds_factions": false, "repairs_territories": false }
        }
        """;
        var m = Parse(json, out var errors);
        Check(m is not null && errors.Count == 0, "the design's 1854 manifest reads without a complaint: " + string.Join("; ", errors));
        Check(m!.ManifestVersion == 2 && m.EraSet == "modern_history" && m.Era == "industrial" && m.HasEraFields, "version, era set and era");
        Check(m.Content.SequenceEqual(new[] { "../_eras/modern_history/content/", "content/" }), "content is a list, in order");
        Check(m.HorizonDays == 1095 && m.Norms.Count == 3 && Math.Abs(m.Norms["conquest_taboo"] - 0.15f) < 1e-6f && m.Norms["nuclear_taboo"] == 0f,
            "the horizon and the norms");
        Check(m.EffectiveHistoryFolder == "1854" && m.IsGenerated && !m.Flags["seeds_factions"] && !m.Flags["repairs_territories"],
            "the v1 fields beside them are as before");
        var world = ScenarioWorld.From(m, "x/scenarios/1854/scenario.json");
        Check(world.OwnWorld && world.HistoryFolder == "1854" && !world.Flags.Contains(ScenarioWorld.SeedsFactions) && world.Flags.Contains(ScenarioWorld.UsesOwnershipTable),
            "the world made of it takes the flags it names and the defaults of the rest");
        var one = Parse("{ \"id\": \"a\", \"name\": \"A\", \"content\": \"content/\" }", out errors);
        Check(errors.Count == 0 && one.Content.Count == 1 && one.Content[0] == "content/", "content may be a single folder");
    }

    private static void V2Errors()
    {
        void Bad(string body, string fragment)
        {
            Parse("{ \"id\": \"a\", \"name\": \"A\", " + body + " }", out var errors);
            Check(errors.Any(e => e.Contains(fragment, StringComparison.Ordinal)), $"'{body}' is refused ({fragment}): " + string.Join("; ", errors));
        }
        Bad("\"era\": \"industrial\"", "needs an era_set");
        Bad("\"era_set\": \"modern history\"", "must be an id");
        Bad("\"horizon_days\": 0", "must be positive");
        Bad("\"horizon_days\": \"long\"", "horizon_days");
        Bad("\"norms\": { \"conquest_taboo\": 1.5 }", "norms.conquest_taboo");
        Bad("\"norms\": [0.5]", "norms must be an object");
        Bad("\"content\": 7", "content must be");
        Bad("\"content\": [\"../../elsewhere/\"]", "relative folder");
        Bad("\"manifest_version\": 3", "manifest_version 3");
        Bad("\"flags\": { \"seeds_factons\": false }", "not a scenario flag");
    }

    private static void ContentFolders()
    {
        var root = Path.Combine(Path.GetTempPath(), "dof-content-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "scenarios", "_eras", "content"));
            Directory.CreateDirectory(Path.Combine(root, "scenarios", "t", "content"));
            var m = Parse("{ \"id\": \"t\", \"name\": \"T\", \"content\": [\"../_eras/content/\", \"content/\", \"gone/\"] }", out _);
            var world = ScenarioWorld.From(m, Path.Combine(root, "scenarios", "t", "scenario.json"));
            var missing = new List<string>();
            var found = world.ContentFolders(missing);
            Check(found.Count == 2 && found[0].Replace('\\', '/').EndsWith("scenarios/_eras/content", StringComparison.Ordinal) &&
                  found[1].Replace('\\', '/').EndsWith("scenarios/t/content", StringComparison.Ordinal),
                "content folders resolve against the scenario's folder, in order, '../' reaching a sibling's");
            Check(missing.SequenceEqual(new[] { "gone/" }), "and a folder that is not there is named");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static void Shipped2024IsAV1Manifest()
    {
        var entry = ScenarioLibrary.Discover(Array.Empty<string>(), "").FirstOrDefault(e => e.Id == "2024");
        Check(entry is not null && File.Exists(entry!.ManifestFile), "the shipped 2024 manifest is found");
        Check(ScenarioManifestLoader.TryParseFile(entry!.ManifestFile, out var m, out var errors) && errors.Count == 0, "and reads clean: " + string.Join("; ", errors));
        Check(m!.ManifestVersion == 1 && !m.HasEraFields && m.Content.Count == 0 && m.Norms.Count == 0 && m.HorizonDays is null,
            "it names nothing of the eras: no era set, no content layers, no norms, no horizon");
    }

    /// <summary>Nothing outside the resolver asks the data loader for 2024's history folder by name.</summary>
    private static void OneResolver()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "project.godot"))) root = Path.GetDirectoryName(root);
        Check(root is not null, "the project root is found");
        var spelled = new Regex("""DataFiles\(\s*"history"\s*,[^;]*"2024"|TopLevelDataFiles\([^;]*"history[^;]*"2024"|Combine\([^;]*"history"[^;]*"2024"|"history/[a-z_]+/2024""");
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root!, "Scripts"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Replace('\\', '/').Contains("/obj/", StringComparison.Ordinal)) continue;
            if (Path.GetFileName(file) == "ScenarioHistory.cs") continue;
            var lineNo = 0;
            foreach (var line in File.ReadLines(file))
            {
                lineNo++;
                var code = line.TrimStart();
                if (code.StartsWith("//", StringComparison.Ordinal) || code.StartsWith("///", StringComparison.Ordinal)) continue;
                if (spelled.IsMatch(line)) offenders.Add($"{Path.GetFileName(file)}:{lineNo}");
            }
        }
        Check(offenders.Count == 0, "no reader in Scripts spells history's 2024 folder (they ask ScenarioHistory): " + string.Join(", ", offenders.Take(5)));
    }

    private static void RulersDoNotLeak()
    {
        ScenarioHistory.UseBase();
        var baseCampaign = Campaign.CreateBootstrap(42);
        var fra = baseCampaign.NationByTag("FRA");
        var before = Rulers.HeadOfState(baseCampaign, fra).Name;
        Check(before.Length > 0 && before != "Francois Mitterrand" && !before.Contains("Mitterrand", StringComparison.Ordinal), "2024's France has its own head of state: " + before);

        var entry = ScenarioLibrary.Find(ScenarioPipelineTests.SkeletonId);
        Check(entry is not null, "the skeleton is found");
        var skeleton = ScenarioLibrary.Create(entry!, 1986);
        Check(Rulers.HeadOfState(skeleton, skeleton.NationByTag("SOV")).Name == "Mikhail Gorbachev", "in the skeleton the Soviet head is the skeleton's");
        ScenarioHistory.UseBase();
        Check(Rulers.HeadOfState(baseCampaign, fra).Name == before,
            "back on the base world, with no other call between, 2024's France has the head it had: nothing of 1986 stayed");
        Check(Rulers.HeadOfState(baseCampaign, baseCampaign.NationByTag("USA")).Name != "Ronald Reagan", "and 2024's America is not 1986's");
    }

    /// <summary>
    /// The design's check of E2: 2024 under the id 2024b, reading 2024's history, plays thirty days
    /// and is the 2024 of the golden table (seed 42, day 30) once its name is taken back.
    /// </summary>
    private static void CopyOf2024ForThirtyDays()
    {
        var root = Path.Combine(Path.GetTempPath(), "dof-2024b-v2-" + Guid.NewGuid().ToString("N"));
        try
        {
            var directory = Path.Combine(root, "scenarios", "2024b");
            Directory.CreateDirectory(directory);
            var manifest = Path.Combine(directory, "scenario.json");
            File.WriteAllText(manifest, "{ \"id\": \"2024b\", \"name\": \"2024 again\", \"history\": \"2024\", \"player_country\": \"SRB\" }");
            var expected = Scenario2024GoldenTests.Expected.First(e => e.Seed == 42);
            var c = ScenarioCatalog.CreateBaseCampaign(42, manifest);
            Check(c.OwnWorld && c.ScenarioId == "2024b", "the copy is a world of its own");
            MapRasterCatalog.ResetCatalog();
            HydrologyCatalog.ResetCatalog();
            Check(MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var map, out var message), "its map builds: " + message);
            if (MapRasterCatalog.TryLoadHydrology(WorldMapSource.Width, WorldMapSource.Height, out var hydrology, out _)) map.AttachHydrology(hydrology);
            c.AttachProvinceTopology(map);
            c.IsPaused = false;
            for (var day = 1; day <= 30; day++)
            {
                c.TickDay();
                if (c.SimulationFault.Length > 0) throw new Exception($"manifest v2: 2024b day {day} simulation fault: {c.SimulationFault}");
            }
            Check(c.ElapsedDays == 30 && c.ScenarioId == "2024b", "it played thirty days under its own id");
            c.ScenarioId = "2024";
            c.OwnWorld = false;
            c.ScenarioFlags = null;
            var actual = CampaignFingerprint.Of(c);
            Check(actual == expected.Day30, $"with its name taken back it is the 2024 of the golden table on day 30 ({actual})");
        }
        finally
        {
            ScenarioHistory.UseBase();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
