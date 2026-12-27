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

    private VBoxContainer AuthorWindow(string heading, Action onClose = null, string closeLabel = "Close", Action reopen = null, bool readable = false, bool scenarioLibrary = false, bool countryDock = false, bool packageBar = true)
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
        var panel = TexturedPanel(cover);
        if (countryDock) PlaceCountryDock(panel, cover);
        else Ui.Place(panel, "workshop.panel");
        var rows = countryDock ? PanelRows(panel, 14, 10, 7) : PanelRows(panel, 20, 16, 10);
        var header = new HBoxContainer();
        rows.AddChild(header);
        var title = Title(heading, countryDock ? 18 : 25, Ui.Colour("text.accent"));
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(title);
        // Navigation is explicit, not inherited from the window being replaced.
        // Otherwise a child of the library inherits "main menu" as its Close action,
        // while the same editor opened from a campaign only hides its canvas.
        var touch = DealOrForce.Platform.PlatformProfile.Current.IsTouchPrimary;
        var navHeight = touch ? MathF.Max(42f, DealOrForce.Platform.PlatformProfile.Current.RecommendedCloseButtonPx) : 36f;
        var closeSide = touch ? MathF.Max(44f, DealOrForce.Platform.PlatformProfile.Current.RecommendedCloseButtonPx) : 36f;
        var closeHeight = touch ? MathF.Max(42f, DealOrForce.Platform.PlatformProfile.Current.RecommendedCloseButtonPx) : 36f;
        _authorExit = onClose ?? OpenScenarioLibrary;
        if (!scenarioLibrary && onClose is not null && closeLabel == "Back")
        {
            var previous = ActionButton(countryDock ? "Back" : "Back to previous editor", () => ConfirmAuthorExit(onClose), countryDock ? 72 : touch ? 220f : 200f, navHeight);
            previous.Name = "WorkshopPreviousEditor";
            header.AddChild(previous);
        }
        Action scenariosExit = !scenarioLibrary && closeLabel != "Back to scenarios" ? OpenScenarioLibrary : _authorExit;
        var navigation = ActionButton(scenarioLibrary ? closeLabel : "Back to scenarios", () => ConfirmAuthorExit(scenariosExit), countryDock ? 132 : touch ? 236f : 220f, navHeight);
        if (countryDock)
        {
            navigation.ClipText = true;
            navigation.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            navigation.TooltipText = navigation.Text;
        }
        navigation.Name = scenarioLibrary ? "WorkshopMainMenu" : "WorkshopScenarios";
        header.AddChild(navigation);
        var closeBtn = ActionButton("×", () => ConfirmAuthorExit(_authorExit), closeSide, closeHeight);
        closeBtn.Name = "WorkshopCloseButton";
        closeBtn.TooltipText = Ui.Tip(Loc.Get("Close"));
        header.AddChild(closeBtn);
        if (packageBar) AddAuthorPackageBar(rows, reopen ?? OpenScenarioLibrary);
        if (readable)
            panel.CallDeferred(Node.MethodName.AddChild, new DecisionDialogLayout { Name = "WorkshopReadability", Panel = panel, LayoutKey = "workshop.panel" });
        return rows;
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
        BuildScenarioBrowser(rows, ScenarioLibrary.Discover(ScenarioRoots, Path.Combine(AuthorRoot, "scenarios")),
            _authorScenarioId, id => _authorScenarioId = id, RunScenarioAction, ScenarioFacts,
            _campaign?.ProvinceMap is not null, InterfaceScale.CompactCanvas, editGenerated: true, historyWorkspace: AuthorRoot);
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
        stack.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, LayoutPresetMode.Minsize, phone ? 5 : 10);
        stack.AddThemeConstantOverride("separation", phone ? 10 : 6);
        var thumb = new TextureRect
        {
            Name = "ScenarioMiniature", ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered, MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsVertical = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(phone ? 72 : 0, 0)
        };
        stack.AddChild(thumb);
        var name = Title(entry.Name, compact || phone ? 16 : 19, Ui.Colour("text.bright"));
        name.Name = "ScenarioCardTitle";
        name.AutowrapMode = phone ? TextServer.AutowrapMode.WordSmart : TextServer.AutowrapMode.Off;
        name.CustomMinimumSize = new Vector2(0, compact || phone ? 26 : 31);
        name.MouseFilter = MouseFilterEnum.Ignore;
        name.ClipText = true;
        if (phone)
        {
            name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            name.VerticalAlignment = VerticalAlignment.Center;
            name.MaxLinesVisible = 2;
            name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        }
        stack.AddChild(name);
        return thumb;
    }

    // Shared by the menu and the in-game workshop. Browsing only reads manifests and thumbnails.
    internal static void BuildScenarioBrowser(VBoxContainer rows, IReadOnlyList<ScenarioEntry> entries,
        string preferred, Action<string> remember, Action<ScenarioAction, ScenarioEntry, Label> open,
        Func<ScenarioEntry, string> facts, bool mapReady, bool compact, bool editGenerated = false, string historyWorkspace = null)
    {
        var phone = Platform.PlatformProfile.Current?.IsTouchPrimary == true || OS.HasFeature("mobile");
        var columns = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        columns.AddThemeConstantOverride("separation", 18);
        rows.AddChild(columns);
        var scroll = new ScrollContainer { Name = "ScenarioList", SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = .8f, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        columns.AddChild(scroll);
        var cards = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        cards.AddThemeConstantOverride("separation", phone ? 4 : 10);
        scroll.AddChild(cards);
        var details = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1.65f };
        details.AddThemeConstantOverride("separation", compact ? 6 : 12);
        columns.AddChild(details);
        var hero = new Control { SizeFlagsVertical = SizeFlags.Fill, CustomMinimumSize = new Vector2(0, compact ? 130 : 215), ClipContents = true };
        details.AddChild(hero);
        var detailsPicture = new TextureRect
        {
            Name = "ScenarioPlate",
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            MouseFilter = MouseFilterEnum.Ignore
        };
        detailsPicture.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        hero.AddChild(detailsPicture);
        var shade = new TextureRect
        {
            Texture = new GradientTexture2D
            {
                Gradient = new Gradient { Offsets = new[] { 0f, 0.52f, 1f }, Colors = new[] { new Color(0, 0, 0, 0), new Color(0, 0, 0, 0.12f), new Color(0, 0, 0, 0.91f) } },
                FillFrom = new Vector2(0, 0), FillTo = new Vector2(0, 1), Width = 8, Height = 128
            },
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = MouseFilterEnum.Ignore
        };
        shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        hero.AddChild(shade);

        // A dated scenario with no illustration should never inherit a modern skyline or borders.
        // Use the manifest only. An illustration supplied by a mod still takes precedence.
        (VBoxContainer Box, Label Date, Label Era) Calendar(Control parent, bool large)
        {
            var box = new VBoxContainer { Name = "ScenarioCalendar", MouseFilter = MouseFilterEnum.Ignore,
                Alignment = BoxContainer.AlignmentMode.Center };
            parent.AddChild(box);
            box.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            box.OffsetLeft = 8;
            box.OffsetRight = -8;
            if (large) box.OffsetBottom = compact ? -56 : -80;
            box.AddThemeConstantOverride("separation", compact ? 1 : 4);
            var date = Title("", large ? (compact ? 21 : 30) : (compact ? 16 : 21), MenuChromeTheme.Paper);
            var era = Title("", compact ? 13 : 15, MenuChromeTheme.BrassHi);
            date.Name = "ScenarioDate";
            era.Name = "ScenarioEra";
            foreach (var label in new[] { date, era })
            {
                label.AutowrapMode = TextServer.AutowrapMode.Off;
                label.ClipText = true;
                label.HorizontalAlignment = HorizontalAlignment.Center;
                label.MouseFilter = MouseFilterEnum.Ignore;
            }
            box.AddChild(date);
            box.AddChild(MenuChromeTheme.CreateEngravedRule("DateRule", 0));
            box.AddChild(era);
            return (box, date, era);
        }
        var calendar = Calendar(hero, true);
        var dates = new Dictionary<ScenarioEntry, (string Date, string Era)>();
        void ShowDate(ScenarioEntry entry)
        {
            calendar.Box.Hide();
            if (entry is null || !dates.TryGetValue(entry, out var stamp)) return;
            calendar.Date.Text = stamp.Date;
            calendar.Era.Text = stamp.Era;
            calendar.Box.Show();
        }

        var foot = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.End };
        foot.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, LayoutPresetMode.Minsize, 16);
        foot.AddThemeConstantOverride("separation", 2);
        hero.AddChild(foot);
        hero.Name = "ScenarioHero";
        var detailsName = Title("", compact ? 23 : 30, Ui.Colour("text.bright"));
        detailsName.Name = "ScenarioName";
        detailsName.AutowrapMode = TextServer.AutowrapMode.Off;
        detailsName.CustomMinimumSize = new Vector2(0, compact ? 34 : 46);
        detailsName.ClipText = true;
        detailsName.AddThemeConstantOverride("outline_size", 3);
        foot.AddChild(detailsName);
        var detailsFacts = Title("", 14, Ui.Colour("text.accent"));
        detailsFacts.AutowrapMode = TextServer.AutowrapMode.Off;
        detailsFacts.ClipText = true;
        foot.AddChild(detailsFacts);

        var textScroll = new ScrollContainer { Name = "ScenarioDescriptionScroll",
            SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        details.AddChild(textScroll);
        var description = Title("", 15, Ui.Colour("text.body"));
        description.Name = "ScenarioDescription";
        MenuChromeTheme.StyleExistingLabel(description, compact ? 14 : 16, MenuChromeTheme.PaperDim);
        description.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        description.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        textScroll.AddChild(description);
        var error = Title("", 14, Ui.Colour("state.warning"));
        error.Visible = false;
        error.Name = "ScenarioOpenError";
        error.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        details.AddChild(error);
        ScenarioEntry chosen = null;
        var launch = new HBoxContainer();
        launch.AddThemeConstantOverride("separation", 10);
        details.AddChild(launch);
        void Play() { if (chosen is not null) open(ScenarioAction.Play, chosen, error); }
        var play = ScenarioButton("Choose country on map", Play, phone ? 46 : compact ? 42 : 50, true);
        play.Name = "StartSelectedScenario";
        play.SizeFlagsStretchRatio = 1.26f;
        launch.AddChild(play);
        var borders = ScenarioButton("scenario.border.tab", () => open(ScenarioAction.SourceBorders, chosen, error), phone ? 46 : 44);
        borders.Name = "EditScenarioBorders";
        borders.SizeFlagsStretchRatio = .72f;
        borders.TooltipText = Loc.Get("scenario.border.shortcut");
        launch.AddChild(borders);
        var edit = ScenarioButton("Edit selected scenario on map", () => open(ScenarioAction.EditFile, chosen, error), phone ? 46 : 42);
        edit.Name = "EditSelectedScenario";
        edit.SizeFlagsStretchRatio = .92f;
        var history = ScenarioButton("scenario.sheet.editor", () => open(ScenarioAction.SourceHistory, chosen, error), phone ? 46 : 44);
        history.Name = "EditScenarioHistory";
        history.SizeFlagsStretchRatio = 1.10f;
        history.TooltipText = Loc.Get("scenario.border.history");
        launch.AddChild(history);
        launch.AddChild(edit);
        var items = new List<(Button Card, ScenarioEntry Entry)>();
        var thumbnails = new Dictionary<ScenarioEntry, TextureRect>();
        // Keep only the selected large plate. A fast scroll or a closed menu cancels pending work.
        int selection = 0;
        async void ShowPlate(ScenarioEntry entry)
        {
            var ticket = ++selection;
            detailsPicture.Texture = entry is null ? null : thumbnails[entry].Texture;
            if (entry is null || detailsPicture.Texture is null || !HasLocalPlate(entry)) return;
            await rows.ToSignal(rows.GetTree(), SceneTree.SignalName.ProcessFrame);
            if (ticket != selection || !IsInstanceValid(rows) || !rows.IsVisibleInTree() || rows.IsQueuedForDeletion()) return;
            var path = ScenarioPlatePath(entry, "preview.jpg");
            if (File.Exists(path) && LoadingScreen.Picture(path) is { } plate) detailsPicture.Texture = plate;
        }
        void Choose(ScenarioEntry entry)
        {
            chosen = entry;
            remember(entry?.Id ?? "");
            foreach (var (card, item) in items)
            {
                card.ButtonPressed = item == chosen;
                if (card.ButtonPressed)
                {
                    Callable.From(() =>
                    {
                        if (item == chosen && IsInstanceValid(scroll) && scroll.IsVisibleInTree() && IsInstanceValid(card))
                            scroll.EnsureControlVisible(card);
                    }).CallDeferred();
                }
                MenuChromeTheme.StyleWellButton(card, selected: item == chosen, fontSize: 15);
                var name = card.FindChild("ScenarioCardTitle", true, false) as Label;
                name?.AddThemeColorOverride("font_color", Ui.Colour(item == chosen ? "shell.brass_hi" : "shell.paper"));
            }
            play.Disabled = chosen is null;
            edit.Visible = chosen is not null && (editGenerated || !string.IsNullOrEmpty(chosen.WorldFile));
            history.Visible = ScenarioHistoryDraft.CanOpen(chosen, historyWorkspace);
            borders.Visible = history.Visible && ScenarioHistoryDraft.OffersBorderMap(chosen.Manifest);
            play.Text = Loc.Get(history.Visible ? "scenario.source.choose" : "Choose country on map");
            edit.Text = Loc.Get(history.Visible ? "scenario.border.snapshot" : "Edit selected scenario on map");
            edit.Disabled = !mapReady || !edit.Visible;
            edit.TooltipText = Loc.Get(history.Visible ? "scenario.border.snapshot_hint" :
                edit.Disabled ? "Generated scenarios: use Edit current world on map to create a copy."
                : "Workspace scenarios save in place; base and mod scenarios become independent copies.");
            error.Text = "";
            error.Hide();
            detailsName.Text = chosen is null ? "" : Loc.Get(chosen.Name);
            ShowPlate(chosen);
            ShowDate(chosen);
            detailsFacts.Text = chosen is null ? "" : facts?.Invoke(chosen) ?? "";
            if (detailsFacts.Text.Length == 0 && chosen?.Manifest is { } data &&
                data.TryResolveStartDate(out var opening, out _) && Loc.Has("era." + data.Era) && HasLocalPlate(chosen) &&
                File.Exists(ScenarioPlatePath(chosen, "preview.jpg")))
                detailsFacts.Text = new GameDate(opening.Year, opening.Month, opening.Day).Display() + "  ·  " + Loc.Get("era." + data.Era);
            detailsFacts.Visible = detailsFacts.Text.Length > 0;
            var brief = chosen?.Description;
            if (chosen?.Manifest is { } selected &&
                brief is "scenario.brief.2024" or "scenario.brief.2024_neutral" or "scenario.brief.1986" or "scenario.brief.1986_neutral")
                brief = brief.Replace("_neutral", "", StringComparison.Ordinal) + (selected.NeutralStart ? "_neutral" : "");
            description.Text = chosen is null ? Loc.Get("Create / select mod") : Loc.Get(brief) +
                (facts is null ? "" : ScenarioMapLine(chosen));
            textScroll.ScrollVertical = 0;
        }
        foreach (var entry in WorkshopScenarioLoader.MenuOrder(entries))
        {
            var card = ScenarioButton("", () => Choose(entry), phone ? 58 : compact ? 128 : 190);
            card.ToggleMode = true;
            card.SetMeta("scenario_id", entry.Id);
            card.TooltipText = Loc.Get("Click to choose this scenario, double-click to start it.");
            cards.AddChild(card);
            thumbnails.Add(entry, ScenarioThumbnail(card, entry, compact, phone));
            card.GuiInput += input =>
            {
                if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left, DoubleClick: true })
                {
                    Choose(entry);
                    card.AcceptEvent();
                    Play();
                }
            };
            items.Add((card, entry));
        }
        Choose(entries.FirstOrDefault(e => e.Id == preferred) ?? entries.FirstOrDefault());
        // Show the controls first. Never construct a campaign just to draw its map.
        // A closed menu must not keep loading the rest of a modded catalogue.
        async void FillPictures()
        {
            foreach (var entry in entries.OrderByDescending(e => e == chosen))
            {
                await rows.ToSignal(rows.GetTree(), SceneTree.SignalName.ProcessFrame);
                if (!IsInstanceValid(rows) || !rows.IsVisibleInTree() || rows.IsQueuedForDeletion()) return;
                var start = default(HistoricalDate);
                var era = "era." + entry.Manifest?.Era;
                var dated = entry.Manifest is { } manifest && manifest.TryResolveStartDate(out start, out _) && Loc.Has(era);
                var picture = LocalThumbnail(entry) ?? ScenarioPicture(entry.Id, allowNightEarth: !dated);
                thumbnails[entry].Texture = picture;
                if (picture is null && dated)
                {
                    var stamp = Calendar(thumbnails[entry], false);
                    var date = new GameDate(start.Year, start.Month, start.Day).Display();
                    var chapter = Loc.Get(era);
                    stamp.Date.Text = phone ? start.Year.ToString(Loc.Culture) : date;
                    stamp.Era.Text = chapter;
                    stamp.Era.Visible = !phone;
                    dates.Add(entry, (date, chapter));
                }
                if (chosen != entry) continue;
                ShowPlate(entry);
                ShowDate(entry);
            }
        }
        FillPictures();

        rows.AddChild(MenuChromeTheme.CreateEngravedRule("WorkshopRule", 1f));
        var heading = Title("Workshop", compact ? 15 : 18, Ui.Colour("text.accent"));
        rows.AddChild(heading);
        var actions = new GridContainer { Name = "WorkshopActions", Columns = 3 };
        actions.AddThemeConstantOverride("h_separation", 8);
        actions.AddThemeConstantOverride("v_separation", 5);
        rows.AddChild(actions);
        void Add(string caption, ScenarioAction action, string nodeName)
        {
            var button = ScenarioButton(caption, () => open(action, chosen, error), phone ? 46 : compact ? 36 : 40);
            button.Name = nodeName;
            if (action is ScenarioAction.Copy or ScenarioAction.Map) button.Disabled = !mapReady;
            actions.AddChild(button);
        }
        Add("studio.open_btn", ScenarioAction.Studio, "OpenModContentStudio");
        Add("Content editor", ScenarioAction.Content, "OpenContentEditor");
        Add("UI layout editor", ScenarioAction.Layout, "OpenLayoutEditor");
        Add("Country editor", ScenarioAction.Country, "OpenCountryEditor");
        Add("Flag editor", ScenarioAction.Flag, "OpenFlagEditor");
        Add("Event editor", ScenarioAction.Events, "OpenEventEditor");
        Add("World mechanics", ScenarioAction.Mechanics, "OpenWorldMechanics");
        Add("Create scenario from this world", ScenarioAction.Copy, "CopyScenario");
        Add("Edit current world on map", ScenarioAction.Map, "OpenMapEditor");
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
            var running = MapCatalog.ActiveMapId;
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
            await LoadingPhase("Reading scenario", 15);
            // The map in memory (after a switch of map, still the old one) spares reading its picture for a carry.
            var running = _campaign.ProvinceMap is { } map ? MapProvinceGrid.FromTopology(RunningMapId(), map) : null;
            var next = ScenarioLibrary.Create(entry, _campaignSeed, _campaign.ProvinceMap?.ProvinceCount ?? 0, running, _pickerMechanics.StartSwitches());
            // Only a world the generator built from history receives the mods' history: 2024's, or a
            // scenario's own world, whose mods write theirs in its folder (history/<category>/<folder>).
            // A full world snapshot is already complete: never seed it with 2024 defaults.
            if (entry.WorldFile.Length == 0 && (entry.Id == "2024" || next.OwnWorld)) _modLoader.ApplyCampaignData(next);
            await LoadingPhase("Preparing map", 60);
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
            await LoadingPhase("Ready", 100);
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
