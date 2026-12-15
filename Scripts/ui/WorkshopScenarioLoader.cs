using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

// A detached scenario source for the front-end and the map editor. No play
// session, save slot, simulation worker or campaign clock is started here.
internal static class WorkshopScenarioLoader
{
    // Manifest names can be localization keys. Keep the default first, followed by
    // older bookmarks, and retain discovery order for equally dated or undated mods.
    internal static ScenarioEntry[] MenuOrder(System.Collections.Generic.IEnumerable<ScenarioEntry> entries) =>
        entries.OrderByDescending(e => e.Id == "2024")
            .ThenByDescending(e => e.Manifest is { } m && m.TryResolveStartDate(out var date, out _)
                ? date.DayNumber : int.MinValue).ToArray();

    internal static Action CaptureCatalogs()
    {
        var history = (ScenarioHistory.Folder, ScenarioHistory.Root, ScenarioHistory.Inherits);
        var content = ScenarioContent.Folders;
        var layer = ModOverlayPolicy.ScenarioLayer;
        var previousMap = MapCatalog.ActiveMapId;
        return () =>
        {
            MapCatalog.SetActiveMap(previousMap);
            ModOverlayPolicy.SetScenarioLayer(layer);
            ScenarioHistory.Use(history.Folder, history.Root, history.Inherits);
            ScenarioContent.Use(content);
        };
    }

    internal static async Task<(ScenarioMapDraft, ScenarioMapSurface)> Prepare(DealOrForce.Modding.ModLoader mods,
        ScenarioEntry entry, string root, bool copy, Label status, CancellationToken token)
    {
        var copyId = "map_" + Guid.NewGuid().ToString("N")[..12];
        var mapId = MapCatalog.ActiveMapId;
        // A different package or workspace can override the same ID. Recheck
        // the selected document pair before opening any editable local file.
        var roots = mods.Packages.Select(p => p.PhysicalRoot).ToArray();
        var selected = await Task.Run(() => ScenarioLibrary.Discover(roots, Path.Combine(root, "scenarios"))
            .FirstOrDefault(e => e.Id == entry.Id), token);
        token.ThrowIfCancellationRequested();
        if (selected is null || selected.ManifestFile != entry.ManifestFile || selected.WorldFile != entry.WorldFile)
            throw new InvalidDataException("Scenario files changed. Reopen the scenario library before editing.");
        entry = selected;
        if (!copy && !string.IsNullOrEmpty(entry.WorldFile))
        {
            return await Task.Run(() =>
            {
                ModOverlayPolicy.SetScenarioLayer(ScenarioLibrary.LayerOf(entry.Manifest));
                var surface = ScenarioMapSurface.FromGrid(MapProvinceGrid.Load(mapId));
                token.ThrowIfCancellationRequested();
                return (ScenarioMapDraft.OpenForEditing(entry, surface.ProvinceCount, root, copyId), surface);
            }, token);
        }

        // Match StartCampaignAsync and BindCampaignMods, without binding a globe,
        // starting a simulation worker, issuing commands or touching a save slot.
        var seed = SettingsCatalog.Flag("fresh_world_each_game") ? CampaignSeedSelection.Roll() : 20260830;
        var switches = new MechanicPlan().StartSwitches();
        var world = await Task.Run(() => ScenarioLibrary.Create(entry, seed, startSwitches: switches), token);
        token.ThrowIfCancellationRequested();
        if (!GodotObject.IsInstanceValid(status) || !status.IsInsideTree()) throw new OperationCanceledException();
        status.Text = Loc.Get("Preparing map");
        world.IsPaused = true;
        if (entry.WorldFile.Length == 0)
        {
            world.MapId = mapId;
            if ((entry.Id == "2024" || world.OwnWorld) && (mods.Packages.Count > 0 || ModOverlayPolicy.IsActive))
            {
                mods.ApplyCampaignData(world);
                MarketSystem.Seed(world);
                world.History.Reset();
                world.History.Capture(world, true);
            }
        }
        return await Task.Run(() =>
        {
            if (!string.Equals(entry.Id, world.ScenarioId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Scenario identity changed. Reopen the scenario library.");
            // Build from the active rasters after data overlays. Resetting the catalog
            // here would silently drop a mod's province and hydrology overrides.
            if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                    WorldMapSource.Width, WorldMapSource.Height, out var topology, out var reason))
                throw new InvalidDataException(reason);
            token.ThrowIfCancellationRequested();
            if (MapRasterCatalog.TryLoadHydrology(WorldMapSource.Width, WorldMapSource.Height, out var hydrology, out _))
                topology.AttachHydrology(hydrology);
            world.AttachProvinceTopology(topology);
            token.ThrowIfCancellationRequested();
            // A country may control no province at this resolution (SLV, compact
            // 1986). The simulation leaves its undeployed units at (-1, -1).
            // The scenario format reserves province 0 for no province. Translate
            // only that sentinel in this detached copy, never invent a location.
            if (entry.WorldFile.Length == 0)
                foreach (var army in world.Armies)
                    if (army.ProvinceId == -1 && army.StateMapIndex == -1)
                        army.ProvinceId = 0;
            var json = SaveSystem.ExportScenarioJson(world, copyId);
            token.ThrowIfCancellationRequested();
            var draft = new ScenarioMapDraft(json, topology.ProvinceCount, copyId);
            return (draft, ScenarioMapSurface.FromTopology(mapId, topology));
        }, token);
    }
}
