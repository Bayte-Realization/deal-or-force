using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// A private opening contains its own treaties, factions and conflicts. The
/// other categories inherit the stock bookmark, with local files overriding
/// individual originals or adding new documents at the end of the layer.
/// </summary>
internal sealed partial record ScenarioHistorySource(string StockId, string[] RequiredFiles)
{
    internal const string Marker = "workshop_history";
    internal static readonly string[] Categories = ["diplomacy", "factions", "conflicts"];
    internal static readonly string[] Details = ["countries", "states", "units", "capitals",
        "deterrence", "deposits", "dynasties"];
    internal static readonly StringComparison FileComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private const int FileLimit = 1024;

    private static InvalidDataException BadProfile() => new(Loc.Get("scenario.source.profile"));

    internal static ScenarioHistorySource Parse(JsonElement root, ScenarioManifest manifest)
    {
        if (!root.TryGetProperty(Marker, out var source)) return null;
        if (!IsGeneratedOnly(root, manifest) || source.ValueKind != JsonValueKind.Object)
            throw BadProfile();
        var stock = Id(Required(source, "stock", JsonValueKind.String).GetString());
        if (string.Equals(Id(manifest.Id), stock, StringComparison.OrdinalIgnoreCase)) throw BadProfile();
        Id(manifest.HistoryFolder);
        var files = Required(source, "files", JsonValueKind.Array);
        return new(stock, ReadKeys(files));
    }

    private static JsonElement Required(JsonElement root, string key, JsonValueKind kind) =>
        root.TryGetProperty(key, out var value) && value.ValueKind == kind ? value : throw BadProfile();

    private static bool IsGeneratedOnly(JsonElement root, ScenarioManifest manifest)
    {
        if (!manifest.GeneratedWorld || manifest.BaseWorld || manifest.World.Length != 0 || manifest.Worlds.Count != 0)
            return false;
        if (root.TryGetProperty(ScenarioStartingHistory.Switch, out _)) return false;
        return !root.EnumerateObject().Any(p => p.Name is "starting_alliances" or "starting_truces" or
            "starting_wars" or "starting_subjects" or "starting_guarantees" or "starting_pacts");
    }

    private static string[] ReadKeys(JsonElement files)
    {
        if (files.GetArrayLength() > FileLimit) throw BadProfile();
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var element in files.EnumerateArray())
            if (element.ValueKind != JsonValueKind.String || !keys.Add(FileKey(element.GetString()))) throw BadProfile();
        foreach (var category in Categories)
            if (!keys.Any(key => key.StartsWith(category + "/", StringComparison.Ordinal))) throw BadProfile();
        return keys.ToArray();
    }

    internal Binding Bind(ScenarioManifest manifest, string file)
    {
        var package = Package(file, manifest.Id);
        var stockFile = ValidateStock(manifest);
        var files = Enumerate(package, manifest.Id);
        foreach (var key in RequiredFiles)
            if (!files.ContainsKey(key))
                throw new InvalidDataException(Loc.Format("scenario.source.missing_file_fmt", Relative(manifest.Id, key)));
        return new(Path.GetDirectoryName(stockFile)!, manifest, files);
    }

    internal string ValidateStock(ScenarioManifest manifest)
    {
        var stockFile = StockFile(StockId);
        if (!File.Exists(stockFile) || File.Exists(StockFile(manifest.Id))) throw ChangedStock();
        if (!ScenarioManifestLoader.TryParseJson(StructuredData.ReadJson(stockFile), stockFile, out var stock, out _))
            throw ChangedStock();
        if (!MatchesBookmark(stock, manifest)) throw ChangedStock();
        VerifyTables(ScenarioWorld.From(stock, stockFile));
        return stockFile;
    }

    private InvalidDataException ChangedStock() =>
        new(Loc.Format("scenario.source.changed_stock_fmt", StockId));

    private bool MatchesBookmark(ScenarioManifest stock, ScenarioManifest manifest)
    {
        if (stock.Id != StockId || stock.WorkshopHistory is not null || stock.World.Length > 0) return false;
        var folder = stock.Id == ScenarioHistory.BaseScenarioId || stock.BaseWorld
            ? ScenarioHistory.BaseFolder : stock.EffectiveHistoryFolder;
        return manifest.HistoryFolder == folder && MatchesTables(stock, manifest);
    }

    private static bool MatchesTables(ScenarioManifest stock, ScenarioManifest manifest) =>
        stock.Roster == manifest.Roster && stock.Ownership == manifest.Ownership &&
        stock.CountryMerges == manifest.CountryMerges && stock.Content.SequenceEqual(manifest.Content);

    private static void VerifyTables(ScenarioWorld world)
    {
        var stock = world.Manifest;
        foreach (var table in new[] { stock.Roster, stock.Ownership, stock.CountryMerges })
            if (table.Length > 0 && world.PackagePath(table) is null)
                throw new InvalidDataException(Loc.Format("scenario.source.missing_file_fmt", table));
        if (world.ContentFolders().Count != stock.Content.Count)
            throw new InvalidDataException(Loc.Get("scenario.source.missing_stock"));
    }

    internal static string SaveFlag(string id) => Marker + "/" + Id(id);
}
