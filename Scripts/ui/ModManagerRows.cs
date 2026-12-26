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
public static partial class ModManagerRows
{
    private const int TouchHeight = 48;

    public static void Build(VBoxContainer parent, bool campaignRunning, Action saved = null,
        string message = null, ModLoader runtime = null) =>
        new Page(parent, campaignRunning, saved, runtime, LauncherSelection.ReadPath, null).Draw(message);

    // Used by the exported game check with its own profile, package root and loader.
    internal static void BuildForProfile(VBoxContainer parent, ModLoader runtime, string profile, string root, Action saved) =>
        new Page(parent, true, saved, runtime, profile, [root]).Draw(null);

    private sealed partial class Page
    {
        private readonly VBoxContainer _parent;
        private readonly bool _campaignRunning;
        private readonly Action _saved;
        private readonly ModLoader _runtime;
        private readonly string _profile;
        private readonly string[] _roots;
        private readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);
        private Label _notice;
        private VBoxContainer _diagnostics;
        private ContentSelection _selection;
        private ModLoader _preview;
        private HashSet<string> _selected;
        private List<string> _order;
        private string ApplyMessage => Loc.Get(_campaignRunning ? "MOD_MANAGER_APPLY_RESTART" : "MOD_MANAGER_SAVED");

        internal Page(VBoxContainer parent, bool running, Action saved, ModLoader runtime, string profile, string[] roots)
        {
            _parent = parent;
            _campaignRunning = running;
            _saved = saved;
            _runtime = runtime;
            _profile = profile;
            _roots = roots;
        }

        internal void Draw(string message)
        {
            _notice = RecoveryText(message ?? "", MenuChromeTheme.BrassHi);
            _notice.Name = "ModManagerNotice";
            _notice.Visible = !string.IsNullOrEmpty(message);
            _parent.AddChild(_notice);
            try
            {
                _selection = ContentSelection.Load(_profile);
                _preview = ModLoader.Preview(_selection, _roots);
            }
            catch (Exception)
            {
                Notice(Loc.Get("MOD_RECOVERY_PROFILE_ERROR"));
                _parent.AddChild(Action(Loc.Get("MOD_RECOVERY_RELOAD"), () => Rebuild()));
                return;
            }
            _selected = _preview.Packages.Select(p => p.Manifest.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _order = _preview.AvailableMods.Select(p => p.Manifest.Id).ToList();
            _diagnostics = new VBoxContainer { Name = "ModDiagnostics", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            _diagnostics.AddThemeConstantOverride("separation", 8);
            _parent.AddChild(_diagnostics);
            ShowDiagnostics();

            var heading = DealOrForceGame.RowLabel(
                Loc.Get(_campaignRunning ? "MOD_RECOVERY_NEXT" : "MOD_MANAGER_HEADING"), 20, MenuChromeTheme.Paper);
            MenuChromeTheme.StyleExistingLabel(heading, 20, MenuChromeTheme.Paper, serif: true);
            _parent.AddChild(heading);
            _parent.AddChild(Caption(Loc.Get(_campaignRunning ? "MOD_MANAGER_APPLY_RESTART_IDLE" : "MOD_MANAGER_APPLY_NEXT"),
                MenuChromeTheme.BrassHi));
            BuildFileActions();
            if (_order.Count == 0) _parent.AddChild(Caption(Loc.Get("MOD_MANAGER_EMPTY"), MenuChromeTheme.PaperDim));
            for (var index = 0; index < _order.Count; index++) AddPackage(_preview.AvailableMods[index], index);
            AddConflicts();
        }

        private void Notice(string text)
        {
            _notice.Text = text;
            _notice.Visible = true;
            for (Node node = _parent; node is not null; node = node.GetParent())
                if (node is ScrollContainer scroll) { scroll.ScrollVertical = 0; break; }
        }

        private void Rebuild(string message = null)
        {
            ClearRows(_parent);
            Draw(message);
            if (!string.IsNullOrEmpty(message)) Notice(message);
        }

        private static void ClearRows(VBoxContainer container)
        {
            foreach (var child in container.GetChildren())
            {
                container.RemoveChild(child);
                child.QueueFree();
            }
        }

        private void BuildFileActions()
        {
            var actions = Buttons(_parent);
            actions.AddChild(Action(Loc.Get("MOD_MANAGER_INSTALL"), () =>
                PickModFile(_parent, file => Install(file, Notice, Rebuild, _saved))));
            var phone = Platform.PlatformProfile.Current?.IsTouchPrimary == true || OS.HasFeature("mobile");
            if (!phone)
                actions.AddChild(Action(Loc.Get("MOD_MANAGER_OPEN_FOLDER"), () =>
                {
                    Directory.CreateDirectory(GamePaths.Mods);
                    OS.ShellOpen(GamePaths.Mods);
                }));
            if (_campaignRunning && !phone)
                actions.AddChild(Action(Loc.Get("MOD_MANAGER_RESTART"), () =>
                {
                    OS.SetRestartOnExit(true, OS.GetCmdlineArgs());
                    ApplicationExit.Request(_parent);
                }));

            foreach (var file in WaitingModFiles())
            {
                var row = new HBoxContainer();
                row.AddThemeConstantOverride("separation", 10);
                _parent.AddChild(row);
                row.AddChild(Caption(Loc.Format("MOD_MANAGER_FOUND_FILE", Path.GetFileName(file)), MenuChromeTheme.Paper));
                row.AddChild(Action(Loc.Get("MOD_MANAGER_INSTALL_THIS"), () =>
                    Install(file, Notice, Rebuild, _saved, removeFile: true)));
            }
            _parent.AddChild(Caption(Loc.Format("MOD_MANAGER_WHERE", _roots is null ? WhereToPutMods() : "mods"), MenuChromeTheme.PaperFaint));
        }

        private void AddPackage(ModPackage package, int index)
        {
            var id = package.Manifest.Id;
            var requested = _selection.IsEnabled(id, false, package.Manifest.Enabled);
            var rows = Card(_parent);
            var top = new HBoxContainer();
            top.AddThemeConstantOverride("separation", 8);
            rows.AddChild(top);
            var toggle = Toggle(package.Manifest.Name, requested);
            toggle.SetMeta("mod_id", id);
            top.AddChild(toggle);
            toggle.Toggled += enabled =>
            {
                toggle.SetPressedNoSignal(requested);
                ChangeSwitch(package, requested, enabled, recovery: false);
            };
            top.AddChild(OrderButton(id, -1, index == 0));
            top.AddChild(OrderButton(id, 1, index == _order.Count - 1));
            rows.AddChild(Caption(StatusLine(package, requested, _selected.Contains(id)), MenuChromeTheme.PaperFaint));
            var code = CodeLine(package);
            if (code.Length > 0) rows.AddChild(Caption(code, MenuChromeTheme.PaperFaint));
            var description = ReadDescription(package.PhysicalRoot);
            if (description.Length > 0) rows.AddChild(Caption(description, MenuChromeTheme.PaperDim));
            Buttons(rows).AddChild(Action(Loc.Get("MOD_MANAGER_EXPORT"), () => ExportPackage(package)));
        }

        private Button OrderButton(string id, int direction, bool edge)
        {
            var button = Action(direction < 0 ? "▲" : "▼", () => ChangeOrder(id, direction), square: true);
            button.Disabled = edge;
            button.TooltipText = Ui.Tip(Loc.Get(direction < 0 ? "MOD_MANAGER_EARLIER" : "MOD_MANAGER_LATER"));
            return button;
        }

        private void ChangeOrder(string id, int direction)
        {
            try
            {
                var latest = ContentSelection.Load(_profile);
                if (!latest.ModOrder.SequenceEqual(_selection.ModOrder, StringComparer.OrdinalIgnoreCase))
                {
                    Rebuild(Loc.Get("MOD_RECOVERY_STALE"));
                    return;
                }
                latest.ModOrder = ModPackageTools.MoveVisible(latest.ModOrder, _order, id, direction);
                latest.Save(_profile);
            }
            catch (Exception) { Notice(Loc.Get("MOD_RECOVERY_WRITE_ERROR")); return; }
            _saved?.Invoke();
            Rebuild(ApplyMessage);
        }

        private void ChangeSwitch(ModPackage package, bool expected, bool enabled, bool recovery)
        {
            var id = package.Manifest.Id;
            try
            {
                if (!ContentSelection.TryChangeMod(_profile, new(id, package.Manifest.Enabled, expected, enabled)))
                {
                    Rebuild(Loc.Get("MOD_RECOVERY_STALE"));
                    return;
                }
            }
            catch (Exception) { Notice(Loc.Get("MOD_RECOVERY_WRITE_ERROR")); return; }
            if (!enabled) _runtime?.KeepFailedWasmOff(id);
            _saved?.Invoke();
            Rebuild(recovery ? Loc.Format("MOD_RECOVERY_OFF", package.Manifest.Name) : ApplyMessage);
        }

        private void ExportPackage(ModPackage package)
        {
            try
            {
                var file = ModPackageTools.Export(package.PhysicalRoot, ExportFolder());
                Notice(Loc.Format("MOD_MANAGER_EXPORTED", file));
                if (!OS.HasFeature("mobile")) OS.ShellOpen(Path.GetDirectoryName(file));
            }
            catch (Exception) { Notice(Loc.Get("MOD_MANAGER_FAILED")); }
        }

        private void AddConflicts()
        {
            var conflicts = ModPackageTools.Conflicts(_preview.Packages.Select(p => (p.Manifest.Id, p.PhysicalRoot)));
            if (conflicts.Count == 0) return;
            _parent.AddChild(Caption(Loc.Get("MOD_MANAGER_CONFLICTS"), MenuChromeTheme.BrassHi));
            foreach (var conflict in conflicts.Take(30))
                _parent.AddChild(Caption(Loc.Format("MOD_MANAGER_CONFLICT_LINE", conflict.File,
                    string.Join(", ", conflict.Mods), conflict.Mods[^1]), MenuChromeTheme.PaperDim));
            if (conflicts.Count > 30)
                _parent.AddChild(Caption(Loc.Format("MOD_MANAGER_CONFLICT_MORE", conflicts.Count - 30), MenuChromeTheme.PaperFaint));
        }

        private static HFlowContainer Buttons(VBoxContainer parent)
        {
            var actions = new HFlowContainer();
            actions.AddThemeConstantOverride("h_separation", 8);
            actions.AddThemeConstantOverride("v_separation", 8);
            parent.AddChild(actions);
            return actions;
        }

        private static VBoxContainer Card(VBoxContainer parent)
        {
            var panel = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            panel.AddThemeStyleboxOverride("panel", MenuChromeTheme.WellBox(16, 12));
            parent.AddChild(panel);
            var rows = new VBoxContainer();
            rows.AddThemeConstantOverride("separation", 6);
            panel.AddChild(rows);
            return rows;
        }
    }

    /// <summary>Reset the selected profile to manifest defaults. WASM remains opt-in.</summary>
    public static void Reset()
    {
        var selection = LauncherSelection.Read();
        var loader = ModLoader.Preview(selection);
        foreach (var package in loader.AvailableMods) selection.Mods.Remove(package.Manifest.Id);
        selection.ModOrder.Clear();
        selection.Save(LauncherSelection.WritePath);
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
            var result = ModPackageTools.Import(stream, GamePaths.Mods, replace: true, LauncherSelection.WritePath);
            if (removeFile) try { File.Delete(file); } catch { /* left for the player */ }
            saved?.Invoke();
            var key = result.RequiresApproval ? "MOD_RECOVERY_CODE_INSTALLED" :
                !result.Selected ? "MOD_RECOVERY_STILL_OFF" : result.Replaced ? "MOD_MANAGER_UPDATED" : "MOD_MANAGER_INSTALLED";
            rebuild(Loc.Format(key, result.Name));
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
            ClipText = true,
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
        if (pressed is not null) button.Pressed += pressed;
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
