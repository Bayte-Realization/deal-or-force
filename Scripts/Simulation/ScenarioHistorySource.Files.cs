using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DealOrForce.Simulation;

internal sealed partial record ScenarioHistorySource
{
    internal static string Id(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 96 ||
            value.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
            throw new InvalidDataException(Loc.Get("scenario.source.invalid_id"));
        return value;
    }

    private static string FileKey(string key)
    {
        var parts = (key ?? "").Split('/');
        if (parts[0] == Provinces && parts.Length is 2 or 3 && ValidName(parts[^1], table: true))
        {
            if (parts.Length == 3) Id(parts[1]);
            return key;
        }
        if (parts.Length != 2 || !KnownCategory(parts[0]) || !ValidName(parts[1]))
            throw new InvalidDataException(Loc.Get("scenario.source.invalid_file"));
        return key;
    }

    private static bool KnownCategory(string category) =>
        Categories.Contains(category) || Details.Contains(category);

    private static bool ValidName(string name, bool table = false) =>
        name.Length <= 180 && !name.StartsWith('.') && !name.Contains("..", StringComparison.Ordinal) &&
        (table ? IsTable(name) : StructuredData.IsDocument(name)) &&
        name.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or ' ');

    internal static string Relative(string folder, string key)
    {
        var parts = FileKey(key).Split('/');
        return $"history/{parts[0]}/{Id(folder)}/{string.Join('/', parts[1..])}";
    }

    internal static string PathIn(string root, string relative)
    {
        var path = ScenarioLibrary.SafePath(root, relative);
        ContentWorkbench.RejectLinks(path);
        return path;
    }

    internal static string StockFile(string id)
    {
        var scenarios = GameDataLoader.DataFolder("scenarios") ??
            throw new InvalidDataException(Loc.Get("scenario.source.missing_stock"));
        return PathIn(scenarios, Id(id) + "/scenario.json");
    }

    internal static string Package(string file, string id)
    {
        var manifest = new FileInfo(file);
        var folder = manifest.Directory;
        if (folder?.Parent?.Parent is null || folder.Name != Id(id) || folder.Parent.Name != "scenarios" ||
            manifest.Name != "scenario.json")
            throw new InvalidDataException(Loc.Get("scenario.source.invalid_package"));
        ContentWorkbench.RejectLinks(manifest.FullName);
        return folder.Parent.Parent.FullName;
    }

    internal static SortedDictionary<string, string> Enumerate(string package, string id, bool openingOnly = false)
    {
        var documents = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var groups = openingOnly ? Categories : Categories.Concat(Details);
        foreach (var category in groups)
            foreach (var file in FolderFiles(package, category, id))
                if (!documents.TryAdd(file.Key, file.Value) || documents.Count > FileLimit)
                    throw new InvalidDataException(Loc.Get("scenario.source.ambiguous"));
        if (!openingOnly) AddProvinceTables(documents, package, id);
        return documents;
    }

    private static IEnumerable<KeyValuePair<string, string>> FolderFiles(string package, string category, string id)
    {
        var directory = PathIn(package, $"history/{category}/{Id(id)}");
        foreach (var file in StructuredData.Files(directory, SearchOption.TopDirectoryOnly))
        {
            var key = FileKey(category + "/" + Path.GetFileName(file));
            ContentWorkbench.RejectLinks(file);
            yield return new(key, file);
        }
    }

    // Only list a bookmark's direct history documents. A country roster CSV,
    // province ownership and the era content folders stay with the generator.
    internal static Dictionary<string, string> StockDetails(string package, ScenarioManifest manifest, bool inheritedOnly = false)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var category in Details)
        {
            if (manifest.HistoryInherits.TryGetValue(category, out var inherited))
                foreach (var item in FolderFiles(package, category, inherited)) files[item.Key] = item.Value;
            if (!inheritedOnly)
                foreach (var item in FolderFiles(package, category, manifest.EffectiveHistoryFolder))
                    files[item.Key] = item.Value;
        }
        return files;
    }
}
