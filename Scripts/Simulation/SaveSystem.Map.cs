// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;

namespace DealOrForce.Simulation;

public static partial class SaveSystem
{
    // Resolve the pack without changing the map under the live campaign. The current
    // raster can be modded and differ from its compiled pack. On an actual switch,
    // use the destination pack's count, never the running world's.
    private static string PrepareMap(CampaignSave payload, SaveMetadata metadata, int activeProvinceCount)
    {
        CheckVersion(payload);
        CarryOverCuts(payload, activeProvinceCount);
        if (!payload.HasControlLayer())
            throw new InvalidDataException(Loc.Get("save.load.incomplete"));
        var named = !string.IsNullOrWhiteSpace(payload.MapId)
            ? payload.MapId : payload.EmbeddedMetadata?.MapId ?? metadata?.MapId;
        var hint = MapCatalog.ResolveSaveMapId(named, payload.ProvinceCount, MapCatalog.ActiveMapId);
        var requested = MapCatalog.MapIdForProvinceCount(hint, payload.ProvinceCount);
        if (!MapCatalog.TryGet(requested, out var pack) || !pack.IsPlayable)
            throw MissingPack(requested);

        var expected = MapCatalog.ActiveMapId == pack.Id ? activeProvinceCount : pack.CompiledProvinceCount;
        if (expected > 0 && payload.ProvinceCount != expected)
            throw new InvalidDataException(Loc.Format("save.load.count", payload.ProvinceCount, expected));
        payload.MapId = pack.Id;
        return pack.Id;
    }

    private static void CheckVersion(CampaignSave payload)
    {
        if (payload is null) throw new InvalidDataException(Loc.Get("save.load.no_world"));
        if (payload.FormatVersion > FormatVersion) throw new InvalidDataException(Loc.Get("save.load.newer"));
        if (payload.FormatVersion < FormatVersion) throw new InvalidDataException(Loc.Get("save.load.legacy"));
        if (payload.MapDataVersion != MapDataVersion)
            throw new InvalidDataException(Loc.Format("save.load.version", payload.MapDataVersion, MapDataVersion));
    }

    private static InvalidDataException MissingPack(string map) =>
        new(Loc.Format("This save requires map pack '{0}', which is not available.", map));

    private static void ActivateMap(string map)
    {
        if (!MapCatalog.SetActiveMap(map)) throw MissingPack(map);
    }

    private static bool SameMods(CampaignSave payload, string mods) =>
        string.Equals(payload.ModFingerprint ?? "", mods ?? "", StringComparison.Ordinal);
}
