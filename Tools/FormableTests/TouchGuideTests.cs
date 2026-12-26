using System;
using System.Linq;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;

internal static class TouchGuideTests
{
    [TestSuite("--touch-guide-only", Order = 3591, IncludeInDefaultRun = false,
        Description = "Touch help in the campaign header and army drawers, notches, language and mode transitions.")]
    public static void Run()
    {
        var profiles = new[]
        {
            ShellLayout.ForViewport(1280, 720, touchMode: true),
            ShellLayout.ForViewport(1280, 720, true, true, 56, 12, 24, 8),
            ShellLayout.ForViewport(1440, 720, true, true, 72, 16, 32, 12),
            ShellLayout.ForViewport(1560, 720, touchMode: true),
            ShellLayout.ForViewport(1920, 1080, true, true),
            ShellLayout.ForViewport(2400, 1080, true, true, 88, 24, 40, 16)
        };
        foreach (var p in profiles)
        {
            var xp = ShellLayout.XpStripRect(p);
            foreach (var navigation in new[] { true, false })
            foreach (var pinned in new[] { true, false })
            {
                var tabs = ShellPlanningDock.TouchOrders(p, p.LeftPanel, p.Strip, true,
                    navigation, false, false, false, 128, 300).Tabs;
                var guide = TouchGuideLayout.Fit(p, xp, navigation, pinned);
                var key = $"{p.ViewportWidth}x{p.ViewportHeight} inset={p.TopPlate.X} nav={navigation} pinned={pinned}";
                var items = pinned ? new[] { guide.Toggle, guide.Next, guide.Hint } : new[] { guide.Toggle, guide.Hint };
                var fixedRows = new[] { p.DatePlate, p.TouchModeBar, p.LeftPanel, p.NewsCard, p.FullWorkspace, tabs };
                Check(items.All(r => r.Inside(p.ViewportWidth, p.ViewportHeight) && r.X >= p.TopPlate.X &&
                    r.Y >= p.TopPlate.Y && (!navigation || !r.Intersects(xp) && !r.Intersects(p.TopPlate)) &&
                    !fixedRows.Any(r.Intersects) && items.Count(r.Intersects) == 1), key + " clears the other controls");
                Check(guide.Toggle.W >= 44 && guide.Toggle.H >= 44 && guide.Next.W >= 44 && guide.Next.H >= 44 &&
                    guide.Hint.W >= 136 && guide.Hint.H >= 22, key + " preserves both targets and the message");
                if (pinned)
                    Check(guide.Toggle == TouchGuideLayout.Fit(p, xp, navigation, false).Toggle,
                        key + " opening the guide keeps the same close target");
            }
        }

        foreach (var p in new[] { ShellLayout.ForViewport(1080, 600, true, true),
            ShellLayout.ForViewport(1080, 600, true, true, 56, 12, 24, 8) })
        {
            var xp = ShellLayout.XpStripRect(p);
            var map = TouchGuideLayout.Fit(p, xp, navigation: true, pinned: true);
            Check(TouchGuideLayout.NeedsMapRow(p, xp) && map.Hint.W >= 136 &&
                new[] { map.Toggle, map.Next, map.Hint }.All(r => r.Y > xp.Bottom &&
                    !r.Intersects(p.NewsCard) && !r.Intersects(p.LeftRail) && r.Inside(p.ViewportWidth, p.ViewportHeight)),
                "maximum interface size leaves space below XP on the open map");
            var tabs = ShellPlanningDock.TouchOrders(p, p.LeftPanel, p.Strip, true, false, false, false, false, 128, 300).Tabs;
            var army = TouchGuideLayout.Fit(p, xp, navigation: false, pinned: true);
            Check(army.Hint.W >= 136 && army.Hint.H >= 22 &&
                new[] { army.Toggle, army.Next, army.Hint }.All(r => !r.Intersects(tabs) && !r.Intersects(p.LeftPanel) &&
                    !r.Intersects(p.TouchModeBar) && r.Inside(p.ViewportWidth, p.ViewportHeight)),
                "when narrow army tabs move down, help occupies the vacant header");
        }

        var names = new[] { "first", "hold", "roster", "scroll", "draft", "cancel", "series", "pause", "selected",
            "selected.paused", "route", "no_army", "open", "close", "next" };
        foreach (var name in names)
        {
            var key = "mobile.guide." + name;
            var en = Loc.TextIn("english", key);
            var ru = Loc.TextIn("russian", key);
            Check(en != key && ru != key && en != ru && en.Length > 0 && ru.Any(c => c >= 'А' && c <= 'я') &&
                en.Contains("{0}") == ru.Contains("{0}") && en.Count(c => c == '\n') == ru.Count(c => c == '\n'),
                key + " has distinct instructions with matching placeholders and rows");
        }

        var input = new TouchGestureMachine();
        input.PressOrderModeButton();
        input.PressOrderModeButton();
        input.SetTapMode(TouchTapMode.Pan);
        Check(!input.IsStickyOrder && !input.OneShotOrderMode, "Map leaves the inactive order caption locked");
        input.SetTapMode(TouchTapMode.Order, singleArmyOrder: true);
        input.OnTouchDown(0, 360, 240, 1);
        var order = input.OnTouchUp(0, 360, 240, 1.07);
        Check(order.LongPressTriggered && !order.TapTriggered && !input.IsSingleArmyOrder &&
            input.ActiveMode == TouchTapMode.Select && !input.OneShotOrderMode,
            "Move / attack sends one target and restores the inactive lock");
        input.PressOrderModeButton();
        Check(input.IsStickyOrder, "returning to Order from Select honors the lock caption");
        input.PressOrderModeButton();
        input.OnTouchDown(0, 360, 240, 2);
        input.SetTapMode(TouchTapMode.Select);
        var canceled = input.OnTouchUp(0, 360, 240, 2.08);
        Check(input.OneShotOrderMode && !canceled.LongPressTriggered && !canceled.TapTriggered,
            "switching to Select cancels the pending target without selecting the destination");
    }

    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("Touch guide: " + detail);
        Console.WriteLine("PASS touch guide: " + detail);
    }
}
