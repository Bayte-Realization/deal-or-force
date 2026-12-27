// SPDX-License-Identifier: GPL-3.0-only
using Godot;

namespace DealOrForce;

/// <summary>Apply a complete face to an existing campaign button without changing the action it represents.</summary>
internal static class CampaignButtonSkin
{
    private enum Kind { Ordinary, Navigation, Tab, Switch, Group, Row }

    internal static readonly StringName PrimaryMeta = "skin_button_primary";
    private static readonly StringName AppliedMeta = "skin_button_applied";
    internal static void RecordColour(Button button) => button.SetMeta(AppliedMeta, button.GetThemeColor(Text));

    // Repainting every tab on a screen should not allocate native names for every state.
    private static readonly StringName Normal = "normal", Hover = "hover", Pressed = "pressed",
        OverPressed = "hover_pressed", Disabled = "disabled";
    private static readonly StringName Text = "font_color", HoverText = "font_hover_color",
        PressedText = "font_pressed_color", DisabledText = "font_disabled_color";
    private static readonly StringName Icon = "icon_normal_color", HoverIcon = "icon_hover_color",
        PressedIcon = "icon_pressed_color";
    private static readonly StringName StackIcon = "icon_above", Round = "atlas_round_button",
        Navigation = "atlas_nav_tile", Tab = "atlas_tab_button", Group = "atlas_outliner_group",
        Row = "atlas_outliner_row", Lamp = "toggle_lamp", Army = "army_monochrome_icon", Music = "atlas_music_button";

    internal static void Apply(Button button, bool primary)
    {
        var above = button.GetMeta(StackIcon, false).AsBool();
        var rounded = button.GetMeta(Round, false).AsBool();
        var centre = above || button.Icon is not null && string.IsNullOrEmpty(button.Text);
        button.IconAlignment = centre ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        button.VerticalIconAlignment = above ? VerticalAlignment.Top : VerticalAlignment.Center;

        var kind = Resolve(button, out var stripe);
        var face = new Face(kind, primary, stripe) { Above = above, Rounded = rounded };
        face.ApplyBoxes(button);
        ButtonFocusPresentation.Style(button, rounded);
        face.ApplyText(button);
        if (kind == Kind.Switch) ApplyLamp(button, primary);
        ApplyPictogram(button);
    }

    private static Kind Resolve(Button button, out string stripe)
    {
        stripe = "";
        if (button.GetMeta(Navigation, false).AsBool()) return Kind.Navigation;
        if (button.GetMeta(Tab, false).AsBool())
        {
            // A pictured tab (such as the map flag) keeps its own icon.
            if (!button.ToggleMode) return Kind.Tab;
            return button.Icon is null || button.HasMeta(Lamp) ? Kind.Switch : Kind.Tab;
        }
        if (button.GetMeta(Group, false).AsBool()) return Kind.Group;
        if (button.HasMeta(Row)) stripe = button.GetMeta(Row).AsString();
        return string.IsNullOrEmpty(stripe) ? Kind.Ordinary : Kind.Row;
    }

    private readonly record struct Face(Kind Shape, bool Primary, string Stripe)
    {
        internal bool Above { get; init; }
        internal bool Rounded { get; init; }

        private StyleBox Box(int state) => Shape switch
        {
            Kind.Navigation => AtlasSurfaceSkin.NavTile(Primary, state),
            Kind.Switch => AtlasSurfaceSkin.ToggleFace(Primary, state),
            Kind.Tab => AtlasSurfaceSkin.TabPill(Primary, state),
            Kind.Group => AtlasSurfaceSkin.OutlinerGroupBar(state),
            Kind.Row => AtlasSurfaceSkin.OutlinerCardRow(Stripe, state),
            _ => CampaignChromeRenderer.ButtonStyle(Primary, state, Above, Rounded)
        };

        internal void ApplyBoxes(Button button)
        {
            var normal = Box(0);
            var hover = Box(1);
            button.AddThemeStyleboxOverride(Normal, normal);
            button.AddThemeStyleboxOverride(Hover, hover);
            button.AddThemeStyleboxOverride(Pressed, Box(2));
            // The pressed tab must keep its margins under the pointer. The switch
            // keeps the lamp and uses the same highlight as its unpressed hover.
            if (Shape is not (Kind.Group or Kind.Row))
                button.AddThemeStyleboxOverride(OverPressed, Shape == Kind.Switch ? hover : Box(2));
            var muted = Shape is Kind.Group or Kind.Row or Kind.Switch;
            button.AddThemeStyleboxOverride(Disabled, muted ? normal : Box(3));
        }

        internal void ApplyText(Button button)
        {
            var normal = Ui.Colour(NormalToken());
            var lit = Ui.Colour("button.text_hover");
            button.AddThemeColorOverride(Text, normal);
            button.AddThemeColorOverride(HoverText, lit);
            button.AddThemeColorOverride(PressedText, Shape == Kind.Switch ? normal : Ui.Colour("button.text_pressed"));
            button.AddThemeColorOverride(DisabledText,
                Primary ? Ui.Colour("text.accent_dim", .55f) : Ui.Colour("button.text_disabled"));
            if (Shape == Kind.Switch)
            {
                button.AddThemeColorOverride("font_hover_pressed_color", normal);
                button.AddThemeColorOverride("font_focus_color", normal);
            }
            if (Shape != Kind.Navigation) return;
            button.AddThemeColorOverride(Icon, normal);
            button.AddThemeColorOverride(HoverIcon, lit);
            button.AddThemeColorOverride(PressedIcon, Ui.Colour("text.accent"));
        }

        private string NormalToken() => Shape switch
        {
            Kind.Group => "text.accent_dim",
            Kind.Navigation => Primary ? "text.accent" : "text.body_soft",
            Kind.Tab => Primary ? "text.accent" : "text.muted",
            Kind.Switch => Primary ? "button.text_hover" : "text.muted",
            _ => Primary ? "button.text_hover" : "button.text"
        };
    }

    private static void ApplyLamp(Button button, bool primary)
    {
        if (!button.HasMeta(Lamp)) button.SetMeta(Lamp, true);
        button.Icon = AtlasSurfaceSkin.ToggleLamp(primary);
        if (!button.HasMeta("lamp_wired"))
        {
            button.SetMeta("lamp_wired", true);
            button.Toggled += on => { if (GodotObject.IsInstanceValid(button)) DealOrForceGame.StyleButton(button, on); };
        }
        if (!button.HasMeta("lamp_room") && button.CustomMinimumSize.X > 0)
        {
            button.SetMeta("lamp_room", true);
            button.CustomMinimumSize += new Vector2(20, 0);
        }
        button.AddThemeConstantOverride("icon_max_width", 16);
        button.AddThemeConstantOverride("h_separation", 6);
        button.AddThemeColorOverride(Icon, Colors.White);
        button.AddThemeColorOverride(HoverIcon, Colors.White);
        button.AddThemeColorOverride(PressedIcon, Colors.White);
        button.AddThemeColorOverride("icon_hover_pressed_color", Colors.White);
        button.AddThemeColorOverride("icon_focus_color", Colors.White);
    }

    private static void ApplyPictogram(Button button)
    {
        if (button.GetMeta(Army, false).AsBool())
        {
            // Avoid tinting authored gold artwork twice.
            var sprite = button.GetMeta("army_icon_sprite").AsString();
            button.AddThemeColorOverride(Icon, CampaignChromeRenderer.ArtColour(sprite, "text.accent_dim"));
            button.AddThemeColorOverride(HoverIcon, CampaignChromeRenderer.ArtColour(sprite, "text.accent"));
            button.AddThemeColorOverride(PressedIcon, CampaignChromeRenderer.ArtColour(sprite, "button.text_pressed"));
            button.AddThemeColorOverride("icon_disabled_color", CampaignChromeRenderer.ArtColour(sprite, "button.text_disabled"));
        }
        if (!button.HasMeta(Music)) return;
        button.AddThemeColorOverride(Icon, Ui.Colour("text.accent_dim"));
        button.AddThemeColorOverride(HoverIcon, Ui.Colour("text.accent"));
        button.AddThemeColorOverride(PressedIcon, Ui.Colour("button.text_pressed"));
    }
}
