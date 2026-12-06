using System;
using Godot;

namespace DealOrForce;

/// <summary>
/// The last guard under every workspace window: one whose content cannot shrink to the room it is
/// given is drawn smaller as a whole instead of running past the screen.
///
/// A container is as large as its content's minimum, whatever rectangle it was placed in. So a
/// window with a fixed 560-pixel column or a stack of charts and no scroll took the size it
/// needed and stood past the edge of a phone's screen - Trade's close button, the Ledger's lower
/// half (the fit pass of 5 December 2026). Those windows are fixed in their own code; this is for
/// the next one, a mod's included: the window keeps its layout and is scaled down to the room,
/// never below <see cref="Floor"/>, and grows back when its content does.
/// </summary>
public static class WindowFit
{
    /// <summary>Smaller than this the words stop being readable; past it the window is left to overflow.</summary>
    private const float Floor = 0.7f;
    private const string RoomMeta = "window_fit_room";

    /// <summary>Keep <paramref name="panel"/>, placed by offsets at its room, inside that room.</summary>
    public static void Contain(Control panel)
    {
        if (panel is null || !GodotObject.IsInstanceValid(panel)) return;
        var room = new Rect2(panel.OffsetLeft, panel.OffsetTop, panel.OffsetRight - panel.OffsetLeft, panel.OffsetBottom - panel.OffsetTop);
        if (room.Size.X < 1f || room.Size.Y < 1f) return;
        panel.SetMeta(RoomMeta, room);
        if (!panel.HasMeta(RoomMeta + "_hooked"))
        {
            panel.SetMeta(RoomMeta + "_hooked", true);
            // Content that grows after the window is placed (a longer page, another tab) is measured again.
            panel.MinimumSizeChanged += () => QueueRefit(panel);
        }
        Refit(panel, confirmed: false, placed: true);
    }

    /// <summary>
    /// One measurement per frame however many children changed: every label of a long page reports its own
    /// new size, and a deferred call for each of them once filled the engine's message queue.
    /// </summary>
    private static void QueueRefit(Control panel)
    {
        if (!GodotObject.IsInstanceValid(panel) || panel.HasMeta(PendingMeta)) return;
        panel.SetMeta(PendingMeta, true);
        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(panel)) return;
            panel.RemoveMeta(PendingMeta);
            Refit(panel);
        }).CallDeferred();
    }

    /// <summary>The scale the window rests at: below 1 when it was drawn smaller to fit (the arrival animation ends here).</summary>
    public static float RestingScale(Control panel) =>
        panel.HasMeta(ScaleMeta) ? panel.GetMeta(ScaleMeta).AsSingle() : 1f;

    private const string ScaleMeta = "window_fit_scale";

    /// <summary>The width the window was placed in, before its content had a say; its own width if it was not placed here.</summary>
    public static float RoomWidth(Control panel) =>
        panel.HasMeta(RoomMeta) ? panel.GetMeta(RoomMeta).AsRect2().Size.X : panel.Size.X;

    private const string PendingMeta = "window_fit_pending";

    /// <summary>Changes of scale smaller than this are not followed once a window is drawn smaller.</summary>
    private const float DeadBand = 0.02f;

    private static void Refit(Control panel) => Refit(panel, confirmed: false, placed: false);

    private static void Refit(Control panel, bool confirmed, bool placed = false)
    {
        if (!GodotObject.IsInstanceValid(panel) || !panel.HasMeta(RoomMeta)) return;
        var room = panel.GetMeta(RoomMeta).AsRect2();
        var need = panel.GetCombinedMinimumSize();
        var scale = Math.Min(1f, Math.Min(room.Size.X / Math.Max(1f, need.X), room.Size.Y / Math.Max(1f, need.Y)));
        scale = scale >= 0.995f ? 1f : Math.Max(Floor, scale);
        // A window being built is briefly enormous: a wrapping label with no width yet is one word a
        // line, and Diplomacy asked for 2757 pixels of height for a frame. A shrink waits until the
        // layout has settled and is still needed; growing back to full size does not wait.
        if (scale < 1f && !confirmed && RestingScale(panel) >= 0.999f)
        {
            if (panel.GetTree() is { } tree) tree.CreateTimer(0.3).Timeout += () => Refit(panel, confirmed: true, placed: placed);
            return;
        }
        var resting = RestingScale(panel);
        // A window drawn smaller is laid out wider, so its labels wrap less and it asks for a hair less room;
        // following every hair made it grow, re-wrap and shrink again for ever. Only a real change is
        // followed, and a window grows part of the way back only when it is placed again.
        if (!placed && scale < 1f && resting < 0.999f &&
            (Math.Abs(scale - resting) < DeadBand || scale > resting))
            return;
        if (scale >= 1f && resting < 0.999f)
            GD.Print($"WINDOW_FIT {panel.Name} back to full size");
        panel.SetMeta(ScaleMeta, scale);
        if (Mathf.IsEqualApprox(panel.Scale.X, scale) && Mathf.IsEqualApprox(panel.OffsetRight - panel.OffsetLeft, room.Size.X / scale)) return;
        // An arrival still lifting the window would end at the size it started from, not this one.
        if (panel.HasMeta("arrival_tween") && panel.GetMeta("arrival_tween").AsGodotObject() is Tween lifting && lifting.IsValid())
        {
            lifting.Kill();
            panel.Modulate = Colors.White;
        }
        // Rare by design, so it is written down: each one is a window to give a layout of its own.
        if (scale < 1f)
            GD.Print(FormattableString.Invariant($"WINDOW_FIT {panel.Name} drawn at {scale:0.00}: needs {need.X:0}x{need.Y:0}, has {room.Size.X:0}x{room.Size.Y:0}"));
        panel.PivotOffset = Vector2.Zero;
        panel.Scale = new Vector2(scale, scale);
        panel.OffsetLeft = room.Position.X;
        panel.OffsetTop = room.Position.Y;
        panel.OffsetRight = room.Position.X + room.Size.X / scale;
        panel.OffsetBottom = room.Position.Y + room.Size.Y / scale;
    }
}
