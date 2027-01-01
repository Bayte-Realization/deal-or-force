// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;

namespace DealOrForce.Simulation;

/// <summary>Keep writable caches separate when map packs use different province numbers.</summary>
internal static class MapCacheScope
{
    internal static bool CanShareStandard(string fileName, MapPackEntry pack)
    {
        if (pack is null or { Id: MapCatalog.StandardId }) return true;
        if (fileName == MapBootCache.HydrologyFileName) return pack.InheritsBaseHydrology;
        if (fileName is MapBootCache.FileName or MapBootCache.PoliticalRasterFileName) return false;
        // Coastal grids repair three cells after reading the shared source images.
        if (OpeningMap.IsCoastal(pack.Id)) return false;
        return SameSource("source_states.png") && SameSource("source_control.png");
    }

    private static bool SameSource(string file) => string.Equals(MapCatalog.ResolveMapFile(file),
        GameDataLoader.FindDataFile("map_data", file), StringComparison.OrdinalIgnoreCase);

    internal static string DirectoryFor(string directory, MapPackEntry pack)
    {
        if (string.IsNullOrWhiteSpace(directory)) return directory;
        if (pack is null or { Id: MapCatalog.StandardId }) return directory;
        var name = SafeName(pack.Id);
        if (pack.CompiledProvinceCount > 0) name += $"_{pack.CompiledProvinceCount}";
        // A recut of Geographic can change every province while keeping the
        // region fingerprint, the number of provinces and the pack identifier.
        if (pack.Id == MapCatalog.GeographicId || OpeningMap.IsEdition(pack.Id))
        {
            var pixels = MapBootCache.ComputeFileXxHash3(pack.ProvincesPath);
            var grid = MapBootCache.ComputeFileXxHash3(pack.DefinitionPath, unchecked((long)pixels));
            // The authored ownership points now also select the region repairs.
            if (pack.IsShippedWorld)
                grid = MapBootCache.ComputeFileXxHash3(pack.OwnershipPath, unchecked((long)grid));
            name += $"_{grid:x16}";
        }
        return Path.Combine(directory, "maps", name);
    }

    private static string SafeName(string id)
    {
        var chars = id.ToCharArray();
        for (var i = 0; i < chars.Length; ++i)
            if (!char.IsLetterOrDigit(chars[i]) && chars[i] is not ('_' or '-')) chars[i] = '_';
        return new string(chars);
    }
}
