using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using Godot;
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private CanvasLayer _authorCanvas;
    private CodeEdit _authorCode;
    private Tree _authorTree;
    private VisualLayoutEditor _authorLayout;
    private TabContainer _authorTabs;
    private Label _authorStatus;
    private Label _authorDocumentHeading, _authorFormatBadge;
    private string _authorSaved = "", _authorRelative = "";
    private string _authorSourcePath = "";
    // Only the explicit development probe redirects authoring; never use a player's mod as a fixture.
    private string _authorVerificationRoot;
    private bool _authorDirty;
    private ScenarioEntry _pickerScenarioEntry;
    private string _authorScenarioId = "";
    private Action _authorRefreshFiles;
    private ScenarioMapEditor _authorMap;
    private string _authorSelectedRoot;
    private string AuthorRoot => _authorSelectedRoot ?? _authorVerificationRoot ?? Path.Combine(GamePaths.Mods, "editor_workspace");
    private string AuthorModsRoot => _authorVerificationRoot is null ? GamePaths.Mods : Path.Combine(_authorVerificationRoot, "packages");
    private IEnumerable<string> ScenarioRoots => _modLoader.Packages.Select(p => p.PhysicalRoot);

    /// <summary>
    /// Where this window's way out leads. Set when the window is opened.
    ///
    /// The workshop is reached from two places and they are not the same place to go back
    /// to. Opened from a running campaign it closes onto that campaign; opened to CHOOSE a
    /// country there is no campaign behind it, and closing onto one was the bug - the window
    /// went away and left a globe with no interface on it, because the interface belongs to
    /// a campaign that had not been started.
    /// </summary>
    private Action _authorExit;

    /// <summary>Whether the campaign was already paused when the workshop opened.</summary>
    private bool _authorPausedBefore;

    private Control OpenAuthorSurface()
    {
        var pausedBefore = _authorCanvas is null
            ? _campaign is not null && _campaign.IsPaused
            : _authorPausedBefore;
        // Not restoring the clock here: this close is only making room for the window about
        // to replace it, and the line below pauses again immediately.
        CloseAuthorWindow(restoreClock: false);
        _authorPausedBefore = pausedBefore;
        if (_campaign is not null) _campaign.IsPaused = true;
        if (_globe is not null) _globe.LoadingInputBlocked = true;
        _authorCanvas = new CanvasLayer { Name = "ContentWorkshop", Layer = 60 };
        AddChild(_authorCanvas);
        var cover = FullLayer("WorkshopSurface");
        _authorCanvas.AddChild(cover);
        TouchSafeFrame.Protect(cover);
        return cover;
    }

    private VBoxContainer AuthorWindow(string heading, Action onClose = null, string closeLabel = "Close", Action reopen = null, bool readable = false, bool scenarioLibrary = false, bool countryDock = false, bool packageBar = true)
    {
        var cover = OpenAuthorSurface();
        var panel = TexturedPanel(cover);
        var layout = new AuthorHeaderLayout(scenarioLibrary, countryDock, Platform.PlatformProfile.Current);
        var rows = AuthorRows(panel, cover, layout);
        var header = new HBoxContainer();
        rows.AddChild(header);
        var title = Title(heading, countryDock ? 18 : 25, Ui.Colour("text.accent"));
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        reopen ??= OpenScenarioLibrary;
        if (layout.TouchLibrary && packageBar)
        {
            header.Name = "WorkshopLibraryHeader";
            title.Name = "WorkshopLibraryTitle";
            AddAuthorPackageBar(header, reopen, title, layout.Height);
        }
        else header.AddChild(title);
        AddAuthorNavigation(header, layout, onClose, closeLabel);
        if (packageBar && !layout.TouchLibrary) AddAuthorPackageBar(rows, reopen);
        if (readable)
            panel.CallDeferred(Node.MethodName.AddChild, new DecisionDialogLayout { Name = "WorkshopReadability", Panel = panel, LayoutKey = "workshop.panel" });
        return rows;
    }

    private readonly record struct AuthorHeaderLayout(bool Library, bool CountryDock, Platform.PlatformProfile Profile)
    {
        internal bool TouchLibrary => Library && Profile.IsTouchPrimary;
        internal float ExitWidth => CountryDock ? 132 : Profile.IsTouchPrimary ? 236f : 220f;
        internal float CloseSide => Profile.IsTouchPrimary ? MathF.Max(44f, Height) : 36f;
        internal float Height => TouchLibrary ? MathF.Max(Profile.RecommendedCloseButtonPx, MathF.Max(44f, Ui.Metric("atlas.touch", 44))) :
            Profile.IsTouchPrimary ? MathF.Max(42f, Profile.RecommendedCloseButtonPx) : 36f;
    }

    private void AddAuthorNavigation(HBoxContainer header, AuthorHeaderLayout layout, Action onClose, string closeLabel)
    {
        // Navigation is explicit, not inherited from the window being replaced.
        // Otherwise a child of the library inherits "main menu" as its Close action,
        // while the same editor opened from a campaign only hides its canvas.
        _authorExit = onClose ?? OpenScenarioLibrary;
        if (!layout.Library && closeLabel == "Back") AddAuthorPrevious(header, layout, onClose);
        header.AddChild(AuthorNavigationButton(layout, closeLabel));
        var closeBtn = ActionButton("×", () => ConfirmAuthorExit(_authorExit), layout.CloseSide, layout.Height);
        closeBtn.Name = "WorkshopCloseButton";
        closeBtn.TooltipText = Ui.Tip(Loc.Get("Close"));
        header.AddChild(closeBtn);
    }

    private void AddAuthorPrevious(HBoxContainer header, AuthorHeaderLayout layout, Action onClose)
    {
        if (onClose is null) return;
        var width = layout.CountryDock ? 72 : layout.Profile.IsTouchPrimary ? 220f : 200f;
        var previous = ActionButton(layout.CountryDock ? "Back" : "Back to previous editor",
            () => ConfirmAuthorExit(onClose), width, layout.Height);
        previous.Name = "WorkshopPreviousEditor";
        header.AddChild(previous);
    }

    private Button AuthorNavigationButton(AuthorHeaderLayout layout, string closeLabel)
    {
        Action scenariosExit = !layout.Library && closeLabel != "Back to scenarios" ? OpenScenarioLibrary : _authorExit;
        var navigation = ActionButton(layout.Library ? closeLabel : "Back to scenarios",
            () => ConfirmAuthorExit(scenariosExit), layout.ExitWidth, layout.Height);
        if (layout.TouchLibrary) navigation.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        if (layout.CountryDock)
        {
            navigation.ClipText = true;
            navigation.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            navigation.TooltipText = navigation.Text;
        }
        navigation.Name = layout.Library ? "WorkshopMainMenu" : "WorkshopScenarios";
        return navigation;
    }

    private VBoxContainer AuthorRows(PanelContainer panel, Control cover, AuthorHeaderLayout layout)
    {
        if (layout.CountryDock)
        {
            PlaceCountryDock(panel, cover);
            return PanelRows(panel, 14, 10, 7);
        }
        Ui.Place(panel, "workshop.panel");
        if (!layout.TouchLibrary) return PanelRows(panel, 20, 16, 10);
        InsetTouchLibrary(panel);
        return PanelRows(panel, 20, 8, 4);
    }

    private static void InsetTouchLibrary(PanelContainer panel)
    {
        // The cover already excludes the notch and gesture bar. Keep an authored
        // rectangle intact when a mod moved this panel or supplied a touch layout.
        const string layout = "workshop.panel";
        var inset = Ui.Metric("workshop.library.touch_inset", -1);
        if (inset < 0 || !float.IsFinite(inset)) return;
        if (Ui.ForDevice(layout) != layout || InterfaceSkin.MovedPanels.Contains(layout, StringComparer.OrdinalIgnoreCase)) return;
        panel.OffsetLeft = panel.OffsetTop = inset;
        panel.OffsetRight = panel.OffsetBottom = -inset;
    }

    /// <param name="restoreClock">
    /// Whether to put the campaign clock back the way the workshop found it. False where the
    /// caller is about to set the clock itself - opening another window, or arriving on a
    /// campaign it has just loaded and deliberately paused.
    /// </param>
    private void CloseAuthorWindow(bool restoreClock = true)
    {
        var hadWindow = IsInstanceValid(_authorCanvas);
        LeaveCountryMap();
        if (hadWindow) { RemoveChild(_authorCanvas); _authorCanvas.QueueFree(); _authorCanvas = null; }
        if (_globe is not null) _globe.LoadingInputBlocked = false;
        _authorDirty = false;
        _authorExit = null;
        _authorRefreshFiles = null; _authorMap = null;
        _saveScenarioSource = null;
        _authorCode = null; _authorTree = null; _authorLayout = null; _authorTabs = null;
        _authorStatus = null; _authorDocumentHeading = null; _authorFormatBadge = null;
        // The workshop pauses the campaign to open, and used to leave it that way: the world
        // stood still afterwards while the pause button said it was running, because the
        // button follows a flag that had been set behind its back. Whatever the clock was
        // doing before is what it goes back to.
        if (restoreClock && hadWindow && _campaign is not null && !_authorPausedBefore)
        {
            _campaign.IsPaused = false;
            if (GodotObject.IsInstanceValid(_pause))
            {
                _pause.Text = "II";
                StyleButton(_pause, false);
            }
            UpdateSpeedButtons();
        }
        _authorPausedBefore = false;
    }

    /// <summary>Escape takes the window's own way out, whichever one that is.</summary>
    private void EscapeAuthorWindow()
    {
        if (_workshopCopy is not null) { _workshopCopy.Cancel(); return; }
        if (_cancelCountryPick?.Invoke() == true) return;
        if (IsInstanceValid(_authorMap) && _authorMap.CancelGesture()) return;
        if (IsInstanceValid(_authorLayout) && _authorLayout.CancelGesture()) return;
        ConfirmAuthorExit(_authorExit ?? (() => CloseAuthorWindow()));
    }

    private void ConfirmAuthorExit(Action action)
    {
        // A fresh map copy has not been saved even if no brush stroke was made yet.
        // All header routes share one warning, rather than asking again inside RequestClose.
        var unsavedMap = IsInstanceValid(_authorMap) && _authorMap.Draft is { } draft && (draft.Dirty || !draft.HasSavedVersion);
        if (!_authorDirty && !unsavedMap) { action(); return; }
        if (_authorCanvas.GetChildren().OfType<ConfirmationDialog>().Any(d => d.Visible)) return;
        var confirm = new ConfirmationDialog { Title = Tr("Unsaved changes"), DialogText = Tr("Discard unsaved changes?"), Exclusive = true };
        _authorCanvas.AddChild(confirm);
        confirm.Confirmed += () => { confirm.QueueFree(); _authorDirty = false; action(); };
        confirm.Canceled += () => confirm.QueueFree();
        confirm.PopupCentered();
    }

    internal enum ScenarioAction
    {
        Play, EditFile, Studio, Content, Layout, Country, Flag, Events, Mechanics, Copy, Map, SourceHistory, SourceBorders
    }

    private void OpenScenarioLibrary()
    {
        if (_menuWorkshopExit is not null) { _menuWorkshopExit(null, AuthorRoot); return; }
        if (_networkConnected || _isLoading) return;
        var rows = AuthorWindow("Scenarios & workshop",
            () => { CloseAuthorWindow(); ShowMainMenu(); }, "Back to the main menu", scenarioLibrary: true);
        var options = new BrowserOptions(_campaign?.ProvinceMap is not null, InterfaceScale.CompactCanvas, AuthorRoot, ScenarioFacts);
        var browser = new ScenarioBrowser(rows, options, id => _authorScenarioId = id, RunScenarioAction);
        browser.Show(ScenarioLibrary.Discover(ScenarioRoots, Path.Combine(AuthorRoot, "scenarios")), _authorScenarioId);
    }

    private void RunScenarioAction(ScenarioAction action, ScenarioEntry entry, Label error)
    {
        var tag = (_selectedNation ?? _campaign.Player)?.Tag ?? "";
        switch (action)
        {
            case ScenarioAction.Play: LoadAuthoredScenario(entry); break;
            case ScenarioAction.EditFile: OpenAuthoredScenarioMapEditor(entry, error); break;
            case ScenarioAction.Studio: OpenModContentStudio(); break;
            case ScenarioAction.Content: OpenContentEditor(); break;
            case ScenarioAction.Layout: OpenVisualLayoutEditor(); break;
            case ScenarioAction.Country: OpenCountryEditor(tag); break;
            case ScenarioAction.Flag: OpenFlagEditor(tag); break;
            case ScenarioAction.Events: OpenEventEditor(); break;
            case ScenarioAction.Mechanics: ShowWorldMechanics(fromWorkshop: true); break;
            case ScenarioAction.Copy: CreateScenarioCopy(); break;
            case ScenarioAction.Map: OpenScenarioMapEditor(); break;
            case ScenarioAction.SourceHistory:
            case ScenarioAction.SourceBorders:
                try { OpenScenarioSourceEditor(entry, action == ScenarioAction.SourceBorders); }
                catch (Exception ex) { error.Text = ex.Message; error.Show(); }
                break;
        }
    }

    internal static Button ScenarioButton(string label, Action click, int height, bool primary = false)
    {
        var button = new Button { Text = Loc.Get(label), CustomMinimumSize = new Vector2(0, height),
            SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipText = true, TooltipText = Loc.Get(label) };
        if (primary) MenuChromeTheme.StylePrimaryCta(button, 17, serif: true);
        else MenuChromeTheme.StyleWellButton(button, selected: false, fontSize: 14);
        button.Pressed += click;
        return button;
    }

    // On a phone the selected picture already fills the right side. Keep the
    // other pictures beside their names so a full bookmark list fits at 720p.
    private static TextureRect ScenarioThumbnail(Button card, ScenarioEntry entry, bool compact, bool phone)
    {
        BoxContainer stack = phone ? new HBoxContainer() : new VBoxContainer();
        stack.MouseFilter = MouseFilterEnum.Ignore;
        card.AddChild(stack);
        var inset = phone ? 2 : 10;
        stack.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, LayoutPresetMode.Minsize, inset);
        stack.AddThemeConstantOverride("separation", phone ? 10 : 6);
        var thumb = new TextureRect
        {
            Name = "ScenarioMiniature", ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered, MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsVertical = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(phone ? 72 : 0, 0)
        };
        stack.AddChild(thumb);
        var shortCard = compact || phone;
        var name = Title(entry.Name, shortCard ? 16 : 19, Ui.Colour("text.bright"));
        name.Name = "ScenarioCardTitle";
        name.AutowrapMode = phone ? TextServer.AutowrapMode.WordSmart : TextServer.AutowrapMode.Off;
        name.CustomMinimumSize = new Vector2(0, shortCard ? 26 : 31);
        name.MouseFilter = MouseFilterEnum.Ignore;
        name.ClipText = !phone;
        stack.AddChild(name);
        if (phone)
        {
            name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            name.SizeFlagsVertical = SizeFlags.Fill;
            name.VerticalAlignment = VerticalAlignment.Center;
            name.AddThemeConstantOverride("line_spacing", 0);
            name.MaxLinesVisible = 2;
            name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            // A Button does not inherit the minimum height of its children. At
            // large text sizes even one line can exceed the old 26 px label.
            var height = name.MaxLinesVisible * name.GetLineHeight() + 2 * inset;
            card.CustomMinimumSize = new Vector2(0, Math.Max(card.CustomMinimumSize.Y, height));
        }
        return thumb;
    }



    /// <summary>The format of an authored world and any conversion required to edit it.</summary>
    private static string ScenarioMapLine(ScenarioEntry entry)
    {
        if (entry is null || string.IsNullOrEmpty(entry.WorldFile) || !File.Exists(entry.WorldFile)) return "";
        try
        {
            var (count, home) = ScenarioMapConversion.ReadMapOfFile(entry.WorldFile);
            if (!MapCatalog.TryGet(home, out var made) || made.CompiledProvinceCount != count)
                return "\n" + Loc.Format("This world is a map of its own ({0:N0} provinces): it has no other formats.", count);
            var running = ScenarioMapVersion.Resolve((count, home)).Target.Id;
            string Name(string id) => MapCatalog.TryGet(id, out var map) ? map.LocalizedName(Loc.Language) : id;
            var own = home == running || (entry.Manifest?.Worlds?.ContainsKey(running) ?? false);
            return "\n" + (own
                ? Loc.Format("Map format: {0}, its own world.", Name(running))
                : Loc.Format("Map format: made on {0}; on {1} it opens carried over.", Name(home), Name(running)));
        }
        catch (Exception) { return ""; }
    }

    private async void LoadAuthoredScenario(ScenarioEntry entry)
    {
        if (_isLoading || _networkConnected) return;
        if (!await RebuildAuthoredScenarioWithLoading(entry)) return;
        // The campaign above was loaded and paused on purpose; the picker is what unpauses it.
        CloseAuthorWindow(restoreClock: false);
        OpenCountryPicker();
    }

    private System.Threading.Tasks.Task<bool> RebuildAuthoredScenarioWithLoading(ScenarioEntry entry) =>
        RunLoadingOperation("Loading scenario", async () =>
        {
            await LoadingPhase("Reading scenario");
            // The map in memory (after a switch of map, still the old one) spares reading its picture for a carry.
            var running = _campaign.ProvinceMap is { } map ? MapProvinceGrid.FromTopology(RunningMapId(), map) : null;
            var seed = _campaignSeed;
            var provinces = _campaign.ProvinceMap?.ProvinceCount ?? 0;
            var switches = _pickerMechanics.StartSwitches();
            using var catalogs = new ScenarioCatalogScope();
            OpeningMap.Select(entry, ScenarioRoots);
            var next = await System.Threading.Tasks.Task.Run(() => _modLoader.CreateWithUnitHistory(entry, () =>
                ScenarioLibrary.Create(entry, seed, provinces, running, switches)));
            BeginLoadingInstall(next, catalogs);
            await LoadingPhase("loading.bind_world", fast: true);
            // Only a world the generator built from history receives the mods' history: 2024's, or a
            // scenario's own world, whose mods write theirs in its folder (history/<category>/<folder>).
            // A full world snapshot is already complete: never seed it with 2024 defaults.
            if (entry.WorldFile.Length == 0 && (entry.Id == "2024" || next.OwnWorld)) _modLoader.ApplyCampaignData(next);
            await LoadingPhase("Preparing map");
            _campaign.Changed -= Refresh;
            _campaign = next;
            ApplySkinOverlay();
            _pickerScenarioEntry = entry.Id == "2024" && entry.WorldFile.Length == 0 ? null : entry;
            _campaignSeed = next.Seed;
            if (_pickerSeed is not null) _pickerSeed.Text = _campaignSeed.ToString();
            _campaign.Changed += Refresh;
            _campaignInProgress = false;
            _lastAutosaveDay = -1;
            _selectedNation = _pickerNation = next.Player;
            _selectedState = next.States.FirstOrDefault(s => s.NationMapIndex == next.Player.MapIndex);
            RebindCodeMods(fromSave: false);
            BindFlags(next);
            _globe.BindCampaign(next);
            ResetTrends();
            ResetStrategicAudioState();
            // The map of a changed format is built on a worker and given to the campaign when it is applied: until then
            // the campaign has no province map, so no capital has a seat ("Government in exile") and a click resolves
            // through the 2024 raster (the Soviet Union could not be picked, 2024's borders were on screen). The other
            // rebuild (RebuildCampaignWithLoading) and loading a save wait for it; this one did not.
            await WaitForMapPresentation();
            ApplyAllSettings();
            next.IsPaused = true;
            Refresh();
        }, true);

    private void CreateScenarioCopy()
    {
        if (_campaign.ProvinceMap is null) return;
        var rows = AuthorWindow("Create scenario", reopen: CreateScenarioCopy);
        rows.AddChild(Title("An independent copy of the current world. Edit its contents in the workshop before publishing.", 14, Ui.Colour("text.muted")));
        var name = new LineEdit { Text = Tr("My scenario"), CustomMinimumSize = new Vector2(400, 40) };
        name.TextChanged += _ => _authorDirty = true;
        rows.AddChild(name);
        var result = Title("", 14, Ui.Colour("text.caption"));
        rows.AddChild(result);
        rows.AddChild(ActionButton("Create editable copy", () =>
        {
            try
            {
                var id = "custom_" + Guid.NewGuid().ToString("N")[..10];
                ContentWorkbench.EnsureMod(AuthorRoot);
                ContentWorkbench.Write(AuthorRoot, $"scenarios/{id}/world.json", SaveSystem.ExportScenarioJson(_campaign, id));
                ContentWorkbench.Write(AuthorRoot, $"scenarios/{id}/scenario.json", JsonSerializer.Serialize(new
                { id, name = name.Text, description = $"{_campaign.Date} · {_campaign.Nations.Count} · {_campaign.ScenarioId}", world = "world.json" }, new JsonSerializerOptions { WriteIndented = true }));
                OpenContentEditor();
                OpenAuthorFile($"scenarios/{id}/world.json", Path.Combine(AuthorRoot, "scenarios", id, "world.json"));
            }
            catch (Exception e) { result.Text = e.Message; }
        }, 270, 44, true));
    }

    private void OpenContentEditor()
    {
        var rows = AuthorWindow("Content editor", reopen: OpenContentEditor);
        rows.AddChild(Title("Game data → your mod. The base game is never overwritten. Ctrl+Z / Ctrl+Y: undo / redo.", 14, Ui.Colour("text.muted")));
        var formatHint = Title("Property and layout edits reformat the document and remove comments. Edit Source to preserve them.", 13, Ui.Colour("text.caption"));
        formatHint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        rows.AddChild(formatHint);
        var columns = new HSplitContainer { SizeFlagsVertical = SizeFlags.ExpandFill, SplitOffsets = new[] { 280 } };
        rows.AddChild(columns);
        var browser = new VBoxContainer { CustomMinimumSize = new Vector2(240, 0) };
        columns.AddChild(browser);
        var search = new LineEdit { PlaceholderText = Tr("Find a file…"), ClearButtonEnabled = true };
        Ui.FocusInputIfDesktop(search);
        browser.AddChild(search);
        var files = new ItemList { Name = "ContentFileList", SizeFlagsVertical = SizeFlags.ExpandFill };
        browser.AddChild(files);
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var roots = new[] { GameDataLoader.DataFolder("") }.Concat(ScenarioRoots).Append(AuthorRoot).ToArray();
        static Dictionary<string, string> ScanFiles(string[] roots)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in roots)
            {
                if (root is null || !Directory.Exists(root)) continue;
                foreach (var category in ContentWorkbench.Roots)
                {
                    var dir = Path.Combine(root, category);
                    if (!Directory.Exists(dir)) continue;
                    // Everything the loaders read, not only JSON: a YAML twin or a mod written
                    // in YAML used to be invisible here although the game loads it. Ownership
                    // CSV tables must also reach IsEditable rather than being filtered out early.
                    foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                    {
                        var relative = Path.GetRelativePath(root, f).Replace('\\', '/');
                        if (ContentWorkbench.IsEditable(relative)) result[relative] = f;
                    }
                }
            }
            return result;
        }
        string[] orderedPaths = Array.Empty<string>();
        void Filter()
        {
            files.Clear();
            var query = search.Text;
            foreach (var path in orderedPaths)
            {
                if (!path.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                var index = files.AddItem(path);
                files.SetItemTooltip(index, path + "\n" + paths[path]);
            }
        }
        search.TextChanged += _ => Filter();
        files.ItemSelected += index =>
        {
            var relative = files.GetItemText((int)index); var path = paths[relative];
            ConfirmAuthorExit(() => OpenAuthorFile(relative, path));
        };
        var generation = 0;
        async void RefreshFiles()
        {
            var request = ++generation;
            var window = _authorCanvas;
            try
            {
                var result = _menuWorkshopExit is null ? ScanFiles(roots)
                    : await System.Threading.Tasks.Task.Run(() => ScanFiles(roots));
                if (request != generation || _authorCanvas != window || !IsInstanceValid(files) || !files.IsInsideTree()) return;
                paths = result;
                orderedPaths = paths.Keys.OrderBy(k => k).ToArray();
                Filter();
            }
            catch (Exception ex)
            {
                if (request == generation && _authorCanvas == window && IsInstanceValid(_authorStatus))
                    _authorStatus.Text = ex.Message;
                else GD.PushWarning(ex.Message);
            }
        }
        _authorRefreshFiles = RefreshFiles;
        RefreshFiles();
        var editing = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        columns.AddChild(editing);
        var documentHeading = new HBoxContainer();
        editing.AddChild(documentHeading);
        _authorDocumentHeading = Title("Select a file.", 16, Ui.Colour("text.accent"));
        _authorDocumentHeading.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _authorDocumentHeading.AutowrapMode = TextServer.AutowrapMode.Off;
        _authorDocumentHeading.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _authorDocumentHeading.ClipText = true;
        _authorDocumentHeading.Name = "ContentDocumentHeading";
        documentHeading.AddChild(_authorDocumentHeading);
        _authorFormatBadge = Title("JSON / YAML", 13, Ui.Colour("text.accent"));
        _authorFormatBadge.AutowrapMode = TextServer.AutowrapMode.Off;
        _authorFormatBadge.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        _authorFormatBadge.Name = "ContentFormatBadge";
        documentHeading.AddChild(_authorFormatBadge);
        var tabs = _authorTabs = new TabContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        editing.AddChild(tabs);
        var inspector = new VBoxContainer { Name = "Properties" };
        tabs.AddChild(inspector);
        tabs.SetTabTitle(0, Tr("Properties"));
        _authorTree = new Tree { Columns = 2, HideRoot = true, SizeFlagsVertical = SizeFlags.ExpandFill };
        _authorTree.SetColumnTitle(0, Tr("Property")); _authorTree.SetColumnTitle(1, Tr("Value"));
        _authorTree.ColumnTitlesVisible = true;
        inspector.AddChild(_authorTree);
        var value = new CodeEdit { Name = "PropertyValue", PlaceholderText = Tr("JSON value: number, true, or a quoted string"), GuttersDrawLineNumbers = true, CustomMinimumSize = new Vector2(0, 100) };
        inspector.AddChild(value);
        _authorTree.ItemSelected += () =>
        {
            var item = _authorTree.GetSelected();
            if (item is not null) value.Text = item.GetMetadata(1).AsString();
        };
        inspector.AddChild(ActionButton("Apply property", () =>
        {
            try
            {
                if (AuthorTextOnly()) return;
                var selected = _authorTree.GetSelected();
                if (selected is null) { _authorStatus.Text = Tr("Select a property first."); return; }
                var updated = ContentWorkbench.SetValue(_authorCode.Text, selected.GetMetadata(0).AsString(), value.Text, _authorRelative);
                _authorCode.BeginComplexOperation();
                _authorCode.SelectAll(); _authorCode.InsertTextAtCaret(updated);
                _authorCode.EndComplexOperation();
                RebuildAuthorTree();
            }
            catch (Exception e) { _authorStatus.Text = e.Message; }
        }, 200, 36));
        var addRow = new HFlowContainer(); inspector.AddChild(addRow);
        var propertyName = new LineEdit { Name = "NewPropertyName", PlaceholderText = Tr("New property name (objects)"), CustomMinimumSize = new Vector2(210, 36) }; addRow.AddChild(propertyName);
        addRow.AddChild(ActionButton("Add child / array item", () =>
        {
            try
            {
                if (AuthorTextOnly()) return;
                var pointer = _authorTree.GetSelected()?.GetMetadata(0).AsString() ?? "";
                ReplaceAuthorDocument(ContentWorkbench.AddValue(_authorCode.Text, pointer, propertyName.Text, value.Text, _authorRelative)); RebuildAuthorTree();
            }
            catch (Exception e) { _authorStatus.Text = e.Message; }
        }, 200, 36));
        addRow.AddChild(ActionButton("Delete selected property", () =>
        {
            if (AuthorTextOnly()) return;
            var pointer = _authorTree.GetSelected()?.GetMetadata(0).AsString();
            if (string.IsNullOrEmpty(pointer)) return;
            var document = _authorCode.Text;
            var relative = _authorRelative;
            var confirmation = new ConfirmationDialog { Title = Tr("Delete property"), DialogText = pointer + "\n" + Tr("This removes the selected property and its children. Undo is available in the Source tab."), Exclusive = true };
            _authorCanvas.AddChild(confirmation);
            confirmation.Confirmed += () =>
            {
                try
                {
                    if (_authorRelative != relative || _authorCode.Text != document) throw new InvalidDataException(Tr("The document changed. Select the property again before deleting it."));
                    ReplaceAuthorDocument(ContentWorkbench.RemoveValue(document, pointer, relative)); RebuildAuthorTree();
                }
                catch (Exception e) { _authorStatus.Text = e.Message; }
                confirmation.QueueFree();
            };
            confirmation.Canceled += () => confirmation.QueueFree(); confirmation.PopupCentered();
        }, 200, 36));
        _authorCode = new CodeEdit { Name = "JSON", GuttersDrawLineNumbers = true, SizeFlagsVertical = SizeFlags.ExpandFill };
        tabs.AddChild(_authorCode);
        // The raw document, which is JSON or YAML (or a province table) depending on the file.
        tabs.SetTabTitle(1, Tr("Content source"));
        _authorCode.TextChanged += () => { _authorDirty = _authorCode.Text != _authorSaved; };
        _authorLayout = new VisualLayoutEditor
        {
            Name = "Layout", ReadDocument = () => StructuredData.ToJson(_authorRelative, _authorCode.Text),
            IsLayoutDocument = () => _authorRelative.StartsWith("gui/", StringComparison.OrdinalIgnoreCase),
            ReplaceDocument = json => ReplaceAuthorDocument(StructuredData.FormatJson(_authorRelative, json)),
            UndoDocument = () => _authorCode.Undo(), RedoDocument = () => _authorCode.Redo()
        };
        tabs.AddChild(_authorLayout);
        tabs.SetTabTitle(2, Tr("Layout"));
        tabs.TabChanged += index => { if (index == 0) RebuildAuthorTree(); if (index == 2) _authorLayout.RefreshDocument(); };
        var toolbar = new HFlowContainer();
        rows.AddChild(toolbar);
        var validate = ActionButton("Validate", () => AuthorOperation(false), 130, 38);
        validate.Name = "ContentValidate"; toolbar.AddChild(validate);
        var save = ActionButton("Save to my mod", () => AuthorOperation(true), 190, 38, true);
        save.Name = "ContentSave"; toolbar.AddChild(save);
        toolbar.AddChild(ActionButton("Scenarios", () => ConfirmAuthorExit(OpenScenarioLibrary), 140, 38));
        var newDocument = ActionButton("New document", NewAuthorDocument, 160, 38);
        newDocument.Name = "ContentNewDocument"; toolbar.AddChild(newDocument);
        var studio = ActionButton(Loc.Get("studio.open_btn"), () => ConfirmAuthorExit(() => OpenModContentStudio()), 200, 38);
        studio.Name = "ContentOpenModStudio"; toolbar.AddChild(studio);
        toolbar.AddChild(ActionButton("Refresh file list", RefreshFiles, 160, 38));
        toolbar.AddChild(ActionButton("Open mod folder", () => { ContentWorkbench.EnsureMod(AuthorRoot); OS.ShellOpen(AuthorRoot); }, 180, 38));
        _authorStatus = Title("Select a file. Changes to rules and UI take effect after restarting with Editor workspace enabled.", 13, Ui.Colour("text.caption"));
        _authorStatus.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        rows.AddChild(_authorStatus);
        _authorSaved = _authorRelative = "";
        _authorSourcePath = "";
    }

    /// <summary>
    /// YAML and province tables are edited as text. The property editor rewrites a document as
    /// JSON, and doing that to a YAML file would throw away its comments and its format, so it
    /// says where to edit instead.
    /// </summary>
    private bool AuthorTextOnly()
    {
        if (!ContentWorkbench.IsYaml(_authorRelative) && !_authorRelative.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) return false;
        _authorStatus.Text = Tr("This file is edited as text: use the Text tab. The property list shows what the game reads from it.");
        return true;
    }

    private void ReplaceAuthorDocument(string json)
    {
        if (json == _authorCode.Text) return;
        _authorCode.BeginComplexOperation();
        _authorCode.SelectAll(); _authorCode.InsertTextAtCaret(json);
        _authorCode.EndComplexOperation();
        _authorDirty = _authorCode.Text != _authorSaved;
    }

    private void OpenVisualLayoutEditor()
    {
        OpenContentEditor();
        const string relative = "gui/99_editor_layout.json";
        var path = Path.Combine(AuthorRoot, relative);
        if (File.Exists(path)) OpenAuthorFile(relative, path);
        else
        {
            _authorRelative = relative; _authorSaved = ""; _authorSourcePath = "";
            _authorCode.Text = "{\n  \"layout\": {}\n}\n";
            _authorCode.ClearUndoHistory(); _authorDirty = true;
            _authorStatus.Text = relative;
            RefreshAuthorDocumentHeading();
        }
        _authorTabs.CurrentTab = 2;
        _authorLayout.RefreshDocument();
    }

    private void NewAuthorDocument()
    {
        ConfirmAuthorExit(() =>
        {
            var dialog = new ConfirmationDialog { Name = "NewContentDocument", Title = Tr("New document"), DialogText = Tr("Relative path inside the mod, ending in .json, .yaml or .yml"), MinSize = new Vector2I(500, 150) };
            var path = new LineEdit { Name = "NewContentPath", Text = "localization/russian/99_my_names.json", OffsetTop = 55, OffsetRight = 470, OffsetBottom = 90 };
            dialog.AddChild(path);
            _authorCanvas.AddChild(dialog);
            dialog.Confirmed += () =>
            {
                try
                {
                    var relative = path.Text.Replace('\\', '/');
                    ScenarioLibrary.SafePath(AuthorRoot, relative);
                    if (!ContentWorkbench.IsEditable(relative))
                        throw new InvalidDataException(Tr("Use JSON or YAML in a declared content folder. Scenario documents remain JSON."));
                    if (File.Exists(ScenarioLibrary.SafePath(AuthorRoot, relative)))
                        throw new InvalidDataException(Tr("This document already exists. Open it in the file list."));
                    _authorRelative = relative; _authorSaved = ""; _authorSourcePath = "";
                    _authorCode.Text = relative.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
                        ? "province;owner;controller\n"
                        : StructuredData.IsYaml(relative) ? "{}\n" : "{\n}\n";
                    _authorCode.ClearUndoHistory(); _authorDirty = true;
                    _authorStatus.Text = relative; RebuildAuthorTree(); _authorLayout.RefreshDocument();
                    RefreshAuthorDocumentHeading();
                }
                catch (Exception e) { _authorStatus.Text = e.Message; }
                dialog.QueueFree();
            };
            dialog.Canceled += () => dialog.QueueFree();
            dialog.PopupCentered();
        });
    }

    private void OpenAuthorFile(string relative, string path)
    {
        try
        {
            // Read first: an unavailable file must not bind the previous buffer to a new save path.
            var contents = File.ReadAllText(path);
            _authorRelative = relative;
            _authorSourcePath = Path.GetFullPath(path);
            _authorSaved = contents;
            _authorCode.Text = _authorSaved;
            _authorCode.ClearUndoHistory();
            _authorDirty = false;
            _authorStatus.Text = relative;
            RefreshAuthorDocumentHeading();
            RebuildAuthorTree();
            _authorLayout.RefreshDocument();
        }
        catch (Exception e) { _authorStatus.Text = e.Message; }
    }

    private void RebuildAuthorTree()
    {
        var selection = _authorTree.GetSelected()?.GetMetadata(0).AsString();
        var expanded = new HashSet<string>();
        void Remember(TreeItem item)
        {
            if (item is null) return;
            if (!item.Collapsed) expanded.Add(item.GetMetadata(0).AsString());
            for (var child = item.GetFirstChild(); child is not null; child = child.GetNext()) Remember(child);
        }
        Remember(_authorTree.GetRoot());
        _authorTree.Clear();
        if (_authorCode.Text.Length == 0) return;
        try
        {
            // A YAML document is shown through the same converter the loaders use, so the tree
            // is what the game will read; a province table has no tree at all.
            if (_authorRelative.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) return;
            using var doc = StructuredData.ParseDocument(_authorRelative, _authorCode.Text);
            var root = _authorTree.CreateItem();
            var count = 0;
            void Add(JsonElement element, TreeItem parent, string key, string pointer, int depth)
            {
                if (++count > 4000) return;
                var item = _authorTree.CreateItem(parent);
                item.SetText(0, key);
                item.SetMetadata(0, pointer);
                var raw = element.GetRawText();
                var container = element.ValueKind is JsonValueKind.Object or JsonValueKind.Array;
                item.SetMetadata(1, raw);
                item.SetText(1, container ? element.ValueKind == JsonValueKind.Array ? $"[{element.GetArrayLength()}]" : "{…}" : raw);
                item.Collapsed = depth > 0 && !expanded.Contains(pointer);
                if (selection == pointer) item.Select(0);
                if (depth >= 6) return;
                if (element.ValueKind == JsonValueKind.Object)
                    foreach (var p in element.EnumerateObject()) Add(p.Value, item, p.Name, pointer + "/" + p.Name.Replace("~", "~0").Replace("/", "~1"), depth + 1);
                else if (element.ValueKind == JsonValueKind.Array)
                {
                    var index = 0;
                    foreach (var e in element.EnumerateArray().Take(100)) { Add(e, item, index.ToString(), pointer + "/" + index, depth + 1); index++; }
                }
            }
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
                foreach (var p in doc.RootElement.EnumerateObject()) Add(p.Value, root, p.Name, "/" + p.Name.Replace("~", "~0").Replace("/", "~1"), 0);
            else if (doc.RootElement.ValueKind == JsonValueKind.Array) Add(doc.RootElement, root, Tr("Document array"), "", 0);
            _authorTree.TooltipText = Tr("Property preview: first 100 array entries, 6 levels. The Source tab exposes the complete document.");
        }
        catch (Exception e) { _authorStatus.Text = e.Message; }
    }

    private void RefreshAuthorDocumentHeading()
    {
        if (_authorDocumentHeading is null || _authorFormatBadge is null) return;
        _authorDocumentHeading.Text = _authorRelative;
        _authorDocumentHeading.TooltipText = _authorSourcePath.Length > 0 ? _authorSourcePath : _authorRelative;
        _authorFormatBadge.Text = _authorRelative.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
            ? "CSV" : StructuredData.IsYaml(_authorRelative) ? "YAML" : "JSON";
    }

    private void AuthorOperation(bool save)
    {
        if (string.IsNullOrEmpty(_authorRelative)) return;
        try
        {
            _authorStatus.Text = Tr(ContentWorkbench.Validate(_authorRelative, _authorCode.Text));
            if (!save) return;
            ContentWorkbench.EnsureMod(AuthorRoot);
            var target = ScenarioLibrary.SafePath(AuthorRoot, _authorRelative);
            var expected = string.Equals(_authorSourcePath, target, StringComparison.OrdinalIgnoreCase) ? _authorSaved : null;
            var path = ContentWorkbench.Write(AuthorRoot, _authorRelative, _authorCode.Text, expected);
            _authorSourcePath = Path.GetFullPath(path);
            _authorSaved = _authorCode.Text; _authorDirty = false;
            _authorRefreshFiles?.Invoke();
            _authorStatus.Text = Tr("Saved. Previous version: .bak. Enable Editor workspace and restart for rules/UI changes.") + " " + path;
        }
        catch (Exception e) { _authorStatus.Text = Tr(e.Message); }
    }

    /// <summary>The scenario in one line: its day, how many countries can be played and how many wars are on, when its world is the one behind the window.</summary>
    private string ScenarioFacts(ScenarioEntry entry)
    {
        // A campaign under way is not its scenario any more: its day and its wars would be told as the scenario's.
        if (entry is null || _campaign is not { ElapsedDays: 0 } || !string.Equals(_campaign.ScenarioId, entry.Id, StringComparison.OrdinalIgnoreCase)) return "";
        var summary = ObserverUiRules.ComputeWorldSummary(_campaign);
        return Loc.Format("{0} · {1} countries · {2} wars", _campaign.Date.Display(), summary.CountryCount, summary.OpenWarCount);
    }

    // Files next to the manifest travel with the workshop scenario, including on Android.
    // An explicit mod sprite still wins over a plate shipped with the base game.
    private static bool HasLocalPlate(ScenarioEntry entry)
    {
        if (string.IsNullOrEmpty(entry.ManifestFile)) return false;
        var sprite = SpriteCatalog.TextureOf("scenario_" + entry.Id.ToLowerInvariant());
        return sprite.Length == 0 || sprite.StartsWith("res://game/gfx/interface/scenarios/", StringComparison.OrdinalIgnoreCase);
    }

    // Let a copy inherit its original picture without writing duplicate assets.
    // Local plates and explicit mod sprites still take precedence.
    private static string ScenarioPlatePath(ScenarioEntry entry, string name)
    {
        var path = Path.Combine(Path.GetDirectoryName(entry.ManifestFile)!, name);
        if (File.Exists(path)) return path;
        if (entry.Manifest?.WorkshopFiles is { } source)
        {
            path = Path.Combine(source.StockDirectory, name);
            if (File.Exists(path)) return path;
        }
        var basis = entry.Manifest?.HistoryInherits.GetValueOrDefault("identities") ?? entry.Manifest?.HistoryFolder;
        if (basis is "1619" or "1854" or "1986" or ScenarioHistory.BaseFolder &&
            GameDataLoader.DataFolder("scenarios", basis) is { } bookmark)
            return Path.Combine(bookmark, name);
        return null;
    }

    private static Texture2D LocalThumbnail(ScenarioEntry entry)
    {
        if (!HasLocalPlate(entry)) return null;
        foreach (var name in new[] { "thumbnail.jpg", "preview.jpg" })
        {
            var path = ScenarioPlatePath(entry, name);
            if (File.Exists(path) && LoadingScreen.Picture(path) is { } image) return image;
        }
        return null;
    }

    /// <summary>A scenario's picture: its own sprite (scenario_&lt;id&gt;), else the night Earth, else none.</summary>
    internal static Texture2D ScenarioPicture(string id, bool allowNightEarth = true)
    {
        // The scenario's own map, drawn from the game's data (Tools/bake-menu-globe.py --scenario),
        // or a mod's picture of its own. The generated night Earth stands in for a scenario that has
        // neither, and not for a player who turned the generated pictures off.
        var own = SpriteCatalog.TextureOf("scenario_" + id.ToLowerInvariant());
        if (own.Length > 0 && LoadingScreen.Picture(own) is { } picture) return picture;
        // A phone carries the imported picture and not the file the catalogue finds pictures by.
        foreach (var kind in new[] { ".jpg", ".png" })
            if (LoadingScreen.Picture($"res://game/gfx/interface/scenarios/scenario_{id.ToLowerInvariant()}{kind}") is { } shipped) return shipped;
        if (!allowNightEarth || LoadingScreen.IllustrationPaths().Length == 0) return null;
        var night = SpriteCatalog.TextureOf("loading_earth_night");
        return night.Length > 0 ? LoadingScreen.Picture(night) : null;
    }
}
