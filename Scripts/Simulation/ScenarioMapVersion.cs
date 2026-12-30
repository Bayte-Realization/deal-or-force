// SPDX-License-Identifier: GPL-3.0-only
#nullable enable
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>One map format can have several grids. Keep an authored world's exact
/// grid when opening that format. Editor previews leave the running map alone.</summary>
internal readonly struct ScenarioMapVersion((int ProvinceCount, string MapId) source, MapPackEntry target)
{
    internal string Home => source.MapId;
    internal int Count => source.ProvinceCount;
    internal MapPackEntry Target => target;

    internal static string Key(string selected, IReadOnlyCollection<string>? saved)
    {
        if (saved == null || saved.Contains(selected)) return selected;
        var family = OpeningMap.Family(selected);
        if (!MapCatalog.IsShippedWorld(selected)) return selected;
        if (saved.Contains(family) && MapCatalog.IsShippedWorld(family)) return family;
        // If two versions match, let the manifest choose the original world.
        var matches = saved.Where(id => OpeningMap.Family(id) == family && MapCatalog.IsShippedWorld(id)).ToArray();
        return matches.Length == 1 ? matches[0] : selected;
    }

    internal static ScenarioMapVersion Resolve((int ProvinceCount, string MapId) source)
    {
        var selected = MapCatalog.ActiveEntry;
        var (count, home) = source;
        if (selected.Id != home && OpeningMap.Family(selected.Id) == OpeningMap.Family(home))
            selected = MatchingPack(selected, home, count);
        return new(source, selected);
    }

    private static MapPackEntry MatchingPack(MapPackEntry selected, string home, int count)
    {
        if (!selected.IsShippedWorld || !MapCatalog.TryGet(home, out var map)) return selected;
        return map.IsShippedWorld && map.IsPlayable && map.CompiledProvinceCount == count ? map : selected;
    }

    internal int EditorSize(int expected) => Target.Id == MapCatalog.ActiveMapId ? expected : Count;
    internal bool NeedsConversion => ScenarioMapConversion.NeedsConversion(Home, Count, Target.Id);
}
