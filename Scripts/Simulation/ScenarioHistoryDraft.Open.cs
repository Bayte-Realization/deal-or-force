using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioHistoryDraft
{
    private static string Normalized(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool IsNative(ScenarioManifest source) =>
        source.World.Length == 0 && source.Worlds.Count == 0 && source.StartingWars.Count == 0 &&
        source.StartingAlliances.Count == 0 && source.StartingTruces.Count == 0 &&
        string.IsNullOrWhiteSpace(source.StartingDiplomacyJson);

    private static bool CanRead(ScenarioEntry entry) => entry?.Manifest is { } source &&
        string.IsNullOrEmpty(entry.WorldFile) && !string.IsNullOrWhiteSpace(entry.ManifestFile) && IsNative(source);

    public static bool CanOpen(ScenarioEntry entry, string modRoot = null)
    {
        if (!CanRead(entry)) return false;
        if (entry.Manifest.WorkshopHistory is not null) return true;
        try
        {
            var file = Path.GetFullPath(entry.ManifestFile);
            if (string.Equals(file, ScenarioHistorySource.StockFile(entry.Id), ScenarioHistorySource.FileComparison))
                return entry.Manifest.IsGenerated || entry.Id == ScenarioHistory.BaseScenarioId;
            return EditableLocal(entry.Manifest, file, modRoot);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool EditableLocal(ScenarioManifest source, string file, string root)
    {
        if (!source.IsGenerated || source.EffectiveHistoryFolder != source.Id || string.IsNullOrWhiteSpace(root))
            return false;
        return string.Equals(ScenarioHistorySource.Package(file, source.Id), Normalized(root), ScenarioHistorySource.FileComparison);
    }

    private static InvalidDataException Unsupported() => new(Loc.Get("scenario.source.unsupported"));

    private sealed class Origin
    {
        internal readonly string File, Package, Root, StockPackage;
        internal readonly bool Stock, InPlace;
        internal readonly ScenarioManifest Source;
        internal readonly string Raw;

        internal Origin(ScenarioEntry entry, string modRoot)
        {
            File = Path.GetFullPath(entry.ManifestFile);
            Package = ScenarioHistorySource.Package(File, entry.Id);
            Root = Normalized(modRoot);
            ContentWorkbench.RejectLinks(Root);
            var installed = ScenarioHistorySource.StockFile(entry.Id);
            StockPackage = Normalized(ScenarioWorld.PackageOf(Path.GetDirectoryName(installed)));
            var comparison = ScenarioHistorySource.FileComparison;
            Stock = string.Equals(File, installed, comparison);
            InPlace = !Stock && string.Equals(Root, Package, comparison);
            if (string.Equals(Root, StockPackage, comparison) ||
                Root.StartsWith(StockPackage + Path.DirectorySeparatorChar, comparison)) throw Unsupported();

            Raw = System.IO.File.ReadAllText(File);
            Source = ReadSource(entry.Id);
        }

        private ScenarioManifest ReadSource(string id)
        {
            var metadata = ScenarioJsonFields.Object(Raw);
            if (!ScenarioManifestLoader.TryParseJson(Raw, File, out var source, out var errors))
                throw new InvalidDataException(Loc.Get("scenario.source.unsupported") + " " + string.Join(" ", errors));
            if (source.Id != id || !IsNative(source) || ScenarioStartingHistory.Enabled(metadata)) throw Unsupported();
            if (source.WorkshopHistory is { } profile) profile.Bind(source, File);
            else if (!Stock && !EditableLocal(source, File, Root)) throw Unsupported();
            return source;
        }
    }

    public static ScenarioHistoryDraft Open(ScenarioEntry entry, string modRoot, string copyId, bool nativeCopy = false)
    {
        if (!CanOpen(entry, modRoot) || string.IsNullOrWhiteSpace(modRoot)) throw Unsupported();
        var origin = new Origin(entry, modRoot);
        var draft = new ScenarioHistoryDraft(origin.Root, origin.InPlace ? entry.Id : copyId);
        draft.ReadFiles(origin);
        draft.PrepareManifest(origin, nativeCopy);
        draft.ReadCaptions(origin);
        return draft;
    }

    private void ReadFiles(Origin origin)
    {
        _source = origin.Source;
        var derived = origin.Stock || _source.WorkshopHistory is not null;
        _tableRoot = derived ? origin.StockPackage : origin.Package;
        var folder = origin.Stock ? _source.EffectiveHistoryFolder : _source.Id;
        var originals = ScenarioHistorySource.Enumerate(origin.Package, folder, openingOnly: origin.Stock);
        if (originals.Count == 0) throw Unsupported();
        foreach (var (key, path) in originals)
        {
            var relative = ScenarioHistorySource.Relative(Id, key);
            _documents[relative] = File.ReadAllText(path);
            if (origin.InPlace) _baseline[relative] = _documents[relative];
        }
        // A native copy owns its roster, yet 1986 still takes geography from the
        // installed 2024 tables. Reopening must expose the same inherited files.
        if (!derived && _source.HistoryInherits.Count == 0) return;
        foreach (var (key, path) in ScenarioHistorySource.StockDetails(origin.StockPackage, _source, inheritedOnly: !derived))
        {
            var relative = ScenarioHistorySource.Relative(Id, key);
            if (originals.TryGetValue(key, out var actual))
                relative = ScenarioHistorySource.Relative(Id, key.Split('/')[0] + "/" + Path.GetFileName(actual));
            else _templates.Add(relative, path);
            _orderedStock.Add(relative);
        }
    }

    private void PrepareManifest(Origin origin, bool nativeCopy)
    {
        Name = _savedName = _source.Name;
        PlayerCountry = _savedPlayer = _source.PlayerCountry;
        NeutralStart = _savedNeutral = _source.NeutralStart;
        _manifest = origin.Raw;
        if (origin.InPlace)
        {
            _baseline[_manifestPath] = _manifest;
            return;
        }
        if (File.Exists(ScenarioHistorySource.StockFile(Id)))
            throw new InvalidDataException(Loc.Get("scenario.source.exists"));
        var fields = new JsonObject { ["id"] = Id };
        if (origin.Stock && nativeCopy)
            PrepareNative(origin, fields);
        else if (origin.Stock)
        {
            fields["generated_world"] = true;
            fields["history"] = _source.EffectiveHistoryFolder;
            fields[ScenarioHistorySource.Marker] = new JsonObject
            {
                ["stock"] = _source.Id,
                ["files"] = JsonSerializer.SerializeToNode(_documents.Keys.Select(Key))
            };
        }
        _manifest = ScenarioJsonFields.Set(_manifest, fields);
        Name = Loc.Format("scenario.source.copy_fmt", Loc.Get(_source.Name));
    }
}
