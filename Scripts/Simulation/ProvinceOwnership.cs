using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>
/// Who owns each province, as data.
///
/// The province *geometry* has been data for a long time - `provinces.png` and
/// `definition.csv` between them say where every one of the 37 807 provinces is. Who owns
/// them was not: ownership came out of a control raster compiled into the executable, so a
/// mod could redraw the shape of the world and not one border on it.
///
/// This is the other half, and it is the shape Paradox titles use: a `history/provinces`
/// folder saying who owns and who holds each province. The base game ships the full map;
/// a mod ships only the provinces it changes, layered over it in the ordinary load order.
/// Everything else - the economy, the fronts, the peace conference, the AI - already reads
/// ownership from one place, so moving one line in this file moves all of them.
///
/// Region membership deliberately stays geometric. A province is grown inside one region
/// and never crosses its border, so which region it belongs to is a fact about its shape
/// rather than about its politics; letting a file claim otherwise would produce regions
/// made of ground that does not touch.
/// </summary>
public static class ProvinceOwnership
{
    /// <summary>One province's political standing.</summary>
    public readonly record struct Entry(int Province, string Owner, string Controller);

    private static readonly Dictionary<int, Entry> Entries = new();
    // A mod can deliberately repeat the original GEO row. The last tag alone
    // cannot tell it apart from an untouched compiler-owned province.
    private static HashSet<int> _afterPack;

    internal static bool IsPackRow(int province) =>
        _afterPack is not null && !_afterPack.Contains(province) && Entries.ContainsKey(province);

    private static Dictionary<string, int[]> _byOwner;
    private static Dictionary<string, HashSet<int>> _setByOwner;

    // Load on first use, the way every other catalogue does. Waiting for the mod loader
    // meant the headless bench - which has no mod loader - ran on a political map that had
    // never been read, and reported that the file was missing when it was sitting there.
    static ProvinceOwnership() => ResetCatalog();

    /// <summary>Whether any file has been loaded at all.</summary>
    public static bool HasData => Entries.Count > 0;

    public static int Count => Entries.Count;

    private static void EnsureOwnerIndex()
    {
        if (_byOwner is not null) return;
        var lists = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in Entries.Values)
        {
            if (string.IsNullOrEmpty(e.Owner)) continue;
            if (!lists.TryGetValue(e.Owner, out var list)) lists[e.Owner] = list = new List<int>();
            list.Add(e.Province);
        }
        var arrays = new Dictionary<string, int[]>(lists.Count, StringComparer.OrdinalIgnoreCase);
        var sets = new Dictionary<string, HashSet<int>>(lists.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (owner, list) in lists)
        {
            list.Sort();
            arrays[owner] = list.ToArray();
            sets[owner] = new HashSet<int>(list);
        }
        _byOwner = arrays;
        _setByOwner = sets;
    }

    private static readonly HashSet<int> EmptyProvinceSet = new();

    /// <summary>Bookmark territory, including mod overrides; live conquests do not change it.</summary>
    public static int[] ProvincesOf(string tag)
    {
        EnsureOwnerIndex();
        return tag is not null && _byOwner.TryGetValue(tag, out var found) ? found : Array.Empty<int>();
    }

    public static IReadOnlySet<int> ProvinceSetOf(string tag)
    {
        EnsureOwnerIndex();
        return tag is not null && _setByOwner.TryGetValue(tag, out var found) ? found : EmptyProvinceSet;
    }

    /// <summary>
    /// Forget the political map entirely.
    ///
    /// The map compiler needs this. It builds the province map from the vector sources and
    /// then exports the political map from the result - but attaching a topology applies
    /// whatever ownership file is already on disk, which was written against the *previous*
    /// numbering. Recompiling after any change to the province count therefore laid the old
    /// map over the new provinces, scrambled every border, and wrote the scrambling back
    /// out. Three recompiles in, half the world's provinces belonged to the wrong country:
    /// Kentucky was Chinese, Ashgabat was American, and the interface faithfully reported
    /// it. Existing outputs are outputs, not inputs.
    /// </summary>
    public static void Clear()
    {
        Entries.Clear();
        PointEntries.Clear();
        _afterPack = null;
        _byOwner = null;
        _setByOwner = null;
    }

    /// <summary>
    /// Rows keyed by a point on the map - `@40.65625,43.09375` - rather than a province id. A
    /// correction written against one numbering went to whichever province the next recut gave
    /// that number to; a point names the same ground whatever the numbering. Applied after the
    /// rows keyed by id.
    /// </summary>
    private static readonly List<(float Longitude, float Latitude, string Owner, string Controller)> PointEntries = new();

    /// <summary>Reload the base-game political map. Mods layer on top afterwards.</summary>
    public static void ResetCatalog()
    {
        Clear();
        var packOwnership = MapCatalog.ResolveOwnershipPath();
        if (!string.IsNullOrEmpty(packOwnership) && File.Exists(packOwnership))
        {
            Merge(File.ReadAllText(packOwnership), $"maps/{MapCatalog.ActiveMapId}/ownership.csv", null);
            _afterPack = new();
            return;
        }
        var directory = FindDirectory();
        if (directory is not null) LoadDirectory(directory, null);
    }

    /// <summary>Layer every `*.csv` in one `history/provinces` directory over what is loaded.</summary>
    public static void LoadDirectory(string directory, List<string> errors) => LoadDirectory(directory, errors, null);

    /// <summary>
    /// A province number means one province of one map, and each map format cuts the world into its own
    /// provinces. Rows written for one format live in a folder named after its map (<c>world_compact/</c>,
    /// <c>world_tactical/</c>, <c>world_standard/</c>) and are read only on that map, after the rows at the
    /// top, which every map reads as before. Regions, by contrast, are the same on every format: a country
    /// that takes whole regions says so by their ids (<see cref="NewCountries"/>) and takes them on any map.
    /// </summary>
    public static void LoadDirectory(string directory, List<string> errors, string mapId)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return;
        var mapFolders = new HashSet<string>(MapCatalog.AvailableMaps.Select(map => map.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var subfolder in Directory.EnumerateDirectories(directory).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            // ScenarioWorld.LayRows reads <history>/<map>/*.csv. A map folder itself has no further layers.
            var name = Path.GetFileName(subfolder);
            GameDataLoader.WarnNestedFilesWithExtension(subfolder, "*.csv", $"history/provinces/{name}", errors,
                mapFolders.Contains(name) ? null : mapFolders);
        }
        void Read(string folder, string label)
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.csv", SearchOption.TopDirectoryOnly)
                         .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                try { Merge(File.ReadAllText(file), $"{label}/{Path.GetFileName(file)}", errors); }
                catch (Exception exception) { errors?.Add($"{label}/{Path.GetFileName(file)}: {exception.Message}"); }
            }
        }
        Read(directory, "history/provinces");
        if (!string.IsNullOrWhiteSpace(mapId) && Directory.Exists(Path.Combine(directory, mapId)))
            Read(Path.Combine(directory, mapId), $"history/provinces/{mapId}");
    }

    /// <summary>
    /// Merge one file. The format is `province;owner;controller`, semicolon-separated the
    /// way `definition.csv` already is, with `#` comments. A missing controller means the
    /// owner holds it, which is the ordinary case and not worth writing out 37 000 times.
    /// </summary>
    public static void Merge(string text, string context, List<string> errors)
    {
        if (string.IsNullOrEmpty(text)) return;
        _byOwner = null;
        _setByOwner = null;
        ParseRows(text, context, errors, entry =>
        {
            Entries[entry.Province] = entry;
            _afterPack?.Add(entry.Province);
        }, PointEntries.Add);
    }

    /// <summary>Use the generator's CSV dialect in the editor, including point corrections.</summary>
    internal static void ValidateTable(string text) =>
        ParseRows(text, "", null, static _ => { }, static _ => { }, strict: true);

    internal static int At(ProvinceTopology topology, float longitude, float latitude)
    {
        var column = (int)((longitude + 180f) / 360f * topology.Width);
        var row = (int)((90f - latitude) / 180f * topology.Height);
        column = (column % topology.Width + topology.Width) % topology.Width;
        row = Math.Clamp(row, 0, topology.Height - 1);
        return topology.CellToProvince[row * topology.Width + column];
    }

    /// <summary>The rows of one file, by id and by point, in the order they are written.</summary>
    internal static void ParseRows(string text, string context, List<string> errors, Action<Entry> onEntry,
        Action<(float Longitude, float Latitude, string Owner, string Controller)> onPoint, bool strict = false)
    {
        var line = 0;
        void Invalid(string detail)
        {
            if (strict) throw new InvalidDataException(Loc.Format("scenario.border.invalid_line_fmt", line));
            errors?.Add($"{context}:{line}: {detail}");
        }
        foreach (var raw in text.Split('\n'))
        {
            line++;
            var row = raw.Trim();
            if (row.Length == 0 || row[0] == '#') continue;
            var parts = row.Split(';');
            var key = parts[0].Trim();
            if (key.Equals("province", StringComparison.OrdinalIgnoreCase) && (!strict || parts.Length > 1)) continue;
            if (parts.Length < 2)
            {
                Invalid("expected province;owner[;controller]");
                continue;
            }
            var owner = parts[1].Trim();
            var controller = parts.Length > 2 && parts[2].Trim().Length > 0 ? parts[2].Trim() : owner;
            if (key.StartsWith('@'))
            {
                if (!TryPoint(key, out var longitude, out var latitude))
                    Invalid($"'{parts[0]}' is not a point - write @longitude,latitude");
                else if (owner.Length == 0) Invalid($"the point {key} has no owner");
                else onPoint((longitude, latitude, owner, controller));
                continue;
            }
            if (!int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var province) || province <= 0)
            {
                // Older game files may have a differently named first header.
                if (line > 1 || strict) Invalid($"'{parts[0]}' is not a province id");
                continue;
            }
            if (owner.Length == 0) Invalid($"province {province} has no owner");
            else onEntry(new Entry(province, owner, controller));
        }
    }

    private static bool TryPoint(string key, out float longitude, out float latitude)
    {
        longitude = latitude = 0;
        var point = key[1..].Split(',');
        if (point.Length != 2) return false;
        if (!float.TryParse(point[0], NumberStyles.Float, CultureInfo.InvariantCulture, out longitude)) return false;
        if (!float.TryParse(point[1], NumberStyles.Float, CultureInfo.InvariantCulture, out latitude)) return false;
        return MathF.Abs(longitude) <= 180f && MathF.Abs(latitude) <= 90f;
    }

    /// <summary>
    /// Lay one scenario's own rows straight onto a province map, after everything else: a scenario
    /// that brings its own world (<see cref="ScenarioWorldBuilder"/>) moves its borders with them. The
    /// catalogue is not touched, so the next world is laid from the base game's table alone. An
    /// owner the world does not have is reported; "none" is nobody's land.
    /// </summary>
    public static int ApplyRows(Campaign campaign, ProvinceTopology topology, ushort[] controllers, string text, string context,
        List<string> errors, string tableMapId = null, string activeMapId = null)
    {
        if (campaign is null || topology is null || string.IsNullOrEmpty(text)) return 0;
        var rows = new List<Entry>();
        var points = new List<(float Longitude, float Latitude, string Owner, string Controller)>();
        ParseRows(text, context, errors, rows.Add, points.Add);
        var byTag = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
        foreach (var nation in campaign.Nations) byTag[nation.Tag] = (ushort)nation.MapIndex;
        byTag[CountryMerges.Nobody] = 0;
        if (campaign.OwnWorld && campaign.ScenarioFlags?.Contains(ScenarioWorld.AuthoritativeProvinces) == true)
            byTag.TryAdd("UNORG", 0);
        var applied = 0;
        void Lay(int province, string ownerTag, string controllerTag)
        {
            if (province <= 0 || province > topology.ProvinceCount || topology.IsWater(province)) return;
            if (!byTag.TryGetValue(ownerTag, out var owner))
            {
                errors?.Add($"{context}: no country '{ownerTag}' in this world for province {province}");
                return;
            }
            topology.ProvinceToNation[province] = owner;
            if (controllers is not null && province < controllers.Length)
                controllers[province] = owner == 0 ? (ushort)0 : byTag.TryGetValue(controllerTag, out var held) ? held : owner;
            applied++;
        }
        foreach (var row in OnMap(rows, tableMapId, activeMapId, topology.ProvinceCount, topology.IsWater)) Lay(row.Province, row.Owner, row.Controller);
        foreach (var (longitude, latitude, ownerTag, controllerTag) in points)
        {
            var column = (int)((longitude + 180f) / 360f * topology.Width);
            var row = (int)((90f - latitude) / 180f * topology.Height);
            column = (column % topology.Width + topology.Width) % topology.Width;
            row = Math.Clamp(row, 0, topology.Height - 1);
            Lay(topology.CellToProvince[row * topology.Width + column], ownerTag, controllerTag);
        }
        return applied;
    }

    /// <summary>The province rows of a table, as they stand in the numbers of the map it was written for.</summary>
    public static List<Entry> ParseTable(string text, string context = "table", List<string> errors = null)
    {
        var rows = new List<Entry>();
        ParseRows(text, context, errors, rows.Add, _ => { });
        return rows;
    }

    /// <summary>
    /// A table written in the province numbers of <paramref name="tableMapId"/>, in those of <paramref name="activeMapId"/>.
    /// The ids mean other ground on another map format, so each province of the active map takes the row of the
    /// province of the table's map that covers most of it (the crosswalk, built once per pair and cached); a province
    /// with no counterpart gets no row and keeps what the loader gave it. The last row for an id wins, as when laid
    /// by number. A country the pass would leave without land takes the province where its first one mostly lies.
    /// The same map, or no map named, returns the rows as they are, in file order.
    /// </summary>
    public static List<Entry> OnMap(List<Entry> rows, string tableMapId, string activeMapId, int provinceCount,
        Func<int, bool> isWater = null)
    {
        if (string.IsNullOrEmpty(tableMapId) || string.IsNullOrEmpty(activeMapId) ||
            string.Equals(tableMapId, activeMapId, StringComparison.Ordinal))
            return rows;
        var walk = ProvinceCrosswalk.Between(tableMapId, activeMapId);
        var byId = new Dictionary<int, Entry>(rows.Count);
        foreach (var row in rows) byId[row.Province] = row;
        var limit = Math.Min(provinceCount, walk.ToCount);
        var at = new Entry?[limit + 1];
        var held = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        bool Land(int province) => isWater is null || !isWater(province);
        for (var target = 1; target <= limit; target++)
        {
            var source = walk.SourceOf[target];
            if (source == 0 || !byId.TryGetValue(source, out var row)) continue;
            at[target] = row with { Province = target };
            if (Land(target)) held[row.Owner] = held.GetValueOrDefault(row.Owner) + 1;
        }
        // A small country can be nowhere the larger share of a province of this map (Geneva, Bohemia in 1619): it
        // would vanish from the map. Each such owner takes the province where one of its provinces mostly lies, from
        // a neighbour that keeps another one, or whose own table is the smaller (strictly, so no two take turns).
        // Owners and provinces in table order, a few passes, so the answer is the same each time.
        var size = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in byId.Values) size[row.Owner] = size.GetValueOrDefault(row.Owner) + 1;
        for (var pass = 0; pass < 4; pass++)
        {
            var changed = false;
            foreach (var source in byId.Keys.OrderBy(id => id))
            {
                var row = byId[source];
                if (held.GetValueOrDefault(row.Owner) > 0) continue;
                var target = walk.ToTarget(source);
                if (target <= 0 || target > limit || !Land(target)) continue;
                if (at[target] is { } current)
                {
                    if (held.GetValueOrDefault(current.Owner) < 2 && size.GetValueOrDefault(current.Owner) >= size[row.Owner]) continue;
                    held[current.Owner]--;
                }
                at[target] = row with { Province = target };
                held[row.Owner] = held.GetValueOrDefault(row.Owner) + 1;
                changed = true;
            }
            if (!changed) break;
        }
        var result = new List<Entry>(rows.Count);
        for (var target = 1; target <= limit; target++)
            if (at[target] is { } entry) result.Add(entry);
        return result;
    }

    /// <summary>
    /// Write the political map back out. The compiler uses this to ship the base game's
    /// own file, so what a modder edits is exactly what the game runs on rather than a
    /// hand-made approximation of it.
    /// </summary>
    public static string Export(Campaign campaign, ProvinceTopology topology, out int owned)
    {
        owned = 0;
        var tags = campaign.Nations.ToDictionary(nation => nation.MapIndex, nation => nation.Tag);
        var builder = new System.Text.StringBuilder();
        builder.AppendLine("# Deal or Force - the political map, one line per province.");
        builder.AppendLine("#");
        builder.AppendLine("# province;owner;controller   (controller may be omitted when the owner holds it)");
        builder.AppendLine("#");
        builder.AppendLine("# A mod lists only the provinces it changes and drops the file into its own");
        builder.AppendLine("# history/provinces folder; it is layered over this one in load order.");
        builder.AppendLine("province;owner;controller");

        for (var province = 1; province <= topology.ProvinceCount; province++)
        {
            if (!tags.TryGetValue(topology.ProvinceToNation[province], out var owner)) continue;
            var controllerIndex = campaign.ProvinceController is null
                ? topology.ProvinceToNation[province]
                : campaign.ProvinceController[province];
            var controller = tags.TryGetValue(controllerIndex, out var held) ? held : owner;
            owned++;
            builder.Append(province).Append(';').Append(owner);
            if (!string.Equals(controller, owner, StringComparison.Ordinal))
                builder.Append(';').Append(controller);
            builder.AppendLine();
        }
        return builder.ToString();
    }

    /// <summary>
    /// Apply the loaded political map to a freshly built topology. Provinces the file does
    /// not mention keep whatever the raster gave them, so a mod that moves one border does
    /// not have to restate the other thirty-seven thousand.
    /// </summary>
    public static int Apply(Campaign campaign, ProvinceTopology topology, ushort[] controllers)
    {
        if (topology is null) return 0;
        var byTag = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
        foreach (var nation in campaign.Nations) byTag[nation.Tag] = (ushort)nation.MapIndex;
        // "none" is land nobody owns - map index 0 - the way Bir Tawil is: neither Egypt nor Sudan
        // will have it. It is settled like any other unclaimed land (ColonisationCore).
        byTag["none"] = 0;

        // Entries in the country table that are not countries - a reef, a glacier, a buffer
        // zone, a base area (common/country_merges) - are not in the nation list, and their
        // ground is whoever administers it, or nobody's. Their tag is read as that owner's
        // wherever the file names it, and any province the raster still paints in their colour
        // is repainted below - with or without a political map to lay, because a province in
        // the colour of a country that does not exist is a province nothing can reach.
        //
        // By the country table's own numbers rather than by who is in the nation list, so a
        // save from before the table was applied as the world is built - which still carries
        // the entry as a nation - is laid on the map exactly as a new world is.
        var present = new HashSet<int>();
        foreach (var nation in campaign.Nations) present.Add(nation.MapIndex);
        var mergedIndex = new Dictionary<ushort, ushort>();
        foreach (var (from, to) in CountryMerges.GroundByMapIndex())
            if (to == 0 || present.Contains(to))
                mergedIndex[(ushort)from] = (ushort)to;
        foreach (var tag in CountryMerges.All.Keys)
            if (byTag.TryGetValue(CountryMerges.OwnerOf(tag), out var holder))
                byTag[tag] = holder;

        var applied = 0;
        foreach (var entry in Entries.Values)
        {
            if (entry.Province <= 0 || entry.Province > topology.ProvinceCount) continue;
            // Water is nobody's. The shipped file was written when a lake went to whoever held
            // the longest shore, and still names an owner for every lake province; honouring
            // it would hand the lakes straight back.
            if (topology.IsWater(entry.Province)) continue;
            if (!byTag.TryGetValue(entry.Owner, out var owner)) continue;
            topology.ProvinceToNation[entry.Province] = owner;
            if (controllers is not null && entry.Province < controllers.Length)
                controllers[entry.Province] = byTag.TryGetValue(entry.Controller, out var held) ? held : owner;
            applied++;
        }
        foreach (var (longitude, latitude, ownerTag, controllerTag) in PointEntries)
        {
            var province = At(topology, longitude, latitude);
            if (province <= 0 || topology.IsWater(province) || !byTag.TryGetValue(ownerTag, out var owner)) continue;
            topology.ProvinceToNation[province] = owner;
            if (controllers is not null && province < controllers.Length)
                controllers[province] = byTag.TryGetValue(controllerTag, out var held) ? held : owner;
            applied++;
        }
        if (mergedIndex.Count > 0)
            for (var province = 1; province <= topology.ProvinceCount; province++)
            {
                if (mergedIndex.TryGetValue(topology.ProvinceToNation[province], out var owner))
                {
                    topology.ProvinceToNation[province] = owner;
                    applied++;
                }
                if (controllers is not null && province < controllers.Length &&
                    mergedIndex.TryGetValue(controllers[province], out var holder))
                    controllers[province] = holder;
            }
        return applied;
    }

    /// <summary>
    /// The provinces the point rows name, and the owner each names: corrections written by a
    /// place on the map rather than by an id, reviewed one by one and kept through recuts. For
    /// the bench, which accepts them as deliberate where it would reject a stale id.
    /// </summary>
    public static Dictionary<int, string> PointCorrections(ProvinceTopology topology)
    {
        var result = new Dictionary<int, string>();
        if (topology is null) return result;
        foreach (var (longitude, latitude, ownerTag, _) in PointEntries)
        {
            var province = At(topology, longitude, latitude);
            if (province > 0) result[province] = ownerTag;
        }
        return result;
    }

    /// <summary>Every province a row of the political map names, by id or by place.</summary>
    public static HashSet<int> Decided(ProvinceTopology topology)
    {
        var result = new HashSet<int>(Entries.Keys);
        result.UnionWith(PointCorrections(topology).Keys);
        return result;
    }

    private static string FindDirectory()
    {
        foreach (var root in CandidateRoots())
        {
            var directory = Path.Combine(root, "game", "history", "provinces");
            if (Directory.Exists(directory)) return directory;
        }
        return null;
    }

    private static IEnumerable<string> CandidateRoots()
    {
        yield return Directory.GetCurrentDirectory();
        yield return AppContext.BaseDirectory;
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < 7 && directory is not null; depth++, directory = directory.Parent)
            yield return directory.FullName;
    }
}

internal static class CoastalOpening
{
    private const string Table = "history/provinces/zz_abkhazia_coastal_pockets.csv";
    private readonly record struct Change(int Province, ushort State, ushort Owner);

    private static bool Modern(Campaign c) => c is
        { ScenarioId: "2024" or "2024_neutral", HistoryFolder: ScenarioHistory.BaseFolder, GeneratedWorld: true };

    internal static bool Original(Campaign campaign, string manifest)
    {
        if (!Modern(campaign) || campaign.MapId == MapCatalog.StandardId) return false;
        if (string.IsNullOrEmpty(manifest)) return campaign.ScenarioId == ScenarioHistory.BaseScenarioId;
        if (!Path.IsPathFullyQualified(manifest)) return false;
        var root = GameDataLoader.DataFolder();
        return root is not null && Path.GetFullPath(manifest) ==
            Path.GetFullPath(Path.Combine(root, "scenarios", campaign.ScenarioId, "scenario.json"));
    }

    private static bool ActivePack(Campaign c, MapPackEntry pack)
    {
        if (pack is not { IsShippedWorld: true,
                          Id: MapCatalog.CompactId or MapCatalog.TacticalId or MapCatalog.GeographicId }) return false;
        if (pack.Id != c.MapId) return false;
        if (pack.CompiledProvinceCount != c.ProvinceMap.ProvinceCount) return false;
        return pack.ProvincesPath == MapRasterCatalog.ProvincePath && pack.DefinitionPath == MapRasterCatalog.DefinitionPath;
    }

    private static string TablePath(MapPackEntry pack)
    {
        // Only the active game's own maps and the one explicitly authored table.
        if (ModOverlayPolicy.IsBaseFileExcluded(Table)) return null;
        if (ModOverlayPolicy.IsBaseFileExcluded($"maps/{pack.Id}/ownership.csv")) return null;
        var root = GameDataLoader.DataFolder();
        if (root is null || Path.GetFullPath(pack.Directory) != Path.GetFullPath(Path.Combine(root, "maps", pack.Id))) return null;
        return Path.Combine(root, Table);
    }

    private static string ReadTable(MapPackEntry pack)
    {
        if (TablePath(pack) is not { } file) return null;
        try
        {
            if (!File.Exists(file)) return null;
            ContentWorkbench.RejectLinks(file);
            return File.ReadAllText(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    private readonly record struct Target(int Province, string Owner);
    private static List<Target> Resolve(ProvinceTopology map, string rows)
    {
        var targets = new List<Target>(2);
        ProvinceOwnership.ParseRows(rows, Table, null, _ => { }, point =>
        {
            if (point.Owner == point.Controller)
                targets.Add(new Target(ProvinceOwnership.At(map, point.Longitude, point.Latitude), point.Owner));
        });
        return targets;
    }

    private static bool UsesPack(Campaign c, MapPackEntry pack)
    {
        if (!Modern(c) || c.ScenarioMeta?.TotalConversion == true) return false;
        if (ModOverlayPolicy.IsBaseFileExcluded($"scenarios/{c.ScenarioId}/scenario.json")) return false;
        return ScenarioWorld.Flag(c, ScenarioWorld.UsesOwnershipTable) && ActivePack(c, pack);
    }

    internal static void Apply(Campaign c)
    {
        var pack = MapCatalog.ActiveEntry;
        if (!UsesPack(c, pack) || ReadTable(pack) is not { } rows) return;
        var targets = Resolve(c.ProvinceMap, rows);
        if (targets.Count != 2 || targets[0].Province == targets[1].Province) return;
        Commit(c, SelectChanges(c, targets));
    }

    private static void Commit(Campaign c, List<Change> changes)
    {
        foreach (var change in changes)
        {
            c.ProvinceMap.ProvinceToState[change.Province] = change.State;
            c.ProvinceMap.ProvinceToNation[change.Province] = change.Owner;
            c.ProvinceController[change.Province] = change.Owner;
        }
        if (changes.Count > 0) c.ProvinceMap.InvalidateStateProvinces();
    }

    private static List<Change> SelectChanges(Campaign c, List<Target> targets)
    {
        // Explicit IDs and points win even when a mod deliberately keeps the old tag.
        // Validate every untouched point before editing the campaign's topology.
        var points = ProvinceOwnership.PointCorrections(c.ProvinceMap);
        var changes = new List<Change>(2);
        foreach (var target in targets)
        {
            if (points.ContainsKey(target.Province) || !ProvinceOwnership.IsPackRow(target.Province)) continue;
            if (Candidate(c, target) is not { } change) return [];
            changes.Add(change);
        }
        return changes;
    }

    private static Change? Candidate(Campaign c, Target target)
    {
        int p = target.Province;
        var map = c.ProvinceMap;
        if (!Land(map, p)) return null;
        if (map.ProvinceToNation[p] != c.NationByTag("GEO")?.MapIndex) return null;
        if (c.ProvinceController[p] != map.ProvinceToNation[p]) return null;
        if (c.NationByTag(target.Owner) is not { } owner) return null;
        var state = ShoreState(c, target, owner);
        return state == 0 ? null : new Change(p, state, (ushort)owner.MapIndex);
    }

    private static bool Land(ProvinceTopology map, int p) => p > 0 && p <= map.ProvinceCount && !map.IsWater(p);

    private static ushort ShoreState(Campaign c, Target target, Nation owner)
    {
        var map = c.ProvinceMap;
        var land = map.LandNeighbors[target.Province].Where(n => Land(map, n)).ToArray();
        if (land.Any(n => map.ProvinceToNation[n] != owner.MapIndex || c.ProvinceController[n] != owner.MapIndex)) return 0;
        var states = land.Select(n => map.ProvinceToState[n]).Distinct().ToArray();
        return states.Length == 1 ? states[0] : (ushort)0;
    }
}
