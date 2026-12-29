using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>Read-only companion to a disabled action. The button never owns the order callback.
/// Only strings go into the sheet, so closing it cannot resubmit an order or change selection.</summary>
internal static class BlockedActionHelp
{
    internal readonly record struct Issue(string Reason, string Hint);

    internal static Button Why(string name, string action, int height, Action<Button> inspect)
    {
        var button = new Button
        {
            Name = name, CustomMinimumSize = new Vector2(0, height),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.All
        };
        LabelButton(button, action);
        Style(button, height >= 44 ? 16 : 14);
        button.Pressed += () => inspect(button);
        return button;
    }

    internal static void LabelButton(Button button, string action)
    {
        button.Text = Loc.Get("blocked.why");
        button.AccessibilityName = Loc.Format("blocked.explain", action);
        button.TooltipText = Ui.Tip(button.AccessibilityName);
    }

    private static void Style(Button button, int size)
    {
        button.AddThemeFontOverride("font", PresentationFonts.For("shell.sans"));
        button.AddThemeFontSizeOverride("font_size", Ui.Text(size));
        button.AddThemeColorOverride("font_color", Ui.Colour("shell.brass_hi"));
        button.AddThemeColorOverride("font_hover_color", Ui.Colour("shell.paper"));
        button.AddThemeStyleboxOverride("normal", Ui.ChromeBox("shell.well_top", 1f, "shell.brass_dim", padX: 9));
        button.AddThemeStyleboxOverride("hover", Ui.ChromeBox("shell.plate_hover", 1f, "shell.brass_hi", padX: 9));
        button.AddThemeStyleboxOverride("pressed", Ui.ChromeBox("shell.plate_bottom", 1f, "shell.brass_hi", padX: 9));
    }

    internal static void Show(Button source, string heading, string subject, string price, IReadOnlyList<Issue> issues)
    {
        if (!source.IsVisibleInTree() || issues.Count == 0) return;
        var host = source.GetTree().CurrentScene;
        if (host is null || host.GetNodeOrNull<Window>("BlockedActionHelp") is { Visible: true }) return;
        var screen = source.GetViewportRect().Size;
        int width = Math.Min(530, (int)screen.X - 36);
        bool touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        int size = Ui.Text(touch ? 17 : 16);
        var window = new Window
        {
            Name = "BlockedActionHelp", Title = heading, Visible = false, Exclusive = true,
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
            if (input is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape }) return;
            window.SetInputAsHandled();
            Close();
        };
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
            Name = "BlockedActionTitle", Text = heading, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            VerticalAlignment = VerticalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        title.AddThemeFontOverride("font", PresentationFonts.For("shell.serif_semibold"));
        title.AddThemeFontSizeOverride("font_size", size + 4);
        title.AddThemeColorOverride("font_color", Ui.Colour("shell.brass_hi"));
        header.AddChild(title);
        var close = new Button
        {
            Name = "CloseBlockedActionHelp", Text = "×", AccessibilityName = Loc.Get("Close"),
            CustomMinimumSize = new Vector2(44, 44), MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        Style(close, 24);
        close.Pressed += Close;
        header.AddChild(close);

        var scroll = new ScrollContainer
        {
            Name = "BlockedActionScroll", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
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
        AddDetailRow(subject, "BlockedActionSubject", "shell.paper", size + 1);
        AddDetailRow(price, "BlockedActionPrice", "shell.paper_muted", size);
        for (int i = 0; i < issues.Count; i++)
        {
            var rule = new ColorRect { CustomMinimumSize = new Vector2(0, 1), Color = Ui.Colour("shell.brass_dim") };
            rows.AddChild(rule);
            height += 8;
            AddDetailRow(issues[i].Reason, "BlockedActionReason" + i, "shell.brass_hi", size);
            AddDetailRow(issues[i].Hint, "BlockedActionHint" + i, "shell.paper", size);
        }
        if (touch) TouchScrollController.EnsureInstalled(window);
        window.PopupCentered(new Vector2I(width, Math.Min((int)screen.Y - 56, height)));
    }
}
