using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using DealOrForce.Modding.Wasm;
using DealOrForce.Simulation;

namespace DealOrForce.Modding;

/// <summary>
/// <c>manifest.json</c> at the root of one package. Data mods usually set only id, name, and enabled.
/// Code is optional and mutually independent: <c>gdscript_entry</c>, <c>engine_script_entry</c> (Luau),
/// <c>corecode_assembly</c> or the older <c>csharp_assembly</c> (C# or F#), and <c>worker_executable</c>.
/// A WebAssembly package uses <c>wasm</c> alone. Its code requires an explicit selection.
/// Folders whose names start with <c>_</c> are templates and are never discovered.
/// A data overlay does not need any of the code fields. Naming a code file does not make the package a sandbox.
/// </summary>
public sealed class ModManifest
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "1.0.0";
    [JsonPropertyName("supported_game_version")] public string SupportedGameVersion { get; set; } = "*";
    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
    [JsonPropertyName("load_order")] public int LoadOrder { get; set; }
    [JsonPropertyName("dependencies")] public List<string> Dependencies { get; set; } = new();
    [JsonPropertyName("frontend_actions")] public List<ModFrontendActionDeclaration> FrontendActions { get; set; } = new();
    [JsonPropertyName("panels")] public List<ModPanelDeclaration> Panels { get; set; } = new();
    [JsonPropertyName("gdscript_entry")] public string GdscriptEntry { get; set; } = "";
    [JsonPropertyName("engine_script_entry")] public string EngineScriptEntry { get; set; } = "";
    [JsonPropertyName("csharp_assembly")] public string CsharpAssembly { get; set; } = "";
    [JsonPropertyName("corecode_assembly")] public string CorecodeAssembly { get; set; } = "";
    [JsonPropertyName("worker_executable")] public string WorkerExecutable { get; set; } = "";
    [JsonPropertyName("worker_script")] public string WorkerScript { get; set; } = "";
    [JsonPropertyName("worker_timeout_ms")] public int WorkerTimeoutMs { get; set; } = 500;
    [JsonPropertyName("worker_interval_days")] public int WorkerIntervalDays { get; set; } = 7;
    [JsonPropertyName("wasm")] public string Wasm { get; set; } = "";
    [JsonPropertyName("wasm_entry")] public string WasmEntry { get; set; } = "";
    [JsonPropertyName("wasm_fuel_limit")] public long WasmFuelLimit { get; set; } = WasmLimitsConfig.DefaultFuelPerCall;
    [JsonPropertyName("wasm_memory_pages")] public int WasmMemoryPages { get; set; } = WasmLimitsConfig.DefaultMaxMemoryPages;
    [JsonPropertyName("wasm_interval_days")] public int WasmIntervalDays { get; set; } = 1;
    [JsonIgnore] public bool DeclaresWasm => !string.IsNullOrWhiteSpace(Wasm) || !string.IsNullOrWhiteSpace(WasmEntry);
    [JsonPropertyName("total_conversion")] public bool TotalConversion { get; set; }
    [JsonPropertyName("replace_paths")] public List<string> ReplacePaths { get; set; } = new();
    [JsonPropertyName("exclude_paths")] public List<string> ExcludePaths { get; set; } = new();
    [JsonPropertyName("scenario_id")] public string ScenarioId { get; set; } = "";
    [JsonPropertyName("era_name")] public string EraName { get; set; } = "";
    [JsonPropertyName("theme")] public string Theme { get; set; } = "";
    [JsonPropertyName("music_playlist")] public string MusicPlaylist { get; set; } = "";
    [JsonPropertyName("calendar")] public CalendarProfile Calendar { get; set; }
    [JsonPropertyName("disabled_features")] public List<string> DisabledFeatures { get; set; } = new();
    [JsonPropertyName("era_features")] public Dictionary<string, string> EraFeatures { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class ModPackage
{
    public ModManifest Manifest { get; init; }
    public string PhysicalRoot { get; init; } = "";
    public string VirtualRoot { get; init; } = "";

    /// <summary>Whether this package came from `dlc/` rather than from a mod folder.</summary>
    public bool IsContentPack { get; init; }

    public List<string> Errors { get; } = new();
    internal int DiscoveryErrors { get; set; }
    internal ModLoadProblem? FirstProblem { get; set; }
}

internal enum ManifestProblem { MissingId, MixedCode, InvalidJson, Unreadable }
internal readonly record struct RejectedManifest(string Folder, ManifestProblem Problem, long Line);

public sealed partial class ModLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    /// <summary>
    /// Find packages on disk and decide which are enabled. Does not read common/ and does not touch a campaign.
    /// user://mods with the same id replaces the copy that shipped beside the game. <c>_</c> folders are skipped.
    /// </summary>
    public void Discover() => Discover(null, null, true);

    // Settings show the proposed order without changing map roots, activating
    // code, discovering account entitlements or printing host paths to the log.
    internal static ModLoader Preview(ContentSelection selection, IEnumerable<string> roots = null)
    {
        var preview = new ModLoader { _preview = true };
        preview.Discover(roots, selection, includeDlc: false);
        return preview;
    }

    /// <summary>
    /// Find packages under explicit root directories (when supplied) or the standard game/user mod folders.
    /// Keeps manifest parsing, load-order sorting, dependency resolution and virtual roots identical
    /// across the live game and headless test harnesses.
    /// </summary>
    public void Discover(IEnumerable<string> modRoots, ContentSelection selection = null, bool includeDlc = false)
    {
        ClearDiscovery();
        var candidates = new Dictionary<string, ModPackage>(StringComparer.OrdinalIgnoreCase);
        if (modRoots is null) DiscoverInstalledRoots(candidates);
        else
        {
            foreach (var root in modRoots)
                DiscoverRoot(new(root, "res://mods"), candidates);
        }

        var enabledIds = ResolveEnabledMods(candidates.Values, selection ?? ModPlatform.ReadSelection());
        if (includeDlc) IncludeContentPacks();
        _packages.AddRange(enabledIds.Select(id => candidates[id]));
        if (!_preview) MapCatalog.SetModRoots(_packages.Select(p => p.PhysicalRoot));
        RegisterDeclarations();
        Write($"Discovery complete: {ContentPackCount} content pack(s), {EnabledCount} enabled mod(s).");
    }

    private void ClearDiscovery()
    {
        _frontendActions.ResetDeclarations(Array.Empty<(string, IEnumerable<ModFrontendActionDeclaration>)>());
        _panels.ResetDeclarations(Array.Empty<(string, IEnumerable<ModPanelDeclaration>)>());
        _packages.Clear();
        _availableMods.Clear();
        _rejectedManifests.Clear();
        _disabledWasm.Clear();
        lock (_log) _log.Clear();
    }

    // Later directories replace earlier entries with the same id.
    private void DiscoverInstalledRoots(Dictionary<string, ModPackage> candidates)
    {
        foreach (var root in GameDataLoader.InstallFolders("mods"))
            DiscoverRoot(new(root, "res://mods"), candidates);

        var userMods = ModPlatform.GlobalizePath("user://mods");
        var hasUserFolder = !string.IsNullOrWhiteSpace(userMods) &&
            !userMods.StartsWith("user://", StringComparison.OrdinalIgnoreCase);
        if (hasUserFolder) DiscoverRoot(new(userMods, "user://mods"), candidates);

        // The launcher and workshop share the public Documents folder.
        var publicMods = ModPlatform.UserModsDirectory();
        if (!string.IsNullOrWhiteSpace(publicMods))
        {
            var alreadyRead = hasUserFolder && string.Equals(Path.GetFullPath(publicMods),
                Path.GetFullPath(userMods), StringComparison.OrdinalIgnoreCase);
            if (!alreadyRead) DiscoverRoot(new(publicMods, "user://mods"), candidates);
        }

        // Phone users can also install packages in the shared folder.
        var reachable = ModPlatform.ReachableModsDirectory();
        if (!string.IsNullOrWhiteSpace(reachable))
            DiscoverRoot(new(reachable, reachable.Replace('\\', '/').TrimEnd('/')), candidates);
    }

    private List<string> ResolveEnabledMods(IEnumerable<ModPackage> candidates, ContentSelection selection)
    {
        var orderedMods = candidates
            .OrderBy(p => selection.Order(p.Manifest.Id, p.Manifest.LoadOrder))
            .ThenBy(p => p.Manifest.Id, StringComparer.OrdinalIgnoreCase);
        _availableMods.AddRange(orderedMods);
        var enabledIds = ContentDependencies.Resolve(_availableMods.Select(p => new ContentRequirement(
            p.Manifest.Id, selection.IsEnabled(p.Manifest.Id, false, p.Manifest.Enabled),
            p.Manifest.Dependencies ?? new())), out var dependencyErrors);
        foreach (var error in dependencyErrors) Write($"Mod {error.Key} skipped: {error.Value}");
        return enabledIds;
    }

    private void IncludeContentPacks()
    {
        // Base data first, then active packs, then mods in the selected order.
        Dlc.Discover();
        foreach (var pack in Dlc.Active)
            _packages.Add(new ModPackage
            {
                Manifest = new ModManifest
                {
                    Id = pack.Manifest.Id,
                    Name = pack.Manifest.Name,
                    Version = pack.Manifest.Version
                },
                PhysicalRoot = pack.PhysicalRoot,
                VirtualRoot = pack.VirtualRoot,
                IsContentPack = true
            });
        foreach (var pack in Dlc.Packages)
            Write(pack.Active
                ? $"Content pack {pack.Manifest.Name} {pack.Manifest.Version} active."
                : $"Content pack {pack.Manifest.Name} present but not active" +
                  (pack.Errors.Count > 0 ? $" ({pack.Errors[0]})" : " (not owned)") + ".");
    }

    private void RegisterDeclarations()
    {
        var mods = _packages.Where(package => !package.IsContentPack);
        _frontendActions.ResetDeclarations(mods.Select(p =>
            (p.Manifest.Id, (IEnumerable<ModFrontendActionDeclaration>)p.Manifest.FrontendActions)), AddError);
        _panels.ResetDeclarations(mods.Select(p =>
            (p.Manifest.Id, (IEnumerable<ModPanelDeclaration>)p.Manifest.Panels)), AddError);
        foreach (var package in _packages) package.DiscoveryErrors = package.Errors.Count;

        void AddError(string id, string error)
        {
            var owner = mods.FirstOrDefault(p => string.Equals(p.Manifest.Id, id, StringComparison.OrdinalIgnoreCase));
            owner?.Errors.Add(error);
        }
    }

    private readonly record struct PackageFolder(string PhysicalRoot, string VirtualRoot);

    private void DiscoverRoot(PackageFolder root, Dictionary<string, ModPackage> candidates)
    {
        if (string.IsNullOrEmpty(root.PhysicalRoot) || !Directory.Exists(root.PhysicalRoot)) return;

        var directories = Directory.GetDirectories(root.PhysicalRoot);
        foreach (var directory in directories.OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            var folder = Path.GetFileName(directory);
            if (folder.StartsWith("_", StringComparison.Ordinal) || folder.StartsWith(".", StringComparison.Ordinal)) continue;
            var manifestPath = Path.Combine(directory, "manifest.json");
            if (!File.Exists(manifestPath)) continue;
            var source = new PackageFolder(directory, $"{root.VirtualRoot}/{folder}");
            DiscoverPackage(source, manifestPath, candidates);
        }
    }

    private void DiscoverPackage(PackageFolder source, string manifestPath, Dictionary<string, ModPackage> candidates)
    {
        try
        {
            var manifest = JsonSerializer.Deserialize<ModManifest>(File.ReadAllText(manifestPath), JsonOptions);
            if (PrepareManifest(manifest) is { } problem)
            {
                Reject(problem);
                return;
            }

            var package = new ModPackage
            {
                Manifest = manifest,
                PhysicalRoot = source.PhysicalRoot,
                VirtualRoot = source.VirtualRoot
            };
            candidates[manifest.Id] = package;
            WarnAboutSources(package);
        }
        catch (JsonException json) { Reject(ManifestProblem.InvalidJson, (json.LineNumber ?? -1) + 1); }
        catch (Exception) { Reject(ManifestProblem.Unreadable); }

        void Reject(ManifestProblem problem, long line = 0)
        {
            _rejectedManifests.Add(new RejectedManifest(Path.GetFileName(source.PhysicalRoot), problem, line));
            Write($"Skipped manifest.json ({problem}, line {line}).");
        }
    }

    private static ManifestProblem? PrepareManifest(ModManifest manifest)
    {
        if (manifest is null || string.IsNullOrWhiteSpace(manifest.Id)) return ManifestProblem.MissingId;
        if (string.IsNullOrWhiteSpace(manifest.Name)) manifest.Name = manifest.Id;
        if (!manifest.DeclaresWasm) return null;

        // Only a profile can enable WASM. Discovery never changes the file.
        manifest.Enabled = false;
        var otherEntries = new[] { manifest.CorecodeAssembly, manifest.CsharpAssembly, manifest.WorkerExecutable,
            manifest.WorkerScript, manifest.GdscriptEntry, manifest.EngineScriptEntry };
        return otherEntries.Any(entry => !string.IsNullOrWhiteSpace(entry)) ? ManifestProblem.MixedCode : null;
    }

    private void WarnAboutSources(ModPackage package)
    {
        var scripts = Path.Combine(package.PhysicalRoot, "Scripts");
        if (!Directory.Exists(scripts)) return;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            MaxRecursionDepth = 16
        };
        if (Directory.EnumerateFiles(scripts, "*.cs", options).Any())
            Write($"[{package.Manifest.Id}] Scripts/*.cs are source files, not host replacements. Compile an IGlobalityMod assembly under corecode/ and declare corecode_assembly. Use game data IDs or feature-system gates to replace existing behavior.");
    }
}
