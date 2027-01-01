using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

// Owned by one scenario browser. No campaign, scene or UI node survives closing the editor.
internal sealed class WorkshopMechanicsDraft
{
    private string _source;
    internal string Tab;
    internal MechanicPlan Plan { get; private set; }

    internal void Select(ScenarioEntry entry)
    {
        if (_source == entry.ManifestFile) return;
        _source = entry.ManifestFile;
        Plan = new MechanicPlan();
        Tab = null;
    }
}

public partial class MainMenuScene
{
    private DealOrForceGame _frontWorkshop;

    private bool OpensOnMenu(DealOrForceGame.ScenarioAction action, ScenarioEntry entry) => action switch
    {
        DealOrForceGame.ScenarioAction.Studio or DealOrForceGame.ScenarioAction.Flag
            or DealOrForceGame.ScenarioAction.Content or DealOrForceGame.ScenarioAction.Layout
            or DealOrForceGame.ScenarioAction.SourceHistory or DealOrForceGame.ScenarioAction.SourceBorders => true,
        // A world file contains saved rules and packages may add switches during their own startup.
        DealOrForceGame.ScenarioAction.Mechanics => _menuMods.Packages.Count == 0 &&
            entry is { WorldFile.Length: 0, Manifest: not null } &&
            MechanicDefaults.Within(GameDataLoader.DataFolder("scenarios"), entry.ManifestFile),
        _ => false
    };

    // Mount the existing authoring controls on the menu. No game scene, campaign,
    // map textures or simulation jobs are needed to edit files and flags.
    private void OpenFrontWorkshop(DealOrForceGame.ScenarioAction action, ScenarioEntry entry,
        Label error, WorkshopMechanicsDraft mechanics)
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
            ReleaseFrontWorkshop();
            _scenarioModRoot = destination;
            if (action == DealOrForceGame.ScenarioAction.Mechanics) RestoreMechanicsOpener(chooser);
            else if (next is { } route && entry is not null) ContinueInWorkshop(route, entry, error);
            else
            {
                HideScenarioChooser();
                ShowScenarioChooser();
            }
        }
        try
        {
            _frontWorkshop = DealOrForceGame.CreateFrontWorkshop(ReturnToMenu, ScenarioWorkspace);
            AddChild(_frontWorkshop);
            _frontWorkshop.OpenFrontTool(action, entry, mechanics);
            GD.Print($"[workshop] route=menu action={action} campaign=false build_us={Time.GetTicksUsec() - start}");
        }
        catch (Exception ex)
        {
            ReleaseFrontWorkshop();
            chooser.Show();
            LogMenuError("Workshop", ex);
            error.Text = ex.Message;
            error.Show();
        }
    }

    private void ReleaseFrontWorkshop()
    {
        _frontWorkshop?.CloseFrontTool();
        _frontWorkshop = null;
        _enteringScenario = false;
    }

    private static void RestoreMechanicsOpener(Control chooser)
    {
        chooser.Show();
        if (chooser.FindChild("OpenWorldMechanics", true, false) is Button button) button.GrabFocus();
    }

    private void ContinueInWorkshop(DealOrForceGame.ScenarioAction route, ScenarioEntry entry, Label error)
    {
        if (route == DealOrForceGame.ScenarioAction.Map && !EditorNeedsCodeMods())
        {
            OpenMenuMapEditor(entry, _scenarioModRoot, true, error);
            return;
        }
        _enteringScenario = true;
        WantedScenarioAction = route;
        WantedAuthorRoot = _scenarioModRoot;
        Enter(MenuIntent.Scenarios, entry.Id);
    }
}

public partial class DealOrForceGame
{
    // Only the authoring controls are active on a menu host. Keep this callback
    // through _ExitTree so disposal cannot shut down the main menu's diagnostics.
    private Action<ScenarioAction?, string> _menuWorkshopExit;
    private ScenarioCatalogScope _menuRulesScope;
    private WorkshopMechanicsDraft _menuRulesDraft;

    internal static DealOrForceGame CreateFrontWorkshop(Action<ScenarioAction?, string> exit, string root) =>
        new() { Name = "FrontWorkshop", MouseFilter = MouseFilterEnum.Ignore, _menuWorkshopExit = exit, _authorSelectedRoot = root };

    internal void OpenFrontTool(ScenarioAction action, ScenarioEntry entry, WorkshopMechanicsDraft mechanics)
    {
        _modLoader.Discover();
        if (action == ScenarioAction.Mechanics) OpenMenuMechanics(entry, mechanics);
        else OpenAuthorEditor(action, entry);
    }

    private void OpenAuthorEditor(ScenarioAction action, ScenarioEntry entry)
    {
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

    private void OpenMenuMechanics(ScenarioEntry selected, WorkshopMechanicsDraft draft)
    {
        // A package can be enabled or a local override created while the chooser is open.
        // Never show the rules of the wrong source, or start executable mods in the menu.
        var entry = MenuRulesSource(selected) ??
            throw new InvalidDataException(Loc.Format("scenario.source.missing_fmt", selected.Id));

        _menuRulesScope = new ScenarioCatalogScope(declarePeoples: false);
        TreeExiting += ReleaseMenuRules;
        _campaign = ScenarioLibrary.ReadMechanics(entry);
        _pickerScenarioEntry = DefaultOpening(entry) ? null : entry;
        draft.Select(entry);
        _menuRulesDraft = draft;
        _workshopMechanics = draft.Plan;
        _mechanicsTab = draft.Tab ?? MechanicsSetsTab;
        if (Platform.PlatformProfile.Current?.IsTouchPrimary == true) TouchScrollController.EnsureInstalled(this);
        ShowWorldMechanics(fromWorkshop: true);
    }

    private ScenarioEntry MenuRulesSource(ScenarioEntry selected)
    {
        if (_modLoader.Packages.Count != 0) return null;
        var local = Path.Combine(AuthorRoot, "scenarios");
        var entry = ScenarioLibrary.Discover(Array.Empty<string>(), local).FirstOrDefault(e => e.Id == selected.Id);
        return entry?.ManifestFile == selected.ManifestFile && entry.WorldFile == selected.WorldFile ? entry : null;
    }

    internal void CloseFrontTool()
    {
        ReleaseMenuRules();
        QueueFree();
    }

    private void ReleaseMenuRules()
    {
        if (_menuRulesScope is not { } scope) return;
        _menuRulesScope = null;
        if (_menuRulesDraft is not null) _menuRulesDraft.Tab = _mechanicsTab;
        _campaign = null;
        try { scope.Dispose(); }
        catch (Exception ex) { DiagnosticLogs.Write("errors", $"WORKSHOP_RESTORE {ex.Message}"); }
    }

    private void HandleWorkshopKeys(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true, Echo: false } key) return;
        var action = WorkshopShortcut(key);
        if (action is null) return;
        GetViewport().SetInputAsHandled();
        action();
    }

    private Action WorkshopShortcut(InputEventKey key)
    {
        bool escape = key.Keycode == Key.Escape;
        if (_mechanicsLayer is { Visible: true }) return escape ? HideWorldMechanics : null;
        if (!IsInstanceValid(_authorCanvas)) return null;
        if (!escape && !IsWorkshopSave(key)) return null;
        if (_authorCanvas.FindChildren("*", "Window", true, false).OfType<Window>().Any(w => w.Visible)) return null;
        return escape ? EscapeAuthorWindow : _saveScenarioSource ?? SaveAuthorCode();
    }

    private static bool IsWorkshopSave(InputEventKey key) =>
        (key.CtrlPressed || key.MetaPressed) && Letter(key) == Key.S;

    private Action SaveAuthorCode()
    {
        if (!IsInstanceValid(_authorCode) || !IsInstanceValid(_authorTabs) || !_authorTabs.IsVisibleInTree()) return null;
        return () => AuthorOperation(true);
    }
}
