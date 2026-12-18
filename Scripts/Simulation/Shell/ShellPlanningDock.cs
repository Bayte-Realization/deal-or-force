using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation.Shell;

/// <summary>
/// Pure anti-overlap layout helper for the Army Panel and Battle-Plan Planning Bar across
/// desktop and touch-primary viewports (e.g. Android 2340x1080, 1733x800, 1280x720 with notches).
/// Zero Godot references.
/// </summary>
public static class ShellPlanningDock
{
    private const float DockGap = 10f;
    private const float RightGap = 12f;
    private const float BarStripGap = 10f;
    private const float TopClearance = 8f;
    private const float AlertClearance = 4f;
    private const float MinStripW = 120f;
    private const float MinBarAvailW = 180f;
    private const float MinBarW = 220f;
    private const float CompactBarH = 42f;
    private const float FullBarH = 52f;
    private const float TouchDefaultBarH = 74f;
    private const float TouchCompactWideThreshold = 1400f;
    private const float TouchCompactLeftW = 364f;
    private const float MinLeftW = 240f;
    private const float MinLeftH = 220f;

    // Available width of the docked bar, after safe areas and adjacent panels.
    // Touch needs more space per direct order. The other grids share the same tools.
    public static (int Direct, int Tools) OrderColumns(float width, bool touch) =>
        (width < (touch ? 540f : 475f) ? 2 : 4, width < 520f ? 2 : 3);

    public static ShellDockGeometry ComputeDock(
        ShellLayoutProfile profile,
        bool anyLeftPanelVisible,
        bool fullWorkspaceVisible = false,
        float planningBarDesiredWidth = 520f,
        float planningBarDesiredHeight = 0f)
    {
        var left = ResolveLeftPanel(profile);
        var stripX = anyLeftPanelVisible ? left.Right + DockGap : profile.Strip.X;
        var maxRight = profile.MapBar.X - RightGap;
        var stripW = MathF.Max(MinStripW, maxRight - stripX);
        var strip = new ShellRect(stripX, profile.Strip.Y, stripW, profile.Strip.H);

        var baseBarH = profile.TouchMode
            ? TouchDefaultBarH
            : (profile.Compact ? CompactBarH : FullBarH);
        var wantedBarH = planningBarDesiredHeight > 0f
            ? MathF.Max(baseBarH, planningBarDesiredHeight)
            : baseBarH;

        var pbarBottom = strip.Y - BarStripGap;
        var minTop = MathF.Max(profile.TopPlate.Bottom + TopClearance, profile.NewsCard.Bottom + TopClearance);
        if (profile.TouchModeBar.W > 0f && profile.TouchModeBar.H > 0f)
            minTop = MathF.Max(minTop, profile.TouchModeBar.Bottom + TopClearance);
        var maxBarH = MathF.Max(baseBarH, pbarBottom - minTop);
        var pbarH = MathF.Min(wantedBarH, maxBarH);
        var pbarY = pbarBottom - pbarH;

        var minimap = ShellLayout.MinimapRect(profile);
        var pbarMaxRight = MathF.Min(maxRight, minimap.X - RightGap);
        if (pbarY < profile.AlertColumn.Bottom + AlertClearance)
            pbarMaxRight = MathF.Min(pbarMaxRight, profile.AlertColumn.X - RightGap);

        var pbarX = anyLeftPanelVisible ? left.Right + DockGap : strip.X;
        var pbarMaxW = MathF.Max(MinBarAvailW, pbarMaxRight - pbarX);
        var pbarW = MathF.Min(MathF.Max(MinBarW, planningBarDesiredWidth), pbarMaxW);
        var pbar = new ShellRect(pbarX, pbarY, pbarW, pbarH);

        return new ShellDockGeometry(left, strip, pbar, CompactStripTokens: anyLeftPanelVisible || fullWorkspaceVisible);
    }

    // Touch drawers replace the regular bottom strip. Centre orders on the map
    // until a visible panel requires a shift. In particular, a province dossier
    // survives collapsing the army roster and owns its entire footer.
    public static (ShellRect Side, ShellRect Tabs, ShellRect Orders) TouchOrders(
        ShellLayoutProfile profile, ShellRect side, ShellRect strip, bool hasSide,
        bool navigation, bool reports, bool layers, bool armies, float height, float headerWidth)
    {
        var left = profile.TopPlate.X + DockGap;
        var right = profile.DatePlate.Right;
        var openLeft = hasSide ? side.Right + DockGap : navigation ? side.X : left;
        var tabX = navigation ? openLeft : left;
        var tabY = navigation ? side.Y : profile.DatePlate.Y;
        var tabWidth = MathF.Min(650f, profile.TouchModeBar.X - tabX - DockGap);
        if (tabWidth < 500f)
        {
            tabY = MathF.Max(tabY, profile.DatePlate.Bottom + DockGap);
            tabX = openLeft;
            tabWidth = MathF.Min(570f, right - tabX);
        }
        var tabs = new ShellRect(tabX, tabY, tabWidth, 62f);

        // The touch strip can grow past its authored 46px height to fit
        // 44px tags plus frame and safe margins. Reserve the full bottom row.
        var bottom = armies ? MathF.Min(strip.Y, profile.MapBar.Y) - DockGap : profile.MapBar.Bottom;
        var limit = reports ? profile.AlertColumn.X - DockGap : layers ? profile.MapBar.X - DockGap : right;
        var minimum = MathF.Max(340f, headerWidth);
        // A wide map toolbar can leave too little room for even the header.
        // Lift the orders above it, reserving the minimap and map-mode flyout.
        if (layers && limit - openLeft < MathF.Max(540f, minimum))
        {
            var above = profile.MapBar.Right - (profile.Compact ? 344f : 412f) - DockGap;
            if (above - openLeft >= minimum)
            {
                limit = above;
                bottom = profile.MapBar.Y - DockGap;
            }
        }
        if (hasSide && limit - openLeft < minimum)
        {
            // On a very narrow safe area let the dossier's scrollable body
            // give up height. Keep the footer and every order at touch size.
            side = side with { H = MathF.Min(side.H, MathF.Max(MinLeftH, bottom - height - DockGap - side.Y)) };
            openLeft = navigation ? side.X : left;
        }
        var width = MathF.Min(MathF.Max(740f, minimum), limit - openLeft);
        var centre = MathF.Round((left + limit - width) * .5f);
        var x = Math.Clamp(centre, openLeft, MathF.Max(openLeft, limit - width));
        return (side, tabs, new ShellRect(x, bottom - height, width, height));
    }

    public static ShellRect ResolveLeftPanel(ShellLayoutProfile profile)
    {
        var left = profile.LeftPanel;
        if (!profile.TouchMode) return left;

        var maxBottom = profile.Strip.Y - TopClearance;
        if (left.Bottom > maxBottom)
            left = left with { H = MathF.Max(MinLeftH, maxBottom - left.Y) };

        if (profile.Compact)
        {
            var targetW = profile.ViewportWidth >= TouchCompactWideThreshold
                ? MathF.Max(left.W, TouchCompactLeftW)
                : left.W;
            var rightCap = MathF.Min(profile.NewsCard.X - RightGap, profile.AlertColumn.X - RightGap);
            var cappedW = MathF.Max(MinLeftW, MathF.Min(targetW, rightCap - left.X));
            left = left with { W = cappedW };
        }
        return left;
    }

    public static (IReadOnlyDictionary<string, ShellRect> Rects, IReadOnlyList<string> Overlaps, IReadOnlyList<string> Offscreen)
        AuditTouchDockScenario(
            float width,
            float height,
            bool atWar = true,
            float safeLeft = 0f,
            float safeTop = 0f,
            float safeRight = 0f,
            float safeBottom = 0f,
            float planningBarWidth = 640f,
            float planningBarHeight = 76f)
    {
        var profile = ShellLayout.ForViewport(width, height, atWar, touchMode: true, safeLeft, safeTop, safeRight, safeBottom);
        var dock = ComputeDock(profile, anyLeftPanelVisible: true, fullWorkspaceVisible: false, planningBarWidth, planningBarHeight);
        var rects = new Dictionary<string, ShellRect>(StringComparer.Ordinal)
        {
            ["top_plate"] = profile.TopPlate,
            ["left_rail"] = profile.LeftRail,
            ["corner_node"] = profile.CornerNode,
            ["date_plate"] = profile.DatePlate,
            ["touch_mode_bar"] = profile.TouchModeBar,
            ["alert_column"] = profile.AlertColumn,
            ["map_bar"] = profile.MapBar,
            ["minimap"] = ShellLayout.MinimapRect(profile),
            ["xp_strip"] = ShellLayout.XpStripRect(profile),
            ["bottom_strip"] = dock.BottomStrip,
            ["left_panel"] = dock.LeftPanel,
            ["planning_bar"] = dock.PlanningBar
        };
        var (overlaps, offscreen) = ShellDockRules.CheckRectSet(
            rects,
            profile.ViewportWidth,
            profile.ViewportHeight,
            ignorePair: static (a, b) =>
                (a == "corner_node" && (b == "top_plate" || b == "left_rail")) ||
                (b == "corner_node" && (a == "top_plate" || a == "left_rail")));
        return (rects, overlaps, offscreen);
    }
}
