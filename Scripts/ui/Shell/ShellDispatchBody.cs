// SPDX-License-Identifier: GPL-3.0-only
using System;
using Godot;

namespace DealOrForce;

/// <summary>Headline and optional lead between the clipping's timer and territory links.</summary>
internal sealed class ShellDispatchBody
{
    private readonly Label _headline;
    private readonly Label _lead;

    internal ShellDispatchBody(ShellContext context, VBoxContainer column, DispatchPrintView print)
    {
        _headline = CreateLabel(context.Font("shell.serif_bold"), "shell.ink", 3);
        _lead = CreateLabel(context.Font("shell.serif"), "shell.ink_muted", 2);
        Fit(compact: false);
        column.AddChild(_headline);
        column.AddChild(_lead);
        print.Include(_headline, DispatchPrintView.Type.Headline);
        print.Include(_lead, DispatchPrintView.Type.Body);
    }

    private static Label CreateLabel(Font font, string ink, int lines)
    {
        var label = new Label
        {
            Text = "",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MaxLinesVisible = lines,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        label.AddThemeFontOverride("font", font);
        label.AddThemeConstantOverride("line_spacing", 0);
        label.AddThemeColorOverride("font_color", Ui.Colour(ink));
        return label;
    }

    internal void Fit(bool compact)
    {
        _headline.AddThemeFontSizeOverride("font_size", Ui.Text(compact ? 15 : 17));
        _lead.AddThemeFontSizeOverride("font_size", Ui.Text(compact ? 12 : 13));
    }

    internal void Present(string text)
    {
        var splitAt = text.IndexOf(". ", StringComparison.Ordinal);
        var hasLead = splitAt > 12 && splitAt < text.Length - 6;
        _headline.Text = hasLead ? text[..splitAt] : text;
        _lead.Text = hasLead ? text[(splitAt + 2)..] : "";
        _lead.Visible = hasLead;
    }
}
