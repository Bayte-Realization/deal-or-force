using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// A choice of ready sets (<see cref="GraphicsPresets"/>), drawn as the sets themselves.
///
/// A drop-down of twelve names says nothing about any of them, so every set is a button that can
/// be read at once, the one the settings make up now is lit, and the line under them says what it
/// is for. When the settings make up none of them, none is lit and the line says they are the
/// player's own. Both settings screens draw it, like every other row.
/// </summary>
public static class PresetRows
{
    private static readonly List<(Control Root, Action Show)> Live = new();

    public static void Build(SettingDefinition definition, Container parent, Action<string> applied)
    {
        var block = new VBoxContainer { Name = "PresetRows_" + definition.Id, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        block.AddThemeConstantOverride("separation", 6);
        parent.AddChild(block);

        var name = DealOrForceGame.RowLabel(DealOrForceGame.Tr(definition.Name), 16, MenuChromeTheme.BrassHi);
        MenuChromeTheme.StyleExistingLabel(name, 16, MenuChromeTheme.BrassHi);
        block.AddChild(name);
        if (definition.Description.Length > 0)
        {
            var note = DealOrForceGame.RowLabel(DealOrForceGame.Tr(definition.Description), 12, MenuChromeTheme.PaperFaint);
            note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            block.AddChild(note);
        }

        var flow = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        flow.AddThemeConstantOverride("h_separation", 6);
        flow.AddThemeConstantOverride("v_separation", 6);
        block.AddChild(flow);
        var selectedLabel = DealOrForceGame.RowLabel("", 14, MenuChromeTheme.BrassHi);
        selectedLabel.Name = "SelectedPreset";
        selectedLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        block.AddChild(selectedLabel);
        var about = DealOrForceGame.RowLabel("", 13, MenuChromeTheme.Paper);
        about.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        block.AddChild(about);

        var touch = SettingsCatalog.TouchDevice;
        var buttons = new List<(Button Button, GraphicsPreset Preset)>();
        foreach (var preset in GraphicsPresets.Under(definition.Id))
        {
            var chosen = preset;
            var button = new Button
            {
                Name = "Preset_" + preset.Id,
                Text = PresetCaption(preset, touch),
                CustomMinimumSize = new Vector2(touch ? 194 : 170, touch ? 56 : 34),
                ActionMode = BaseButton.ActionModeEnum.Release,
                ToggleMode = true,
                TooltipText = Ui.Tip(DealOrForceGame.Tr(preset.Description))
            };
            button.Pressed += () =>
            {
                _choosing = chosen.Id;
                applied?.Invoke(definition.Id);
                Refresh();
            };
            button.MouseEntered += () => about.Text = DealOrForceGame.Tr(chosen.Description);
            button.MouseExited += () => Refresh();
            flow.AddChild(button);
            buttons.Add((button, preset));
        }

        if (definition.Id == GraphicsPresets.DeviceSetting && Suggested() is { } suggested)
        {
            var line = DealOrForceGame.RowLabel(Loc.Format("Suggested for this device: {0}", DealOrForceGame.Tr(suggested.Name)), 12, MenuChromeTheme.PaperDim);
            line.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            block.AddChild(line);
        }
        parent.AddChild(MenuChromeTheme.CreateEngravedRule("SettingsRowRule", 2f));

        void Show()
        {
            var now = GraphicsPresets.Matching(definition.Id);
            foreach (var (button, preset) in buttons)
            {
                var selected = ReferenceEquals(preset, now);
                button.SetPressedNoSignal(selected);
                MenuChromeTheme.StylePlateButton(button, selected, 13);
                if (selected) button.AddThemeColorOverride("font_pressed_color", MenuChromeTheme.BrassHi);
            }
            selectedLabel.Text = Loc.Format("Selected: {0}", now is null
                ? DealOrForceGame.Tr("Your own set") : DealOrForceGame.Tr(now.Name));
            if (touch && definition.Id == GraphicsPresets.DeviceSetting)
                selectedLabel.Text += "   ·   " + CurrentLimits();
            about.Text = now is null
                ? DealOrForceGame.Tr("The settings do not make up any of these sets: they are your own.")
                : DealOrForceGame.Tr(now.Description);
        }
        Live.Add((block, Show));
        Show();
    }

    private static string PresetCaption(GraphicsPreset preset, bool touch)
    {
        var name = DealOrForceGame.Tr(preset.Name);
        if (!touch || preset.Setting != GraphicsPresets.DeviceSetting ||
            !preset.Values.TryGetValue("render_scale", out var scale) ||
            !preset.Values.TryGetValue("max_fps", out var cap) ||
            !int.TryParse(cap, out var fps) || fps <= 0 || !TryPercent(scale, out var percent)) return name;
        return name + "\n" + Loc.Format("{0} FPS · map {1}%", fps, percent);
    }

    private static bool TryPercent(string scale, out int percent)
    {
        percent = 0;
        if (!float.TryParse(scale, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
            !float.IsFinite(value) || value <= 0 || value > 10) return false;
        percent = (int)MathF.Round(100 * value);
        return true;
    }

    private static string CurrentLimits()
    {
        var cap = SettingsCatalog.Chosen("max_fps");
        var rest = SettingsCatalog.Chosen("rest_fps");
        var scale = SettingsCatalog.Chosen("render_scale");
        var fps = int.TryParse(cap, out var limit) && limit > 0 ? cap : DealOrForceGame.Tr("No limit");
        var idle = int.TryParse(rest, out var idleLimit) && idleLimit > 0 ? rest : DealOrForceGame.Tr("Off");
        var size = TryPercent(scale, out var percent) ? $"{percent}%" : DealOrForceGame.Tr("Auto");
        return Loc.Format("FPS limit {0} · idle {1} · map {2}", fps, idle, size);
    }

    private static string _choosing = "";

    /// <summary>
    /// The set the player has just pressed, written into the settings: the ids that changed, for the screen
    /// to put into effect. Empty when no set was pressed, as when every saved setting is applied at the start.
    /// </summary>
    public static IReadOnlyList<string> TakeChosen()
    {
        var id = _choosing;
        _choosing = "";
        return id.Length == 0 ? Array.Empty<string>() : GraphicsPresets.Choose(id);
    }

    /// <summary>Lights the set the settings make up now, on every screen that shows the sets.</summary>
    public static void Refresh()
    {
        Live.RemoveAll(row => !GodotObject.IsInstanceValid(row.Root) || row.Root.IsQueuedForDeletion());
        foreach (var row in Live) row.Show();
    }

    /// <summary>The set this machine would be given.</summary>
    internal static GraphicsPreset Suggested()
    {
        var kind = RenderingServer.GetVideoAdapterType();
        return GraphicsPresets.Find(GraphicsPresets.Recommended(SettingsCatalog.TouchDevice, PhysicalMemory(),
            kind is RenderingDevice.DeviceType.Cpu, kind is RenderingDevice.DeviceType.IntegratedGpu or RenderingDevice.DeviceType.VirtualGpu));
    }

    internal static long PhysicalMemory() =>
        OS.GetMemoryInfo().TryGetValue("physical", out var bytes) ? Math.Max(0L, bytes.AsInt64()) : 0L;
}
