using System;
using Godot;

namespace DealOrForce;

/// <summary>
/// On a touch screen a slider moves by its grabber, and a swipe that starts on its track scrolls
/// the page instead.
///
/// Godot's HSlider jumps to the point of a press, and it stops the press from reaching the
/// ScrollContainer around it - so a player swiping down the budget on a phone set every tax and
/// spending line the swipe began on (the S22 set "Social payments" to 9 % that way on
/// 5 December 2026). Every full-width slider inside a scrolling panel was that trap: the budget,
/// the central bank, trade terms, settings.
///
/// Installed on the tree like ButtonMotion and WrapGuard, it guards every HSlider that enters the
/// tree while the device is touch-primary - the shipped screens, the ones built later, and a mod's. A press
/// on or near the grabber is the slider's, exactly as before; a press elsewhere on the track is
/// accepted before the slider sees it (the gui_input signal fires before the control's own
/// handler), and the drag that follows scrolls the nearest ScrollContainer. On a computer nothing
/// is installed and the sliders behave as they always did.
/// </summary>
internal static class TouchSliderGuard
{
    /// <summary>How far from the grabber's centre a press still takes the grabber: a fingertip, in canvas px.</summary>
    private const float FingerReach = 44f;

    private static SceneTree _installed;

    public static void Install(SceneTree tree)
    {
        if (tree is null || ReferenceEquals(tree, _installed)) return;
        _installed = tree;
        tree.NodeAdded += OnAdded;
    }

    private static void OnAdded(Node node)
    {
        // Asked per slider, not at install: the main menu installs this before the platform is known.
        if (node is not HSlider slider || slider.HasMeta(GuardedMeta)) return;
        if (DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary != true) return;
        slider.SetMeta(GuardedMeta, true);
        var swipe = new Swipe();
        slider.GuiInput += input => OnInput(slider, swipe, input);
    }

    private const string GuardedMeta = "touch_slider_guard";

    private sealed class Swipe
    {
        public bool Active;
        public float StartY;
        public int StartScroll;
        public ScrollContainer Scroll;
    }

    private static void OnInput(HSlider slider, Swipe swipe, InputEvent input)
    {
        switch (input)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } button when button.Pressed:
                if (OnGrabber(slider, button.Position.X)) return;
                swipe.Active = true;
                swipe.StartY = button.GlobalPosition.Y;
                swipe.Scroll = ScrollAround(slider);
                swipe.StartScroll = swipe.Scroll?.ScrollVertical ?? 0;
                slider.AcceptEvent();
                return;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } when swipe.Active:
                swipe.Active = false;
                swipe.Scroll = null;
                slider.AcceptEvent();
                return;
            case InputEventMouseMotion motion when swipe.Active:
                if (swipe.Scroll is { } scroll && GodotObject.IsInstanceValid(scroll))
                    scroll.ScrollVertical = swipe.StartScroll - (int)MathF.Round(motion.GlobalPosition.Y - swipe.StartY);
                slider.AcceptEvent();
                return;
        }
    }

    /// <summary>Whether a press at this x (the slider's own coordinates) lands on the grabber, give or take a fingertip.</summary>
    private static bool OnGrabber(HSlider slider, float x)
    {
        if (!slider.Editable) return true;
        var grabber = slider.GetThemeIcon("grabber");
        var width = grabber is null ? 16f : grabber.GetWidth();
        var span = slider.MaxValue - slider.MinValue;
        var ratio = span <= 0d ? 0f : (float)((slider.Value - slider.MinValue) / span);
        var centre = ratio * MathF.Max(0f, slider.Size.X - width) + width / 2f;
        return MathF.Abs(x - centre) <= MathF.Max(width / 2f, FingerReach);
    }

    private static ScrollContainer ScrollAround(Node node)
    {
        for (var parent = node.GetParent(); parent is not null; parent = parent.GetParent())
            if (parent is ScrollContainer scroll && scroll.VerticalScrollMode != ScrollContainer.ScrollMode.Disabled)
                return scroll;
        return null;
    }
}
