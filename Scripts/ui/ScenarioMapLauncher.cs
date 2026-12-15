using System;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private void OpenScenarioMapEditor()
    {
        if (_networkConnected || _isLoading || _campaign?.ProvinceMap is null) return;
        // Serialize before replacing the workshop: failure leaves its navigation intact.
        var id = "map_" + Guid.NewGuid().ToString("N")[..12];
        ScenarioMapDraft draft;
        try { draft = new ScenarioMapDraft(SaveSystem.ExportScenarioJson(_campaign, id), _campaign.ProvinceMap.ProvinceCount, id); }
        catch (Exception e) { GD.PushWarning("Map editor: " + e.Message); return; }
        MountScenarioMapEditor(draft);
    }

    private CancellationTokenSource _workshopCopy;

    private async void OpenAuthoredScenarioMapEditor(ScenarioEntry entry, Label error)
    {
        if (_networkConnected || _isLoading || _campaign?.ProvinceMap is null || _workshopCopy is not null) return;
        try
        {
            if (entry.WorldFile.Length == 0)
            {
                // A generated bookmark has no editable file. Open its starting world,
                // independently of the player's current date, map edits and saves.
                using var cancel = new CancellationTokenSource();
                var restore = WorkshopScenarioLoader.CaptureCatalogs();
                _workshopCopy = cancel;
                try
                {
                    MapCatalog.SetActiveMap(RunningMapId());
                    var (copy, surface) = await ScenarioMapEditor.PrepareWithProgress(
                        _authorCanvas, _modLoader, entry, AuthorRoot, cancel);
                    MountScenarioMapEditor(copy, surface, entry.Id);
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
                finally
                {
                    _workshopCopy = null;
                    restore();
                }
                return;
            }
            var copyId = "map_" + Guid.NewGuid().ToString("N")[..12];
            // Opens on the running map: the scenario's own world for it, or its world carried over.
            var draft = ScenarioMapDraft.OpenForEditing(entry, _campaign.ProvinceMap.ProvinceCount, AuthorRoot, copyId);
            MountScenarioMapEditor(draft, sourceId: entry.Id);
        }
        catch (Exception e)
        {
            if (error is not null && !IsInstanceValid(error)) return;
            if (error is null)
            {
                OpenScenarioLibrary();
                error = _authorCanvas?.FindChild("ScenarioOpenError", true, false) as Label;
            }
            if (error is not null)
            {
                error.Text = Tr("Could not open scenario") + ": " + e.Message;
                error.Show();
            }
            else GD.PushWarning(e.Message);
        }
    }

    /// <summary>
    /// The map the editor draws <paramref name="mapId"/> with: the running campaign's topology when it is that
    /// map, otherwise the map read from its picture. Reading one is about a tenth of a second on a computer.
    /// </summary>
    private ScenarioMapSurface ScenarioSurfaceFor(string mapId) =>
        _campaign?.ProvinceMap is { } running && string.Equals(RunningMapId(), mapId, StringComparison.Ordinal)
            ? ScenarioMapSurface.FromTopology(mapId, running)
            : ScenarioMapSurface.FromGrid(MapProvinceGrid.Load(mapId));

    private string RunningMapId() =>
        MapCatalog.MapIdForProvinceCount(string.IsNullOrWhiteSpace(_campaign?.MapId) ? MapCatalog.ActiveMapId : _campaign.MapId,
            _campaign?.ProvinceMap?.ProvinceCount ?? 0);

    private void MountScenarioMapEditor(ScenarioMapDraft draft, ScenarioMapSurface surface = null, string sourceId = null)
    {
        surface ??= ScenarioSurfaceFor(draft.MapId);
        var editor = GD.Load<PackedScene>("res://Scenes/ScenarioMapEditor.tscn").Instantiate<ScenarioMapEditor>();
        editor.Draft = draft; editor.Surface = surface; editor.ModRoot = AuthorRoot;
        // Over the map editor rather than instead of it: its draft stays open and unsaved work survives.
        editor.OpenFlagEditor = OpenFlagEditorWindow;
        editor.ConfigureScenarioPicker(_modLoader, sourceId ?? _campaign?.ScenarioId, keepCatalogs: false,
            (next, grid, id) => MountScenarioMapEditor(next, grid, id));
        editor.ExitRequested = () =>
        {
            if (editor.Draft.HasSavedVersion) _authorScenarioId = editor.Draft.Id;
            OpenScenarioLibrary();
        };
        editor.SwitchMapRequested = mapId => SwitchScenarioMap(editor, mapId);
        var rows = AuthorWindow("Map & scenario editor", () => editor.ExitRequested?.Invoke(), "Back to scenarios");
        _authorMap = editor;
        editor.SizeFlagsVertical = SizeFlags.ExpandFill; editor.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        rows.AddChild(editor);
    }

    /// <summary>
    /// The editor's draft on another map format. The world is written out here, on the main thread, where the
    /// editor touches it; reading the other map and carrying the world over run beside it, behind the editor's
    /// shade, and the editor is mounted anew on the result. The game keeps running the map it runs.
    /// </summary>
    private async void SwitchScenarioMap(ScenarioMapEditor editor, string mapId)
    {
        var draft = editor.Draft;
        var known = editor.Surface?.Grid;
        string exported;
        try { exported = draft.Export(); }
        catch (Exception e) { editor.MapSwitchFailed(e.Message); return; }
        try
        {
            var (next, surface) = await Task.Run(() =>
            {
                var target = ScenarioSurfaceFor(mapId);
                return (draft.CarryTo(mapId, known, exported), target);
            });
            if (!IsInstanceValid(editor) || !ReferenceEquals(_authorMap, editor)) return;
            MountScenarioMapEditor(next, surface, editor.ScenarioSource);
        }
        catch (Exception e)
        {
            GD.PushWarning("Map editor: " + e.Message);
            if (IsInstanceValid(editor)) editor.MapSwitchFailed(e.Message);
        }
    }
}
