using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Modding;
using DealOrForce.Simulation;

/// <summary>
/// The 1986 scenario (game/scenarios/1986, studio board T8): the test version a player can start
/// from the scenario list, on the data of history/&lt;category&gt;/1986.
///
///   1. it is listed beside 2024, opens on 1 January 1986 as the Soviet Union, builds without a complaint;
///   2. its 205 countries are its roster's: the Union, Yugoslavia, Czechoslovakia and the two Germanies
///      stand, their successor states do not;
///   3. its rulers, blocs, satellites, opening wars and nuclear club are the ones its history writes;
///   4. on the map Moscow and Kyiv are the Union's, West Berlin the Federal Republic's, Aden South Yemen's;
///   5. the scenario checks pass on its first morning;
///   6. it runs a year (<c>--days N</c>) without a fault and its countries live through it;
///   7. it saves and loads as itself, and 2024 opens with its recorded fingerprint afterwards.
///
/// <c>FormableTests --scenario-1986-only [--days N] [--seeds a,b]</c>; in the default run with one seed and 365 days.
/// </summary>
public static class Scenario1986Tests
{
    public const string Id = "1986";

    /// <summary>2024 on day 0, CreateBootstrap(42): the fingerprint ScenarioPipelineTests records.</summary>
    private const ulong Base2024Seed42DayZero = 15476982517201904408UL;

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("scenario 1986: " + label);
        Console.WriteLine("PASS scenario 1986: " + label);
    }

    [TestSuite("--scenario-1986-only", Order = 2924, IncludeInDefaultRun = true,
        Description = "The 1986 scenario: listed, its roster, rulers, blocs, wars, nuclear club and borders, day-0 checks, a year's run, save and load; 2024 unchanged.")]
    public static void Run(string[] args)
    {
        var daysAt = Array.IndexOf(args, "--days");
        var days = daysAt >= 0 && daysAt + 1 < args.Length && int.TryParse(args[daysAt + 1], out var d) ? d : 365;
        var seedsAt = Array.IndexOf(args, "--seeds");
        var seeds = seedsAt >= 0 && seedsAt + 1 < args.Length ? args[seedsAt + 1].Split(',').Select(int.Parse).ToArray() : new[] { 1986 };
        try
        {
            foreach (var seed in seeds) One(seed, days);
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
            new ModLoader().ApplyCampaignData(Campaign.CreateBootstrap(20261207));
        }
        Check(CampaignFingerprint.Of(Campaign.CreateBootstrap(42)) == Base2024Seed42DayZero,
            "after the 1986 world in the same process, 2024 opens with its recorded fingerprint");
    }

    private static void One(int seed, int days)
    {
        // 1. Listed, and what it opens on.
        var listed = ScenarioLibrary.Discover(Array.Empty<string>(), "");
        Check(listed.Count >= 2 && listed[0].Id == "2024" && listed.Any(e => e.Id == Id),
            "the scenario list shows 1986 beside 2024, 2024 first: " + string.Join(", ", listed.Select(e => e.Id)));
        var entry = listed.First(e => e.Id == Id);
        Check(entry.WorldFile.Length == 0 && entry.Manifest is { IsGenerated: true, Listed: true },
            "it is a world built from history, not a world file");
        var campaign = ScenarioLibrary.Create(entry, seed);
        new ModLoader().ApplyCampaignData(campaign);
        Check(ScenarioCatalog.LastWorldErrors.Count == 0,
            $"seed {seed}: the world builds without a complaint: " + string.Join("; ", ScenarioCatalog.LastWorldErrors.Take(8)));
        Check(campaign.OwnWorld && campaign.ScenarioId == Id && campaign.HistoryFolder == Id && ScenarioHistory.Folder == Id,
            "it is a world of its own and reads history/<category>/1986");
        Check(campaign.Date.Year == 1986 && campaign.Date.Month == 1 && campaign.Date.Day == 1, $"it opens on 1 January 1986 ({campaign.Date.Display()})");
        Check(campaign.Player?.Tag == "SOV" && campaign.HumanSeats.Count == 1, "as the Soviet Union, with one human seat");
        Check(!ScenarioWorld.Flag(campaign, ScenarioWorld.SeedsFactions), "2024's factions (the Houthis, the RSF) are not founded");
        Check(EventCatalog.All.All(e => !e.Id.StartsWith("w6g_", StringComparison.Ordinal)), "2024's flashpoint events are left out");

        // 2. Its countries.
        var roster = RosterTags();
        Check(roster.Count == 205, $"the roster lists 205 countries ({roster.Count})");
        var missing = roster.Where(tag => campaign.NationByTag(tag) is null).ToList();
        Check(missing.Count == 0, "every country of the roster exists" + (missing.Count > 0 ? ": missing " + string.Join(", ", missing.Take(10)) : ""));
        var successors = new[]
        {
            "RUS", "UKR", "BLR", "KAZ", "UZB", "TKM", "KGZ", "TJK", "AZE", "ARM", "GEO", "MDA", "LTU", "LVA", "EST",
            "SRB", "HRV", "BIH", "SVN", "MKD", "MNE", "KOS", "CZE", "SVK", "CUW", "SXM", "MHL", "FSM", "PLW", "NAM"
        };
        var standing = successors.Where(tag => campaign.NationByTag(tag) is { } n && campaign.HasOwnedLand(n)).ToList();
        Check(standing.Count == 0, "the successor states of 1991-1993 hold no ground" + (standing.Count > 0 ? ": " + string.Join(", ", standing) : ""));
        var sov = campaign.NationByTag("SOV");
        var deu = campaign.NationByTag("DEU");
        var ddr = campaign.NationByTag("DDR");
        var yug = campaign.NationByTag("YUG");
        var csk = campaign.NationByTag("CSK");
        var ymd = campaign.NationByTag("YMD");
        Check(sov!.Name == "Soviet Union" && sov.CapitalName.Contains("Moscow", StringComparison.OrdinalIgnoreCase), $"the Union is governed from Moscow ({sov.CapitalName})");
        Check(deu!.Name == "West Germany" && deu.CapitalName.Contains("Bonn", StringComparison.OrdinalIgnoreCase), $"DEU is West Germany, governed from Bonn ({deu.CapitalName})");
        Check(ddr!.CapitalName.Contains("Berlin", StringComparison.OrdinalIgnoreCase) && yug!.CapitalName.Contains("Belgrade", StringComparison.OrdinalIgnoreCase) &&
              csk!.CapitalName.Contains("Prague", StringComparison.OrdinalIgnoreCase) && ymd!.CapitalName.Contains("Aden", StringComparison.OrdinalIgnoreCase),
            "the GDR, Yugoslavia, Czechoslovakia and South Yemen have their capitals");
        Check(new[] { "de_sn", "de_bb", "de_mv", "de_th", "de_st" }.All(id => campaign.States.First(s => s.Id == id).NationId == "DDR"),
            "the five eastern Lander are the GDR's");
        Check(campaign.States.Count(s => s.NationId == "SOV") > 150, $"the republics' regions are the Union's ({campaign.States.Count(s => s.NationId == "SOV")})");

        // 3. Its rulers, blocs, satellites, wars and nuclear club.
        var wrongRulers = AuthoredHeads().Where(p => campaign.NationByTag(p.Key) is { } n && Rulers.HeadOfState(campaign, n).Name != p.Value)
            .Select(p => $"{p.Key} {Rulers.HeadOfState(campaign, campaign.NationByTag(p.Key)).Name} (written {p.Value})").ToList();
        Check(wrongRulers.Count == 0, "every head of state is the one 1986's history writes" + (wrongRulers.Count > 0 ? ": " + string.Join(", ", wrongRulers.Take(6)) : ""));
        Check(Rulers.HeadOfState(campaign, sov).Name == "Mikhail Gorbachev" && Rulers.HeadOfState(campaign, campaign.NationByTag("USA")).Name == "Ronald Reagan" &&
              Rulers.HeadOfGovernment(campaign, campaign.NationByTag("GBR")).Name == "Margaret Thatcher" && Rulers.HeadOfState(campaign, ddr).Name == "Erich Honecker",
            "Gorbachev, Reagan, Thatcher and Honecker govern");
        var nato = campaign.Organizations.FirstOrDefault(o => !o.Dissolved && o.Name == "NATO");
        var warsaw = campaign.Organizations.FirstOrDefault(o => !o.Dissolved && o.Name.Contains("Warsaw", StringComparison.OrdinalIgnoreCase));
        Check(nato is not null && nato.Members.Contains(campaign.NationByTag("USA").Id) && nato.Members.Contains(deu.Id) && !nato.Members.Contains(ddr.Id),
            "NATO stands, with the United States and West Germany");
        Check(warsaw is not null && warsaw.Members.Contains(sov.Id) && warsaw.Members.Contains(ddr.Id) && warsaw.Members.Contains(csk.Id),
            "the Warsaw Pact stands, with the Union, the GDR and Czechoslovakia");
        Check(SubjectSystem.OverlordOf(campaign, ddr)?.Tag == "SOV", "the GDR is the Union's satellite");
        var open = campaign.Wars.Where(w => !w.Ended).Select(w => w.Name).ToList();
        Check(open.Contains("Iran-Iraq War") && open.Count >= 3, "the opening wars are 1986's: " + string.Join(", ", open));
        Check(!open.Any(name => name.Contains("Ukrain", StringComparison.OrdinalIgnoreCase)), "the Russo-Ukrainian war is not opened");
        Check(Deterrence.Holders.ContainsKey("SOV") && Deterrence.Holders.ContainsKey("USA") && Deterrence.Holders.ContainsKey("CHN") &&
              !Deterrence.Holders.ContainsKey("RUS") && !Deterrence.Holders.ContainsKey("PRK"),
            "the nuclear club is 1986's: the Union, not Russia, and no North Korea");

        // 4. On the map; 5. the scenario checks.
        Check(ScenarioWorldCheck.AttachMap(campaign, out var message), "the map attaches: " + message);
        var map = campaign.ProvinceMap;
        int OwnerAt(float longitude, float latitude)
        {
            var column = (int)((longitude + 180f) / 360f * map.Width);
            var row = (int)((90f - latitude) / 180f * map.Height);
            return map.ProvinceToNation[map.CellToProvince[row * map.Width + column]];
        }
        Check(OwnerAt(37.62f, 55.75f) == sov.MapIndex && OwnerAt(30.52f, 50.45f) == sov.MapIndex && OwnerAt(76.9f, 43.25f) == sov.MapIndex,
            "Moscow, Kyiv and Alma-Ata are the Union's on the ground");
        Check(OwnerAt(13.30f, 52.52f) == deu.MapIndex && OwnerAt(13.60f, 52.52f) == ddr.MapIndex,
            "West Berlin is the Federal Republic's and East Berlin the GDR's");
        Check(OwnerAt(20.46f, 44.82f) == yug.MapIndex && OwnerAt(15.98f, 45.81f) == yug.MapIndex && OwnerAt(17.11f, 48.15f) == csk.MapIndex,
            "Belgrade and Zagreb are Yugoslavia's, Bratislava Czechoslovakia's");
        var report = ScenarioWorldCheck.DayZero(campaign, ScenarioWorld.Locate(campaign.ScenarioId));
        foreach (var note in report.Notes) Console.WriteLine($"INFO scenario 1986 seed {seed}: {note}");
        Check(report.Passed, "the day-0 checks pass: " + string.Join("; ", report.Failures.Take(8)));
        Check(report.Notes.Any(n => n.StartsWith("205 authored GDP", StringComparison.Ordinal)), "all 205 written economies open on their figures");

        // 6. A year.
        var alive = campaign.Nations.Count(n => n.Movement is null && campaign.HasOwnedLand(n));
        var started = DateTime.UtcNow;
        var fault = ScenarioWorldCheck.Run(campaign, days);
        Check(fault is null, $"seed {seed}: {days} days run without a fault ({(DateTime.UtcNow - started).TotalSeconds:0} s): {fault}");
        var after = campaign.Nations.Count(n => n.Movement is null && campaign.HasOwnedLand(n));
        Console.WriteLine($"INFO scenario 1986 seed {seed}: fingerprint after {days} days {CampaignFingerprint.Of(campaign)}; " +
                          $"{alive} countries with land on the first morning, {after} after; {campaign.Wars.Count(w => !w.Ended)} wars open");
        Check(after >= alive * 95 / 100, $"the countries live through it ({alive} with land at the start, {after} at the end)");
        Check(new[] { "SOV", "USA", "CHN", "DEU", "DDR", "YUG", "IND" }.All(tag => campaign.NationByTag(tag) is { } n && campaign.HasOwnedLand(n)),
            "the Union, the United States, China, both Germanies, Yugoslavia and India still stand");

        // 7. It saves and loads as itself.
        var snapshot = SaveSystem.ExportNetworkSnapshot(campaign, "");
        Campaign.CreateBootstrap(3);
        Check(ScenarioHistory.IsBase, "building 2024 puts the base history back");
        var loaded = SaveSystem.ImportNetworkSnapshot(snapshot, "").Campaign;
        Check(loaded is not null && loaded.OwnWorld && loaded.ScenarioId == Id && loaded.HistoryFolder == Id && loaded.Date.Year == campaign.Date.Year,
            "a save keeps the 1986 world and its date");
        Check(ScenarioHistory.Folder == Id && loaded.NationByTag("SOV") is not null, "and loading it reads 1986's history again");
    }

    /// <summary>The tags of history/countries/1986/00_roster.csv.</summary>
    private static List<string> RosterTags()
    {
        var path = GameDataLoader.DataFiles("history", "countries", Id).FirstOrDefault(f => Path.GetFileName(f) == "00_roster.csv")
                   ?? Path.Combine(GameDataLoader.DataFolder("history", "countries", Id) ?? "", "00_roster.csv");
        return File.ReadLines(path)
            .Where(line => line.Length > 0 && !line.StartsWith('#') && !line.StartsWith("tag,", StringComparison.Ordinal))
            .Select(line => line.Split(',')[0].Trim())
            .Where(tag => tag.Length > 0)
            .ToList();
    }

    /// <summary>Every head of state history/countries/1986/25_rulers.json writes, by tag.</summary>
    private static Dictionary<string, string> AuthoredHeads()
    {
        var heads = new Dictionary<string, string>(StringComparer.Ordinal);
        var folder = GameDataLoader.DataFolder("history", "countries", Id);
        using var document = StructuredData.ReadDocument(Path.Combine(folder ?? "", "25_rulers.json"));
        foreach (var country in document.RootElement.EnumerateObject())
            if (country.Value.ValueKind == JsonValueKind.Object && country.Value.TryGetProperty("head_of_state", out var name) &&
                name.ValueKind == JsonValueKind.String && name.GetString() is { Length: > 0 } person)
                heads[country.Name] = person;
        return heads;
    }
}
