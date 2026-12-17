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

    // A shell change can return a retained panel to a layout with relative
    // anchors. Pending measurements then have no absolute room to apply.
    public static void Release(Control panel)
    {
        if (!panel.HasMeta(RoomMeta)) return;
        panel.RemoveMeta(RoomMeta);
        if (panel.HasMeta(ScaleMeta)) panel.RemoveMeta(ScaleMeta);
        if (panel.HasMeta(GrownAtMeta)) panel.RemoveMeta(GrownAtMeta);
        panel.Scale = Vector2.One;
    }

    /// <summary>Keep <paramref name="panel"/>, placed by offsets at its room, inside that room.</summary>
    public static void Contain(Control panel)
    {
        if (panel is null || !GodotObject.IsInstanceValid(panel)) return;
        var room = new Rect2(panel.OffsetLeft, panel.OffsetTop, panel.OffsetRight - panel.OffsetLeft, panel.OffsetBottom - panel.OffsetTop);
        if (room.Size.X < 1f || room.Size.Y < 1f) return;
        panel.SetMeta(RoomMeta, room);
        // A measurement queued and then dropped (a full message queue) must not silence the window for good.
        if (panel.HasMeta(PendingMeta)) panel.RemoveMeta(PendingMeta);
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
        if (!GodotObject.IsInstanceValid(panel) || !panel.HasMeta(RoomMeta) || panel.HasMeta(PendingMeta)) return;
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

    private const string GrownAtMeta = "window_fit_grown_at";

    /// <summary>Between placements a window drawn smaller grows only with this much more room than it rests at.</summary>
    private const float GrowMargin = 1.05f;

    /// <summary>Room to spare before a window grows all the way back: it re-wraps narrower and asks for more.</summary>
    private const float FullMargin = 1.03f;

    /// <summary>At most one growth between placements in this many milliseconds.</summary>
    private const ulong GrowGapMsec = 1500;

    private static void Refit(Control panel) => Refit(panel, confirmed: false, placed: false);

    private static void Refit(Control panel, bool confirmed, bool placed = false)
    {
        if (!GodotObject.IsInstanceValid(panel) || !panel.HasMeta(RoomMeta)) return;
        var room = panel.GetMeta(RoomMeta).AsRect2();
        var need = panel.GetCombinedMinimumSize();
        var raw = Math.Min(room.Size.X / Math.Max(1f, need.X), room.Size.Y / Math.Max(1f, need.Y));
        var scale = raw >= 0.995f ? 1f : Math.Max(Floor, raw);
        // A window being built is briefly enormous: a wrapping label with no width yet is one word a
        // line, and Diplomacy asked for 2757 pixels of height for a frame. A shrink waits until the
        // layout has settled and is still needed; growing back to full size does not wait.
        if (scale < 1f && !confirmed && RestingScale(panel) >= 0.999f)
        {
            if (panel.GetTree() is { } tree) tree.CreateTimer(0.3).Timeout += () => Refit(panel, confirmed: true, placed: placed);
            return;
        }
        var resting = RestingScale(panel);
        // A window drawn smaller is laid out wider, so its labels wrap less and it asks for less room than it
        // will need once it grows; growing on every such hair made it grow, re-wrap and shrink again for ever.
        // Between placements a shrink is followed at once, a growth only with room to spare and at most once
        // in a while: a long tab left for a short one still gets its size back, a window on the edge does not
        // breathe.
        if (!placed && resting < 0.999f && scale > resting - 0.001f)
        {
            var now = Time.GetTicksMsec();
            var grownAt = panel.HasMeta(GrownAtMeta) ? (ulong)panel.GetMeta(GrownAtMeta).AsInt64() : 0UL;
            if (raw < resting * GrowMargin || (grownAt != 0 && now - grownAt < GrowGapMsec)) return;
            scale = raw >= FullMargin ? 1f : Math.Max(resting, Math.Min(0.99f, raw / FullMargin));
            if (scale <= resting + 0.001f) return;
            panel.SetMeta(GrownAtMeta, (long)now);
        }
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
