using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ScenarioMapEditor
{
    internal string ScenarioSource { get; private set; }
    private ModLoader _scenarioPackages;
    private Action<ScenarioMapDraft, ScenarioMapSurface, string> _mountScenario;
    private bool _keepScenarioCatalogs;
    private CancellationTokenSource _scenarioSwitch;
    private OptionButton _scenarioPicker;
    private Button _scenarioOpen;
    private IReadOnlyList<ScenarioEntry> _scenarioEntries = Array.Empty<ScenarioEntry>();

    internal void ConfigureScenarioPicker(ModLoader packages, string sourceId, bool keepCatalogs,
        Action<ScenarioMapDraft, ScenarioMapSurface, string> mount)
    {
        _scenarioPackages = packages;
        _mountScenario = mount;
        ScenarioSource = sourceId ?? "";
        _keepScenarioCatalogs = keepCatalogs;
    }

    private void AddScenarioPicker(HBoxContainer row)
    {
        if (_mountScenario is null) return;
        _scenarioPicker = new OptionButton
        {
            Name = "MapScenarioPicker", FitToLongestItem = false, ClipText = true,
            CustomMinimumSize = new Vector2(192, 0), SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = .45f
        };
        _scenarioPicker.ItemSelected += _ => RefreshScenarioAction();
        row.AddChild(_scenarioPicker);
        _scenarioOpen = ActionButton("MapScenarioOpen", "workshop.navigation.open", RequestScenarioSwitch);
        row.AddChild(_scenarioOpen);
        RefreshScenarioChoices();
    }

    private void RefreshScenarioChoices()
    {
        if (_scenarioPicker is null) return;
        _scenarioPicker.Clear();
        _scenarioEntries = Array.Empty<ScenarioEntry>();
        try
        {
            _scenarioEntries = WorkshopScenarioLoader.MenuOrder(ScenarioLibrary.Discover(
                _scenarioPackages.Packages.Select(p => p.PhysicalRoot), Path.Combine(ModRoot, "scenarios")));
            for (int i = 0; i < _scenarioEntries.Count; i++)
            {
                var entry = _scenarioEntries[i];
                _scenarioPicker.AddItem(Loc.Get(entry.Name));
                _scenarioPicker.SetItemMetadata(i, entry.Id);
                _scenarioPicker.GetPopup().SetItemTooltip(i, entry.Id + "\n" + Loc.Get(entry.Description));
            }
        }
        catch (Exception ex)
        {
            GD.PushWarning("[scenario-editor] " + ex.Message);
            if (_status is not null) _status.Text = Loc.Get("Could not open scenario") + Loc.Colon + ex.Message;
        }
        ResetScenarioChoice();
    }

    private void ResetScenarioChoice()
    {
        var index = -1;
        for (int i = 0; i < _scenarioEntries.Count; i++)
            if (_scenarioEntries[i].Id == ScenarioSource) { index = i; break; }
        _scenarioPicker.Select(index);
        if (index < 0) _scenarioPicker.Text = Loc.Get("workshop.navigation.select");
        RefreshScenarioAction();
    }

    private void RefreshScenarioAction()
    {
        int selected = _scenarioPicker.Selected;
        _scenarioOpen.Disabled = selected < 0 || selected >= _scenarioEntries.Count;
        _scenarioPicker.TooltipText = !_scenarioOpen.Disabled ? _scenarioPicker.GetItemText(selected) : "";
    }

    private void RequestScenarioSwitch()
    {
        int choice = _scenarioPicker.Selected;
        if (_scenarioSwitch is not null || _switchShade is not null ||
            choice < 0 || choice >= _scenarioEntries.Count) return;
        _map.FinishStroke();
        var entry = _scenarioEntries[choice];
        if (!Draft.Dirty && !(Draft.IsBlankWorld && !Draft.HasSavedVersion))
        {
            SwitchScenario(entry);
            return;
        }

        // Any edits must be saved or the switch is cancelled. A failed validation
        // keeps the same document, including its undo chain, in the same editor.
        var dialog = new ConfirmationDialog
        {
            Name = "MapScenarioConfirm", Title = Loc.Get("Unsaved changes"),
            DialogText = Loc.Format("workshop.navigation.protect", Loc.Get(entry.Name)),
            OkButtonText = Loc.Get("workshop.navigation.save_open"),
            CancelButtonText = Loc.Get("Cancel"), Exclusive = true
        };
        AddChild(dialog);
        dialog.Canceled += () => { dialog.QueueFree(); ResetScenarioChoice(); };
        dialog.Confirmed += () =>
        {
            dialog.Hide();
            dialog.QueueFree();
            if (!SaveForSwitch()) { ResetScenarioChoice(); return; }
            RefreshStatus();
            RefreshMapNote();
            var destination = FindChild("ScenarioSaveDestination", true, false) as Label;
            if (destination is not null)
                destination.Text = Loc.Get("Editing a saved workspace scenario. Saving updates this scenario with backups.");
            RefreshScenarioChoices();
            SwitchScenario(entry);
        };
        dialog.PopupCentered();
    }

    private async void SwitchScenario(ScenarioEntry entry)
    {
        if (_scenarioSwitch is not null) return;
        using var cancel = new CancellationTokenSource();
        _scenarioSwitch = cancel;
        var restore = WorkshopScenarioLoader.CaptureCatalogs();
        bool mounted = false;
        try
        {
            if (Draft.OnCatalogueMap) MapCatalog.SetActiveMap(Draft.MapId);
            var (draft, surface) = await PrepareWithProgress(this, _scenarioPackages, entry, ModRoot, cancel);
            _mountScenario(draft, surface, entry.Id);
            mounted = true;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex)
        {
            GD.PushWarning("[scenario-editor] " + ex.Message);
            if (IsInstanceValid(_status)) _status.Text = Loc.Get("Could not open scenario") + Loc.Colon + ex.Message;
        }
        finally
        {
            // A paused playing session must retain its own data layer. The detached
            // main-menu editor keeps the newly selected scenario until the user exits.
            if (!mounted || !_keepScenarioCatalogs) restore();
            _scenarioSwitch = null;
            if (!mounted && IsInstanceValid(_scenarioPicker)) ResetScenarioChoice();
        }
    }

    // Both the in-game workshop and the editor switcher prepare a detached copy.
    // The host keeps its original controls and data until this returns successfully.
    internal static async Task<(ScenarioMapDraft, ScenarioMapSurface)> PrepareWithProgress(
        Node parent, ModLoader packages, ScenarioEntry entry, string root, CancellationTokenSource cancel)
    {
        var waiting = new Window
        {
            Name = "MapScenarioLoading", Title = Loc.Get(entry.Name), Size = new Vector2I(420, 160),
            Theme = (parent as Control)?.Theme ?? ScenarioEditorTheme.Create(), Exclusive = true
        };
        parent.AddChild(waiting);
        var center = new CenterContainer();
        waiting.AddChild(center);
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var rows = new VBoxContainer { CustomMinimumSize = new Vector2(320, 0) };
        center.AddChild(rows);
        var status = Caption("Reading scenario");
        rows.AddChild(status);
        var back = ActionButton("MapScenarioCancel", "Cancel", cancel.Cancel);
        rows.AddChild(back);
        waiting.CloseRequested += cancel.Cancel;
        using var registration = cancel.Token.Register(() => { if (IsInstanceValid(back)) back.Disabled = true; });
        try
        {
            waiting.PopupCentered();
            var prepared = await WorkshopScenarioLoader.Prepare(packages, entry, root,
                entry.WorldFile.Length == 0, status, cancel.Token);
            if (!IsInstanceValid(parent) || !parent.IsInsideTree() || parent.IsQueuedForDeletion()) cancel.Cancel();
            cancel.Token.ThrowIfCancellationRequested();
            return prepared;
        }
        finally
        {
            if (IsInstanceValid(waiting)) { waiting.Hide(); waiting.QueueFree(); }
        }
    }
}
