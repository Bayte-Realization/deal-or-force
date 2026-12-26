using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The settings page "Mods", in the menu and in a campaign, on a computer and on a phone: every installed mod
/// with a switch, its place in the order, the version it was made for and the files it fights another mod over;
/// a mod file (<c>.dofmod</c>) installed from the disk or saved for someone else. It writes the same profile the
/// launcher writes, so both show one choice.
/// </summary>
public static class ModManagerRows
{
    private const int TouchHeight = 48;

    public static void Build(VBoxContainer parent, bool campaignRunning, Action saved = null, string message = null)
    {
        var loader = new ModLoader();
        loader.Discover();
        var selection = LauncherSelection.Read();
        var mods = loader.AvailableMods.ToList();
        var order = mods.Select(p => p.Manifest.Id).ToList();

        var heading = DealOrForceGame.RowLabel(Loc.Get("MOD_MANAGER_HEADING"), 20, MenuChromeTheme.Paper);
        MenuChromeTheme.StyleExistingLabel(heading, 20, MenuChromeTheme.Paper, serif: true);
        parent.AddChild(heading);
        var notice = Caption(Loc.Get(campaignRunning ? "MOD_MANAGER_APPLY_RESTART_IDLE" : "MOD_MANAGER_APPLY_NEXT"), MenuChromeTheme.BrassHi);
        parent.AddChild(notice);
        if (!string.IsNullOrEmpty(message)) notice.Text = message;

        void Changed(string text)
        {
            notice.Text = text;
            saved?.Invoke();
        }
        void Rebuild(string message = null)
        {
            foreach (var child in parent.GetChildren()) { parent.RemoveChild(child); child.QueueFree(); }
            Build(parent, campaignRunning, saved, message);
        }

        var actions = new HFlowContainer();
        actions.AddThemeConstantOverride("h_separation", 8);
        actions.AddThemeConstantOverride("v_separation", 8);
        parent.AddChild(actions);
        actions.AddChild(Action(Loc.Get("MOD_MANAGER_INSTALL"), () => PickModFile(parent, file => Install(file, Changed, Rebuild, saved))));
        if (!OS.HasFeature("mobile"))
            actions.AddChild(Action(Loc.Get("MOD_MANAGER_OPEN_FOLDER"), () =>
            {
                Directory.CreateDirectory(GamePaths.Mods);
                OS.ShellOpen(GamePaths.Mods);
            }));
        if (campaignRunning && !OS.HasFeature("mobile"))
            actions.AddChild(Action(Loc.Get("MOD_MANAGER_RESTART"), () =>
            {
                OS.SetRestartOnExit(true, OS.GetCmdlineArgs());
                ApplicationExit.Request(parent);
            }));

        // Mod files left in a mods folder: the way onto a phone without a file picker is a cable and this folder.
        foreach (var file in WaitingModFiles())
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 10);
            parent.AddChild(row);
            var label = Caption(string.Format(Loc.Get("MOD_MANAGER_FOUND_FILE"), Path.GetFileName(file)), MenuChromeTheme.Paper);
            row.AddChild(label);
            row.AddChild(Action(Loc.Get("MOD_MANAGER_INSTALL_THIS"), () => Install(file, Changed, Rebuild, saved, removeFile: true)));
        }

        var folder = Caption(string.Format(Loc.Get("MOD_MANAGER_WHERE"), WhereToPutMods()), MenuChromeTheme.PaperFaint);
        parent.AddChild(folder);

        if (mods.Count == 0)
        {
            parent.AddChild(Caption(Loc.Get("MOD_MANAGER_EMPTY"), MenuChromeTheme.PaperDim));
            return;
        }

        var loaded = new HashSet<string>(loader.Packages.Where(p => !p.IsContentPack).Select(p => p.Manifest.Id), StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < mods.Count; index++)
        {
            var package = mods[index];
            var id = package.Manifest.Id;
            var requested = selection.IsEnabled(id, false, package.Manifest.Enabled);
            var panel = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            panel.AddThemeStyleboxOverride("panel", MenuChromeTheme.WellBox(16, 12));
            parent.AddChild(panel);
            var rows = new VBoxContainer();
            rows.AddThemeConstantOverride("separation", 6);
            panel.AddChild(rows);

            var top = new HBoxContainer();
            top.AddThemeConstantOverride("separation", 8);
            rows.AddChild(top);
            var toggle = Toggle(string.IsNullOrWhiteSpace(package.Manifest.Name) ? id : package.Manifest.Name, requested);
            toggle.SetMeta("mod_id", id);
            top.AddChild(toggle);
            var up = Action("▲", () => { SaveOrder(ModPackageTools.Move(order, id, -1)); Rebuild(Loc.Get(campaignRunning ? "MOD_MANAGER_APPLY_RESTART" : "MOD_MANAGER_SAVED")); saved?.Invoke(); }, square: true);
            up.Disabled = index == 0;
            up.TooltipText = Ui.Tip(Loc.Get("MOD_MANAGER_EARLIER"));
            top.AddChild(up);
            var down = Action("▼", () => { SaveOrder(ModPackageTools.Move(order, id, 1)); Rebuild(Loc.Get(campaignRunning ? "MOD_MANAGER_APPLY_RESTART" : "MOD_MANAGER_SAVED")); saved?.Invoke(); }, square: true);
            down.Disabled = index == mods.Count - 1;
            down.TooltipText = Ui.Tip(Loc.Get("MOD_MANAGER_LATER"));
            top.AddChild(down);

            var status = Caption(StatusLine(package, requested, loaded.Contains(id)), MenuChromeTheme.PaperFaint);
            rows.AddChild(status);
            var code = CodeLine(package);
            if (code.Length > 0) rows.AddChild(Caption(code, MenuChromeTheme.PaperFaint));
            var description = ReadDescription(package.PhysicalRoot);
            if (description.Length > 0) rows.AddChild(Caption(description, MenuChromeTheme.PaperDim));

            var bottom = new HFlowContainer();
            bottom.AddThemeConstantOverride("h_separation", 8);
            rows.AddChild(bottom);
            bottom.AddChild(Action(Loc.Get("MOD_MANAGER_EXPORT"), () =>
            {
                try
                {
                    var file = ModPackageTools.Export(package.PhysicalRoot, ExportFolder());
                    Changed(string.Format(Loc.Get("MOD_MANAGER_EXPORTED"), file));
                    if (!OS.HasFeature("mobile")) OS.ShellOpen(Path.GetDirectoryName(file));
                }
                catch (Exception error) { Changed(Loc.Get("MOD_MANAGER_FAILED") + " " + error.Message); }
            }));

            toggle.Toggled += enabled =>
            {
                try
                {
                    // Re-read so a launcher change made meanwhile is not overwritten.
                    var current = LauncherSelection.Read();
                    current.Mods[id] = enabled;
                    current.Save(LauncherSelection.WritePath);
                    var resolved = new ModLoader();
                    resolved.Discover();
                    var willLoad = resolved.Packages.Any(p => !p.IsContentPack && string.Equals(p.Manifest.Id, id, StringComparison.OrdinalIgnoreCase));
                    status.Text = StatusLine(package, enabled, willLoad);
                    Changed(Loc.Get(campaignRunning ? "MOD_MANAGER_APPLY_RESTART" : "MOD_MANAGER_SAVED"));
                }
                catch (Exception error)
                {
                    toggle.SetPressedNoSignal(!enabled);
                    Changed(Loc.Get("MOD_MANAGER_FAILED") + " " + error.Message);
                }
            };
        }

        var conflicts = ModPackageTools.Conflicts(loader.Packages.Where(p => !p.IsContentPack)
            .Select(p => (p.Manifest.Id, p.PhysicalRoot)));
        if (conflicts.Count > 0)
        {
            var title = Caption(Loc.Get("MOD_MANAGER_CONFLICTS"), MenuChromeTheme.BrassHi);
            parent.AddChild(title);
            foreach (var conflict in conflicts.Take(30))
                parent.AddChild(Caption(string.Format(Loc.Get("MOD_MANAGER_CONFLICT_LINE"), conflict.File,
                    string.Join(", ", conflict.Mods), conflict.Mods[^1]), MenuChromeTheme.PaperDim));
            if (conflicts.Count > 30)
                parent.AddChild(Caption(string.Format(Loc.Get("MOD_MANAGER_CONFLICT_MORE"), conflicts.Count - 30), MenuChromeTheme.PaperFaint));
        }
    }

    /// <summary>Forgets the player's switches and order: every mod goes back to what its manifest says.</summary>
    public static void Reset()
    {
        var loader = new ModLoader();
        loader.Discover();
        var selection = LauncherSelection.Read();
        foreach (var package in loader.AvailableMods) selection.Mods.Remove(package.Manifest.Id);
        selection.ModOrder.Clear();
        selection.Save(LauncherSelection.WritePath);
    }

    private static void SaveOrder(List<string> order)
    {
        var current = LauncherSelection.Read();
        current.ModOrder = order;
        current.Save(LauncherSelection.WritePath);
    }

    private static string StatusLine(ModPackage package, bool enabled, bool willLoad)
    {
        var parts = new List<string> { "v" + package.Manifest.Version };
        parts.Add(Loc.Get(!enabled ? "MOD_MANAGER_OFF" : willLoad ? "MOD_MANAGER_ON" : "MOD_MANAGER_BLOCKED"));
        if (!ModPackageTools.Fits(package.Manifest.SupportedGameVersion, GameBuildInfo.Version))
            parts.Add(string.Format(Loc.Get("MOD_MANAGER_MADE_FOR"), package.Manifest.SupportedGameVersion));
        // The count as well as the first: a mod with one typo and a mod with forty looked alike.
        if (package.Errors.Count == 1) parts.Add(package.Errors[0]);
        else if (package.Errors.Count > 1)
            parts.Add(string.Format(Loc.Get("MOD_MANAGER_ERRORS"), package.Errors.Count, package.Errors[0]));
        return string.Join(" · ", parts);
    }

    /// <summary>
    /// What code a mod runs, said before it is switched on: code is trusted, not sandboxed. A kind this
    /// device cannot run is named, so a phone player is not left wondering why half a mod is missing.
    /// </summary>
    private static string CodeLine(ModPackage package)
    {
        var manifest = package.Manifest;
        if (manifest.DeclaresWasm) return "WebAssembly · dof v1 · " + Loc.Get("Singleplayer");
        var kinds = new List<string>();
        var notHere = new List<string>();
        if (!string.IsNullOrWhiteSpace(manifest.CorecodeAssembly) || !string.IsNullOrWhiteSpace(manifest.CsharpAssembly)) kinds.Add("C#/F#");
        if (!string.IsNullOrWhiteSpace(manifest.GdscriptEntry)) kinds.Add("GDScript");
        if (!string.IsNullOrWhiteSpace(manifest.EngineScriptEntry))
        {
            kinds.Add("Luau");
            if (!EngineScriptMod.Available) notHere.Add("Luau");
        }
        if (!string.IsNullOrWhiteSpace(manifest.WorkerExecutable))
        {
            var worker = Loc.Get("MOD_MANAGER_CODE_WORKER");
            kinds.Add(worker);
            // A worker is a program of its own; a phone does not start one.
            if (OS.HasFeature("mobile")) notHere.Add(worker);
        }
        if (kinds.Count == 0) return "";
        var line = string.Format(Loc.Get("MOD_MANAGER_CODE"), string.Join(", ", kinds));
        if (notHere.Count > 0) line += " " + string.Format(Loc.Get("MOD_MANAGER_CODE_NOT_HERE"), string.Join(", ", notHere));
        return line;
    }

    private static string ReadDescription(string root)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "manifest.json")),
                new System.Text.Json.JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = System.Text.Json.JsonCommentHandling.Skip });
            return document.RootElement.TryGetProperty("description", out var text) && text.ValueKind == System.Text.Json.JsonValueKind.String
                ? text.GetString().Trim() : "";
        }
        catch { return ""; }
    }

    /// <summary>Where a person can put a mod: on a phone the one folder a cable reaches, on a computer the documents folder.</summary>
    private static string WhereToPutMods() =>
        GamePaths.ReachableMods is { Length: > 0 } reachable ? reachable : GamePaths.Mods;

    private static string ExportFolder() =>
        GamePaths.ReachableMods is { Length: > 0 } reachable
            ? Path.Combine(Path.GetDirectoryName(reachable.TrimEnd('/', '\\')) ?? reachable, "exports")
            : Path.Combine(GamePaths.Root, "exports", "mods");

    private static IEnumerable<string> WaitingModFiles()
    {
        foreach (var folder in new[] { GamePaths.ReachableMods, GamePaths.Mods }.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct())
        {
            string[] files;
            try { files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*" + ModPackageTools.Extension) : Array.Empty<string>(); }
            catch { continue; }
            foreach (var file in files) yield return file;
        }
    }

    private static void Install(string file, Action<string> changed, Action<string> rebuild, Action saved, bool removeFile = false)
    {
        try
        {
            using var stream = OpenAnywhere(file);
            var peekId = ModPackageTools.PeekId(stream);
            stream.Position = 0;
            var exists = peekId.Length > 0 && Directory.Exists(Path.Combine(GamePaths.Mods, peekId));
            var result = ModPackageTools.Import(stream, GamePaths.Mods, replace: exists);
            // A mod someone chose to install is meant to be on.
            var current = LauncherSelection.Read();
            current.Mods[result.Id] = true;
            current.Save(LauncherSelection.WritePath);
            if (removeFile) try { File.Delete(file); } catch { /* left for the player */ }
            saved?.Invoke();
            rebuild(string.Format(Loc.Get(result.Replaced ? "MOD_MANAGER_UPDATED" : "MOD_MANAGER_INSTALLED"), result.Name));
        }
        catch (Exception error) { changed(Loc.Get("MOD_MANAGER_FAILED") + " " + error.Message); }
    }

    /// <summary>A path from the disk, or what a phone's file picker hands back, which only the engine can open.</summary>
    private static Stream OpenAnywhere(string path)
    {
        if (File.Exists(path)) return File.OpenRead(path);
        using var file = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read)
                         ?? throw new FileNotFoundException(Godot.FileAccess.GetOpenError().ToString(), path);
        return new MemoryStream(file.GetBuffer((long)file.GetLength()));
    }

    private static void PickModFile(Node anchor, Action<string> chosen)
    {
        var filters = new[] { "*.dofmod, *.zip ; Deal or Force mod" };
        if (DisplayServer.HasFeature(DisplayServer.Feature.NativeDialogFile))
        {
            DisplayServer.FileDialogShow(Loc.Get("MOD_MANAGER_INSTALL"), WhereToPutMods(), "", false,
                DisplayServer.FileDialogMode.OpenFile, filters,
                Callable.From((bool ok, string[] paths, int filter) =>
                {
                    if (ok && paths is { Length: > 0 } && paths[0].Length > 0) chosen(paths[0]);
                }));
            return;
        }
        var dialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenFile,
            Access = FileDialog.AccessEnum.Filesystem,
            Filters = filters,
            Title = Loc.Get("MOD_MANAGER_INSTALL"),
            CurrentDir = WhereToPutMods()
        };
        dialog.FileSelected += path => { chosen(path); dialog.QueueFree(); };
        dialog.Canceled += () => dialog.QueueFree();
        anchor.GetTree().Root.AddChild(dialog);
        dialog.PopupCentered(new Vector2I(900, 600));
    }

    private static CheckButton Toggle(string text, bool pressed)
    {
        var toggle = new CheckButton
        {
            Name = "ModToggle",
            Text = text,
            Alignment = HorizontalAlignment.Left,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, TouchHeight)
        };
        toggle.AddThemeFontOverride("font", MenuChromeTheme.SerifBody());
        toggle.AddThemeFontSizeOverride("font_size", Ui.Text(16));
        toggle.AddThemeColorOverride("font_color", MenuChromeTheme.Paper);
        toggle.AddThemeColorOverride("font_hover_color", MenuChromeTheme.Highlight);
        toggle.AddThemeColorOverride("font_pressed_color", MenuChromeTheme.Paper);
        toggle.AddThemeColorOverride("font_focus_color", MenuChromeTheme.Highlight);
        toggle.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
        toggle.AddThemeStyleboxOverride("hover", MenuChromeTheme.GradientPlateBox(
            MenuChromeTheme.PlateTop, MenuChromeTheme.PlateBottom, MenuChromeTheme.RuleLight,
            innerTopLine: null, innerBottomLine: null, brassEdge: null, borderThickness: 1,
            padLeft: 6, padTop: 4, padRight: 6, padBottom: 4));
        toggle.AddThemeStyleboxOverride("pressed", new StyleBoxEmpty());
        toggle.AddThemeStyleboxOverride("focus", MenuChromeTheme.FocusBox());
        toggle.SetPressedNoSignal(pressed);
        return toggle;
    }

    private static Button Action(string text, Action pressed, bool square = false)
    {
        var button = new Button
        {
            Text = text,
            CustomMinimumSize = new Vector2(square ? TouchHeight : 0, TouchHeight),
            FocusMode = Control.FocusModeEnum.All
        };
        MenuChromeTheme.StyleWellButton(button, false, 14);
        button.Pressed += pressed;
        return button;
    }

    private static Label Caption(string text, Color colour)
    {
        var label = DealOrForceGame.RowLabel(text, 13, colour);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        return label;
    }
}
