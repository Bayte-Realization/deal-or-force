using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Guided Sovereign Brass Mod Content Studio: lets modders create, inspect, reload, scaffold, validate,
/// and localize structured mod categories with live validation, ScriptedEffects/Trigger reference,
/// snippet insertion, New Mod wizard, and 1-click switching across Country/Flag/Map/Layout editors.
/// </summary>
public partial class DealOrForceGame
{
    private ModStudioDocument _studioDoc;
    private VBoxContainer _studioFormRows;
    private VBoxContainer _studioValidationRows;
    private CodeEdit _studioJsonPreview;
    private CodeEdit _studioLocPreview;
    private CodeEdit _studioRefCode;
    private CodeEdit _studioScriptDraft;
    private LineEdit _studioCategoryFilter;
    private LineEdit _studioRefFilter;
    private OptionButton _studioSavedSelect;
    private OptionButton _studioSnippetSelect;
    private Button _studioLoadSavedBtn;
    private Button _studioResetFormBtn;
    private TabContainer _studioTabs;
    private Label _studioPathLabel;
    private Label _studioStatusLabel;
    private CheckBox _studioWriteLocToggle;
    private Button _studioSaveBtn;
    private Button _studioSaveReloadBtn;
    private bool _studioSuppressJsonSync;
    private string _studioJsonSnapshot;
    private bool _studioFormNeedsRefresh;
    private int _studioFormGeneration;
    private bool _studioDocumentDirty;
    private string _studioSavedScript;
    private (string Path, string Json, string English, string Russian) _studioSavedDraft;
    private readonly Dictionary<ModStudioCategory, Button> _studioCategoryButtons = new();
    private readonly Dictionary<ModStudioSection, Label> _studioSectionHeaders = new();
    private IReadOnlyList<string> _studioSavedFiles = Array.Empty<string>();

    private static string StudioSectionKey(ModStudioSection section) => section switch
    {
        ModStudioSection.EventsAndDecisions => "studio.sec.events_decisions",
        ModStudioSection.EconomyAndTech => "studio.sec.economy_tech",
        ModStudioSection.MilitaryAndProjects => "studio.sec.military_projects",
        ModStudioSection.PoliticsAndBalance => "studio.sec.politics_balance",
        ModStudioSection.FormableAndWorld => "studio.sec.formable_world",
        _ => "studio.categories_hdr"
    };

    // The selector expands into free space. On a narrow touch canvas its
    // minimum must leave the adjoining actions on the same line.
    private static OptionButton StudioSelector(StringName name, Vector2 desktopSize) => new()
    {
        Name = name, FitToLongestItem = false, ClipText = true,
        TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
        CustomMinimumSize = PlatformProfile.Current.IsTouchPrimary ? new Vector2(112, 40) : desktopSize,
        SizeFlagsHorizontal = SizeFlags.ExpandFill
    };

    // Measure the selected option and wrap long captions inside their column.
    // A hidden preset must not push the Save action outside the safe area.
    private static void FitStudioCaption(Button button)
    {
        if (!PlatformProfile.Current.IsTouchPrimary) return;
        if (button is OptionButton choice) choice.FitToLongestItem = false;
        button.ClipText = false;
        button.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        button.TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming;
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        button.CustomMinimumSize = new Vector2(button.CustomMinimumSize.X, Math.Max(44f, button.CustomMinimumSize.Y));
    }

    private static void FitStudioRows(VBoxContainer rows)
    {
        // Only the inner padding changes. The workshop panel still follows
        // its authored rectangle and the live notch and gesture margins.
        rows.AddThemeConstantOverride("separation", 4);
        if (rows.GetParent() is not MarginContainer margin) return;
        margin.AddThemeConstantOverride("margin_left", 6);
        margin.AddThemeConstantOverride("margin_right", 6);
        margin.AddThemeConstantOverride("margin_top", 4);
        margin.AddThemeConstantOverride("margin_bottom", 4);
    }

    private void OpenModContentStudio(ModStudioCategory initialCategory = ModStudioCategory.Event)
    {
        var touch = PlatformProfile.Current.IsTouchPrimary;
        var rows = AuthorWindow(Loc.Get("studio.window_title"),
            reopen: () => OpenModContentStudio(_studioDoc?.Category ?? initialCategory));
        if (touch)
        {
            TouchScrollController.EnsureInstalled(this);
            FitStudioRows(rows);
        }
        else rows.AddChild(Title(Loc.Get("studio.window_subtitle"), 13, Ui.Colour("text.muted")));

        _studioDoc = ModStudioDocument.CreateFromTemplate(initialCategory);
        _studioJsonSnapshot = null;
        _studioSuppressJsonSync = false;
        _studioCategoryButtons.Clear();
        _studioSectionHeaders.Clear();

        // ---- Top Tool Switcher Strip
        HFlowContainer Toolbar(VBoxContainer parent, StringName name)
        {
            var bar = new HFlowContainer { Name = name };
            bar.AddThemeConstantOverride("h_separation", touch ? 4 : 8);
            bar.AddThemeConstantOverride("v_separation", touch ? 4 : 6);
            parent.AddChild(bar);
            return bar;
        }

        var toolStrip = Toolbar(rows, "ModStudioToolStrip");

        void AddToolSwitch(string nodeName, string labelKey, Action openTarget, bool disabled = false)
        {
            var btn = ActionButton(Loc.Get(touch ? "studio.care." + nodeName : labelKey),
                () => ConfirmAuthorExit(openTarget), 0, touch ? 44f : 32f);
            btn.Name = nodeName;
            btn.Disabled = disabled;
            toolStrip.AddChild(btn);
        }

        string CurrentTag() => (_selectedNation ?? _campaign?.Player)?.Tag ?? "";
        void ReopenSelf() => OpenModContentStudio(_studioDoc?.Category ?? initialCategory);

        var newModBtn = ActionButton(Loc.Get(touch ? "studio.care.new_mod" : "studio.tool.new_mod"), OpenNewModWizard, 0, touch ? 44f : 32f, true);
        newModBtn.Name = "StudioToolNewMod";
        toolStrip.AddChild(newModBtn);

        var reform = ActionButton(Loc.Get("studio.reform.tool"),
            () => ConfirmAuthorExit(OpenOneReform), 0, touch ? 44f : 32f);
        reform.Name = "StudioToolReform";
        toolStrip.AddChild(reform);

        var validateModBtn = ActionButton(Loc.Get(touch ? "studio.care.check_mod" : "studio.tool.validate_mod"), ValidateWholeModInStudio, 0, touch ? 44f : 32f);
        validateModBtn.Name = "StudioToolValidateMod";
        toolStrip.AddChild(validateModBtn);

        AddToolSwitch("StudioToolCountry", "studio.tool.country_editor", () =>
        {
            if (_menuWorkshopExit is not null) _menuWorkshopExit(ScenarioAction.Country, AuthorRoot);
            else OpenCountryEditor(CurrentTag(), ReopenSelf);
        }, _campaign is null && _menuWorkshopExit is null);
        AddToolSwitch("StudioToolFlag", "studio.tool.flag_designer", () => OpenFlagEditor(CurrentTag(), ReopenSelf));
        AddToolSwitch("StudioToolMap", "studio.tool.map_editor", () =>
        {
            if (_menuWorkshopExit is not null) _menuWorkshopExit(ScenarioAction.Map, AuthorRoot);
            else OpenScenarioMapEditor();
        }, _campaign?.ProvinceMap is null && _menuWorkshopExit is null);
        AddToolSwitch("StudioToolLayout", "studio.tool.layout_editor", OpenVisualLayoutEditor);
        AddToolSwitch("StudioToolAppearance", "studio.atlas.title", OpenAppearanceEditor);
        AddToolSwitch("StudioToolRaw", "studio.open_raw_editor", OpenContentEditor);

        var columns = new HBoxContainer { Name = "ModStudioColumns", SizeFlagsVertical = SizeFlags.ExpandFill };
        columns.AddThemeConstantOverride("separation", touch ? 8 : 12);
        rows.AddChild(columns);

        // ---- Column 1: Guided Category Rail + Live Filter + Section Headers
        var catPanel = new PanelContainer
        {
            Name = "ModStudioCategoryColumn",
            CustomMinimumSize = new Vector2(touch ? 200 : 228, 0),
            ClipContents = true
        };
        catPanel.AddThemeStyleboxOverride("panel",
            Ui.ChromeBox("surface.inset", 0.94f, "surface.line_faint", 0.80f, cornerRadius: 4, borderWidth: 1, padX: 10, padY: 10));
        columns.AddChild(catPanel);

        var catWrap = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        catWrap.AddThemeConstantOverride("separation", 6);
        catPanel.AddChild(catWrap);

        catWrap.AddChild(Title(Loc.Get("studio.categories_hdr"), 12, Ui.Colour("text.accent")));
        _studioCategoryFilter = new LineEdit
        {
            Name = "ModStudioCategoryFilter",
            PlaceholderText = Loc.Get("studio.filter_placeholder"),
            ClearButtonEnabled = true,
            CustomMinimumSize = new Vector2(0, touch ? 40f : 30f),
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        Ui.FocusInputIfDesktop(_studioCategoryFilter);
        _studioCategoryFilter.TextChanged += _ => ApplyStudioCategoryFilter();
        catWrap.AddChild(_studioCategoryFilter);

        var catScroll = new ScrollContainer
        {
            Name = "ModStudioCategoryScroll",
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            ClipContents = true
        };
        catWrap.AddChild(catScroll);

        var catPad = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true };
        catPad.AddThemeConstantOverride("margin_right", 14);
        catScroll.AddChild(catPad);

        var catCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        catCol.AddThemeConstantOverride("separation", 5);
        catPad.AddChild(catCol);

        foreach (ModStudioSection section in Enum.GetValues(typeof(ModStudioSection)))
        {
            var secHdr = Title(Loc.Get(StudioSectionKey(section)), 11, Ui.Colour("text.accent"));
            secHdr.Name = "StudioSection_" + section;
            catCol.AddChild(secHdr);
            _studioSectionHeaders[section] = secHdr;

            foreach (var template in ModStudioDocument.AllTemplates.Where(t => t.Section == section))
            {
                var captured = template.Category;
                var btn = ActionButton(Loc.Get(template.TitleKey),
                    () => ConfirmStudioReplacement(() => SelectStudioCategory(captured)), 0, touch ? 44f : 34f);
                btn.Name = "StudioCategory_" + captured;
                btn.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                btn.TooltipText = Ui.Tip(Loc.Get(template.DescriptionKey));
                FitStudioCaption(btn);
                catCol.AddChild(btn);
                _studioCategoryButtons[captured] = btn;
            }
        }

        // ---- Column 2: Saved Selector + Form Editor + Preview / Scripted Reference Tabs
        var centerCol = new VBoxContainer
        {
            Name = "ModStudioCenterColumn",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 1.65f,
            ClipContents = true
        };
        centerCol.AddThemeConstantOverride("separation", touch ? 4 : 6);
        columns.AddChild(centerCol);

        var savedBar = Toolbar(centerCol, "ModStudioSavedBar");
        savedBar.AddChild(Title(Loc.Get("studio.saved_entries_lbl"), 12, Ui.Colour("text.muted")));

        _studioSavedSelect = StudioSelector("ModStudioSavedSelect", new Vector2(210, 30));
        savedBar.AddChild(_studioSavedSelect);

        _studioLoadSavedBtn = ActionButton(Loc.Get("studio.load_saved_btn"),
            () => ConfirmStudioReplacement(LoadSelectedStudioEntry), 0, touch ? 40f : 30f);
        _studioLoadSavedBtn.Name = "ModStudioLoadSaved";
        savedBar.AddChild(_studioLoadSavedBtn);

        var dupBtn = ActionButton(Loc.Get("studio.duplicate_btn"), DuplicateCurrentStudioEntry, 0, touch ? 40f : 30f);
        dupBtn.Name = "ModStudioDuplicate";
        savedBar.AddChild(dupBtn);

        var snippetBar = Toolbar(centerCol, "ModStudioSnippetBar");

        if (!touch) snippetBar.AddChild(Title(Loc.Get("studio.snippet.bar_lbl"), 12, Ui.Colour("text.muted")));
        _studioSnippetSelect = StudioSelector("ModStudioSnippetSelect", new Vector2(220, 30));
        foreach (var snip in ModStudioSnippets.All)
            _studioSnippetSelect.AddItem(Loc.Get(touch ? "studio.care." + snip.Id : snip.TitleKey));
        if (ModStudioSnippets.All.Count > 0) _studioSnippetSelect.Select(0);
        snippetBar.AddChild(_studioSnippetSelect);

        var insertSnipBtn = ActionButton(Loc.Get(touch ? "studio.care.insert" : "studio.snippet.insert_btn"), InsertSelectedStudioSnippet, 0, touch ? 44f : 30f);
        insertSnipBtn.Name = "ModStudioInsertSnippet";
        snippetBar.AddChild(insertSnipBtn);

        _studioResetFormBtn = ActionButton(Loc.Get("studio.care.reset"), ResetStudioRawOverride, 0, touch ? 44f : 30f);
        _studioResetFormBtn.Name = "ModStudioResetForm";
        _studioResetFormBtn.Disabled = true;
        snippetBar.AddChild(_studioResetFormBtn);

        _studioPathLabel = Title("", 12, Ui.Colour("text.accent"));
        _studioPathLabel.Name = "ModStudioTargetPath";
        _studioPathLabel.AddThemeFontOverride("font", PresentationFonts.Tabular());
        _studioPathLabel.AutowrapMode = TextServer.AutowrapMode.Off;
        _studioPathLabel.ClipText = true;
        _studioPathLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        centerCol.AddChild(_studioPathLabel);

        var tabs = new TabContainer { Name = "ModStudioTabs", SizeFlagsVertical = SizeFlags.ExpandFill, ClipContents = true };
        _studioTabs = tabs;
        tabs.TabChanged += page =>
        {
            if (page == 0 && _studioTabs == tabs && _studioFormNeedsRefresh)
                RebuildStudioForm();
        };
        centerCol.AddChild(tabs);

        var formScroll = new ScrollContainer
        {
            Name = "GuidedForm",
            FollowFocus = true,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            ClipContents = true
        };
        tabs.AddChild(formScroll);
        tabs.SetTabTitle(0, Loc.Get("studio.tab_form"));

        var formPad = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true };
        formPad.AddThemeConstantOverride("margin_right", 14);
        formScroll.AddChild(formPad);

        _studioFormRows = new VBoxContainer { Name = "ModStudioFormRows", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _studioFormRows.AddThemeConstantOverride("separation", 8);
        formPad.AddChild(_studioFormRows);

        _studioJsonPreview = new CodeEdit
        {
            Name = "LiveJsonPreview",
            Editable = true,
            GuttersDrawLineNumbers = true,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        _studioJsonPreview.AddThemeFontOverride("font", PresentationFonts.Tabular());
        var editor = _studioJsonPreview;
        editor.TextChanged += () => { if (editor == _studioJsonPreview) OnStudioJsonDraftEdited(); };
        tabs.AddChild(_studioJsonPreview);
        tabs.SetTabTitle(1, Loc.Get("studio.tab_json"));

        _studioLocPreview = new CodeEdit
        {
            Name = "LiveLocPreview",
            Editable = false,
            GuttersDrawLineNumbers = true,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        _studioLocPreview.AddThemeFontOverride("font", PresentationFonts.Tabular());
        tabs.AddChild(_studioLocPreview);
        tabs.SetTabTitle(2, Loc.Get("studio.tab_loc"));

        // 4th Tab: Scripted Reference (live ScriptedEffects.Vocabulary & ScriptedTrigger keys)
        var refTab = new VBoxContainer { Name = "ScriptedReference", SizeFlagsVertical = SizeFlags.ExpandFill };
        refTab.AddThemeConstantOverride("separation", 6);
        tabs.AddChild(refTab);
        tabs.SetTabTitle(3, Loc.Get("studio.tab_reference"));

        _studioRefFilter = new LineEdit
        {
            Name = "ModStudioReferenceFilter",
            PlaceholderText = Loc.Get("studio.ref_filter_placeholder"),
            ClearButtonEnabled = true,
            CustomMinimumSize = new Vector2(0, touch ? 40f : 30f),
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        Ui.FocusInputIfDesktop(_studioRefFilter);
        _studioRefFilter.TextChanged += _ => RefreshStudioScriptedReference();
        refTab.AddChild(_studioRefFilter);

        _studioRefCode = new CodeEdit
        {
            Name = "ModStudioReferenceCode",
            Editable = false,
            GuttersDrawLineNumbers = true,
            WrapMode = TextEdit.LineWrappingMode.Boundary,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        _studioRefCode.AddThemeFontOverride("font", PresentationFonts.Tabular());
        refTab.AddChild(_studioRefCode);

        // 5th Tab: Script Draft (GDScript/Luau scratchpad + Save scripts/mod_main.gd)
        var scriptTab = new VBoxContainer { Name = "ScriptDraft", SizeFlagsVertical = SizeFlags.ExpandFill };
        scriptTab.AddThemeConstantOverride("separation", 6);
        tabs.AddChild(scriptTab);
        tabs.SetTabTitle(4, Loc.Get("studio.tab_script"));

        var scriptBtnBar = new HBoxContainer { Name = "ModStudioScriptBar" };
        scriptBtnBar.AddThemeConstantOverride("separation", 8);
        scriptTab.AddChild(scriptBtnBar);

        var saveScriptBtn = ActionButton(Loc.Get("studio.snippet.save_script_btn"), SaveStudioScriptDraft, 0, touch ? 40f : 32f);
        saveScriptBtn.Name = "ModStudioSaveScript";
        FitStudioCaption(saveScriptBtn);
        scriptBtnBar.AddChild(saveScriptBtn);

        _studioScriptDraft = new CodeEdit
        {
            Name = "ModStudioScriptDraft",
            Editable = true,
            GuttersDrawLineNumbers = true,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        _studioScriptDraft.AddThemeFontOverride("font", PresentationFonts.Tabular());
        scriptTab.AddChild(_studioScriptDraft);
        LoadStudioScriptDraft();
        _studioSavedScript = _studioScriptDraft.Text;
        var script = _studioScriptDraft;
        script.TextChanged += () => { if (script == _studioScriptDraft) UpdateStudioDirtyState(); };

        BuildStudioInspector(columns);
        _studioStatusLabel = Title("", 12, Ui.Colour("text.caption"));
        _studioStatusLabel.Name = "ModStudioStatus";
        _studioStatusLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        rows.AddChild(_studioStatusLabel);

        RefreshStudioScriptedReference();
        SelectStudioCategory(initialCategory);
    }

    private void BuildStudioInspector(HBoxContainer columns)
    {
        var touch = PlatformProfile.Current.IsTouchPrimary;
        var rightPanel = new PanelContainer
        {
            Name = "ModStudioInspectorColumn",
            CustomMinimumSize = new Vector2(touch ? 230 : 265, 0),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 0.85f,
            ClipContents = true
        };
        rightPanel.AddThemeStyleboxOverride("panel",
            Ui.ChromeBox("surface.inset", 0.94f, "text.accent", 0.65f, cornerRadius: 4, borderWidth: 1, padX: 10, padY: 10, leftBorderWidth: 3));
        columns.AddChild(rightPanel);

        var rightCol = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill, ClipContents = true };
        rightCol.AddThemeConstantOverride("separation", touch ? 6 : 8);
        rightPanel.AddChild(rightCol);

        rightCol.AddChild(Title(Loc.Get("studio.validation_hdr"), 13, Ui.Colour("text.accent")));

        var valScroll = new ScrollContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            ClipContents = true
        };
        rightCol.AddChild(valScroll);

        var valPad = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true };
        valPad.AddThemeConstantOverride("margin_right", 14);
        valScroll.AddChild(valPad);

        _studioValidationRows = new VBoxContainer { Name = "ModStudioValidationRows", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _studioValidationRows.AddThemeConstantOverride("separation", 6);
        valPad.AddChild(_studioValidationRows);

        _studioWriteLocToggle = new CheckBox
        {
            Name = "ModStudioWriteLocStubs",
            Text = Loc.Get("studio.generate_loc_stubs"),
            ButtonPressed = true
        };
        _studioWriteLocToggle.Toggled += _ => RefreshStudioValidationAndPreview();
        FitStudioCaption(_studioWriteLocToggle);
        rightCol.AddChild(_studioWriteLocToggle);

        Button AddAction(StringName name, Button button)
        {
            button.Name = name;
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            FitStudioCaption(button);
            rightCol.AddChild(button);
            return button;
        }
        AddAction("ModStudioValidate", ActionButton(Loc.Get("Validate"), () => RefreshStudioValidationAndPreview(), 0, touch ? 42f : 34f));
        _studioSaveBtn = AddAction("ModStudioSave", ActionButton(Loc.Get("studio.save_to_mod"), SaveStudioDocument, 0, touch ? 44f : 36f));
        _studioSaveReloadBtn = AddAction("ModStudioSaveAndReload", ActionButton(Loc.Get("studio.save_and_reload"), SaveAndReloadStudioCatalogs, 0, touch ? 46f : 38f, true));
        AddAction("ModStudioOpenFolder", ActionButton(Loc.Get("Open mod folder"),
            () => { ContentWorkbench.EnsureMod(AuthorRoot); OS.ShellOpen(AuthorRoot); }, 0, touch ? 42f : 32f));
    }

    private void ApplyStudioCategoryFilter()
    {
        var query = (_studioCategoryFilter?.Text ?? "").Trim();
        var visibleBySection = new Dictionary<ModStudioSection, int>();
        foreach (var tpl in ModStudioDocument.AllTemplates)
        {
            var title = Loc.Get(tpl.TitleKey);
            var matches = string.IsNullOrEmpty(query) ||
                          title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                          tpl.Category.ToString().Contains(query, StringComparison.OrdinalIgnoreCase) ||
                          tpl.Folder.Contains(query, StringComparison.OrdinalIgnoreCase);
            if (_studioCategoryButtons.TryGetValue(tpl.Category, out var btn))
                btn.Visible = matches;
            if (matches)
                visibleBySection[tpl.Section] = visibleBySection.GetValueOrDefault(tpl.Section) + 1;
        }
        foreach (var (section, hdr) in _studioSectionHeaders)
            hdr.Visible = visibleBySection.GetValueOrDefault(section) > 0;
    }

    private void UpdateStudioDirtyState() =>
        _authorDirty = _studioDocumentDirty || _studioScriptDraft.Text != _studioSavedScript;

    private void SetStudioDocumentDirty(bool dirty)
    {
        _studioDocumentDirty = dirty;
        UpdateStudioDirtyState();
    }

    private void ConfirmStudioReplacement(Action replace)
    {
        // Switching the template replaces the document, but keeps the script tab.
        if (!_studioDocumentDirty) { replace(); return; }
        ConfirmAuthorExit(() =>
        {
            replace();
            UpdateStudioDirtyState();
        });
    }

    private void SelectStudioCategory(ModStudioCategory category)
    {
        _studioDoc = ModStudioDocument.CreateFromTemplate(category);
        foreach (var (cat, btn) in _studioCategoryButtons)
            StyleButton(btn, cat == category);
        RefreshSavedEntriesDropdown();
        RebuildStudioForm();
        RefreshStudioValidationAndPreview(rememberClean: true);
    }

    private void RefreshSavedEntriesDropdown()
    {
        if (_studioSavedSelect is null || _studioDoc is null) return;
        _studioSavedSelect.Clear();
        _studioSavedFiles = ModStudioDocument.ListSavedEntries(AuthorRoot, _studioDoc.Category);
        if (_studioSavedFiles.Count == 0)
        {
            _studioSavedSelect.AddItem(Loc.Get("studio.no_saved_entries"));
            _studioSavedSelect.Disabled = true;
            if (_studioLoadSavedBtn is not null) _studioLoadSavedBtn.Disabled = true;
            return;
        }
        _studioSavedSelect.Disabled = false;
        if (_studioLoadSavedBtn is not null) _studioLoadSavedBtn.Disabled = false;
        foreach (var file in _studioSavedFiles)
            _studioSavedSelect.AddItem(file);
        var target = _studioDoc.SuggestedRelativePath();
        var match = _studioSavedFiles.ToList().FindIndex(file => target.EndsWith("/" + file, StringComparison.Ordinal));
        _studioSavedSelect.Select(Math.Max(0, match));
    }

    private void LoadSelectedStudioEntry()
    {
        if (_studioDoc is null || _studioSavedSelect is null || _studioSavedFiles.Count == 0) return;
        var idx = _studioSavedSelect.Selected;
        if (idx < 0 || idx >= _studioSavedFiles.Count) return;
        var file = _studioSavedFiles[idx];
        if (!ModStudioDocument.TryLoadFromMod(AuthorRoot, _studioDoc.Category, file, out var loaded, out var error))
        {
            _studioStatusLabel.Text = error;
            return;
        }
        _studioDoc = loaded;
        RebuildStudioForm();
        RefreshStudioValidationAndPreview(rememberClean: true);
        _studioStatusLabel.Text = Loc.Format("studio.loaded_fmt", file);
    }

    private void DuplicateCurrentStudioEntry()
    {
        if (_studioDoc is null) return;
        var baseId = _studioDoc.GetField("id").Trim();
        var nextId = baseId.EndsWith("_copy", StringComparison.Ordinal) ? baseId + "_2" : baseId + "_copy";
        _studioDoc = _studioDoc.DuplicateAs(nextId);
        RebuildStudioForm();
        RefreshStudioValidationAndPreview();
        _studioStatusLabel.Text = Loc.Format("studio.duplicated_fmt", _studioDoc.GetField("id"));
    }

    private void RebuildStudioForm()
    {
        if (_studioFormRows is null || _studioDoc is null) return;
        _studioFormNeedsRefresh = false;
        var generation = ++_studioFormGeneration;
        foreach (var child in _studioFormRows.GetChildren()) child.QueueFree();
        if (_studioDoc.HasInvalidRaw)
        {
            var hint = Title(Loc.Get("studio.care.invalid_raw"), 13, Ui.Colour("state.warning"));
            hint.Name = "ModStudioRawIssue";
            hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _studioFormRows.AddChild(hint);
            var back = ActionButton(Loc.Get("studio.tab_json"), () => _studioTabs.CurrentTab = 1, 0,
                PlatformProfile.Current.IsTouchPrimary ? 44f : 34f);
            back.Name = "ModStudioEditJson";
            _studioFormRows.AddChild(back);
            return;
        }

        void Change(string key, string value)
        {
            // Controls from the old form survive until the end of the frame.
            if (generation != _studioFormGeneration || _studioDoc.GetField(key) == value) return;
            _studioDoc.SetField(key, value);
            RefreshStudioValidationAndPreview();
        }

        var tpl = _studioDoc.Template;
        var head = Title(Loc.Get(tpl.TitleKey), 16, Ui.Colour("text.bright"));
        _studioFormRows.AddChild(head);
        var desc = Title(Loc.Get(tpl.DescriptionKey), 12, Ui.Colour("text.body_soft"));
        desc.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _studioFormRows.AddChild(desc);

        var presets = ModStudioDocument.GetPresets(_studioDoc.Category);
        if (presets.Count > 0)
        {
            var presetCard = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true };
            presetCard.AddThemeStyleboxOverride("panel",
                Ui.ChromeBox("surface.panel", 0.55f, "text.accent", 0.45f, cornerRadius: 3, borderWidth: 1, padX: 8, padY: 6));
            var presetRow = new HFlowContainer { Name = "ModStudioPresetBar" };
            presetRow.AddThemeConstantOverride("h_separation", 8);
            presetRow.AddThemeConstantOverride("v_separation", 4);
            presetCard.AddChild(presetRow);

            presetRow.AddChild(Title(Loc.Get("studio.presets_lbl"), 12, Ui.Colour("text.accent")));
            var presetOpt = new OptionButton
            {
                Name = "ModStudioPresetSelect",
                CustomMinimumSize = new Vector2(210, PlatformProfile.Current.IsTouchPrimary ? 38f : 30f),
                SizeFlagsHorizontal = SizeFlags.ExpandFill
            };
            FitStudioCaption(presetOpt);
            presetOpt.AddItem(Loc.Get("studio.preset.none"));
            foreach (var p in presets) presetOpt.AddItem(Loc.Get(p.TitleKey));
            presetOpt.ItemSelected += idx =>
            {
                var pIdx = (int)idx - 1;
                if (generation != _studioFormGeneration || pIdx < 0 || pIdx >= presets.Count) return;
                if (_studioDoc.ApplyPreset(presets[pIdx].Id))
                {
                    RebuildStudioForm();
                    RefreshStudioValidationAndPreview();
                }
            };
            presetRow.AddChild(presetOpt);
            _studioFormRows.AddChild(presetCard);
        }

        foreach (var field in tpl.Fields)
        {
            var capturedKey = field.Key;
            var card = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true };
            card.AddThemeStyleboxOverride("panel",
                Ui.ChromeBox("surface.panel", 0.55f, "surface.line_faint", 0.55f, cornerRadius: 3, borderWidth: 1, padX: 8, padY: 6));
            _studioFormRows.AddChild(card);

            var box = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            box.AddThemeConstantOverride("separation", 4);
            card.AddChild(box);

            var lblText = Loc.Get(field.LabelKey) + (field.Required ? " *" : "");
            var lbl = Title(lblText, 12, Ui.Colour("text.bright"));
            lbl.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            box.AddChild(lbl);

            switch (field.Kind)
            {
                case ModStudioFieldKind.Bool:
                {
                    var cb = new CheckBox
                    {
                        Name = "StudioField_" + field.Key,
                        Text = Loc.Get(field.LabelKey),
                        ButtonPressed = bool.TryParse(_studioDoc.GetField(field.Key), out var b) && b
                    };
                    FitStudioCaption(cb);
                    cb.Toggled += on => Change(capturedKey, on ? "true" : "false");
                    box.AddChild(cb);
                    break;
                }
                case ModStudioFieldKind.Choice when field.Choices is { Length: > 0 }:
                {
                    var opt = new OptionButton
                    {
                        Name = "StudioField_" + field.Key,
                        CustomMinimumSize = new Vector2(0, PlatformProfile.Current.IsTouchPrimary ? 40f : 32f),
                        SizeFlagsHorizontal = SizeFlags.ExpandFill
                    };
                    FitStudioCaption(opt);
                    var cur = _studioDoc.GetField(field.Key);
                    var selectedIdx = -1;
                    for (var i = 0; i < field.Choices.Length; i++)
                    {
                        opt.AddItem(field.Choices[i]);
                        if (string.Equals(field.Choices[i], cur, StringComparison.OrdinalIgnoreCase)) selectedIdx = i;
                    }
                    if (selectedIdx < 0 && !string.IsNullOrWhiteSpace(cur))
                    {
                        // Keep a custom value visible until the author replaces it.
                        // Selecting the first built-in entry would misstate the draft.
                        selectedIdx = field.Choices.Length;
                        opt.AddItem(cur);
                    }
                    opt.Select(selectedIdx);
                    opt.ItemSelected += idx =>
                    {
                        if (idx >= 0 && idx < field.Choices.Length)
                        {
                            Change(capturedKey, field.Choices[(int)idx]);
                        }
                    };
                    box.AddChild(opt);
                    break;
                }
                case ModStudioFieldKind.Number or ModStudioFieldKind.Float:
                {
                    var spin = new SpinBox
                    {
                        Name = "StudioField_" + field.Key,
                        MinValue = field.Min,
                        MaxValue = field.Max,
                        Step = field.Kind == ModStudioFieldKind.Number ? 1.0 : 0.000001,
                        CustomArrowStep = field.Kind == ModStudioFieldKind.Number ? 1.0 : 0.005,
                        AllowGreater = true,
                        AllowLesser = true,
                        CustomMinimumSize = new Vector2(0, PlatformProfile.Current.IsTouchPrimary ? 40f : 32f),
                        SizeFlagsHorizontal = SizeFlags.ExpandFill,
                        Value = double.TryParse(_studioDoc.GetField(field.Key), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0.0
                    };
                    spin.GetLineEdit()?.AddThemeFontOverride("font", PresentationFonts.Tabular());
                    spin.ValueChanged += val =>
                    {
                        Change(capturedKey, field.Kind == ModStudioFieldKind.Number
                            ? ((int)Math.Round(val)).ToString(CultureInfo.InvariantCulture)
                            : ((float)val).ToString("R", CultureInfo.InvariantCulture));
                    };
                    box.AddChild(spin);
                    break;
                }
                default:
                {
                    var edit = new LineEdit
                    {
                        Name = "StudioField_" + field.Key,
                        Text = _studioDoc.GetField(field.Key),
                        CustomMinimumSize = new Vector2(0, PlatformProfile.Current.IsTouchPrimary ? 40f : 32f),
                        SizeFlagsHorizontal = SizeFlags.ExpandFill
                    };
                    Ui.FocusInputIfDesktop(edit);
                    edit.TextChanged += txt => Change(capturedKey, txt);
                    box.AddChild(edit);
                    break;
                }
            }

            if (!string.IsNullOrEmpty(field.HelpKey))
            {
                var help = Title(Loc.Get(field.HelpKey), 11, Ui.Colour("text.caption"));
                help.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                box.AddChild(help);
            }
        }
    }

    private void RefreshStudioScriptedReference()
    {
        if (_studioRefCode is null) return;
        var filter = (_studioRefFilter?.Text ?? "").Trim();
        static bool Match(string text, string f) =>
            string.IsNullOrEmpty(f) || text.Contains(f, StringComparison.OrdinalIgnoreCase);

        var sb = new StringBuilder(2048);
        sb.AppendLine("=== SCRIPTED EFFECTS (ScriptedEffects.Vocabulary) ===");
        sb.AppendLine("Suffixes: (none)=add, _percent=*(1+v), _mult=*v, _set=assign");
        foreach (var (key, help) in ScriptedEffects.Vocabulary)
        {
            if (Match(key, filter) || Match(help, filter))
                sb.AppendLine($"  {key,-28}  {help}");
        }

        sb.AppendLine();
        sb.AppendLine("=== SCRIPTED TRIGGER DIRECTIVES & KEYS ===");
        var directives = new[]
        {
            "min_<key> / max_<key>   Numeric inclusive lower / upper threshold",
            "at_war (bool)           True when country is currently in any war",
            "is_movement (bool)      True for stateless movement / non-state actors",
            "tags / not_tags         Array of country ISO tags to allow / block",
            "continent               Continent name match",
            "capital_in_region       Capital belongs to named ScenarioState",
            "has_government          Government id from common/governments",
            "has_ideology            Ideology id from common/ideologies",
            "has_law                 Active law id from common/laws",
            "has_feature             Enabled feature flag id",
            "has_grand_project       Active or completed Grand Project id",
            "has_completed_grand_project  Completed Grand Project id",
            "has_modifier / has_tech / year"
        };
        foreach (var d in directives)
            if (Match(d, filter)) sb.AppendLine("  " + d);

        var readable = ScriptedValues.AllReadableKeys().OrderBy(k => k, StringComparer.Ordinal).Where(k => Match(k, filter)).ToArray();
        if (readable.Length > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Readable trigger scalar keys:");
            sb.AppendLine("  " + string.Join(", ", readable));
        }

        var libEffects = ScriptLibrary.EffectNames.OrderBy(k => k, StringComparer.Ordinal).Where(k => Match(k, filter)).ToArray();
        var libTriggers = ScriptLibrary.TriggerNames.OrderBy(k => k, StringComparer.Ordinal).Where(k => Match(k, filter)).ToArray();
        if (libEffects.Length > 0 || libTriggers.Length > 0)
        {
            sb.AppendLine();
            sb.AppendLine("=== SCRIPT LIBRARY MACROS (common/scripted_*) ===");
            if (libEffects.Length > 0) sb.AppendLine("  Effects:  " + string.Join(", ", libEffects));
            if (libTriggers.Length > 0) sb.AppendLine("  Triggers: " + string.Join(", ", libTriggers));
        }

        _studioRefCode.Text = sb.ToString();
    }

    private void RefreshStudioValidationAndPreview(bool rememberClean = false)
    {
        if (_studioDoc is null || _studioValidationRows is null) return;

        var report = _studioDoc.Validate(_studioWriteLocToggle?.ButtonPressed ?? true);
        _studioPathLabel.Text = Loc.Format("studio.target_path_fmt", report.SuggestedPath);

        if (!_studioSuppressJsonSync && _studioJsonPreview is not null)
        {
            _studioSuppressJsonSync = true;
            try
            {
                var rendered = _studioDoc.RenderJson();
                if (!string.Equals(_studioJsonPreview.Text, rendered, StringComparison.Ordinal))
                    _studioJsonPreview.Text = rendered;
                _studioJsonSnapshot = _studioJsonPreview.Text;
            }
            finally { _studioSuppressJsonSync = false; }
        }
        if (_studioResetFormBtn is not null)
            _studioResetFormBtn.Disabled = !_studioDoc.HasRawOverride;

        _studioDoc.RenderLocalizationStubs(out var enStub, out var ruStub);
        _studioLocPreview.Text = "// EN\n" + enStub + "\n// RU\n" + ruStub;
        var current = (report.SuggestedPath, _studioJsonSnapshot, enStub, ruStub);
        if (rememberClean) _studioSavedDraft = current;
        SetStudioDocumentDirty(!rememberClean && (!report.Valid || current != _studioSavedDraft));

        foreach (var child in _studioValidationRows.GetChildren()) child.QueueFree();

        var badge = new PanelContainer { ClipContents = true };
        var badgeTok = report.Valid ? "state.positive" : "state.negative";
        badge.AddThemeStyleboxOverride("panel",
            Ui.ChromeBox(badgeTok, 0.18f, badgeTok, 0.85f, cornerRadius: 3, borderWidth: 1, padX: 8, padY: 6, leftBorderWidth: 3));
        var badgeLbl = Title(Loc.Get(report.Valid ? "studio.status_valid" : "studio.status_invalid"), 13, Ui.Colour(badgeTok));
        badgeLbl.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        badge.AddChild(badgeLbl);
        _studioValidationRows.AddChild(badge);

        foreach (var issue in report.Issues.OrderByDescending(i => i.IsError))
        {
            var message = issue.FieldKey == "JSON" && _studioDoc.RawErrorLine is long line
                ? Loc.Format("studio.care.bad_line_fmt", line) : Loc.Get(issue.Message);
            var row = Title($"• [{issue.FieldKey}] {message}", 11,
                Ui.Colour(issue.IsError ? "state.negative" : "state.warning"));
            if (issue.FieldKey == "JSON") row.TooltipText = issue.Message;
            row.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _studioValidationRows.AddChild(row);
        }

        if (!string.IsNullOrWhiteSpace(report.EngineValidationMessage))
        {
            var engLbl = Title(Loc.Get(report.EngineValidationMessage), 11, Ui.Colour("text.body_soft"));
            engLbl.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _studioValidationRows.AddChild(engLbl);
        }

        var canSave = report.Valid;
        if (_studioSaveBtn is not null) _studioSaveBtn.Disabled = !canSave;
        if (_studioSaveReloadBtn is not null) _studioSaveReloadBtn.Disabled = !canSave;
    }

    private void OnStudioJsonDraftEdited()
    {
        if (_studioSuppressJsonSync || _studioDoc is null || _studioJsonPreview is null) return;
        // TextChanged can be delivered after a programmatic refresh. A matching
        // snapshot is a preview, not a second edit or a new raw override.
        var text = _studioJsonPreview.Text;
        if (text == _studioJsonSnapshot) return;
        _studioJsonSnapshot = text;
        _studioSuppressJsonSync = true;
        try
        {
            _studioDoc.LoadRawOverride(text);
            _studioFormNeedsRefresh = true;
            RefreshStudioValidationAndPreview();
        }
        finally { _studioSuppressJsonSync = false; }
    }

    private void ResetStudioRawOverride()
    {
        if (_studioDoc is null) return;
        _studioDoc.ClearRawOverride();
        RebuildStudioForm();
        RefreshStudioValidationAndPreview();
    }

    private void InsertSelectedStudioSnippet()
    {
        if (_studioSnippetSelect is null || ModStudioSnippets.All.Count == 0) return;
        var idx = _studioSnippetSelect.Selected;
        if (idx < 0 || idx >= ModStudioSnippets.All.Count) idx = 0;
        var snip = ModStudioSnippets.All[idx];

        if (snip.Target is ModSnippetTarget.GdScript or ModSnippetTarget.Luau)
        {
            if (_studioTabs is not null) _studioTabs.CurrentTab = 4;
            if (_studioScriptDraft is not null)
            {
                var cur = _studioScriptDraft.Text ?? "";
                if (cur.Length > 0 && !cur.EndsWith('\n')) cur += "\n";
                _studioScriptDraft.Text = cur + "\n" + snip.Code.TrimEnd() + "\n";
                UpdateStudioDirtyState();
            }
            if (_studioStatusLabel is not null)
                _studioStatusLabel.Text = Loc.Format("studio.snippet.inserted_fmt", Loc.Get(snip.TitleKey));
            PlayStrategicCue("ui_select");
            return;
        }

        if (_studioDoc is null) return;
        if (_studioTabs is not null) _studioTabs.CurrentTab = 1;
        if (!_studioDoc.TryInsertSnippet(snip, out var error))
        {
            _studioStatusLabel.Text = Loc.Get(error);
            return;
        }
        _studioFormNeedsRefresh = true;
        RefreshStudioValidationAndPreview();
        if (_studioStatusLabel is not null)
            _studioStatusLabel.Text = Loc.Format("studio.snippet.inserted_fmt", Loc.Get(snip.TitleKey));
        PlayStrategicCue("ui_select");
    }

    private void LoadStudioScriptDraft()
    {
        if (_studioScriptDraft is null) return;
        try
        {
            var path = Path.Combine(AuthorRoot, "scripts", "mod_main.gd");
            if (File.Exists(path))
            {
                _studioScriptDraft.Text = File.ReadAllText(path);
                return;
            }
        }
        catch { }

        _studioScriptDraft.Text =
            "extends RefCounted\n\n" +
            "func on_load(api) -> void:\n" +
            "\tapi.log(\"Custom GDScript mod loaded; map=\" + api.get_map_id())\n\n" +
            "func on_campaign_created(api) -> void:\n" +
            "\tvar tags: PackedStringArray = api.get_all_tags()\n" +
            "\tapi.log(\"Active nations: \" + str(tags.size()))\n\n" +
            "func on_day_advanced(api) -> void:\n" +
            "\tpass\n";
    }

    private void SaveStudioScriptDraft()
    {
        if (_studioScriptDraft is null) return;
        try
        {
            ContentWorkbench.EnsureMod(AuthorRoot);
            var target = ScenarioLibrary.SafePath(AuthorRoot, "scripts/mod_main.gd");
            ContentWorkbench.RejectLinks(target);
            var dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            var body = (_studioScriptDraft.Text ?? "").Replace("\r\n", "\n", StringComparison.Ordinal);
            if (!body.EndsWith('\n')) body += "\n";
            File.WriteAllText(target, body, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            _studioSavedScript = _studioScriptDraft.Text;
            UpdateStudioDirtyState();
            if (_studioStatusLabel is not null)
                _studioStatusLabel.Text = Loc.Format("studio.snippet.saved_script_fmt", target);
            PlayStrategicCue("ui_select");
        }
        catch (Exception ex)
        {
            if (_studioStatusLabel is not null) _studioStatusLabel.Text = ex.Message;
        }
    }

    private void ValidateWholeModInStudio()
    {
        if (_studioValidationRows is null) return;
        var tags = _campaign?.Nations.Select(n => n.Tag).Where(t => !string.IsNullOrWhiteSpace(t)).ToArray();
        var report = ModValidator.ValidateMod(AuthorRoot, tags);

        foreach (var child in _studioValidationRows.GetChildren()) child.QueueFree();

        var errCount = report.ErrorCount;
        var warnCount = report.WarningCount;
        var badgeTok = report.IsValid ? (warnCount == 0 ? "state.positive" : "state.warning") : "state.negative";
        var summaryKey = report.IsValid ? "studio.mod_val_pass_fmt" : "studio.mod_val_fail_fmt";
        var summaryText = Loc.Format(summaryKey, errCount, warnCount);

        var badge = new PanelContainer { ClipContents = true };
        badge.AddThemeStyleboxOverride("panel",
            Ui.ChromeBox(badgeTok, 0.18f, badgeTok, 0.85f, cornerRadius: 3, borderWidth: 1, padX: 8, padY: 6, leftBorderWidth: 3));
        var badgeLbl = Title(summaryText, 13, Ui.Colour(badgeTok));
        badgeLbl.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        badge.AddChild(badgeLbl);
        _studioValidationRows.AddChild(badge);

        foreach (var diag in report.Diagnostics.Take(40))
        {
            var colTok = diag.Severity == ModDiagnosticSeverity.Error ? "state.negative"
                : diag.Severity == ModDiagnosticSeverity.Warning ? "state.warning" : "text.body_soft";
            var locPart = string.IsNullOrWhiteSpace(diag.Path) ? diag.File : $"{diag.File} ({diag.Path})";
            var msgLbl = Title($"• [{diag.Code}] {locPart}: {diag.Message}", 11, Ui.Colour(colTok));
            msgLbl.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _studioValidationRows.AddChild(msgLbl);

            if (!string.IsNullOrWhiteSpace(diag.SuggestedFix))
            {
                var fixLbl = Title($"   -> {diag.SuggestedFix}", 10, Ui.Colour("text.body_soft"));
                fixLbl.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                _studioValidationRows.AddChild(fixLbl);
            }
        }

        if (_studioStatusLabel is not null) _studioStatusLabel.Text = summaryText;
        PlayStrategicCue(report.IsValid ? "ui_select" : "ui_error");
    }

    private void OpenNewModWizard()
    {
        if (!IsInstanceValid(_authorCanvas)) return;
        var touch = PlatformProfile.Current.IsTouchPrimary;
        var dialog = new Window
        {
            Name = "ModStudioNewModWizard",
            Title = Loc.Get("studio.wizard.title"),
            Size = new Vector2I(560, 480),
            MinSize = new Vector2I(460, 420),
            Exclusive = true,
            Theme = ScenarioEditorTheme.Create()
        };
        _authorCanvas.AddChild(dialog);

        var surface = new Panel();
        dialog.AddChild(surface);
        surface.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        surface.AddThemeStyleboxOverride("panel", ScenarioEditorTheme.Surface("shell.background", "shell.border", 0));
        surface.MouseFilter = Control.MouseFilterEnum.Ignore;

        var rows = new VBoxContainer
        {
            OffsetLeft = 18, OffsetTop = 14, AnchorRight = 1, AnchorBottom = 1,
            OffsetRight = -18, OffsetBottom = -14
        };
        rows.AddThemeConstantOverride("separation", 8);
        dialog.AddChild(rows);

        var sub = Title(Loc.Get("studio.wizard.subtitle"), 12, Ui.Colour("text.muted"));
        sub.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        rows.AddChild(sub);

        rows.AddChild(Title(Loc.Get("studio.wizard.id_lbl"), 12, Ui.Colour("text.caption")));
        var idEdit = new LineEdit { Name = "WizardModId", PlaceholderText = "my_custom_mod", MaxLength = 64 };
        Ui.FocusInputIfDesktop(idEdit);
        rows.AddChild(idEdit);

        rows.AddChild(Title(Loc.Get("studio.wizard.name_lbl"), 12, Ui.Colour("text.caption")));
        var nameEdit = new LineEdit { Name = "WizardModName", PlaceholderText = "My Custom Mod", MaxLength = 120 };
        rows.AddChild(nameEdit);

        rows.AddChild(Title(Loc.Get("studio.wizard.author_lbl"), 12, Ui.Colour("text.caption")));
        var authorEdit = new LineEdit { Name = "WizardModAuthor", Text = "Deal or Force Modder", MaxLength = 80 };
        rows.AddChild(authorEdit);

        rows.AddChild(Title(Loc.Get("studio.wizard.kind_lbl"), 12, Ui.Colour("text.caption")));
        var kinds = new (ModScaffoldKind Kind, string Key, ModStudioCategory LandingCategory)[]
        {
            (ModScaffoldKind.Data, "studio.wizard.kind_data", ModStudioCategory.Decision),
            (ModScaffoldKind.MapPack, "studio.wizard.kind_map", ModStudioCategory.MapPack),
            (ModScaffoldKind.Scenario, "studio.wizard.kind_scenario", ModStudioCategory.Decision),
            (ModScaffoldKind.Formable, "studio.wizard.kind_formable", ModStudioCategory.FormableNation),
            (ModScaffoldKind.GdScript, "studio.wizard.kind_gdscript", ModStudioCategory.Event),
            (ModScaffoldKind.CSharp, "studio.wizard.kind_csharp", ModStudioCategory.Event),
            (ModScaffoldKind.RustWorker, "studio.wizard.kind_rust", ModStudioCategory.Event)
        };
        var kindSelect = new OptionButton { Name = "WizardModKind", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        foreach (var item in kinds) kindSelect.AddItem(Loc.Get(item.Key));
        kindSelect.Select(0);
        rows.AddChild(kindSelect);

        var errorLbl = Title("", 12, Ui.Colour("state.negative"));
        errorLbl.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        rows.AddChild(errorLbl);

        var btnRow = new HBoxContainer();
        btnRow.AddThemeConstantOverride("separation", 10);
        rows.AddChild(btnRow);

        var createBtn = ActionButton(Loc.Get("studio.wizard.create_btn"), () =>
        {
            try
            {
                var idx = kindSelect.Selected;
                if (idx < 0 || idx >= kinds.Length) idx = 0;
                var chosen = kinds[idx];
                var res = ModStudioScaffolder.Scaffold(new ModScaffoldRequest(
                    AuthorModsRoot, idEdit.Text, nameEdit.Text, authorEdit.Text, chosen.Kind));

                _authorSelectedRoot = res.ModRoot;
                _authorDirty = false;
                _modLoader?.Discover();
                MapCatalog.SetModRoots((_modLoader?.Packages.Select(p => p.PhysicalRoot) ?? Array.Empty<string>())
                    .Concat(new[] { res.ModRoot }));
                MapCatalog.Refresh();

                dialog.QueueFree();
                OpenModContentStudio(chosen.LandingCategory);
                if (_studioSavedFiles.Count > 0)
                    LoadSelectedStudioEntry();
                if (_studioStatusLabel is not null)
                    _studioStatusLabel.Text = Loc.Format("studio.wizard.created_fmt", Path.GetFileName(res.ModRoot), res.CreatedFiles.Count);
                PlayStrategicCue("ui_select");
            }
            catch (Exception ex)
            {
                errorLbl.Text = ex.Message;
                PlayStrategicCue("ui_error");
            }
        }, 0, touch ? 42f : 36f, true);
        createBtn.Name = "WizardCreateModBtn";
        createBtn.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        btnRow.AddChild(createBtn);

        var cancelBtn = ActionButton(Loc.Get("studio.wizard.cancel_btn"), () => dialog.QueueFree(), 120, touch ? 42f : 36f);
        btnRow.AddChild(cancelBtn);

        dialog.CloseRequested += () => dialog.QueueFree();
        dialog.PopupCentered();
    }

    private void SaveStudioDocument()
    {
        if (_studioDoc is null) return;
        try
        {
            var written = _studioDoc.SaveToMod(AuthorRoot, _studioWriteLocToggle?.ButtonPressed ?? true);
            if (_studioDoc.Category == ModStudioCategory.MapPack)
            {
                MapCatalog.SetModRoots((_modLoader?.Packages.Select(p => p.PhysicalRoot) ?? Array.Empty<string>())
                    .Concat(new[] { AuthorRoot }));
                MapCatalog.Refresh();
            }
            _studioStatusLabel.Text = Loc.Format("studio.saved_fmt", Path.GetRelativePath(AuthorRoot, written));
            PlayStrategicCue("ui_select");
            RefreshSavedEntriesDropdown();
            RefreshStudioValidationAndPreview(rememberClean: true);
        }
        catch (Exception ex)
        {
            _studioStatusLabel.Text = ex.Message;
        }
    }

    private void SaveAndReloadStudioCatalogs()
    {
        if (_studioDoc is null) return;
        try
        {
            var written = _studioDoc.SaveToMod(AuthorRoot, _studioWriteLocToggle?.ButtonPressed ?? true);
            var roots = _modLoader?.Packages.Select(p => p.PhysicalRoot);
            var count = ModStudioDocument.HotReloadCatalogs(AuthorRoot, roots, _campaign, out var errors);
            if (_campaign is not null) RefreshLocalisedText();
            RefreshSavedEntriesDropdown();
            RefreshStudioScriptedReference();
            RefreshStudioValidationAndPreview(rememberClean: true);
            _studioStatusLabel.Text = errors.Count == 0
                ? Loc.Format("studio.reloaded_fmt", written, count)
                : Loc.Format("studio.reloaded_errors_fmt", written, errors.Count, errors[0]);
            PlayStrategicCue("ui_select");
        }
        catch (Exception ex)
        {
            _studioStatusLabel.Text = ex.Message;
        }
    }
}
