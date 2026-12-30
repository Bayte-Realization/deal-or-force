using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

namespace DealOrForce.Modding;

public sealed partial class ModLoader
{
    // The generator is synchronous on its own worker. Do not select opening
    // data during discovery, a menu preview or the import of an existing world.
    public Campaign CreateWithUnitHistory(ScenarioEntry entry, Func<Campaign> generate)
    {
        if (entry is { WorldFile.Length: > 0 }) return generate();
        if (entry is { Id: not ScenarioHistory.BaseScenarioId } && entry.Manifest?.IsGenerated != true)
            return generate();
        return OpeningUnitHistory.Create(generate, _packages.Select(UnitLayer).ToArray());
    }

    // Both disk restores and remote snapshots own their actual armies and fleets.
    public void RefreshUnitCatalogs(Campaign campaign) =>
        OpeningUnitHistory.Refresh(campaign, _packages.Select(UnitLayer).ToArray());

    private OpeningUnitHistory.Layer UnitLayer(ModPackage package)
    {
        var m = package.Manifest;
        var spec = new ModLayerSpec(m.Id, m.TotalConversion, m.ReplacePaths, m.ExcludePaths);
        return new(spec, package.PhysicalRoot, package.Errors, () => ApplyUnits(package));
    }

    /// <summary>
    /// A mod's own political map. It lists only the provinces it moves, layered over the
    /// base game's in load order, so redrawing one border is one line rather than a fork
    /// of the whole world.
    /// </summary>
    private void ApplyProvinceOwnership(ModPackage package)
    {
        try { ProvinceOwnership.LoadDirectory(Path.Combine(package.PhysicalRoot, "history", "provinces"), package.Errors, MapCatalog.ActiveMapId); }
        catch (Exception exception) { package.Errors.Add($"history/provinces: {exception.Message}"); }
    }

    private void ApplyHistory(ModPackage package, Campaign campaign)
    {
        foreach (var path in DataFiles(package, "common", "states"))
        ReadFile(package, path, _ =>
        {
            using var document = JsonDocument.Parse(ReadPatchedModJson(package, "common/states", path), GameDataLoader.ForgivingJson);
            StateDefinitions.Apply(campaign, document.RootElement);
        });

        ReadRows("countries", HistoryDataLoader.ApplyCountries);
        ReadRows("states", HistoryDataLoader.ApplyStates);
        ReadRows("diplomacy", HistoryDataLoader.ApplyDiplomacy);
        ReadRows("conflicts", ConflictHistory.Apply);

        var mergedFactions = false;
        foreach (var path in BookmarkDataFiles(package, "factions", campaign))
        ReadFile(package, path, errors =>
        {
            using var document = JsonDocument.Parse(ReadPatchedModJson(package, "history/factions", path), GameDataLoader.ForgivingJson);
            Factions.Merge(document.RootElement, errors);
            mergedFactions = true;
        });
        if (mergedFactions) Factions.Found(campaign);

        // Keep the daily replacement table in sync without replacing any live formation.
        OpeningUnitHistory.Apply(campaign, UnitLayer(package));

        void ReadRows(string folder, Action<Campaign, string, List<string>> apply)
        {
            foreach (var path in BookmarkDataFiles(package, folder, campaign))
                ReadFile(package, path, errors => apply(campaign, ReadPatchedModJson(package, "history/" + folder, path), errors));
        }
    }

    private static IEnumerable<string> BookmarkDataFiles(ModPackage package, string folder, Campaign campaign)
    {
        var directory = Path.Combine(package.PhysicalRoot, "history", folder);
        var scenarioId = string.IsNullOrWhiteSpace(campaign?.ScenarioId) ? ScenarioHistory.BaseScenarioId : campaign.ScenarioId;
        var yearFolder = campaign is not null ? campaign.Date.Year.ToString(CultureInfo.InvariantCulture) : ScenarioHistory.BaseFolder;
        if (campaign is { OwnWorld: true })
        {
            // A scenario that brought its own world read its own package's history as it was built.
            if (ScenarioHistory.Root.Length > 0 && string.Equals(Path.GetFullPath(package.PhysicalRoot).TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetFullPath(ScenarioHistory.Root).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                return Array.Empty<string>();
            return GameDataLoader.TopLevelDataFiles(directory, $"history/{folder}", package.Errors,
                new[] { campaign.HistoryFolder, scenarioId, yearFolder }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        }
        if (string.Equals(scenarioId, ScenarioHistory.BaseScenarioId, StringComparison.OrdinalIgnoreCase))
            return GameDataLoader.TopLevelDataFiles(directory, $"history/{folder}", package.Errors, ScenarioHistory.BaseFolder);
        return string.Equals(scenarioId, yearFolder, StringComparison.OrdinalIgnoreCase)
            ? GameDataLoader.TopLevelDataFiles(directory, $"history/{folder}", package.Errors, scenarioId)
            : GameDataLoader.TopLevelDataFiles(directory, $"history/{folder}", package.Errors, scenarioId, yearFolder);
    }
}
