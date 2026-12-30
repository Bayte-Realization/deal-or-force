// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>Selected packages for a synchronous generated opening, never discovery or restore.</summary>
internal static class OpeningUnitHistory
{
    internal sealed record Layer(ModLayerSpec Policy, string Root, List<string> Errors, Action ApplyTemplates);

    // Like ScenarioHistory.ReadWithRoots, this scope surrounds the synchronous
    // build on its worker. Previews and other loaders never become global input.
    [ThreadStatic] private static Layer[] _selection;

    internal static Campaign Create(Func<Campaign> generate, Layer[] selection)
    {
        var previous = _selection;
        _selection = selection;
        try { return generate(); }
        finally { _selection = previous; }
    }

    internal static bool BaseFallback(string file) => ScenarioHistory.ReadsBaseFolder &&
        !ModOverlayPolicy.IsBaseFileExcluded($"history/units/{ScenarioHistory.BaseFolder}/{file}");

    internal static void Seed(Campaign campaign) => Bind(campaign, _selection, new OpeningFleetLayers());

    internal static void Refresh(Campaign campaign, Layer[] layers) => Bind(campaign, layers, null);

    private static void Bind(Campaign campaign, Layer[] layers, OpeningFleetLayers fleets)
    {
        using var visibility = layers is null ? null :
            ModOverlayPolicy.PushScope(layers.Select(l => l.Policy), out _);
        using var patches = layers is null ? null :
            ModJsonPatcher.PushScope(layers.Select(l => new ModPatchSource(l.Policy.ModId, l.Root)), out _);

        // A previous mod may have populated the cache under the same bookmark key.
        MilitaryBootstrap.ResetPersonnel();
        if (layers != null)
        {
            UnitTypeCatalog.ResetCatalog();
            foreach (var layer in layers) layer.ApplyTemplates();
            foreach (var layer in layers) Apply(campaign, layer, fleets);
        }
        if (fleets is null) return;
        MilitaryBootstrap.Seed(campaign);
        NavalBootstrap.Seed(campaign, fleets);
    }

    // Late binding may refresh the daily numerical baseline, but never live ships or units.
    internal static void Apply(Campaign c, Layer layer, OpeningFleetLayers fleets = null)
    {
        if (string.IsNullOrWhiteSpace(layer.Root)) return;
        try
        {
            var directory = Path.Combine(layer.Root, "history", "units");
            var files = GameDataLoader.TopLevelDataFiles(directory, "history/units",
                layer.Errors, ScenarioHistory.BookmarkFolders(c));
            // An own scenario already read its package's bookmark subfolder.
            // A top-level entry is still distinct and remains active.
            bool own = IsScenarioRoot(c, layer.Root);
            foreach (var file in files)
                if (!own || SamePath(Path.GetDirectoryName(file), directory))
                    Read(file, layer, fleets);
        }
        catch (Exception ex) { layer.Errors.Add($"history/units: {ex.Message}"); }
    }

    private static bool IsScenarioRoot(Campaign c, string root) =>
        c.OwnWorld && ScenarioHistory.Root.Length > 0 && SamePath(root, ScenarioHistory.Root);

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static void Read(string file, Layer layer, OpeningFleetLayers fleets)
    {
        var name = Path.GetFileName(file);
        try
        {
            // Prime the stock document snapshots before resolving inline mod patches.
            MilitaryBootstrap.Personnel("", 0);
            var text = StructuredData.ReadJson(file);
            if (ModJsonPatcher.IsActive)
                text = ModJsonPatcher.TransformModJson("history/units", name, text, layer.Policy.ModId, layer.Errors);
            using var document = JsonDocument.Parse(text, GameDataLoader.ForgivingJson);
            var row = document.RootElement;
            if (row.ValueKind != JsonValueKind.Object) return;
            MilitaryBootstrap.MergeOpening(row);
            fleets?.Add(row, name, layer.Errors);
        }
        catch (Exception ex) { layer.Errors.Add($"history/units/{name}: {ex.Message}"); }
    }
}
