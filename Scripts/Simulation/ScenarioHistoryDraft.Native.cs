using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioHistoryDraft
{
    // New workshop bookmarks are ordinary generated worlds. Existing overlay
    // drafts and active-campaign snapshots retain their original semantics.
    private Dictionary<string, string> _nativeFiles;

    private void PrepareNative(Origin origin, JsonObject manifest)
    {
        _ownsProvinceFiles = true;
        _nativeFiles = new(StringComparer.OrdinalIgnoreCase);
        manifest["history"] = Id;
        manifest["generated_world"] = true;
        var inherits = new JsonObject { ["identities"] = HistoryFolder };
        foreach (var (group, folder) in _source.HistoryInherits) inherits[group] = folder;
        manifest["history_inherits"] = inherits;
        var world = ScenarioWorld.From(_source, origin.File);
        if (!string.IsNullOrEmpty(_source.Roster))
        {
            var roster = world.PackagePath(_source.Roster) ?? throw Unsupported();
            var relative = $"history/countries/{Id}/00_roster.csv";
            manifest["roster"] = relative;
            CopySource(roster, relative);
        }
        foreach (var (key, path) in ScenarioHistorySource.Enumerate(origin.Package, world.HistoryFolder))
        {
            if (!ScenarioHistorySource.IsTable(key)) continue;
            var target = ScenarioHistorySource.Relative(Id, key);
            _documents[target] = File.ReadAllText(path);
            if (SamePathOnDisk(path, world.PackagePath(_source.Ownership))) manifest["ownership"] = target;
        }
        if (_source.Ownership.Length > 0 && !manifest.ContainsKey("ownership")) throw Unsupported();
        var regions = $"history/provinces/{world.HistoryFolder}/10_regions.json";
        if (world.PackagePath(regions) is { } source) CopySource(source, $"history/provinces/{Id}/10_regions.json");
        if (_source.Content.Count != 0) manifest["content"] = CopyContent(world);
    }

    private static bool SamePathOnDisk(string path, string expected) =>
        expected is not null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(expected), ScenarioHistorySource.FileComparison);

    private JsonArray CopyContent(ScenarioWorld world)
    {
        var roots = world.ContentFolders();
        if (roots.Count != _source.Content.Count) throw Unsupported();
        var result = new JsonArray();
        for (int i = 0; i < roots.Count; i++)
        {
            var root = roots[i];
            ContentWorkbench.RejectLinks(root);
            if (!root.StartsWith(_tableRoot + Path.DirectorySeparatorChar, ScenarioHistorySource.FileComparison)) throw Unsupported();
            var layer = i == roots.Count - 1 ? "content" : $"shared_{i + 1}";
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
            };
            foreach (var file in Directory.EnumerateFiles(root, "*.json", options))
            {
                var name = Path.GetRelativePath(root, file).Replace('\\', '/');
                CopySource(file, $"scenarios/{Id}/{layer}/{name}");
            }
            result.Add(layer + "/");
        }
        return result;
    }

    private void CopySource(string path, string relative)
    {
        ContentWorkbench.RejectLinks(path);
        if (!path.StartsWith(_tableRoot + Path.DirectorySeparatorChar, ScenarioHistorySource.FileComparison)) throw Unsupported();
        _nativeFiles.Add(relative, File.ReadAllText(path));
    }

    private void StageNative(Dictionary<string, string> changes)
    {
        if (_nativeFiles is null) return;
        foreach (var (path, text) in _nativeFiles) changes.Add(path, text);
        foreach (var (path, source) in _templates)
        {
            // Keep explicit inherited layers, e.g. 1986 uses the distribution of
            // 2024 populations as weights. Inlining those would change the year.
            if (_documents.ContainsKey(path) || Path.GetFileName(Path.GetDirectoryName(source)) != HistoryFolder) continue;
            var text = Text(path);
            CheckVersion(source, path, text);
            changes.Add(path, text);
        }
    }

    private void AcceptNative(IReadOnlyDictionary<string, string> changes)
    {
        if (_nativeFiles is null) return;
        foreach (var (path, text) in changes)
        {
            if (!_templates.Remove(path)) continue;
            _originals.Remove(path);
            _documents[path] = text;
        }
        _nativeFiles = null;
    }
}
