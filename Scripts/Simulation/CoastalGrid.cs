// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>Contracts for the four 2024 packs. Only new stock starts opt in.
/// Both former slots now belong to the last two provinces of their family.</summary>
internal static class CoastalGrid
{
    internal const int StandardCount = 34_138; // Also the size of Standard before Berlin was split.
    private const int Width = WorldMapSource.Width;
    private static readonly int[] Cells = { 750 * Width + 3530, 750 * Width + 3531, 751 * Width + 3534 };

    internal static bool Matches(MapPackEntry parent, MapPackEntry pack) =>
        parent.IsShippedWorld && parent.Id == OpeningMap.Family(pack.Id) &&
        pack.CompiledProvinceCount == parent.CompiledProvinceCount - 2;

    // A mod can replace map_data on the public grid without registering a pack.
    internal static bool ReplacedRaster(string family) =>
        MapCatalog.ActiveMapId == family && MapRasterCatalog.ProvincePath is { Length: > 0 } path &&
        path != MapCatalog.ResolveMapFile(MapRasterCatalog.ProvinceFile);

    internal static bool HasFiles(MapPackEntry pack) =>
        pack.IsShippedWorld && File.Exists(pack.OwnershipPath) && HasStamps(pack) && HasRegionSource(pack);

    private static bool HasStamps(MapPackEntry pack) =>
        File.Exists(pack.CompiledStampPath) && File.Exists(pack.RegionFingerprintPath);

    private static bool HasRegionSource(MapPackEntry pack) =>
        pack.Id != OpeningMap.Compact2024 || File.Exists(Path.Combine(pack.Directory, "source_states.png"));

    internal static string ForNewGame(string family, IEnumerable<string> roots)
    {
        if (OpeningMap.Edition(family, "2024") is not { } id) return family;
        if (!MapCatalog.IsShippedWorld(family) || !MapCatalog.IsAvailable(id)) return family;
        if (ModOverlayPolicy.ReplacesCoastalGrid() || roots.Any(UsesFamilyIds)) return family;
        return id;
    }

    // Only installed mod layers matter here. A departing scenario may still have
    // its own exclusions while the next bookmark is being selected.
    internal static bool ExcludedInput(string? path)
    {
        if (!ModOverlayPolicy.TryNormalizePath(path, false, out var key, out _)) return true;
        return key.Split('/')[0].ToLowerInvariant() is "maps" or "map_data" or "history" or "scenarios";
    }

    // An event or a script can name a single numeric province. Do not try to
    // translate somebody else's code or visit its subdirectories. The editor's
    // empty workspace and media/translation packs carry no such references.
    private static bool UsesFamilyIds(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) return true;
        try
        {
            if (!Directory.Exists(root)) return true;
            ContentWorkbench.RejectLinks(root);
            return Directory.EnumerateFileSystemEntries(root).Any(path => !PresentationFile(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            return true;
        }
    }

    private static bool PresentationFile(string path)
    {
        var file = Path.GetFileName(path);
        if (file.Equals("README.md", StringComparison.OrdinalIgnoreCase)) return true;
        var name = file.ToLowerInvariant();
        if (name != "manifest.json") return name is "manifest.yaml" or "manifest.yml" or
            "readme.txt" or "localization" or "music" or "sound" or "fonts" or "gfx" or "skins" or "interface" or "gui";
        // The picker can run before the first campaign has installed the overlay policy.
        // A manifest may also load code from inside a presentation directory.
        ContentWorkbench.RejectLinks(path);
        using var manifest = JsonDocument.Parse(File.ReadAllText(path), GameDataLoader.ForgivingJson);
        var root = manifest.RootElement;
        return root.ValueKind == JsonValueKind.Object && !root.EnumerateObject().Any(ChangesGrid);
    }

    private static bool ChangesGrid(JsonProperty field) => field.Name.ToLowerInvariant() switch
    {
        "total_conversion" => field.Value.ValueKind == JsonValueKind.True,
        "replace_paths" or "exclude_paths" => field.Value.ValueKind == JsonValueKind.Array &&
            field.Value.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String || ExcludedInput(item.GetString())),
        "gdscript_entry" or "engine_script_entry" or "csharp_assembly" or "corecode_assembly" or
        "worker_executable" or "worker_script" or "wasm" or "wasm_entry" => !string.IsNullOrWhiteSpace(field.Value.ToString()),
        _ => false
    };

    // Cell ownership is applied only after shared region repairs, before the
    // compiled stamp check. Other maps and already-adjusted sources are inert.
    internal static void ApplyCoast(ushort[] control, ushort[] states)
    {
        if (!OpeningMap.IsCoastal(MapCatalog.ActiveMapId)) return;
        if (control.Length != WorldMapSource.CellCount || states.Length != control.Length) return;
        if (!Cells.All(i => (states[i], control[i]) is (125, 61) or (1711, 259))) return;
        foreach (var i in Cells)
        {
            states[i] = 1711;
            control[i] = 259;
        }
    }

    // Only the stock Standard towns table needs its last two entries moved.
    // An explicitly authored table for the new grid already uses its own IDs.
    internal static bool TranslateTowns(int provinces, int target) =>
        MapCatalog.ActiveMapId == OpeningMap.Standard2024 &&
        target == StandardCount && provinces == StandardCount + 2;

    internal static int TownIndex(int province) => province switch
    {
        34_139 => 18_847,
        34_140 => 18_872,
        18_847 or 18_872 => 0, // These unpopulated slivers no longer have an independent slot.
        _ => province
    };
}
