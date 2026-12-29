using System;
using System.Globalization;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// One option, drawn as a row - shared by every screen that shows options.
///
/// The settings screen exists in two places now. The main menu shows it without a world
/// behind it, because a player changing the volume should not have to wait for two hundred
/// and sixty countries to be created first; a running campaign shows it over the map. The
/// FRAME around it differs - the menu draws its own quiet panel, the campaign draws its
/// dossier chrome over the globe - but what a row IS must not.
///
/// So the frame is each screen's business and the rows are here. That split is not
/// tidiness: the row is where the decisions live. Which control a kind of option gets, that
/// a language's own name must not be put through the translation table, how a slider's
/// number is written in the player's locale, when the value is saved and when the game is
/// told about it. Two copies of that drift, and the drift shows up as a screen where one of
/// them writes the setting and the other one does not.
///
/// The host says what to DO about a change by handing in `applied`. The menu's version of
/// that is small - there is no campaign to reach into and no globe to retint - and the
/// campaign's is the full one; both write to the same file, so a volume set in the menu is
/// the volume the campaign starts with.
/// </summary>
public static class SettingsRows
{
    /// <summary>
    /// Build one option into `parent`, calling `applied` with its id whenever it changes.
    /// </summary>
    public static void Build(SettingDefinition definition, Container parent, Action<string> applied, bool groupCounters = true)
    {
        if (definition is null || parent is null) return;
        if (groupCounters && CounterSizeRows.Grouped(definition)) return;
        if (HandledSeparately(definition, parent, applied)) return;

        var touch = SettingsCatalog.TouchDevice;
        var block = new VBoxContainer { Name = "SettingRow_" + definition.Id, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        block.AddThemeConstantOverride("separation", 3);
        parent.AddChild(block);

        var row = AddSettingName(definition, block);
        AddSettingControl(definition, row, applied);
        AddSettingNotes(definition, block, row);
        if (groupCounters && definition.Id == CounterSizes.SharedId)
            CounterSizeRows.Add(block, applied);
        parent.AddChild(MenuChromeTheme.CreateEngravedRule("SettingsRowRule", touch ? 1f : 2f));
    }

    private static bool HandledSeparately(SettingDefinition definition, Container parent, Action<string> applied)
    {
        if (definition.Id == "map_nis_sharpness" && !MapUpscaling.Supported("nis")) return true;
        if (GraphicsPresets.IsPresetSetting(definition.Id)) { PresetRows.Build(definition, parent, applied); return true; }
        if (LanguageRows.IsLanguageSetting(definition.Id)) { LanguageRows.Build(definition, parent, applied); return true; }
        return false;
    }

    private static HBoxContainer AddSettingName(SettingDefinition definition, VBoxContainer block)
    {
        var touch = SettingsCatalog.TouchDevice;
        var row = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 10);
        block.AddChild(row);

        var name = DealOrForceGame.RowLabel(DealOrForceGame.Tr(definition.Name), 14,
            MenuChromeTheme.Paper, touch ? 170 : 300);
        MenuChromeTheme.StyleExistingLabel(name, 14, MenuChromeTheme.Paper);
        name.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        // A name longer than its 300 pixels wraps under itself rather than widening the row: beside the
        // table of contents a page is about 650 wide on a phone, and a long Russian name at the phone's
        // larger type pushed the row, and with it the window, past the screen.
        name.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        row.AddChild(name);
        return row;
    }

    private static void AddSettingControl(SettingDefinition definition, Container row, Action<string> applied)
    {
        switch (definition.Kind)
        {
            case SettingKind.Toggle: Toggle(definition, row, applied); break;
            case SettingKind.Choice: Choice(definition, row, applied); break;
            case SettingKind.Slider: Slider(definition, row, applied); break;
        }
    }

    private static void AddSettingNotes(SettingDefinition definition, VBoxContainer block, HBoxContainer row)
    {
        var touch = SettingsCatalog.TouchDevice;
        if (definition.Description.Length > 0)
        {
            var note = DealOrForceGame.RowLabel(DealOrForceGame.Tr(definition.Description), 12,
                MenuChromeTheme.PaperFaint);
            note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            if (touch) AddHintButton(row, note, definition);
            block.AddChild(note);
        }
        if (definition.Kind == SettingKind.Slider) AddScaleLimit(definition, block);
        // Say whose option this is. Inside a campaign it is that campaign's alone; from the
        // main menu it is only where new campaigns start.
        if (definition.Campaign)
        {
            block.AddChild(DealOrForceGame.RowLabel(DealOrForceGame.Tr(SettingsCatalog.CampaignBound
                    ? "This campaign only - it is kept in its save. New campaigns start from the value set in the main menu."
                    : "Where new campaigns start. A campaign keeps its own value once it has begun."), 11,
                MenuChromeTheme.BrassHi));
        }
        if (definition.NeedsRestart)
        {
            block.AddChild(DealOrForceGame.RowLabel(
                DealOrForceGame.Tr("Takes effect the next time the game starts."), 11,
                MenuChromeTheme.BrassHi));
        }
    }

    private static void AddScaleLimit(SettingDefinition definition, VBoxContainer block)
    {
        var top = InterfaceScale.SliderMaximum(definition);
        if (top >= definition.Maximum - .001f) return;
        var limit = DealOrForceGame.RowLabel(Loc.Format(
            "This screen takes the interface up to {0}: a larger size would leave its windows no room for what they show.",
            Reading(definition, top)), 11, MenuChromeTheme.BrassHi);
        limit.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        block.AddChild(limit);
    }

    // Keep an independent touch target for the explanation alongside the setting.
    private const float TouchControlHeight = 48f;

    private static void AddHintButton(HBoxContainer row, Label note, SettingDefinition definition)
    {
        note.Visible = false;
        note.Name = "SettingNote_" + definition.Id;
        var hint = new Button
        {
            Name = "SettingHelp_" + definition.Id, Text = "?",
            AccessibilityName = Loc.Format("compact.explain", DealOrForceGame.Tr(definition.Name)),
            TooltipText = Ui.Tip(note.Text), ToggleMode = true, ActionMode = BaseButton.ActionModeEnum.Release,
            CustomMinimumSize = new Vector2(46, TouchControlHeight)
        };
        MenuChromeTheme.StyleWellButton(hint, false, 16);
        hint.Toggled += open =>
        {
            note.Visible = open;
            hint.Text = open ? "−" : "?";
            if (!open) return;
            Callable.From(() =>
            {
                if (!GodotObject.IsInstanceValid(note) || !note.IsVisibleInTree()) return;
                for (var node = note.GetParent(); node is not null; node = node.GetParent())
                    if (node is ScrollContainer scroll) { scroll.EnsureControlVisible(note); break; }
            }).CallDeferred();
        };
        row.AddChild(hint);
    }
    internal static float ControlHeight => SettingsCatalog.TouchDevice ? TouchControlHeight : 32f;

    private static void Toggle(SettingDefinition definition, Container row, Action<string> applied)
    {
        var id = definition.Id;
        var initial = SettingsCatalog.Flag(id);
        var button = new Button
        {
            Text = DealOrForceGame.Tr(initial ? "On" : "Off"),
            CustomMinimumSize = new Vector2(150, ControlHeight)
        };
        button.Pressed += () =>
        {
            var value = !SettingsCatalog.Flag(id);
            SettingsCatalog.Store(id, value);
            button.Text = DealOrForceGame.Tr(value ? "On" : "Off");
            MenuChromeTheme.StylePlateButton(button, value, 13);
            applied?.Invoke(id);
            PresetRows.Refresh();
        };
        MenuChromeTheme.StylePlateButton(button, initial, 13);
        row.AddChild(button);
    }

    private static void Choice(SettingDefinition definition, Container row, Action<string> applied)
    {
        var id = definition.Id;
        var option = new OptionButton { CustomMinimumSize = new Vector2(220, ControlHeight), FitToLongestItem = false };
        var upscaling = id == "map_upscaling_mode";
        if (upscaling) option.Name = "MapUpscalingMode";
        for (var index = 0; index < definition.Values.Count; index++)
        {
            var label = index < definition.Labels.Count && definition.Labels[index].Length > 0
                ? definition.Labels[index]
                : definition.Values[index];
            // A language's own name is already in that language. Everything else on this
            // screen is an English phrase and wants the table.
            option.AddItem(definition.LabelsAreLiteral ? label : DealOrForceGame.Tr(label), index);
            if (upscaling && !MapUpscaling.Supported(definition.Values[index], row.IsInsideTree() ? row.GetViewport() : null))
            {
                option.SetItemDisabled(index, true);
                option.GetPopup().SetItemTooltip(index, DealOrForceGame.Tr("map.upscale.unavailable"));
            }
        }
        var chosen = definition.Values.IndexOf(SettingsCatalog.Chosen(id));
        if (upscaling && chosen >= 0 && option.IsItemDisabled(chosen))
            chosen = definition.Values.IndexOf("auto");
        option.Selected = chosen >= 0 ? chosen : 0;
        MenuChromeTheme.StyleOptionButton(option);
        option.ItemSelected += index =>
        {
            var at = (int)index;
            if (at < 0 || at >= definition.Values.Count || option.IsItemDisabled(at)) return;
            SettingsCatalog.Store(id, definition.Values[at]);
            applied?.Invoke(id);
            PresetRows.Refresh();
        };
        row.AddChild(option);
    }

    private static void Slider(SettingDefinition definition, Container row, Action<string> applied)
    {
        var id = definition.Id;
        var reading = DealOrForceGame.RowLabel("", 13, MenuChromeTheme.Paper, 88);
        MenuChromeTheme.StyleExistingLabel(reading, 13, MenuChromeTheme.Paper, tabular: true);
        reading.HorizontalAlignment = HorizontalAlignment.Right;

        // The interface size stops where this screen's windows would have no room (InterfaceScale).
        var maximum = InterfaceScale.SliderMaximum(definition);
        // A slider with coarser steps further up (`step_bands`) runs over its positions, not its numbers:
        // 25% to 400% is 34 of them, by 5% to 100%, by 10% to 200%, by 25% above.
        var stops = definition.Stops().Where(stop => stop <= maximum + 1e-4f).ToList();
        float ValueAt(double position) =>
            stops.Count > 0 ? stops[Math.Clamp((int)Math.Round(position), 0, stops.Count - 1)] : (float)position;
        var slider = new HSlider
        {
            MinValue = stops.Count > 0 ? 0 : definition.Minimum,
            MaxValue = stops.Count > 0 ? stops.Count - 1 : maximum,
            Step = stops.Count > 0 ? 1 : definition.Step,
            Value = stops.Count > 0
                ? SettingDefinition.NearestStop(stops, SettingsCatalog.Number(id))
                : Math.Min(SettingsCatalog.Number(id), maximum),
            CustomMinimumSize = new Vector2(220, SettingsCatalog.TouchDevice ? TouchControlHeight : 26),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            // The wheel scrolls the page. The same reason it does on the budget: a player
            // reading down a list of options should not change one on the way past.
            Scrollable = false
        };
        MenuChromeTheme.StyleSlider(slider);
        reading.Text = Reading(definition, ValueAt(slider.Value));
        // `"apply_on_release"`: the number follows the hand, the game hears of it once the hand lets go.
        // Godot sends drag_started before the value of a press on the track, so a press that jumps the
        // grabber waits for its release too; keys change the value outside a drag and apply at once.
        var dragging = false;
        var waiting = false;
        void Commit()
        {
            waiting = false;
            applied?.Invoke(id);
            PresetRows.Refresh();
        }
        slider.DragStarted += () => dragging = true;
        slider.DragEnded += _ =>
        {
            dragging = false;
            if (waiting) Commit();
        };
        slider.ValueChanged += position =>
        {
            var value = ValueAt(position);
            SettingsCatalog.Store(id, value);
            reading.Text = Reading(definition, value);
            if (definition.ApplyOnRelease && dragging) { waiting = true; return; }
            Commit();
        };
        row.AddChild(slider);
        row.AddChild(reading);
    }

    /// <summary>How a slider's number is written, in the player's own locale.</summary>
    public static string Reading(SettingDefinition definition, float value) =>
        definition.Unit.ToLowerInvariant() switch
        {
            "number" => value.ToString("0.##", CultureInfo.CurrentCulture),
            "days" => Loc.Format("{0} day(s)", value.ToString("0", CultureInfo.CurrentCulture)),
            "pixels" => Loc.Format("{0} px", value.ToString("0", CultureInfo.CurrentCulture)),
            "milliseconds" => Loc.Format("{0} ms", value.ToString("0", CultureInfo.CurrentCulture)),
            _ => value.ToString("P0", CultureInfo.CurrentCulture)
        };

    /// <summary>
    /// The languages are not in the file, because which of them exist depends on what mods
    /// are loaded. The option is declared with an empty list and filled in here.
    /// </summary>
    public static void RefreshLanguageChoices()
    {
        var definition = SettingsCatalog.Of("language");
        if (definition is null) return;
        definition.Values.Clear();
        definition.Labels.Clear();
        definition.LabelsAreLiteral = true;
        foreach (var language in Loc.Languages)
        {
            definition.Values.Add(language);
            definition.Labels.Add(Loc.DisplayName(language));
        }
        if (definition.Values.Count > 0 && !definition.Values.Contains(definition.DefaultValue))
            definition.DefaultValue = definition.Values[0];
    }

    /// <summary>
    /// The section's own name before translation - which is also its localisation key, and which
    /// both settings screens keep so that a later language change has the English to translate
    /// again. The names are data (`common/settings_sections`); a category a mod invents and does
    /// not declare is shown under its own id.
    /// </summary>
    public static string CategorySource(string category) =>
        SettingsSections.Of(category)?.Name is { Length: > 0 } name ? name : category;

    /// <summary>The section's own name, in the language being played.</summary>
    public static string CategoryName(string category) =>
        DealOrForceGame.Tr(CategorySource(category));

    /// <summary>
    /// The head of a section's page: its name, and under it the one sentence of what the section is
    /// for. The same size and colour as the head of the language list on the interface page.
    /// </summary>
    public static void BuildSectionHead(string category, Container parent, bool withDescription = true)
    {
        if (parent is null) return;
        var head = new VBoxContainer { Name = "SettingsSectionHead", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        head.AddThemeConstantOverride("separation", 3);
        parent.AddChild(head);
        var name = DealOrForceGame.RowLabel(CategorySource(category), 16, MenuChromeTheme.BrassHi);
        MenuChromeTheme.StyleExistingLabel(name, 16, MenuChromeTheme.BrassHi);
        name.Name = "SettingsSectionName";
        head.AddChild(name);
        if (withDescription && SettingsSections.Of(category)?.Description is { Length: > 0 } description)
        {
            // The sentence under a head on this page is 12 PaperFaint, as under the language list's and the sets'.
            var note = DealOrForceGame.RowLabel(description, 12, MenuChromeTheme.PaperFaint);
            note.Name = "SettingsSectionDescription";
            note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            head.AddChild(note);
        }
        parent.AddChild(MenuChromeTheme.CreateEngravedRule("SettingsRowRule", 2f));
    }

    /// <summary>
    /// What a search found, across every section: a count, then each section's name over its rows, in
    /// the table of contents' order. The rows are the ordinary rows, so an option is changed where it is found.
    /// </summary>
    public static void BuildSearchResults(string query, Container parent, Action<string> applied)
    {
        if (parent is null) return;
        var found = SettingsSections.Search(query, DealOrForceGame.Tr);
        var count = 0;
        foreach (var (_, rows) in found) count += rows.Count;
        var summary = DealOrForceGame.RowLabel(count > 0
                ? Loc.Format("Settings found: {0}", count.ToString(CultureInfo.CurrentCulture))
                : Loc.Format("Nothing in the settings matches \"{0}\".", query.Trim()),
            12, MenuChromeTheme.PaperDim);
        summary.Name = "SettingsSearchSummary";
        summary.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        parent.AddChild(summary);
        foreach (var (section, rows) in found)
        {
            BuildSectionHead(section, parent, withDescription: false);
            // Search exposes each matching type directly, including a type whose parent did not match.
            foreach (var definition in rows) Build(definition, parent, applied, groupCounters: false);
        }
    }

    /// <summary>Put every option in a category back to what the game ships with.</summary>
    public static void ResetCategory(string category, Action<string> applied)
    {
        foreach (var definition in SettingsCatalog.In(category))
        {
            SettingsCatalog.Reset(definition.Id);
            applied?.Invoke(definition.Id);
        }
    }
}
