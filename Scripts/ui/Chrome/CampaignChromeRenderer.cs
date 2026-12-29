using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;
using PanelSurface = DealOrForce.DealOrForceGame.PanelSurface;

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

    private static (string Sprite, string Shipped, bool Strip) PanelSpriteAsset(PanelSurface surface)
    {
        var command = surface is DealOrForceGame.PanelSurface.Command or DealOrForceGame.PanelSurface.CommandStrip;
        var strip = surface == DealOrForceGame.PanelSurface.CommandStrip;
        var sprite = strip ? "panel_command_strip" : command ? "panel_command_frame" : "panel_dossier";
        return (sprite, $"res://game/gfx/interface/panels/{sprite}.png", strip);
    }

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

    private static StyleBox ButtonPlate(bool primary, int state, bool narrow)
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

    internal static StyleBox ButtonStyle(bool primary, int state, bool narrow, bool rounded)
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

    internal static void DressPanel(PanelContainer panel, PanelSurface surface, bool stock, bool plate)
    {
        if (plate)
        {
            ChromePlateArt.AttachSurfaceTexture(panel, "linen", .30f);
            return;
        }
        bool command = surface is PanelSurface.Command or PanelSurface.CommandStrip;
        var finish = AtlasSurfaceSkin.Attach(panel, command ? AtlasSurfaceSkin.Level.Instrument : AtlasSurfaceSkin.Level.Document);
        if (finish is not null && stock) finish.Visible = false;
        var paper = surface == PanelSurface.Modal ? "slate" : "laid_paper";
        ChromePlateArt.AttachSurfaceTexture(panel, command ? "blueprint" : paper);
        panel.Resized += panel.QueueRedraw;
        panel.Draw += () => DrawPanelHighlight(panel, surface == PanelSurface.Modal);
    }

    private static void DrawPanelHighlight(PanelContainer panel, bool modal)
    {
        if (panel.Size.X <= 8f || panel.HasMeta(MaterialStyles.MaterialMeta)) return;
        var top = Ui.Colour("text.body", modal ? .055f : .035f);
        var clear = top with { A = 0f };
        var fall = MathF.Min(panel.Size.Y * .45f, 260f);
        var right = panel.Size.X - 1f;
        panel.DrawPolygon(
            new[] { new Vector2(1f, 1f), new Vector2(right, 1f), new Vector2(right, fall), new Vector2(1f, fall) },
            new[] { top, top, clear, clear });
        panel.DrawLine(new Vector2(4f, 1.5f), new Vector2(panel.Size.X - 4f, 1.5f),
            Ui.Colour(modal ? "button.primary_border" : "text.body", modal ? .16f : .08f), 1f, true);
    }

    internal static StyleBox PanelStyle(PanelSurface surface, bool inCampaign, out bool stock, out bool plate)
    {
        var (sprite, shipped, strip) = PanelSpriteAsset(surface);
        var path = SpriteCatalog.TextureOf(sprite, shipped);
        stock = path.Equals(shipped, StringComparison.OrdinalIgnoreCase);
        plate = stock && inCampaign && surface is PanelSurface.Dossier or PanelSurface.Modal;
        if (stock)
        {
            var pad = surface == PanelSurface.Modal ? 8 : 4;
            if (plate) return DealOrForceGame.SharedChromeKit.NineSlice("plate_brass_9s", 16,
                pad, pad, pad, pad, "shell.body_top", "shell.brass_hi", 3);
            return MenuChromeTheme.ModalPlateBox(strip ? 6 : pad, pad);
        }
        return CustomPanel(surface, sprite, shipped);
    }

    private static StyleBox CustomPanel(PanelSurface surface, string sprite, string shipped)
    {
        var strip = surface == PanelSurface.CommandStrip;
        var command = surface == PanelSurface.Command;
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

    // The same names are looked up on thousands of controls when a language changes.
    private static readonly StringName Source = LocSourceMeta, Applied = LocAppliedMeta,
        Upper = LocUpperMeta, Hint = LocHintMeta, Tip = LocTipMeta, AppliedTip = LocTipAppliedMeta,
        Tab = "loc_tab", Heading = "loc_tip_heading", MapToggle = "loc_map_toggle";

    public static void RefreshLocalisedTextTree(Node node)
    {
        if (node is Control control) RefreshCaptions(control);
        if (node.GetChildCount() == 0) return;
        // A translation may rebuild a list. Keep the snapshot for non-leaves.
        foreach (var child in node.GetChildren()) RefreshLocalisedTextTree(child);
    }

    private static void RefreshCaptions(Control control)
    {
        if (control.HasMeta(Tab) && control.GetParent() is TabContainer tabs)
            tabs.SetTabTitle(tabs.GetTabIdxFromControl(control), Loc.Get(control.GetMeta(Tab).AsString()));
        if (control.HasMeta(Source)) RefreshOwnCaption(control);
        if (control is LineEdit field && field.HasMeta(Hint))
            field.PlaceholderText = Loc.Get(field.GetMeta(Hint).AsString());
        if (control.HasMeta(Tip)) RefreshHint(control);
    }

    // Retain the shared word as the source. A mod may translate only that word,
    // and the preferred short label may change when the player switches language.
    public static void UseMapToggleCaption(Button button)
    {
        button.SetMeta(MapToggle, true);
        RefreshOwnCaption(button);
    }

    private static string MapToggleKey(string caption)
    {
        var compact = "map.toggle." + caption;
        if (Local(compact)) return compact;
        if (caption == "BUILDINGS" && Local("map.toggle.BUILDING")) return "map.toggle.BUILDING";
        if (Local(caption)) return caption;
        return Loc.RawText(compact) is null ? caption : compact;

        static bool Local(string key) => Loc.TextIn(Loc.Language, key) is { Length: > 0 };
    }

    private static string CaptionText(Control control)
    {
        var source = control.GetMeta(Source).AsString();
        if (!control.HasMeta(MapToggle)) return Loc.Get(source);
        control.AccessibilityName = Loc.Get(source);
        return Loc.Get(MapToggleKey(source));
    }

    private static bool HasOwnCaption(Control control)
    {
        var current = control switch { Button b => b.Text, Label l => l.Text, _ => null };
        // A live value or mod may have replaced the authored caption.
        return current is not null && (!control.HasMeta(Applied) || current == control.GetMeta(Applied).AsString());
    }

    private static void RefreshOwnCaption(Control control)
    {
        if (!HasOwnCaption(control)) return;
        var translated = CaptionText(control);
        if (control.HasMeta(Upper)) translated = translated.ToUpper(Loc.Culture);

        if (control is Button button)
        {
            button.Text = translated;
            if (button.HasMeta("icon_caption_minimum")) ReserveButtonIconSpace(button);
        }
        else if (control is Label label) label.Text = translated;
        control.SetMeta(Applied, translated);
    }

    private static void RefreshHint(Control control)
    {
        if (control.HasMeta(AppliedTip) && control.TooltipText != control.GetMeta(AppliedTip).AsString()) return;
        var help = Loc.Get(control.GetMeta(Tip).AsString());
        if (control.HasMeta(Heading)) help = Loc.Get(control.GetMeta(Heading).AsString()) + "\n" + help;
        control.TooltipText = Ui.Tip(help);
        control.SetMeta(AppliedTip, control.TooltipText);
    }
}
