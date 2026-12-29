// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;
using ScenarioAction = DealOrForce.DealOrForceGame.ScenarioAction;

namespace DealOrForce;

public partial class MainMenuScene
{
    private Task<IReadOnlyList<ScenarioEntry>> ReadScenarioList()
    {
        var roots = _menuMods.Packages.Select(p => p.PhysicalRoot).ToArray();
        var folder = Path.Combine(ScenarioWorkspace, "scenarios");
        return Task.Run(() => ScenarioLibrary.Discover(roots, folder));
    }

    /// <summary>Only the list of manifests is prepared ahead of navigation, never a campaign.</summary>
    private async void ShowScenarioChooser()
    {
        if (_scenarioChooser is not null) return;
        var started = Time.GetTicksUsec();
        var root = ScenarioWorkspace;
        var pending = _pendingScenarios ?? ReadScenarioList();
        _pendingScenarios = null;
        var chooser = CreateScenarioChooser();
        var compact = IsMobileOrTouchPlatform || chooser.Size.Y < 835;
        var rows = BuildScenarioPanel(chooser, compact);
        AddScenarioHeader(chooser, rows, compact);
        try
        {
            var entries = await pending;
            if (!IsCurrentChooser(chooser)) return;
            var options = new DealOrForceGame.BrowserOptions(entries.Count > 0, compact, root);
            var draft = new WorkshopMechanicsDraft();
            var browser = new DealOrForceGame.ScenarioBrowser(rows, options, id => _selectedScenarioId = id,
                (action, entry, error) => OpenScenarioAction(action, entry, error, draft));
            browser.Show(entries, _selectedScenarioId);
            GD.Print($"[scenario-menu] entries={entries.Count} build_us={Time.GetTicksUsec() - started}");
        }
        catch (Exception ex)
        {
            LogMenuError("ScenarioLibrary.Discover", ex);
            if (IsCurrentChooser(chooser))
                rows.AddChild(MenuCaption("Could not open scenario", 16, MenuChromeTheme.Paper));
        }
    }

    private bool IsCurrentChooser(Control chooser) =>
        IsInstanceValid(chooser) && _scenarioChooser == chooser && chooser.IsInsideTree();

    private Control CreateScenarioChooser()
    {
        var chooser = new Control { Name = "ScenarioChooser", MouseFilter = MouseFilterEnum.Stop };
        AddChild(chooser);
        chooser.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _scenarioChooser = chooser;
        // The campaign HUD installs its own drag handler later. Here the card
        // buttons would otherwise consume a swipe before it reached the list.
        if (IsMobileOrTouchPlatform) TouchScrollController.EnsureInstalled(chooser);
        _menu.Hide();
        return chooser;
    }

    private static VBoxContainer BuildScenarioPanel(Control chooser, bool compact)
    {
        var panel = new PanelContainer { Name = "ScenarioMenuPlate", ClipContents = true };
        MenuChromeTheme.StyleArchitecturalPlate(panel, brassCorners: true, padX: compact ? 17 : 26, padY: compact ? 12 : 22);
        chooser.AddChild(panel);
        void Fit()
        {
            var size = chooser.Size;
            var margin = Mathf.Clamp(size.X * .045f, 20f, 84f);
            var width = Mathf.Min(Mathf.Clamp(size.X * .72f, 1030f, 1220f), size.X - 2 * margin);
            var height = Mathf.Min(814f, size.Y - (compact ? 30f : 80f));
            panel.Size = new Vector2(width, height);
            panel.Position = new Vector2(margin, (size.Y - height) * .5f);
        }
        chooser.Resized += Fit;
        Fit();
        var rows = new VBoxContainer();
        rows.AddThemeConstantOverride("separation", compact ? 6 : 11);
        panel.AddChild(rows);
        return rows;
    }

    private void AddScenarioHeader(Control chooser, VBoxContainer rows, bool compact)
    {
        var root = ScenarioWorkspace;
        var height = IsMobileOrTouchPlatform ? 46 : compact ? 42 : 44;
        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 14);
        rows.AddChild(header);
        var caption = MenuCaption("Scenarios & workshop", compact ? 23 : 29, MenuChromeTheme.Paper, serif: true);
        caption.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        caption.HorizontalAlignment = HorizontalAlignment.Left;
        caption.ClipText = true;
        header.AddChild(caption);
        var destination = MenuCaption("", 13, MenuChromeTheme.PaperDim);
        var packageName = DealOrForceGame.AuthorPackageName(root);
        destination.Text = compact ? packageName : Loc.Format("Editing mod: {0}", packageName);
        destination.CustomMinimumSize = new Vector2(compact ? 185 : 256, 0);
        destination.ClipText = true;
        destination.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        destination.TooltipText = root;
        header.AddChild(destination);
        var mod = MenuAction("Create / select mod", () =>
            DealOrForceGame.ShowPackagePicker(chooser, root, GamePaths.Mods, chosen =>
            {
                _scenarioModRoot = chosen;
                HideScenarioChooser();
                ShowScenarioChooser();
            }), height);
        mod.Name = "ChooseScenarioMod";
        mod.CustomMinimumSize = new Vector2(188, mod.CustomMinimumSize.Y);
        header.AddChild(mod);
        var back = MenuAction("Back", HideScenarioChooser, height);
        back.Name = "ScenarioBack";
        back.CustomMinimumSize = new Vector2(104, back.CustomMinimumSize.Y);
        header.AddChild(back);
        rows.AddChild(MenuChromeTheme.CreateEngravedRule("ScenarioHeaderRule", 1f));
    }

    private void OpenScenarioAction(ScenarioAction action, ScenarioEntry entry, Label error, WorkshopMechanicsDraft draft)
    {
        if (_enteringScenario) return;
        if (OpensOnMenu(action, entry))
            OpenFrontWorkshop(action, entry, error, draft);
        else if (action is ScenarioAction.EditFile or ScenarioAction.Map)
            OpenMapAction(action, entry, error);
        else EnterScenarioAction(action, entry?.Id, _scenarioModRoot);
    }

    private void OpenMapAction(ScenarioAction action, ScenarioEntry entry, Label error)
    {
        if (entry is null) return;
        if (!EditorNeedsCodeMods())
        {
            OpenMenuMapEditor(entry, ScenarioWorkspace, action == ScenarioAction.Map, error);
            return;
        }
        // A generated scenario has no world file to update. The mod host opens a copy.
        if (entry.WorldFile.Length == 0) action = ScenarioAction.Map;
        GD.Print($"[scenario-editor] route=mod-host source={entry.Id} action={action}");
        EnterScenarioAction(action, entry.Id, ScenarioWorkspace);
    }

    private void EnterScenarioAction(ScenarioAction action, string id, string root)
    {
        _enteringScenario = true;
        WantedScenarioAction = action;
        WantedAuthorRoot = root;
        Enter(action == ScenarioAction.Play ? MenuIntent.NewCampaign : MenuIntent.Scenarios, id);
    }

    private void HideScenarioChooser()
    {
        if (_scenarioChooser is null) return;
        _scenarioChooser.Hide();
        // A newly selected workspace can reopen the chooser in this same frame.
        // Release the stable node name before Godot queues the old tree for deletion.
        RemoveChild(_scenarioChooser);
        _scenarioChooser.QueueFree();
        _scenarioChooser = null;
        _menu.Show();
    }
}
