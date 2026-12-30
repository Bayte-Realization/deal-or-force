using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// A scenario that brings its own world: its own history folder, its own country list and its own
/// borders, built by the same generator as 2024's.
///
/// The manifest (<c>scenarios/&lt;id&gt;/scenario.json</c>) says what the world is:
///
///   "history": "1986"          which history/&lt;category&gt;/&lt;folder&gt; it reads (default: its id)
///   "history_inherits": {"states": "2024"}   categories read from another folder first
///   "roster": "history/countries/1986/00_roster.csv"     its countries (default: the map's)
///   "ownership": "history/provinces/1986/ownership.csv"  province rows over the political map
///   "flags": {"seeds_factions": true, ...}               which of 2024's opening rules it takes
///   "defines": {...}, "replace_paths": [...], "exclude_paths": [...]   its own rules and content
///
/// Paths are from the scenario's package - the base game's <c>game/</c>, or the mod folder that
/// holds <c>scenarios/&lt;id&gt;/</c> - and so is its history: <c>history/&lt;category&gt;/&lt;folder&gt;/</c>.
///
/// The world is built in two passes. The first is 2024's, unchanged: every country of the map and
/// every region of it, so that the map's corrections (TerritorialTopology) are made exactly as they
/// are for 2024 and its caches serve. The second is this scenario's (<see cref="ScenarioWorldBuilder"/>):
/// the countries it does not have go, the ones it adds come, and every region goes to whoever the
/// scenario says - before any history is read, so its history is written about its own countries.
/// The provinces follow when the map is attached.
/// </summary>
public sealed class ScenarioWorld
{
    public const string SeedsFactions = "seeds_factions";
    public const string UsesOwnershipTable = "uses_ownership_table";
    public const string RepairsTerritories = "repairs_territories";
    public const string MigratesResources = "migrates_resources";
    public const string AuthoritativeProvinces = "authoritative_provinces";
    public const string InheritPopulationWeights = "inherit_population_weights";
    public const string OpensResourceDistricts = "opens_resource_districts";

    /// <summary>
    /// The base world's opening rules and whether an own world takes each by default: it founds the
    /// factions its own history writes, lays 2024's province table under its own map and repairs
    /// the map's territories as 2024's are repaired; it does not migrate 2024's resource overlay
    /// into old saves, having none.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, bool> DefaultFlags = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
    {
        [SeedsFactions] = true,
        [UsesOwnershipTable] = true,
        [RepairsTerritories] = true,
        [MigratesResources] = false,
        [AuthoritativeProvinces] = false,
        [InheritPopulationWeights] = false,
        [OpensResourceDistricts] = false
    };

    public string Id = "";
    public string ManifestFile = "";
    /// <summary>The directory scenario.json is in.</summary>
    public string ScenarioDirectory = "";
    /// <summary>The base game's data folder or the mod that holds scenarios/&lt;id&gt;/: where its history is.</summary>
    public string PackageRoot = "";
    public string HistoryFolder = ScenarioHistory.BaseFolder;
    public Dictionary<string, string> Inherits = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>A scenario other than 2024 that the generator builds from its own history.</summary>
    public bool OwnWorld;
    public ScenarioManifest Manifest;
    public readonly HashSet<string> Flags = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The history root the resolver reads after the base game's: empty for the base game's own scenarios.</summary>
    public string Root => _historyRoot ?? PackageRoot;
    private string _historyRoot;

    /// <summary>The world a manifest describes, or null when there is no readable manifest.</summary>
    public static ScenarioWorld Read(string manifestPath)
    {
        if (string.IsNullOrEmpty(manifestPath) || !File.Exists(manifestPath)) return null;
        if (!ScenarioManifestLoader.TryParseFile(manifestPath, out var manifest, out var errors) && manifest is null)
        {
            DiagnosticLogs.Write("errors", $"SCENARIO_MANIFEST {manifestPath}: {string.Join("; ", errors)}");
            return null;
        }
        if (errors.Count > 0 && !string.IsNullOrWhiteSpace(manifest?.Id))
            DiagnosticLogs.Write("errors", $"SCENARIO_MANIFEST {manifestPath}: {string.Join("; ", errors)}");
        return From(manifest, manifestPath);
    }

    public static ScenarioWorld From(ScenarioManifest manifest, string manifestPath)
    {
        if (manifest is null) return null;
        var directory = string.IsNullOrEmpty(manifestPath) ? "" : Path.GetDirectoryName(Path.GetFullPath(manifestPath)) ?? "";
        var world = new ScenarioWorld
        {
            Id = manifest.Id ?? "",
            ManifestFile = manifestPath ?? "",
            ScenarioDirectory = directory,
            PackageRoot = PackageOf(directory),
            Manifest = manifest,
            OwnWorld = manifest.IsGenerated && !string.IsNullOrWhiteSpace(manifest.Id) &&
                       !string.Equals(manifest.Id, ScenarioHistory.BaseScenarioId, StringComparison.OrdinalIgnoreCase)
        };
        world.HistoryFolder = world.OwnWorld ? manifest.EffectiveHistoryFolder : ScenarioHistory.BaseFolder;
        foreach (var (category, folder) in manifest.HistoryInherits) world.Inherits[category] = folder;
        foreach (var (flag, on) in DefaultFlags)
            if (manifest.Flags.TryGetValue(flag, out var stated) ? stated : on)
                world.Flags.Add(flag);
        if (manifest.WorkshopFiles is { } source)
        {
            // The private opening and selected history overrides live under
            // the mod. Roster, borders and era layers keep the installed paths.
            world._historyRoot = world.PackageRoot;
            world.ScenarioDirectory = source.StockDirectory;
            world.PackageRoot = PackageOf(source.StockDirectory);
            world.Flags.Add(ScenarioHistorySource.SaveFlag(world.Id));
        }
        if (world.OwnWorld && manifest.NeutralStart) world.Flags.Remove(SeedsFactions);
        return world;
    }

    /// <summary>The world of a scenario known by id, from the manifest the scenario index found; null if none.</summary>
    public static ScenarioWorld Locate(string scenarioId)
    {
        var directory = ScenarioHistory.ScenarioDirectory(scenarioId);
        if (directory is null) return null;
        var manifest = StructuredData.Files(directory, SearchOption.TopDirectoryOnly)
            .FirstOrDefault(f => Path.GetFileNameWithoutExtension(f).Equals("scenario", StringComparison.OrdinalIgnoreCase));
        return manifest is null ? null : Read(manifest);
    }

    /// <summary>
    /// The package a scenario directory belongs to: <c>&lt;package&gt;/scenarios/&lt;id&gt;</c>, or the directory
    /// itself when it is not under a scenarios folder.
    /// </summary>
    public static string PackageOf(string scenarioDirectory)
    {
        if (string.IsNullOrEmpty(scenarioDirectory)) return "";
        var parent = Directory.GetParent(scenarioDirectory);
        if (parent is not null && parent.Name.Equals("scenarios", StringComparison.OrdinalIgnoreCase) && parent.Parent is not null)
            return parent.Parent.FullName;
        return scenarioDirectory;
    }

    /// <summary>
    /// The content folders the manifest names (<see cref="ScenarioManifest.Content"/>), resolved against the
    /// scenario's own folder - <c>"../_eras/modern_history/content/"</c> is the scenarios folder's - in the
    /// order they apply; a folder that is not there is left out and named in <paramref name="missing"/>.
    /// </summary>
    public IReadOnlyList<string> ContentFolders(List<string> missing = null)
    {
        var found = new List<string>();
        foreach (var relative in Manifest?.Content ?? new List<string>())
        {
            string path;
            try { path = Path.GetFullPath(Path.Combine(ScenarioDirectory, relative)).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
            catch (Exception) { missing?.Add(relative); continue; }
            if (Directory.Exists(path)) found.Add(path);
            else missing?.Add(relative);
        }
        return found;
    }

    /// <summary>
    /// The scenario's patch over the defines (layer 3 of <see cref="DefinesLayers"/>), as JSON objects in the order they
    /// apply: each content folder's <c>common/defines</c> files in the order the manifest lists the folders (file-name
    /// order within one), then the manifest's own <c>defines</c> - so what the scenario says beats what its add-ons say.
    /// A file that does not read is named in <paramref name="errors"/> and left out.
    /// </summary>
    public List<string> DefinesPatches(ICollection<string> errors = null)
    {
        var patches = new List<string>();
        foreach (var folder in ContentFolders(null))
        {
            var directory = Path.Combine(folder, "common", "defines");
            if (!Directory.Exists(directory)) continue;
            foreach (var file in StructuredData.Files(directory, SearchOption.TopDirectoryOnly).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    using var document = DataDocumentParser.ParseDataDocument(file);
                    if (document.RootElement.ValueKind == JsonValueKind.Object) patches.Add(document.RootElement.GetRawText());
                    else errors?.Add($"defines: {Path.GetFileName(file)} is not an object");
                }
                catch (Exception e) when (e is JsonException or IOException or InvalidDataException)
                {
                    errors?.Add($"defines: {Path.GetFileName(file)}: {e.Message}");
                }
            }
        }
        if (Manifest is { DefinesJson.Length: > 0 }) patches.Add(Manifest.DefinesJson);
        return patches;
    }

    /// <summary>A path the manifest names, from the package, then from the scenario's own folder; null if it leaves both.</summary>
    public string PackagePath(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) return null;
        foreach (var root in new[] { PackageRoot, ScenarioDirectory }.Where(r => !string.IsNullOrEmpty(r)).Distinct())
        {
            try
            {
                var path = ScenarioLibrary.SafePath(root, relative);
                if (File.Exists(path)) return path;
            }
            catch (InvalidDataException) { }
        }
        return null;
    }

    /// <summary>
    /// The base world: built by the generator from 2024's own tables. What the checks that read
    /// "is this 2024" meant where they meant the world rather than the date.
    /// </summary>
    public static bool IsBaseWorld(Campaign campaign) => campaign is not null && campaign.GeneratedWorld && !campaign.OwnWorld;

    /// <summary>Whether a campaign's world takes one of the base world's opening rules (<see cref="DefaultFlags"/>).</summary>
    public static bool Flag(Campaign campaign, string flag)
    {
        if (campaign is null || !campaign.GeneratedWorld) return false;
        if (!campaign.OwnWorld) return true;
        return campaign.ScenarioFlags?.Contains(flag) ?? DefaultFlags.GetValueOrDefault(flag);
    }

    /// <summary>The provinces a scenario wrote for a tag on its first morning.</summary>
    public static int[] BookmarkProvinces(Campaign campaign, string tag) =>
        IsBaseWorld(campaign) ? ProvinceOwnership.ProvincesOf(tag) :
            campaign.ScenarioTerritories.GetValueOrDefault(tag, Array.Empty<int>());
}

/// <summary>
/// The second pass of an own world (<see cref="ScenarioWorld"/>): its countries and regions on the
/// generator's base pass, and its provinces when the map is attached.
/// </summary>
public static class ScenarioWorldBuilder
{
    /// <summary>One row of a roster: <c>tag,source,name_key,color,capital,culture,religion</c>, and the optional <c>name,merges,regions,flag</c>.</summary>
    public sealed record RosterRow(string Tag, string Source, string NameKey, string Color, string Capital, string Culture,
        string Religion, string Name, string[] Merges, string[] Regions, string Flag, int Line);

    /// <summary>A country of the map handed whole to another (or to nobody, or kept): <c>tag_merge</c>.</summary>
    public const string TagMerge = "tag_merge";
    /// <summary>One region, by id, handed to a country: <c>state_override</c>.</summary>
    public const string RegionOverride = "state_override";
    /// <summary>One province, by number or by point, handed to a country: <c>province_override</c>.</summary>
    public const string ProvinceOverride = "province_override";

    /// <summary>
    /// One row of a scenario's <c>country_merges</c> table: what kind of ground (a country of the map, a
    /// region, a province), which, its owner on the first morning (<c>none</c> for nobody) and who holds it
    /// (empty for the owner).
    /// </summary>
    public sealed record MergeRow(string Kind, string Key, string Owner, string Controller, int Line);

    /// <summary>What the map pass still has to do, kept for the campaign until its map is attached.</summary>
    private sealed class Plan
    {
        /// <summary>Regions the scenario names an owner for, by map index: the owner's map index, 0 for nobody.</summary>
        public readonly Dictionary<int, ushort> RegionOwner = new();
        /// <summary>A country of the map that is gone, and whose its ground is now (0 for nobody).</summary>
        public readonly Dictionary<int, ushort> IndexMap = new();
        public ScenarioWorld World;
        public bool PopulationOverlay;
        public List<RosterRow> Roster = new();
        /// <summary>The map index of a country whose ground another holds under occupation, to the holder's.</summary>
        public readonly Dictionary<int, ushort> ControllerByMapIndex = new();
        /// <summary>A region the table hands to an owner and a different holder, by map index, to the holder's.</summary>
        public readonly Dictionary<int, ushort> RegionController = new();
        /// <summary>The table's province rows, as rows of history/provinces, laid before the ownership file.</summary>
        public string ProvinceRows = "";
    }

    private static readonly ConditionalWeakTable<Campaign, Plan> Plans = new();

    private static readonly ConditionalWeakTable<Campaign, Dictionary<string, string>> RosterFlagPins = new();

    // A roster flag is the opening look, not an explicit player override after proclamation.
    // Saved campaigns do not retain the build plan, so read their own roster once.
    internal static string OpeningRosterFlag(Campaign campaign, string tag)
    {
        if (campaign is null || !campaign.OwnWorld || string.IsNullOrEmpty(tag)) return "";
        return RosterFlagPins.GetValue(campaign, c =>
        {
            var pins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var roster = Plans.TryGetValue(c, out var plan) ? plan.Roster : null;
            if (roster is null)
            {
                try
                {
                    if (ScenarioWorld.Locate(c.ScenarioId) is { } world &&
                        !string.IsNullOrWhiteSpace(world.Manifest?.Roster) &&
                        world.PackagePath(world.Manifest.Roster) is { } path && File.Exists(path))
                        roster = ReadRoster(File.ReadAllText(path), Path.GetFileName(path), null);
                }
                catch (IOException) { /* An unavailable roster cannot disprove a custom flag. */ }
                catch (UnauthorizedAccessException) { }
            }
            if (roster is not null)
                foreach (var row in roster)
                    if (row.Flag.Length > 0) pins[row.Tag] = row.Flag;
            return pins;
        }).GetValueOrDefault(tag, "");
    }


    /// <summary>
    /// Read a roster. A header row names the columns; without one the order is the format's. Blank
    /// lines and lines starting with '#' are skipped. Lists inside a cell are separated by ';'.
    /// </summary>
    public static List<RosterRow> ReadRoster(string text, string context, List<string> errors)
    {
        var rows = new List<RosterRow>();
        if (string.IsNullOrEmpty(text)) return rows;
        string[] header = { "tag", "source", "name_key", "color", "capital", "culture", "religion", "name", "merges", "regions", "flag" };
        var lineNumber = 0;
        var headerSeen = false;
        foreach (var raw in text.Split('\n'))
        {
            lineNumber++;
            var line = raw.Trim().TrimStart('﻿');
            if (line.Length == 0 || line[0] == '#') continue;
            var cells = line.Split(',').Select(cell => cell.Trim()).ToArray();
            if (!headerSeen && cells[0].Equals("tag", StringComparison.OrdinalIgnoreCase))
            {
                header = cells.Select(cell => cell.ToLowerInvariant()).ToArray();
                headerSeen = true;
                continue;
            }
            headerSeen = true;
            string RosterCell(string name)
            {
                var at = Array.IndexOf(header, name);
                return at >= 0 && at < cells.Length ? cells[at] : "";
            }
            string[] List(string name) => RosterCell(name).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var tag = RosterCell("tag");
            if (tag.Length == 0)
            {
                errors?.Add($"{context}:{lineNumber}: a row without a tag");
                continue;
            }
            var source = RosterCell("source").ToLowerInvariant();
            if (source.Length == 0) source = ScenarioHistory.BaseFolder;
            rows.Add(new RosterRow(tag, source, RosterCell("name_key"), RosterCell("color"), RosterCell("capital"), RosterCell("culture"), RosterCell("religion"),
                RosterCell("name"), List("merges"), List("regions"), RosterCell("flag"), lineNumber));
        }
        return rows;
    }

    /// <summary>
    /// Read a <c>country_merges</c> table. A CSV needs its header row; the columns are found by name, so
    /// the table the second studio writes reads as it is: <c>rule_type</c> (or <c>kind</c>; <c>tag_merge</c>
    /// when absent), the key (<c>match_key</c>, <c>tag</c> or <c>key</c>), the owner (<c>into</c>, <c>owner</c> or a
    /// column starting <c>owner_</c>, as <c>owner_1986</c>) and the holder (<c>controller</c> or
    /// <c>controller_...</c>). Other columns (priority, notes, sources) are for people. Cells may be quoted.
    /// </summary>
    public static List<MergeRow> ReadMerges(string text, string context, List<string> errors)
    {
        var rows = new List<MergeRow>();
        if (string.IsNullOrEmpty(text)) return rows;
        int kindAt = -1, keyAt = -1, ownerAt = -1, controllerAt = -1;
        var header = false;
        var lineNumber = 0;
        foreach (var raw in text.Split('\n'))
        {
            lineNumber++;
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line[0] == '#') continue;
            var cells = SplitCsv(line);
            if (!header)
            {
                header = true;
                var names = cells.Select(cell => cell.ToLowerInvariant()).ToArray();
                int Find(params string[] candidates)
                {
                    foreach (var candidate in candidates)
                    {
                        var at = candidate.EndsWith('_')
                            ? Array.FindIndex(names, name => name.StartsWith(candidate, StringComparison.Ordinal))
                            : Array.IndexOf(names, candidate);
                        if (at >= 0) return at;
                    }
                    return -1;
                }
                kindAt = Find("rule_type", "kind");
                keyAt = Find("match_key", "tag", "key");
                ownerAt = Find("into", "owner", "owner_");
                controllerAt = Find("controller", "controller_");
                if (keyAt < 0 || ownerAt < 0)
                {
                    errors?.Add($"{context}:{lineNumber}: the header names no key column (match_key, tag) or no owner column (into, owner)");
                    return rows;
                }
                continue;
            }
            string Cell(int at) => at >= 0 && at < cells.Length ? cells[at] : "";
            var kind = Cell(kindAt).ToLowerInvariant();
            if (kind.Length == 0) kind = TagMerge;
            var key = Cell(keyAt);
            var owner = Cell(ownerAt);
            if (kind is not (TagMerge or RegionOverride or ProvinceOverride))
            {
                errors?.Add($"{context}:{lineNumber}: '{kind}' is not a rule ({TagMerge}, {RegionOverride}, {ProvinceOverride})");
                continue;
            }
            if (key.Length == 0 || owner.Length == 0)
            {
                errors?.Add($"{context}:{lineNumber}: a row needs a key and an owner ('{CountryMerges.Nobody}' for nobody)");
                continue;
            }
            rows.Add(new MergeRow(kind, key, owner, Cell(controllerAt), lineNumber));
        }
        return rows;
    }

    /// <summary>
    /// The same table written as JSON, in the format of <c>common/country_merges</c>: <c>{"RUS": {"into": "SOV"}}</c>,
    /// with an optional <c>"controller"</c>, or the short <c>{"RUS": "SOV"}</c>. Country rows only.
    /// </summary>
    public static List<MergeRow> ReadMerges(JsonElement root, string context, List<string> errors)
    {
        var rows = new List<MergeRow>();
        if (root.ValueKind != JsonValueKind.Object)
        {
            errors?.Add($"{context}: country_merges must be an object of tags");
            return rows;
        }
        var line = 0;
        foreach (var entry in root.EnumerateObject())
        {
            line++;
            if (entry.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            string owner = "", controller = "";
            if (entry.Value.ValueKind == JsonValueKind.String) owner = entry.Value.GetString()?.Trim() ?? "";
            else if (entry.Value.ValueKind == JsonValueKind.Object)
            {
                if (entry.Value.TryGetProperty("into", out var into) && into.ValueKind == JsonValueKind.String) owner = into.GetString()?.Trim() ?? "";
                if (entry.Value.TryGetProperty("controller", out var held) && held.ValueKind == JsonValueKind.String) controller = held.GetString()?.Trim() ?? "";
            }
            if (owner.Length == 0)
            {
                errors?.Add($"{context}: {entry.Name} names no owner (\"into\")");
                continue;
            }
            rows.Add(new MergeRow(TagMerge, entry.Name, owner, controller, line));
        }
        return rows;
    }

    /// <summary>The table a manifest names: CSV, or JSON for a <c>.json</c>/<c>.jsonc</c>/<c>.yaml</c> file. Empty when it names none.</summary>
    public static List<MergeRow> ReadMergesFile(ScenarioWorld world, List<string> errors)
    {
        var relative = world?.Manifest?.CountryMerges;
        if (string.IsNullOrWhiteSpace(relative)) return new List<MergeRow>();
        var path = world.PackagePath(relative);
        if (path is null)
        {
            errors?.Add($"country_merges '{relative}' is not in the scenario's package");
            return new List<MergeRow>();
        }
        if (Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase))
            return ReadMerges(File.ReadAllText(path), Path.GetFileName(path), errors);
        try
        {
            using var document = DataDocumentParser.ParseDataDocument(path);
            return ReadMerges(document.RootElement, Path.GetFileName(path), errors);
        }
        catch (Exception exception) when (exception is JsonException or IOException or InvalidDataException)
        {
            errors?.Add($"{Path.GetFileName(path)}: {exception.Message}");
            return new List<MergeRow>();
        }
    }

    /// <summary>One CSV line, with cells in double quotes allowed to hold commas ("" is a quote).</summary>
    internal static string[] SplitCsv(string line)
    {
        var cells = new List<string>();
        var cell = new System.Text.StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (quoted)
            {
                if (ch != '"') cell.Append(ch);
                else if (i + 1 < line.Length && line[i + 1] == '"') { cell.Append('"'); i++; }
                else quoted = false;
            }
            else if (ch == '"') quoted = true;
            else if (ch == ',') { cells.Add(cell.ToString().Trim()); cell.Clear(); }
            else cell.Append(ch);
        }
        cells.Add(cell.ToString().Trim());
        return cells.ToArray();
    }

    /// <summary>
    /// Lay a scenario's countries and regions over the base pass: after the map's corrections, before
    /// any history. Problems are reported to <paramref name="errors"/>, and the world is still built.
    ///
    /// Which countries the world has is the roster's to say (a country of the map it does not list does
    /// not exist), and without a roster every country of the map that the <c>country_merges</c> table does
    /// not hand to another. Nothing counts the map's countries: a world of twenty is built the way one of
    /// two hundred is.
    /// </summary>
    public static void Apply(Campaign campaign, ScenarioWorld world, List<string> errors)
    {
        if (campaign is null || world is null || !world.OwnWorld) return;
        var plan = new Plan { World = world };
        Plans.AddOrUpdate(campaign, plan);

        // The countries of the base pass, by tag.
        var mapNations = new Dictionary<string, Nation>(StringComparer.OrdinalIgnoreCase);
        foreach (var nation in campaign.Nations) mapNations.TryAdd(nation.Tag, nation);

        List<RosterRow> roster = null;
        if (!string.IsNullOrWhiteSpace(world.Manifest?.Roster))
        {
            var path = world.PackagePath(world.Manifest.Roster);
            if (path is null) errors.Add($"roster '{world.Manifest.Roster}' is not in the scenario's package");
            else roster = ReadRoster(File.ReadAllText(path), Path.GetFileName(path), errors);
        }
        if (roster is not null) plan.Roster = roster;
        RosterFlagPins.Remove(campaign);
        var merges = ReadMergesFile(world, errors);

        // Which countries of the map are gone, and whose their ground becomes.
        var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mergedInto = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var regionLists = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var newRows = new List<RosterRow>();
        var listed = roster is null ? null : new HashSet<string>(roster.Select(row => row.Tag), StringComparer.OrdinalIgnoreCase);
        if (roster is not null)
        {
            foreach (var nation in campaign.Nations)
                if (!listed.Contains(nation.Tag)) removed.Add(nation.Tag);
            foreach (var row in roster)
            {
                if (row.Source == "new")
                {
                    if (mapNations.ContainsKey(row.Tag))
                        errors.Add($"roster:{row.Line}: {row.Tag} is a country of the map; write its source as {ScenarioHistory.BaseFolder}");
                    else if (!NewCountries.IsTag(row.Tag))
                        errors.Add($"roster:{row.Line}: '{row.Tag}' cannot name a country (2-8 capital letters or digits)");
                    else if (newRows.Any(other => string.Equals(other.Tag, row.Tag, StringComparison.OrdinalIgnoreCase)))
                        errors.Add($"roster:{row.Line}: {row.Tag} is listed twice");
                    else newRows.Add(row);
                }
                else if (!mapNations.ContainsKey(row.Tag))
                    errors.Add($"roster:{row.Line}: {row.Tag} is not a country of the map (source '{row.Source}'); a country the scenario adds is 'new'");
                foreach (var merged in row.Merges)
                {
                    if (!mapNations.ContainsKey(merged)) errors.Add($"roster:{row.Line}: {row.Tag} merges {merged}, which the map does not have");
                    else if (listed.Contains(merged)) errors.Add($"roster:{row.Line}: {merged} is both listed and merged into {row.Tag}");
                    else if (mergedInto.TryGetValue(merged, out var other) && !string.Equals(other, row.Tag, StringComparison.OrdinalIgnoreCase))
                        errors.Add($"roster:{row.Line}: {merged} is merged into both {other} and {row.Tag}");
                    else mergedInto[merged] = row.Tag;
                }
                foreach (var region in row.Regions) regionLists[region] = row.Tag;
            }
        }

        // The country_merges table: whole countries of the map to their owner, regions and provinces.
        var mergeController = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var regionHolder = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var provinceRows = new System.Text.StringBuilder();
        var mergeContext = Path.GetFileName(world.Manifest?.CountryMerges ?? "country_merges");
        foreach (var row in merges)
        {
            var nobody = string.Equals(row.Owner, CountryMerges.Nobody, StringComparison.OrdinalIgnoreCase);
            var holder = row.Controller.Length > 0 && !string.Equals(row.Controller, row.Owner, StringComparison.OrdinalIgnoreCase) && !nobody
                ? row.Controller : "";
            switch (row.Kind)
            {
                case TagMerge when !mapNations.ContainsKey(row.Key):
                    errors.Add($"{mergeContext}:{row.Line}: {row.Key} is not a country of the map");
                    break;
                case TagMerge when string.Equals(row.Owner, row.Key, StringComparison.OrdinalIgnoreCase):
                    // The country stays itself; a roster that leaves it out contradicts the table.
                    if (listed is not null && !listed.Contains(row.Key))
                        errors.Add($"{mergeContext}:{row.Line}: {row.Key} keeps its ground, and the roster does not list it");
                    if (holder.Length > 0) mergeController[row.Key] = holder;
                    break;
                case TagMerge:
                    if (listed is not null && listed.Contains(row.Key))
                        errors.Add($"{mergeContext}:{row.Line}: {row.Key} is both listed and merged into {row.Owner}");
                    else if (mergedInto.TryGetValue(row.Key, out var other) && !string.Equals(other, row.Owner, StringComparison.OrdinalIgnoreCase))
                        errors.Add($"{mergeContext}:{row.Line}: {row.Key} is merged into both {other} and {row.Owner}");
                    else
                    {
                        mergedInto[row.Key] = nobody ? CountryMerges.Nobody : row.Owner;
                        removed.Add(row.Key);
                        if (holder.Length > 0) mergeController[row.Key] = holder;
                    }
                    break;
                case RegionOverride:
                    regionLists[row.Key] = nobody ? CountryMerges.Nobody : row.Owner;
                    if (holder.Length > 0) regionHolder[row.Key] = holder;
                    break;
                case ProvinceOverride:
                    provinceRows.Append(row.Key).Append(';').Append(nobody ? CountryMerges.Nobody : row.Owner);
                    if (holder.Length > 0) provinceRows.Append(';').Append(holder);
                    provinceRows.Append('\n');
                    break;
            }
        }
        plan.ProvinceRows = provinceRows.ToString();

        // The countries the scenario adds, on map indices no colour of the map uses.
        var created = new List<(Nation Nation, RosterRow Row)>();
        foreach (var row in newRows)
        {
            var mapIndex = SecessionEvents.FreeMapIndex(campaign);
            if (mapIndex <= 0)
            {
                errors.Add($"{row.Tag}: the map has no room for another country");
                continue;
            }
            var nation = campaign.AddNation(new Nation
            {
                Tag = row.Tag,
                Iso = row.Tag,
                Name = row.Name.Length > 0 ? row.Name : row.NameKey.Length > 0 ? row.NameKey : row.Tag,
                Color = StructuredData.IsHexColour(row.Color) ? row.Color : NewCountries.ColourOf(row.Tag),
                MapIndex = mapIndex,
                Government = GovernmentCatalog.Default,
                Ideology = IdeologyCatalog.Default,
                CustomFlag = row.Flag
            });
            created.Add((nation, row));
        }

        // Every country the world will have, by tag: the ones kept and the ones added.
        var present = new Dictionary<string, Nation>(StringComparer.OrdinalIgnoreCase);
        foreach (var nation in campaign.Nations)
            if (!removed.Contains(nation.Tag)) present.TryAdd(nation.Tag, nation);

        // A merge into a country this world does not have is one error, and the ground is nobody's.
        foreach (var (merged, owner) in mergedInto.Where(pair => !string.Equals(pair.Value, CountryMerges.Nobody, StringComparison.OrdinalIgnoreCase) &&
                                                                 !present.ContainsKey(pair.Value)).OrderBy(pair => pair.Key, StringComparer.Ordinal).ToList())
        {
            errors.Add($"{merged} is merged into {owner}, which this world does not have");
            mergedInto[merged] = CountryMerges.Nobody;
        }
        foreach (var (merged, holder) in mergeController.ToList())
        {
            if (present.TryGetValue(holder, out var occupier) && mapNations.TryGetValue(merged, out var ground))
                plan.ControllerByMapIndex[ground.MapIndex] = (ushort)occupier.MapIndex;
            else errors.Add($"{mergeContext}: {merged} is held by {holder}, which this world does not have");
        }
        var regionIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var state in campaign.States) regionIndex.TryAdd(state.Id, state.MapIndex);
        foreach (var (region, holder) in regionHolder)
        {
            if (!present.TryGetValue(holder, out var occupier)) errors.Add($"{mergeContext}: region {region} is held by {holder}, which this world does not have");
            else if (regionIndex.TryGetValue(region, out var index)) plan.RegionController[index] = (ushort)occupier.MapIndex;
        }

        // Regions the roster hands to a country by id ("regions" column). Land that belongs to nobody
        // is written in the scenario's history/states as it is for 2024 ("owner": "none").
        var stated = new Dictionary<string, string>(regionLists, StringComparer.OrdinalIgnoreCase);

        // Each region to its scenario owner. A region of a country that is gone goes where that
        // country was merged, or to nobody.
        var regionsBefore = new Dictionary<int, int>();
        foreach (var state in campaign.States)
            if (state.NationMapIndex > 0) regionsBefore[state.NationMapIndex] = regionsBefore.GetValueOrDefault(state.NationMapIndex) + 1;
        var moved = new Dictionary<(int From, int To), int>();
        var knownRegions = new HashSet<string>(campaign.States.Select(state => state.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var region in stated.Keys.Where(region => !knownRegions.Contains(region)).OrderBy(r => r, StringComparer.Ordinal))
            errors.Add($"roster: no region '{region}' on the map");
        var orphans = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var state in campaign.States)
        {
            string target;
            var named = stated.TryGetValue(state.Id, out var ownerTag);
            if (named) target = ownerTag;
            else if (state.NationId.Length > 0 && mergedInto.TryGetValue(state.NationId, out var into)) target = into;
            else if (state.NationId.Length > 0 && removed.Contains(state.NationId))
            {
                target = CountryMerges.Nobody;
                orphans[state.NationId] = orphans.GetValueOrDefault(state.NationId) + 1;
            }
            else continue;

            Nation owner = null;
            if (!string.Equals(target, CountryMerges.Nobody, StringComparison.OrdinalIgnoreCase) && !present.TryGetValue(target, out owner))
            {
                errors.Add($"region {state.Id}: no country '{target}' in the scenario");
                continue;
            }
            var from = state.NationMapIndex;
            var to = owner?.MapIndex ?? 0;
            if (named) plan.RegionOwner[state.MapIndex] = (ushort)to;
            if (from == to) continue;
            state.NationMapIndex = to;
            state.NationId = owner?.Tag ?? "";
            state.Unclaimed = owner is null;
            if (from > 0 && to > 0) moved[(from, to)] = moved.GetValueOrDefault((from, to)) + 1;
        }
        foreach (var (tag, count) in orphans)
            DiagnosticLogs.Write("simulation", $"SCENARIO_WORLD_UNOWNED {world.Id}: {count} region(s) of {tag}, which the scenario does not have, belong to nobody");

        // A country's figures move with its regions: the share of regions it gave, of its people,
        // its economy, its treasury and its reserves. The scenario's history writes the rest.
        var byIndex = campaign.Nations.GroupBy(n => n.MapIndex).ToDictionary(g => g.Key, g => g.First());
        foreach (var ((from, to), count) in moved.OrderBy(pair => pair.Key.From).ThenBy(pair => pair.Key.To))
        {
            if (!byIndex.TryGetValue(from, out var giver) || !byIndex.TryGetValue(to, out var taker)) continue;
            var share = count / (float)Math.Max(1, regionsBefore.GetValueOrDefault(from));
            var people = (long)(giver.Population * (double)share);
            taker.Population += people;
            taker.Gdp += giver.Gdp * share;
            taker.Treasury += giver.Treasury * share;
            taker.ManpowerReserve += giver.ManpowerReserve * share;
            if (removed.Contains(giver.Tag)) continue;
            giver.Population = Math.Max(0, giver.Population - people);
            giver.Gdp = MathF.Max(0.01f, giver.Gdp * (1f - share));
            giver.Treasury = MathF.Max(0f, giver.Treasury * (1f - share));
            giver.ManpowerReserve = MathF.Max(0f, giver.ManpowerReserve * (1f - share));
        }

        // What a new country is besides its figures: its capital, people and look, from its roster
        // row, and where the row is silent from the country most of its ground came from.
        foreach (var (nation, row) in created)
        {
            var donor = moved.Where(pair => pair.Key.To == nation.MapIndex)
                .OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key.From)
                .Select(pair => byIndex.GetValueOrDefault(pair.Key.From)).FirstOrDefault(n => n is not null);
            nation.Gdp = MathF.Max(0.01f, nation.Gdp);
            if (donor is not null)
            {
                nation.Continent = donor.Continent;
                nation.Region = donor.Region;
                nation.CapitalName = donor.CapitalName;
                nation.CapitalLatitude = donor.CapitalLatitude;
                nation.CapitalLongitude = donor.CapitalLongitude;
            }
            if (row.Capital.Length > 0)
            {
                CapitalCore.Author(nation, row.Capital);
                if (CityCatalog.Find(row.Capital) is null) errors.Add($"roster:{row.Line}: no city '{row.Capital}' in map_data/cities for {row.Tag}'s capital");
            }
            if (row.Culture.Length > 0) DemographyCatalog.Declare(nation.Tag, SplitList(row.Culture));
        }
        foreach (var row in roster ?? new List<RosterRow>())
            if (row.Source != "new" && row.Culture.Length > 0 && present.TryGetValue(row.Tag, out var kept))
                DemographyCatalog.Declare(kept.Tag, SplitList(row.Culture));

        // The countries that are gone, and where their colour on the map now points.
        foreach (var nation in campaign.Nations)
        {
            if (!removed.Contains(nation.Tag)) continue;
            plan.IndexMap[nation.MapIndex] = mergedInto.TryGetValue(nation.Tag, out var into) && present.TryGetValue(into, out var heir)
                ? (ushort)heir.MapIndex : (ushort)0;
        }
        foreach (var (from, to) in CountryMerges.GroundByMapIndex())
            if (to > 0 && plan.IndexMap.TryGetValue(to, out var now)) plan.IndexMap[from] = now;
        if (removed.Count > 0)
            campaign.ReplaceNations(campaign.Nations.Where(nation => !removed.Contains(nation.Tag)).ToList());
        else campaign.InvalidateStateIndex();

        DiagnosticLogs.Write("simulation", $"SCENARIO_WORLD {world.Id}: {campaign.Nations.Count} countries ({created.Count} new, {removed.Count} gone), " +
                                           $"{plan.RegionOwner.Count} region owner(s) written");
    }

    /// <summary>
    /// What a roster row says a country is called, painted and governed from, over the game's own
    /// common/countries (which the generator reads after the countries exist): West Germany is
    /// DEU under another name with its capital at Bonn.
    /// </summary>
    public static void ApplyRosterLooks(Campaign campaign, List<string> errors = null)
    {
        if (campaign is null || !campaign.OwnWorld || !Plans.TryGetValue(campaign, out var plan)) return;
        foreach (var row in plan.Roster)
        {
            if (campaign.NationByTag(row.Tag) is not { } nation) continue;
            if (row.Name.Length > 0) nation.Name = row.Name;
            if (StructuredData.IsHexColour(row.Color)) nation.Color = row.Color;
            else if (row.Color.Length > 0) errors?.Add($"roster:{row.Line}: '{row.Color}' is not a colour (#rrggbb)");
            // The first pass has already placed a new capital. The scenario may then
            // name that same site differently (e.g. a mobile court at a map anchor).
            // A different city or a legacy roster still takes the roster's location.
            if (row.Capital.Length > 0 && !(row.Source == "new" &&
                string.Equals(nation.CapitalCityId, row.Capital, StringComparison.OrdinalIgnoreCase) &&
                CapitalCore.OwnName(nation) is not null))
                CapitalCore.Author(nation, row.Capital);
            if (row.Flag.Length > 0) nation.CustomFlag = row.Flag;
        }
    }

    private static List<string> SplitList(string value) =>
        value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>
    /// Say again whose state every country is, after the catalogue of peoples was read afresh.
    ///
    /// <see cref="DemographyCatalog.ResetCatalog"/> (ModLoader.ApplyCampaignData) knows only the
    /// base world's history/countries, so whatever the campaign declared while it was built - a
    /// scenario's roster and its own history, the countries it founded, its factions and movements -
    /// was forgotten, and the catalogue answered with the tag: 1986's Soviet Union was a state of the
    /// people "sov", East Germany of "ddr" (9 December 2026). Idempotent: Declare replaces.
    /// </summary>
    public static void ReapplyDemography(Campaign campaign)
    {
        if (campaign is null) return;
        if (campaign.OwnWorld)
        {
            var roster = Plans.TryGetValue(campaign, out var plan) ? plan.Roster : null;
            if (roster is null && ScenarioWorld.Locate(campaign.ScenarioId) is { } world &&
                !string.IsNullOrWhiteSpace(world.Manifest?.Roster) &&
                world.PackagePath(world.Manifest.Roster) is { } rosterPath && File.Exists(rosterPath))
                roster = ReadRoster(File.ReadAllText(rosterPath), Path.GetFileName(rosterPath), null);
            foreach (var row in roster ?? new List<RosterRow>())
                if (row.Culture.Length > 0 && campaign.NationByTag(row.Tag) is { } nation)
                    DemographyCatalog.Declare(nation.Tag, SplitList(row.Culture));
        }
        HistoryDataLoader.RedeclarePrimaryCultures(campaign);
        campaign.DeclareFoundedPeoples();

        foreach (var nation in campaign.Nations)
        {
            if (string.IsNullOrWhiteSpace(nation.Tag) || DemographyCatalog.PrimaryCultures(nation.Tag).Count > 0)
                continue;
            if (!string.IsNullOrEmpty(nation.DeclaredCulture) && DemographyCatalog.Culture(nation.DeclaredCulture) is not null)
                DemographyCatalog.Declare(nation.Tag, new[] { nation.DeclaredCulture });
            else if (Factions.Of(nation) is { Peoples.Count: > 0 } faction)
                DemographyCatalog.Declare(nation.Tag, faction.Peoples);
            else if (nation.Movement is not null && Movements.BaseDefinitionOf(nation) is { Peoples.Count: > 0 } movement)
                DemographyCatalog.Declare(nation.Tag, movement.Peoples);
        }
    }

    /// <summary>
    /// The scenario's map, laid on a freshly built province map: every province of a region the
    /// scenario gave an owner goes to it, the ground of a country that is gone goes where it was
    /// merged (or to nobody), and the scenario's own province rows go last. After the base world's
    /// province table, before the region list is reconciled with the ground. Returns the provinces it moved.
    /// </summary>
    public static int LayOnGround(Campaign campaign, ProvinceTopology topology, ushort[] controllers, List<string> errors = null)
    {
        if (campaign is null || topology is null || !campaign.OwnWorld || !Plans.TryGetValue(campaign, out var plan)) return 0;
        var present = new HashSet<int>(campaign.Nations.Select(nation => nation.MapIndex));
        var laid = 0;
        for (var province = 1; province <= topology.ProvinceCount; province++)
        {
            if (topology.IsWater(province)) continue;
            var owner = topology.ProvinceToNation[province];
            var region = topology.ProvinceToState[province];
            var byRegion = plan.RegionOwner.TryGetValue(region, out var regionOwner);
            var target = byRegion ? regionOwner : plan.IndexMap.TryGetValue(owner, out var mapped) ? mapped : owner;
            if (target != 0 && !present.Contains(target)) target = 0;
            if (target != owner) laid++;
            topology.ProvinceToNation[province] = target;
            if (controllers is null || province >= controllers.Length) continue;
            var controller = controllers[province];
            if (byRegion || target == 0) controller = target;
            else if (plan.IndexMap.TryGetValue(controller, out var held)) controller = held;
            // The country_merges table's holders: ground owned by one and held by another on the first morning.
            if (target != 0 && byRegion && plan.RegionController.TryGetValue(region, out var regionHolder)) controller = regionHolder;
            else if (target != 0 && !byRegion && plan.ControllerByMapIndex.TryGetValue(owner, out var occupier)) controller = occupier;
            if (controller != 0 && !present.Contains(controller)) controller = target;
            controllers[province] = controller == 0 ? target : controller;
        }
        laid += LayRows(campaign, topology, controllers, plan.World, errors);
        return laid;
    }

    /// <summary>The scenario's own province rows: its <c>ownership</c> file, or every table in its history/provinces folder.</summary>
    private static int LayRows(Campaign campaign, ProvinceTopology topology, ushort[] controllers, ScenarioWorld world, List<string> errors)
    {
        // Rows target the actual raster. Saved campaigns may be converting between packs.
        var active = MapCatalog.ActiveMapId;
        var laid = 0;
        foreach (var table in BorderTables(campaign, world, active, errors))
            laid += ProvinceOwnership.ApplyRows(campaign, topology, controllers, table.Value, table.Key, errors,
                table.Standard ? MapCatalog.StandardId : null, active);
        return laid;
    }

    private static IEnumerable<ScenarioHistorySource.ProvinceTable> BorderTables(Campaign campaign,
        ScenarioWorld world, string active, List<string> errors)
    {
        if (Plans.TryGetValue(campaign, out var plan) && plan.ProvinceRows.Length > 0)
            yield return new(world.Manifest?.CountryMerges ?? "country_merges", plan.ProvinceRows, true);

        // An explicit ownership table selects the standard layer. The active
        // map's own numbers always come last, including on historical maps.
        var ownership = world.Manifest?.Ownership;
        var label = $"history/provinces/{world.HistoryFolder}";
        if (!string.IsNullOrWhiteSpace(ownership))
        {
            var path = world.PackagePath(ownership);
            if (path is null) errors?.Add($"ownership '{ownership}' is not in the scenario's package");
            else yield return new(ownership, File.ReadAllText(path), true);
        }
        else
            foreach (var table in ProvinceDirectory(world, label, true)) yield return table;
        foreach (var layer in OpeningMap.Layers(active))
            foreach (var table in ProvinceDirectory(world, $"{label}/{layer}", false)) yield return table;

        if (world.Manifest?.WorkshopFiles is not { } workshop) yield break;
        foreach (var table in workshop.Borders(active))
        {
            ContentWorkbench.RejectLinks(table.Value);
            yield return table with { Value = File.ReadAllText(table.Value) };
        }
    }

    private static IEnumerable<ScenarioHistorySource.ProvinceTable> ProvinceDirectory(ScenarioWorld world, string label, bool standard)
    {
        if (world.PackageRoot.Length == 0) yield break;
        var folder = Path.Combine(world.PackageRoot, label);
        if (!Directory.Exists(folder)) yield break;
        foreach (var file in Directory.EnumerateFiles(folder, "*.csv").Order(StringComparer.OrdinalIgnoreCase))
        {
            ContentWorkbench.RejectLinks(file);
            yield return new($"{label}/{Path.GetFileName(file)}", File.ReadAllText(file), standard);
        }
    }

    /// <summary>
    /// What each country holds on the first morning, kept as the scenario's own territories: what
    /// a restoration or a peaceful union reads where 2024 reads its province table.
    /// </summary>
    public static void RememberTerritories(Campaign campaign, ProvinceTopology topology)
    {
        if (campaign is null || topology is null || !campaign.OwnWorld || !Plans.TryGetValue(campaign, out _)) return;
        if (campaign.ScenarioTerritories.Count > 0) return;
        var provinces = new Dictionary<int, List<int>>();
        for (var province = 1; province <= topology.ProvinceCount; province++)
        {
            var owner = topology.ProvinceToNation[province];
            if (owner == 0 || topology.IsWater(province)) continue;
            if (!provinces.TryGetValue(owner, out var list)) provinces[owner] = list = new List<int>();
            list.Add(province);
        }
        foreach (var nation in campaign.Nations)
            if (provinces.TryGetValue(nation.MapIndex, out var list))
                campaign.ScenarioTerritories[nation.Tag] = list.ToArray();
    }

    internal static ScenarioWorld PopulationOpening(Campaign campaign) =>
        Plans.TryGetValue(campaign, out var plan) && !plan.PopulationOverlay ? plan.World : null;

    internal static void PreferPackagePopulation(Campaign campaign)
    {
        if (Plans.TryGetValue(campaign, out var plan)) plan.PopulationOverlay = true;
    }

    /// <summary>Whether a campaign is an own world whose map has still to be laid (a new world, before its first attach).</summary>
    public static bool HasPlan(Campaign campaign) => campaign is not null && Plans.TryGetValue(campaign, out _);
}
