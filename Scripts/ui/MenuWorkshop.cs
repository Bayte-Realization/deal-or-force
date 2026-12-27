using System;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class MainMenuScene
{
    private DealOrForceGame _frontWorkshop;

    // Mount the existing authoring controls on the menu. No game scene, campaign,
    // map textures or simulation jobs are needed to edit files and flags.
    private void OpenFrontWorkshop(DealOrForceGame.ScenarioAction action, ScenarioEntry entry, string root, Label error)
    {
        if (_frontWorkshop is not null) return;
        var chooser = _scenarioChooser;
        var start = Time.GetTicksUsec();
        _enteringScenario = true;
        chooser.Hide();
        void ReturnToMenu(DealOrForceGame.ScenarioAction? next, string destination)
        {
            if (_frontWorkshop is null) return;
            if (!string.IsNullOrEmpty(_frontWorkshop.SavedSourceId))
                _selectedScenarioId = _frontWorkshop.SavedSourceId;
            _frontWorkshop.QueueFree();
            _frontWorkshop = null;
            _enteringScenario = false;
            _scenarioModRoot = destination;
            if (next is { } route && entry is not null)
            {
                if (route == DealOrForceGame.ScenarioAction.Map && !EditorNeedsCodeMods())
                {
                    OpenMenuMapEditor(entry, destination, true, error);
                    return;
                }
                _enteringScenario = true;
                WantedScenarioAction = route;
                WantedAuthorRoot = destination;
                Enter(MenuIntent.Scenarios, entry.Id);
                return;
            }
            HideScenarioChooser();
            ShowScenarioChooser();
        }
        try
        {
            _frontWorkshop = DealOrForceGame.CreateFrontWorkshop(ReturnToMenu, root);
            AddChild(_frontWorkshop);
            _frontWorkshop.OpenFrontTool(action, entry);
            GD.Print($"[workshop] route=menu action={action} campaign=false build_us={Time.GetTicksUsec() - start}");
        }
        catch (Exception ex)
        {
            _frontWorkshop?.QueueFree();
            _frontWorkshop = null;
            _enteringScenario = false;
            chooser.Show();
            LogMenuError("Workshop", ex);
            error.Text = ex.Message;
            error.Show();
        }
    }
}

public partial class DealOrForceGame
{
    // Only the authoring controls are active on a menu host. Keep this callback
    // through _ExitTree so disposal cannot shut down the main menu's diagnostics.
    private Action<ScenarioAction?, string> _menuWorkshopExit;

    internal static DealOrForceGame CreateFrontWorkshop(Action<ScenarioAction?, string> exit, string root) =>
        new() { Name = "FrontWorkshop", MouseFilter = MouseFilterEnum.Ignore, _menuWorkshopExit = exit, _authorSelectedRoot = root };

    internal void OpenFrontTool(ScenarioAction action, ScenarioEntry entry = null)
    {
        _modLoader.Discover();
        switch (action)
        {
            case ScenarioAction.Studio: OpenModContentStudio(); break;
            case ScenarioAction.Flag: OpenFlagEditor(""); break;
            case ScenarioAction.Content: OpenContentEditor(); break;
            case ScenarioAction.Layout: OpenVisualLayoutEditor(); break;
            case ScenarioAction.SourceHistory: OpenScenarioSourceEditor(entry); break;
            case ScenarioAction.SourceBorders: OpenScenarioSourceEditor(entry, borders: true); break;
            default: throw new ArgumentOutOfRangeException(nameof(action));
        }
    }

    private void HandleWorkshopKeys(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true, Echo: false } key) return;
        var save = (key.CtrlPressed || key.MetaPressed) && Letter(key) == Key.S;
        if (!save && key.Keycode != Key.Escape) return;
        if (_authorCanvas.FindChildren("*", "Window", true, false).OfType<Window>().Any(w => w.Visible)) return;
        if (save && _saveScenarioSource is { } saveHistory)
        {
            GetViewport().SetInputAsHandled();
            saveHistory();
            return;
        }
        if (save && (!IsInstanceValid(_authorCode) || !IsInstanceValid(_authorTabs) || !_authorTabs.IsVisibleInTree())) return;
        GetViewport().SetInputAsHandled();
        if (save) AuthorOperation(true);
        else EscapeAuthorWindow();
    }
}
