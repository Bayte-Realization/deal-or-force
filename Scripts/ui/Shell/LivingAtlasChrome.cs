// SPDX-License-Identifier: GPL-3.0-only
using System;
using Godot;

namespace DealOrForce;

/// <summary>Living Atlas: an opt-in material pass for the active campaign shell, not a graphics preset.</summary>
internal static class LivingAtlasChrome
{
    internal static readonly bool Enabled =
        System.Environment.GetEnvironmentVariable("DOF_LIVING_ATLAS") == "1" ||
        Array.IndexOf(OS.GetCmdlineUserArgs(), "--living-atlas") >= 0;

    internal static readonly Color Shell = Color.FromHtml("#181D23");
    internal static readonly Color Divider = Color.FromHtml("#414D56");
    internal static readonly Color Edge = Color.FromHtml("#657A80");
    internal static readonly Color Text = Color.FromHtml("#EDF2F2");
    internal static readonly Color SecondaryText = Color.FromHtml("#BAC7CC");
    internal static readonly Color Accent = Color.FromHtml("#8BC8C5");
    internal static readonly Color Hover = Color.FromHtml("#2A363D");
    internal static readonly Color Pressed = Color.FromHtml("#17282E");
    internal static readonly Color Selected = Color.FromHtml("#233D41");

    internal static StyleBoxFlat Tile(Color bg, Color edge, float padX = 0, float padY = 0)
    {
        var tile = new StyleBoxFlat { BgColor = bg, BorderColor = edge };
        tile.SetBorderWidthAll(1);
        tile.SetCornerRadiusAll(2);
        tile.ContentMarginLeft = tile.ContentMarginRight = padX;
        tile.ContentMarginTop = tile.ContentMarginBottom = padY;
        return tile;
    }
}
