using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class MainMenuScene
{
    private ScenarioMapEditor _menuMapEditor;
    private Action _cancelMenuMapLoad;
    private Action _restoreMenuCatalogs;
    private bool _changingEditorMap;
    private string ScenarioWorkspace => string.IsNullOrWhiteSpace(_scenarioModRoot)
        ? Path.Combine(GamePaths.Mods, "editor_workspace") : _scenarioModRoot;

    // Data packages can be applied to a detached day-zero world. Executable packages
    // require the normal mod host and its lifecycle, which do not exist on this screen.
    private bool EditorNeedsCodeMods() => _menuMods.Packages.Any(p =>
        p.Manifest.DeclaresWasm ||
        !string.IsNullOrWhiteSpace(p.Manifest.GdscriptEntry) ||
        !string.IsNullOrWhiteSpace(p.Manifest.EngineScriptEntry) ||
        !string.IsNullOrWhiteSpace(p.Manifest.CorecodeAssembly) ||
        !string.IsNullOrWhiteSpace(p.Manifest.CsharpAssembly) ||
        !string.IsNullOrWhiteSpace(p.Manifest.WorkerExecutable));

    private async void OpenMenuMapEditor(ScenarioEntry entry, string root, bool copy, Label error)
    {
        _enteringScenario = true;
        var chooser = _scenarioChooser;
        chooser.Hide();
        var loading = new CenterContainer { Name = "ScenarioEditorLoading", MouseFilter = MouseFilterEnum.Stop };
        AddChild(loading);
        loading.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var panel = new PanelContainer();
        MenuChromeTheme.StyleArchitecturalPlate(panel, brassCorners: true, padX: 24, padY: 18);
        loading.AddChild(panel);
        var rows = new VBoxContainer { CustomMinimumSize = new Vector2(300, 0) };
        panel.AddChild(rows);
        rows.AddChild(MenuCaption(entry.Name, 20, MenuChromeTheme.Paper, serif: true));
        var status = MenuCaption("Reading scenario", 16, MenuChromeTheme.PaperDim);
        rows.AddChild(status);
        using var cancel = new CancellationTokenSource();
        var back = MenuAction("Cancel", cancel.Cancel, 44);
        rows.AddChild(back);
        _cancelMenuMapLoad = cancel.Cancel;
        using var registration = cancel.Token.Register(() => { if (IsInstanceValid(back)) back.Disabled = true; });
        var token = cancel.Token;

        _restoreMenuCatalogs = WorkshopScenarioLoader.CaptureCatalogs();

        try
        {
            var started = Time.GetTicksUsec();
            var map = SettingsCatalog.Chosen("map_pack");
            if (!string.IsNullOrWhiteSpace(map)) MapCatalog.SetActiveMap(map);
            var (draft, surface) = await WorkshopScenarioLoader.Prepare(_menuMods, entry, root, copy, status, token);
            if (!IsInstanceValid(this) || !IsInsideTree() || chooser != _scenarioChooser) return;
            token.ThrowIfCancellationRequested();
            MountMenuMapEditor(draft, surface, root, entry.Id);
            GD.Print($"[scenario-editor] route=menu source={entry.Id} map={draft.MapId} countries={draft.Countries.Length} regions={draft.Regions.Length} year={draft.Settings.Year} copy={!draft.HasSavedVersion} open_us={Time.GetTicksUsec() - started}");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            LogMenuError("ScenarioMapEditor", ex);
            if (IsInstanceValid(error))
            {
                error.Text = Loc.Get("Could not open scenario") + Loc.Colon + ex.Message;
                error.Show();
            }
        }
        finally
        {
            _cancelMenuMapLoad = null;
            if (IsInstanceValid(loading)) loading.QueueFree();
            if (_menuMapEditor is null)
            {
                RestoreMenuCatalogs();
                _enteringScenario = false;
                if (IsInstanceValid(chooser)) chooser.Show();
            }
        }
    }

    private void MountMenuMapEditor(ScenarioMapDraft draft, ScenarioMapSurface surface, string root, string sourceId)
    {
        if (draft.ProvinceCount != surface.ProvinceCount || draft.MapId != surface.MapId)
            throw new InvalidDataException("This scenario and map use different provinces.");
        var editor = GD.Load<PackedScene>("res://Scenes/ScenarioMapEditor.tscn").Instantiate<ScenarioMapEditor>();
        editor.Draft = draft;
        editor.Surface = surface;
        editor.UseCampaignMap = surface.MapId == MapCatalog.ActiveMapId;
        editor.ModRoot = root;
        editor.ConfigureScenarioPicker(_menuMods, sourceId, keepCatalogs: true,
            (next, grid, id) => MountMenuMapEditor(next, grid, root, id));
        editor.OpenFlagEditor = tag =>
        {
            // Keep the exact inspector instance so Back restores its unfinished fields.
            var inspector = editor.GetChildren().OfType<Window>().FirstOrDefault(w => w.Visible);
            DealOrForceGame.ShowWorkshopFlagWindow((Node)inspector ?? editor, tag, root, () =>
            {
                if (inspector is null) { editor.RequestClose(); return; }
                var confirm = new ConfirmationDialog
                {
                    Title = Loc.Get("Unsaved changes"), DialogText = Loc.Get("Discard unsaved changes?"), Exclusive = true
                };
                inspector.AddChild(confirm);
                confirm.Confirmed += () => editor.ExitRequested?.Invoke();
                confirm.Canceled += () => confirm.QueueFree();
                confirm.PopupCentered();
            }, editor.Draft);
        };
        editor.SwitchMapRequested = map => SwitchMenuEditorMap(editor, map);
        editor.ExitRequested = () =>
        {
            if (_menuMapEditor != editor || _changingEditorMap) return;
            _menuMapEditor = null;
            editor.GetParent().QueueFree();
            RestoreMenuCatalogs();
            _enteringScenario = false;
            if (!editor.Draft.HasSavedVersion) _scenarioChooser.Show();
            else
            {
                // Refresh the library after Save but keep the original selected card.
                HideScenarioChooser();
                ShowScenarioChooser();
            }
        };
        var plate = new PanelContainer { Name = "MenuMapWorkshop", MouseFilter = MouseFilterEnum.Stop };
        MenuChromeTheme.StyleArchitecturalPlate(plate, padX: 12, padY: 10);
        var previous = _menuMapEditor;
        AddChild(plate);
        plate.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        plate.AddChild(editor);
        TouchSafeFrame.Protect(plate);
        _menuMapEditor = editor;
        if (previous is not null)
        {
            // Both controls coexist until this frame ends. Transfer the stable
            // name only after the replacement has been successfully mounted.
            var oldPlate = previous.GetParent();
            oldPlate.Name = "PreviousMenuMapWorkshop";
            oldPlate.QueueFree();
            plate.Name = "MenuMapWorkshop";
        }
    }

    private async void SwitchMenuEditorMap(ScenarioMapEditor editor, string mapId)
    {
        if (_changingEditorMap || _menuMapEditor != editor) return;
        _changingEditorMap = true;
        try
        {
            var draft = editor.Draft;
            var grid = editor.Surface.Grid;
            var json = draft.Export();
            var (next, surface) = await Task.Run(() =>
                (draft.CarryTo(mapId, grid, json), ScenarioMapSurface.FromGrid(MapProvinceGrid.Load(mapId))));
            if (IsInstanceValid(editor) && _menuMapEditor == editor && editor.IsInsideTree())
                MountMenuMapEditor(next, surface, editor.ModRoot, editor.ScenarioSource);
        }
        catch (Exception ex)
        {
            if (IsInstanceValid(editor)) editor.MapSwitchFailed(ex.Message);
        }
        finally { _changingEditorMap = false; }
    }

    private void CloseMenuMapEditor()
    {
        if (_changingEditorMap || _menuMapEditor.CancelGesture()) return;
        if (!_menuMapEditor.GetChildren().OfType<Window>().Any(w => w.Visible))
            _menuMapEditor.RequestClose();
    }

    private void RestoreMenuCatalogs()
    {
        var restore = _restoreMenuCatalogs;
        _restoreMenuCatalogs = null;
        restore?.Invoke();
    }
}
