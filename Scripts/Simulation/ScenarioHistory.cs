using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// Where a world's history is read from.
///
/// The world of 2024 is assembled from fourteen readers of <c>history/&lt;category&gt;/2024</c>: the
/// countries' figures, their rulers, regions, treaties, wars, factions, fleets and armies. Each of
/// them used to spell the folder itself, so a scenario that wanted another year had no way to say
/// so short of editing all fourteen. They now ask this resolver, and the scenario says which
/// folder it is (<c>history_folder</c> in its manifest, the scenario's id by default and "2024" for
/// the base world).
///
/// A scenario that brings its own world may keep its history in its own package rather than in
/// the base game's tree: a mod that ships <c>scenarios/&lt;id&gt;/scenario.json</c> keeps the history beside
/// it, in its own <c>history/&lt;category&gt;/&lt;folder&gt;/</c>, the same layout as the base game's. Those files
/// are read after the base game's folder of the same name, and a category the scenario inherits
/// (<c>history_inherits</c>, e.g. the regions' geography of 2024) is read before both.
///
/// The resolver keeps one active world, the way the catalogues of this game are process-wide: it
/// is set when a world is built (<see cref="ScenarioCatalog.CreateBaseCampaign"/>) or a save is
/// read, and the lazily loaded catalogues that hold history (rulers, factions, standing armies,
/// the nuclear club) reload when it changes. For the base world nothing differs from the folder
/// that used to be written out: the same files, in the same order, through the same reader.
/// </summary>
public static class ScenarioHistory
{
    /// <summary>The base world's history folder, and the id of the scenario it opens.</summary>
    public const string BaseFolder = "2024";

    /// <summary>The scenario the base world is.</summary>
    public const string BaseScenarioId = "2024";

    private sealed record Context(string Folder, string Root, IReadOnlyDictionary<string, string> Inherits,
        ScenarioHistorySource.Binding Opening = null, long Revision = 0)
    {
        public string Key { get; } = Folder + "|" + Root + "|" +
            string.Join(",", (Inherits ?? new Dictionary<string, string>()).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)) +
            (Revision == 0 ? "" : "|revision=" + Revision) +
            (Opening is null ? "" : "|opening=" + Opening.Generation);
    }

    private static readonly Context BaseContext = new(BaseFolder, "", new Dictionary<string, string>());
    private static Context _active = BaseContext;

    // Saving a package can change its files without changing any path. Keep the current
    // campaign's context stable. Only the next load should select the new catalogues.
    private static readonly Dictionary<string, long> WrittenPackages = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private static long _lastWrite;
    internal static long Revision => _active.Revision;

    internal static void PackageWritten(string root)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        lock (WrittenPackages) WrittenPackages[path] = ++_lastWrite;
    }

    private static long RevisionOf(string root)
    {
        if (string.IsNullOrEmpty(root)) return 0;
        lock (WrittenPackages) return WrittenPackages.GetValueOrDefault(root);
    }

    internal static Action Capture()
    {
        var previous = _active;
        return () => Activate(previous);
    }

    // A cold save load can precede the scenario chooser. Scope the roots to
    // that synchronous read, ignoring stale entries from previous workspaces.
    [ThreadStatic] private static string[] _loadRoots;
    internal static IReadOnlyList<string> LoadingRoots => _loadRoots ?? Array.Empty<string>();
    internal static T ReadWithRoots<T>(string[] roots, Func<T> read)
    {
        var previous = _loadRoots;
        _loadRoots = roots;
        try { return read(); }
        finally { _loadRoots = previous; }
    }

    internal static void UseWorld(ScenarioWorld world)
    {
        if (world.Manifest.WorkshopFiles is { } opening)
        {
            opening.ValidateOpening();
            Activate(new(world.HistoryFolder, world.Root, world.Inherits, opening, RevisionOf(world.Root)));
        }
        else Use(world.HistoryFolder, world.Root, world.Inherits);
    }

    private static void Activate(Context context)
    {
        var changed = _active.Key != context.Key;
        _active = context;
        // The same tag and politics can have a different title in each bookmark.
        if (changed) CountryNames.InvalidateDisplayNames();
    }

    /// <summary>Scenario id to the directory its manifest is in, as the scenario index has found them.</summary>
    private static readonly Dictionary<string, string> KnownScenarioRoots = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The active world's history folder.</summary>
    public static string Folder => _active.Folder;
    public static string IdentityFolder => _active.Inherits?.GetValueOrDefault("identities") ?? Folder;

    /// <summary>The package (base game or mod folder) whose own history/ is read after the base folder, or empty.</summary>
    public static string Root => _active.Root;

    /// <summary>Categories read from another folder first, by category.</summary>
    public static IReadOnlyDictionary<string, string> Inherits => _active.Inherits;

    /// <summary>Changes whenever the active world does: what the lazily loaded catalogues compare against.</summary>
    public static string Key => _active.Key;

    /// <summary>True while the base world's history is the one being read.</summary>
    public static bool IsBase => ReferenceEquals(_active, BaseContext);

    /// <summary>
    /// True while the history being read is 2024's folder, whoever reads it: the base world, or a
    /// scenario built on 2024's history. What the compiled fallbacks of 2024 (navies, armies) ask.
    /// </summary>
    public static bool ReadsBaseFolder => string.Equals(_active.Folder, BaseFolder, StringComparison.OrdinalIgnoreCase);

    /// <summary>Read the base world's history: the 2024 folder and nothing else.</summary>
    public static void UseBase()
    {
        Activate(BaseContext);
        ScenarioContent.Clear();
    }

    /// <summary>Read the history of one world from now on.</summary>
    public static void Use(string folder, string root = "", IReadOnlyDictionary<string, string> inherits = null)
    {
        folder = string.IsNullOrWhiteSpace(folder) ? BaseFolder : folder.Trim();
        root ??= "";
        if (folder == BaseFolder && root.Length == 0 && (inherits is null || inherits.Count == 0))
        {
            Activate(BaseContext);
            return;
        }
        Activate(new Context(folder, root,
            inherits is null ? new Dictionary<string, string>() : new Dictionary<string, string>(inherits, StringComparer.OrdinalIgnoreCase),
            Revision: RevisionOf(root)));
    }

    /// <summary>
    /// Read the history the campaign was built from: after a save is read, so its rulers and
    /// factions are its own scenario's and not the last one built in this process.
    /// </summary>
    public static void Use(Campaign campaign) => Use(campaign, restoreScenarioLayer: false);

    // Disk slots have no caller selecting a manifest. Scenario imports already have
    // their author's rules, and previews and host snapshots must keep their context.
    internal static void Use(Campaign campaign, bool restoreScenarioLayer)
    {
        var own = campaign?.OwnWorld == true;
        var world = own || restoreScenarioLayer ? SavedWorld(campaign) : null;
        var before = ModOverlayPolicy.ContentSignature;
        if (restoreScenarioLayer)
            foreach (var error in ModOverlayPolicy.SetScenarioLayer(ScenarioLibrary.LayerOf(world?.Manifest)))
                DiagnosticLogs.Write("errors", $"SCENARIO_RULE {campaign.ScenarioId}: {error}");

        if (own && world is not null)
        {
            UseWorld(world);
            ScenarioContent.Use(world.ContentFolders());
        }
        else
        {
            Use(campaign?.HistoryFolder ?? BaseFolder);
            if (!own || restoreScenarioLayer) ScenarioContent.Clear();
        }
        RefreshLayerCatalogues(before);
    }

    private static ScenarioWorld SavedWorld(Campaign campaign)
    {
        var fromWorkshop = campaign.OwnWorld &&
            campaign.ScenarioFlags?.Contains(ScenarioHistorySource.Marker + "/" + campaign.ScenarioId) == true;
        return fromWorkshop ? WorkshopWorld(campaign) : ScenarioWorld.Locate(campaign.ScenarioId);
    }

    // These catalogues can already be live at the front menu. A full mod reload
    // would apply starting history and seed the restored campaign a second time.
    internal static void RefreshLayerCatalogues(string before)
    {
        if (before == ModOverlayPolicy.ContentSignature) return;
        EventCatalog.RefreshScenario();
        MovementCatalog.RefreshScenario();
    }

    private static ScenarioWorld WorkshopWorld(Campaign campaign)
    {
        var id = ScenarioHistorySource.Id(campaign.ScenarioId);
        var world = _loadRoots is null ? ScenarioWorld.Locate(id) : FindInRoots(id, _loadRoots);
        if (world?.Manifest?.WorkshopFiles is null || world.Id != id || world.HistoryFolder != campaign.HistoryFolder)
            throw new InvalidDataException(Loc.Format("scenario.source.missing_fmt", id));
        return world;
    }

    private static ScenarioWorld FindInRoots(string id, IEnumerable<string> roots)
    {
        foreach (var root in roots.Reverse())
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            var file = ScenarioHistorySource.PathIn(root, $"scenarios/{id}/scenario.json");
            if (File.Exists(file)) return ScenarioWorld.Read(file);
        }
        return null;
    }

    /// <summary>Remember where a scenario's manifest is, so a save of it can find its history again.</summary>
    public static void RegisterScenario(string id, string directory)
    {
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(directory)) return;
        lock (KnownScenarioRoots) KnownScenarioRoots[id] = directory;
    }

    /// <summary>The directory a scenario's manifest was found in, or null.</summary>
    public static string ScenarioDirectory(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        // The chooser may still remember a disabled package with the same id.
        // On disk entry use only enabled roots in load order, then installed data.
        if (_loadRoots is not null)
        {
            foreach (var root in _loadRoots.Reverse())
                if (!string.IsNullOrWhiteSpace(root) &&
                    DirectoryIn(Path.Combine(root, "scenarios"), id) is { } path) return path;
        }
        else
        {
            lock (KnownScenarioRoots)
                if (KnownScenarioRoots.TryGetValue(id, out var known) && Directory.Exists(known)) return known;
        }
        return DirectoryIn(GameDataLoader.DataFolder("scenarios"), id);
    }

    private static string DirectoryIn(string root, string id)
    {
        if (!Directory.Exists(root)) return null;
        foreach (var file in StructuredData.Files(root, SearchOption.AllDirectories)
                     .Where(f => Path.GetFileNameWithoutExtension(f).Equals("scenario", StringComparison.OrdinalIgnoreCase)))
        {
            if (ScenarioManifestLoader.TryParseFile(file, out var manifest, out _) || manifest is not null)
                if (string.Equals(manifest?.Id, id, StringComparison.OrdinalIgnoreCase))
                    return Path.GetDirectoryName(file);
        }
        return null;
    }

    /// <summary>
    /// The history files of one category, in the order they apply: an inherited folder, the base
    /// game's folder of this world, then the scenario's own. For the base world exactly
    /// <c>GameDataLoader.DataFiles("history", category, "2024")</c>.
    /// </summary>
    public static IReadOnlyList<string> Files(string category) => Files(category, out _);

    internal static IReadOnlyList<string> Files(string category, out int inheritedCount)
    {
        inheritedCount = 0;
        var context = _active;
        if (context.Opening?.TryFiles(category, out var local) == true) return local;
        if (ReferenceEquals(context, BaseContext)) return GameDataLoader.DataFiles("history", category, BaseFolder);
        var files = new List<string>();
        if (Inherited(context, category) is { } inherited)
            files.AddRange(StockFiles(context, category, inherited));
        inheritedCount = files.Count;
        AddCurrentFiles(context, category, files);
        return files;
    }

    private static string Inherited(Context context, string category)
    {
        if (!context.Inherits.TryGetValue(category, out var folder)) return null;
        return string.IsNullOrWhiteSpace(folder) || string.Equals(folder, context.Folder, StringComparison.OrdinalIgnoreCase)
            ? null : folder;
    }

    private static IReadOnlyList<string> StockFiles(Context context, string category, string folder)
    {
        var files = GameDataLoader.DataFiles("history", category, folder);
        if (context.Opening?.HasReplacements(files) != true) return files;
        return files.Select(context.Opening.Replace).ToArray();
    }

    /// <summary>
    /// The files of one category that are this world's own - its folder in the base game and in its
    /// package - without the ones it inherits from another world. What the scenario checks read.
    /// </summary>
    public static IReadOnlyList<string> OwnFiles(string category)
    {
        var context = _active;
        if (context.Opening?.TryFiles(category, out var local) == true) return local;
        if (ReferenceEquals(context, BaseContext)) return GameDataLoader.DataFiles("history", category, BaseFolder);
        var files = new List<string>();
        AddCurrentFiles(context, category, files);
        return files;
    }

    private static void AddCurrentFiles(Context context, string category, List<string> files)
    {
        files.AddRange(StockFiles(context, category, context.Folder));
        files.AddRange(OwnFiles(context, category));
        if (context.Opening is not null) files.AddRange(context.Opening.Extras(category));
    }

    /// <summary>The scenario package's own files of one category: <c>&lt;package&gt;/history/&lt;category&gt;/&lt;folder&gt;</c>.</summary>
    private static string[] OwnFiles(Context context, string category)
    {
        if (context.Root.Length == 0) return Array.Empty<string>();
        try
        {
            var directory = Path.GetFullPath(Path.Combine(context.Root, "history", category, context.Folder));
            // A scenario of the base game keeps its history in the base tree, which is read already.
            var baseDirectory = GameDataLoader.DataFolder("history", category, context.Folder);
            if (baseDirectory is not null &&
                string.Equals(Path.GetFullPath(baseDirectory).TrimEnd(Path.DirectorySeparatorChar), directory.TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
                return Array.Empty<string>();
            return StructuredData.Files(directory, SearchOption.TopDirectoryOnly)
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception exception)
        {
            DiagnosticLogs.Write("errors", $"SCENARIO_HISTORY_UNREADABLE {context.Root} {category}: {exception.Message}");
            return Array.Empty<string>();
        }
    }

    /// <summary>The documents of one category, in order; the caller disposes each.</summary>
    public static IEnumerable<JsonDocument> Documents(string category)
    {
        var context = _active;
        if (context.Opening?.TryFiles(category, out var local) == true)
        {
            foreach (var file in local) yield return DataDocumentParser.ParseDataDocument(file);
            yield break;
        }
        if (ReferenceEquals(context, BaseContext))
        {
            foreach (var document in GameDataLoader.DataDocuments("history", category, BaseFolder)) yield return document;
            yield break;
        }
        if (Inherited(context, category) is { } inherited)
            foreach (var document in StockDocuments(context, category, inherited)) yield return document;
        foreach (var document in StockDocuments(context, category, context.Folder)) yield return document;
        foreach (var document in PackageDocuments(context, category)) yield return document;
        if (context.Opening is not null)
            foreach (var file in context.Opening.Extras(category)) yield return DataDocumentParser.ParseDataDocument(file);
    }

    private static IEnumerable<JsonDocument> StockDocuments(Context context, string category, string folder) =>
        GameDataLoader.DocumentsFromFiles(StockFiles(context, category, folder), "history", category, folder);

    // The distributed capital table is a fallback for common/countries. A
    // scenario's own changes to it are intentional opening choices. Compare
    // against the same inherited files before replacement: copying a whole
    // table to rename one city must not undo the other countries' city keys.
    internal static IEnumerable<KeyValuePair<string, CapitalCatalog.Location>> PrivateCapitals()
    {
        var context = _active;
        if (ReferenceEquals(context, BaseContext)) yield break;
        if (context.Opening?.HasCategory("capitals") != true && OwnFiles(context, "capitals").Length == 0)
            yield break;
        var original = new Dictionary<string, CapitalCatalog.Location>(StringComparer.OrdinalIgnoreCase);
        void Read(string folder)
        {
            foreach (var document in GameDataLoader.DataDocuments("history", "capitals", folder))
                using (document) CapitalCatalog.Merge(document.RootElement, original, null);
        }
        if (Inherited(context, "capitals") is { } inherited) Read(inherited);
        Read(context.Folder);
        foreach (var row in CapitalCatalog.All)
            if (!original.TryGetValue(row.Key, out var previous) || row.Value != previous)
                yield return row;
    }

    private static IEnumerable<JsonDocument> PackageDocuments(Context context, string category)
    {
        foreach (var file in OwnFiles(context, category))
        {
            JsonDocument document;
            try { document = DataDocumentParser.ParseDataDocument(file); }
            catch (Exception exception)
            {
                DiagnosticLogs.Write("errors", $"DATA_FILE_REJECTED file={file} error={exception.Message}");
                continue;
            }
            yield return document;
        }
    }

    /// <summary>Every <c>name: number</c> table in one category, later files winning.</summary>
    public static Dictionary<string, float> NumberMap(string category)
    {
        if (IsBase) return GameDataLoader.LoadNumberMap("history", category, BaseFolder);
        var result = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        foreach (var document in Documents(category))
            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object) continue;
                foreach (var entry in document.RootElement.EnumerateObject())
                    if (entry.Value.ValueKind == JsonValueKind.Number && entry.Value.TryGetSingle(out var number))
                        result[entry.Name] = number;
            }
        return result;
    }

    /// <summary>
    /// The subfolders of a package's <c>history/&lt;category&gt;</c> that belong to a campaign: the base
    /// world's "2024", or a scenario's own folder - so a mod written for one world is not read into
    /// another.
    /// </summary>
    public static string[] BookmarkFolders(Campaign campaign) =>
        new[] { string.IsNullOrWhiteSpace(campaign?.HistoryFolder) ? BaseFolder : campaign.HistoryFolder };
}
