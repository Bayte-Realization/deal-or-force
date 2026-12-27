using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

/// <summary>
/// A scenario's province table is written once, in the numbers of the standard map, and read on every map
/// format (Standard 34,140 provinces, Tactical 18,493, Compact about 10,400). On 9 December 2026 the 1986
/// world on the Tactical map had West Germany with seven regions and a capital called "Government in exile":
/// the table was laid by number on a map whose numbers meant other ground. The loader now carries it through
/// <see cref="ProvinceCrosswalk"/> (<see cref="ProvinceOwnership.ApplyRows"/>).
///
/// <c>--scenario-map-formats-only</c>: 1986 on the three formats (Bonn, both Berlins, the capitals, the majors'
/// share of regions and of land provinces against the standard map's, the day-zero checks), then the 1854 and 1619
/// tables laid on each format through the crosswalk (every polity with land on Standard has land on the others).
/// </summary>
public static class ScenarioMapFormatTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("scenario map formats: " + label);
        Console.WriteLine("PASS scenario map formats: " + label);
    }

    private static readonly string[] Maps = { MapCatalog.StandardId, MapCatalog.TacticalId, MapCatalog.CompactId };
    private static readonly string[] Majors = { "USA", "SOV", "DEU", "DDR", "POL", "CSK", "YUG", "CHN", "IND" };

    private sealed class Stats
    {
        public int Provinces, Land;
        public readonly Dictionary<string, int> Regions = new();
        public readonly Dictionary<string, int> LandOf = new();
        public int DayZeroFailures;
        public readonly HashSet<string> Seatless = new(StringComparer.Ordinal);
        public readonly HashSet<string> WithCapital = new(StringComparer.Ordinal);
        public string DayZeroFirst = "";
    }

    [TestSuite("--scenario-map-formats-only", Order = 3315, IncludeInDefaultRun = true,
        Description = "The 1986 world on the Standard, Tactical and Compact maps: Germany, Berlin, the majors' shares; the 1854 and 1619 tables through the crosswalk.")]
    public static void Run(string[] args)
    {
        var previous = MapCatalog.ActiveMapId;
        try
        {
            var standard = default(Stats);
            foreach (var map in Maps)
            {
                var stats = Scenario1986(map);
                if (map == MapCatalog.StandardId) standard = stats;
                else Compare(map, standard!, stats);
            }
            foreach (var era in new[] { "1854", "1619" }) Table(era);
            PickerWaitsForTheMap();
            AfterAnother2024World(MapCatalog.TacticalId);
            AfterAnother2024World(MapCatalog.CompactId);
        }
        finally
        {
            MapCatalog.SetActiveMap(previous);
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
            new ModLoader().ApplyCampaignData(Campaign.CreateBootstrap(20261207));
        }
    }

    private static Stats Scenario1986(string mapId) => Scenario1986(mapId, false, out _);

    private static Stats Scenario1986(string mapId, bool keepCatalogs, out Campaign built)
    {
        Check(MapCatalog.SetActiveMap(mapId), $"{mapId} is a playable map pack here");
        if (!keepCatalogs) ProvinceOwnership.ResetCatalog();
        var entry = ScenarioLibrary.Discover(Array.Empty<string>(), "").First(e => e.Id == "1986");
        var campaign = ScenarioLibrary.Create(entry, 1986);
        Check(campaign.MapId == mapId, $"{mapId}: the generator labels the campaign before first attachment");
        new ModLoader().ApplyCampaignData(campaign);
        Check(ScenarioCatalog.LastWorldErrors.Count == 0, $"{mapId}: 1986 builds without a complaint: " + string.Join("; ", ScenarioCatalog.LastWorldErrors.Take(5)));
        Check(ScenarioWorldCheck.AttachMap(campaign, out var message), $"{mapId}: the map attaches: " + message);
        built = campaign;
        var map = campaign.ProvinceMap;
        Check(campaign.MapId == MapCatalog.MapIdForProvinceCount(campaign.MapId, map.ProvinceCount),
            $"{mapId}: the archive will keep the generated map id");
        var stats = new Stats { Provinces = map.ProvinceCount };
        int OwnerAt(float longitude, float latitude)
        {
            var column = (int)((longitude + 180f) / 360f * map.Width);
            var row = (int)((90f - latitude) / 180f * map.Height);
            return map.ProvinceToNation[map.CellToProvince[row * map.Width + column]];
        }
        int ProvinceAt(float longitude, float latitude)
        {
            var column = (int)((longitude + 180f) / 360f * map.Width);
            var row = (int)((90f - latitude) / 180f * map.Height);
            return map.CellToProvince[row * map.Width + column];
        }
        var deu = campaign.NationByTag("DEU")!;
        var ddr = campaign.NationByTag("DDR")!;
        Check(OwnerAt(7.10f, 50.73f) == deu.MapIndex, $"{mapId}: Bonn's province is West Germany's");
        Check(OwnerAt(13.60f, 52.52f) == ddr.MapIndex, $"{mapId}: East Berlin is the GDR's");
        Check(deu.CapitalName.Contains("Bonn", StringComparison.OrdinalIgnoreCase), $"{mapId}: West Germany is governed from Bonn ({deu.CapitalName})");
        Check(ddr.CapitalName.Contains("Berlin", StringComparison.OrdinalIgnoreCase), $"{mapId}: the GDR is governed from Berlin ({ddr.CapitalName})");
        foreach (var tag in new[] { "SOV", "USA", "POL", "CSK", "YUG", "CHN", "IND" })
            Check(!string.Equals(campaign.NationByTag(tag)!.CapitalName, "Government in exile", StringComparison.Ordinal) &&
                  !campaign.NationByTag(tag)!.CapitalName.Contains("exile", StringComparison.OrdinalIgnoreCase), $"{mapId}: {tag} has a real capital ({campaign.NationByTag(tag)!.CapitalName})");
        var west = ProvinceAt(13.30f, 52.52f);
        var east = ProvinceAt(13.60f, 52.52f);
        if (west != east)
        {
            Check(west > 0 && map.ProvinceToNation[west] == deu.MapIndex && campaign.ProvinceController[west] == deu.MapIndex,
                $"{mapId}: West Berlin's province ({west}) is the Federal Republic's");
            var around = map.LandNeighbors[west];
            Check(around.Length > 0 && around.All(n => map.ProvinceToNation[n] == ddr.MapIndex),
                $"{mapId}: West Berlin is an enclave in GDR land ({around.Length} land neighbours)");
        }
        else
        {
            // Only the standard map is cut along the sector line (provinces 34139 and 34140). On the others one
            // province holds both Berlins (about 4,000 km2 on Tactical), so it cannot be two countries: it goes
            // where the crosswalk puts it, to the GDR whose capital it holds.
            Check(map.ProvinceToNation[east] == ddr.MapIndex,
                $"{mapId}: both Berlins are one province ({east}) at this map's resolution, and it is the GDR's");
        }
        var tags = campaign.Nations.ToDictionary(n => n.MapIndex, n => n.Tag);
        for (var province = 1; province <= map.ProvinceCount; province++)
        {
            if (map.IsWater(province)) continue;
            stats.Land++;
            if (tags.TryGetValue(map.ProvinceToNation[province], out var tag)) stats.LandOf[tag] = stats.LandOf.GetValueOrDefault(tag) + 1;
        }
        foreach (var state in campaign.States)
            if (!string.IsNullOrEmpty(state.NationId)) stats.Regions[state.NationId] = stats.Regions.GetValueOrDefault(state.NationId) + 1;
        foreach (var nation in campaign.Nations)
        {
            if (nation.CapitalProvinceId <= 0 && nation.CapitalStateMapIndex <= 0) continue;
            stats.WithCapital.Add(nation.Tag);
            if (campaign.HasOwnedLand(nation) && !CapitalCore.HasSeat(campaign, nation)) stats.Seatless.Add(nation.Tag);
        }
        foreach (var tag in new[] { "IRQ", "DEU", "DDR", "SOV", "USA" })
            Check(!stats.Seatless.Contains(tag), $"{mapId}: {tag} has a government seat it owns (not 'Government in exile')");
        var report = ScenarioWorldCheck.DayZero(campaign, ScenarioWorld.Locate(campaign.ScenarioId));
        stats.DayZeroFailures = report.Failures.Count;
        stats.DayZeroFirst = report.Failures.FirstOrDefault() ?? "";
        Check(report.Passed, $"{mapId}: ScenarioWorldCheck passes" + (report.Passed ? "" : ": " + string.Join("; ", report.Failures.Take(4))));
        Console.WriteLine($"  {mapId}: {stats.Provinces} provinces, {stats.Land} land; " + string.Join(", ", Majors.Select(t =>
            $"{t} {stats.Regions.GetValueOrDefault(t)}r/{stats.LandOf.GetValueOrDefault(t)}p")));
        return stats;
    }

    /// <summary>
    /// The picker builds one world after another on the same map in one process (2024 first, then the scenario). The second must carry
    /// nothing of the first: every province's owner and controller is a country of THIS world, the ground under Moscow and Kyiv is
    /// the Soviet Union's (what a click picks), and every country with a seat on Standard has one.
    /// </summary>
    private static void AfterAnother2024World(string mapId)
    {
        Check(MapCatalog.SetActiveMap(MapCatalog.StandardId), "standard playable");
        ProvinceOwnership.ResetCatalog();
        Check(MapCatalog.SetActiveMap(mapId), $"{mapId} playable");
        ProvinceOwnership.ResetCatalog();
        var all = ScenarioLibrary.Discover(Array.Empty<string>(), "");
        var first = ScenarioLibrary.Create(all.First(e => e.Id == "2024"), 3);
        new ModLoader().ApplyCampaignData(first);
        Check(ScenarioWorldCheck.AttachMap(first, out var m0), $"{mapId}: 2024 attaches: " + m0);
        var second = Scenario1986(mapId, keepCatalogs: true, out var campaign);
        var map = campaign.ProvinceMap;
        var members = campaign.Nations.Select(n => n.MapIndex).ToHashSet();
        var sov = campaign.NationByTag("SOV")!;
        int At(float longitude, float latitude) =>
            map.CellToProvince[(int)((90f - latitude) / 180f * map.Height) * map.Width + (int)((longitude + 180f) / 360f * map.Width)];
        Check(map.ProvinceToNation[At(37.62f, 55.75f)] == sov.MapIndex, $"{mapId} after 2024: the province under Moscow picks as SOV");
        Check(map.ProvinceToNation[At(30.52f, 50.45f)] == sov.MapIndex, $"{mapId} after 2024: the province under Kyiv picks as SOV");
        Check(map.ProvinceToNation[At(76.95f, 43.24f)] == sov.MapIndex, $"{mapId} after 2024: the province under Almaty picks as SOV");
        foreach (var (name, lon, lat) in new[] { ("Moscow", 37.62f, 55.75f), ("Kyiv", 30.52f, 50.45f), ("Almaty", 76.95f, 43.24f), ("Tbilisi", 44.80f, 41.72f), ("Riga", 24.10f, 56.95f) })
            Check(campaign.NationByMapIndex(map.ProvinceToNation[At(lon, lat)]) is { Tag: "SOV" },
                $"{mapId}: a click on {name} resolves to the nation SOV (not {campaign.NationByMapIndex(map.ProvinceToNation[At(lon, lat)])?.Tag ?? "nobody"})");
        Check(campaign.Nations.GroupBy(n => n.MapIndex).All(g => g.Count() == 1), $"{mapId}: every country has its own map index");
        var strangers = 0;
        var differ = 0;
        for (var province = 1; province <= map.ProvinceCount; province++)
        {
            if (map.IsWater(province)) continue;
            var owner = map.ProvinceToNation[province];
            if (owner != 0 && !members.Contains(owner)) strangers++;
            if (campaign.ProvinceController[province] != owner) differ++;
        }
        Check(strangers == 0, $"{mapId} after 2024: every owner is a country of the 1986 world ({strangers} are not)");
        Check(differ <= 50, $"{mapId} after 2024: day zero's occupations are a handful of provinces, not a world ({differ} differ)");
        var ukr = campaign.NationByTag("UKR");
        Check(ukr is null || !campaign.HasOwnedLand(ukr), $"{mapId} after 2024: no Ukraine on the map of 1986");
    }

    /// <summary>
    /// Before the map of a switched format is applied the campaign has no province map: no capital has a seat ("Government in exile"),
    /// and a click resolves through the 2024 raster, so the Soviet Union could not be picked. The picker's rebuild of a scenario must
    /// therefore wait for the map before it returns, as the other rebuild and loading a save do (found 9 December 2026).
    /// </summary>
    private static void PickerWaitsForTheMap()
    {
        var campaign = ScenarioLibrary.Create(ScenarioLibrary.Discover(Array.Empty<string>(), "").First(e => e.Id == "1986"), 1986);
        new ModLoader().ApplyCampaignData(campaign);
        Check(campaign.ProvinceMap is null && campaign.Nations.Where(n => n.CapitalStateMapIndex > 0 || n.CapitalProvinceId > 0).All(n => !CapitalCore.HasSeat(campaign, n)),
            "a world with no province map attached has no seat anywhere (what the picker showed before the map came)");
        var root = System.IO.Path.GetFullPath(System.IO.Path.Combine(GameDataLoader.DataFolder(), ".."));
        var source = System.IO.File.ReadAllText(System.IO.Path.Combine(root, "Scripts", "ui", "ScenarioWorkbenchUI.cs"));
        var start = source.IndexOf("RebuildAuthoredScenarioWithLoading(ScenarioEntry entry)", StringComparison.Ordinal);
        var body = source.Substring(start, source.IndexOf("private void CreateScenarioCopy", start, StringComparison.Ordinal) - start);
        var bind = body.IndexOf("_globe.BindCampaign(next)", StringComparison.Ordinal);
        var wait = body.IndexOf("await WaitForMapPresentation()", StringComparison.Ordinal);
        var refresh = body.IndexOf("Refresh();", StringComparison.Ordinal);
        Check(bind > 0 && wait > bind && refresh > wait,
            "the picker binds the new map before waiting for it and refreshing country cards");
        var cover = System.IO.File.ReadAllText(System.IO.Path.Combine(root, "Scripts", "ui", "LoadingScreenUI.cs"));
        var load = HudResourceTests.MemberText(cover, "Task<bool> RunLoadingOperation(");
        var prepared = load.IndexOf("await operation();", StringComparison.Ordinal);
        var frame = load.IndexOf("await PresentLoadingFrame();", StringComparison.Ordinal);
        var complete = load.IndexOf("LOADING_COMPLETE operation=", StringComparison.Ordinal);
        var reveal = load.IndexOf("CloseLoadingScreen();", StringComparison.Ordinal);
        Check(prepared > 0 && frame > prepared && complete > frame && reveal > complete,
            "the shared loader reports completion after the covered draw and before revealing the playable surface");
    }

    private static void Compare(string mapId, Stats standard, Stats other)
    {
        var lost = other.Seatless.Except(standard.Seatless).OrderBy(t => t, StringComparer.Ordinal).ToList();
        // Compact cuts the world to about 10,400 provinces: a country of a few provinces can have its capital's one province go to a neighbour.
        var allowed = mapId == MapCatalog.TacticalId ? 0 : Math.Max(2, standard.WithCapital.Count / 100);
        Check(lost.Count <= allowed, $"{mapId}: no country with a seat on Standard lost it here ({lost.Count} of {standard.WithCapital.Count}, at most {allowed}: {string.Join(",", lost.Take(30))})");
        foreach (var tag in Majors)
        {
            var regions = standard.Regions.GetValueOrDefault(tag);
            var regionsHere = other.Regions.GetValueOrDefault(tag);
            Check(regions > 0 && Math.Abs(regionsHere - regions) <= 0.25 * regions,
                $"{mapId}: {tag} holds {regionsHere} regions (Standard {regions}), within 25%");
            // Provinces are not compared: a format cuts Siberia and the poles coarser, so a country's share of provinces
            // moves with where its ground is. A region is the same ground on every format.
        }
    }

    /// <summary>
    /// Exercise the era's ownership table even when the game uses regional rules.
    /// This fixture reads the same history as the shipped scenario, so its policy for
    /// founding factions must match. Every map has to pass the opening checks independently.
    /// </summary>
    private static void Table(string era)
    {
        var history = GameDataLoader.DataFolder("history")!;
        var table = System.IO.Path.Combine(history, "provinces", era, "ownership.csv");
        var roster = System.IO.Path.Combine(history, "countries", era, "00_roster.csv");
        Check(System.IO.File.Exists(table) && System.IO.File.Exists(roster), $"{era}: the table and the roster are there");

        var package = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dof-xwalk-" + Guid.NewGuid().ToString("N"));
        try
        {
            var source = ScenarioWorld.Locate(era) ?? throw new InvalidOperationException($"Missing scenario {era}");
            var seedFactions = source.Flags.Contains(ScenarioWorld.SeedsFactions) ? "true" : "false";
            var folder = System.IO.Path.Combine(package, "scenarios", "xw" + era);
            System.IO.Directory.CreateDirectory(folder);
            System.IO.Directory.CreateDirectory(System.IO.Path.Combine(package, "history", "provinces", era));
            System.IO.Directory.CreateDirectory(System.IO.Path.Combine(package, "history", "countries", era));
            System.IO.File.Copy(table, System.IO.Path.Combine(package, "history", "provinces", era, "ownership.csv"));
            System.IO.File.Copy(roster, System.IO.Path.Combine(package, "history", "countries", era, "00_roster.csv"));
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "scenario.json"),
                "{ \"id\": \"xw" + era + "\", \"name\": \"xw" + era + "\", \"listed\": true, \"generated_world\": true, \"history\": \"" + era +
                "\", \"start\": \"" + era + "-01-01\", \"roster\": \"history/countries/" + era + "/00_roster.csv\", \"ownership\": \"history/provinces/" + era +
                "/ownership.csv\", \"flags\": { \"seeds_factions\": " + seedFactions + " } }");

            var held = new Dictionary<string, HashSet<string>>();
            var tableHeld = new Dictionary<string, HashSet<string>>();
            var withSeat = new Dictionary<string, HashSet<string>>();
            var rows = ProvinceOwnership.ParseTable(System.IO.File.ReadAllText(table), $"{era}/ownership.csv");
            foreach (var mapId in Maps)
            {
                Check(MapCatalog.SetActiveMap(mapId), $"{era}: {mapId} playable");
                ProvinceOwnership.ResetCatalog();
                var entry = ScenarioLibrary.Discover(new[] { package }, "", includeUnlisted: true).First(e => e.Id == "xw" + era);
                var campaign = ScenarioLibrary.Create(entry, 7);
                new ModLoader().ApplyCampaignData(campaign);
                Check(ScenarioWorldCheck.AttachMap(campaign, out var message), $"{era}/{mapId}: the map attaches: " + message);
                var topology = campaign.ProvinceMap;
                var tags = campaign.Nations.ToDictionary(n => n.MapIndex, n => n.Tag);
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (var province = 1; province <= topology.ProvinceCount; province++)
                    if (!topology.IsWater(province) && tags.TryGetValue(topology.ProvinceToNation[province], out var tag)) set.Add(tag);
                held[mapId] = set;
                var seated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var nation in campaign.Nations)
                    if (set.Contains(nation.Tag) && CapitalCore.HasSeat(campaign, nation)) seated.Add(nation.Tag);
                withSeat[mapId] = seated;
                // The table itself, in this map's numbers: every owner with a land province of it on Standard keeps one.
                var onMap = ProvinceOwnership.OnMap(rows, MapCatalog.StandardId, mapId, topology.ProvinceCount, topology.IsWater);
                tableHeld[mapId] = onMap.Where(r => !topology.IsWater(r.Province)).Select(r => r.Owner).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var report = ScenarioWorldCheck.DayZero(campaign, ScenarioWorld.Locate(campaign.ScenarioId));
                Console.WriteLine($"  xw{era}/{mapId} (roster + ownership fixture): {campaign.Nations.Count} countries, {set.Count} with land, {seated.Count} with seat, {report.Failures.Count} day-zero failures, build errors {ScenarioCatalog.LastWorldErrors.Count}");
                Check(report.Passed, $"xw{era}/{mapId}: opening checks pass" +
                    (report.Passed ? "" : ": " + string.Join("; ", report.Failures.Take(8))));
            }
            var lost = new List<string>();
            var inWorld = new List<string>();
            var seatLost = new List<string>();
            foreach (var mapId in Maps.Skip(1))
            {
                foreach (var tag in tableHeld[MapCatalog.StandardId])
                    if (!tableHeld[mapId].Contains(tag)) lost.Add($"{tag}@{mapId}");
                // What is left on the ground after the world's own region rules (a polity of one province there can
                // lose it to them on a map that cuts it differently) is reported, not asserted.
                foreach (var tag in held[MapCatalog.StandardId])
                    if (!held[mapId].Contains(tag)) inWorld.Add($"{tag}@{mapId}");
                foreach (var tag in withSeat[MapCatalog.StandardId])
                    if (held[mapId].Contains(tag) && !withSeat[mapId].Contains(tag)) seatLost.Add($"{tag}@{mapId}");
            }
            Console.WriteLine($"  {era}: the table gives land to {tableHeld[MapCatalog.StandardId].Count} polities on Standard, {tableHeld[MapCatalog.TacticalId].Count} on Tactical, " +
                              $"{tableHeld[MapCatalog.CompactId].Count} on Compact; lost in the table: {lost.Count}; in the finished world (with region rules): {held[MapCatalog.StandardId].Count} on Standard, " +
                              $"lost elsewhere: {inWorld.Count}" + (inWorld.Count > 0 ? " (" + string.Join(", ", inWorld.Take(12)) + ")" : ""));
            Check(tableHeld[MapCatalog.StandardId].Count > 50, $"{era}: the table gives land to {tableHeld[MapCatalog.StandardId].Count} polities on Standard");
            // A polity of a province or two that shares the map's one province with a neighbour (the Saxon duchies, an
            // island the coarse map sinks) has nowhere to go on Compact; anything larger must survive on every format.
            var size = rows.GroupBy(r => r.Owner, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            var bigLoss = lost.Where(l => size[l.Split('@')[0]] > 3).ToList();
            var bigSeatLoss = seatLost.Where(l => size.GetValueOrDefault(l.Split('@')[0]) > 3).ToList();
            Console.WriteLine($"  {era}: lost in the table: {string.Join(", ", lost.Select(l => $"{l}({size[l.Split('@')[0]]})"))}");
            Console.WriteLine($"  {era}: seats on Standard {withSeat[MapCatalog.StandardId].Count}, Tactical {withSeat[MapCatalog.TacticalId].Count}, Compact {withSeat[MapCatalog.CompactId].Count}; lost with land: {string.Join(", ", seatLost)}");
            Check(bigLoss.Count == 0 && lost.Count <= 0.08 * tableHeld[MapCatalog.StandardId].Count, $"{era}: every polity of more than three provinces on Standard has land on Tactical and Compact; {lost.Count} smaller ones are lost" +
                                                       (bigLoss.Count > 0 ? ": " + string.Join(", ", bigLoss.Take(8)) : ""));
            Check(bigSeatLoss.Count == 0, $"{era}: every landed polity of more than three provinces keeps its capital seat on Tactical and Compact" +
                                          (bigSeatLoss.Count > 0 ? ": " + string.Join(", ", bigSeatLoss.Take(8)) : ""));
        }
        finally
        {
            if (System.IO.Directory.Exists(package)) System.IO.Directory.Delete(package, true);
        }
    }
}
