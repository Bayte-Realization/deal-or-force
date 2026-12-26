using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace DealOrForce.Simulation;

/// <summary>
/// A generated scenario can own its three opening catalogues independently
/// of the stock era's country roster, economy, units and province tables.
/// A file key always names a direct child in one of those three catalogues.
/// </summary>
internal sealed record ScenarioHistorySource(string StockId, string[] RequiredFiles)
{
    internal const string Marker = "workshop_history";
    internal static readonly string[] Categories = ["diplomacy", "factions", "conflicts"];
    internal static readonly StringComparison FileComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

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
        if (parts.Length != 2 || !Categories.Contains(parts[0]) || !StructuredData.IsDocument(parts[1]) ||
            parts[1].Length > 180 || parts[1].StartsWith('.') || parts[1].Contains("..", StringComparison.Ordinal) ||
            parts[1].Any(c => !char.IsLetterOrDigit(c) && c is not ('_' or '-' or '.' or ' ')))
            throw new InvalidDataException(Loc.Get("scenario.source.invalid_file"));
        return key;
    }

    internal static string Relative(string folder, string key)
    {
        var parts = FileKey(key).Split('/');
        return $"history/{parts[0]}/{Id(folder)}/{parts[1]}";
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

    internal static ScenarioHistorySource Parse(JsonElement root, ScenarioManifest manifest)
    {
        if (!root.TryGetProperty(Marker, out var source)) return null;
        if (source.ValueKind != JsonValueKind.Object || !source.TryGetProperty("stock", out var parent) ||
            parent.ValueKind != JsonValueKind.String || !source.TryGetProperty("files", out var files) ||
            files.ValueKind != JsonValueKind.Array || !manifest.GeneratedWorld || manifest.World.Length != 0 ||
            manifest.Worlds.Count != 0 || manifest.BaseWorld || root.TryGetProperty(ScenarioStartingHistory.Switch, out _) ||
            root.EnumerateObject().Any(p => p.Name is "starting_alliances" or "starting_truces" or "starting_wars" or
                "starting_subjects" or "starting_guarantees" or "starting_pacts"))
            throw new InvalidDataException(Loc.Get("scenario.source.profile"));
        var stock = Id(parent.GetString());
        if (string.Equals(Id(manifest.Id), stock, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Loc.Get("scenario.source.profile"));
        Id(manifest.HistoryFolder);
        var keys = files.EnumerateArray().Select(e => FileKey(e.GetString())).ToArray();
        if (keys.Length > 256 || keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != keys.Length ||
            Categories.Any(c => !keys.Any(k => k.StartsWith(c + "/", StringComparison.Ordinal))))
            throw new InvalidDataException(Loc.Get("scenario.source.profile"));
        return new(stock, keys);
    }

    internal static SortedDictionary<string, string> Enumerate(string package, string id)
    {
        var documents = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var category in Categories)
        {
            var directory = PathIn(package, $"history/{category}/{Id(id)}");
            if (!Directory.Exists(directory)) continue;
            foreach (var file in StructuredData.Files(directory, SearchOption.TopDirectoryOnly))
            {
                var key = FileKey(category + "/" + Path.GetFileName(file));
                ContentWorkbench.RejectLinks(file);
                if (!documents.TryAdd(key, file) || documents.Count > 256)
                    throw new InvalidDataException(Loc.Get("scenario.source.ambiguous"));
            }
        }
        return documents;
    }

    internal Binding Bind(ScenarioManifest manifest, string file)
    {
        var package = Package(file, manifest.Id);
        var stockFile = ValidateStock(manifest);
        var files = Enumerate(package, manifest.Id);
        foreach (var key in RequiredFiles)
            if (!files.ContainsKey(key))
                throw new InvalidDataException(Loc.Format("scenario.source.missing_file_fmt", Relative(manifest.Id, key)));
        return new(Path.GetDirectoryName(stockFile)!, files);
    }

    internal string ValidateStock(ScenarioManifest manifest)
    {
        var stockFile = StockFile(StockId);
        if (!File.Exists(stockFile) || File.Exists(StockFile(manifest.Id)))
            throw new InvalidDataException(Loc.Format("scenario.source.changed_stock_fmt", StockId));
        var stockJson = StructuredData.ReadJson(stockFile);
        if (!ScenarioManifestLoader.TryParseJson(stockJson, stockFile, out var stock, out _) || stock.Id != StockId ||
            stock.WorkshopHistory is not null || stock.World.Length > 0 ||
            (stock.Id == "2024" || stock.BaseWorld ? ScenarioHistory.BaseFolder : stock.EffectiveHistoryFolder) != manifest.HistoryFolder ||
            stock.Roster != manifest.Roster || stock.Ownership != manifest.Ownership ||
            stock.CountryMerges != manifest.CountryMerges || !stock.Content.SequenceEqual(manifest.Content))
            throw new InvalidDataException(Loc.Format("scenario.source.changed_stock_fmt", StockId));
        var original = ScenarioWorld.From(stock, stockFile);
        foreach (var table in new[] { stock.Roster, stock.Ownership, stock.CountryMerges })
            if (table.Length > 0 && original.PackagePath(table) is null)
                throw new InvalidDataException(Loc.Format("scenario.source.missing_file_fmt", table));
        if (original.ContentFolders().Count != stock.Content.Count)
            throw new InvalidDataException(Loc.Get("scenario.source.missing_stock"));

        return stockFile;
    }

    internal static string SaveFlag(string id) => Marker + "/" + Id(id);

    // Reopening the same scenario after an edit must also invalidate the lazy
    // opening-war and faction catalogues. This key is local to the reader.
    internal sealed class Binding
    {
        private static long _generation;
        internal readonly string StockDirectory;
        internal readonly long Generation = Interlocked.Increment(ref _generation);
        private readonly Dictionary<string, string[]> _files;

        internal Binding(string stock, IReadOnlyDictionary<string, string> files)
        {
            StockDirectory = stock;
            _files = Categories.ToDictionary(category => category,
                category => files.Where(f => f.Key.StartsWith(category + "/", StringComparison.Ordinal))
                    .Select(f => f.Value).ToArray(), StringComparer.OrdinalIgnoreCase);
        }

        internal bool TryFiles(string category, out string[] files) => _files.TryGetValue(category, out files);

        // Keep discovery cheap. An author may be reopening a broken document
        // specifically to repair it. A campaign, however, must not start with
        // an opening war silently skipped after a bad manual edit.
        internal void ValidateOpening()
        {
            var seen = new HashSet<(string Key, string A, string B)>();
            foreach (var path in _files.Values.SelectMany(paths => paths))
            {
                ContentWorkbench.RejectLinks(path);
                ScenarioHistoryDraft.ValidateText(path, File.ReadAllText(path), seen);
            }
        }
    }
}
