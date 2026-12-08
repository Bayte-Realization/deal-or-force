using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace DealOrForce;

/// <summary>
/// Count what is on screen and find the places a finger cannot hit: the console command `touch`.
///
/// WHY THIS EXISTS. The interface is built at 1080 lines on a PC and shown at 720 logical
/// lines on a phone, where one logical pixel is half a density-independent pixel. A 32-pixel
/// button that is comfortable under a mouse is 16 dp under a thumb, a third of the 48 dp the
/// platform asks for, and nothing in a screenshot says so. This walks the controls a player
/// can press, measures each in dp on the device it runs on, and names the ones under
/// <see cref="SmallDp"/>, the ones that sit on top of each other, and the ones in the screen's
/// cut-out. It also counts buttons, captions and panels, the numbers the calm-screen target is
/// written in (no more than 40 buttons and 6 panels at rest).
///
/// Every line also goes to the log behind <see cref="Prefix"/>, so a phone run can be read
/// back with `adb logcat` without photographing the console.
/// </summary>
public static class TouchAudit
{
    /// <summary>The log prefix of every line this writes.</summary>
    public const string Prefix = "DOF_UI|";

    /// <summary>Under this many dp on either side, a target is too small for a finger.</summary>
    public const float SmallDp = 44f;

    /// <summary>A share of the smaller target two targets have to share to count as overlapping.</summary>
    private const float OverlapShare = 0.2f;

    /// <summary>One control a player can press.</summary>
    public readonly record struct Target(string Name, string Path, string FullPath, Rect2 Rect, Rect2 Seen,
        float WidthDp, float HeightDp, bool Disabled, bool OutsideSafeArea);

    /// <summary>What is on screen, counted.</summary>
    public sealed record Census(
        int Buttons, int Labels, int Characters, int Panels, int OuterPanels,
        List<Target> Targets, List<Target> Small, List<(Target A, Target B)> Overlaps,
        int Clipped, float DpPerPixel, Vector2 Canvas);

    /// <summary>Walk everything under the tree's root that is visible and on screen.</summary>
    public static Census Run(Node anyNode)
    {
        var root = anyNode.GetTree().Root;
        var canvas = root.GetVisibleRect().Size;
        var window = DisplayServer.WindowGetSize();
        var physicalPerLogical = canvas.Y > 0f ? window.Y / canvas.Y : 1f;
        var density = Platform.PlatformProfile.Current?.DensityScale ?? 1f;
        if (!(density > 0f)) density = 1f;
        var dpPerPixel = physicalPerLogical / density;

        // The screen's cut-out, in logical pixels: what lies outside the display's safe area.
        var safe = DisplayServer.GetDisplaySafeArea();
        var safeRect = new Rect2(safe.Position.X / physicalPerLogical, safe.Position.Y / physicalPerLogical,
            safe.Size.X / physicalPerLogical, safe.Size.Y / physicalPerLogical);
        if (safeRect.Size.X < 1f || safeRect.Size.Y < 1f) safeRect = new Rect2(Vector2.Zero, canvas);

        // Twice: the first walk finds the last full-screen veil (a modal's dimming sheet), the second
        // counts only what is drawn after it. Under a modal the HUD is still on screen, dimmed, but
        // no finger reaches it, and counting it made a window "overlap" the panel behind it.
        var screen = new Rect2(Vector2.Zero, canvas);
        var probe = new Walker(screen, safeRect, dpPerPixel, skipBefore: 0);
        probe.Visit(root, screen, panelDepth: 0);
        var walk = new Walker(screen, safeRect, dpPerPixel, skipBefore: probe.LastVeil);
        walk.Visit(root, screen, panelDepth: 0);

        var small = walk.Targets
            .Where(t => MathF.Min(t.WidthDp, t.HeightDp) < SmallDp)
            .OrderBy(t => MathF.Min(t.WidthDp, t.HeightDp))
            .ToList();
        var overlaps = new List<(Target, Target)>();
        for (var i = 0; i < walk.Targets.Count; i++)
        for (var j = i + 1; j < walk.Targets.Count; j++)
        {
            var a = walk.Targets[i];
            var b = walk.Targets[j];
            if (a.FullPath.StartsWith(b.FullPath + "/", StringComparison.Ordinal) ||
                b.FullPath.StartsWith(a.FullPath + "/", StringComparison.Ordinal)) continue;
            // What a finger can reach: a row half scrolled out of its list is clipped there.
            var shared = a.Seen.Intersection(b.Seen);
            if (shared.Size.X <= 0f || shared.Size.Y <= 0f) continue;
            var smaller = MathF.Min(a.Seen.Size.X * a.Seen.Size.Y, b.Seen.Size.X * b.Seen.Size.Y);
            if (smaller > 0f && shared.Size.X * shared.Size.Y / smaller >= OverlapShare) overlaps.Add((a, b));
        }

        var clipped = LayoutAudit.Run(root).Count;
        return new Census(walk.Buttons, walk.Labels, walk.Characters, walk.Panels, walk.OuterPanels,
            walk.Targets, small, overlaps, clipped, dpPerPixel, canvas);
    }

    /// <summary>The census for the console, and every line of it in the log.</summary>
    public static string Report(Node anyNode, string label = "")
    {
        var census = Run(anyNode);
        var tag = string.IsNullOrWhiteSpace(label) ? "screen" : label.Trim();
        var head =
            $"{tag}{DealOrForce.Simulation.Loc.Colon}{census.Buttons} buttons, {census.Labels} captions ({census.Characters:N0} characters), " +
            $"{census.OuterPanels} panels ({census.Panels} with nested), {census.Targets.Count} targets; " +
            $"{census.Small.Count} under {SmallDp:0} dp, {census.Overlaps.Count} overlapping, " +
            $"{census.Targets.Count(t => t.OutsideSafeArea)} in the cut-out, {census.Clipped} captions cut. " +
            $"Canvas {census.Canvas.X:0}x{census.Canvas.Y:0}, 1 px = {census.DpPerPixel:0.00} dp.";
        GD.Print(Prefix + "census|" + tag + "|" + head);
        foreach (var target in census.Small)
            GD.Print(Prefix + "small|" + tag + "|" + Line(target));
        foreach (var (a, b) in census.Overlaps)
            GD.Print(Prefix + "overlap|" + tag + "|" + Line(a) + " <> " + Line(b));
        foreach (var target in census.Targets.Where(t => t.OutsideSafeArea))
            GD.Print(Prefix + "cutout|" + tag + "|" + Line(target));
        foreach (var target in census.Targets)
            GD.Print(Prefix + "target|" + tag + "|" + Line(target));

        var worst = census.Small.Take(10).Select(t => "  " + Line(t));
        return head + (census.Small.Count == 0 ? "" : "\n" + string.Join("\n", worst)) +
               (census.Small.Count > 10 ? $"\n  … and {census.Small.Count - 10:N0} more in the log ({Prefix})" : "");
    }

    // ---- the watcher ----------------------------------------------------------------------
    //
    // The main menu has no console, and a phone run is easier to read back than to drive by
    // hand. Started with `--touch-audit` (or DOF_TOUCH_AUDIT=1), the census is written to the log
    // by itself each time the screen settles into something new: same counts for a second and a
    // half, different counts from the last one written. Without the switch it costs one bool.

    private static readonly bool WatchEnabled =
        Array.Exists(OS.GetCmdlineArgs(), static arg => string.Equals(arg, "--touch-audit", StringComparison.OrdinalIgnoreCase)) ||
        Array.Exists(OS.GetCmdlineUserArgs(), static arg => string.Equals(arg, "--touch-audit", StringComparison.OrdinalIgnoreCase)) ||
        string.Equals(System.Environment.GetEnvironmentVariable("DOF_TOUCH_AUDIT"), "1", StringComparison.Ordinal);

    private static double _sinceSample;
    private static string _pending = "";
    private static double _pendingFor;
    private static string _written = "";
    private static int _screens;

    /// <summary>Called every frame next to <see cref="LayoutAudit.Watch"/>; does nothing unless switched on.</summary>
    public static void Watch(Node root, double delta)
    {
        if (!WatchEnabled || root is null || !root.IsInsideTree()) return;
        _sinceSample += delta;
        if (_sinceSample < 0.5) return;
        var step = _sinceSample;
        _sinceSample = 0d;
        var census = Run(root);
        var signature = $"{census.Buttons}/{census.Labels}/{census.OuterPanels}/{census.Small.Count}/{census.Targets.Count}";
        if (signature != _pending)
        {
            _pending = signature;
            _pendingFor = 0d;
            return;
        }
        _pendingFor += step;
        if (_pendingFor < 1.5 || signature == _written) return;
        _written = signature;
        Report(root, "auto" + (++_screens).ToString("00", System.Globalization.CultureInfo.InvariantCulture));
    }

    private static string Line(Target target) =>
        $"\"{target.Name}\" {target.WidthDp:0}x{target.HeightDp:0} dp at " +
        $"{target.Rect.Position.X:0},{target.Rect.Position.Y:0} {target.Rect.Size.X:0}x{target.Rect.Size.Y:0} px" +
        (target.Disabled ? " (off)" : "") + " - " + target.Path;

    private sealed class Walker
    {
        private readonly Rect2 _screen;
        private readonly Rect2 _safe;
        private readonly float _dpPerPixel;
        private readonly int _skipBefore;
        private int _order;
        public readonly List<Target> Targets = new();
        public int Buttons, Labels, Characters, Panels, OuterPanels;
        /// <summary>The walk order of the last visible sheet that covers the screen and stops the pointer.</summary>
        public int LastVeil;

        public Walker(Rect2 screen, Rect2 safe, float dpPerPixel, int skipBefore)
        {
            _screen = screen;
            _safe = safe;
            _dpPerPixel = dpPerPixel;
            _skipBefore = skipBefore;
        }

        public void Visit(Node node, Rect2 clip, int panelDepth)
        {
            if (node is SubViewport or Node3D) return;
            if (node is CanvasItem { Visible: false }) return;
            // The console itself is not part of the screen being measured.
            if (node.Name == "DeveloperConsole") return;

            if (node is Control control)
            {
                var rect = control.GetGlobalRect();
                var seen = rect.Intersection(clip);
                var onScreen = seen.Size.X >= 1f && seen.Size.Y >= 1f;
                var order = _order++;
                if (onScreen && control is ColorRect or Panel && control.MouseFilter == Control.MouseFilterEnum.Stop &&
                    rect.Size.X >= _screen.Size.X * 0.95f && rect.Size.Y >= _screen.Size.Y * 0.95f)
                    LastVeil = order;
                if (!onScreen && (control.ClipContents || control is ScrollContainer))
                    return; // a clipping box off screen hides everything inside it
                if (onScreen && order >= _skipBefore && control.Modulate.A > 0.05f && control.SelfModulate.A > 0.05f)
                {
                    Count(control, rect, seen, panelDepth);
                    if (control is PanelContainer or Panel) panelDepth++;
                }

                if (control.ClipContents || control is ScrollContainer) clip = rect.Intersection(clip);
            }

            var count = node.GetChildCount();
            for (var i = 0; i < count; i++) Visit(node.GetChild(i), clip, panelDepth);
        }

        private void Count(Control control, Rect2 rect, Rect2 seen, int panelDepth)
        {
            switch (control)
            {
                case Label label when !string.IsNullOrWhiteSpace(label.Text):
                    Labels++;
                    Characters += label.Text.Length;
                    break;
                case RichTextLabel rich when !string.IsNullOrWhiteSpace(rich.Text):
                    Labels++;
                    Characters += rich.GetParsedText().Length;
                    break;
                case PanelContainer or Panel:
                    Panels++;
                    if (panelDepth == 0) OuterPanels++;
                    break;
            }

            // A control that lets the pointer through is drawing, not a target (the speed chevrons on a
            // phone, read by the well around them).
            if (control.MouseFilter == Control.MouseFilterEnum.Ignore) return;
            if (control is BaseButton button)
            {
                Buttons++;
                Add(control, rect, seen, Name(control), button.Disabled);
            }
            else if (control is LineEdit or SpinBox or Slider)
            {
                Add(control, rect, seen, Name(control), control is LineEdit { Editable: false });
            }
            else if (control is TabBar tabs)
            {
                for (var i = 0; i < tabs.TabCount; i++)
                {
                    if (tabs.IsTabHidden(i)) continue;
                    var tab = tabs.GetTabRect(i);
                    var tabRect = new Rect2(rect.Position + tab.Position, tab.Size);
                    Add(control, tabRect, tabRect.Intersection(seen), tabs.GetTabTitle(i), tabs.IsTabDisabled(i));
                }
            }
        }

        private void Add(Control control, Rect2 rect, Rect2 seen, string name, bool disabled)
        {
            if (!_screen.Intersects(rect)) return;
            var outside = !_safe.Encloses(rect) && _safe.Size != _screen.Size;
            Targets.Add(new Target(name, ShortPath(control), control.GetPath().ToString(), rect, seen,
                rect.Size.X * _dpPerPixel, rect.Size.Y * _dpPerPixel, disabled, outside));
        }

        private static string Name(Control control)
        {
            var text = control switch
            {
                Button b when !string.IsNullOrWhiteSpace(b.Text) => b.Text,
                LineEdit e when !string.IsNullOrWhiteSpace(e.PlaceholderText) => e.PlaceholderText,
                _ => !string.IsNullOrWhiteSpace(control.TooltipText) ? control.TooltipText : control.Name.ToString()
            };
            text = text.Replace('\n', ' ').Trim();
            return text.Length <= 32 ? text : text[..29] + "…";
        }

        private static string ShortPath(Control control)
        {
            var parts = control.GetPath().ToString().Split('/', StringSplitOptions.RemoveEmptyEntries);
            return string.Join("/", parts.Skip(Math.Max(0, parts.Length - 4)));
        }
    }
}
