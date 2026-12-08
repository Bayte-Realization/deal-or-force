using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>
/// The content folders of the world being played (the manifest's <c>"content"</c> list, step E1-E2: the era add-on
/// <c>scenarios/_eras/modern_history/content/</c> and the scenario's own), laid over the base game's <c>common</c>
/// folders in the order the manifest lists them. <see cref="GameDataLoader.DataFiles"/> reads them, so every catalogue
/// that reads <c>common/&lt;folder&gt;</c> - technologies, the sets of eras, the tables of availability - gets
/// the add-on's files after the base game's and before any mod's, a key at a time, later wins.
/// 2024 lists none: <see cref="Folders"/> is empty and nothing here runs. Static like <see cref="ScenarioHistory"/>
/// and set at the same places: when a world is built, and when a save of one is loaded.
/// </summary>
public static class ScenarioContent
{
    private static IReadOnlyList<string> _folders = Array.Empty<string>();

    public static IReadOnlyList<string> Folders => _folders;

    public static bool IsActive => _folders.Count != 0;

    /// <summary>Read these folders from now on; null or empty is the base world.</summary>
    public static void Use(IEnumerable<string> folders) =>
        _folders = folders is null ? Array.Empty<string>() : folders.Where(f => !string.IsNullOrWhiteSpace(f)).ToArray();

    public static void Clear() => _folders = Array.Empty<string>();

    /// <summary>
    /// The data files the content folders hold in one <c>common</c> category, folder by folder in list order,
    /// file-name order inside each. Only <c>common</c> is layered: history has its own resolver (<see cref="ScenarioHistory"/>).
    /// </summary>
    public static IEnumerable<string> Files(string[] relativeFolder)
    {
        if (_folders.Count == 0 || relativeFolder.Length < 2 || !relativeFolder[0].Equals("common", StringComparison.OrdinalIgnoreCase))
            yield break;
        foreach (var folder in _folders)
        {
            var directory = Path.Combine(new[] { folder }.Concat(relativeFolder).ToArray());
            if (!Directory.Exists(directory)) continue;
            foreach (var file in StructuredData.Files(directory, SearchOption.TopDirectoryOnly)
                         .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                yield return file;
        }
    }
}
