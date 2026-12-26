using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DealOrForce.Simulation;

internal sealed partial record ScenarioHistorySource
{
    internal const string Provinces = "provinces";
    internal readonly record struct ProvinceTable(string Key, string Value, bool Standard);

    internal static bool IsTable(string name) => name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);

    private static void AddProvinceTables(SortedDictionary<string, string> files, string package, string id)
    {
        var root = PathIn(package, $"history/provinces/{Id(id)}");
        if (!Directory.Exists(root)) return;
        // An immediate child named after a map is a *global* mod layer, not a
        // bookmark. Never mistake it for a private scenario's destination.
        if (MapCatalog.AvailableMaps.Any(map => map.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException(Loc.Get("scenario.border.map_conflict"));
        AddFolder(root, "provinces/");
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            ContentWorkbench.RejectLinks(directory);
            AddFolder(directory, "provinces/" + Path.GetFileName(directory) + "/");
        }

        void AddFolder(string path, string prefix)
        {
            foreach (var file in Directory.EnumerateFiles(path).Where(IsTable))
            {
                ContentWorkbench.RejectLinks(file);
                var key = FileKey(prefix + Path.GetFileName(file));
                if (!files.TryAdd(key, file) || files.Count > FileLimit)
                    throw new InvalidDataException(Loc.Get("scenario.source.ambiguous"));
            }
        }
    }

    // Both the preview and generator use the same order. A table at the root
    // uses Standard numbers. A table under a map id uses that map's own ids.
    internal static IEnumerable<ProvinceTable> Tables(IEnumerable<KeyValuePair<string, string>> files, string mapId)
    {
        var prefix = "provinces/" + mapId + "/";
        return files.Where(file => file.Key.StartsWith("provinces/", StringComparison.Ordinal))
            .Select(file => new ProvinceTable(file.Key, file.Value, file.Key.LastIndexOf('/') == Provinces.Length))
            .Where(file => file.Standard || file.Key.StartsWith(prefix, StringComparison.Ordinal))
            .OrderByDescending(file => file.Standard).ThenBy(file => file.Key, StringComparer.OrdinalIgnoreCase);
    }
}
