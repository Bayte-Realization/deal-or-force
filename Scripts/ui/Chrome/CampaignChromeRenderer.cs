using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Shared Draft A panel/button chrome styles, texture surfaces, arrival tweens,
/// and localized tree traversal helpers extracted from <see cref="DealOrForceGame"/>.
/// </summary>
internal static class CampaignChromeRenderer
{
    public const string LocSourceMeta = "loc_source";
    public const string LocAppliedMeta = "loc_applied";
    public const string LocUpperMeta = "loc_upper";
    public const string LocHintMeta = "loc_hint";
    public const string LocTipMeta = "loc_tip";
    public const string LocTipAppliedMeta = "loc_tip_applied";

    private static readonly Dictionary<(bool, int, bool), StyleBox> ButtonPlates = new();

    static CampaignChromeRenderer() => InterfaceSkin.Changed += () => ButtonPlates.Clear();

    public static (string Sprite, string Shipped, bool Strip) PanelSpriteAsset(DealOrForceGame.PanelSurface surface)
    {
        var command = surface is DealOrForceGame.PanelSurface.Command or DealOrForceGame.PanelSurface.CommandStrip;
        var strip = surface == DealOrForceGame.PanelSurface.CommandStrip;
        var sprite = strip ? "panel_command_strip" : command ? "panel_command_frame" : "panel_dossier";
        return (sprite, $"res://game/gfx/interface/panels/{sprite}.png", strip);
    }

    public static bool IsShellPlate(DealOrForceGame.PanelSurface surface, bool inCampaign) =>
        inCampaign && surface is DealOrForceGame.PanelSurface.Dossier or DealOrForceGame.PanelSurface.Modal;

    public static Texture2D Art(string sprite, string shipped) =>
        SpriteCatalog.TextureOf(sprite, shipped) is { Length: > 0 } resolved && ResourceLoader.Exists(resolved)
            ? GD.Load<Texture2D>(resolved)
            : GD.Load<Texture2D>(shipped);

    public static Color ArtColour(string sprite, string token) =>
        SpriteCatalog.TextureOf("icon_" + sprite, "").Length > 0 ? Ui.Colour("button.text_hover") : Ui.Colour(token);

    public static void AnimateArrival(Control panel)
    {
        if (!panel.IsVisibleInTree() || !panel.IsInsideTree()) return;
        if (Ui.Metric("ui.motion", 1f) <= 0f) return;
        if (panel.HasMeta("arrival_tween") && panel.GetMeta("arrival_tween").AsGodotObject() is Tween running && running.IsValid())
            running.Kill();
        panel.Modulate = Ui.Colour("text.bright", 0f);
        var rest = WindowFit.RestingScale(panel);
        panel.PivotOffset = rest < 1f ? Vector2.Zero : panel.Size * 0.5f;
        panel.Scale = new Vector2(rest * 0.985f, rest * 0.985f);
        var tween = panel.CreateTween().SetParallel().SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic);
        tween.TweenProperty(panel, "modulate:a", 1f, 0.14f);
        tween.TweenProperty(panel, "scale", new Vector2(rest, rest), 0.16f);
        panel.SetMeta("arrival_tween", tween);
    }

    public static VBoxContainer PanelRows(PanelContainer panel, int horizontal, int vertical, int separation)
    {
        if (InterfaceScale.CompactCanvas)
        {
            horizontal = (int)MathF.Round(horizontal * 0.67f);
            vertical = (int)MathF.Round(vertical * 0.6f);
            separation = Math.Min(separation, 7);
        }
        var margin = new MarginContainer();
        margin.AddThemeConstantOverride("margin_left", horizontal);
        margin.AddThemeConstantOverride("margin_right", horizontal);
        margin.AddThemeConstantOverride("margin_top", vertical);
        margin.AddThemeConstantOverride("margin_bottom", vertical);
        panel.AddChild(margin);

        var rows = new VBoxContainer();
        rows.AddThemeConstantOverride("separation", separation);
        margin.AddChild(rows);
        return rows;
    }

    public static VBoxContainer ScrollingRowsIn(VBoxContainer rows, string name)
    {
        var scroll = new ScrollContainer
        {
            Name = name + "Scroll",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        rows.AddChild(scroll);
        var content = new VBoxContainer { Name = name + "ScrollRows", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        content.AddThemeConstantOverride("separation", rows.GetThemeConstant("separation"));
        scroll.AddChild(content);
        return content;
    }

    public static VBoxContainer ScrollablePanelRows(PanelContainer panel, int horizontal, int vertical, int separation)
    {
        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            FollowFocus = true
        };
        scroll.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        panel.AddChild(scroll);

        var margin = new MarginContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        margin.AddThemeConstantOverride("margin_left", horizontal);
        margin.AddThemeConstantOverride("margin_right", horizontal);
        margin.AddThemeConstantOverride("margin_top", vertical);
        margin.AddThemeConstantOverride("margin_bottom", vertical);
        scroll.AddChild(margin);

        var rows = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(320, 0)
        };
        rows.AddThemeConstantOverride("separation", separation);
        margin.AddChild(rows);
        return rows;
    }

    public static MarginContainer Margin(Container parent, int horizontal, int vertical)
    {
        var margin = new MarginContainer();
        margin.AddThemeConstantOverride("margin_left", horizontal);
        margin.AddThemeConstantOverride("margin_right", horizontal);
        margin.AddThemeConstantOverride("margin_top", vertical);
        margin.AddThemeConstantOverride("margin_bottom", vertical);
        parent.AddChild(margin);
        return margin;
    }

    public static void ReserveButtonIconSpace(Button button)
    {
        var caption = button.GetThemeFont("font").GetStringSize(button.Text,
            fontSize: button.GetThemeFontSize("font_size")).X;
        var padding = button.GetThemeStylebox("normal").GetMinimumSize().X;
        button.CustomMinimumSize = new Vector2(Mathf.Ceil(caption + padding +
            button.GetThemeConstant("icon_max_width") + button.GetThemeConstant("h_separation")),
            button.CustomMinimumSize.Y);
    }

    public static StyleBox ButtonPlate(bool primary, int state, bool narrow)
    {
        if (ButtonPlates.TryGetValue((primary, state, narrow), out var cached)) return cached;
        var pad = narrow ? 4 : 12;
        if (DealOrForceGame.SharedChromeKit.NineSlice(primary ? "button_brass_cta_9s" : "button_umber_9s", 8, pad, 4, pad, 4,
                "shell.plate_bottom", "shell.engrave", 3) is not StyleBoxTexture source) return null;
        var face = (StyleBoxTexture)source.Duplicate();
        face.ModulateColor = state switch
        {
            1 => Ui.Colour("shell.highlight"),
            2 => Ui.Colour("shell.paper_muted"),
            3 => Ui.Colour("shell.paper", 0.55f),
            _ => Ui.Colour("shell.paper")
        };
        ButtonPlates[(primary, state, narrow)] = face;
        return face;
    }

    public static StyleBox ButtonStyle(bool primary, int state, bool iconOnly = false, bool narrow = false, bool rounded = false)
    {
        if (!rounded && ButtonPlate(primary, state, narrow) is { } plate) return plate;
        var fill = Ui.Colour(state switch
        {
            1 => primary ? "button.primary_fill_hover" : "button.fill_hover",
            2 => primary ? "button.primary_fill_pressed" : "button.fill_pressed",
            3 => "button.fill_disabled",
            _ => primary ? "button.primary_fill" : "button.fill"
        });
        var edge = primary && state == 3
            ? Ui.Colour("button.primary_border", 0.38f)
            : Ui.Colour(state switch
            {
                1 => "button.border_hover",
                2 => "button.border_pressed",
                3 => "button.border_disabled",
                _ => primary ? "button.primary_border" : "button.border"
            });
        var style = new StyleBoxFlat
        {
            BgColor = fill,
            BorderColor = edge,
            ContentMarginLeft = narrow ? 4 : 12,
            ContentMarginRight = narrow ? 4 : 12,
            ContentMarginTop = 4,
            ContentMarginBottom = 4
        };
        style.SetBorderWidthAll(1);
        style.SetCornerRadiusAll(rounded ? 8 : 3);
        return InstrumentMaterials.Face(style, state == 2, state == 3);
    }

    public static StyleBox PanelStyle(DealOrForceGame.PanelSurface surface, bool inCampaign, StyleBox fallbackShellPlate)
    {
        var command = surface is DealOrForceGame.PanelSurface.Command or DealOrForceGame.PanelSurface.CommandStrip;
        var (sprite, shipped, strip) = PanelSpriteAsset(surface);
        var path = SpriteCatalog.TextureOf(sprite, shipped);
        if (path.Equals(shipped, StringComparison.OrdinalIgnoreCase))
        {
            var padX = strip ? 6 : surface == DealOrForceGame.PanelSurface.Modal ? 8 : 4;
            var padY = strip ? 4 : surface == DealOrForceGame.PanelSurface.Modal ? 8 : 4;
            if (IsShellPlate(surface, inCampaign)) return fallbackShellPlate;
            return MenuChromeTheme.ModalPlateBox(padX, padY);
        }
        var textureMargin = strip ? 20f : command ? 48f : 28f;
        var contentHorizontal = strip ? 6f : command ? 28f : surface == DealOrForceGame.PanelSurface.Modal ? 14f : 6f;
        var contentVertical = strip ? 4f : command ? 22f : surface == DealOrForceGame.PanelSurface.Modal ? 12f : 4f;
        return new StyleBoxTexture
        {
            Texture = Art(sprite, shipped),
            TextureMarginLeft = textureMargin,
            TextureMarginTop = textureMargin,
            TextureMarginRight = textureMargin,
            TextureMarginBottom = textureMargin,
            ContentMarginLeft = contentHorizontal,
            ContentMarginTop = contentVertical,
            ContentMarginRight = contentHorizontal,
            ContentMarginBottom = contentVertical
        };
    }

    public static void RefreshLocalisedTextTree(Node node)
    {
        if (node is Control page && page.HasMeta("loc_tab") && page.GetParent() is TabContainer tabs)
            tabs.SetTabTitle(tabs.GetTabIdxFromControl(page), Loc.Get(page.GetMeta("loc_tab").AsString()));
        if (node.HasMeta(LocSourceMeta))
        {
            var source = node.GetMeta(LocSourceMeta).AsString();
            var applied = node.HasMeta(LocAppliedMeta) ? node.GetMeta(LocAppliedMeta).AsString() : null;
            var translated = Loc.Get(source);
            if (node.HasMeta(LocUpperMeta)) translated = translated.ToUpper(Loc.Culture);

            switch (node)
            {
                case Button button when applied is null || button.Text == applied:
                    button.Text = translated;
                    if (button.HasMeta("icon_caption_minimum")) ReserveButtonIconSpace(button);
                    node.SetMeta(LocAppliedMeta, translated);
                    break;
                case Label label when applied is null || label.Text == applied:
                    label.Text = translated;
                    node.SetMeta(LocAppliedMeta, translated);
                    break;
            }
        }
        if (node is LineEdit field && node.HasMeta(LocHintMeta))
            field.PlaceholderText = Loc.Get(node.GetMeta(LocHintMeta).AsString());
        if (node is Control control && node.HasMeta(LocTipMeta))
        {
            var applied = node.HasMeta(LocTipAppliedMeta) ? node.GetMeta(LocTipAppliedMeta).AsString() : null;
            if (applied is null || control.TooltipText == applied)
            {
                var help = Loc.Get(node.GetMeta(LocTipMeta).AsString());
                control.TooltipText = Ui.Tip(node.HasMeta("loc_tip_heading")
                    ? Loc.Get(node.GetMeta("loc_tip_heading").AsString()) + "\n" + help : help);
                node.SetMeta(LocTipAppliedMeta, control.TooltipText);
            }
        }
        foreach (var child in node.GetChildren()) RefreshLocalisedTextTree(child);
    }
}
