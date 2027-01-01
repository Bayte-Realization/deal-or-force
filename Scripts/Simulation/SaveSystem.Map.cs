// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;

namespace DealOrForce.Simulation;

public static partial class SaveSystem
{
    // Resolve the pack without changing the map under the live campaign. The current
    // raster can be modded and differ from its compiled pack. On an actual switch,
    // use the destination pack's count, never the running world's.
    private static string PrepareMap(CampaignSave payload, SaveMetadata metadata, int activeProvinceCount)
    {
        CheckVersion(payload);
        var named = MapLabel(payload, metadata);
        // A 34,138-province Standard save means pre-Berlin unless it explicitly
        // names the new edition. The currently displayed grid is not evidence.
        var liveFamilyCount = OpeningMap.IsCoastal(MapCatalog.ActiveMapId) ? 0 : activeProvinceCount;
        CarryOverCuts(payload, liveFamilyCount);
        if (!payload.HasControlLayer())
            throw new InvalidDataException(Loc.Get("save.load.incomplete"));
        var hint = MapCatalog.ResolveSaveMapId(named, payload.ProvinceCount, MapCatalog.ActiveMapId);
        var requested = ResolveFamilyLabel(hint, payload.ProvinceCount, liveFamilyCount);
        if (!MapCatalog.TryGet(requested, out var pack) || !pack.IsPlayable)
            throw MapCatalog.MissingPack(requested);

        var expected = MapCatalog.ActiveMapId == pack.Id && !OpeningMap.IsEdition(pack.Id)
            ? activeProvinceCount : pack.CompiledProvinceCount;
        if (expected > 0 && payload.ProvinceCount != expected)
            throw new InvalidDataException(Loc.Format("save.load.count", payload.ProvinceCount, expected));
        payload.MapId = pack.Id;
        return pack.Id;
    }

    private static string MapLabel(CampaignSave payload, SaveMetadata metadata)
    {
        if (!string.IsNullOrWhiteSpace(payload.MapId)) return payload.MapId;
        var label = payload.EmbeddedMetadata?.MapId;
        if (string.IsNullOrWhiteSpace(label)) label = metadata?.MapId;
        if (OpeningMap.IsCoastal(label)) payload.MapId = label;
        return label;
    }

    // A snapshot has no live count. Reject this conflict before legacy count lookup
    // can pick an unrelated mod pack of the same size.
    private static string ResolveFamilyLabel(string label, int count, int liveFamilyCount)
    {
        bool SameEditionSize(OpeningMap.Grid grid) => grid.Family == label &&
            MapCatalog.TryGet(grid.Id, out var edition) && edition.CompiledProvinceCount == count;

        if (!OpeningMap.Editions.Any(SameEditionSize) || !MapCatalog.IsShippedWorld(label))
            return MapCatalog.MapIdForProvinceCount(label, count);
        if (count == liveFamilyCount && CoastalGrid.ReplacedRaster(label)) return label;
        MapCatalog.TryGet(label, out var family);
        throw new InvalidDataException(Loc.Format("save.load.count", count, family.CompiledProvinceCount));
    }

    private static void CheckVersion(CampaignSave payload)
    {
        if (payload is null) throw new InvalidDataException(Loc.Get("save.load.no_world"));
        if (payload.FormatVersion > FormatVersion) throw new InvalidDataException(Loc.Get("save.load.newer"));
        if (payload.FormatVersion < FormatVersion) throw new InvalidDataException(Loc.Get("save.load.legacy"));
        if (payload.MapDataVersion != MapDataVersion)
            throw new InvalidDataException(Loc.Format("save.load.version", payload.MapDataVersion, MapDataVersion));
    }

    private static bool SameMods(CampaignSave payload, string mods) =>
        string.Equals(payload.ModFingerprint ?? "", mods ?? "", StringComparison.Ordinal);
}
