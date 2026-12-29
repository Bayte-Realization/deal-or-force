using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Modding;

/// <summary>Two or more enabled mods carrying the same data file; the last one in the order wins it.</summary>
public sealed record ModFileConflict(string File, IReadOnlyList<string> Mods);

/// <summary>What an imported mod file turned out to be.</summary>
public sealed record ModImportResult(string Id, string Name, string Folder, bool Replaced)
{
    public bool RequiresApproval { get; init; }
    public bool Selected { get; init; }
}

/// <summary>
/// The mod manager's work that needs no engine: a mod as one file (<c>.dofmod</c>, a zip with the
/// manifest at its root), the player's order, which game versions a mod says it fits, and which
/// data files two mods both change. Shared by the game, the launcher and the tests, so all three
/// read a mod the same way.
/// </summary>
public static class ModPackageTools
{
    public const string Extension = ".dofmod";
    private const string ManifestName = "manifest.json";
    private const long MaxUnpackedBytes = 2L * 1024 * 1024 * 1024;
    private const int MaxEntries = 50_000;
    private static readonly string[] DataExtensions = { ".json", ".yaml", ".yml" };

    /// <summary>
    /// Packs a mod folder into <paramref name="destinationFolder"/> as <c>id-version.dofmod</c> and returns its path.
    /// The archive holds the folder's contents, manifest at the root; dot-files, editor backups and build
    /// leftovers stay behind (see <see cref="IsBuildLeftover"/>).
    /// </summary>
    public static string Export(string modFolder, string destinationFolder)
    {
        var manifest = ReadManifest(DescriptorPath(modFolder));
        var paths = new PackagePaths(ScenarioDescriptors(modFolder));
        Directory.CreateDirectory(destinationFolder);
        var name = SafeFileName(manifest.Id) + "-" + SafeFileName(manifest.Version) + Extension;
        var target = Path.Combine(destinationFolder, name);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var archive = ZipFile.Open(temporary, ZipArchiveMode.Create))
                foreach (var file in Directory.EnumerateFiles(modFolder, "*", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(modFolder, file).Replace('\\', '/');
                    if (relative.Split('/').Any(part => part.StartsWith('.')) || relative.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) continue;
                    if (IsBuildLeftover(relative, manifest)) continue;
                    archive.CreateEntryFromFile(file, paths.PortableName(relative), CompressionLevel.Optimal);
                }
            File.Move(temporary, target, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return target;
    }

    /// <summary>
    /// Unpacks a <c>.dofmod</c> (or a zip of a mod, manifest at the root or inside one top folder) into
    /// <paramref name="modsRoot"/>/&lt;id&gt;. A mod already there is replaced only when <paramref name="replace"/>
    /// is set, and then the old folder is kept beside it until the new one is in place. Nothing is written
    /// outside the new folder, whatever the archive's paths say.
    /// </summary>
    public static ModImportResult Import(string archivePath, string modsRoot, bool replace)
    {
        using var stream = File.OpenRead(archivePath);
        return Import(stream, modsRoot, replace);
    }

    public static ModImportResult Import(Stream archiveStream, string modsRoot, bool replace) =>
        Import(archiveStream, modsRoot, replace, null);

    // With a profile, commit the incoming files and the player's switch together.
    // Installing or updating executable content is never consent to run it.
    internal static ModImportResult Import(Stream archiveStream, string modsRoot, bool replace, string profilePath)
    {
        using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read);
        var files = PackageFiles(archive).ToList();
        if (files.Count == 0) throw new InvalidDataException("The file is empty: it holds no mod.");
        if (files.Count > MaxEntries) throw new InvalidDataException($"The file holds more than {MaxEntries} files.");
        if (files.Sum(e => e.Length) > MaxUnpackedBytes) throw new InvalidDataException("The mod would take more than 2 GB unpacked.");

        var manifestEntry = PackageDescriptor(files, out var prefix) ??
            throw new InvalidDataException("There is no manifest.json at the top of the file, so it is not a mod.");
        ManifestHead manifest;
        using (var reader = new StreamReader(manifestEntry.Open()))
            manifest = ParseManifest(reader.ReadToEnd());
        if (!IsSafeId(manifest.Id)) throw new InvalidDataException($"The mod's id \"{manifest.Id}\" cannot be a folder name.");

        Directory.CreateDirectory(modsRoot);
        var root = Path.GetFullPath(modsRoot);
        var target = Path.GetFullPath(Path.Combine(root, manifest.Id));
        if (!target.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The mod's id points outside the mods folder.");
        var exists = Directory.Exists(target);
        if (exists && !replace) throw new IOException($"A mod \"{manifest.Id}\" is already installed.");

        var staging = Path.Combine(root, "." + manifest.Id + "." + Guid.NewGuid().ToString("N"));
        var previous = staging + ".old";
        var selected = false;
        try
        {
            Unpack(files, prefix, staging);
            ContentSelection selection = null;
            if (profilePath is not null)
            {
                selection = ContentSelection.Load(profilePath);
                selected = SelectOnImport(selection, manifest, exists ? target : null);
                selection.Mods[manifest.Id] = selected;
            }
            if (exists) Directory.Move(target, previous);
            Directory.Move(staging, target);
            try { selection?.Save(profilePath); }
            catch
            {
                Directory.Move(target, staging);
                throw;
            }
            if (exists) Directory.Delete(previous, true);
        }
        catch
        {
            if (exists && !Directory.Exists(target) && Directory.Exists(previous)) Directory.Move(previous, target);
            throw;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }
        return new ModImportResult(manifest.Id, string.IsNullOrWhiteSpace(manifest.Name) ? manifest.Id : manifest.Name, target, exists)
        {
            RequiresApproval = manifest.DeclaresCode, Selected = selected
        };
    }

    private static void Unpack(IEnumerable<ZipArchiveEntry> files, string prefix, string staging)
    {
        var paths = new PackagePaths(files.Select(entry => Normalise(entry.FullName))
            .Where(name => name.StartsWith(prefix, StringComparison.Ordinal)).Select(name => name[prefix.Length..]));
        Directory.CreateDirectory(staging);
        var stagingRoot = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
        foreach (var entry in files)
        {
            var name = Normalise(entry.FullName);
            if (!name.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var relative = paths.PortableName(name[prefix.Length..]);
            if (relative.Length == 0) continue;
            var destination = Path.GetFullPath(Path.Combine(staging, relative));
            if (!destination.StartsWith(stagingRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"The file \"{entry.FullName}\" points outside the mod's folder.");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, false);
        }
    }

    private static bool SelectOnImport(ContentSelection profile, ManifestHead manifest, string previousRoot)
    {
        if (manifest.DeclaresCode) return false;
        if (profile.Mods.TryGetValue(manifest.Id, out var selected)) return selected;
        if (previousRoot is null) return manifest.Enabled;
        var path = DescriptorPath(previousRoot);
        if (!File.Exists(path)) return false;
        var prior = ReadManifest(path);
        return prior.Enabled && !prior.DeclaresCode;
    }

    /// <summary>The id a <c>.dofmod</c> would install as, without unpacking it.</summary>
    public static string PeekId(Stream archiveStream)
    {
        using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read, true);
        var entry = PackageDescriptor(PackageFiles(archive), out _);
        if (entry is null) return "";
        using var reader = new StreamReader(entry.Open());
        return ParseManifest(reader.ReadToEnd()).Id;
    }

    /// <summary>
    /// Whether a mod made for <paramref name="supported"/> says it fits <paramref name="gameVersion"/>:
    /// <c>*</c> or empty fits all, <c>0.9.*</c> every 0.9, <c>0.9.3.3</c> that one; several may be listed with commas.
    /// </summary>
    public static bool Fits(string supported, string gameVersion)
    {
        if (string.IsNullOrWhiteSpace(supported)) return true;
        foreach (var raw in supported.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw == "*") return true;
            var pattern = raw.TrimStart('v', 'V');
            if (pattern.EndsWith(".*", StringComparison.Ordinal))
            {
                var stem = pattern[..^2];
                if (gameVersion == stem || gameVersion.StartsWith(stem + ".", StringComparison.Ordinal)) return true;
            }
            else if (gameVersion == pattern || gameVersion.StartsWith(pattern + ".", StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>
    /// The order with <paramref name="id"/> moved by <paramref name="delta"/> places. <paramref name="current"/> is the
    /// order the player sees now (every installed mod), so the saved order names them all afterwards.
    /// </summary>
    public static List<string> Move(IReadOnlyList<string> current, string id, int delta)
    {
        var order = current.ToList();
        var index = order.FindIndex(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return order;
        var to = Math.Clamp(index + delta, 0, order.Count - 1);
        if (to == index) return order;
        order.RemoveAt(index);
        order.Insert(to, current[index]);
        return order;
    }

    // Missing folders and rejected manifests are absent from the visible list.
    // Retain their slots so repairing one does not silently change its priority.
    internal static List<string> MoveVisible(IReadOnlyList<string> stored, IReadOnlyList<string> visible, string id, int delta)
    {
        var reordered = Move(visible, id, delta);
        var installed = visible.ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < stored.Count; index++)
            if (!installed.Contains(stored[index]))
                reordered.Insert(Math.Min(index, reordered.Count), stored[index]);
        return reordered;
    }

    /// <summary>
    /// Data files two or more of the given mods carry, in load order. Where they set the same keys the later
    /// one wins and the other's change is lost without a word; artwork and sound stay inside each mod's folder.
    /// </summary>
    public static List<ModFileConflict> Conflicts(IEnumerable<(string Id, string Folder)> loadOrder)
    {
        var owners = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, folder) in loadOrder)
        {
            if (!Directory.Exists(folder)) continue;
            List<string> files;
            try { files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToList(); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            foreach (var file in files)
            {
                if (Array.IndexOf(DataExtensions, Path.GetExtension(file).ToLowerInvariant()) < 0) continue;
                var relative = Path.GetRelativePath(folder, file).Replace('\\', '/');
                if (!relative.Contains('/')) continue;
                if (!owners.TryGetValue(relative, out var list)) owners[relative] = list = new List<string>();
                if (!list.Contains(id, StringComparer.OrdinalIgnoreCase)) list.Add(id);
            }
        }
        return owners.Where(o => o.Value.Count > 1).OrderBy(o => o.Key, StringComparer.OrdinalIgnoreCase)
            .Select(o => new ModFileConflict(o.Key, o.Value)).ToList();
    }

    public static bool IsSafeId(string id) =>
        !string.IsNullOrWhiteSpace(id) && id.Length <= 64 && id[0] != '.' &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.') && !id.Contains("..", StringComparison.Ordinal);

    /// <summary>The three things a mod file needs to be installed; the loader reads the rest.</summary>
    private sealed class ManifestHead
    {
        [System.Text.Json.Serialization.JsonPropertyName("id")] public string Id { get; set; } = "";
        [System.Text.Json.Serialization.JsonPropertyName("name")] public string Name { get; set; } = "";
        [System.Text.Json.Serialization.JsonPropertyName("version")] public string Version { get; set; } = "1.0.0";
        [System.Text.Json.Serialization.JsonPropertyName("corecode_assembly")] public string CorecodeAssembly { get; set; } = "";
        [System.Text.Json.Serialization.JsonPropertyName("csharp_assembly")] public string CsharpAssembly { get; set; } = "";
        [System.Text.Json.Serialization.JsonPropertyName("worker_executable")] public string WorkerExecutable { get; set; } = "";
        [System.Text.Json.Serialization.JsonPropertyName("worker_script")] public string WorkerScript { get; set; } = "";
        [System.Text.Json.Serialization.JsonPropertyName("gdscript_entry")] public string GdscriptEntry { get; set; } = "";
        [System.Text.Json.Serialization.JsonPropertyName("engine_script_entry")] public string EngineScriptEntry { get; set; } = "";
        [System.Text.Json.Serialization.JsonPropertyName("wasm")] public string Wasm { get; set; } = "";
        [System.Text.Json.Serialization.JsonPropertyName("wasm_entry")] public string WasmEntry { get; set; } = "";
        [System.Text.Json.Serialization.JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
        public bool DeclaresCode => new[] { CorecodeAssembly, CsharpAssembly, WorkerExecutable, WorkerScript,
            GdscriptEntry, EngineScriptEntry, Wasm, WasmEntry }.Any(entry => !string.IsNullOrWhiteSpace(entry));
    }

    // The game's own assemblies. A mod that carries a copy is carrying a second game: the loader never
    // uses it, and the file only makes the mod tens of megabytes heavier.
    private static readonly HashSet<string> HostFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "DealOrForce.dll", "DealOrForce.pdb", "DealOrForce.xml", "DealOrForce.Rules.dll", "DealOrForce.Rules.pdb",
        "GodotSharp.dll", "GodotSharp.pdb", "GodotSharp.xml", "GodotSharpEditor.dll"
    };

    /// <summary>
    /// What a build leaves inside <c>corecode/</c> that a player does not need: <c>obj/</c>, a Rust
    /// <c>target/</c> folder (gigabytes of intermediate files) except the worker the manifest names, and
    /// copies of the game's own assemblies. The mod's own DLL, its dependencies and its sources stay.
    /// </summary>
    private static bool IsBuildLeftover(string relative, ManifestHead manifest)
    {
        var parts = relative.Split('/');
        if (parts.Length < 2 || !parts[0].Equals("corecode", StringComparison.OrdinalIgnoreCase)) return false;
        static string Clean(string path) => (path ?? "").Replace('\\', '/').TrimStart('/');
        if (relative.Equals(Clean(manifest.CorecodeAssembly), StringComparison.OrdinalIgnoreCase) ||
            relative.Equals(Clean(manifest.CsharpAssembly), StringComparison.OrdinalIgnoreCase) ||
            relative.Equals(Clean(manifest.WorkerExecutable), StringComparison.OrdinalIgnoreCase)) return false;
        if (parts.Any(part => part.Equals("obj", StringComparison.OrdinalIgnoreCase) || part.Equals("target", StringComparison.OrdinalIgnoreCase))) return true;
        return HostFiles.Contains(parts[^1]);
    }

    // Inspect only the two directory levels used by the scenario chooser.
    private static IEnumerable<string> ScenarioDescriptors(string root)
    {
        var options = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = false };
        return Directory.EnumerateDirectories(root, "scenarios", options)
            .SelectMany(folder => Directory.EnumerateDirectories(folder))
            .SelectMany(folder => Directory.EnumerateFiles(folder, "scenario.json", options))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'));
    }

    // Only the fixed directory names belong to the game. Keep IDs, layer names
    // and author-supplied filenames intact, including unrelated assets and mods.
    private sealed class PackagePaths
    {
        private static readonly HashSet<string> HistoryGroups = new(StringComparer.OrdinalIgnoreCase)
        {
            "diplomacy", "conflicts", "factions", "provinces", "countries", "states", "units",
            "capitals", "deterrence", "deposits", "dynasties"
        };
        private readonly HashSet<string> _scenarios = new(StringComparer.Ordinal);
        private readonly HashSet<string> _written = new(StringComparer.Ordinal);

        internal PackagePaths(IEnumerable<string> entries)
        {
            foreach (var name in entries)
            {
                if (!name.StartsWith("scenarios/", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.Split('/', 4) is [_, var id, var file] && file.Equals("scenario.json", StringComparison.OrdinalIgnoreCase))
                    _scenarios.Add(id);
            }
        }

        internal string PortableName(string relative)
        {
            if (IsDescriptor(relative)) return ManifestName;
            if (_scenarios.Count == 0) return relative;
            var target = ScenarioPath(relative);
            if (target is null) return relative;
            if (!_written.Add(target)) throw new InvalidDataException($"The mod defines {target} more than once.");
            return target;
        }

        private string ScenarioPath(string relative)
        {
            if (relative.StartsWith("history/", StringComparison.OrdinalIgnoreCase)) return HistoryPath(relative);
            if (relative.StartsWith("localization/", StringComparison.OrdinalIgnoreCase)) return CaptionPath(relative);
            if (!relative.StartsWith("scenarios/", StringComparison.OrdinalIgnoreCase)) return null;
            if (relative.Split('/', 3) is not [_, var id, var file] || !_scenarios.Contains(id)) return null;
            if (file.Equals("scenario.json", StringComparison.OrdinalIgnoreCase)) file = "scenario.json";
            return $"scenarios/{id}/{file}";
        }

        private string CaptionPath(string relative)
        {
            const string prefix = "scenario_";
            const string suffix = ".json";
            if (relative.Split('/', 3) is not [_, var language, var file]) return null;
            var canonical = language.ToLowerInvariant();
            if (canonical is not ("english" or "russian")) return null;
            if (!file.StartsWith(prefix, StringComparison.Ordinal) || !file.EndsWith(suffix, StringComparison.Ordinal)) return null;
            return _scenarios.Contains(file[prefix.Length..^suffix.Length]) ? $"localization/{canonical}/{file}" : null;
        }

        private string HistoryPath(string relative)
        {
            if (relative.Split('/', 4) is not [_, var group, var id, var file]) return null;
            if (!_scenarios.Contains(id) || !HistoryGroups.TryGetValue(group, out var canonical)) return null;
            return $"history/{canonical}/{id}/{file}";
        }
    }

    // A Windows workspace can already contain Manifest.JSON. The fixed descriptor
    // name must travel as manifest.json even when the recipient distinguishes case.
    private static bool IsDescriptor(string name) =>
        string.Equals(name, ManifestName, StringComparison.OrdinalIgnoreCase);

    private static T OneDescriptor<T>(IEnumerable<T> choices) where T : class
    {
        var matches = choices.Take(2).ToArray();
        if (matches.Length > 1) throw new InvalidDataException("The mod has more than one manifest.json.");
        return matches.FirstOrDefault();
    }

    private static string DescriptorPath(string root)
    {
        var path = Path.Combine(root, ManifestName);
        if (!Directory.Exists(root)) return path;
        return OneDescriptor(Directory.EnumerateFiles(root).Where(file => IsDescriptor(Path.GetFileName(file)))) ?? path;
    }

    private static IEnumerable<ZipArchiveEntry> PackageFiles(ZipArchive archive) =>
        archive.Entries.Where(e => e.FullName.Length > 0 && !e.FullName.EndsWith('/'));

    private static ZipArchiveEntry PackageDescriptor(IEnumerable<ZipArchiveEntry> files, out string prefix)
    {
        prefix = "";
        var root = OneDescriptor(files.Where(entry => IsDescriptor(Normalise(entry.FullName))));
        if (root is not null) return root;

        // A zip of one enclosing directory. Its name is part of the author's paths.
        var tops = files.Select(entry => Normalise(entry.FullName).Split('/')[0]).Distinct(StringComparer.Ordinal).Take(2).ToArray();
        if (tops.Length != 1) return null;
        prefix = tops[0] + "/";
        var name = prefix + ManifestName;
        return OneDescriptor(files.Where(entry => string.Equals(Normalise(entry.FullName), name, StringComparison.OrdinalIgnoreCase)));
    }

    private static ManifestHead ReadManifest(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("The mod folder has no manifest.json.", path);
        return ParseManifest(File.ReadAllText(path));
    }

    private static ManifestHead ParseManifest(string json)
    {
        var manifest = JsonSerializer.Deserialize<ManifestHead>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true, AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip
        }) ?? throw new InvalidDataException("The manifest is empty.");
        if (string.IsNullOrWhiteSpace(manifest.Id)) throw new InvalidDataException("The manifest names no id.");
        return manifest;
    }

    private static string Normalise(string path) => path.Replace('\\', '/').TrimStart('/');

    private static string SafeFileName(string text)
    {
        var clean = new string((text ?? "").Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' ? c : '_').ToArray()).Trim('.');
        return clean.Length == 0 ? "mod" : clean;
    }
}
