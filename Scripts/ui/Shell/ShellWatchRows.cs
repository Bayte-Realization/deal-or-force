using System;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

internal sealed partial class ShellAlertColumnView
{
    private float AddWatchRow(ShellOutlinerRow row, bool compact)
    {
        var name = row.RouteKind == "Wars" ? "Watch_" + SafeName(row.TopicKey) : "";
        var button = MakeRowButton(name, MattersTouch ? 44 : compact ? 24 : 28);
        button.Pressed += () =>
        {
            _ctx.PlayCue?.Invoke("ui_select");
            RouteTopic(row.RouteKind, row.TargetId);
        };
        WatchLine.Fill(button, row, compact, _ctx.Font("shell.sans", true));
        _outlinerRows.AddChild(button);
        return button.CustomMinimumSize.Y;
    }
}

/// <summary>Reserve room for the live figure before giving the title its remaining width.</summary>
internal static class WatchLine
{
    public static void Fill(Button button, ShellOutlinerRow row, bool compact, Font font)
    {
        var detailed = row.Detail.Length > 0;
        var size = Ui.Text(compact ? 12 : 13);
        var titleSize = Ui.Text(compact ? 13 : 14);
        var box = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", 0);
        box.Alignment = BoxContainer.AlignmentMode.Center;
        button.AddChild(box);
        box.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        box.OffsetLeft = 5;
        box.OffsetRight = -5;

        var head = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        head.AddThemeConstantOverride("separation", 6);
        head.AddChild(Text(row.Title, font, titleSize, "shell.paper", true));
        head.AddChild(Text(row.Value, font, size, detailed ? "shell.brass_hi" : "shell.paper_muted", false));
        box.AddChild(head);
        var heading = row.Title + " · " + row.Value;
        if (detailed)
        {
            button.Name = "Watch_" + row.TopicKey.Replace(':', '_');
            box.AddChild(Text(row.Detail, font, size, row.Severity == ShellAlertSeverity.Warning
                ? "shell.state.warning_text" : "shell.paper_muted", true));
            box.OffsetBottom = -4;
            var height = Math.Max(compact ? 44 : 48, MathF.Ceiling(font.GetHeight(titleSize) + font.GetHeight(size)) + 8);
            button.CustomMinimumSize = new Vector2(0, height);
            heading += "\n" + row.Detail;
        }
        if (row.Fraction >= 0) Progress(button, row.Fraction);
        button.AccessibilityName = heading;
        button.TooltipText = Ui.Tip(heading + (row.Hint.Length == 0 ? "" : "\n" + row.Hint));
    }

    private static Label Text(string text, Font font, int size, string colour, bool flexible)
    {
        var label = new Label
        {
            Text = text, ClipText = flexible, VerticalAlignment = VerticalAlignment.Center,
            TextOverrunBehavior = flexible ? TextServer.OverrunBehavior.TrimEllipsis : TextServer.OverrunBehavior.NoTrimming,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = flexible ? Control.SizeFlags.ExpandFill : Control.SizeFlags.ShrinkEnd
        };
        label.AddThemeFontOverride("font", font);
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", Ui.Colour(colour));
        return label;
    }

    private static void Progress(Button button, float fraction)
    {
        var track = new ColorRect { Color = Ui.Colour("shell.engrave"), MouseFilter = Control.MouseFilterEnum.Ignore };
        button.AddChild(track);
        track.SetAnchorsPreset(Control.LayoutPreset.BottomWide);
        track.OffsetLeft = 5;
        track.OffsetRight = -5;
        track.OffsetTop = -4;
        track.OffsetBottom = -2;
        var bar = new ColorRect { Name = "Elapsed", Color = Ui.Colour("shell.brass_hi"), MouseFilter = Control.MouseFilterEnum.Ignore };
        track.AddChild(bar);
        bar.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        bar.AnchorRight = Math.Clamp(fraction, 0, 1);
    }
}
