using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The options screen.
///
/// Built from `common/settings` rather than written out here, so the categories, the order,
/// the words and the ranges are all data: a mod reorders the screen, renames an option,
/// widens a range or adds one of its own by dropping a file in. What this file knows is the
/// other half - what to actually *do* when an id it recognises changes.
///
/// Reachable from the main menu and from the pause menu, and everything is applied the
/// moment it is changed and written to disk at the same time. There is no Apply button on
/// purpose: a setting you have to confirm is a setting you cannot hear or see the effect of
/// while you are choosing it, and the two things here that genuinely cannot be done live
/// say so on their own row.
/// </summary>
public partial class DealOrForceGame
{
    private Control _settingsLayer = null!;
    private VBoxContainer _settingsRows = null!;
    private Label _settingsRestartNotice = null!;
    private string _settingsCategory = "";
    private SettingsContents _settingsContents;
    private Button _settingsReset;
    private bool _settingsNeedRestart;

    private void BuildSettingsInterface()
    {
        _settingsLayer = FullLayer("Settings");
        _settingsLayer.Visible = false;
        _settingsLayer.MouseFilter = MouseFilterEnum.Stop;
        AddChild(_settingsLayer);
        // Settings open from the main menu too, before the campaign shell installs the touch scroller;
        // without it the section buttons on the left took a finger's drag and the list never moved.
        TouchScrollController.EnsureInstalled(this);

        var veil = new ColorRect { Color = MenuChromeTheme.VeilColor, MouseFilter = MouseFilterEnum.Stop };
        veil.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _settingsLayer.AddChild(veil);

        var touch = DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        var panel = TexturedPanel(_settingsLayer);
        if (touch) MenuChromeTheme.StyleArchitecturalPlate(panel, brassCorners: true, padX: 6, padY: 4);
        else MenuChromeTheme.StyleArchitecturalPlate(panel, brassCorners: true);
        Ui.Place(panel, "modal.settings");

        var frame = new VBoxContainer();
        frame.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        frame.AddThemeConstantOverride("separation", touch ? 4 : 10);
        panel.AddChild(frame);

        var gutter = touch ? 10 : 28;
        var head = new MarginContainer();
        head.AddThemeConstantOverride("margin_left", gutter);
        head.AddThemeConstantOverride("margin_right", gutter);
        head.AddThemeConstantOverride("margin_top", touch ? 4 : 20);
        frame.AddChild(head);
        var headRows = new VBoxContainer();
        headRows.AddThemeConstantOverride("separation", 10);
        head.AddChild(headRows);
        var closeSettings = ActionButton("×", HideSettings, touch ? 44 : 38, touch ? 42 : 32);
        closeSettings.Name = "CloseSettings";
        closeSettings.TooltipText = Ui.Tip(Tr("Close"));
        MenuChromeTheme.StyleWellButton(closeSettings, false, 15);
        ScreenHeader(headRows, "Settings",
            touch ? "" : "Interface scale, video quality, strategic audio and campaign preferences.",
            false, closeSettings);
        MenuChromeTheme.StyleScreenHeader(headRows.GetChildOrNull<PanelContainer>(0));

        var bodyWrap = new MarginContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        bodyWrap.AddThemeConstantOverride("margin_left", gutter);
        bodyWrap.AddThemeConstantOverride("margin_right", gutter);
        frame.AddChild(bodyWrap);

        // The table of contents down the left (SettingsContents), the open section's page beside it.
        // It replaced the row of four tabs under the head, which on a short canvas the head docked.
        var bodyLine = new HBoxContainer { Name = "SettingsBody", SizeFlagsVertical = SizeFlags.ExpandFill };
        bodyLine.AddThemeConstantOverride("separation", (int)Ui.Metric("panel.gutter", 12));
        bodyWrap.AddChild(bodyLine);
        // A search is drawn from the top of the page too, so its count line is the first thing seen.
        _settingsContents = new SettingsContents(OpenSettingsSection, () => OpenSettingsSection(_settingsCategory));
        bodyLine.AddChild(_settingsContents.Root);

        var body = new PanelContainer { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true };
        body.AddThemeStyleboxOverride("panel", MenuChromeTheme.WellBox(0, 0));
        bodyLine.AddChild(body);
        _settingsRows = touch ? ScrollablePanelRows(body, 10, 5, 4) : ScrollablePanelRows(body, 20, 14, 12);

        var foot = new MarginContainer();
        foot.AddThemeConstantOverride("margin_left", gutter);
        foot.AddThemeConstantOverride("margin_right", gutter);
        foot.AddThemeConstantOverride("margin_bottom", touch ? 6 : 18);
        frame.AddChild(foot);
        var footRows = new VBoxContainer();
        footRows.AddThemeConstantOverride("separation", 8);
        foot.AddChild(footRows);
        _settingsRestartNotice = RowLabel("", 12, MenuChromeTheme.BrassHi);
        _settingsRestartNotice.Visible = false;
        _settingsRestartNotice.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        footRows.AddChild(_settingsRestartNotice);

        // A phone has one footer row of 28 dp: the game folder there is the app's private storage, which
        // no file manager opens, so its button and path stay on the PC and the list gets their row.
        var actionH = touch ? SettingsTouchFooterHeight : 40;
        var utilH = touch ? SettingsTouchFooterHeight : 36;
        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", 8);
        footRows.AddChild(actions);
        var back = ActionButton("Back", HideSettings, 180, actionH, true);
        MenuChromeTheme.StylePrimaryCta(back, 14, serif: false);
        actions.AddChild(back);
        var reset = ActionButton("Reset this page", ResetSettingsCategory, 200, actionH);
        MenuChromeTheme.StyleWellButton(reset, false, 13);
        reset.TooltipText = Ui.Tip(Tr("Put every option on this page back to what the game ships with."));
        actions.AddChild(reset);
        _settingsReset = reset;
        var media = ActionButton("Sound and artwork", OpenMediaLibrary, 190, actionH);
        media.Name = "OpenMediaLibrarySettings";
        MenuChromeTheme.StyleWellButton(media, false, 13);
        actions.AddChild(media);

        // "Where does this game keep my files?" is a question the interface should answer
        // itself, in the place where a player looks for it, with a button that opens the folder
        // rather than a path they have to copy by hand.
        var folderRow = touch ? actions : new HBoxContainer();
        if (!touch)
        {
            folderRow.AddThemeConstantOverride("separation", 10);
            footRows.AddChild(folderRow);
        }
        var folderButton = ActionButton("Game folder", OpenGameFolder, 160, utilH);
        folderButton.Visible = !touch;
        folderButton.Name = "OpenGameFolderSettings";
        MenuChromeTheme.StyleWellButton(folderButton, false, 13);
        folderButton.TooltipText = Ui.Tip(Tr("Open the folder that holds saves, settings, logs and mods."));
        folderRow.AddChild(folderButton);
        // "Something went wrong" needs one button, not a forum thread: the report carries the
        // build, the machine, the last three logs, the settings and the newest save, in one zip
        // in the game folder. Console `report` does the same when the window is unusable.
        Button reportButton = null;
        reportButton = ActionButton("Report a problem", () =>
        {
            var path = CreateSupportReport();
            var made = path.Length > 0;
            reportButton.Text = Tr(made ? "Report saved" : "Report failed");
            reportButton.TooltipText = Ui.Tip(made ? path : SupportReport.LastFailure);
            if (made) OS.ShellOpen(GamePaths.Reports);
        }, 190, utilH);
        reportButton.Name = "ReportProblemSettings";
        MenuChromeTheme.StyleWellButton(reportButton, false, 13);
        reportButton.TooltipText = Ui.Tip(Tr("Write a zip with the build, the logs, the settings and the save, so a problem can be looked at."));
        folderRow.AddChild(reportButton);
        var folderLine = RowLabel(GamePaths.Root, 11, MenuChromeTheme.PaperFaint);
        MenuChromeTheme.StyleExistingLabel(folderLine, 11, MenuChromeTheme.PaperFaint, tabular: true);
        folderLine.Name = "GameFolderPath";
        folderLine.ClipText = true;
        folderLine.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        folderLine.TooltipText = Ui.Tip(GamePaths.Root);
        folderLine.Visible = !touch;
        folderRow.AddChild(folderLine);

        WhileInTree(_settingsLayer, () => Simulation.Loc.LanguageChanged += OnSettingsLanguageChanged,
            () => Simulation.Loc.LanguageChanged -= OnSettingsLanguageChanged);
    }
    // The phone's single footer row of the settings screen, in canvas pixels: 28 dp on the S22.
    private const float SettingsTouchFooterHeight = 48f;


    private void OnSettingsLanguageChanged()
    {
        if (!IsInstanceValid(_settingsLayer) || !_settingsLayer.Visible) return;
        Callable.From(() =>
        {
            if (IsInstanceValid(_settingsLayer) && _settingsLayer.Visible)
                ShowSettingsCategory(_settingsCategory);
        }).CallDeferred();
    }

    /// <summary>Open the one game folder in the system's file browser.</summary>
    private void OpenGameFolder()
    {
        GamePaths.Prepare();
        try { OS.ShellOpen(GamePaths.Root); }
        catch (Exception exception) { DiagnosticLogs.Write("errors", $"FOLDER_OPEN_FAILED {exception.Message}"); }
    }

    private void ShowSettings()
    {
        EnsureScreen("settings", BuildSettingsInterface);
        // The window opens on a section, not on the results of a search typed the last time it was open.
        _settingsContents?.ClearSearch();
        SettingsRows.RefreshLanguageChoices();
        if (_settingsCategory.Length == 0 || !SettingsSections.Contents().Contains(_settingsCategory, StringComparer.OrdinalIgnoreCase))
            _settingsCategory = SettingsSections.Contents().FirstOrDefault() ?? "game";
        _settingsLayer.Visible = true;
        _settingsLayer.MoveToFront();
        ShowSettingsCategory(_settingsCategory);
    }

    /// <summary>
    /// Close the settings screen - and, when there is nothing behind it, go back to the
    /// front door. Settings reached from the menu scene enter this scene with nothing else
    /// showing, so hiding the layer on its own would leave a player looking at the globe
    /// with no way out.
    /// </summary>
    private void HideSettings()
    {
        if (_settingsLayer is not null) _settingsLayer.Visible = false;
        var somethingElseIsUp = (_hudLayer is { Visible: true }) ||
                                (_pickerLayer is { Visible: true }) ||
                                (_networkLayer is { Visible: true }) ||
                                (_menuLayer is { Visible: true });
        if (!somethingElseIsUp) ShowMainMenu();
    }

    /// <summary>A section chosen in the table of contents: its page, from the top.</summary>
    private void OpenSettingsSection(string category)
    {
        for (Node node = _settingsRows; node is not null; node = node.GetParent())
            if (node is ScrollContainer scroll) { scroll.ScrollVertical = 0; break; }
        ShowSettingsCategory(category);
    }

    /// <summary>
    /// Draw the page: the section's name and sentence, then its rows - or, while something is typed in
    /// the search field, what the search finds across every section (SettingsRows.BuildSearchResults).
    /// </summary>
    private void ShowSettingsCategory(string category)
    {
        _settingsCategory = category;
        var query = _settingsContents?.Query ?? "";
        _settingsContents?.Show(category);
        // "Reset this page" resets a section; a page of search results is not one.
        if (_settingsReset is not null) _settingsReset.Disabled = query.Length > 0;

        foreach (var child in _settingsRows.GetChildren())
        {
            _settingsRows.RemoveChild(child);
            child.QueueFree();
        }
        if (query.Length > 0)
        {
            SettingsRows.BuildSearchResults(query, _settingsRows, ApplySetting);
            RefreshRestartNotice();
            return;
        }
        if (category == SettingsSections.ModsId)
        {
            ModManagerRows.Build(_settingsRows, true, () => { _settingsNeedRestart = true; RefreshRestartNotice(); }, runtime: _modLoader);
            return;
        }
        SettingsRows.BuildSectionHead(category, _settingsRows);
        BuildSettingsCategoryGuide(category);
        foreach (var definition in SettingsCatalog.In(category))
            SettingsRows.Build(definition, _settingsRows, ApplySetting);
        RefreshRestartNotice();
    }

    private void BuildSettingsCategoryGuide(string category)
    {
        if (string.Equals(category, "video", StringComparison.OrdinalIgnoreCase))
        {
            var card = new PanelContainer
            {
                Name = "SettingsVideoGuide",
                SizeFlagsHorizontal = SizeFlags.ExpandFill
            };
            card.AddThemeStyleboxOverride("panel", MenuChromeTheme.WellBox(12, 8, highlighted: true));
            var stack = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            stack.AddThemeConstantOverride("separation", 5);
            card.AddChild(stack);

            var adapter = RenderingServer.GetVideoAdapterName();
            if (string.IsNullOrWhiteSpace(adapter)) adapter = "—";
            var method = RenderingServer.GetCurrentRenderingMethod();
            if (string.IsNullOrWhiteSpace(method))
                method = ProjectSettings.GetSetting("rendering/renderer/rendering_method").AsString();
            var methodLabel = method switch
            {
                "forward_plus" => Tr("aaa.ui.renderer_forward_plus"),
                "mobile" => Tr("aaa.ui.renderer_mobile"),
                "gl_compatibility" => Tr("aaa.ui.renderer_gl_compat"),
                _ => string.IsNullOrWhiteSpace(method) ? "—" : method
            };

            var hw = RowLabel(Simulation.Loc.Format("aaa.ui.settings_active_gpu_fmt", adapter, methodLabel),
                12, MenuChromeTheme.BrassHi);
            MenuChromeTheme.StyleExistingLabel(hw, 12, MenuChromeTheme.BrassHi, tabular: true);
            hw.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            stack.AddChild(hw);
            var notes = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            if (SettingsCatalog.TouchDevice)
            {
                var expand = ActionButton("compact.video_help", () => notes.Visible = !notes.Visible, 0, 46);
                expand.Name = "SettingsVideoHelp";
                stack.AddChild(expand);
                notes.Visible = false;
            }
            stack.AddChild(notes);

            foreach (var (key, tone) in new[]
                     {
                         ("aaa.ui.settings_video_renderer_note", MenuChromeTheme.PaperDim),
                         ("aaa.ui.settings_video_smooth_note", MenuChromeTheme.PaperDim),
                         ("aaa.ui.settings_video_mobile_note", MenuChromeTheme.PaperFaint)
                     })
            {
                var line = RowLabel(Tr(key), 12, tone);
                line.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                notes.AddChild(line);
            }
            _settingsRows.AddChild(card);
        }
        // The interface page had a card of its own here, about map smoothing and the map's overlays.
        // Those rows are on the map's two pages now, each with its own description; the card said
        // the same again and is gone with the move.
    }

    private void ResetSettingsCategory()
    {
        if (_settingsCategory == "mods") ModManagerRows.Reset();
        else SettingsRows.ResetCategory(_settingsCategory, ApplySetting);
        ShowSettingsCategory(_settingsCategory);
    }

    private void RefreshRestartNotice()
    {
        _settingsRestartNotice.Visible = _settingsNeedRestart;
        _settingsRestartNotice.Text = _settingsNeedRestart
            ? Tr("Something you changed needs the game restarted before it takes effect.")
            : "";
    }
}
