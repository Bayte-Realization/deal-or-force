using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// World mechanics: every switch of the world about to be played, by group, with what it adds and what switching it
/// off leaves behind, and the ready sets (common/mechanic_presets). Opened from the picker's world drawer; the choice
/// is a <see cref="MechanicPlan"/> held beside the picker's world and put into it when the campaign begins
/// (<see cref="ApplyPickerMechanics"/>). A switch that decides how the world is built makes the picker build the world
/// again, with the same seed, when this window closes.
///
/// The frame and the rows are the settings screen's: the same plate, header, tabs, well, rows of a name, an On/Off
/// plate and the lines under it, and the ready sets drawn as the sets themselves (SettingsUI, SettingsRows, PresetRows).
/// </summary>
public partial class DealOrForceGame
{
    private const string MechanicsSetsTab = "__sets";

    private Control _mechanicsLayer;
    private VBoxContainer _mechanicsRows;
    private GridContainer _mechanicsTabStrip;
    private Label _mechanicsNotice;
    private readonly Dictionary<string, Button> _mechanicsTabs = new(StringComparer.OrdinalIgnoreCase);
    private string _mechanicsTab = MechanicsSetsTab;
    private OptionButton _pickerMechanicsSelect;
    private Button _mechanicsSaveMod, _mechanicsSaveScenario, _mechanicsDone;
    private Label _mechanicsSubtitle, _mechanicsSaveLine;
    private Control _mechanicsFocusBack;
    /// <summary>
    /// Opened from the workshop: the author's side. It edits the author's own set of changes (not the player's choice
    /// for the next campaign), offers to save them into the mod or the loaded scenario, and closing it builds no world.
    /// </summary>
    private bool _mechanicsFromWorkshop;
    /// <summary>What the last save wrote, or why it failed, written again in the running language; null when nothing was saved since the last change.</summary>
    private Func<string> _mechanicsSaved;
    private bool _mechanicsSaveFailed;

    private const string MechanicsPlayerSubtitle =
        "What this world runs. Your choice applies to the campaign you start from here; the scenario itself does not change.";
    private const string MechanicsAuthorSubtitle =
        "What this world runs. Save your choice into your mod or scenario, and its players start with it.";

    /// <summary>The mechanics chosen for the next campaign; kept for the session, so the next new game starts from them.</summary>
    private readonly MechanicPlan _pickerMechanics = new();

    /// <summary>The author's changes in the workshop, kept apart from the player's choice so neither leaks into the other.</summary>
    private MechanicPlan _workshopMechanics = new();

    /// <summary>The set of changes the window shows and edits: the author's over the workshop, the player's over the picker.</summary>
    private MechanicPlan WindowMechanics => _mechanicsFromWorkshop ? _workshopMechanics : _pickerMechanics;

    // Finger sizes of the mechanics window on a phone, in canvas pixels (half a dp each on the S22):
    // a switch 26 dp tall instead of 16, the window's own actions 30 dp.
    private const float MechanicsTouchRowHeight = 52f, MechanicsTouchActionHeight = 60f;

    private void BuildWorldMechanicsInterface()
    {
        _mechanicsLayer = FullLayer("WorldMechanics");
        _mechanicsLayer.Visible = false;
        _mechanicsLayer.MouseFilter = MouseFilterEnum.Stop;
        // Its own canvas above the workshop's (layer 60), so authors open it from there as players do from the picker.
        var canvas = new CanvasLayer { Name = "WorldMechanicsCanvas", Layer = 61 };
        AddChild(canvas);
        canvas.AddChild(_mechanicsLayer);

        var veil = new ColorRect { Color = MenuChromeTheme.VeilColor, MouseFilter = MouseFilterEnum.Stop };
        veil.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _mechanicsLayer.AddChild(veil);

        var panel = TexturedPanel(_mechanicsLayer);
        panel.Name = "WorldMechanicsPanel";
        MenuChromeTheme.StyleArchitecturalPlate(panel, brassCorners: true);
        Ui.Place(panel, "modal.mechanics");

        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        var frame = new VBoxContainer();
        frame.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        frame.AddThemeConstantOverride("separation", touch ? 6 : 10);
        panel.AddChild(frame);

        BuildMechanicsContents(frame, touch);
        BuildMechanicsFooter(frame, touch);

        void QueueTranslation() => Callable.From(() =>
        {
            if (!IsInstanceValid(_mechanicsLayer) || !_mechanicsLayer.IsVisibleInTree()) return;
            RefreshMechanicsWindow();
        }).CallDeferred();
        WhileInTree(_mechanicsLayer, () => Loc.LanguageChanged += QueueTranslation,
            () => Loc.LanguageChanged -= QueueTranslation);
    }

    private static MarginContainer MechanicsMargin()
    {
        var margin = new MarginContainer();
        margin.AddThemeConstantOverride("margin_left", 28);
        margin.AddThemeConstantOverride("margin_right", 28);
        return margin;
    }

    private void BuildMechanicsContents(VBoxContainer frame, bool touch)
    {
        var head = MechanicsMargin();
        head.AddThemeConstantOverride("margin_top", touch ? 10 : 20);
        frame.AddChild(head);
        var headRows = new VBoxContainer();
        headRows.AddThemeConstantOverride("separation", touch ? 6 : 10);
        head.AddChild(headRows);
        var close = ActionButton("×", HideWorldMechanics, 38, 32);
        close.Name = "CloseWorldMechanics";
        close.TooltipText = Ui.Tip(Tr("Close"));
        MenuChromeTheme.StyleWellButton(close, false, 15);
        ScreenHeader(headRows, "World mechanics", MechanicsPlayerSubtitle, false, close);
        MenuChromeTheme.StyleScreenHeader(headRows.GetChildOrNull<PanelContainer>(0));
        // The subtitle says whose window this is: a player's choice for a campaign, or an author's for a mod.
        _mechanicsSubtitle = headRows.FindChildren("*", "Label", true, false).OfType<Label>()
            .FirstOrDefault(label => label.Text == Tr(MechanicsPlayerSubtitle));
        _mechanicsTabStrip = MechanicsTabGrid(headRows, touch);

        var bodyWrap = MechanicsMargin();
        bodyWrap.SizeFlagsVertical = SizeFlags.ExpandFill;
        frame.AddChild(bodyWrap);
        var body = new PanelContainer { SizeFlagsVertical = SizeFlags.ExpandFill, ClipContents = true };
        body.AddThemeStyleboxOverride("panel", MenuChromeTheme.WellBox(0, 0));
        bodyWrap.AddChild(body);
        _mechanicsRows = ScrollablePanelRows(body, 20, touch ? 8 : 14, touch ? 8 : 12);
        _mechanicsRows.Name = "WorldMechanicsRows";
    }

    private void BuildMechanicsFooter(VBoxContainer frame, bool touch)
    {
        var foot = MechanicsMargin();
        foot.AddThemeConstantOverride("margin_bottom", touch ? 12 : 18);
        frame.AddChild(foot);
        var footRows = new VBoxContainer();
        footRows.AddThemeConstantOverride("separation", 8);
        foot.AddChild(footRows);
        _mechanicsNotice = RowLabel("", 12, MenuChromeTheme.BrassHi);
        _mechanicsNotice.Name = "WorldMechanicsNotice";
        _mechanicsNotice.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        footRows.AddChild(_mechanicsNotice);
        // What a save wrote, or why it did not: a line of its own, so a failure is not read into the counts above.
        _mechanicsSaveLine = RowLabel("", 12, MenuChromeTheme.BrassHi);
        _mechanicsSaveLine.Name = "WorldMechanicsSaveLine";
        _mechanicsSaveLine.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        footRows.AddChild(_mechanicsSaveLine);

        var actionH = touch ? MechanicsTouchActionHeight : 40;
        // Four buttons over the workshop: a flow, so a narrow screen puts the last ones on a second line.
        var actions = new HFlowContainer();
        actions.AddThemeConstantOverride("h_separation", 8);
        actions.AddThemeConstantOverride("v_separation", 8);
        footRows.AddChild(actions);
        _mechanicsDone = ActionButton("Done", HideWorldMechanics, 180, actionH, true);
        _mechanicsDone.Name = "WorldMechanicsDone";
        MenuChromeTheme.StylePrimaryCta(_mechanicsDone, 14, serif: false);
        actions.AddChild(_mechanicsDone);
        var reset = ActionButton("Back to the scenario's own", () =>
        {
            WindowMechanics.Clear();
            _mechanicsSaved = null;
            ShowMechanicsTab(_mechanicsTab);
        }, 200, actionH);
        reset.Name = "WorldMechanicsReset";
        MenuChromeTheme.StyleWellButton(reset, false, 13);
        reset.TooltipText = Ui.Tip(Tr("Undo every change: each mechanic as the scenario made it."));
        actions.AddChild(reset);
        // A mod's or scenario's own mechanics: its players start with them and nobody has to say what to switch.
        _mechanicsSaveMod = ActionButton("Save to my mod", SaveMechanicsToMod, 200, actionH);
        _mechanicsSaveMod.Name = "WorldMechanicsSaveMod";
        MenuChromeTheme.StyleWellButton(_mechanicsSaveMod, false, 13);
        actions.AddChild(_mechanicsSaveMod);
        _mechanicsSaveScenario = ActionButton("", SaveMechanicsToScenario, 200, actionH);
        _mechanicsSaveScenario.Name = "WorldMechanicsSaveScenario";
        MenuChromeTheme.StyleWellButton(_mechanicsSaveScenario, false, 13);
        actions.AddChild(_mechanicsSaveScenario);
    }

    private void RefreshMechanicsWindow()
    {
        if (_mechanicsSubtitle is not null) _mechanicsSubtitle.Text = Tr(_mechanicsFromWorkshop ? MechanicsAuthorSubtitle : MechanicsPlayerSubtitle);
        RebuildMechanicsTabs();
        ShowMechanicsTab(_mechanicsTab);
    }

    private void ShowWorldMechanics() => ShowWorldMechanics(fromWorkshop: false);

    private void ShowWorldMechanics(bool fromWorkshop)
    {
        if (_campaign is null) return;
        _mechanicsFromWorkshop = fromWorkshop;
        _mechanicsSaved = null;
        EnsureScreen("world_mechanics", BuildWorldMechanicsInterface);
        _mechanicsLayer.Visible = true;
        _mechanicsLayer.MoveToFront();
        RefreshMechanicsWindow();
        // The keyboard goes with the window, not to the screen under it, and comes back where it was on closing.
        _mechanicsFocusBack = GetViewport()?.GuiGetFocusOwner();
        Callable.From(() => { if (IsInstanceValid(_mechanicsDone) && _mechanicsDone.IsVisibleInTree()) _mechanicsDone.GrabFocus(); }).CallDeferred();
    }

    /// <summary>Close the window and, when a switch that decides how the world is built changed, build the world again.</summary>
    private async void HideWorldMechanics()
    {
        if (!IsInstanceValid(_mechanicsLayer) || !_mechanicsLayer.Visible) return;
        _mechanicsLayer.Visible = false;
        if (_mechanicsFocusBack is not null && IsInstanceValid(_mechanicsFocusBack) && _mechanicsFocusBack.IsVisibleInTree())
            _mechanicsFocusBack.GrabFocus();
        _mechanicsFocusBack = null;
        if (_mechanicsFromWorkshop)
        {
            if (_menuWorkshopExit is not null)
            {
                _menuWorkshopExit(null, AuthorRoot);
                return;
            }
            // Never strand an author on the globe if the opener was replaced.
            if (!IsInstanceValid(_authorCanvas) || !_authorCanvas.Visible) OpenScenarioLibrary();
            return;
        }
        SyncPickerMechanicsRow();
        RefreshPickerWorldFormatSummary();
        await RebuildPickerWorldForMechanics();
    }

    /// <summary>Group of a switch as the tabs know it: a group no file names is "other".</summary>
    private static string MechanicGroupOf(MechanicEntry entry) =>
        MechanicCatalogue.GroupOf(entry.Group) is null ? MechanicCatalogue.OtherGroup : entry.Group;

    // Keep the ten built-in groups in two balanced rows. Extra mod groups can
    // scroll independently without pushing the mechanic list off a short screen.
    private static GridContainer MechanicsTabGrid(VBoxContainer rows, bool touch)
    {
        var host = new PanelContainer { Name = "MechanicsTabsHost" };
        if (ChromePlateArt.BuildTabStripStyle() is { } style) host.AddThemeStyleboxOverride("panel", style);
        rows.AddChild(host);
        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            FollowFocus = true,
        };
        host.AddChild(scroll);
        var grid = new GridContainer { Name = "MechanicsTabs", Columns = 5, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", (int)Ui.Metric("tab.gap", 6));
        grid.AddThemeConstantOverride("v_separation", 4);
        scroll.AddChild(grid);
        grid.MinimumSizeChanged += () => scroll.CustomMinimumSize =
            new Vector2(0, MathF.Min(grid.GetCombinedMinimumSize().Y, touch ? 120 : 100));
        return grid;
    }

    private void RebuildMechanicsTabs()
    {
        ClearChildren(_mechanicsTabStrip);
        _mechanicsTabs.Clear();
        AddMechanicsTab(MechanicsSetsTab, "Ready sets");
        var present = MechanicCatalogue.Known(_campaign).Select(MechanicGroupOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var group in MechanicCatalogue.Groups.Where(g => present.Contains(g.Id)))
            AddMechanicsTab(group.Id, group.Name);
        if (!_mechanicsTabs.ContainsKey(_mechanicsTab)) _mechanicsTab = MechanicsSetsTab;
    }

    private void AddMechanicsTab(string id, string label)
    {
        var height = Platform.PlatformProfile.Current?.IsTouchPrimary == true ? MechanicsTouchRowHeight : 36;
        var button = ActionButton(label, () => ShowMechanicsTab(id), 0, height);
        button.Name = "MechanicsTab_" + (id == MechanicsSetsTab ? "sets" : id);
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        button.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _mechanicsTabStrip.AddChild(button);
        _mechanicsTabs[id] = button;
    }

    /// <param name="focus">The name of the control just pressed, given focus again in the rebuilt tab, so a keyboard
    /// or a pad stays where it was.</param>
    private void ShowMechanicsTab(string tab, string focus = null)
    {
        if (_mechanicsRows is null || _campaign is null) return;
        var previousTab = _mechanicsTab;
        _mechanicsTab = _mechanicsTabs.ContainsKey(tab) ? tab : MechanicsSetsTab;
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        foreach (var (id, button) in _mechanicsTabs)
        {
            var selected = string.Equals(id, _mechanicsTab, StringComparison.OrdinalIgnoreCase);
            MenuChromeTheme.StyleTabButton(button, selected, touch ? 15 : 14);
            button.AddThemeColorOverride("font_color", selected ? MenuChromeTheme.BrassHi : MenuChromeTheme.PaperDim);
        }

        // A category starts at the top. Edits and translations keep the reader's place.
        var scroll = _mechanicsRows.GetParent()?.GetParent() as ScrollContainer ?? _mechanicsRows.GetParent() as ScrollContainer;
        var at = previousTab == _mechanicsTab ? scroll?.ScrollVertical ?? 0 : 0;
        _mechanicUpdates.Clear();
        ClearChildren(_mechanicsRows);
        if (_mechanicsTab == MechanicsSetsTab) BuildMechanicSets();
        else
            foreach (var entry in MechanicCatalogue.Known(_campaign).Where(e => MechanicGroupOf(e) == _mechanicsTab))
                BuildMechanicRow(entry);
        Callable.From(() =>
        {
            if (scroll is not null && IsInstanceValid(scroll)) scroll.ScrollVertical = at;
            if (focus is not null && _mechanicsRows.FindChild(focus, true, false) is Control again) again.GrabFocus();
        }).CallDeferred();
        RefreshMechanicsNotice();
        SyncPickerMechanicsRow();
        RefreshPickerWorldFormatSummary();
    }

    private IEnumerable<MechanicEntry> ChangedMechanics(MechanicPlan plan) =>
        MechanicCatalogue.Known(_campaign).Where(e => plan.IsOn(_campaign, e.Id) != MechanicPlan.Baseline(_campaign, e.Id));

    private void BuildMechanicSets()
    {
        var block = new VBoxContainer { Name = "MechanicSets", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        block.AddThemeConstantOverride("separation", 6);
        _mechanicsRows.AddChild(block);
        var name = RowLabel("A setting in one press", 16, MenuChromeTheme.BrassHi);
        MenuChromeTheme.StyleExistingLabel(name, 16, MenuChromeTheme.BrassHi);
        block.AddChild(name);
        var note = RowLabel("A set changes only the mechanics it names; the rest stay as the scenario has them. A set changes the rules, not the map: for another age, pair it with a scenario of that age.",
            12, MenuChromeTheme.PaperFaint);
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        block.AddChild(note);

        var flow = new GridContainer { Columns = 4, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        flow.AddThemeConstantOverride("h_separation", 6);
        flow.AddThemeConstantOverride("v_separation", 6);
        block.AddChild(flow);
        var about = RowLabel("", 13, MenuChromeTheme.Paper);
        about.Name = "MechanicSetAbout";
        about.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        block.AddChild(about);

        var touch = SettingsCatalog.TouchDevice;
        var lit = WindowMechanics.Matching(_campaign);
        void ShowAbout() => about.Text = lit is null
            ? Tr("Your own set") + ". " + Tr("The mechanics do not make up any of these sets: they are your own.")
            : Tr(lit.Description);
        foreach (var preset in MechanicPresets.All)
        {
            var chosen = preset;
            var button = new Button
            {
                Name = "MechanicSet_" + preset.Id,
                Text = Tr(preset.Name),
                CustomMinimumSize = new Vector2(0, touch ? MechanicsTouchRowHeight : 36),
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                TooltipText = Ui.Tip(Tr(preset.Description))
            };
            MenuChromeTheme.StylePlateButton(button, ReferenceEquals(preset, lit), touch ? 14 : 13);
            button.Pressed += () =>
            {
                WindowMechanics.Choose(_campaign, chosen);
                _mechanicsSaved = null;
                ShowMechanicsTab(MechanicsSetsTab, "MechanicSet_" + chosen.Id);
            };
            button.MouseEntered += () => about.Text = Tr(chosen.Description);
            button.MouseExited += ShowAbout;
            flow.AddChild(button);
        }
        ShowAbout();
        BuildMechanicChanges();
    }

    private void BuildMechanicChanges()
    {
        _mechanicsRows.AddChild(MenuChromeTheme.CreateEngravedRule("SettingsRowRule", 2f));

        // What the choice is, in one list: the scenario's own is the zero of this screen.
        var changes = new VBoxContainer { Name = "MechanicChanges", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        changes.AddThemeConstantOverride("separation", 3);
        _mechanicsRows.AddChild(changes);
        var heading = RowLabel("Changed from the scenario", 16, MenuChromeTheme.BrassHi);
        MenuChromeTheme.StyleExistingLabel(heading, 16, MenuChromeTheme.BrassHi);
        changes.AddChild(heading);
        var changed = ChangedMechanics(WindowMechanics).ToList();
        if (changed.Count == 0)
        {
            var none = RowLabel("Nothing is changed: every mechanic is as the scenario has it.", 12, MenuChromeTheme.PaperFaint);
            none.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            changes.AddChild(none);
        }
        foreach (var entry in changed)
            changes.AddChild(RowLabel(Loc.Format(WindowMechanics.IsOn(_campaign, entry.Id) ? "{0}: on" : "{0}: off", entry.Name),
                12, MenuChromeTheme.PaperDim));
        foreach (var problem in WindowMechanics.Problems(_campaign))
        {
            var line = RowLabel(ProblemText(problem), 12, MenuChromeTheme.Warning);
            line.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            changes.AddChild(line);
        }
        _mechanicsRows.AddChild(MenuChromeTheme.CreateEngravedRule("SettingsRowRule", 2f));
    }

    private static string ProblemText(MechanicProblem problem) =>
        Loc.Format("{0} needs {1}, which is off.", ScriptVocabulary.FeatureName(problem.Id), ScriptVocabulary.FeatureName(problem.Needs));

    // Each switch stays in the tree. Re-evaluate the hints of dependent
    // switches without rebuilding their headers, controls or focus chain.
    private readonly List<Action> _mechanicUpdates = new();

    private void BuildMechanicRow(MechanicEntry entry)
    {
        var row = new HBoxContainer { Name = "Mechanic_" + entry.Id };
        row.AddThemeConstantOverride("separation", 14);
        var details = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        details.AddThemeConstantOverride("separation", 2);
        row.AddChild(details);

        var name = RowLabel(entry.Name, 14, MenuChromeTheme.Paper);
        name.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        MenuChromeTheme.StyleExistingLabel(name, 14, MenuChromeTheme.Paper);
        details.AddChild(name);
        if (!string.IsNullOrWhiteSpace(entry.Description))
            AddMechanicsLine(details, entry.Description, MenuChromeTheme.PaperDim);
        var status = AddMechanicsLine(details, "", MenuChromeTheme.BrassHi);
        var warning = AddMechanicsLine(details, "", MenuChromeTheme.Warning);

        var touch = SettingsCatalog.TouchDevice;
        var toggle = new Button
        {
            Name = "MechanicToggle_" + entry.Id,
            CustomMinimumSize = new Vector2(touch ? 156 : 122, touch ? MechanicsTouchRowHeight : 36),
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        toggle.Pressed += () => ToggleMechanic(entry.Id);
        row.AddChild(toggle);
        _mechanicsRows.AddChild(row);

        void Refresh()
        {
            var on = WindowMechanics.IsOn(_campaign, entry.Id);
            toggle.Text = Tr(on ? "On" : "Off");
            toggle.AccessibilityName = name.Text + " · " + toggle.Text;
            MenuChromeTheme.StylePlateButton(toggle, on, touch ? 14 : 13);
            status.Text = MechanicStatus(entry, on);
            status.Visible = status.Text.Length != 0;
            warning.Text = on ? string.Join("\n", entry.Requires.Where(need => !WindowMechanics.IsOn(_campaign, need))
                .Select(need => ProblemText(new MechanicProblem(entry.Id, need)))) : "";
            warning.Visible = warning.Text.Length != 0;
        }
        _mechanicUpdates.Add(Refresh);
        Refresh();
    }

    private static Label AddMechanicsLine(Container parent, string text, Color colour)
    {
        var label = RowLabel(text, 13, colour);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        parent.AddChild(label);
        return label;
    }

    private string MechanicStatus(MechanicEntry entry, bool on)
    {
        var lines = new List<string>(3);
        var key = "feature." + entry.Id + ".off";
        if (!on && Loc.Has(key)) lines.Add(Loc.Get(key));
        if (on != MechanicPlan.Baseline(_campaign, entry.Id))
            lines.Add(Tr(on ? "Changed: the scenario has it off." : "Changed: the scenario has it on."));
        if (entry.AtStart)
            lines.Add(Tr(_mechanicsFromWorkshop ? "Applies when starting a new campaign." :
                "Decides how the world is built: changing it builds the world again with the same seed when you close this window."));
        return string.Join(" ", lines);
    }

    private void ToggleMechanic(string id)
    {
        WindowMechanics.Set(_campaign, id, !WindowMechanics.IsOn(_campaign, id));
        _mechanicsSaved = null;
        foreach (var refresh in _mechanicUpdates) refresh();
        RefreshMechanicsNotice();
        SyncPickerMechanicsRow();
        RefreshPickerWorldFormatSummary();
    }

    private void RefreshMechanicsNotice()
    {
        if (_mechanicsNotice is null || _campaign is null) return;
        var parts = new List<string>();
        var changed = ChangedMechanics(WindowMechanics).Count();
        if (changed > 0) parts.Add(Loc.Format("{0} mechanics changed from the scenario.", changed));
        var problems = WindowMechanics.Problems(_campaign).Select(p => p.Id).Distinct().Count();
        if (problems > 0) parts.Add(Loc.Format("{0} mechanics are on while one they need is off.", problems));
        if (WindowMechanics.NeedsRebuild(_campaign) && !_mechanicsFromWorkshop)
            parts.Add(Tr("The world will be built again with your choice when you close this window."));
        _mechanicsNotice.Text = string.Join(" ", parts);
        _mechanicsNotice.Visible = parts.Count != 0;
        _mechanicsSaveLine.Text = _mechanicsSaved?.Invoke() ?? "";
        _mechanicsSaveLine.Visible = _mechanicsSaveLine.Text.Length > 0;
        _mechanicsSaveLine.AddThemeColorOverride("font_color", _mechanicsSaveFailed ? MenuChromeTheme.Warning : MenuChromeTheme.BrassHi);
        RefreshMechanicsDestinations(problems);
    }

    private void RefreshMechanicsDestinations(int problems)
    {
        _mechanicsSaveMod.Visible = _mechanicsFromWorkshop;
        var scenario = _mechanicsFromWorkshop ? MechanicsScenarioToWrite() : null;
        _mechanicsSaveScenario.Visible = scenario is not null;
        if (!_mechanicsFromWorkshop) return;
        var blockedBy = problems > 0 ? Tr("Some mechanics are on while one they need is off: settle that before saving.") : null;
        _mechanicsSaveMod.Disabled = WindowMechanics.IsEmpty || problems > 0;
        _mechanicsSaveMod.TooltipText = Ui.Tip(blockedBy ??
            Loc.Format("Write the changes made in this window into the mod you edit in the workshop ({0}), so its players start with them.", AuthorPackageName(AuthorRoot)));
        if (scenario is null) return;
        _mechanicsSaveScenario.Disabled = _mechanicsSaveMod.Disabled;
        _mechanicsSaveScenario.Text = Loc.Format("Save to the scenario {0}", scenario.Name);
        _mechanicsSaveScenario.TooltipText = Ui.Tip(blockedBy ??
            Loc.Format("Write the changes made in this window into the scenario {0} in your mod, so it starts with them.", scenario.Name));
    }

    /// <summary>The picker drawer's mechanics row: the ready sets, and the set of the player's own when the choice is none of them.
    /// Returns its caption, for the drawer to give it the same width as the tempo row's.</summary>
    private Label BuildPickerMechanicsRow(VBoxContainer drawer, bool touchBtn)
    {
        var row = new HBoxContainer { Name = "PickerMechanicsRow", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 6);
        drawer.AddChild(row);
        var caption = Title("MECHANICS", 11, MenuChromeTheme.PaperFaint);
        caption.AutowrapMode = TextServer.AutowrapMode.Off;
        caption.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        row.AddChild(caption);
        _pickerMechanicsSelect = new OptionButton
        {
            Name = "PickerMechanicsSelector",
            CustomMinimumSize = new Vector2(touchBtn ? 240 : 220, touchBtn ? PickerTouchRowHeight : 30),
            FitToLongestItem = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        _pickerMechanicsSelect.TooltipText = Ui.Tip(Tr("Choose a ready set of mechanics for the campaign you are about to start."));
        MenuChromeTheme.StyleOptionButton(_pickerMechanicsSelect);
        _pickerMechanicsSelect.ItemSelected += index => OnPickerMechanicsSelected((int)index);
        row.AddChild(_pickerMechanicsSelect);
        var all = ActionButton("All mechanics…", ShowWorldMechanics, touchBtn ? 148 : 138, touchBtn ? PickerTouchRowHeight : 30);
        all.Name = "PickerMechanicsAll";
        all.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        all.TooltipText = Ui.Tip(Tr("See every mechanic of this world and switch them one by one."));
        MenuChromeTheme.StylePlateButton(all, false, touchBtn ? PickerTouchFont : 12);
        row.AddChild(all);
        SyncPickerMechanicsRow();
        return caption;
    }

    private void SyncPickerMechanicsRow()
    {
        if (_pickerMechanicsSelect is null || !IsInstanceValid(_pickerMechanicsSelect) || _campaign is null) return;
        _pickerMechanicsSelect.Clear();
        var lit = _pickerMechanics.Matching(_campaign);
        var selected = -1;
        foreach (var preset in MechanicPresets.All)
        {
            var at = _pickerMechanicsSelect.ItemCount;
            _pickerMechanicsSelect.AddItem(Tr(preset.Name), at);
            _pickerMechanicsSelect.SetItemMetadata(at, preset.Id);
            if (ReferenceEquals(preset, lit)) selected = at;
        }
        if (lit is null)
        {
            selected = _pickerMechanicsSelect.ItemCount;
            _pickerMechanicsSelect.AddItem(Tr("Your own set"), selected);
            _pickerMechanicsSelect.SetItemMetadata(selected, "");
            _pickerMechanicsSelect.SetItemDisabled(selected, true);
        }
        if (selected >= 0) _pickerMechanicsSelect.Selected = selected;
    }

    private async void OnPickerMechanicsSelected(int index)
    {
        if (_pickerMechanicsSelect is null || index < 0 || index >= _pickerMechanicsSelect.ItemCount) return;
        var preset = MechanicPresets.Find(_pickerMechanicsSelect.GetItemMetadata(index).AsString());
        if (preset is null) return;
        _pickerMechanics.Choose(_campaign, preset);
        SyncPickerMechanicsRow();
        RefreshPickerWorldFormatSummary();
        await RebuildPickerWorldForMechanics();
    }

    /// <summary>The mechanics part of the picker's one-line world summary: empty while the scenario's own.</summary>
    private string PickerMechanicsSummary()
    {
        if (_campaign is null || _pickerMechanics.IsEmpty) return "";
        if (_pickerMechanics.Matching(_campaign) is { Features.Count: > 0 } preset) return Tr(preset.Name);
        var changed = ChangedMechanics(_pickerMechanics).Count();
        return changed == 0 ? "" : Loc.Format("{0} mechanics changed", changed);
    }

    /// <summary>
    /// A switch that decides how the world is built cannot be switched in the world the picker shows: build it again,
    /// with the same seed and the choice in it from the start, and keep the country the player was looking at.
    /// </summary>
    private async Task RebuildPickerWorldForMechanics()
    {
        if (_isLoading || !PickerMechanicsNeedRebuild()) return;
        var tag = _pickerNation?.Tag;
        // What the player set for this campaign only survives the new world, as a change of map keeps it.
        var keptSettings = _campaign.Settings is not null ? new Dictionary<string, string>(_campaign.Settings, StringComparer.Ordinal) : null;
        _campaignSeed = _campaign.Seed;
        _campaignSeedChosen = true;
        var rebuilt = _pickerScenarioEntry is null
            ? await RebuildCampaignWithLoading()
            : await RebuildAuthoredScenarioWithLoading(_pickerScenarioEntry);
        if (!rebuilt) return;
        if (keptSettings is not null && _campaign is not null)
        {
            foreach (var pair in keptSettings) _campaign.Settings[pair.Key] = pair.Value;
            ApplyAllSettings();
        }
        _pickerNation = null;
        SetPickerNation((string.IsNullOrEmpty(tag) ? null : _campaign.NationByTag(tag)) ?? _campaign.Player, true);
        RebuildPickerResults();
        RefreshPickerSeedNote();
        SyncPickerMechanicsRow();
        RefreshPickerWorldFormatSummary();
    }

    /// <summary>The scenario the picker holds, when it lies in the mod the workshop edits and so can be written.</summary>
    private ScenarioEntry MechanicsScenarioToWrite() =>
        _pickerScenarioEntry is { } entry && MechanicDefaults.Within(AuthorRoot, entry.ManifestFile) &&
        System.IO.File.Exists(entry.ManifestFile) ? entry : null;

    private void SaveMechanicsToMod() =>
        SaveMechanics(() => MechanicDefaults.SaveToMod(AuthorRoot, WindowMechanics.Choices), AuthorPackageName(AuthorRoot));

    private void SaveMechanicsToScenario()
    {
        if (MechanicsScenarioToWrite() is not { } scenario) return;
        SaveMechanics(() => MechanicDefaults.SaveToScenario(AuthorRoot, scenario.ManifestFile, WindowMechanics.Choices), scenario.Name);
    }

    private void SaveMechanics(Func<string> write, string where)
    {
        var plan = WindowMechanics;
        if (plan.IsEmpty || plan.Problems(_campaign).Count > 0) return;
        try
        {
            var path = write();
            var count = plan.Choices.Count;
            _mechanicsSaveFailed = false;
            _mechanicsSaved = () => Loc.Format("Written to {0}: {1} changes. Its players now start with them.", where, count);
            DiagnosticLogs.Write("simulation", $"MECHANICS_SAVED path={path} count={count}");
        }
        catch (Exception failure)
        {
            // Every failure is said: a file that will not parse, a path, a disk; the game's own messages are translated.
            var reason = failure.Message;
            _mechanicsSaveFailed = true;
            _mechanicsSaved = () => Loc.Format("Not written: {0}", Tr(reason));
            DiagnosticLogs.Write("errors", $"MECHANICS_SAVE_FAILED {failure.GetType().Name}: {reason}");
        }
        RefreshMechanicsNotice();
    }

    /// <summary>
    /// Whether the picker's world can take start switches by being built again: a world built from the base map can,
    /// a world read from a scenario's file has its history already (its start switches go in as ordinary switches).
    /// </summary>
    private bool PickerWorldTakesStartSwitches() =>
        _pickerScenarioEntry is null || string.IsNullOrEmpty(_pickerScenarioEntry.WorldFile);

    private bool PickerMechanicsNeedRebuild() =>
        _campaign is not null && !_campaignInProgress && PickerWorldTakesStartSwitches() && _pickerMechanics.NeedsRebuild(_campaign);

    private bool _mechanicsRebuildAsked;

    /// <summary>
    /// Asked by the picker's begin buttons: true when the world must first be built again with the chosen start
    /// switches (a rebuild the window's close skipped or that failed). The rebuild is started and the campaign does not
    /// begin; the next press begins it. Asked once per press, so a rebuild that cannot take never locks the button.
    /// </summary>
    private bool PickerMechanicsHoldBegin()
    {
        if (_mechanicsRebuildAsked || !PickerMechanicsNeedRebuild())
        {
            _mechanicsRebuildAsked = false;
            return false;
        }
        _mechanicsRebuildAsked = true;
        _ = RebuildPickerWorldForMechanics();
        return true;
    }

    /// <summary>Put the chosen mechanics into the world as its campaign begins, before the first day.</summary>
    private void ApplyPickerMechanics()
    {
        if (_campaign is null) return;
        var changed = _pickerMechanics.Apply(_campaign);
        if (changed > 0)
            DiagnosticLogs.Write("simulation", $"MECHANICS_APPLIED changed={changed} choices={string.Join(",", _pickerMechanics.Choices.Select(p => p.Key + "=" + (p.Value ? "on" : "off")))}");
    }
}
