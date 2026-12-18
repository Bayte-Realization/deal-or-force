using System;
using System.Collections.Generic;
using System.Globalization;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    // Draw on the map's own canvas, below the HUD. There are no input controls
    // here and drawing only touches a copied snapshot, never the live campaign.
    private sealed class PlacementBadge
    {
        internal PlacementQueueMark Mark;
        internal string Active, Waiting, Text;
        internal Vector2 Anchor, Offset;
        internal float ActiveWidth, WaitingWidth;
        internal int MeasuredSize, FontRevision;

        internal void Bind(PlacementQueueMark next)
        {
            if (Mark?.StateMapIndex != next.StateMapIndex) Offset = default;
            if (Mark?.Active != next.Active || Mark.Waiting != next.Waiting)
            {
                Active = next.Active > 0 ? next.Active.ToString(CultureInfo.InvariantCulture) : "";
                Waiting = next.Waiting > 0 ? (next.Active > 0 ? "+" : "") + next.Waiting.ToString(CultureInfo.InvariantCulture) : "";
                Text = Active.Length == 0 ? Waiting : Waiting.Length == 0 ? Active : Active + " " + Waiting;
                MeasuredSize = 0;
            }
            Mark = next;
        }

        internal void Measure(Font font, int size)
        {
            if (size == MeasuredSize && FontRevision == PresentationFonts.Revision) return;
            MeasuredSize = size;
            FontRevision = PresentationFonts.Revision;
            ActiveWidth = Active.Length == 0 ? 0f : MathF.Ceiling(font.GetStringSize(Active, HorizontalAlignment.Left, -1, size).X);
            WaitingWidth = Waiting.Length == 0 ? 0f : MathF.Ceiling(font.GetStringSize(Waiting, HorizontalAlignment.Left, -1, size).X);
        }
    }

    private readonly List<PlacementBadge> _placementBadges = new();
    private readonly List<PlacementBadge> _projectedPlacement = new();
    private readonly List<PlacementBadge> _placedBadges = new();
    private readonly List<(int StateMapIndex, Rect2 Rect, Vector2 Anchor, int Active, int Waiting, float Progress, string Text)> _drawnPlacement = new();
    private Control _placementPanel, _placementAlerts;
    private Rect2 _placementAlertBounds;
    private Rect2 _placementPanelBounds;
    private bool _placementVisible;
    private int _placementFontRevision;
    private int _placementCityLayout;
    private StyleBoxFlat _placementFrame;

    internal int PlacementQueueMarkCount => _placementBadges.Count;
    internal bool PlacementQueueRecruitment { get; private set; }
    internal IReadOnlyList<(int StateMapIndex, Rect2 Rect, Vector2 Anchor, int Active, int Waiting, float Progress, string Text)>
        DrawnPlacementQueueMarks => _drawnPlacement;

    internal void SetPlacementQueueMarks(IReadOnlyList<PlacementQueueMark> marks, bool recruitment, Control placementPanel = null, Control alerts = null)
    {
        if (marks is null || marks.Count == 0) { ClearPlacementQueueMarks(); return; }
        var firstMark = _placementBadges.Count == 0;
        var changed = recruitment != PlacementQueueRecruitment || !ReferenceEquals(_placementPanel, placementPanel);
        PlacementQueueRecruitment = recruitment;
        _placementPanel = placementPanel;
        _placementAlerts = alerts;
        var count = 0;
        for (var i = 0; i < marks.Count; ++i)
        {
            var mark = marks[i];
            if (mark is null || mark.Active <= 0 && mark.Waiting <= 0 ||
                !float.IsFinite(mark.Latitude) || !float.IsFinite(mark.Longitude)) continue;
            if (count == _placementBadges.Count) _placementBadges.Add(new PlacementBadge());
            var badge = _placementBadges[count++];
            var old = badge.Mark;
            changed |= old is null || old.StateMapIndex != mark.StateMapIndex ||
                old.Active != mark.Active || old.Waiting != mark.Waiting || old.Progress != mark.Progress ||
                old.Latitude != mark.Latitude || old.Longitude != mark.Longitude;
            badge.Bind(mark);
        }
        if (count == 0) { ClearPlacementQueueMarks(); return; }
        if (firstMark) RetireMapHover();
        if (count < _placementBadges.Count)
        {
            _placementBadges.RemoveRange(count, _placementBadges.Count - count);
            changed = true;
        }
        if (changed) QueueRedraw();
    }

    internal void ClearPlacementQueueMarks()
    {
        var redraw = _placementBadges.Count > 0 || _drawnPlacement.Count > 0;
        _placementBadges.Clear();
        _projectedPlacement.Clear();
        _placedBadges.Clear();
        _drawnPlacement.Clear();
        _placementPanel = _placementAlerts = null;
        _placementAlertBounds = default;
        _placementPanelBounds = default;
        _placementVisible = PlacementQueueRecruitment = false;
        if (redraw) QueueRedraw();
    }

    private bool CanDrawPlacementMarks() => _mapApplied && !_loadingInputBlocked && !_externalViewportPaused &&
        !_recruitmentCoversMap && !_workspaceCoversMap && IsInstanceValid(_camera) && _camera.IsInsideTree() &&
        (_placementPanel is null || IsInstanceValid(_placementPanel) && _placementPanel.IsVisibleInTree()) &&
        HasMapPlacementTool?.Invoke() != false && IsMapCovered?.Invoke() != true;

    private Rect2 PlacementPanelBounds(Control element)
    {
        if (!IsInstanceValid(element) || !element.IsVisibleInTree()) return default;
        var local = GetGlobalTransformWithCanvas().AffineInverse() * element.GetGlobalTransformWithCanvas();
        var origin = local * Vector2.Zero;
        return new Rect2(origin, local * element.Size - origin);
    }

    private void SyncPlacementQueueMarks(bool moved)
    {
        var visible = CanDrawPlacementMarks();
        var panel = visible ? PlacementPanelBounds(_placementPanel) : default;
        var alerts = visible ? PlacementPanelBounds(_placementAlerts) : default;
        if (visible != _placementVisible || visible && (moved || panel != _placementPanelBounds || alerts != _placementAlertBounds ||
            _placementCityLayout != _cityLayoutVersion ||
            _placementFontRevision != PresentationFonts.Revision))
            QueueRedraw();
        _placementVisible = visible;
        _placementPanelBounds = panel;
        _placementAlertBounds = alerts;
        _placementCityLayout = _cityLayoutVersion;
        _placementFontRevision = PresentationFonts.Revision;
    }

    private static Color PlacementColour(string token, string fallback) =>
        Ui.Colour(InterfaceSkin.Has(token) ? token : fallback);

    private void DrawPlacementQueueMarks()
    {
        _drawnPlacement.Clear();
        _projectedPlacement.Clear();
        _placedBadges.Clear();
        if (!CanDrawPlacementMarks()) return;
        var font = PresentationFonts.For("map.counters");
        if (font is null) return;
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        var requested = (int)(touch ? Ui.Metric("map.placement_touch_font", 18f) : Ui.Metric("map.placement_font", 15f));
        var size = Math.Clamp(CounterFontSize(touch ? Ui.Text(requested) : requested), touch ? 17 : 12, 28);
        var scale = size / 15f;
        var gap = Math.Clamp(Ui.Metric("map.placement_spacing", 5f), 2f, 16f) * scale;
        var leader = Math.Clamp(Ui.Metric("map.placement_leader", 70f), 32f, 140f) * scale;
        var bar = MathF.Round(Math.Clamp(Ui.Metric("map.placement_progress", 3f), 2f, 5f) * scale);
        var screen = new Rect2(Vector2.Zero, Size);
        var safe = screen.Grow(-MathF.Ceiling(gap));
        var panel = PlacementPanelBounds(_placementPanel);
        _placementAlertBounds = PlacementPanelBounds(_placementAlerts);
        foreach (var badge in _placementBadges)
        {
            var m = badge.Mark;
            // Same terrain displacement, dateline wrapping and horizon as the other regional badges.
            if (BadgeScreenPoint(m.Latitude, m.Longitude) is not { } anchor || !screen.HasPoint(anchor)) continue;
            badge.Anchor = anchor;
            badge.Measure(font, size);
            _projectedPlacement.Add(badge);
        }
        if (_projectedPlacement.Count == 0) return;
        var plate = PlacementColour("map.placement_plate", "shell.plate_top");
        var ink = PlacementColour("map.placement_ink", "shell.paper");
        var accent = PlacementQueueRecruitment ? PlacementColour("map.placement_recruit", "shell.state.positive")
            : PlacementColour("map.placement_build", "shell.brass_hi");
        var wait = PlacementColour("map.placement_wait", "shell.paper_muted");
        var track = PlacementColour("map.placement_track", "shell.engrave");
        var shadow = PlacementColour("map.placement_shadow", "shell.border");
        var rim = accent.Lerp(plate, .23f);
        if (_placementFrame is null || _placementFrame.BgColor != plate || _placementFrame.BorderColor != rim ||
            _placementFrame.ShadowColor != shadow)
        {
            _placementFrame = new StyleBoxFlat { BgColor = plate, BorderColor = rim, ShadowColor = shadow,
                ShadowSize = 2, ShadowOffset = new Vector2(0, 1) };
            _placementFrame.SetCornerRadiusAll(5);
            _placementFrame.SetBorderWidthAll(1);
        }

        // All leaders precede all plates so no leader ever cuts through a number.
        foreach (var badge in _projectedPlacement)
        {
            var mark = badge.Mark;
            var waiting = mark.Waiting > 0 ? (mark.Active > 0 ? 24f : 15f) * scale + badge.WaitingWidth : 0f;
            var width = MathF.Ceiling(32f * scale + badge.ActiveWidth + waiting);
            var extent = new Vector2(width, MathF.Ceiling(30f * scale));
            if (!TryPlaceQueueBadge(badge, extent, safe, panel, gap, leader, out var rect)) continue;
            _placedBadges.Add(badge);
            var progress = float.IsFinite(mark.Progress) ? Math.Clamp(mark.Progress, 0f, 1f) : 0f;
            _drawnPlacement.Add((mark.StateMapIndex, rect, badge.Anchor, mark.Active, mark.Waiting, progress, badge.Text));
            var end = new Vector2(Math.Clamp(badge.Anchor.X, rect.Position.X + 4f, rect.End.X - 4f),
                Math.Clamp(badge.Anchor.Y, rect.Position.Y + 4f, rect.End.Y - 4f));
            DrawLine(badge.Anchor, end, shadow, 3.5f * scale, true);
            DrawLine(badge.Anchor, end, accent, 1.5f * scale, true);
            DrawCircle(badge.Anchor, 4f * scale, shadow);
            DrawCircle(badge.Anchor, 2.4f * scale, accent);
        }

        for (var i = 0; i < _drawnPlacement.Count; ++i)
        {
            var drawn = _drawnPlacement[i];
            var badge = _placedBadges[i];
            var rect = drawn.Rect;
            DrawStyleBox(_placementFrame, rect);
            var x = rect.Position.X;
            var y = rect.Position.Y;
            var active = drawn.Active > 0;
            var mid = y + rect.Size.Y * .5f - (active ? bar * .5f : 0f);
            var baseline = MathF.Round(mid + size * .35f);
            DrawPlacementSymbol(new Vector2(x + 13.5f * scale, mid), scale, accent);
            var cursor = x + 25f * scale;
            if (active)
            {
                DrawString(font, new Vector2(MathF.Round(cursor), baseline), badge.Active, HorizontalAlignment.Left, -1, size, ink);
                cursor += badge.ActiveWidth;
            }
            if (drawn.Waiting > 0)
            {
                if (active)
                {
                    cursor += 5f * scale;
                    DrawLine(new Vector2(cursor, y + 5f * scale), new Vector2(cursor, rect.End.Y - 5f * scale - bar), track, 1.5f * scale);
                    cursor += 4f * scale;
                }
                // Three oblique strokes identify the waiting count even on a monochrome map.
                for (var j = 0; j < 3; j++)
                {
                    var left = cursor + j * 3.7f * scale;
                    DrawLine(new Vector2(left, mid + 4.5f * scale), new Vector2(left + 3.6f * scale, mid - 4.5f * scale), wait, 1.65f * scale, true);
                }
                DrawString(font, new Vector2(MathF.Round(cursor + 15f * scale), baseline), badge.Waiting, HorizontalAlignment.Left, -1, size, wait);
            }
            if (!active) continue;
            var progressRect = new Rect2(x + 5f * scale, rect.End.Y - 3f * scale - bar, rect.Size.X - 10f * scale, bar);
            DrawRect(progressRect, track);
            if (drawn.Progress > 0f)
                DrawRect(new Rect2(progressRect.Position,
                    new Vector2(Math.Max(1f, MathF.Round(progressRect.Size.X * drawn.Progress)), bar)), accent);
        }
    }

    private void DrawPlacementSymbol(Vector2 at, float scale, Color ink)
    {
        Vector2 P(float x, float y) => at + new Vector2(x, y) * scale;
        if (PlacementQueueRecruitment)
        {
            // A pair of military chevrons, independent of the installed font.
            for (var i = 0; i < 2; ++i)
            {
                var y = -6f + 6f * i;
                DrawLine(P(-7, y), P(0, y + 5), ink, 3f * scale, true);
                DrawLine(P(0, y + 5), P(7, y), ink, 3f * scale, true);
            }
        }
        else
        {
            // Hammer handle, steel head, and the two edges of the claw.
            DrawLine(P(-6.5f, 6.5f), P(2.6f, -2.6f), ink, 3.6f * scale, true);
            DrawLine(P(-1.5f, -6.5f), P(6.7f, 1.7f), ink, 4.6f * scale, true);
            DrawLine(P(4.5f, 4), P(8.5f, 0), ink, 2.1f * scale, true);
            DrawLine(P(-1, -6), P(-6.5f, -5.3f), ink, 2.4f * scale, true);
        }
    }

    private bool TryPlaceQueueBadge(PlacementBadge badge, Vector2 extent, Rect2 safe, Rect2 panel,
        float gap, float leader, out Rect2 placed)
    {
        placed = default;
        if (safe.Size.X < extent.X || safe.Size.Y < extent.Y) return false;
        var point = badge.Anchor;
        var half = extent * .5f;
        var best = float.PositiveInfinity;
        // The inbox overlays the map. A short leader can reach past its nearest edge.
        var alerts = _placementAlertBounds;
        var limit = alerts.HasPoint(point) ? MathF.Max(leader, 160f) : leader;
        var maxDistanceSquared = (limit + half.X) * (limit + half.X);
        Rect2 candidate = default;
        void Try(float dx, float dy)
        {
            var x = Math.Clamp(MathF.Round(point.X + dx - half.X), safe.Position.X, safe.End.X - extent.X);
            var y = Math.Clamp(MathF.Round(point.Y + dy - half.Y), safe.Position.Y, safe.End.Y - extent.Y);
            var box = new Rect2(x, y, extent.X, extent.Y);
            var room = box.Grow(gap);
            if (room.HasPoint(point) || panel.Size.X > 0f && room.Intersects(panel) ||
                alerts.Size.X > 0f && room.Intersects(alerts)) return;
            var offset = box.GetCenter() - point;
            var score = offset.LengthSquared();
            if (score > maxDistanceSquared) return;
            if ((offset - badge.Offset).LengthSquared() < 2f) score *= .87f;
            if (score >= best) return;
            foreach (var other in _drawnPlacement)
                if (room.Intersects(other.Rect)) return;
            foreach (var other in _projectedPlacement)
                if (room.HasPoint(other.Anchor)) { score += maxDistanceSquared * 2f; break; }
            if (_flatMap && CounterRoomOccupied(room)) score += maxDistanceSquared;
            // A clear second ring beats even a slight overlap on the nearest ring.
            // City layout also reserves the projected military and fleet plates.
            var covered = 0f;
            foreach (var other in _cityTaken)
            {
                if (!room.Intersects(other)) continue;
                if (best <= maxDistanceSquared) return;
                var overlap = room.Intersection(other).Size;
                covered += overlap.X * overlap.Y;
            }
            if (covered > 0f)
                score += maxDistanceSquared * (1f + covered / (room.Size.X * room.Size.Y));
            if (RegionIconsWanted)
                foreach (var other in _regionIconTaken)
                    if (box.Intersects(other)) { score += maxDistanceSquared; break; }
            if (score >= best) return;
            candidate = box;
            best = score;
        }

        // Preserve the last free anchor while panning and prefer a close label.
        if (alerts.HasPoint(point))
        {
            Try(alerts.Position.X - point.X - half.X - gap - 1f, 0);
            Try(0, alerts.End.Y - point.Y + half.Y + gap + 1f);
        }
        if (badge.Offset != Vector2.Zero) Try(badge.Offset.X, badge.Offset.Y);
        for (var ring = 0; ring < 5; ++ring)
        {
            var reach = gap * 1.8f + ring * (extent.Y + gap) * .5f;
            if (reach > leader) break;
            var y = half.Y + reach;
            var x = half.X + reach;
            Try(0, -y); Try(0, y); Try(-x, 0); Try(x, 0);
            Try(-half.X, -y); Try(half.X, -y); Try(-half.X, y); Try(half.X, y);
            Try(-x, -half.Y); Try(x, -half.Y); Try(-x, half.Y); Try(x, half.Y);
            Try(-x, -y); Try(x, -y); Try(-x, y); Try(x, y);
            if (best <= y * y + 1f) break;
        }
        if (!float.IsFinite(best)) return false;
        placed = candidate;
        badge.Offset = placed.GetCenter() - point;
        return true;
    }
}
