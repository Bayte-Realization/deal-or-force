using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Modding;
using DealOrForce.Simulation;

/// <summary>
/// The scenario pipeline: a scenario that brings its own world - its history folder, its country
/// list, its borders and its rules - built by the same generator as 2024's, while the 2024 world
/// stays bit for bit what it was.
///
///   1. the 2024 world's fingerprints are the ones recorded before the pipeline existed;
///   2. the history folder comes from the manifest, and the checks that read "is this 2024" are
///      properties of the world (a copy of 2024 under another id is the same world);
///   3. a roster adds and merges countries, regions and provinces follow, rows by point and by id;
///   4. the manifest's defines and exclude_paths hold for that scenario only;
///   5. 2024's rulers, war, factions, nuclear club and navies stay 2024's;
///   6. the scenario checks (ScenarioWorldCheck) pass on a sound world and catch a broken one;
///   7. the 1986 skeleton is built, runs, saves and loads, and 2024 is unchanged after it.
/// </summary>
public static class ScenarioPipelineTests
{
    /// <summary>The 1986 skeleton, a template mod (mods/_templates/scenario_1986_skeleton).</summary>
    public const string SkeletonId = "test_1986_skeleton";

    // The 2024 world on 7 December 2026, measured before the pipeline was written (work/cores 41313bbe):
    // CreateBootstrap(42) on day 0 without a map, and SimBench 90 <seed> --fingerprint 90 -
    //   seed 1: day 30 17437512791421251909, day 60 14289237189632009803, day 90 9106921324796655149
    //   seed 2: day 30 3632688213220699118, day 60 5033453620600324522, day 90 11234141513024430277
    // The day-0 value moved on 7 December 2026 (work/conflicts-2024) with the armed movements the conflicts
    // audit added (docs/CONFLICTS_2024_AUDIT_RU.md); the SimBench figures above are of the world before them.
    // Old 3274945665040818386 (before the bug hunt merge).
    // Moved on 8 December 2026 (bug hunt, list item 6): Kosovo's politics row is filed under KOS now, not XKX, so it opens with a
    // government and an ideology; the same value as FingerprintPartsTests names. Reverting 20_politics.json brings 3274945665040818386 back (15476982517201904408 is older, before the 2024 conflicts).
    // PortAlpha 0.11.0.0 (14 December 2026): Value-Added/Services GDP, adaptive building scale, KOR taxes, Ganghwa Island, nuclear warheads (zero-guard fix moved 17587860662808847500 -> 14506536813504070092UL; was 15578630980274374763UL).
    private const ulong Base2024Seed42DayZero = Scenario2024GoldenTests.UnmappedSeed42Day0;

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("scenario pipeline: " + label);
        Console.WriteLine("PASS scenario pipeline: " + label);
    }

    [TestSuite("--scenario-pipeline-only", Order = 2922, IncludeInDefaultRun = true,
        Description = "Scenarios with a world of their own: history folder from the manifest, roster and borders, scenario rules, 2024-only data kept to 2024, scenario checks, the 1986 skeleton; 2024 unchanged.")]
    public static void Run()
    {
        try
        {
            BaseWorldUnchanged();
            ManifestFields();
            HistoryResolver();
            CopyOf2024IsTheSameWorld();
            BrokenScenarioIsReported();
            Skeleton();
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
            new ModLoader().ApplyCampaignData(Campaign.CreateBootstrap(20261207));
        }
        // And after all of it, in the same process, 2024 is the world it was.
        Check(CampaignFingerprint.Of(Campaign.CreateBootstrap(42)) == Base2024Seed42DayZero,
            "after a scenario of its own in the same process, the 2024 world opens with its recorded fingerprint");
    }

    /// <summary>The step-1 baseline: 2024 through the bootstrap and through its own manifest.</summary>
    private static void BaseWorldUnchanged()
    {
        var bootstrap = Campaign.CreateBootstrap(42);
        var hash = CampaignFingerprint.Of(bootstrap);
        Check(hash == Base2024Seed42DayZero, $"2024 opens with its recorded day-0 fingerprint ({hash})");
        Check(!bootstrap.OwnWorld && bootstrap.GeneratedWorld && bootstrap.HistoryFolder == "2024" && ScenarioWorld.IsBaseWorld(bootstrap),
            "the 2024 world is the base world: generated, its history folder 2024, not a world of its own");
        Check(ScenarioHistory.IsBase && ScenarioHistory.Folder == "2024", "building it reads 2024's history");
        var entry = ScenarioLibrary.Discover(Array.Empty<string>(), "").FirstOrDefault(e => e.Id == "2024");
        Check(entry is not null, "the 2024 scenario is discovered");
        var viaManifest = ScenarioLibrary.Create(entry!, 42);
        Check(CampaignFingerprint.Of(viaManifest) == hash, "and built through its manifest it is the same world");
        Check(ModOverlayPolicy.ScenarioLayer is null && !ModOverlayPolicy.IsActive, "2024 lays no scenario rules over the content");
        foreach (var flag in ScenarioWorld.DefaultFlags.Keys)
            Check(ScenarioWorld.Flag(viaManifest, flag), $"2024 takes the base world's rule '{flag}'");
        var worldFile = new Campaign(1) { ScenarioId = "custom_copy" };
        Check(!worldFile.GeneratedWorld && !ScenarioWorld.Flag(worldFile, ScenarioWorld.SeedsFactions) &&
              !ScenarioWorld.Flag(worldFile, ScenarioWorld.UsesOwnershipTable),
            "a world read from a file takes none of them, as it took none when they were 'is this 2024'");
    }

    private static void ManifestFields()
    {
        const string json = """
        {
          "id": "x1986", "name": "X", "history": "x1986", "start": "1986-01-01",
          "history_inherits": { "states": "2024" },
          "roster": "history/countries/x1986/00_roster.csv",
          "ownership": "history/provinces/x1986/ownership.csv",
          "flags": { "seeds_factions": false, "migrates_resources": true },
          "defines": { "ScenarioWarNegotiationLockDays": 12 },
          "listed": false
        }
        """;
        Check(ScenarioManifestLoader.TryParseJson(json, "x.json", out var manifest, out var errors), "a manifest v2 reads: " + string.Join("; ", errors));
        Check(manifest.IsGenerated && manifest.EffectiveHistoryFolder == "x1986" && manifest.HistoryInherits["states"] == "2024" &&
              manifest.Roster.EndsWith("00_roster.csv", StringComparison.Ordinal) && manifest.Ownership.EndsWith("ownership.csv", StringComparison.Ordinal) &&
              !manifest.Listed && manifest.DefinesJson.Contains("ScenarioWarNegotiationLockDays", StringComparison.Ordinal),
            "history, history_inherits, roster, ownership, defines and listed are read");
        Check(manifest.TryResolveStartDate(out var start, out _) && start.Year == 1986, "\"start\" is the start date");
        var world = ScenarioWorld.From(manifest, Path.Combine(Path.GetTempPath(), "pkg", "scenarios", "x1986", "scenario.json"));
        Check(world.OwnWorld && world.HistoryFolder == "x1986" && !world.Flags.Contains(ScenarioWorld.SeedsFactions) &&
              world.Flags.Contains(ScenarioWorld.MigratesResources) && world.Flags.Contains(ScenarioWorld.UsesOwnershipTable),
            "flags override the own world's defaults, and the unnamed keep theirs");
        Check(world.PackageRoot.EndsWith("pkg", StringComparison.Ordinal), "a scenario's package is the folder that holds scenarios/");
        Check(ScenarioManifestLoader.TryParseJson("{\"id\":\"y\",\"name\":\"Y\",\"history\":\"../2024\"}", "y.json", out _, out var bad) == false &&
              bad.Any(e => e.Contains("history_folder", StringComparison.Ordinal)), "a history folder that is a path is refused");
        Check(ScenarioManifestLoader.TryParseJson("{\"id\":\"b\",\"name\":\"B\",\"base_world\":true}", "b.json", out var legacy, out _) &&
              ScenarioWorld.From(legacy, "b.json") is { OwnWorld: false, HistoryFolder: "2024" },
            "a scenario on 2024's world (base_world) reads 2024's history and is not a world of its own");
        var patched = new Defines();
        var patchErrors = new List<string>();
        Check(GameDataLoader.ApplyDefinesPatch(patched, "{\"ScenarioWarNegotiationLockDays\": 12, \"NoSuchDefine\": 1, \"StartYear\": \"x\"}", patchErrors) == 1 &&
              patched.ScenarioWarNegotiationLockDays == 12 && patchErrors.Count == 2,
            "a defines patch sets what it names and reports what it cannot");
    }

    private static void HistoryResolver()
    {
        ScenarioHistory.UseBase();
        Check(ScenarioHistory.Files("countries").SequenceEqual(GameDataLoader.DataFiles("history", "countries", "2024")),
            "the base world's history is exactly the 2024 folder it used to spell out");
        var skeleton = ScenarioLibrary.Find(SkeletonId);
        Check(skeleton is not null, "the 1986 skeleton is found by id among the templates");
        Check(!ScenarioLibrary.Discover(new[] { Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(skeleton!.ManifestFile)))! }, null)
                  .Any(e => e.Id == SkeletonId), "and kept out of the scenario list (\"listed\": false)");
        var world = ScenarioWorld.Read(skeleton.ManifestFile);
        ScenarioHistory.Use(world.HistoryFolder, world.Root, world.Inherits);
        try
        {
            var countries = ScenarioHistory.Files("countries");
            Check(countries.Count >= 3 && countries.All(f => f.Replace('\\', '/').Contains("/history/countries/test_1986_skeleton/", StringComparison.Ordinal)),
                "a world of its own reads its own package's history/countries/<folder>");
            Check(!countries.Any(f => Path.GetFileName(f) == "25_rulers.json" && f.Replace('\\', '/').Contains("/2024/", StringComparison.Ordinal)),
                "and not 2024's rulers");
            var states = ScenarioHistory.Files("states");
            Check(states.Count > 100 && states.All(f => f.Replace('\\', '/').Contains("/history/states/2024/", StringComparison.Ordinal)),
                "an inherited category is read from the folder it names (the regions of 2024)");
            Check(ScenarioHistory.Key != "2024||", "the resolver's key changes with the world");
        }
        finally { ScenarioHistory.UseBase(); }
    }

    // Copy the scenario rules as well as history. The old hand-written stub omitted
    // service eligibility and never ran the post-generation initialization in the picker.
    internal static Campaign CreateRenamed2024(string manifest)
    {
        var path = Path.Combine(GameDataLoader.DataFolder("scenarios"), "2024", "scenario.json");
        var copy = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path),
            documentOptions: GameDataLoader.ForgivingJson)!.AsObject();
        copy["id"] = "2024b";
        copy["name"] = "2024 again";
        copy["history"] = "2024";
        File.WriteAllText(manifest, copy.ToJsonString());
        // Exercise the generator directly, just as CreateBootstrap does. The picker
        // additionally stamps package-specific presentation metadata on a mod.
        var campaign = ScenarioCatalog.CreateBaseCampaign(42, manifest);
        ServicePool.Start(campaign);
        return campaign;
    }

    /// <summary>
    /// The design's own test of the resolver: 2024 under another id, reading 2024's history, is the
    /// same world but for its name - so nothing in the generator still asks for the id "2024".
    /// </summary>
    private static void CopyOf2024IsTheSameWorld()
    {
        var root = Path.Combine(Path.GetTempPath(), "dof-2024b-" + Guid.NewGuid().ToString("N"));
        try
        {
            var directory = Path.Combine(root, "scenarios", "2024b");
            Directory.CreateDirectory(directory);
            var manifest = Path.Combine(directory, "scenario.json");
            var copy = ScenarioPipelineTests.CreateRenamed2024(manifest);
            Check(copy.OwnWorld && copy.ScenarioId == "2024b" && copy.HistoryFolder == "2024", "a copy of 2024 under id 2024b is a world of its own reading 2024's history");
            Check(ScenarioCatalog.LastWorldErrors.Count == 0, "and builds without a complaint: " + string.Join("; ", ScenarioCatalog.LastWorldErrors));
            Check(copy.Nations.Count == Campaign.CreateBootstrap(42).Nations.Count && copy.Wars.Any(w => w.Name == "Russo-Ukrainian War"),
                "with 2024's countries and 2024's war, which is 2024's history and not 2024's id");
            copy.ScenarioId = "2024";
            copy.OwnWorld = false;
            copy.ScenarioFlags = null;
            Check(CampaignFingerprint.Of(copy) == Base2024Seed42DayZero,
                "with its name taken back it is bit for bit the 2024 world: nothing in the generator asks for the id");
        }
        finally
        {
            ScenarioHistory.UseBase();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    /// <summary>A roster that names what the map does not have, and the checks that see it.</summary>
    private static void BrokenScenarioIsReported()
    {
        var root = Path.Combine(Path.GetTempPath(), "dof-broken-" + Guid.NewGuid().ToString("N"));
        try
        {
            var directory = Path.Combine(root, "scenarios", "broken");
            Directory.CreateDirectory(directory);
            Directory.CreateDirectory(Path.Combine(root, "history", "countries", "broken"));
            Directory.CreateDirectory(Path.Combine(root, "history", "diplomacy", "broken"));
            File.WriteAllText(Path.Combine(root, "history", "countries", "broken", "00_roster.csv"),
                "tag,source,name_key,color,capital,culture,religion,name,merges,regions,flag\n" +
                "USA,2024\nCAN,2024\nMEX,2024\nNEW,new,,#123456,nowhere_city,,,,ZZZ,no_such_region,\nQQQ,2024\n");
            File.WriteAllText(Path.Combine(root, "history", "diplomacy", "broken", "00_pact.json"),
                "{ \"alliances\": [ { \"name\": \"Pact\", \"members\": [\"USA\", \"RUS\"] } ] }");
            File.WriteAllText(Path.Combine(directory, "scenario.json"),
                "{ \"id\": \"broken\", \"name\": \"Broken\", \"history\": \"broken\", \"roster\": \"history/countries/broken/00_roster.csv\", \"player_country\": \"USA\" }");
            var campaign = ScenarioCatalog.CreateBaseCampaign(7, Path.Combine(directory, "scenario.json"));
            var errors = ScenarioCatalog.LastWorldErrors;
            Check(errors.Any(e => e.Contains("ZZZ", StringComparison.Ordinal)), "a merge of a country the map does not have is reported");
            Check(errors.Any(e => e.Contains("QQQ", StringComparison.Ordinal)), "a 2024 country the map does not have is reported");
            Check(errors.Any(e => e.Contains("no_such_region", StringComparison.Ordinal)), "a region the map does not have is reported");
            Check(errors.Any(e => e.Contains("nowhere_city", StringComparison.Ordinal)), "a capital that is no city is reported");
            Check(campaign.Nations.Count == 4 && campaign.NationByTag("NEW") is not null && campaign.NationByTag("FRA") is null,
                "and the world is still built, of the countries the roster lists: the rest do not exist");
            Check(campaign.States.Count(s => s.NationMapIndex == 0) > campaign.States.Count / 2,
                "the ground of the countries that are gone belongs to nobody");
            var report = ScenarioWorldCheck.DayZero(campaign, ScenarioWorld.Read(Path.Combine(directory, "scenario.json")));
            Check(report.Failures.Any(f => f.Contains("RUS", StringComparison.Ordinal) && f.Contains("00_pact.json", StringComparison.Ordinal)),
                "the check names the file that names a country this world does not have");
            Check(report.Failures.Any(f => f.Contains("built with an error", StringComparison.Ordinal)), "and fails on the roster's errors");
        }
        finally
        {
            ScenarioHistory.UseBase();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static void Skeleton()
    {
        var entry = ScenarioLibrary.Find(SkeletonId);
        Check(entry is not null, "the skeleton is found");
        var campaign = ScenarioLibrary.Create(entry!, 1986);
        // As the game does after building a world from history: the content catalogues are read again,
        // under the scenario's own rules, with the mods over them - here one that writes for 1986 and for 2024.
        var modRoot = Path.Combine(Path.GetTempPath(), "dof-skeleton-mod-" + Guid.NewGuid().ToString("N"));
        try
        {
            var mod = Path.Combine(modRoot, "reach_1986");
            void Write(string relative, string text)
            {
                var path = Path.Combine(mod, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text);
            }
            Write("manifest.json", "{ \"id\": \"reach_1986\", \"name\": \"Reach 1986\" }");
            Write("history/countries/test_1986_skeleton/90_reach.json", "{ \"DDR\": { \"war_support\": 0.93 } }");
            Write("history/countries/2024/90_reach.json", "{ \"FRA\": { \"war_support\": 0.11 } }");
            Write("common/deterrence/90_reach.json", "{ \"holders\": { \"IND\": 1 } }");
            var loader = new ModLoader();
            loader.Discover(new[] { modRoot }, new ContentSelection(), includeDlc: false);
            loader.ApplyCampaignData(campaign);
            Check(loader.Packages.Any(p => p.Manifest.Id == "reach_1986"), "a mod is laid over the skeleton");
            Check(Math.Abs(campaign.NationByTag("DDR").WarSupport - 0.93f) < 1e-4f,
                "a mod's history/countries/<the scenario's folder> reaches the scenario's own countries");
            Check(Math.Abs(campaign.NationByTag("FRA").WarSupport - 0.11f) > 1e-4f, "and its 2024 folder is not read into 1986");
            Check(Deterrence.Holders.ContainsKey("IND") && Deterrence.Holders.ContainsKey("SOV"),
                "a mod's common/deterrence is laid over the scenario's own nuclear club");
        }
        finally { if (Directory.Exists(modRoot)) Directory.Delete(modRoot, true); }
        Check(ScenarioCatalog.LastWorldErrors.Count == 0, "the skeleton builds without a complaint: " + string.Join("; ", ScenarioCatalog.LastWorldErrors));

        // 2. Its history and its rules.
        Check(campaign.OwnWorld && campaign.ScenarioId == SkeletonId && campaign.HistoryFolder == SkeletonId && ScenarioHistory.Folder == SkeletonId,
            "the skeleton is a world of its own and reads its own history");
        Check(campaign.Date.Year == 1986 && campaign.Date.Month == 1 && campaign.Date.Day == 1 && campaign.Defines.StartYear == 1986,
            "it opens on 1 January 1986");
        Check(campaign.Player?.Tag == "SOV" && campaign.HumanSeats.Count == 1 && campaign.Nations.Count(n => n.IsHuman) == 1,
            "as the Soviet Union, with one human seat");
        Check(!ScenarioWorld.Flag(campaign, ScenarioWorld.SeedsFactions) && ScenarioWorld.Flag(campaign, ScenarioWorld.UsesOwnershipTable),
            "its flags are its manifest's: no factions, 2024's province table under its own map");

        // 3. Its countries and borders.
        var soviet = new[] { "RUS", "UKR", "BLR", "KAZ", "UZB", "TKM", "KGZ", "TJK", "AZE", "ARM", "GEO", "MDA", "LTU", "LVA", "EST", "ABK", "OST", "PMR" };
        Check(soviet.All(tag => campaign.NationByTag(tag) is null), "the Soviet republics are not countries");
        var sov = campaign.NationByTag("SOV");
        var ddr = campaign.NationByTag("DDR");
        var deu = campaign.NationByTag("DEU");
        Check(sov is not null && ddr is not null && deu is not null, "the Soviet Union and the GDR exist beside West Germany");
        Check(sov!.Name == "Soviet Union" && sov.Color == "#B8312F" && sov.CapitalName.Contains("Moscow", StringComparison.OrdinalIgnoreCase) &&
              sov.MapIndex >= SecessionEvents.FirstDynamicMapIndex && sov.CustomFlag == "rus_communism",
            $"the USSR has its roster's name, colour, capital ({sov.CapitalName}) and flag, on a map index of its own");
        Check(deu!.Name == "West Germany" && deu.CapitalName.Contains("Bonn", StringComparison.OrdinalIgnoreCase), $"DEU is West Germany, governed from Bonn ({deu.CapitalName})");
        Check(ddr!.CapitalName.Contains("Berlin", StringComparison.OrdinalIgnoreCase), "the GDR is governed from Berlin");
        Check(campaign.Nations.Select((n, i) => n.Id == i).All(ok => ok), "countries are numbered by their place in the list");
        var east = new[] { "de_sn", "de_bb", "de_mv", "de_th", "de_st" };
        Check(east.All(id => campaign.States.First(s => s.Id == id).NationId == "DDR"), "the five eastern Lander are the GDR's");
        Check(campaign.States.Count(s => s.NationId == "SOV") > 150, $"the republics' regions are the Union's ({campaign.States.Count(s => s.NationId == "SOV")})");
        Check(sov.Gdp == 2000f && ddr.Gdp == 160f, "the figures its history writes are the ones it opens on");

        // 5. What was 2024's stays 2024's.
        Check(campaign.Wars.Count(w => !w.Ended) == 1 && campaign.Wars[0].Name == "Iran-Iraq War" &&
              campaign.NationById(campaign.Wars[0].AttackerId)?.Tag == "IRQ" &&
              campaign.States.First(s => s.MapIndex == campaign.Wars[0].ClaimedStateMapIndex).Name == "Khuzestan",
            "its opening war is its own, written as data (Iraq against Iran over Khuzestan), and the Russo-Ukrainian war is not opened");
        Check(Deterrence.Holders.ContainsKey("SOV") && !Deterrence.Holders.ContainsKey("RUS") && Deterrence.Holders.ContainsKey("ISR") &&
              Deterrence.Undeclared.Contains("ISR"), "the nuclear club is its own: the Soviet Union, and Israel undeclared");
        Check(campaign.Fleets.All(f => campaign.NationById(f.NationId)?.Tag is "SOV" or "USA" or "GBR") && campaign.Fleets.Count == 5,
            "the navies are the ones its history writes; 2024's compiled navies are not laid on it");
        var authored2024 = AuthoredNames2024();
        var leaked = campaign.Nations
            .SelectMany(n => new[] { Rulers.HeadOfState(campaign, n).Name, Rulers.HasDualExecutive(n) ? Rulers.HeadOfGovernment(campaign, n).Name : "" })
            .Where(name => name.Length > 0 && authored2024.Contains(name)).Distinct().ToList();
        Check(leaked.Count == 0, "no ruler of 2024 governs anywhere in 1986" + (leaked.Count > 0 ? ": " + string.Join(", ", leaked.Take(5)) : ""));
        Check(Rulers.HeadOfState(campaign, sov).Name == "Mikhail Gorbachev" && Rulers.HeadOfState(campaign, campaign.NationByTag("USA")).Name == "Ronald Reagan",
            "its own rulers are the ones its history writes (Gorbachev, Reagan)");

        // 4. Its rules, for it only.
        Check(campaign.Defines.ScenarioWarNegotiationLockDays == 240, "the manifest's defines patch is the scenario's rules");
        Check(ModOverlayPolicy.ScenarioLayer is not null && ModOverlayPolicy.IsBaseFileExcluded("events/99_wave6g_flashpoints.json") &&
              EventCatalog.All.All(e => !e.Id.StartsWith("w6g_", StringComparison.Ordinal)),
            "its exclude_paths keep 2024's flashpoint events out of its content");

        // 3 on the map, and 6: the checks pass on it.
        Check(ScenarioWorldCheck.AttachMap(campaign, out var message), "the map attaches: " + message);
        var map = campaign.ProvinceMap;
        int Province(float longitude, float latitude)
        {
            var column = (int)((longitude + 180f) / 360f * map.Width);
            var row = (int)((90f - latitude) / 180f * map.Height);
            return map.CellToProvince[row * map.Width + column];
        }
        Check(map.ProvinceToNation[Province(37.62f, 55.75f)] == sov.MapIndex && map.ProvinceToNation[Province(30.52f, 50.45f)] == sov.MapIndex,
            "Moscow and Kyiv are the Union's on the ground");
        Check(map.ProvinceToNation[Province(13.30f, 52.52f)] == deu.MapIndex && map.ProvinceToNation[Province(13.60f, 52.52f)] == ddr.MapIndex,
            "West Berlin is the Federal Republic's, by the scenario's province rows, and East Berlin the GDR's");
        Check(campaign.ScenarioTerritories.TryGetValue("SOV", out var union) && union.Length > 1000 &&
              FormableRestorations.Authored(campaign, "SOV").Length == union.Length,
            "what the Union holds on its first morning is its bookmark territory");
        var report = ScenarioWorldCheck.DayZero(campaign, ScenarioWorld.Locate(campaign.ScenarioId));
        foreach (var note in report.Notes) Console.WriteLine("INFO scenario pipeline: " + note);
        Check(report.Passed, "every province has an owner or nobody, every country a government, an ideology and a capital, " +
                             "no missing tag, the written GDP on day 0: " + string.Join("; ", report.Failures.Take(5)));
        Check(report.Notes.Any(n => n.StartsWith("12 authored GDP", StringComparison.Ordinal)), "twelve written economies are checked");

        // 7. It runs, and it saves and loads as itself.
        var fault = ScenarioWorldCheck.Run(campaign, 30);
        Check(fault is null, "thirty days run without a fault: " + fault);
        var snapshot = SaveSystem.ExportNetworkSnapshot(campaign, "");
        Campaign.CreateBootstrap(3);
        Check(ScenarioHistory.IsBase, "building 2024 puts the base history back");
        var loaded = SaveSystem.ImportNetworkSnapshot(snapshot, "").Campaign;
        Check(loaded is not null && loaded.OwnWorld && loaded.HistoryFolder == SkeletonId && loaded.ScenarioFlags is not null &&
              !loaded.ScenarioFlags.Contains(ScenarioWorld.SeedsFactions),
            "a save keeps the world of its own: its history folder and its flags");
        Check(ScenarioHistory.Folder == SkeletonId && Rulers.HeadOfState(loaded!, loaded.NationByTag("SOV")).Name == "Mikhail Gorbachev",
            "and loading it reads its own history again");
        Check(loaded.ScenarioTerritories.ContainsKey("SOV"), "with its bookmark territories");
    }

    /// <summary>Everyone 2024's history names as a head of state or of government.</summary>
    private static HashSet<string> AuthoredNames2024()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in GameDataLoader.DataFiles("history", "countries", "2024"))
        {
            if (!Path.GetFileName(file).Contains("rulers", StringComparison.OrdinalIgnoreCase)) continue;
            using var document = StructuredData.ReadDocument(file);
            foreach (var country in document.RootElement.EnumerateObject())
                foreach (var key in new[] { "head_of_state", "head_of_government" })
                    if (country.Value.ValueKind == JsonValueKind.Object && country.Value.TryGetProperty(key, out var name) &&
                        name.ValueKind == JsonValueKind.String && name.GetString() is { Length: > 0 } person)
                        names.Add(person);
        }
        // Elizabeth II was on the throne in both years; she is 1986's here, not a leak.
        names.Remove("Elizabeth II");
        return names;
    }
}
