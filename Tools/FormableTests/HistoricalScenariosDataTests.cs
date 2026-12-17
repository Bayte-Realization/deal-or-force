using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

/// <summary>
/// Validates T24 historical deliverables:
/// - W5: <c>game/history/cities/names.csv</c> and EN/RU era localization <c>91_historical_city_names.json</c>.
/// - W8 (1854) &amp; W9 (1619): full country rosters, figures, politics, rulers, blocs, wars/seeds, units,
///   and 30,673-row province ownership maps aligned with <c>game/history/provinces/ownership.csv</c>.
/// </summary>
public static class HistoricalScenariosDataTests
{
    private static readonly string[] ValidEras =
    {
        "confessional", "absolutism", "revolutions", "industrial", "imperialism",
        "total_war", "cold_war", "late_cold_war", "globalisation", "multipolar"
    };

    private static readonly HashSet<string> ValidTradePolicies = new(StringComparer.Ordinal)
    {
        "OpenMarkets", "BalancedTrade", "StrategicAutarky", "Protectionism"
    };

    private static readonly HashSet<string> TagFields = new(StringComparer.Ordinal)
    {
        "members", "between", "by", "to", "sponsor", "client", "war",
        "overlord", "subject", "attacker", "defender", "attackers", "defenders",
        "parent", "patrons", "lessor", "lessee", "holder", "tag", "pacts",
        "parties", "nations"
    };

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("historical scenarios: " + label);
        Console.WriteLine("PASS historical scenarios: " + label);
    }

    [TestSuite("--historical-scenarios-only", Order = 2924, IncludeInDefaultRun = true,
        Description = "Verify W5 historical city names and W8 (1854) / W9 (1619) scenario tables and province ownership parity.")]
    public static void Run()
    {
        ValidateHistoricalCityNames();

        var countries00 = LoadJsonKeys(Path.Combine(GameDataLoader.DataFolder("common")!, "countries", "00_countries.json"));
        var movementTags = LoadMovementTags();
        var baseLandPids = LoadBaseLandProvinceIds();

        var previousFolders = ScenarioContent.Folders;
        try
        {
            ScenarioContent.Use(ScenarioWorld.Locate("1854").ContentFolders());
            ValidateScenario("1854", minPolities: 220, minPop: 950_000_000L, maxPop: 1_350_000_000L,
                minFrontier: 3000, expectOccupiedController: "RUS",
                countries00, movementTags, baseLandPids);

            ScenarioContent.Use(ScenarioWorld.Locate("1619").ContentFolders());
            ValidateScenario("1619", minPolities: 260, minPop: 450_000_000L, maxPop: 650_000_000L,
                minFrontier: 10000, expectOccupiedController: null,
                countries00, movementTags, baseLandPids);
        }
        finally { ScenarioContent.Use(previousFolders); }

        ValidateEraContentAndCharacterPools();
    }

    private static void ValidateHistoricalCityNames()
    {
        var historyRoot = GameDataLoader.DataFolder("history")!;
        var namesPath = Path.Combine(historyRoot, "cities", "names.csv");
        Check(File.Exists(namesPath), "W5 history/cities/names.csv exists");

        var scenariosRoot = GameDataLoader.DataFolder("scenarios")!;
        var enLocPath = Path.Combine(scenariosRoot, "_eras", "modern_history", "content", "localization", "english", "91_historical_city_names.json");
        var ruLocPath = Path.Combine(scenariosRoot, "_eras", "modern_history", "content", "localization", "russian", "91_historical_city_names.json");
        Check(File.Exists(enLocPath) && File.Exists(ruLocPath), "W5 EN and RU 91_historical_city_names.json exist");

        using var enDoc = JsonDocument.Parse(File.ReadAllText(enLocPath));
        using var ruDoc = JsonDocument.Parse(File.ReadAllText(ruLocPath));
        var eraSet = new HashSet<string>(ValidEras, StringComparer.Ordinal);
        var validKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "era", "from_era", "until_era", "year_before", "year_after", "owner", "owner_ideology", "culture"
        };

        var lines = File.ReadAllLines(namesPath)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToList();
        Check(lines.Count > 50 && lines[0] == "city,name,condition", $"W5 header ok with {lines.Count - 1} entries");

        var badRows = new List<string>();
        foreach (var line in lines.Skip(1))
        {
            if (line.Contains('"')) { badRows.Add("quoted:" + line); continue; }
            var cols = line.Split(',');
            if (cols.Length != 3) { badRows.Add("cols:" + line); continue; }
            var (city, name, cond) = (cols[0], cols[1], cols[2]);
            if (CityCatalog.Find(city) is null) { badRows.Add("city:" + city); continue; }
            if (string.IsNullOrWhiteSpace(name) ||
                !enDoc.RootElement.TryGetProperty(name, out var enVal) || enVal.GetString() != name ||
                !ruDoc.RootElement.TryGetProperty(name, out var ruVal) || string.IsNullOrWhiteSpace(ruVal.GetString()))
            {
                badRows.Add("loc:" + name);
                continue;
            }
            foreach (var clause in cond.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var sep = clause.IndexOf("!=", StringComparison.Ordinal);
                var opLen = 2;
                if (sep < 0) { sep = clause.IndexOf('='); opLen = 1; }
                if (sep <= 0) { badRows.Add("clause:" + clause); break; }
                var k = clause[..sep];
                var v = clause[(sep + opLen)..];
                if (!validKeys.Contains(k)) { badRows.Add("key:" + k); break; }
                if ((k is "era" or "from_era" or "until_era") && !eraSet.Contains(v)) { badRows.Add("era:" + v); break; }
                if (k == "owner_ideology" && !IdeologyCatalog.Knows(v)) { badRows.Add("ideo:" + v); break; }
            }
        }
        Check(badRows.Count == 0, "W5 every city id, EN/RU localization, era and ideology condition valid" +
            (badRows.Count > 0 ? ": " + string.Join(", ", badRows.Take(6)) : ""));
    }

    private static void ValidateScenario(
        string year,
        int minPolities,
        long minPop,
        long maxPop,
        int minFrontier,
        string expectOccupiedController,
        HashSet<string> countries00,
        HashSet<string> movementTags,
        List<int> baseLandPids)
    {
        var historyRoot = GameDataLoader.DataFolder("history")!;
        var gfxRoot = GameDataLoader.DataFolder("gfx")!;
        var rosterPath = Path.Combine(historyRoot, "countries", year, "00_roster.csv");
        Check(File.Exists(rosterPath), $"{year} 00_roster.csv exists");

        var rosterText = File.ReadAllText(rosterPath);
        var rawLines = rosterText.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        Check(rawLines.All(l => !l.Contains('"')), $"{year} 00_roster.csv contains no double quotes");

        var rosterErrors = new List<string>();
        var rows = ScenarioWorldBuilder.ReadRoster(rosterText, $"{year}/00_roster.csv", rosterErrors);
        Check(rosterErrors.Count == 0, $"{year} ReadRoster parses cleanly: " + string.Join("; ", rosterErrors.Take(4)));
        Check(rows.Count >= minPolities, $"{year} polity count {rows.Count} >= {minPolities}");

        var rosterTags = new HashSet<string>(StringComparer.Ordinal);
        var seenMerges = new HashSet<string>(StringComparer.Ordinal);
        var rosterIssues = new List<string>();

        foreach (var row in rows)
        {
            if (!NewCountries.IsTag(row.Tag)) rosterIssues.Add($"badTag:{row.Tag}");
            if (!rosterTags.Add(row.Tag)) rosterIssues.Add($"dupTag:{row.Tag}");
            if (row.Source == "2024" && !countries00.Contains(row.Tag)) rosterIssues.Add($"missing2024:{row.Tag}");
            if (row.Source == "new" && countries00.Contains(row.Tag)) rosterIssues.Add($"newCollides2024:{row.Tag}");
            if (row.Source == "new" && movementTags.Contains(row.Tag)) rosterIssues.Add($"newCollidesMvt:{row.Tag}");
            if (CityCatalog.Find(row.Capital) is null) rosterIssues.Add($"badCap:{row.Tag}/{row.Capital}");
            if (!DemographyCatalog.Cultures.ContainsKey(row.Culture)) rosterIssues.Add($"badCul:{row.Tag}/{row.Culture}");
            if (!DemographyCatalog.Religions.ContainsKey(row.Religion)) rosterIssues.Add($"badRel:{row.Tag}/{row.Religion}");
            if (!string.IsNullOrEmpty(row.Flag) && !File.Exists(Path.Combine(gfxRoot, "flags", $"flag_{row.Flag}.png")) &&
                !File.Exists(Path.Combine(GameDataLoader.DataFolder("common")!, "flag_pictures", $"flag_{row.Flag}.png")))
                rosterIssues.Add($"badFlag:{row.Tag}/{row.Flag}");

            foreach (var m in row.Merges)
            {
                if (!countries00.Contains(m)) rosterIssues.Add($"badMerge:{row.Tag}/{m}");
                if (!seenMerges.Add(m)) rosterIssues.Add($"dupMerge:{m}");
            }
        }
        foreach (var m in seenMerges)
            if (rosterTags.Contains(m)) rosterIssues.Add($"mergeInRoster:{m}");

        Check(rosterIssues.Count == 0, $"{year} roster integrity ok" +
            (rosterIssues.Count > 0 ? ": " + string.Join(", ", rosterIssues.Take(6)) : ""));

        ValidateCountryJsonTables(historyRoot, year, rosterTags, minPop, maxPop);
        ValidateUnitsAndDiplomacy(historyRoot, year, rosterTags);
        ValidateFactionsAndMovements(historyRoot, year, rosterTags);
        ValidateOwnership(historyRoot, year, rosterTags, baseLandPids, minFrontier, expectOccupiedController);
    }

    private static void ValidateCountryJsonTables(
        string historyRoot, string year, HashSet<string> rosterTags, long minPop, long maxPop)
    {
        var countriesDir = Path.Combine(historyRoot, "countries", year);
        using var figsDoc = ParseForgiving(Path.Combine(countriesDir, "10_figures.json"));
        using var polsDoc = ParseForgiving(Path.Combine(countriesDir, "20_politics.json"));
        using var rulsDoc = ParseForgiving(Path.Combine(countriesDir, "25_rulers.json"));

        AssertExactTagKeys($"{year}/10_figures.json", figsDoc.RootElement, rosterTags);
        AssertExactTagKeys($"{year}/20_politics.json", polsDoc.RootElement, rosterTags);
        AssertExactTagKeys($"{year}/25_rulers.json", rulsDoc.RootElement, rosterTags);

        long totalPop = 0;
        var issues = new List<string>();
        foreach (var tag in rosterTags)
        {
            var f = figsDoc.RootElement.GetProperty(tag);
            var pop = f.GetProperty("population").GetInt64();
            var gdp = f.GetProperty("gdp").GetDouble();
            var tp = f.GetProperty("trade_policy").GetString() ?? "";
            totalPop += pop;
            if (pop <= 0 || gdp <= 0 || gdp >= 50 || !ValidTradePolicies.Contains(tp))
                issues.Add($"fig:{tag}");

            var p = polsDoc.RootElement.GetProperty(tag);
            var gov = p.GetProperty("government").GetString() ?? "";
            var ideo = p.GetProperty("ideology").GetString() ?? "";
            if (!GovernmentCatalog.Knows(gov) || !IdeologyCatalog.Knows(ideo))
                issues.Add($"pol:{tag}({gov}/{ideo})");
            if (p.TryGetProperty("laws", out var laws))
            {
                foreach (var law in laws.EnumerateArray())
                {
                    var id = law.GetString() ?? "";
                    if (PoliticalPolicyCatalog.Find(id) is not { Scope: "nation" })
                        issues.Add($"law:{tag}/{id}");
                }
            }

            var r = rulsDoc.RootElement.GetProperty(tag);
            var hos = r.GetProperty("head_of_state").GetString() ?? "";
            var tr = r.GetProperty("state_trait").GetString() ?? "";
            var age = r.GetProperty("state_age").GetInt32();
            if (string.IsNullOrWhiteSpace(hos) || Rulers.TraitOf(tr) is null || age < 10 || age > 95)
                issues.Add($"ruler:{tag}");
        }
        Check(issues.Count == 0, $"{year} figures/politics/rulers valid" +
            (issues.Count > 0 ? ": " + string.Join(", ", issues.Take(6)) : ""));
        Check(totalPop >= minPop && totalPop <= maxPop, $"{year} total population {totalPop:N0} in [{minPop:N0}, {maxPop:N0}]");
    }

    private static void ValidateUnitsAndDiplomacy(string historyRoot, string year, HashSet<string> rosterTags)
    {
        using var persDoc = ParseForgiving(Path.Combine(historyRoot, "units", year, "00_personnel.json"));
        AssertExactTagKeys($"{year}/00_personnel.json", persDoc.RootElement, rosterTags);

        using var fleetDoc = ParseForgiving(Path.Combine(historyRoot, "units", year, "01_fleets.json"));
        var fleetsEl = fleetDoc.RootElement.GetProperty("fleets");
        var badFleetTags = fleetsEl.EnumerateObject().Select(p => p.Name).Where(t => !rosterTags.Contains(t)).ToList();
        Check(badFleetTags.Count == 0, $"{year} 01_fleets tags all valid");

        var badRefs = new List<string>();
        foreach (var sub in new[] { Path.Combine("diplomacy", year), Path.Combine("conflicts", year) })
        {
            var dir = Path.Combine(historyRoot, sub);
            if (!Directory.Exists(dir)) { badRefs.Add("missingDir:" + sub); continue; }
            foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
            {
                using var doc = ParseForgiving(file);
                WalkTagReferences(doc.RootElement, rosterTags, Path.GetFileName(file), badRefs);
            }
        }
        Check(badRefs.Count == 0, $"{year} diplomacy and conflicts only reference valid roster tags" +
            (badRefs.Count > 0 ? ": " + string.Join(", ", badRefs.Take(6)) : ""));
    }

    private static void ValidateOwnership(
        string historyRoot,
        string year,
        HashSet<string> rosterTags,
        List<int> baseLandPids,
        int minFrontier,
        string expectOccupiedController)
    {
        var ownPath = Path.Combine(historyRoot, "provinces", year, "ownership.csv");
        Check(File.Exists(ownPath), $"{year} provinces/{year}/ownership.csv exists");

        var rows = File.ReadAllLines(ownPath)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#') && !l.StartsWith("province", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var firstPointIdx = rows.FindIndex(l => l.StartsWith('@'));
        var idRows = firstPointIdx < 0 ? rows : rows.Take(firstPointIdx).ToList();
        var pointRows = firstPointIdx < 0 ? new List<string>() : rows.Skip(firstPointIdx).ToList();
        Check(idRows.Count == baseLandPids.Count, $"{year} land province count {idRows.Count} == {baseLandPids.Count}");
        Check(pointRows.Count > 0 && pointRows.All(l => l.StartsWith('@')),
            $"{year} @lon,lat point overrides ({pointRows.Count}) are non-empty and placed last");

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var badEntries = new List<string>();
        var occupiedCount = 0;

        static bool IsUnorganized(string tag) => tag is "UNORG" or "none";

        for (var i = 0; i < idRows.Count; i++)
        {
            var parts = idRows[i].Split(';');
            if (parts.Length < 2 || !int.TryParse(parts[0], out var pid) || pid != baseLandPids[i])
            {
                badEntries.Add($"pidMismatch@{i}:{idRows[i]}");
                break;
            }
            var owner = parts[1];
            var controller = parts.Length >= 3 && !string.IsNullOrWhiteSpace(parts[2]) ? parts[2] : owner;
            if (!IsUnorganized(owner) && !rosterTags.Contains(owner)) badEntries.Add($"owner:{pid}={owner}");
            if (!IsUnorganized(controller) && !rosterTags.Contains(controller)) badEntries.Add($"ctrl:{pid}={controller}");
            if (owner != controller)
            {
                occupiedCount++;
                if (expectOccupiedController is not null && controller != expectOccupiedController)
                    badEntries.Add($"ctrlUnexpected:{pid}={owner}/{controller}");
            }
            counts[owner] = counts.GetValueOrDefault(owner) + 1;
        }

        foreach (var row in pointRows)
        {
            var parts = row.Split(';');
            if (parts.Length < 2 || !parts[0].StartsWith('@'))
            {
                badEntries.Add("badPointRow:" + row);
                continue;
            }
            var coords = parts[0][1..].Split(',');
            if (coords.Length != 2 ||
                !double.TryParse(coords[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var lon) ||
                !double.TryParse(coords[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) ||
                lon < -180 || lon > 180 || lat < -90 || lat > 90)
            {
                badEntries.Add("badCoords:" + parts[0]);
                continue;
            }
            var owner = parts[1];
            var controller = parts.Length >= 3 && !string.IsNullOrWhiteSpace(parts[2]) ? parts[2] : owner;
            if (!rosterTags.Contains(owner)) badEntries.Add($"ptOwner:{parts[0]}={owner}");
            if (!rosterTags.Contains(controller)) badEntries.Add($"ptCtrl:{parts[0]}={controller}");
            if (owner != controller)
            {
                occupiedCount++;
                if (expectOccupiedController is not null && controller != expectOccupiedController)
                    badEntries.Add($"ptCtrlUnexpected:{parts[0]}={owner}/{controller}");
            }
            counts[owner] = counts.GetValueOrDefault(owner) + 1;
        }

        Check(badEntries.Count == 0, $"{year} ownership pids, @lon,lat points and tags valid" +
            (badEntries.Count > 0 ? ": " + string.Join(", ", badEntries.Take(6)) : ""));

        var zeroTags = rosterTags.Where(t => counts.GetValueOrDefault(t) == 0).ToList();
        Check(zeroTags.Count == 0, $"{year} every roster polity holds >= 1 province or @lon,lat point" +
            (zeroTags.Count > 0 ? ": " + string.Join(", ", zeroTags.Take(6)) : ""));

        var unorg = counts.GetValueOrDefault("UNORG");
        var noneCount = counts.GetValueOrDefault("none");
        var frontier = unorg + noneCount;
        Check(unorg > 0 && frontier >= minFrontier,
            $"{year} unorganized ('UNORG'={unorg}, 'none'={noneCount}) frontier {frontier} >= {minFrontier}");
        if (expectOccupiedController is not null)
            Check(occupiedCount > 0, $"{year} has {occupiedCount} occupied provinces held by {expectOccupiedController}");
    }

    private static void ValidateFactionsAndMovements(string historyRoot, string year, HashSet<string> rosterTags)
    {
        var factionsPath = Path.Combine(historyRoot, "factions", year, "00_factions.json");
        var rfPath = Path.Combine(historyRoot, "countries", year, "26_rulers_factions.json");
        var mvtCommon = Path.Combine(GameDataLoader.DataFolder("common")!, "movements", $"50_movements_{year}.json");
        var mvtStaged = Path.Combine(GameDataLoader.DataFolder("scenarios")!, "_eras", "modern_history", "content", "common", "movements", $"50_movements_{year}.json");
        var mvtPath = File.Exists(mvtStaged) ? mvtStaged : mvtCommon;
        Check(File.Exists(factionsPath) && File.Exists(rfPath) && File.Exists(mvtPath),
            $"{year} factions, 26_rulers_factions and 50_movements_{year}.json exist");

        using var fDoc = ParseForgiving(factionsPath);
        var fArr = fDoc.RootElement.GetProperty("factions");
        var factionTags = new HashSet<string>(StringComparer.Ordinal);
        var issues = new List<string>();
        foreach (var f in fArr.EnumerateArray())
        {
            var tag = f.GetProperty("tag").GetString() ?? "";
            var parent = f.GetProperty("parent").GetString() ?? "";
            var gov = f.GetProperty("government").GetString() ?? "";
            var ideo = f.GetProperty("ideology").GetString() ?? "";
            if (!NewCountries.IsTag(tag) || rosterTags.Contains(tag) || !factionTags.Add(tag))
                issues.Add("factionTag:" + tag);
            if (!rosterTags.Contains(parent))
                issues.Add($"factionParent:{tag}/{parent}");
            if (!GovernmentCatalog.Knows(gov) || !IdeologyCatalog.Knows(ideo))
                issues.Add($"factionPol:{tag}({gov}/{ideo})");
            foreach (var p in f.GetProperty("peoples").EnumerateArray())
                if (!DemographyCatalog.Cultures.ContainsKey(p.GetString() ?? ""))
                    issues.Add($"factionCul:{tag}/{p.GetString()}");
        }
        Check(factionTags.Count > 0 && issues.Count == 0,
            $"{year} factions ({factionTags.Count}) valid" + (issues.Count > 0 ? ": " + string.Join(", ", issues.Take(6)) : ""));

        using var rfDoc = ParseForgiving(rfPath);
        AssertExactTagKeys($"{year}/26_rulers_factions.json", rfDoc.RootElement, factionTags);

        var regionIds = LoadRegionIds();
        using var mDoc = ParseForgiving(mvtPath);
        var mCount = 0;
        var mIssues = new List<string>();
        foreach (var prop in mDoc.RootElement.EnumerateObject())
        {
            mCount++;
            var m = prop.Value;
            var tag = m.GetProperty("tag").GetString() ?? "";
            if (tag.Length != 3 || !NewCountries.IsTag(tag) || rosterTags.Contains(tag)) mIssues.Add("mvtTag:" + tag);
            var worlds = m.GetProperty("worlds").EnumerateArray().Select(w => w.GetString()).ToList();
            if (!worlds.Contains(year)) mIssues.Add($"mvtWorld:{prop.Name}");
            var hq = m.GetProperty("headquarters").GetString() ?? "";
            if (!regionIds.Contains(hq)) mIssues.Add($"mvtHq:{prop.Name}/{hq}");
            foreach (var r in m.GetProperty("homeland").EnumerateArray())
                if (!regionIds.Contains(r.GetString() ?? "")) mIssues.Add($"mvtHome:{prop.Name}/{r.GetString()}");
            foreach (var s in m.GetProperty("support").EnumerateObject())
                if (!regionIds.Contains(s.Name)) mIssues.Add($"mvtSup:{prop.Name}/{s.Name}");
            foreach (var p in m.GetProperty("peoples").EnumerateArray())
                if (!DemographyCatalog.Cultures.ContainsKey(p.GetString() ?? "")) mIssues.Add($"mvtCul:{prop.Name}/{p.GetString()}");
        }
        Check(mCount > 0 && mIssues.Count == 0,
            $"{year} movements ({mCount}) valid" + (mIssues.Count > 0 ? ": " + string.Join(", ", mIssues.Take(6)) : ""));
    }

    private static void ValidateEraContentAndCharacterPools()
    {
        var scenariosRoot = GameDataLoader.DataFolder("scenarios")!;
        var erasContentRoot = Path.Combine(scenariosRoot, "_eras", "modern_history", "content", "common");

        var normsPath = Path.Combine(erasContentRoot, "eras", "95_era_norms.json");
        var axesPath = Path.Combine(erasContentRoot, "eras", "96_government_era_axes.json");
        var dynPath = Path.Combine(erasContentRoot, "dynasties", "10_historical_dynasties.json");
        var namesPath = Path.Combine(erasContentRoot, "character_names", "40_world_and_historical_cultures.json");
        Check(File.Exists(normsPath) && File.Exists(axesPath) && File.Exists(dynPath) && File.Exists(namesPath),
            "era norms, government era axes, historical dynasties and 40_world_and_historical_cultures.json exist");

        using var normsDoc = ParseForgiving(normsPath);
        string[] expectedMults =
        {
            "rural_supply_mult", "front_spread_weight", "entrench_fort_mult", "conscript_pop_cap",
            "brigade_upkeep_mult", "annex_infamy_mult", "sponsorship_mult", "casualty_consent_hit",
            "trade_dist_friction", "sanction_pain_mult", "literacy_drift_rate", "urban_migration_mult",
            "nuke_deterrence_mult"
        };
        int[] anchorYears = { 1619, 1854, 1914, 1946, 1986, 2024 };
        foreach (var y in anchorYears)
        {
            var eraEl = normsDoc.RootElement.GetProperty($"era_{y}");
            foreach (var mult in expectedMults)
            {
                var v = eraEl.GetProperty(mult).GetDouble();
                Check(!double.IsNaN(v) && !double.IsInfinity(v), $"era_{y}.{mult} finite");
            }
        }
        Check(true, "95_era_norms.json covers all 6 anchors x 13 multipliers");

        using var dynDoc = ParseForgiving(dynPath);
        var dynCount = dynDoc.RootElement.GetProperty("dynasties").EnumerateObject().Count();
        Check(dynCount >= 15, $"10_historical_dynasties.json defines {dynCount} >= 15 historical houses");

        var covered = new HashSet<string>(StringComparer.Ordinal);
        var poolDirs = new[]
        {
            Path.Combine(GameDataLoader.DataFolder("common")!, "character_names"),
            Path.Combine(erasContentRoot, "character_names")
        };
        var thinPools = new List<string>();
        foreach (var dir in poolDirs)
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
            {
                var isNewPoolFile = Path.GetFileName(file).Equals("40_world_and_historical_cultures.json", StringComparison.Ordinal);
                using var doc = ParseForgiving(file);
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                    var p = prop.Value;
                    if (isNewPoolFile)
                    {
                        var mc = p.TryGetProperty("male", out var m) ? m.GetArrayLength() : 0;
                        var fc = p.TryGetProperty("female", out var f) ? f.GetArrayLength() : 0;
                        var sc = p.TryGetProperty("family", out var fam) ? fam.GetArrayLength() : 0;
                        if (mc < 24 || fc < 24 || sc < 24) thinPools.Add($"{prop.Name}({mc}/{fc}/{sc})");
                    }
                    if (p.TryGetProperty("cultures", out var culs))
                        foreach (var c in culs.EnumerateArray())
                            if (c.GetString() is { } cid) covered.Add(cid);
                }
            }
        }
        var missingCultures = DemographyCatalog.Cultures.Keys.Where(c => !covered.Contains(c)).ToList();
        Check(thinPools.Count == 0, "all 40_world_and_historical_cultures.json pools have >= 24 male/female/family entries" +
            (thinPools.Count > 0 ? ": " + string.Join(", ", thinPools.Take(6)) : ""));
        Check(missingCultures.Count == 0,
            $"character name pools cover {covered.Count(DemographyCatalog.Cultures.ContainsKey)}/{DemographyCatalog.Cultures.Count} cultures" +
            (missingCultures.Count > 0 ? " missing: " + string.Join(", ", missingCultures.Take(8)) : ""));
    }

    private static HashSet<string> LoadRegionIds()
    {
        var dir = Path.Combine(GameDataLoader.DataFolder("history")!, "states", "2024");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
        {
            var name = Path.GetFileName(file);
            if (name.StartsWith("95_", StringComparison.Ordinal) ||
                name.StartsWith("96_", StringComparison.Ordinal) ||
                name.StartsWith("97_", StringComparison.Ordinal))
                continue;
            using var doc = ParseForgiving(file);
            foreach (var prop in doc.RootElement.EnumerateObject())
                ids.Add(prop.Name);
        }
        return ids;
    }

    private static void WalkTagReferences(JsonElement el, HashSet<string> rosterTags, string ctx, List<string> bad)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in el.EnumerateObject())
            {
                if (TagFields.Contains(prop.Name))
                    CollectTagValue(prop.Value, rosterTags, $"{ctx}.{prop.Name}", bad);
                else
                    WalkTagReferences(prop.Value, rosterTags, $"{ctx}.{prop.Name}", bad);
            }
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
                WalkTagReferences(item, rosterTags, ctx, bad);
        }
    }

    private static void CollectTagValue(JsonElement el, HashSet<string> rosterTags, string where, List<string> bad)
    {
        if (el.ValueKind == JsonValueKind.String)
        {
            var s = el.GetString() ?? "";
            if (!rosterTags.Contains(s)) bad.Add($"{where}={s}");
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
                CollectTagValue(item, rosterTags, where, bad);
        }
    }

    private static void AssertExactTagKeys(string label, JsonElement root, HashSet<string> rosterTags)
    {
        var keys = root.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var extra = keys.Where(k => !rosterTags.Contains(k)).ToList();
        var missing = rosterTags.Where(t => !keys.Contains(t)).ToList();
        Check(extra.Count == 0 && missing.Count == 0,
            $"{label} matches roster keys exactly (extra={extra.Count}, missing={missing.Count})");
    }

    private static JsonDocument ParseForgiving(string path) =>
        JsonDocument.Parse(File.ReadAllText(path), GameDataLoader.ForgivingJson);

    private static HashSet<string> LoadJsonKeys(string path)
    {
        using var doc = ParseForgiving(path);
        return doc.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
    }

    private static HashSet<string> LoadMovementTags()
    {
        var dir = Path.Combine(GameDataLoader.DataFolder("common")!, "movements");
        var tags = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
        {
            using var doc = ParseForgiving(file);
            foreach (var prop in doc.RootElement.EnumerateObject())
                if (prop.Value.ValueKind == JsonValueKind.Object &&
                    prop.Value.TryGetProperty("tag", out var t) && t.GetString() is { } s)
                    tags.Add(s);
        }
        return tags;
    }

    private static List<int> LoadBaseLandProvinceIds()
    {
        var path = Path.Combine(GameDataLoader.DataFolder("history")!, "provinces", "ownership.csv");
        return File.ReadAllLines(path)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#') && !l.StartsWith("province", StringComparison.OrdinalIgnoreCase))
            .Select(l => int.Parse(l.Split(';')[0]))
            .ToList();
    }
}
