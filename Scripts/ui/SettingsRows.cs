using System;
using System.Globalization;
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
    public static void Build(SettingDefinition definition, Container parent, Action<string> applied)
    {
        if (definition is null || parent is null) return;
        if (GraphicsPresets.IsPresetSetting(definition.Id)) { PresetRows.Build(definition, parent, applied); return; }
        if (LanguageRows.IsLanguageSetting(definition.Id)) { LanguageRows.Build(definition, parent, applied); return; }

        var block = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        block.AddThemeConstantOverride("separation", 3);
        parent.AddChild(block);

        var row = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 10);
        block.AddChild(row);

        var name = DealOrForceGame.RowLabel(DealOrForceGame.Tr(definition.Name), 14,
            MenuChromeTheme.Paper, 300);
        MenuChromeTheme.StyleExistingLabel(name, 14, MenuChromeTheme.Paper);
        name.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        row.AddChild(name);

        switch (definition.Kind)
        {
            case SettingKind.Toggle: Toggle(definition, row, applied); break;
            case SettingKind.Choice: Choice(definition, row, applied); break;
            case SettingKind.Slider: Slider(definition, row, applied); break;
        }

        if (definition.Description.Length > 0)
        {
            var note = DealOrForceGame.RowLabel(DealOrForceGame.Tr(definition.Description), 12,
                MenuChromeTheme.PaperFaint);
            note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            block.AddChild(note);
        }
        if (definition.Kind == SettingKind.Slider && InterfaceScale.SliderMaximum(definition) is var top && top < definition.Maximum - 0.001f)
        {
            var limit = DealOrForceGame.RowLabel(Loc.Format(
                "This screen takes the interface up to {0}: a larger size would leave its windows no room for what they show.",
                Reading(definition, top)), 11, MenuChromeTheme.BrassHi);
            limit.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            block.AddChild(limit);
        }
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

        parent.AddChild(MenuChromeTheme.CreateEngravedRule("SettingsRowRule", 2f));
    }

    // A phone's settings: 32 canvas pixels are 16 dp there (half a dp each on the S22), so a switch,
    // a list and a slider are 52 pixels tall, 26 dp - the most that leaves a page of rows visible.
    private const float TouchControlHeight = 52f;
    private static float ControlHeight => SettingsCatalog.TouchDevice ? TouchControlHeight : 32f;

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
        for (var index = 0; index < definition.Values.Count; index++)
        {
            var label = index < definition.Labels.Count && definition.Labels[index].Length > 0
                ? definition.Labels[index]
                : definition.Values[index];
            // A language's own name is already in that language. Everything else on this
            // screen is an English phrase and wants the table.
            option.AddItem(definition.LabelsAreLiteral ? label : DealOrForceGame.Tr(label), index);
        }
        var chosen = definition.Values.IndexOf(SettingsCatalog.Chosen(id));
        option.Selected = chosen >= 0 ? chosen : 0;
        MenuChromeTheme.StyleOptionButton(option);
        option.ItemSelected += index =>
        {
            var at = (int)index;
            if (at < 0 || at >= definition.Values.Count) return;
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
        var slider = new HSlider
        {
            MinValue = definition.Minimum,
            MaxValue = maximum,
            Step = definition.Step,
            Value = Math.Min(SettingsCatalog.Number(id), maximum),
            CustomMinimumSize = new Vector2(220, SettingsCatalog.TouchDevice ? TouchControlHeight : 26),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            // The wheel scrolls the page. The same reason it does on the budget: a player
            // reading down a list of options should not change one on the way past.
            Scrollable = false
        };
        MenuChromeTheme.StyleSlider(slider);
        reading.Text = Reading(definition, (float)slider.Value);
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
        slider.ValueChanged += value =>
        {
            SettingsCatalog.Store(id, (float)value);
            reading.Text = Reading(definition, (float)value);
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
    /// The tab's own word before translation - which is also its localisation key, and which
    /// both settings screens keep on the button so that a later language change has the
    /// English to translate again. A category a mod invents is shown under its own id.
    /// </summary>
    public static string CategorySource(string category) => category.ToLowerInvariant() switch
    {
        "game" => "Game",
        "interface" => "Interface",
        "video" => "Display",
        "audio" => "Sound",
        "mods" => "Mods",
        _ => category
    };

    /// <summary>The tab's own word, in the language being played.</summary>
    public static string CategoryName(string category) =>
        DealOrForceGame.Tr(CategorySource(category));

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
