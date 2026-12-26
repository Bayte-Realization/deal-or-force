using System;
using System.IO;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation;

public static partial class MapBootCache
{
    // One slot shared by all stock maps. Never append map/scenario/save names.
    // These are the exact three inputs consumed by PoliticalPlate.Paint. RG8
    // IDs are rebuilt from CellToProvince and the palette comes from the game.
    internal const string MobilePlateFileName = "mobile_plate_v1.bin";
    internal const int MobilePlateMaxBytes = 2 * 1024 * 1024;
    private const uint MobilePlateMagic = 0x4C504D44u; // "DMPL"

    internal static bool TryReadMobilePlate(
        string cacheDirectory, ulong regionFingerprint, ProvinceTopology topology,
        int width, int height, int scale, out PoliticalRasterBootCacheData data, out string reason)
    {
        data = null;
        if (!TryMobilePlateTarget(cacheDirectory, regionFingerprint, topology, writing: false, out var file, out var key, out reason) ||
            !TryReadPoliticalRastersFile(file, key, width, height, scale, out data, out reason,
                retainDerivedIds: false, mobilePlateOnly: true))
            return false;
        if (ValidMobilePlate(data, topology.ProvinceCount)) return true;
        data = null;
        reason = "invalid mobile plate province";
        return false;
    }

    internal static bool TryWriteMobilePlate(
        string cacheDirectory, ulong regionFingerprint, ProvinceTopology topology,
        int width, int height, int scale, PoliticalRasterBootCacheData data, out string reason)
    {
        if (!TryMobilePlateTarget(cacheDirectory, regionFingerprint, topology, writing: true, out var file, out var key, out reason))
            return false;
        if (!ValidMobilePlate(data, topology.ProvinceCount))
        {
            reason = "invalid mobile plate province";
            return false;
        }
        return WritePoliticalRasters(file, key, width, height, scale, data, out reason, mobilePlateOnly: true);
    }

    private static bool ValidMobilePlate(PoliticalRasterBootCacheData data, int provinceCount)
    {
        if (data?.PlateProvinces is not { Length: > 0 } provinces) return false;
        foreach (var province in provinces)
            if (province > provinceCount) return false;
        return true;
    }

    private static bool TryMobilePlateTarget(
        string cacheDirectory, ulong regionFingerprint, ProvinceTopology topology, bool writing,
        out string file, out ulong key, out string reason)
    {
        key = 0;
        file = null;
        reason = "mobile plate unavailable";
        if (ModOverlayPolicy.IsActive || string.IsNullOrWhiteSpace(cacheDirectory) ||
            topology is null || MapCatalog.ActiveEntry is not { IsBuiltIn: true, IsMod: false } map)
            return false;
        if (topology.Width == WorldMapSource.Width && topology.Height == WorldMapSource.Height &&
            map.CompiledProvinceCount > 0 && topology.ProvinceCount != map.CompiledProvinceCount)
            return false;

        try
        {
            file = Path.Combine(cacheDirectory, MobilePlateFileName);
            if (!writing && !File.Exists(file)) return false;
            // Shores and border priorities use the repaired grids' immediate
            // neighbours. A region-only digest does not cover source_control.png,
            // province boundary changes, or a switch to an equal-sized map.
            TerritorialTopology.ComputeBootRasterKeys(topology.Width, topology.Height,
                out var repairs, out var source);
            if (source == 0) return false;
            ReadOnlySpan<ulong> sourceKeys = stackalloc ulong[] { regionFingerprint, repairs, source };
            var hash = ComputeXxHash3(MemoryMarshal.AsBytes(sourceKeys));
            hash = ComputeXxHash3(MemoryMarshal.AsBytes(map.Id.AsSpan()), unchecked((long)hash));
            hash = ComputeXxHash3(MemoryMarshal.AsBytes(topology.CellToProvince.AsSpan()), unchecked((long)hash));
            hash = ComputeXxHash3(MemoryMarshal.AsBytes(topology.ProvinceToState.AsSpan()), unchecked((long)hash));
            key = ComputeXxHash3(MemoryMarshal.AsBytes(topology.ProvinceToNation.AsSpan()), unchecked((long)hash));
            reason = "";
            return true;
        }
        catch (Exception ex)
        {
            reason = $"mobile plate source unavailable: {ex.Message}";
            return false;
        }
    }
}
