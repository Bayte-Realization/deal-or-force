using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

public sealed record ScenarioEntry(
    string Id,
    string Name,
    string Description,
    string WorldFile,
    string ManifestFile = "",
    string Skin = "",
    ScenarioManifest Manifest = null);

public static class ScenarioLibrary
{
    /// <param name="includeUnlisted">Also the scenarios whose manifest says <c>"listed": false</c> (tests and
    /// skeletons, which tools find by id but the picker does not show).</param>
    public static IReadOnlyList<ScenarioEntry> Discover(IEnumerable<string> packageRoots, string localRoot, bool includeUnlisted = false)
    {
        var found = new Dictionary<string, ScenarioEntry>(StringComparer.OrdinalIgnoreCase);
        var baseRoot = GameDataLoader.DataFolder("scenarios");
        foreach (var root in new[] { baseRoot }.Concat(packageRoots.Select(p => Path.Combine(p, "scenarios"))).Append(localRoot))
        {
            if (root is null || !Directory.Exists(root)) continue;
            foreach (var file in Directory.EnumerateFiles(root, "scenario.*", SearchOption.AllDirectories)
                         .Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                                     f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) ||
                                     f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
                         .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (!ScenarioManifestLoader.TryParseFile(file, out var manifest, out var parseErrors) && manifest is null)
                    {
                        DiagnosticLogs.Write("errors", $"SCENARIO_REJECTED {file}: {string.Join("; ", parseErrors)}");
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(manifest.Id) || string.IsNullOrWhiteSpace(manifest.Name)) continue;
                    var path = !string.IsNullOrWhiteSpace(manifest.World)
                        ? ResolveWorldPath(Path.GetDirectoryName(file), manifest.World)
                        : "";
                    // Built by the generator: 2024, a scenario on 2024's world (base_world) or one with a world of its own.
                    var usesBaseWorld = manifest.Id == "2024" || ((manifest.BaseWorld || manifest.IsGenerated) && path.Length == 0);
                    if (!usesBaseWorld && !File.Exists(path)) continue;
                    ScenarioHistory.RegisterScenario(manifest.Id, Path.GetDirectoryName(Path.GetFullPath(file)));
                    if (!manifest.Listed && !includeUnlisted) continue;
                    var caption = ScenarioHistoryDraft.PreviewCaption(manifest, file, root == localRoot);
                    found[manifest.Id] = new(
                        manifest.Id,
                        caption.Title,
                        caption.Brief,
                        path,
                        file,
                        manifest.EffectiveSkin ?? "",
                        manifest);
                }
                catch (Exception e) { DiagnosticLogs.Write("errors", $"SCENARIO_REJECTED {file}: {e.Message}"); }
            }
        }
        // All pickers share this order. A translated title (or a title starting with a
        // number) must never put a neutral variant ahead of its historical opening.
        return found.Values.OrderByDescending(e => e.Id == "2024")
            .ThenByDescending(e => e.Manifest is { } m && m.TryResolveStartDate(out var date, out _)
                ? date.DayNumber : int.MinValue)
            .ThenBy(e => e.Manifest?.NeutralStart == true)
            .ThenBy(e => e.Name)
            .ToArray();
    }

    /// <summary>
    /// The era overlay scenario <paramref name="id"/> asks for, read from the manifest the picker
    /// would use: the base game's, unless a package ships one with the same id. Empty when the
    /// scenario names none or is not found.
    /// </summary>
    public static string SkinOf(string id, IEnumerable<string> packageRoots, string localRoot = null) =>
        Discover(packageRoots ?? Array.Empty<string>(), localRoot)
            .FirstOrDefault(entry => string.Equals(entry.Id, id, StringComparison.OrdinalIgnoreCase))?.Skin ?? "";

    /// <summary>
    /// The world file a scenario opens with on map <paramref name="mapId"/>: its own version for that map when
    /// the manifest names one (<see cref="ScenarioManifest.Worlds"/>) and it exists, otherwise the one it was made with.
    /// </summary>
    public static string WorldFileFor(ScenarioEntry entry, string mapId)
    {
        if (entry?.Manifest?.Worlds is { Count: > 0 } worlds && !string.IsNullOrWhiteSpace(mapId) &&
            worlds.TryGetValue(mapId, out var relative) && !string.IsNullOrWhiteSpace(entry.ManifestFile))
        {
            try
            {
                var path = ResolveWorldPath(Path.GetDirectoryName(entry.ManifestFile), relative);
                if (File.Exists(path)) return path;
            }
            catch (InvalidDataException) { }
        }
        return entry?.WorldFile ?? "";
    }

    /// <summary>What the last <see cref="Create"/> carried from one map to another, or null when it opened as made.</summary>
    public static ScenarioMapConversion.Report LastConversion { get; private set; }

    /// <param name="expectedProvinceCount">Used only when the running map does not know its own count.</param>
    /// <param name="running">The running map's grid, when it is in memory, to spare reading its picture again.</param>
    /// <param name="startSwitches">Mechanics chosen before the world is built; a world read from a file has its history already.</param>
    public static Campaign Create(ScenarioEntry entry, int seed, int expectedProvinceCount = 0, MapProvinceGrid running = null,
        IReadOnlyDictionary<string, bool> startSwitches = null)
    {
        using var catalogs = new ScenarioCatalogScope();
        LastConversion = null;
        var campaign = OpenWorld(entry, seed, expectedProvinceCount, running, startSwitches);
        catalogs.Commit();
        return campaign;
    }

    private static ScenarioManifest ReadManifest(ScenarioEntry entry)
    {
        var manifest = entry.Manifest;
        if (manifest?.WorkshopHistory is not null)
        {
            // Revalidate the actual files. A chooser card can outlive a manual
            // change, a removed source folder or an installed scenario update.
            if (!ScenarioManifestLoader.TryParseFile(entry.ManifestFile, out manifest, out var errors) ||
                manifest.WorkshopFiles is null || manifest.Id != entry.Id)
                throw new InvalidDataException(Loc.Format("scenario.source.missing_fmt", entry.Id) + " " + string.Join(" ", errors));
        }
        if (manifest is null && !string.IsNullOrWhiteSpace(entry.ManifestFile) && File.Exists(entry.ManifestFile))
            ScenarioManifestLoader.TryParseFile(entry.ManifestFile, out manifest, out _);
        return manifest;
    }

    private static bool Generated(ScenarioEntry entry, ScenarioManifest manifest) =>
        entry.WorldFile.Length == 0 && (entry.Id == "2024" || manifest is { BaseWorld: true } or { IsGenerated: true });

    /// <summary>
    /// Read only the rules for the editor. Its host owns the temporary ScenarioCatalogScope
    /// until the editor closes. A snapshot carries its own settings and needs the full loader.
    /// </summary>
    internal static Campaign ReadMechanics(ScenarioEntry entry)
    {
        var manifest = ReadManifest(entry);
        if (!Generated(entry, manifest)) throw new InvalidDataException(Loc.Get("Could not open scenario"));
        var errors = new List<string>();
        var switches = MechanicDefaults.ScenarioStartSwitches(manifest);
        var preview = ScenarioCatalog.PrepareRules(20260830, entry.ManifestFile, switches, errors).Campaign;
        foreach (var error in errors) DiagnosticLogs.Write("errors", $"SCENARIO_WORLD {entry.Id}: {error}");
        ApplyScenario(preview, entry, manifest, ScenarioRulesApplier.ApplyRulesOnly);
        preview.IsPaused = true;
        return preview;
    }

    private static Campaign OpenWorld(ScenarioEntry entry, int seed, int expectedProvinceCount,
        MapProvinceGrid running, IReadOnlyDictionary<string, bool> startSwitches)
    {
        var manifest = ReadManifest(entry);
        var buildFromBase = Generated(entry, manifest);

        // The scenario's own replace_paths and exclude_paths hold while it is the world: under every
        // mod's, for this scenario only (ModOverlayPolicy.ScenarioLayer). A generated world sets them
        // as it is built; a world file here.
        if (!buildFromBase)
            foreach (var error in ModOverlayPolicy.SetScenarioLayer(LayerOf(manifest)))
                DiagnosticLogs.Write("errors", $"SCENARIO_RULE {entry.Id}: {error}");
        Campaign campaign;
        // A scenario's era features that decide how the world is built (organizations, factions, leases) go in before
        // its history, as a player's start choice does; the rules applier below sets the rest after.
        var pendingPolitics = false;
        if (buildFromBase) campaign = ScenarioCatalog.CreateGeneratedWorld(seed, entry.ManifestFile, startSwitches,
            MechanicDefaults.ScenarioStartSwitches(manifest), out pendingPolitics);
        else
        {
            // A world made on another map is carried to this one, so a scenario plays on every map format.
            // The count is the running map's own: after a switch of map the old campaign still holds the old one.
            var mapId = MapCatalog.ActiveMapId;
            var count = MapCatalog.ActiveEntry?.CompiledProvinceCount ?? 0;
            var path = WorldFileFor(entry, mapId);
            var (worldCount, home) = ScenarioMapConversion.ReadMapOfFile(path);
            if (ScenarioMapConversion.NeedsConversion(home, worldCount, mapId))
            {
                var json = ScenarioMapConversion.ForMap(File.ReadAllText(path), mapId, running, out var report);
                LastConversion = report;
                campaign = SaveSystem.ImportScenarioJson(json, entry.Id, count > 0 && report?.ToCount == count ? count : expectedProvinceCount, seed);
            }
            else
                campaign = SaveSystem.ImportScenarioFile(path, entry.Id, count > 0 && worldCount == count ? count : expectedProvinceCount, seed);
        }

        ApplyScenario(campaign, entry, manifest, ScenarioRulesApplier.Apply);
        if (pendingPolitics) HistoricalPolitics.NormalizeOpening(campaign);
        ServicePool.Start(campaign);
        return campaign;
    }

    private static void ApplyScenario(Campaign campaign, ScenarioEntry entry, ScenarioManifest manifest,
        Func<Campaign, ScenarioManifest, List<string>> applyRules)
    {
        // The look the scenario asks for travels with the campaign and its saves (SkinOverlays).
        campaign.SkinOverlay = entry.Skin ?? "";

        // The scenario's patch over the defines: an own world took it before it was built; a world
        // file or a scenario on 2024's world takes it over what it was made with.
        if (!campaign.OwnWorld && manifest is not null)
        {
            var errors = new List<string>();
            var world = ScenarioWorld.From(manifest, entry.ManifestFile);
            DefinesLayers.SetScenarioPatches(campaign, world.DefinesPatches(errors), errors);
            foreach (var error in errors) DiagnosticLogs.Write("errors", $"SCENARIO_RULE {entry.Id}: {error}");
        }

        // Apply declarative scenario rules (start date, custom calendar, era features, starting wars/alliances/truces)
        // when the manifest declares any (leaving the shipped 2024 scenario completely untouched).
        if (manifest is not null && (manifest.HasDeclarativeRules || !string.Equals(entry.Id, "2024", StringComparison.OrdinalIgnoreCase)))
        {
            var warnings = applyRules(campaign, manifest);
            foreach (var warning in warnings)
                DiagnosticLogs.Write("errors", $"SCENARIO_RULE {entry.Id}: {warning}");
        }
    }

    /// <summary>A scenario's own content rules as a layer of the overlay policy, or null when it declares none.</summary>
    public static ModLayerSpec LayerOf(ScenarioManifest manifest) =>
        manifest is null || (manifest.ReplacePaths.Count == 0 && manifest.ExcludePaths.Count == 0)
            ? null
            : new ModLayerSpec("scenario:" + manifest.Id, false, manifest.ReplacePaths, manifest.ExcludePaths);

    /// <summary>
    /// Every folder a scenario can come from: the base game's, every mod folder the game knows and the
    /// templates shipped beside them. For tools that look a scenario up by id (SimBench --scenario).
    /// </summary>
    public static IReadOnlyList<string> AllPackageRoots()
    {
        var roots = new List<string>();
        foreach (var mods in GameDataLoader.InstallFolders("mods"))
        {
            if (!Directory.Exists(mods)) continue;
            foreach (var package in Directory.EnumerateDirectories(mods).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                if (Directory.Exists(Path.Combine(package, "scenarios"))) roots.Add(package);
                if (Path.GetFileName(package).Equals("_templates", StringComparison.OrdinalIgnoreCase))
                    roots.AddRange(Directory.EnumerateDirectories(package).Where(t => Directory.Exists(Path.Combine(t, "scenarios")))
                        .OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
            }
        }
        return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>The scenario with this id among the base game's, the mods' and the templates', listed or not; null if none.</summary>
    public static ScenarioEntry Find(string id) =>
        Discover(AllPackageRoots(), null, includeUnlisted: true)
            .FirstOrDefault(entry => string.Equals(entry.Id, id, StringComparison.OrdinalIgnoreCase));

    public static string ResolveWorldPath(string root, string relative)
    {
        var path = SafePath(root, relative);
        if (File.Exists(path) || string.IsNullOrWhiteSpace(relative)) return path;

        string matchedExt = null;
        string[] known = { SaveSystem.Extension, SaveSystem.PreviousExtension, SaveSystem.LegacyExtension };
        foreach (var ext in known)
        {
            if (relative.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                matchedExt = ext;
                break;
            }
        }
        if (matchedExt is null) return path;

        var stem = relative[..^matchedExt.Length];
        foreach (var ext in known)
        {
            if (string.Equals(ext, matchedExt, StringComparison.OrdinalIgnoreCase)) continue;
            var candidate = SafePath(root, stem + ext);
            if (File.Exists(candidate)) return candidate;
        }
        return path;
    }

    public static string SafePath(string root, string relative)
    {
        var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(prefix, relative ?? ""));
        if (!path.StartsWith(prefix, ScenarioHistorySource.FileComparison)) throw new InvalidDataException("Path leaves its package.");
        return path;
    }
}
