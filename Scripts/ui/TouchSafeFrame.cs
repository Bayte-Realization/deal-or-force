// SPDX-License-Identifier: GPL-3.0-only
using DealOrForce.Platform;
using Godot;

namespace DealOrForce;

/// <summary>Track just the display edges, including a landscape flip with no resize.</summary>
public sealed partial class TouchSafeFrame : Node
{
    private static PlatformProfile _source;
    private static SafeAreaInsets _safe;
    private static Vector2 _sampledSize;
    private static ulong _readAfter;

    internal static SafeAreaInsets Read(Vector2 canvas, bool sample = false)
    {
        var profile = PlatformProfile.Current;
        if (!profile.IsTouchPrimary) return default;
        if (canvas.X <= 1 || canvas.Y <= 1) return profile.SafeArea;
        if (CanReuseSample(profile, canvas, sample)) return _safe;
        _source = profile;
        _sampledSize = canvas;
        _readAfter = Time.GetTicksMsec() + 180;
        if (GodotPlatformBridge.EmulatedPhone)
        {
            _safe = profile.SafeArea;
            ReadEmulatedDisplay(canvas, ref _safe);
            return _safe;
        }

        // Do not reinitialise graphics, memory, localisation or input settings.
        var screen = DisplayServer.ScreenGetSize();
        if (screen.X < 1 || screen.Y < 1) screen = DisplayServer.WindowGetSize();
        var area = DisplayServer.GetDisplaySafeArea();
        var raw = SafeAreaInsets.FromRects(screen.X, screen.Y, area.Position.X, area.Position.Y, area.Size.X, area.Size.Y);
        return _safe = raw.OnCanvas(screen.X, screen.Y, canvas.X, canvas.Y);
    }

    private static bool CanReuseSample(PlatformProfile profile, Vector2 canvas, bool sample)
    {
        if (_source != profile || _sampledSize != canvas) return false;
        // Only polling callers check for a flip when the canvas size hasn't changed.
        return !sample || Time.GetTicksMsec() < _readAfter;
    }

    static partial void ReadEmulatedDisplay(Vector2 canvas, ref SafeAreaInsets insets);

    // Only the two anchored workshop hosts use this node. Keep the existing
    // controls, focus, scroll and unsaved draft when the display changes.
    internal static void Protect(Control surface)
    {
        if (!PlatformProfile.Current.IsTouchPrimary) return;
        var tracker = new TouchSafeFrame { Name = "WorkshopSafeFrame", _surface = surface };
        surface.AddChild(tracker);
        tracker.Fit();
    }

    private Control _surface;
    private SafeAreaInsets _applied;
    private double _wait;

    public override void _Process(double delta)
    {
        _wait -= delta;
        if (_wait > 0) return;
        _wait = .25;
        if (_surface.IsVisibleInTree()) Fit();
    }

    private void Fit()
    {
        var edges = Read(_surface.GetViewportRect().Size, sample: true);
        if (_applied == edges) return;
        _applied = edges;
        _surface.OffsetLeft = edges.Left;
        _surface.OffsetRight = -edges.Right;
        _surface.OffsetTop = edges.Top;
        _surface.OffsetBottom = -edges.Bottom;
    }
}
