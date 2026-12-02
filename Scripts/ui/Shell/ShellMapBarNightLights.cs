using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>The cities' lights in the map's own panel, where the look and the fill are chosen too.</summary>
internal sealed partial class ShellMapBarView
{
    private readonly Dictionary<string, Button> _nightButtons = new();

    private void BuildNightLightsRow(VBoxContainer parent)
    {
        var caption = new Label { Text = Loc.Get("shell.night_lights") };
        caption.AddThemeFontOverride("font", _ctx.Font("shell.serif_semibold"));
        caption.AddThemeFontSizeOverride("font_size", Ui.Text(12));
        caption.AddThemeColorOverride("font_color", Ui.Colour("shell.paper_faint"));
        parent.AddChild(caption);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 4);
        parent.AddChild(row);
        foreach (var value in new[] { "off", "night", "always" })
        {
            var chosen = value;
            var button = CreateChipButton(Loc.Get("map.night_lights." + value), () => ApplyMapChoiceSetting(GlobePresentation.NightLightsSetting, chosen));
            button.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            button.CustomMinimumSize = new Vector2(0, 26);
            row.AddChild(button);
            _nightButtons[value] = button;
        }
    }

    private void MarkNightLights(StyleBox normal, StyleBox active)
    {
        var current = GlobePresentation.NightLightsChoice();
        foreach (var (value, button) in _nightButtons)
        {
            var on = string.Equals(current, value, System.StringComparison.OrdinalIgnoreCase);
            button.AddThemeStyleboxOverride("normal", on ? active : normal);
            button.AddThemeStyleboxOverride("hover", on ? active : _chipHoverBox);
            button.AddThemeColorOverride("font_color", Ui.Colour(on ? "shell.paper" : "shell.paper_muted"));
        }
    }
}
