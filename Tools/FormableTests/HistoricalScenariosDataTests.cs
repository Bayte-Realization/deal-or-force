using System;
using System.Collections.Generic;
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

        ValidateScenario("1854", minPolities: 135, minPop: 950_000_000L, maxPop: 1_350_000_000L,
            minFrontier: 3000, expectOccupiedController: "RUS",
            countries00, movementTags, baseLandPids);

        ValidateScenario("1619", minPolities: 135, minPop: 450_000_000L, maxPop: 650_000_000L,
            minFrontier: 10000, expectOccupiedController: null,
            countries00, movementTags, baseLandPids);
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
            if (!string.IsNullOrEmpty(row.Flag) && !File.Exists(Path.Combine(gfxRoot, "flags", $"flag_{row.Flag}.png")))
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
        string? expectOccupiedController)
    {
        var ownPath = Path.Combine(historyRoot, "provinces", year, "ownership.csv");
        Check(File.Exists(ownPath), $"{year} provinces/{year}/ownership.csv exists");

        var rows = File.ReadAllLines(ownPath)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#') && !l.StartsWith("province", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Check(rows.Count == baseLandPids.Count, $"{year} land province count {rows.Count} == {baseLandPids.Count}");

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var badEntries = new List<string>();
        var occupiedCount = 0;

        for (var i = 0; i < rows.Count; i++)
        {
            var parts = rows[i].Split(';');
            if (parts.Length < 3 || !int.TryParse(parts[0], out var pid) || pid != baseLandPids[i])
            {
                badEntries.Add($"pidMismatch@{i}:{rows[i]}");
                break;
            }
            var owner = parts[1];
            var controller = parts[2];
            if (owner != "none" && !rosterTags.Contains(owner)) badEntries.Add($"owner:{pid}={owner}");
            if (controller != "none" && !rosterTags.Contains(controller)) badEntries.Add($"ctrl:{pid}={controller}");
            if (owner != controller)
            {
                occupiedCount++;
                if (expectOccupiedController is not null && controller != expectOccupiedController)
                    badEntries.Add($"ctrlUnexpected:{pid}={owner}/{controller}");
            }
            counts[owner] = counts.GetValueOrDefault(owner) + 1;
        }

        Check(badEntries.Count == 0, $"{year} ownership pids and tags valid" +
            (badEntries.Count > 0 ? ": " + string.Join(", ", badEntries.Take(6)) : ""));

        var zeroTags = rosterTags.Where(t => counts.GetValueOrDefault(t) == 0).ToList();
        Check(zeroTags.Count == 0, $"{year} every roster polity holds >= 1 province" +
            (zeroTags.Count > 0 ? ": " + string.Join(", ", zeroTags.Take(6)) : ""));

        var frontier = counts.GetValueOrDefault("none");
        Check(frontier >= minFrontier, $"{year} frontier ('none') provinces {frontier} >= {minFrontier}");
        if (expectOccupiedController is not null)
            Check(occupiedCount > 0, $"{year} has {occupiedCount} occupied provinces held by {expectOccupiedController}");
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
