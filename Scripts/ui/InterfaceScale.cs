using System;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The interface size the window is drawn at, which is the player's choice only up to the point
/// where the windows still have room for what they show.
///
/// The size is Godot's content scale factor: everything the interface draws, multiplied. The
/// canvas a window is laid out on shrinks by the same factor, and the two projects start from
/// different canvases - the PC stretches from 1920x1080, the Android project from 1280x720. So
/// the slider's 175% left a monitor 617 canvas pixels of height and a phone 411, and at 411 the
/// settings window's own head, tabs and buttons took all of it: the list it exists to show was a
/// strip fifteen pixels tall (the owner's photograph, 5 December 2026).
///
/// The rule is a floor under the canvas, not a list of windows: no size leaves less than
/// <c>ui.scale.min_canvas_height</c> canvas pixels of height (600; 66_interface_fit.json), and
/// every window is built to have room at that height - the fit pass of the screens tour checks it
/// (Tools/ExportVerification/SpaceFitVerification.cs). A monitor keeps the whole range; a phone in
/// landscape stops at 120%. The slider shows the range this screen has, and a value saved on a
/// larger screen is kept and used up to the ceiling.
/// </summary>
public static class InterfaceScale
{
    public const string SettingId = "interface_scale";

    /// <summary>The smallest canvas any window is laid out for, in canvas pixels of height.</summary>
    public static float MinimumCanvasHeight => Math.Max(360f, Ui.Metric("ui.scale.min_canvas_height", 600f));

    /// <summary>
    /// The size the window was last drawn at. Panels that size themselves by the interface size read
    /// this rather than the saved number, which can be above what the screen allows.
    /// </summary>
    public static float Applied { get; private set; } = 1f;

    private static float AbsoluteMinimum => 0.5f;
    private static float AbsoluteMaximum => 2.5f;

    /// <summary>The saved choice, before the screen has a say.</summary>
    public static float Chosen => Math.Clamp(SettingsCatalog.Number(SettingId), AbsoluteMinimum, AbsoluteMaximum);

    /// <summary>
    /// The largest size this window can be drawn at: its canvas height at size 1 over the smallest
    /// canvas a window is laid out for. Never below 1 - the game's own canvas is the floor.
    /// </summary>
    public static float Ceiling(Window window = null)
    {
        window ??= Root;
        if (window is null) return AbsoluteMaximum;
        var atOne = window.GetVisibleRect().Size * Math.Max(0.01f, window.ContentScaleFactor);
        if (!float.IsFinite(atOne.Y) || atOne.Y < 1f || atOne.X < 1f) return AbsoluteMaximum;
        // Width too: a 16:9 phone at 120% had a canvas 1067 wide, and Trade and Diplomacy, laid out for
        // about 1100, were drawn smaller to fit. A monitor (1920) keeps 175%.
        var byHeight = atOne.Y / MinimumCanvasHeight;
        var byWidth = atOne.X / MinimumCanvasWidth;
        return Math.Clamp(Math.Min(byHeight, byWidth), 1f, AbsoluteMaximum);
    }

    /// <summary>The narrowest canvas any window is laid out for, in canvas pixels.</summary>
    public static float MinimumCanvasWidth => Math.Max(640f, Ui.Metric("ui.scale.min_canvas_width", 1080f));

    /// <summary>The size the window is drawn at: the choice, held under the ceiling.</summary>
    public static float Effective(Window window = null) => Math.Min(Chosen, Ceiling(window));

    /// <summary>Draw the window at the size it may have; returns that size.</summary>
    public static float Apply(Window window = null)
    {
        window ??= Root;
        if (window is null) return Applied;
        HookWindow(window);
        var size = Effective(window);
        var changed = !Mathf.IsEqualApprox(window.ContentScaleFactor, size);
        if (changed) window.ContentScaleFactor = size;
        Applied = size;
        if (changed) Changed?.Invoke();
        return size;
    }

    /// <summary>
    /// The canvas is short: a phone at any size, a monitor from about 135%. Windows that have one
    /// layout for a tall canvas and one for a short one (the window head docks its tabs into its
    /// own line) ask this, and listen to <see cref="Changed"/> to switch when the size moves.
    /// </summary>
    public static bool CompactCanvas =>
        (Root?.GetVisibleRect().Size.Y ?? 1080f) < Ui.Metric("ui.compact.canvas_height", 820f);

    /// <summary>The canvas changed size: a new interface size, a resized or rotated window.</summary>
    public static event Action Changed;

    private static Window _hooked;

    private static void HookWindow(Window window)
    {
        if (_hooked == window) return;
        _hooked = window;
        // A window resized by hand or turned on a tablet changes the ceiling as well as the canvas.
        window.SizeChanged += () =>
        {
            var size = Effective(window);
            if (!Mathf.IsEqualApprox(window.ContentScaleFactor, size)) { window.ContentScaleFactor = size; Applied = size; }
            Changed?.Invoke();
        };
    }

    /// <summary>The slider's top for this screen: the data's maximum, or the ceiling when that is lower.</summary>
    public static float SliderMaximum(SettingDefinition definition) =>
        definition.Id == SettingId ? Math.Max(definition.Minimum, Math.Min(definition.Maximum, Ceiling())) : definition.Maximum;

    private static Window Root => Engine.GetMainLoop() is SceneTree tree ? tree.Root : null;
}
