#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>Descriptor for a built-in or mod-provided playable world map pack.</summary>
public sealed record MapPackEntry(
    string Id,
    string Name,
    string NameEn,
    string NameRu,
    string Description,
    string DescriptionEn,
    string DescriptionRu,
    string Author,
    string Directory,
    string ProvincesPath,
    string DefinitionPath,
    string OwnershipPath,
    string RegionFingerprintPath,
    string CompiledStampPath,
    int CompiledProvinceCount,
    ProvinceBuildProfile Profile,
    bool InheritsBaseHydrology,
    bool IsBuiltIn,
    bool IsMod)
{
    public bool PreferConnectedDeployment { get; init; }
    public bool CoverOpeningFronts { get; init; }

    public bool HasCustomProvinces =>
        !string.IsNullOrWhiteSpace(ProvincesPath) && File.Exists(ProvincesPath) &&
        !string.IsNullOrWhiteSpace(DefinitionPath) && File.Exists(DefinitionPath);

    public bool IsShippedWorld => IsBuiltIn && !IsMod && MapCatalog.WorldIds.Contains(OpeningMap.Family(Id));
    internal bool AcceptsProvinceCount(int count) => CompiledProvinceCount <= 0 || CompiledProvinceCount == count;

    public bool IsPlayable =>
        string.Equals(Id, MapCatalog.StandardId, StringComparison.Ordinal) ||
        (!string.IsNullOrWhiteSpace(Directory) && HasCustomProvinces && HasRequiredMapData());

    private bool HasRequiredMapData()
    {
        if (OpeningMap.IsCoastal(Id)) return CoastalGrid.HasFiles(this);
        if (Id != MapCatalog.GeographicId || !IsShippedWorld) return true;
        // A missing file would let ProvinceOwnership apply Standard province IDs.
        return CompiledProvinceCount > 0 && File.Exists(OwnershipPath);
    }

    public string LocalizedName(string? language) =>
        string.Equals(language, "russian", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(NameRu)
            ? NameRu
            : (!string.IsNullOrWhiteSpace(NameEn) ? NameEn : Name);

    public string LocalizedDescription(string? language) =>
        string.Equals(language, "russian", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(DescriptionRu)
            ? DescriptionRu
            : (!string.IsNullOrWhiteSpace(DescriptionEn) ? DescriptionEn : Description);
}

/// <summary>
/// Catalogue of playable world map packs (built-in and mod-provided).
///
/// The standard 34,140-province world (<see cref="StandardId"/>) stays anchored on
/// <c>game/map_data/</c> and <c>game/history/provinces/ownership.csv</c> so every vanilla
/// benchmark, fingerprint, and legacy save keeps identical behaviour. Additional compiled packs in
/// <c>game/maps/&lt;id&gt;/map.json</c> (such as <c>world_tactical</c> and <c>world_compact</c>)
/// and mod packs under <c>mods/&lt;mod&gt;/maps/&lt;id&gt;/map.json</c> override only the
/// pack-specific political topology and ownership while inheriting shared terrain, heightmap,
/// rivers, and lakes unless the pack provides its own.
/// </summary>
public static class MapCatalog
{
    public const string StandardId = "world_standard";
    public const string GeographicId = "world_geographic";
    public const string TacticalId = "world_tactical";
    public const string CompactId = "world_compact";
    public static IReadOnlyList<string> WorldIds { get; } =
        Array.AsReadOnly(new[] { StandardId, GeographicId, TacticalId, CompactId });
    public static IEnumerable<string> ShippedGrids => WorldIds.Concat(
        OpeningMap.Editions.Select(grid => grid.Id).Where(IsAvailable));
    public const string ManifestFile = "map.json";
    public const string RegionFingerprintFile = "region_fingerprint.txt";

    private static readonly object Sync = new();
    private static readonly List<MapPackEntry> Maps = new();
    private static readonly Dictionary<string, MapPackEntry> ById = new(StringComparer.Ordinal);
    private static readonly List<string> ModLoaderRoots = new();
    private static readonly List<string> RegisteredModRoots = new();
    private static bool _modLoaderRootsSet;

    private static readonly HashSet<string> StructuralPackFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        MapRasterCatalog.DescriptorFile,
        MapRasterCatalog.ProvinceFile,
        MapRasterCatalog.DefinitionFile,
        MapRasterCatalog.StampFile,
        RegionFingerprintFile
    };

    private static readonly HashSet<string> HydrologyFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        MapRasterCatalog.RiverFile,
        MapRasterCatalog.LakeFile,
        "hydrography/lakes.json"
    };

    static MapCatalog()
    {
        lock (Sync)
        {
            RefreshCatalogLocked();
            ActiveMapId = StandardId;
            ActiveEntry = ById[StandardId];
        }
    }

    public static string ActiveMapId { get; private set; } = StandardId;
    public static MapPackEntry ActiveEntry { get; private set; } = null!;

    internal static bool IsShippedWorld(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var active = ActiveEntry;
        if (active.Id == id) return active.IsShippedWorld;
        return TryGet(id, out var map) && map.IsShippedWorld;
    }

    public static IReadOnlyList<MapPackEntry> AvailableMaps
    {
        get
        {
            lock (Sync)
            {
                if (Maps.Count == 0) RefreshCatalogLocked();
                return Maps.ToArray();
            }
        }
    }

    public static bool IsAvailable(string? mapId) => TryGet(mapId, out var entry) && entry.IsPlayable;

    // Historical grids share Earth's water basins, but are never guessed
    // from an anonymous save or offered as standalone maps in the picker.
    internal static bool IsShippedGrid(int size)
    {
        lock (Sync)
            return ById.Values.Any(pack => pack.CompiledProvinceCount == size && pack.IsShippedWorld && pack.IsPlayable);
    }

    public static bool TryGet(string? mapId, out MapPackEntry entry)
    {
        var id = NormalizeId(mapId);
        lock (Sync)
        {
            if (Maps.Count == 0) RefreshCatalogLocked();
            return ById.TryGetValue(id, out entry!);
        }
    }

    /// <summary>Resolve a save's map pack id, inferring legacy pre-MapId saves from persisted province count.</summary>
    public static string ResolveSaveMapId(string? rawMapId, int provinceCount, string? fallbackMapId = StandardId)
    {
        if (!string.IsNullOrWhiteSpace(rawMapId)) return rawMapId.Trim();
        var legacy = MapIdForProvinceCount(null, provinceCount);
        var fallback = fallbackMapId?.Trim() ?? "";
        if (OpeningMap.IsCoastal(fallback)) fallback = OpeningMap.Family(fallback);
        return legacy.Length > 0 ? legacy : fallback;
    }

    /// <summary>
    /// The pack a world of this many provinces belongs to: the one it names if the count agrees or is not
    /// known, otherwise the pack whose count it is. A campaign made outside CreateBootstrap kept the default
    /// name, so a compact world was saved as the standard one and then refused as made on another map.
    /// </summary>
    public static string MapIdForProvinceCount(string? namedMapId, int provinceCount)
    {
        var named = namedMapId?.Trim() ?? "";
        if (provinceCount <= 0) return named;
        // A named edition is part of the save. A mismatched count must fail
        // validation instead of silently reinterpreting a different grid.
        if (OpeningMap.IsEdition(named)) return named;
        lock (Sync)
        {
            if (Maps.Count == 0) RefreshCatalogLocked();
            // The caller can report a missing pack only while its explicit ID survives.
            // Equal counts do not make a missing mod's provinces interchangeable.
            if (named.Length > 0)
            {
                if (!ById.TryGetValue(named, out var entry)) return named;
                if (entry.AcceptsProvinceCount(provinceCount)) return named;
            }
            return PublicMapOfSize(provinceCount) ?? named;
        }
    }

    // Older files predate MapId. Scenario-specific grids always have an ID.
    private static string? PublicMapOfSize(int count) =>
        Maps.FirstOrDefault(m => m.IsPlayable && m.CompiledProvinceCount == count)?.Id;

    internal static InvalidDataException MissingPack(string map) =>
        new(Loc.Format("This save requires map pack '{0}', which is not available.", map));

    internal static void RequireActiveMap(string map)
    {
        if (!SetActiveMap(map)) throw MissingPack(map);
    }

    /// <summary>Switch the active world map pack and invalidate cached raster/ownership/terrain catalogs.</summary>
    public static bool SetActiveMap(string? mapId)
    {
        var normalized = NormalizeId(mapId);
        bool changed;
        lock (Sync)
        {
            if (Maps.Count == 0) RefreshCatalogLocked();
            if (!ById.TryGetValue(normalized, out var entry) || !entry.IsPlayable)
                return false;

            changed = !string.Equals(ActiveMapId, entry.Id, StringComparison.Ordinal);
            ActiveMapId = entry.Id;
            ActiveEntry = entry;
        }

        if (changed) InvalidateMapCaches();
        return true;
    }

    internal static string[] LoadedModRoots()
    {
        lock (Sync) return ModLoaderRoots.ToArray();
    }

    /// <summary>Replace the mod root list supplied by <c>ModLoader</c> and refresh the catalog.</summary>
    public static void SetModRoots(IEnumerable<string>? modDirectories)
    {
        lock (Sync)
        {
            _modLoaderRootsSet = true;
            ModLoaderRoots.Clear();
            if (modDirectories is not null)
            {
                foreach (var dir in modDirectories)
                {
                    if (string.IsNullOrWhiteSpace(dir)) continue;
                    try
                    {
                        var full = Path.GetFullPath(dir);
                        if (!ModLoaderRoots.Any(existing => string.Equals(existing, full, StringComparison.OrdinalIgnoreCase)))
                            ModLoaderRoots.Add(full);
                    }
                    catch (Exception)
                    {
                        // Skip malformed mod directory entries cleanly.
                    }
                }
            }
        }

        RefreshCatalog();
    }

    public static void Refresh() => RefreshCatalog();

    public static void RefreshCatalog()
    {
        bool changed;
        lock (Sync)
        {
            var previous = ActiveEntry;
            RefreshCatalogLocked();
            if (!ById.TryGetValue(ActiveMapId, out var current) || !current.IsPlayable)
                current = ById[StandardId];
            // Enabling or removing an override can change the files behind one ID.
            changed = previous != current;
            ActiveMapId = current.Id;
            ActiveEntry = current;
        }

        if (changed) InvalidateMapCaches();
    }

    /// <summary>
    /// Resolve a file logically belonging to <c>game/map_data/</c> for the active map pack.
    /// Pack-local overrides take precedence; structural files of a custom province pack never fall
    /// back to <c>world_standard</c>'s <c>compiled.json</c> / <c>provinces.png</c>.
    /// </summary>
    public static string? ResolveMapFile(string fileName) =>
        string.IsNullOrWhiteSpace(fileName) ? null : ResolveMapFile(new[] { fileName });

    public static string? ResolveMapFile(params string[] relativeParts)
    {
        if (relativeParts is null || relativeParts.Length == 0) return null;

        MapPackEntry entry;
        string activeId;
        lock (Sync)
        {
            if (Maps.Count == 0) RefreshCatalogLocked();
            activeId = ActiveMapId;
            entry = ActiveEntry ?? ById[StandardId];
        }

        if (!string.Equals(activeId, StandardId, StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(entry.Directory))
        {
            var relNormalized = string.Join("/", relativeParts).Replace('\\', '/').TrimStart('/');
            var configured = ResolveConfiguredPackPath(entry, relNormalized);
            if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
                return configured;

            var combined = Path.Combine(new[] { entry.Directory }.Concat(relativeParts).ToArray());
            if (File.Exists(combined))
                return combined;

            if (entry.HasCustomProvinces && StructuralPackFiles.Contains(relNormalized))
                return null;

            if (!entry.InheritsBaseHydrology && HydrologyFiles.Contains(relNormalized))
                return null;
        }

        var args = new string[relativeParts.Length + 1];
        args[0] = "map_data";
        Array.Copy(relativeParts, 0, args, 1, relativeParts.Length);
        return GameDataLoader.FindDataFile(args);
    }

    /// <summary>
    /// Resolve an explicit <c>ownership.csv</c> file path for the active map pack, or <c>null</c>
    /// when standard <c>game/history/provinces/</c> ownership should be loaded.
    /// </summary>
    public static string? ResolveOwnershipPath()
    {
        MapPackEntry entry;
        string activeId;
        lock (Sync)
        {
            if (Maps.Count == 0) RefreshCatalogLocked();
            activeId = ActiveMapId;
            entry = ActiveEntry ?? ById[StandardId];
        }

        if (string.Equals(activeId, StandardId, StringComparison.Ordinal))
            return null;

        if (!string.IsNullOrWhiteSpace(entry.OwnershipPath) && File.Exists(entry.OwnershipPath))
            return entry.OwnershipPath;

        if (!string.IsNullOrWhiteSpace(entry.Directory))
        {
            var fallback = Path.Combine(entry.Directory, "ownership.csv");
            if (File.Exists(fallback)) return fallback;
        }

        return null;
    }

    /// <summary>Return canonical generation presets for named built-in map profiles.</summary>
    public static ProvinceBuildProfile BuiltInProfileFor(string? mapId) => OpeningMap.Family((mapId ?? "").Trim()) switch
    {
        TacticalId => new ProvinceBuildProfile(
            CellsPerProvince: 250,
            DisputedCellsPerProvince: 250,
            PolarFromLatitude: ProvinceTopology.PolarFromLatitude,
            PopulatedShare: ProvinceTopology.PopulatedShare,
            SiberiaMultiplier: 3.5f,
            PolarMultiplier: 5.0f,
            MinimumProvinceCells: 32),
        CompactId => new ProvinceBuildProfile(
            CellsPerProvince: 520,
            DisputedCellsPerProvince: 520,
            PolarFromLatitude: 58f,
            PopulatedShare: ProvinceTopology.PopulatedShare,
            SiberiaMultiplier: 4.0f,
            PolarMultiplier: 6.0f,
            MinimumProvinceCells: 48),
        _ => ProvinceBuildProfile.Standard
    };

    /// <summary>Build clean <c>map.json</c> manifest JSON matching the shared MapCatalog and ModValidator contract.</summary>
    public static string SerializeManifest(
        string id,
        string nameEn,
        string nameRu,
        string descriptionEn,
        string descriptionRu,
        string author,
        ProvinceBuildProfile profile,
        bool inheritsBaseHydrology = true,
        string provinces = MapRasterCatalog.ProvinceFile,
        string definition = MapRasterCatalog.DefinitionFile,
        string ownership = "ownership.csv")
    {
        var payload = new Dictionary<string, object?>
        {
            ["id"] = id,
            ["name"] = string.IsNullOrWhiteSpace(nameEn) ? id : nameEn,
            ["name_en"] = string.IsNullOrWhiteSpace(nameEn) ? id : nameEn,
            ["name_ru"] = string.IsNullOrWhiteSpace(nameRu) ? nameEn : nameRu,
            ["description"] = descriptionEn ?? "",
            ["description_en"] = descriptionEn ?? "",
            ["description_ru"] = string.IsNullOrWhiteSpace(descriptionRu) ? (descriptionEn ?? "") : descriptionRu,
            ["author"] = string.IsNullOrWhiteSpace(author) ? "Bayte Realization" : author,
            ["cells_per_province"] = profile.CellsPerProvince,
            ["disputed_cells_per_province"] = profile.DisputedCellsPerProvince,
            ["polar_from_latitude"] = Math.Round(profile.PolarFromLatitude, 2),
            ["populated_share"] = Math.Round(profile.PopulatedShare, 3),
            ["siberia_multiplier"] = Math.Round(profile.SiberiaMultiplier, 3),
            ["polar_multiplier"] = Math.Round(profile.PolarMultiplier, 3),
            ["minimum_province_cells"] = profile.MinimumProvinceCells,
            ["inherit_base_hydrology"] = inheritsBaseHydrology,
            ["provinces"] = provinces,
            ["definition"] = definition,
            ["ownership"] = ownership
        };
        return JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
    }

    private static string? ResolveConfiguredPackPath(MapPackEntry entry, string relNormalized)
    {
        if (string.Equals(relNormalized, MapRasterCatalog.ProvinceFile, StringComparison.OrdinalIgnoreCase))
            return entry.ProvincesPath;
        if (string.Equals(relNormalized, MapRasterCatalog.DefinitionFile, StringComparison.OrdinalIgnoreCase))
            return entry.DefinitionPath;
        if (string.Equals(relNormalized, MapRasterCatalog.StampFile, StringComparison.OrdinalIgnoreCase))
            return entry.CompiledStampPath;
        if (string.Equals(relNormalized, RegionFingerprintFile, StringComparison.OrdinalIgnoreCase))
            return entry.RegionFingerprintPath;
        return null;
    }

    private static void InvalidateMapCaches()
    {
        WorldMapSource.ReleaseDecodedGrids();
        MapRasterCatalog.ResetCatalog();
        ProvinceOwnership.ResetCatalog();
        TerrainCatalog.ResetCatalog();
    }

    private static void RefreshCatalogLocked()
    {
        Maps.Clear();
        ById.Clear();

        var standard = new MapPackEntry(
            Id: StandardId, Name: "Standard World", NameEn: "Standard World", NameRu: "Стандартный мир",
            Description: "Standard high-detail 34,140-province world map.",
            DescriptionEn: "Standard high-detail 34,140-province world map.",
            DescriptionRu: "Стандартная детализированная карта мира (34 140 провинций).",
            Author: "Bayte Realization", Directory: "", ProvincesPath: "", DefinitionPath: "", OwnershipPath: "",
            RegionFingerprintPath: "", CompiledStampPath: "", CompiledProvinceCount: 34_140,
            Profile: ProvinceBuildProfile.Standard, InheritsBaseHydrology: true, IsBuiltIn: true, IsMod: false);

        RegisterEntryLocked(standard);

        // Built-in compiled packs in game/maps/<id>/map.json
        foreach (var root in CandidateBaseRoots())
        {
            var mapsDir = Path.Combine(root, "game", "maps");
            ScanMapsDirectoryLocked(mapsDir, isBuiltIn: true, isMod: false);
        }

        RegisterEditionsLocked();
        // Mod-provided map packs: mods/<mod>/maps/<id>/map.json (and directly registered maps/ roots)
        foreach (var modRoot in CandidateModRootsLocked())
        {
            var asDirectMaps = string.Equals(Path.GetFileName(modRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                "maps", StringComparison.OrdinalIgnoreCase) && Directory.Exists(modRoot);
            if (asDirectMaps)
            {
                ScanMapsDirectoryLocked(modRoot, isBuiltIn: false, isMod: true);
            }
            else
            {
                ScanMapsDirectoryLocked(Path.Combine(modRoot, "maps"), isBuiltIn: false, isMod: true);
            }
        }
    }

    private static IEnumerable<string> CandidateBaseRoots()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dataFolder = GameDataLoader.DataFolder();
        if (!string.IsNullOrWhiteSpace(dataFolder))
        {
            var parent = Directory.GetParent(dataFolder)?.FullName;
            if (!string.IsNullOrWhiteSpace(parent) && seen.Add(parent)) yield return parent;
        }

        var cwd = Directory.GetCurrentDirectory();
        if (!string.IsNullOrWhiteSpace(cwd) && seen.Add(cwd)) yield return cwd;

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < 7 && dir is not null; depth++, dir = dir.Parent)
        {
            if (seen.Add(dir.FullName)) yield return dir.FullName;
        }
    }

    private static IReadOnlyList<string> CandidateModRootsLocked()
    {
        IEnumerable<string> roots = _modLoaderRootsSet ? ModLoaderRoots : DefaultModRoots();
        return roots.Concat(RegisteredModRoots).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static IEnumerable<string> DefaultModRoots()
    {
        foreach (var root in CandidateBaseRoots())
            foreach (var mod in Subdirectories(Path.Combine(root, "mods")))
                yield return mod;
        foreach (var mod in DocumentMods()) yield return mod;
    }

    private static IEnumerable<string> Subdirectories(string? directory) =>
        Directory.Exists(directory)
            ? Directory.EnumerateDirectories(directory).OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            : Array.Empty<string>();

    private static string[] DocumentMods()
    {
        // Materialize the enumeration here. Sandboxed desktops may deny listing
        // Documents even when the path itself can be resolved.
        try { return Subdirectories(GameFolders.For(GameFolders.DesktopDocuments())?.Mods).ToArray(); }
        catch (Exception) { return Array.Empty<string>(); }
    }

    private static void ScanMapsDirectoryLocked(string mapsDir, bool isBuiltIn, bool isMod)
    {
        if (string.IsNullOrWhiteSpace(mapsDir) || !Directory.Exists(mapsDir)) return;
        foreach (var packDir in Directory.EnumerateDirectories(mapsDir).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var manifestPath = Path.Combine(packDir, ManifestFile);
            if (!File.Exists(manifestPath)) continue;
            var entry = TryLoadManifest(packDir, manifestPath, isBuiltIn, isMod);
            if (entry is not null) RegisterEntryLocked(entry);
        }
    }

    // Bookmark grids are addressable by a save or a scenario, not extra
    // choices in the map format menu. Look only under the winning base root.
    private static void RegisterEditionsLocked()
    {
        foreach (var grid in OpeningMap.Editions)
            if (ById.TryGetValue(grid.Family, out var parent) && ReadEdition(parent, grid) is { } pack)
                ById[grid.Id] = pack;
    }

    private static MapPackEntry? ReadEdition(MapPackEntry parent, OpeningMap.Grid grid)
    {
        if (!parent.IsShippedWorld) return null;
        var folder = parent.Directory;
        if (parent.Id == StandardId)
        {
            if (GameDataLoader.DataFolder() is not { } root) return null;
            folder = Path.Combine(root, "maps", StandardId);
        }
        var directory = Path.Combine(folder, grid.Year);
        var manifest = Path.Combine(directory, ManifestFile);
        if (!File.Exists(manifest)) return null;
        var pack = TryLoadManifest(directory, manifest, isBuiltIn: true, isMod: false);
        return OpeningMap.Accepts(grid, parent, pack) ? pack : null;
    }

    private static void RegisterEntryLocked(MapPackEntry entry)
    {
        if (OpeningMap.IsEdition(entry.Id)) return;
        if (ById.TryGetValue(entry.Id, out var existing))
        {
            // Built-in roots are ordered like GameDataLoader. A second install
            // beside the executable must not replace the first root's provinces
            // while its regions still come from the selected data directory.
            if (entry.Id == StandardId || !entry.IsMod) return;
            var idx = Maps.IndexOf(existing);
            if (idx >= 0) Maps[idx] = entry;
            ById[entry.Id] = entry;
            return;
        }

        Maps.Add(entry);
        ById[entry.Id] = entry;
    }

    private static MapPackEntry? TryLoadManifest(string packDir, string manifestPath, bool isBuiltIn, bool isMod)
    {
        try
        {
            using var doc = StructuredData.ReadDocument(manifestPath);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var folderId = Path.GetFileName(packDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var id = ReadString(root, "id");
            if (string.IsNullOrWhiteSpace(id)) id = folderId;
            id = id.Trim();
            if (string.IsNullOrWhiteSpace(id)) return null;

            var name = ReadString(root, "name");
            var nameEn = ReadString(root, "name_en");
            var nameRu = ReadString(root, "name_ru");
            if (string.IsNullOrWhiteSpace(nameEn)) nameEn = !string.IsNullOrWhiteSpace(name) ? name : id;
            if (string.IsNullOrWhiteSpace(name)) name = nameEn;
            if (string.IsNullOrWhiteSpace(nameRu)) nameRu = nameEn;

            var desc = ReadString(root, "description");
            var descEn = ReadString(root, "description_en");
            var descRu = ReadString(root, "description_ru");
            if (string.IsNullOrWhiteSpace(descEn)) descEn = desc ?? "";
            if (string.IsNullOrWhiteSpace(desc)) desc = descEn;
            if (string.IsNullOrWhiteSpace(descRu)) descRu = descEn;

            var author = ReadString(root, "author");
            if (string.IsNullOrWhiteSpace(author)) author = isMod ? "Mod Author" : "Bayte Realization";

            var baseProfile = BuiltInProfileFor(id);
            var profile = new ProvinceBuildProfile(
                CellsPerProvince: ReadInt(root, "cells_per_province", baseProfile.CellsPerProvince, 12, 10_000),
                DisputedCellsPerProvince: ReadInt(root, "disputed_cells_per_province", baseProfile.DisputedCellsPerProvince, 12, 10_000),
                PolarFromLatitude: ReadFloat(root, "polar_from_latitude", baseProfile.PolarFromLatitude, 15f, 89f),
                PopulatedShare: ReadFloat(root, "populated_share", baseProfile.PopulatedShare, 0.25f, 2f),
                SiberiaMultiplier: ReadFloat(root, "siberia_multiplier", baseProfile.SiberiaMultiplier, 0.25f, 16f),
                PolarMultiplier: ReadFloat(root, "polar_multiplier", baseProfile.PolarMultiplier, 0.25f, 16f),
                MinimumProvinceCells: ReadInt(root, "minimum_province_cells",
                    ReadInt(root, "min_province_cells", baseProfile.MinimumProvinceCells, 4, 2_000), 4, 2_000));

            var inheritsHydrology = ReadBool(root, "inherit_base_hydrology",
                ReadBool(root, "inherits_base_hydrology", true));

            var provincesRel = ReadString(root, "provinces");
            var definitionRel = ReadString(root, "definition");
            var ownershipRel = ReadString(root, "ownership");

            var provincesPath = ResolveSafeSubpath(packDir, string.IsNullOrWhiteSpace(provincesRel) ? MapRasterCatalog.ProvinceFile : provincesRel);
            var definitionPath = ResolveSafeSubpath(packDir, string.IsNullOrWhiteSpace(definitionRel) ? MapRasterCatalog.DefinitionFile : definitionRel);
            var ownershipPath = ResolveSafeSubpath(packDir, string.IsNullOrWhiteSpace(ownershipRel) ? "ownership.csv" : ownershipRel);
            var stampPath = Path.Combine(packDir, MapRasterCatalog.StampFile);
            var fpPath = Path.Combine(packDir, RegionFingerprintFile);
            var compiledProvinces = ReadCompiledProvinceCount(stampPath);

            return new MapPackEntry(
                Id: id, Name: name, NameEn: nameEn, NameRu: nameRu,
                Description: desc, DescriptionEn: descEn, DescriptionRu: descRu, Author: author,
                Directory: packDir, ProvincesPath: provincesPath, DefinitionPath: definitionPath,
                OwnershipPath: ownershipPath, RegionFingerprintPath: fpPath, CompiledStampPath: stampPath,
                CompiledProvinceCount: compiledProvinces, Profile: profile,
                InheritsBaseHydrology: inheritsHydrology, IsBuiltIn: isBuiltIn, IsMod: isMod)
            {
                PreferConnectedDeployment = ReadBool(root, "prefer_connected_deployment", false),
                CoverOpeningFronts = ReadBool(root, "cover_opening_fronts", false)
            };
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string ResolveSafeSubpath(string rootDir, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return "";
        if (Path.IsPathRooted(relativePath)) return "";
        var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        var parts = normalized.Split(new[] { Path.DirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Contains("..")) return "";
        return Path.GetFullPath(Path.Combine(rootDir, normalized));
    }

    private static int ReadCompiledProvinceCount(string stampPath)
    {
        if (string.IsNullOrWhiteSpace(stampPath) || !File.Exists(stampPath)) return 0;
        try
        {
            using var doc = StructuredData.ReadDocument(stampPath);
            if (doc.RootElement.TryGetProperty("provinces", out var p) && p.TryGetInt32(out var count))
                return Math.Max(0, count);
        }
        catch (Exception)
        {
            // Malformed stamp is checked later during topology load.
        }
        return 0;
    }

    private static string NormalizeId(string? mapId) =>
        string.IsNullOrWhiteSpace(mapId) ? StandardId : mapId.Trim();

    private static string ReadString(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var val) && val.ValueKind == JsonValueKind.String ? (val.GetString() ?? "") : "";

    private static int ReadInt(JsonElement obj, string key, int fallback, int min, int max) =>
        obj.TryGetProperty(key, out var val) && val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out var n)
            ? Math.Clamp(n, min, max)
            : fallback;

    private static float ReadFloat(JsonElement obj, string key, float fallback, float min, float max) =>
        obj.TryGetProperty(key, out var val) && val.ValueKind == JsonValueKind.Number && val.TryGetSingle(out var f) && float.IsFinite(f)
            ? Math.Clamp(f, min, max)
            : fallback;

    private static bool ReadBool(JsonElement obj, string key, bool fallback)
    {
        if (!obj.TryGetProperty(key, out var val)) return fallback;
        return val.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => fallback
        };
    }
}
