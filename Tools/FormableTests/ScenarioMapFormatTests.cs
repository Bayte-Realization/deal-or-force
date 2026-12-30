using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

/// <summary>
/// A scenario's province table is written once, in the numbers of the standard map, and read on every map
/// format (Standard, Geographic, Tactical and Compact). On 9 December 2026 the 1986
/// world on the Tactical map had West Germany with seven regions and a capital called "Government in exile":
/// the table was laid by number on a map whose numbers meant other ground. The loader now carries it through
/// <see cref="ProvinceCrosswalk"/> (<see cref="ProvinceOwnership.ApplyRows"/>).
///
/// <c>--scenario-map-formats-only</c>: 1986 on all formats (Bonn, both Berlins, the capitals, the majors'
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

    private static IReadOnlyList<string> Maps => MapCatalog.WorldIds;
    private static readonly string[] Majors = { "USA", "SOV", "DEU", "DDR", "POL", "CSK", "YUG", "CHN", "IND" };

    private sealed class Stats
    {
        public int Provinces, Land;
        public readonly Dictionary<string, int> Regions = new();
        public readonly Dictionary<string, int> LandOf = new();
        public readonly HashSet<string> Seatless = new(StringComparer.Ordinal);
        public readonly HashSet<string> WithCapital = new(StringComparer.Ordinal);
    }

    [TestSuite("--scenario-map-formats-only", Order = 3315, IncludeInDefaultRun = true,
        Description = "Germany, Berlin and the major powers on all 1986 maps, and conversion of the 1854 and 1619 tables.")]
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
            foreach (var map in Maps.Skip(1)) AfterAnother2024World(map);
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
        OpeningMap.Select(entry);
        var expected = mapId == MapCatalog.CompactId ? OpeningMap.Compact1986 : mapId;
        var campaign = ScenarioLibrary.Create(entry, 1986);
        Check(campaign.MapId == expected, $"{mapId}: the generator labels the campaign before first attachment");
        new ModLoader().ApplyCampaignData(campaign);
        Check(ScenarioCatalog.LastWorldErrors.Count == 0, $"{mapId}: 1986 builds without a complaint: " + string.Join("; ", ScenarioCatalog.LastWorldErrors.Take(5)));
        Check(ScenarioWorldCheck.AttachMap(campaign, out var message), $"{mapId}: the map attaches: " + message);
        built = campaign;
        var map = campaign.ProvinceMap;
        Check(campaign.MapId == MapCatalog.MapIdForProvinceCount(campaign.MapId, map.ProvinceCount),
            $"{mapId}: the archive will keep the generated map id");
        CheckCapitalLocations(campaign);
        return MeasureWorld(campaign);
    }

    private static void CheckCapitalLocations(Campaign campaign)
    {
        var map = campaign.ProvinceMap;
        var mapId = campaign.MapId;
        int OwnerAt(float longitude, float latitude) => map.ProvinceToNation[ProvinceAt(longitude, latitude)];
        int ProvinceAt(float longitude, float latitude)
        {
            var column = (int)((longitude + 180f) / 360f * map.Width);
            var row = (int)((90f - latitude) / 180f * map.Height);
            return map.CellToProvince[row * map.Width + column];
        }
        var deu = campaign.NationByTag("DEU")!;
        var ddr = campaign.NationByTag("DDR")!;
        var government = campaign.NationByTag("SLV")!;
        var front = campaign.NationByTag("FML")!;
        Check(OwnerAt(-89.2073f, 13.7034f) == government.MapIndex && CapitalCore.HasSeat(campaign, government),
            $"{mapId}: the northern faction area leaves San Salvador to the government");
        Check(OwnerAt(-88.16f, 13.96f) == front.MapIndex && CapitalCore.HasSeat(campaign, front),
            $"{mapId}: the FMLN still holds a separate seat at Perquin");
        Check(OwnerAt(7.10f, 50.73f) == deu.MapIndex, $"{mapId}: Bonn's province is West Germany's");
        Check(OwnerAt(13.60f, 52.52f) == ddr.MapIndex, $"{mapId}: East Berlin is the GDR's");
        CheckCapitalRegions(campaign, ddr);
        Check(deu.CapitalName.Contains("Bonn", StringComparison.OrdinalIgnoreCase), $"{mapId}: West Germany is governed from Bonn ({deu.CapitalName})");
        Check(ddr.CapitalName.Contains("Berlin", StringComparison.OrdinalIgnoreCase), $"{mapId}: the GDR is governed from Berlin ({ddr.CapitalName})");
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
            // On lower-resolution maps both sectors can share one province.
            // Use the GDR, whose capital it holds.
            Check(map.ProvinceToNation[east] == ddr.MapIndex,
                $"{mapId}: both Berlins are one province ({east}) at this map's resolution, and it is the GDR's");
        }
        foreach (var tag in new[] { "SOV", "USA", "POL", "CSK", "YUG", "CHN", "IND" })
            Check(!string.Equals(campaign.NationByTag(tag)!.CapitalName, "Government in exile", StringComparison.Ordinal) &&
                  !campaign.NationByTag(tag)!.CapitalName.Contains("exile", StringComparison.OrdinalIgnoreCase), $"{mapId}: {tag} has a real capital ({campaign.NationByTag(tag)!.CapitalName})");
    }

    private static void CheckCapitalRegions(Campaign campaign, Nation ddr)
    {
        var regions = campaign.ProvinceMap.ProvinceToState;
        Check(ddr.CapitalProvinceId > 0, $"{campaign.MapId}: East Berlin has a seat");
        var displaced = campaign.Nations.Where(n => n.CapitalProvinceId > 0)
            .Where(n => regions[n.CapitalProvinceId] != n.CapitalStateMapIndex).Select(n => n.Tag).ToArray();
        Check(displaced.Length == 0,
            $"{campaign.MapId}: no capital left behind by a scenario region split ({string.Join(",", displaced)})");
    }

    private static Stats MeasureWorld(Campaign campaign)
    {
        var mapId = campaign.MapId;
        var map = campaign.ProvinceMap;
        var stats = new Stats { Provinces = map.ProvinceCount };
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
        var allowed = mapId == MapCatalog.CompactId ? Math.Max(2, standard.WithCapital.Count / 100) : 0;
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

            var rows = ProvinceOwnership.ParseTable(System.IO.File.ReadAllText(table), $"{era}/ownership.csv");
            var worlds = Maps.ToDictionary(id => id, id => MeasureTable(package, era, id, rows));
            CompareTables(era, worlds, rows);
        }
        finally
        {
            if (System.IO.Directory.Exists(package)) System.IO.Directory.Delete(package, true);
        }
    }

    private sealed record Footprint(HashSet<string> Table, HashSet<string> Land, HashSet<string> Seats);

    private static Footprint MeasureTable(string package, string era, string mapId, List<ProvinceOwnership.Entry> rows)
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
        var seated = campaign.Nations.Where(n => set.Contains(n.Tag) && CapitalCore.HasSeat(campaign, n))
            .Select(n => n.Tag).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var onMap = ProvinceOwnership.OnMap(rows, MapCatalog.StandardId, mapId, topology.ProvinceCount, topology.IsWater);
        var named = onMap.Where(r => !topology.IsWater(r.Province)).Select(r => r.Owner).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var report = ScenarioWorldCheck.DayZero(campaign, ScenarioWorld.Locate(campaign.ScenarioId));
        Console.WriteLine($"  xw{era}/{mapId} (roster + ownership fixture): {campaign.Nations.Count} countries, {set.Count} with land, {seated.Count} with seat, {report.Failures.Count} day-zero failures, build errors {ScenarioCatalog.LastWorldErrors.Count}");
        Check(report.Passed, $"xw{era}/{mapId}: opening checks pass" +
            (report.Passed ? "" : ": " + string.Join("; ", report.Failures.Take(8))));
        return new Footprint(named, set, seated);
    }

    private static void CompareTables(string era, Dictionary<string, Footprint> worlds, List<ProvinceOwnership.Entry> rows)
    {
        var standard = worlds[MapCatalog.StandardId];
        Check(standard.Table.Count > 50, $"{era}: {standard.Table.Count} polities in the source ownership table");
        Check(standard.Table.SetEquals(worlds[MapCatalog.GeographicId].Table),
            $"{era} keeps every country in the original province table on Geographic");

        var sizes = rows.GroupBy(r => r.Owner, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var lost = 0;
        foreach (var id in Maps.Skip(1))
        {
            var current = worlds[id];
            var missing = standard.Table.Where(tag => !current.Table.Contains(tag)).ToArray();
            lost += missing.Length;
            var noSeat = standard.Seats.Where(tag => current.Land.Contains(tag) && !current.Seats.Contains(tag)).ToArray();
            // The final world also applies region rules. Report small territories lost at that stage separately.
            var noLand = standard.Land.Where(tag => !current.Land.Contains(tag));
            Console.WriteLine($"  {era}/{id}: {current.Table.Count} owners, {current.Seats.Count} seats. " +
                $"Lost in table [{string.Join(", ", missing)}], after region rules [{string.Join(", ", noLand)}], seats [{string.Join(", ", noSeat)}]");
            Check(missing.All(tag => sizes[tag] <= 3), $"{era}/{id}: all polities over three provinces keep land");
            Check(noSeat.All(tag => sizes.GetValueOrDefault(tag) <= 3), $"{era}/{id}: all landed polities over three provinces keep a seat");
        }
        Check(lost <= 0.08 * standard.Table.Count, $"{era}: total small-territory losses across maps ({lost}) remain within the limit");
    }
}
