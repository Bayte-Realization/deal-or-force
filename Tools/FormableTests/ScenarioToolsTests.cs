using System;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

/// <summary>
/// Step E12 of docs/ERAS_AND_CHARACTERS_DESIGN_RU.md (10.1, 10.3, 11): the tools a scenario is accepted
/// with, checked by running them.
///   - <c>FormableTests --scenario-only &lt;id&gt;</c> runs on the test world of twenty countries: its day-0
///     checks and a run;
///   - the scenario checks see what the design lists for the first morning that the world can tell
///     today: a ruler younger than sixteen, a person of 2024's history governing another world;
///   - the era trace (<c>SimBench --scenario &lt;id&gt; --era-trace</c>) has its columns fixed, the ones the
///     eras' core has not built printing "-" with the step that fills them, measures a world in the
///     ranges of 2024, and reads it without moving its fingerprint.
/// </summary>
public static partial class ScenarioToolsTests
{
    // PortAlpha 0.11.0.0 (14 December 2026): Value-Added/Services GDP, adaptive building scale, KOR taxes, Ganghwa Island, nuclear warheads (zero-guard fix moved 17587860662808847500 -> 14506536813504070092UL; was 15578630980274374763UL).
    private const ulong Base2024Seed42DayZero = Scenario2024GoldenTests.UnmappedSeed42Day0;

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("scenario tools: " + label);
        Console.WriteLine("PASS scenario tools: " + label);
    }

    [TestSuite("--scenario-tools-only", Order = 3142, IncludeInDefaultRun = true,
        Description = "E12: FormableTests --scenario-only on the test world of twenty, the first-morning checks of rulers (age, 2024's people), the era trace's columns and measures")]
    public static void Run()
    {
        try
        {
            EraTraceColumns();
            ScenarioOnlyRuns();
            RulerChecks();
            DormantFactionReferences();
            FactionPackageReferences();
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
            new ModLoader().ApplyCampaignData(Campaign.CreateBootstrap(20261208));
        }
        Check(CampaignFingerprint.Of(Campaign.CreateBootstrap(42)) == Base2024Seed42DayZero, "2024 opens with its recorded day-0 fingerprint after the tools ran");
    }

    private static void EraTraceColumns()
    {
        var names = EraTrace.Columns.Select(c => c.Name).ToArray();
        Check(names.Length == 26 && names[0] == "year" && names[1] == "era" && names.Contains("stage_p50") && names.Contains("norms") &&
              names.Contains("gdp_per_head") && names.Contains("elections") && names.Contains("unit_generations") &&
              names.Contains("forced_eras") && names.Contains("day_ms") && names.Contains("alloc_kb_day") && names.Contains("save_kb") &&
              names[^1] == "heap_mb" && names.Distinct().Count() == names.Length,
            "the trace's columns are the relay's, in order and once each (" + string.Join(" ", names) + ")");
        var header = EraTrace.Header();
        Check(header.Contains("era(R2)", StringComparison.Ordinal) && header.Contains("stage_p50(R4)", StringComparison.Ordinal) &&
              header.Contains("norms(R5)", StringComparison.Ordinal) && header.Contains("unit_generations(R6)", StringComparison.Ordinal) &&
              header.Contains(" population_bn ", StringComparison.Ordinal),
            "the header names the step that fills each column still printed as '-'");

        var world = Campaign.CreateBootstrap(42);
        var before = CampaignFingerprint.Of(world);
        var window = EraTrace.Begin(world);
        var row = EraTrace.Measure(world, window, 12.5, 40.25, 5L * 1024 * 1024);
        Check(CampaignFingerprint.Of(world) == before, "measuring a row reads the world and does not move its fingerprint");
        var line = EraTrace.Format(row);
        Console.WriteLine("INFO scenario tools: " + line);
        double Number(string column) => double.Parse(row[column], System.Globalization.CultureInfo.InvariantCulture);
        Check(row["year"] == "2024" && row["era"] == "-" && row["stage_p50"] == "-" && row["norms"] == "-" && row["forced_eras"] == "-",
            "2024 has no era yet: its era, stages, norms and forced eras print '-'");
        Check(Number("population_bn") is > 7 and < 9.5 && Number("gdp_per_head") is > 5000 and < 30000 &&
              Number("literacy") is > 0.6 and < 1 && Number("urban") is > 0.3 and < 0.9,
            $"2024 measures in its own ranges: {row["population_bn"]} bn people, {row["gdp_per_head"]} $ a head, literacy {row["literacy"]}, urban {row["urban"]}");
        Check(int.Parse(row["countries"]) is > 150 and < 300 && int.Parse(row["independent"]) <= int.Parse(row["countries"]) &&
              Number("elections") is > 0.2 and <= 1 && Number("mobilisation") is > 0 and < 0.05 && int.Parse(row["wars_open"]) >= 1,
            $"{row["countries"]} countries, {row["independent"]} independent, {row["elections"]} of them electing, {row["mobilisation"]} of people under arms, {row["wars_open"]} war(s)");
        Check(row["day_ms"] == "12.50" && row["alloc_kb_day"] == "40.2" && row["save_kb"] == "5120" && line.StartsWith("ERA_TRACE year=2024 era=- ", StringComparison.Ordinal) &&
              line.Split(' ').Length == names.Length + 1,
            "the cost of a day, the garbage and the save are the caller's measures, printed in the line in their places");

        // Annexations: a country that held land when the window opened and holds none now.
        var landed = world.Nations.First(n => world.HasOwnedLand(n) && n.Movement is null);
        window.Landed.Clear();
        window.Landed.Add(landed.Id);
        var landless = world.AddNation(new Nation { Tag = "ZZT", Iso = "ZZT", Name = "Landless", Color = "#777777", MapIndex = SecessionEvents.FreeMapIndex(world) });
        window.Landed.Add(landless.Id);
        Check(EraTrace.Measure(world, window)["annexations"] == "1", "a country that had land when the window opened and has none now counts as annexed");
    }

    private static void ScenarioOnlyRuns()
    {
        // The tool itself, as the owner runs it, on the test world: build, map, day-0 checks, a month.
        ScenarioCheckTests.RunOne(new[] { "--scenario-only", ScenarioGeneratorTests.TestWorldId, "--days", "30", "--seeds", "7" });
        Check(ScenarioHistory.IsBase, "FormableTests --scenario-only test_20_countries passes, and puts the base history back");
    }

    private static void DormantFactionReferences()
    {
        foreach (var (id, tag, other) in new[]
        {
            ("1619", "DON", "ZAP"), ("1854", "NIA", "SHX"),
            ("1986_neutral", "CDK", "YSP"), ("2024_neutral", "HTH", "RSF")
        })
        {
            var entry = ScenarioLibrary.Find(id);
            Check(entry is not null, $"scenario {id} is available");
            var c = ScenarioLibrary.Create(entry!, 7);
            new ModLoader().ApplyCampaignData(c);
            Check(ScenarioWorldCheck.AttachMap(c, out var message), $"{id} starting map attaches: {message}");
            var world = ScenarioWorld.Locate(c.ScenarioId);
            var opening = ScenarioWorldCheck.DayZero(c, world);
            Check(opening.Passed && c.NationByTag(tag) is null &&
                  ScenarioWorldCheck.NamedTags(c, world).Count(t => t.Tag == tag) >= 2,
                $"{id} records {tag} and its leader without founding it: " + string.Join(", ", opening.Failures.Take(4)));

            var manifest = world.Manifest;
            var player = manifest.PlayerCountry;
            var war = new StartingWarSpec { Attacker = other, Defender = "MISSING_TAG" };
            try
            {
                manifest.PlayerCountry = tag;
                manifest.StartingWars.Add(war);
                var errors = ScenarioWorldCheck.DayZero(c, world).Failures;
                Check(errors.Any(f => f.Contains($"player_country names {tag},")) &&
                      errors.Any(f => f.Contains($"starting_wars names {other},")) &&
                      errors.Any(f => f.Contains("starting_wars names MISSING_TAG,")),
                    $"{id} dormant tags cannot be the player or a belligerent, unknown tags fail too");
            }
            finally
            {
                manifest.PlayerCountry = player;
                manifest.StartingWars.Remove(war);
            }
            c.ScenarioFlags.Add(ScenarioWorld.SeedsFactions);
            Check(ScenarioWorldCheck.DayZero(c, world).Failures.Any(f => f.Contains($" names {tag},")),
                $"{id} a missing faction fails when founding is enabled");
        }
    }

    private static void RulerChecks()
    {
        var entry = ScenarioLibrary.Find(ScenarioGeneratorTests.TestWorldId);
        Check(entry is not null, "the test world is found");
        var campaign = ScenarioLibrary.Create(entry!, 11);
        var world = ScenarioWorld.Locate(campaign.ScenarioId);
        var report = ScenarioWorldCheck.DayZero(campaign, world);
        Check(report.Passed && report.Notes.Any(n => n.Contains("ruler(s) checked", StringComparison.Ordinal) && n.Contains("none of 2024's", StringComparison.Ordinal)),
            "the test world's rulers pass: none younger than sixteen, none of 2024's (" +
            report.Notes.FirstOrDefault(n => n.Contains("ruler", StringComparison.Ordinal)) + ")" + string.Join("; ", report.Failures.Take(3)));

        var weu = campaign.NationByTag("WEU")!;
        weu.HeadOfStateName = "Test Child";
        weu.HeadOfStateBirthYear = campaign.Defines.StartYear - 9;
        var usa = campaign.NationByTag("USA")!;
        usa.HeadOfStateName = "Joe Biden";
        usa.HeadOfStateBirthYear = 1942;
        report = ScenarioWorldCheck.DayZero(campaign, world);
        Check(report.Failures.Any(f => f.Contains("WEU", StringComparison.Ordinal) && f.Contains("Test Child", StringComparison.Ordinal) &&
                                       f.Contains("less than 16 years", StringComparison.Ordinal)),
            "a ruler born nine years before the start is named");
        Check(report.Failures.Any(f => f.Contains("USA", StringComparison.Ordinal) && f.Contains("Joe Biden", StringComparison.Ordinal) &&
                                       f.Contains("2024's history", StringComparison.Ordinal)),
            "a person of 2024's history governing a world that does not read 2024's countries is named");

        // The same person in the base world is no leak: it reads 2024's countries.
        ScenarioHistory.UseBase();
        var baseWorld = Campaign.CreateBootstrap(5);
        var baseReport = ScenarioWorldCheck.DayZero(baseWorld, ScenarioWorld.Locate(ScenarioHistory.BaseScenarioId));
        Check(!baseReport.Failures.Any(f => f.Contains("2024's history", StringComparison.Ordinal) || f.Contains("less than 16 years", StringComparison.Ordinal)),
            "in the 2024 world 2024's people govern, and nobody is younger than sixteen: " +
            string.Join("; ", baseReport.Failures.Where(f => f.Contains("born", StringComparison.Ordinal)).Take(3)));
    }
}
