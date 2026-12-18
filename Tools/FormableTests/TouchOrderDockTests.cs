using System;
using DealOrForce.Simulation.Shell;

internal static class TouchOrderDockTests
{
    [TestSuite("--touch-order-dock-only", Order = 3425, IncludeInDefaultRun = false,
        Description = "Keep the region footer and all touch orders usable across drawer, inset and viewport changes.")]
    public static void Run()
    {
        // Lipetsk and a 14-division selection. The old centred bar covered
        // 39 by 72 pixels of the visible card, including the Recruit button.
        var card = new ShellRect(102, 79, 296, 435);
        var old = new ShellRect(359, 442, 608, 142);
        Require(card.Intersects(old), "reported Android overlap reproduced");
        var phone = ShellLayout.ForViewport(1280, 591, touchMode: true);
        var placed = ShellPlanningDock.TouchOrders(phone, card, phone.Strip, true,
            false, false, false, false, old.H, 360f);
        Require(placed.Orders.X >= 408 && placed.Orders.W >= old.W && placed.Side == card &&
            placed.Orders.H == old.H && !placed.Orders.Intersects(card), "Lipetsk footer stays usable");

        var narrow = ShellLayout.ForViewport(1024, 620, touchMode: true);
        var stacked = ShellPlanningDock.TouchOrders(narrow, narrow.LeftPanel, narrow.Strip, true,
            false, false, true, false, 231f, 360f);
        Require(stacked.Side.H >= 220 && stacked.Side.Bottom <= stacked.Orders.Y - 10 &&
            stacked.Orders.W >= 360 && !stacked.Orders.Intersects(narrow.MapBar),
            "narrow layers drawer keeps the footer above three rows of orders");

        foreach (var (w, h, sl, st, sr, sb) in new[]
        {
            (1280, 591, 0, 0, 0, 0), (1280, 591, 52, 4, 12, 16),
            (1559, 720, 56, 0, 0, 0), (1280, 720, 0, 0, 0, 0),
            (1733, 800, 64, 0, 16, 36), (2340, 1080, 88, 0, 24, 48)
        })
        foreach (bool war in new[] { false, true })
        {
            var profile = ShellLayout.ForViewport(w, h, war, true, sl, st, sr, sb);
            var dock = ShellPlanningDock.ComputeDock(profile, true);
            foreach (var panel in new[] { "none", "country", "reports", "layers", "armies" })
            foreach (var height in new[] { 115f, 173f, 231f })
            {
                var (side, tabs, orders) = ShellPlanningDock.TouchOrders(profile, dock.LeftPanel, dock.BottomStrip,
                    true, panel == "country", panel == "reports", panel == "layers", panel == "armies", height, 360);
                var test = $"{w}x{h} {panel} {height} war={war}";
                foreach (var area in new[] { side, tabs, orders })
                    Require(area.Inside(w - sr, h - sb) && area.X >= sl && area.Y >= st, test + " safe area");
                Require(!side.Intersects(orders) && !side.Intersects(tabs) && !tabs.Intersects(orders) &&
                    !tabs.Intersects(profile.DatePlate) && !tabs.Intersects(profile.TouchModeBar), test + " separate controls");
                Require(orders.H == height && orders.W >= 360 && tabs.H >= 62 &&
                    side.W == dock.LeftPanel.W && side.H >= 220, test + " retained targets");
                if (panel == "layers")
                    Require(!orders.Intersects(profile.MapBar) && !orders.Intersects(ShellLayout.MinimapRect(profile)),
                        test + " clear of map controls");
                if (panel == "reports") Require(!orders.Intersects(profile.AlertColumn), test + " clear of reports");
                if (panel == "armies") Require(!orders.Intersects(dock.BottomStrip), test + " clear of selection strip");
            }
            var restored = ShellPlanningDock.TouchOrders(profile, dock.LeftPanel, dock.BottomStrip,
                false, false, false, false, false, 115f, 360f);
            Require(restored.Orders.W == 740f && MathF.Abs(restored.Orders.X -
                (profile.TopPlate.X + 10f + profile.DatePlate.Right - 740f) / 2f) <= .51f,
                "closing a side panel restores the centred orders");
        }
        Console.WriteLine("PASS 14-unit Lipetsk case and 180 touch drawer layouts");
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Touch orders: " + detail);
    }
}
