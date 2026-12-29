using System;
using System.Collections.Generic;
using System.Linq;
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
        BriefingSheet.Style(button, height >= 44 ? 16 : 14);
        button.Pressed += () => inspect(button);
        return button;
    }

    internal static void LabelButton(Button button, string action)
    {
        button.Text = Loc.Get("blocked.why");
        button.AccessibilityName = Loc.Format("blocked.explain", action);
        button.TooltipText = Ui.Tip(button.AccessibilityName);
    }

    internal static void Show(Button source, string heading, string subject, string price, IReadOnlyList<Issue> issues) =>
        new BriefingSheet("BlockedAction", heading, issues.Select(issue => (issue.Reason, issue.Hint)).ToArray())
            { Summary = subject, Detail = price }.Show(source);
}
