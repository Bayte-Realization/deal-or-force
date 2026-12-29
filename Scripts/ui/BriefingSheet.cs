// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>A read-only sheet. The popup retains text, never live units or pending commands.</summary>
internal sealed record BriefingSheet(string Key, string Heading, IReadOnlyList<(string Topic, string Text)> Sections)
{
    internal string Summary { get; init; } = "";
    internal string Detail { get; init; } = "";

    internal static void Style(Button button, int size)
    {
        button.AddThemeFontOverride("font", PresentationFonts.For("shell.sans"));
        button.AddThemeFontSizeOverride("font_size", Ui.Text(size));
        button.AddThemeColorOverride("font_color", Ui.Colour("shell.brass_hi"));
        button.AddThemeColorOverride("font_hover_color", Ui.Colour("shell.paper"));
        button.AddThemeStyleboxOverride("normal", Ui.ChromeBox("shell.well_top", 1f, "shell.brass_dim", padX: 9));
        button.AddThemeStyleboxOverride("hover", Ui.ChromeBox("shell.plate_hover", 1f, "shell.brass_hi", padX: 9));
        button.AddThemeStyleboxOverride("pressed", Ui.ChromeBox("shell.plate_bottom", 1f, "shell.brass_hi", padX: 9));
    }

    internal void Show(Control source)
    {
        if (!source.IsVisibleInTree() || Sections.Count == 0) return;
        var host = source.GetTree().CurrentScene;
        if (host is null || host.GetNodeOrNull<Window>(Key + "Help") is { Visible: true }) return;
        var screen = source.GetViewportRect().Size;
        int width = Math.Min(530, (int)screen.X - 36);
        bool touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        int size = Ui.Text(touch ? 17 : 16);
        var window = new Window
        {
            Name = Key + "Help", Title = Heading, Visible = false, Exclusive = true,
            Transient = true, Borderless = true, Unresizable = true
        };
        host.AddChild(window);
        void Close()
        {
            window.Hide();
            window.QueueFree();
        }
        window.CloseRequested += Close;
        window.WindowInput += input =>
        {
            if (input is not InputEventKey { Pressed: true, Echo: false, Keycode: Godot.Key.Escape }) return;
            window.SetInputAsHandled();
            Close();
        };
        var stack = BuildFrame(window, Close, size);
        int height = AddSections(stack, width, size);
        if (touch) TouchScrollController.EnsureInstalled(window);
        window.PopupCentered(new Vector2I(width, Math.Min((int)screen.Y - 56, height)));
    }

    private VBoxContainer BuildFrame(Window window, Action closeSheet, int size)
    {
        var frame = new PanelContainer();
        window.AddChild(frame);
        frame.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        frame.AddThemeStyleboxOverride("panel", Ui.ChromeBox("shell.plate_bottom", 1f, "shell.brass_hi", padX: 16, padY: 14));
        var stack = new VBoxContainer();
        stack.AddThemeConstantOverride("separation", 10);
        frame.AddChild(stack);
        var header = new HBoxContainer();
        stack.AddChild(header);
        var title = new Label
        {
            Name = Key + "Title", Text = Heading, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            VerticalAlignment = VerticalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        title.AddThemeFontOverride("font", PresentationFonts.For("shell.serif_semibold"));
        title.AddThemeFontSizeOverride("font_size", size + 4);
        title.AddThemeColorOverride("font_color", Ui.Colour("shell.brass_hi"));
        header.AddChild(title);
        var close = new Button
        {
            Name = "Close" + Key + "Help", Text = "×", AccessibilityName = Loc.Get("Close"),
            CustomMinimumSize = new Vector2(44, 44), MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        Style(close, 24);
        close.Pressed += closeSheet;
        header.AddChild(close);
        return stack;
    }

    private int AddSections(VBoxContainer stack, int width, int size)
    {
        var scroll = new ScrollContainer
        {
            Name = Key + "Scroll", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        stack.AddChild(scroll);
        var rows = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 7);
        scroll.AddChild(rows);
        int height = 88;
        void AddDetailRow(string text, string name, string colour, int pixels)
        {
            if (text.Length == 0) return;
            var line = new Label
            {
                Name = name, Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            var font = PresentationFonts.For("shell.sans");
            line.AddThemeFontOverride("font", font);
            line.AddThemeFontSizeOverride("font_size", pixels);
            line.AddThemeColorOverride("font_color", Ui.Colour(colour));
            rows.AddChild(line);
            height += 9 + Mathf.CeilToInt(font.GetMultilineStringSize(text, HorizontalAlignment.Left, width - 52, pixels).Y);
        }
        AddDetailRow(Summary, Key + "Subject", "shell.paper", size + 1);
        AddDetailRow(Detail, Key + "Price", "shell.paper_muted", size);
        for (int i = 0; i < Sections.Count; i++)
        {
            var rule = new ColorRect { CustomMinimumSize = new Vector2(0, 1), Color = Ui.Colour("shell.brass_dim") };
            rows.AddChild(rule);
            height += 8;
            AddDetailRow(Sections[i].Topic, Key + "Reason" + i, "shell.brass_hi", size);
            AddDetailRow(Sections[i].Text, Key + "Hint" + i, "shell.paper", size);
        }
        return height;
    }
}
