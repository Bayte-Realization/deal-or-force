// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Platform;
using DealOrForce.Simulation.Shell;

internal static class ScreenEdgeTests
{
    [TestSuite("--safe-edges-only", IncludeInDefaultRun = false,
        Description = "Logical touch bounds after a landscape flip, screen scaling and pillarboxing")]
    public static void Run()
    {
        ReadOnlySpan<(int W, int H, int Cut, int Bottom)> displays =
            [(1280, 720, 64, 20), (1560, 720, 64, 20), (2340, 1080, 96, 30), (1024, 768, 48, 18)];
        foreach (var display in displays)
        {
            CheckOrientation(display, right: false);
            CheckOrientation(display, right: true);
        }
        var boxed = new SafeAreaInsets(70, 18, 30, 30).OnCanvas(2340, 1080, 1280, 720);
        Check(boxed == new SafeAreaInsets(0, 12, 0, 20), "pillarboxes consume side exclusions");
        var clip = new SafeAreaInsets(40, 100, 25, 30).OnCanvas(1440, 1080, 1280, 720);
        Check(clip == new SafeAreaInsets(36, 0, 23, 0), "letterboxes consume vertical exclusions and fractional edges round outward");
        Check(clip.OnCanvas(float.NaN, 1080, 1280, 720) == default, "malformed display");
    }

    private static void CheckOrientation((int W, int H, int Cut, int Bottom) display, bool right)
    {
        var (w, h, cut, bottom) = display;
        int left = right ? 0 : cut;
        var raw = SafeAreaInsets.FromRects(w, h, left, 0, w - cut, h - bottom);
        ReadOnlySpan<float> scales = [1f, 1.15f];
        foreach (var ui in scales)
        {
            var ratio = (h == 1080 ? 1.5f : 1f) * ui;
            var size = (W: w / ratio, H: h / ratio);
            var mask = raw.OnCanvas(w, h, size.W, size.H);
            var p = ShellLayout.ForViewport(size.W, size.H, true, true, mask.Left, mask.Top, mask.Right, mask.Bottom);
            var title = $"{w}x{h} right={right} scale={ui}";
            Check(mask.Left >= left / ratio - .001f && mask.Right >= (cut - left) / ratio - .001f &&
                mask.Bottom >= bottom / ratio - .001f, "safe conversion " + title);
            CheckLayout(p, new SafeCanvas(size.W, size.H, mask), title);
        }
    }

    private static void CheckLayout(ShellLayoutProfile p, SafeCanvas canvas, string title)
    {
        Check(canvas.Contains(p.DatePlate) && canvas.Contains(p.TopPlate) &&
            canvas.Contains(p.TouchModeBar) && canvas.Contains(p.MapBar), "clock, modes and map " + title);
        Check(canvas.Contains(p.LeftPanel) && canvas.Contains(p.FullWorkspace), "dossier and workspaces " + title);
        var guide = TouchGuideLayout.Fit(p, ShellLayout.XpStripRect(p), true, true);
        Check(canvas.Contains(guide.Toggle) && canvas.Contains(guide.Next) && canvas.Contains(guide.Hint),
            "help controls and hint " + title);
    }

    private readonly struct SafeCanvas(float width, float height, SafeAreaInsets mask)
    {
        public bool Contains(ShellRect r) =>
            r.W > 0 && r.H > 0 &&
            r.X >= mask.Left && r.Y >= mask.Top &&
            r.Right <= width - mask.Right + .01f &&
            r.Bottom <= height - mask.Bottom + .01f;
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("FAIL screen edges " + detail);
        Console.WriteLine("PASS screen edges " + detail);
    }
}
