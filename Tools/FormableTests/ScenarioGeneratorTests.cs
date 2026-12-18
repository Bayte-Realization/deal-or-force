using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Modding;
using DealOrForce.Simulation;

/// <summary>
/// Step E9a of docs/ERAS_AND_CHARACTERS_DESIGN_RU.md (6, 8.2, 11): the generator builds a world from a
/// roster, a <c>country_merges</c> table and province rows, and nothing counts the map's countries.
///   1. the merges table reads in the format the second studio writes for 1986 (rule_type, match_key,
///      owner, controller, quoted notes), in JSON as common/country_merges, and its mistakes are named;
///   2. the test world of twenty countries (mods/_templates/scenario_test_20) builds without a complaint:
///      twenty countries, one of them new, every other country of the map merged by subregion, a region
///      and a province handed over by the table, one ground held under occupation, one nobody's; its
///      figures are its members' summed; it passes the scenario checks, runs and saves as itself;
///   3. a table without a roster keeps every country it does not merge;
///   4. 2024 is the world it was.
/// </summary>
public static class ScenarioGeneratorTests
{
    public const string TestWorldId = "test_20_countries";

    // PortAlpha 0.11.0.0 (14 December 2026): Value-Added/Services GDP, adaptive building scale, KOR taxes, Ganghwa Island, nuclear warheads (zero-guard fix moved 17587860662808847500 -> 14506536813504070092UL; was 15578630980274374763UL).
    private const ulong Base2024Seed42DayZero = Scenario2024GoldenTests.UnmappedSeed42Day0;

    private static readonly string[] TestWorldTags =
        { "USA", "MEX", "CUB", "BRA", "GBR", "WEU", "ITA", "RUS", "KAZ", "EGY", "NGA", "COD", "ETH", "ZAF", "TUR", "IND", "CHN", "JPN", "IDN", "AUS" };

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("scenario generator: " + label);
        Console.WriteLine("PASS scenario generator: " + label);
    }

    [TestSuite("--scenario-generator-only", Order = 3140, IncludeInDefaultRun = true,
        Description = "E9a: the generator from roster, country_merges (second studio's 1986 format and JSON) and province rows; the test world of twenty countries builds, passes the scenario checks, runs and saves; 2024 unchanged")]
    public static void Run()
    {
        try
        {
            MergesTable();
            TwentyCountries();
            MergesWithoutRoster();
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
            new ModLoader().ApplyCampaignData(Campaign.CreateBootstrap(20261208));
        }
        Check(CampaignFingerprint.Of(Campaign.CreateBootstrap(42)) == Base2024Seed42DayZero,
            "after worlds built from rosters and merges in the same process, 2024 opens with its recorded fingerprint");
    }

    private static void MergesTable()
    {
        // The second studio's table for 1986, as it is in game/history/countries/1986.
        var studio = GameDataLoader.DataFiles("history", "countries", "1986").FirstOrDefault(f => Path.GetFileName(f) == "01_tag_merges.csv")
                     ?? Path.Combine(GameDataLoader.DataFolder("history", "countries", "1986") ?? "", "01_tag_merges.csv");
        Check(File.Exists(studio), "the second studio's 1986 merges table is there");
        var errors = new List<string>();
        var rows = ScenarioWorldBuilder.ReadMerges(File.ReadAllText(studio), "01_tag_merges.csv", errors);
        Check(errors.Count == 0, "it reads in the fixed format without an error: " + string.Join("; ", errors.Take(3)));
        Check(rows.Count(r => r.Kind == ScenarioWorldBuilder.TagMerge) >= 200 &&
              rows.Any(r => r.Kind == ScenarioWorldBuilder.RegionOverride) && rows.Any(r => r.Kind == ScenarioWorldBuilder.ProvinceOverride),
            $"its countries, regions and provinces are told apart ({rows.Count(r => r.Kind == ScenarioWorldBuilder.TagMerge)} countries, " +
            $"{rows.Count(r => r.Kind == ScenarioWorldBuilder.RegionOverride)} regions, {rows.Count(r => r.Kind == ScenarioWorldBuilder.ProvinceOverride)} provinces)");
        Check(rows.Any(r => r is { Kind: ScenarioWorldBuilder.TagMerge, Key: "RUS", Owner: "SOV" }) &&
              rows.Any(r => r is { Kind: ScenarioWorldBuilder.TagMerge, Key: "PSE", Owner: "JOR", Controller: "ISR" }) &&
              rows.Any(r => r is { Key: "BRT", Owner: "none" }),
            "Russia is the Union's, the West Bank Jordan's and held by Israel, Bir Tawil nobody's: owner_1986 and controller_1986 are its owner and holder");

        errors.Clear();
        var quoted = ScenarioWorldBuilder.ReadMerges(
            "# a comment\nrule_type,match_key,owner,controller,notes\n" +
            "province_override,\"@13.30,52.52\",WEU,,\"West Berlin, the western sectors\"\n" +
            "tag_merge,UKR,RUS,,\"said \"\"so\"\"\"\n", "q.csv", errors);
        Check(errors.Count == 0 && quoted.Count == 2 && quoted[0].Key == "@13.30,52.52" && quoted[0].Owner == "WEU" &&
              quoted[1].Owner == "RUS" && quoted[1].Controller.Length == 0,
            "a quoted cell holds its commas, and a point is a key");

        errors.Clear();
        using (var json = JsonDocument.Parse("{\"//\": \"note\", \"RUS\": {\"into\": \"SOV\"}, \"UKR\": \"SOV\", \"PSE\": {\"into\": \"JOR\", \"controller\": \"ISR\"}}"))
        {
            var fromJson = ScenarioWorldBuilder.ReadMerges(json.RootElement, "m.json", errors);
            Check(errors.Count == 0 && fromJson.Count == 3 && fromJson.All(r => r.Kind == ScenarioWorldBuilder.TagMerge) &&
                  fromJson.Single(r => r.Key == "PSE").Controller == "ISR",
                "the same table in JSON, in the format of common/country_merges");
        }

        errors.Clear();
        ScenarioWorldBuilder.ReadMerges("tag,source\nRUS,2024\n", "bad.csv", errors);
        Check(errors.Count == 1 && errors[0].Contains("owner column", StringComparison.Ordinal), "a header without an owner column is named");
        errors.Clear();
        ScenarioWorldBuilder.ReadMerges("rule_type,match_key,owner\ncountry_swap,RUS,SOV\ntag_merge,UKR,\n", "bad.csv", errors);
        Check(errors.Count == 2 && errors[0].Contains("country_swap", StringComparison.Ordinal) && errors[1].Contains(":3:", StringComparison.Ordinal),
            "an unknown rule and a row without an owner are named, by line");
    }

    private static void TwentyCountries()
    {
        var entry = ScenarioLibrary.Find(TestWorldId);
        Check(entry is not null, "the test world of twenty countries is found by id among the templates");
        Check(!ScenarioLibrary.Discover(new[] { Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(entry!.ManifestFile)))! }, null)
                  .Any(e => e.Id == TestWorldId), "and kept out of the scenario list");
        var started = DateTime.UtcNow;
        var campaign = ScenarioLibrary.Create(entry, 20);
        new ModLoader().ApplyCampaignData(campaign);
        Console.WriteLine($"INFO scenario generator: the test world was built in {(DateTime.UtcNow - started).TotalSeconds:0.0} s");
        Check(ScenarioCatalog.LastWorldErrors.Count == 0, "it builds without a complaint: " + string.Join("; ", ScenarioCatalog.LastWorldErrors.Take(5)));
        Check(campaign.OwnWorld && campaign.HistoryFolder == TestWorldId && campaign.Date.Year == 2000 && campaign.Player?.Tag == "WEU",
            "it is a world of its own, reading its own history, opening on 1 January 2000 as the Western European Union");

        var countries = campaign.Nations.Where(n => n.Movement is null).Select(n => n.Tag).OrderBy(t => t, StringComparer.Ordinal).ToArray();
        Check(countries.SequenceEqual(TestWorldTags.OrderBy(t => t, StringComparer.Ordinal)),
            $"its countries are the roster's twenty and no others ({countries.Length}: {string.Join(" ", countries.Take(25))})");
        var weu = campaign.NationByTag("WEU")!;
        Check(weu.MapIndex >= SecessionEvents.FirstDynamicMapIndex && weu.Name == "Western European Union" &&
              weu.CapitalName.Contains("Brussels", StringComparison.OrdinalIgnoreCase) && weu.Color == "#3A5BA0",
            $"the country it adds has its roster's name, colour and capital ({weu.CapitalName}) on a map index of its own");
        Check(campaign.Nations.Select((n, i) => n.Id == i).All(ok => ok), "countries are numbered by their place in the list");

        // The figures follow the ground: a bloc of whole countries is their sum.
        var rows = WorldMapTables.CountryRows.Select(row => row.Split('|')).Where(parts => parts.Length >= 10).ToList();
        long MapPopulation(string region) => rows.Where(parts => parts[4] == region && !CountryMerges.IsMerged(ScenarioCatalog.CountryTag(parts)))
            .Sum(parts => long.Parse(parts[5]));
        var caribbean = MapPopulation("Caribbean");
        var cuba = campaign.NationByTag("CUB")!.Population;
        Check(Math.Abs(cuba - caribbean) <= caribbean * 0.02,
            $"Cuba's bloc has the people of the whole Caribbean of the map ({cuba:N0} against {caribbean:N0})");
        Check(weu.Population > campaign.NationByTag("GBR")!.Population && weu.Gdp > campaign.NationByTag("GBR")!.Gdp,
            $"the Western European Union has the people and the economy of its members ({weu.Population:N0}, {weu.Gdp:0} bn)");

        // The table's regions, provinces, occupation and nobody's ground.
        var east = new[] { "de_sn", "de_bb", "de_mv", "de_th", "de_st" };
        Check(east.All(id => campaign.States.First(s => s.Id == id).NationId == "RUS"), "the five eastern Lander are handed east by region (state_override)");
        Check(campaign.States.Where(s => s.Id.StartsWith("de_", StringComparison.Ordinal) && !east.Contains(s.Id)).All(s => s.NationId == "WEU"),
            "the rest of Germany is the Western European Union's (tag_merge)");
        Check(ScenarioWorldCheck.AttachMap(campaign, out var message), "the map attaches: " + message);
        var map = campaign.ProvinceMap;
        int Province(float longitude, float latitude)
        {
            var column = (int)((longitude + 180f) / 360f * map.Width);
            var row = (int)((90f - latitude) / 180f * map.Height);
            return map.CellToProvince[row * map.Width + column];
        }
        var rus = campaign.NationByTag("RUS")!;
        var usa = campaign.NationByTag("USA")!;
        Check(map.ProvinceToNation[Province(13.30f, 52.52f)] == weu.MapIndex && map.ProvinceToNation[Province(13.60f, 52.52f)] == rus.MapIndex,
            "West Berlin is the Western European Union's by the table's province rows, East Berlin Russia's by its region");
        // A country of the map by its provinces: those of the regions the map's table gives it.
        List<int> ProvincesOfMapCountry(string tag)
        {
            var index = rows.Where(parts => ScenarioCatalog.CountryTag(parts) == tag).Select(parts => int.Parse(parts[0])).First();
            var regions = WorldMapTables.StateRows.Select(row => row.Split('|')).Where(parts => int.Parse(parts[2]) == index)
                .Select(parts => int.Parse(parts[0])).ToHashSet();
            return Enumerable.Range(1, map.ProvinceCount).Where(p => !map.IsWater(p) && regions.Contains(map.ProvinceToState[p])).ToList();
        }
        var stPierre = ProvincesOfMapCountry("SPM");
        Check(stPierre.Count > 0 && stPierre.All(p => map.ProvinceToNation[p] == usa.MapIndex && campaign.ProvinceController[p] == weu.MapIndex),
            $"Saint-Pierre-et-Miquelon ({stPierre.Count} province(s)) is owned by the United States and held by the Western European Union (a controller in the table)");
        var norfolk = ProvincesOfMapCountry("NFK");
        Check(norfolk.Count > 0 && norfolk.All(p => map.ProvinceToNation[p] == 0), $"Norfolk Island ({norfolk.Count} province(s)) is nobody's ('none')");
        var report = ScenarioWorldCheck.DayZero(campaign, ScenarioWorld.Locate(campaign.ScenarioId));
        foreach (var note in report.Notes) Console.WriteLine("INFO scenario generator: " + note);
        Check(report.Passed, "it passes the scenario checks: " + string.Join("; ", report.Failures.Take(5)));

        var fault = ScenarioWorldCheck.Run(campaign, 30);
        Check(fault is null, "thirty days run without a fault: " + fault);
        var snapshot = SaveSystem.ExportNetworkSnapshot(campaign, "");
        Campaign.CreateBootstrap(3);
        var loaded = SaveSystem.ImportNetworkSnapshot(snapshot, "").Campaign;
        Check(loaded is not null && loaded.OwnWorld && loaded.HistoryFolder == TestWorldId &&
              loaded.Nations.Count(n => n.Movement is null && loaded.HasOwnedLand(n)) == campaign.Nations.Count(n => n.Movement is null && campaign.HasOwnedLand(n)) &&
              CampaignFingerprint.Of(loaded) == CampaignFingerprint.Of(campaign),
            "it saves and loads as itself: its history, its countries, its fingerprint");
    }

    /// <summary>A table and no roster: every country of the map that the table does not hand to another stays.</summary>
    private static void MergesWithoutRoster()
    {
        var root = Path.Combine(Path.GetTempPath(), "dof-merges-" + Guid.NewGuid().ToString("N"));
        try
        {
            var directory = Path.Combine(root, "scenarios", "merged");
            Directory.CreateDirectory(directory);
            Directory.CreateDirectory(Path.Combine(root, "history", "countries", "merged"));
            File.WriteAllText(Path.Combine(root, "history", "countries", "merged", "01_country_merges.json"),
                "{ \"UKR\": { \"into\": \"RUS\" }, \"BLR\": \"RUS\", \"MDA\": \"none\", \"GEO\": { \"into\": \"GEO\", \"controller\": \"RUS\" } }");
            File.WriteAllText(Path.Combine(directory, "scenario.json"),
                "{ \"id\": \"merged\", \"name\": \"Merged\", \"history\": \"merged\", \"history_inherits\": { \"capitals\": \"2024\" }, " +
                "\"country_merges\": \"history/countries/merged/01_country_merges.json\", \"player_country\": \"RUS\" }");
            var basePass = Campaign.CreateBootstrap(9).Nations.Count;
            var campaign = ScenarioCatalog.CreateBaseCampaign(9, Path.Combine(directory, "scenario.json"));
            Check(ScenarioCatalog.LastWorldErrors.Count == 0, "a world of a merges table alone builds: " + string.Join("; ", ScenarioCatalog.LastWorldErrors.Take(3)));
            Check(campaign.NationByTag("UKR") is null && campaign.NationByTag("BLR") is null && campaign.NationByTag("MDA") is null &&
                  campaign.NationByTag("GEO") is not null && campaign.NationByTag("FRA") is not null,
                "the merged countries are gone, and every country the table does not merge is there - Georgia, kept by its own row, too");
            Check(campaign.States.All(s => s.NationId is not ("UKR" or "BLR" or "MDA")) &&
                  campaign.States.Count(s => s.Iso.StartsWith("UA-", StringComparison.Ordinal) && s.NationId == "RUS") > 20 &&
                  campaign.States.Count(s => s.Iso.StartsWith("MD-", StringComparison.Ordinal) && s.NationMapIndex == 0) >= 1,
                $"Ukraine's regions are Russia's ({campaign.States.Count(s => s.Iso.StartsWith("UA-", StringComparison.Ordinal) && s.NationId == "RUS")}), " +
                $"Moldova's nobody's ({campaign.States.Count(s => s.Iso.StartsWith("MD-", StringComparison.Ordinal) && s.NationMapIndex == 0)})");
            Check(campaign.Nations.Count(n => n.Movement is null) <= basePass, "nothing counted the map's countries");

            // Its mistakes, each named once.
            File.WriteAllText(Path.Combine(root, "history", "countries", "merged", "01_country_merges.json"),
                "{ \"UKR\": \"SOV\", \"QQQ\": \"RUS\", \"GEO\": { \"into\": \"GEO\", \"controller\": \"ZZZ\" } }");
            ScenarioCatalog.CreateBaseCampaign(9, Path.Combine(directory, "scenario.json"));
            var errors = ScenarioCatalog.LastWorldErrors;
            Check(errors.Count(e => e.Contains("SOV", StringComparison.Ordinal)) == 1 && errors.Any(e => e.Contains("QQQ", StringComparison.Ordinal)) &&
                  errors.Any(e => e.Contains("ZZZ", StringComparison.Ordinal)),
                "a merge into a country the world does not have, a country the map does not have and a holder that is no country are named once each: " +
                string.Join("; ", errors.Take(4)));
        }
        finally
        {
            ScenarioHistory.UseBase();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
