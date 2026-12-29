using System;
using System.Collections.Generic;
using Godot;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    private readonly List<SupportMapMarker> _supportLayoutOrder = new();

    private readonly List<SupportMapMarker> _supportLeaders = new();
    private readonly List<Rect2> _supportScreenRooms = new();

    // The parent stays over the real base or route. Only the plate and its text
    // may move to make room. Selection, hit tests and marquee follow the plate.
    private void LayoutSupportCounters()
    {
        bool hadLeaders = _supportLeaders.Count != 0;
        _supportLeaders.Clear();
        _supportScreenRooms.Clear();
        if (hadLeaders) QueueRedraw();
        if (_supportMarkerRoot is null || !_supportMarkerRoot.IsVisibleInTree() || _camera is null) return;
        _supportLayoutOrder.Clear();
        foreach (var marker in _supportMapMarkers.Values)
            if (marker.Node.IsVisibleInTree()) _supportLayoutOrder.Add(marker);
        if (_supportLayoutOrder.Count == 0) return;

        // World sync can run before the end of _Process. A 3D anchor and
        // a previous frame's 2D army rectangle cannot share a collision grid.
        // The touch pass caches its camera pose and returns on a second call.
        if (_touchArmyProfile) PositionTouchArmyCounters();
        ClearCounterRooms();
        foreach (var army in _armyStacks.Values) ReserveCounter(army.Plate);
        foreach (var fleet in _fleetNodes.Values) ReserveCounter(fleet.Plate);
        foreach (var capital in _capitalPrevVisible)
            if (capital is Sprite3D star) ReserveCounter(star);
        _supportLayoutOrder.Sort((a, b) => a.Formation.Id.CompareTo(b.Formation.Id));
        foreach (var marker in _supportLayoutOrder) LayoutSingleSupportMarker(marker);
        if (!hadLeaders && _supportLeaders.Count != 0) QueueRedraw();
    }

    private void ReserveCounter(Sprite3D plate)
    {
        if (TryCounterScreenRoom(plate, out var room)) TakeCounterRoom(room.Grow(2));
    }

    private Vector3 SupportPoint(float lat, float lon) => _flatMap
        ? LocalFlatPoint(lat, lon, FlatLineZ - SupportMarkerDepthBias)
        : LocalSurfacePoint(lat, lon, SurfaceMarkerRadius * SupportSurfaceDepthFactor);

    private void LayoutSingleSupportMarker(SupportMapMarker marker)
    {
        var anchor = SupportPoint(marker.Latitude, marker.Longitude);
        marker.Node.Position = anchor;
        OrientSurfaceCounter(marker.Node, anchor.Normalized());
        var previous = marker.DisplayOffset;
        SetSupportOffset(marker, Vector2.Zero, Vector3.Zero);
        if (!TryCounterScreenRoom(marker.Plate, out var room)) return;
        var origin = _camera.UnprojectPosition(marker.Node.GlobalPosition);
        // A little more space is needed to move a displaced plate back home
        // than to leave a plate that is already at home.
        bool clear = !CounterRoomOccupied(room.Grow(previous == Vector2.Zero ? 2 : 4));
        if (!clear && TrySupportSlot(marker, room.Grow(3), previous, out var offset))
        {
            var target = origin + offset;
            if (TryLocate(target, out var lat, out var lon, out _, out _))
            {
                // Use the target terrain depth so a hill cannot bury the displaced card.
                var surface = _supportMarkerRoot.ToGlobal(SupportPoint(lat, lon));
                float depth = -_camera.ToLocal(surface).Z;
                var position = marker.Node.ToLocal(_camera.ProjectPosition(target, depth));
                SetSupportOffset(marker, offset, position);
                if (TryCounterScreenRoom(marker.Plate, out var placed) && !CounterRoomOccupied(placed.Grow(1)))
                {
                    room = placed;
                    clear = true;
                    _supportLeaders.Add(marker);
                }
                else SetSupportOffset(marker, Vector2.Zero, Vector3.Zero);
            }
        }
        marker.DisplayFaded = !clear;
        // Only extreme crowds can exhaust the local slots. Never switch alpha
        // mode during a pan on mobile GLES3.
        var tint = clear ? Colors.White : CrowdedSupportTint;
        if (marker.Plate.Modulate != tint) marker.Plate.Modulate = tint;
        marker.Readiness.Visible = SupportReadinessVisible(marker);
        _supportScreenRooms.Add(room.Grow(2));
        TakeCounterRoom(room.Grow(2));
    }

    private static void SetSupportOffset(SupportMapMarker marker, Vector2 offset, Vector3 local)
    {
        marker.DisplayOffset = offset;
        marker.Plate.Position = local;
        marker.Readiness.Position = local + new Vector3(0, 0, .02f);
    }

    private bool TrySupportSlot(SupportMapMarker marker, Rect2 room, Vector2 previous, out Vector2 offset)
    {
        var origin = _camera.UnprojectPosition(marker.Node.GlobalPosition);
        int province = Simulation.LongRangeMovement.At(marker.Formation);
        var viewport = new Rect2(Vector2.Zero, Size);
        bool Fits(Vector2 delta) => viewport.Encloses(new Rect2(room.Position + delta, room.Size));
        bool AtBase(Vector2 delta) => Fits(delta) && TryLocate(origin + delta, out _, out _, out _, out var id) && id == province;
        bool OnMap(Vector2 delta) => Fits(delta) && TryLocate(origin + delta, out _, out _, out _, out _);

        // Keep the same side and row as the camera moves. Reusing the raw pixel
        // offset makes a growing army collide with its neighbour every few frames.
        var pitch = room.Size + Vector2.One;
        var scaled = marker.SlotPitch == Vector2.Zero ? previous : previous * (pitch / marker.SlotPitch);
        marker.SlotPitch = pitch;
        float reach = Math.Min(190f, room.Size.Length() * 1.8f);
        if (previous != Vector2.Zero)
        {
            float radius = CounterSlotRadius(reach);
            // The final projection requires 1 px of the 3 px search margin.
            bool Available(Vector2 delta) => delta.LengthSquared() <= radius * radius &&
                !CounterRoomOccupied(new Rect2(room.Position + delta, room.Size).Grow(-2)) && OnMap(delta);
            offset = scaled;
            if (Available(scaled)) return true;
            offset = previous;
            if (!scaled.IsEqualApprox(previous) && Available(previous)) return true;
        }
        return TryFindFreeCounterOffset(room, out offset, AtBase) ||
               TryFindFreeCounterOffset(room, out offset, OnMap, reach);
    }

    private bool TrySupportLeader(SupportMapMarker marker, out Vector2 origin, out Vector2 end)
    {
        origin = end = default;
        if (!IsInstanceValid(marker.Node) || marker.DisplayOffset == Vector2.Zero ||
            !TryCounterScreenRoom(marker.Plate, out var room)) return false;
        origin = _camera.UnprojectPosition(marker.Node.GlobalPosition);
        var centre = room.GetCenter();
        var delta = origin - centre;
        var half = room.Size * .5f;
        float edge = Math.Min(half.X / Math.Max(.01f, Math.Abs(delta.X)), half.Y / Math.Max(.01f, Math.Abs(delta.Y)));
        if (edge >= 1f || !float.IsFinite(edge)) return false;
        end = centre + delta * edge;
        return true;
    }

    private void DrawSupportLeaders()
    {
        if (!MilitaryMarkersEnabled || !IsInstanceValid(_supportMarkerRoot) || !_supportMarkerRoot.IsVisibleInTree()) return;
        foreach (var marker in _supportLeaders)
        {
            if (!TrySupportLeader(marker, out var anchor, out var edge)) continue;
            float distance = anchor.DistanceTo(edge);
            if (distance < 3 || distance > 210) continue;
            var start = anchor.MoveToward(edge, Math.Min(distance * .6f, 18f));
            bool selected = _selectedSupportIds.Contains(marker.Formation.Id);
            var ink = selected ? new Color(1f, .84f, .39f, .96f) : new Color(.93f, .90f, .76f, .65f);
            DrawLine(start, edge, new Color(.04f, .055f, .08f, .75f), 3f, true);
            DrawLine(start, edge, ink, 1.25f, true);
        }
    }

    // Hints live in a separate canvas layer. Compare their window bounds with
    // the displayed plates, including displacement, rotation and GUI scaling.
    internal Rect2 SelectedSupportOverlap(Rect2 hint)
    {
        if (_selectedSupportIds.Count == 0 || !MilitaryMarkersEnabled) return default;
        if (!IsInstanceValid(_camera)) return default;
        var toWindow = GetGlobalTransformWithCanvas();
        var overlap = default(Rect2);
        foreach (var id in _selectedSupportIds)
        {
            if (TryCoveredSupport(id, toWindow, hint, out var bounds))
                overlap = overlap.HasArea() ? overlap.Merge(bounds) : bounds;
        }
        return overlap;
    }

    private bool TryCoveredSupport(int id, Transform2D toWindow, Rect2 hint, out Rect2 bounds)
    {
        bounds = default;
        if (!_supportMapMarkers.TryGetValue(id, out var marker)) return false;
        if (!TryCounterScreenRoom(marker.Plate, out var plate)) return false;
        bounds = (toWindow * plate).Grow(1f);
        return bounds.Intersects(hint);
    }

    private bool TryCounterScreenRoom(Sprite3D plate, out Rect2 room)
    {
        room = default;
        if (!IsInstanceValid(plate) || plate.Texture is null || !plate.IsVisibleInTree()) return false;
        if (_touchArmyOverview && _touchCardForPlate.TryGetValue(plate, out var chip))
        {
            room = chip.Room;
            return true;
        }
        // The renderer updates the mesh AABB on a later frame. A just-created or
        // resized plate already has its texture, frame rectangle and pixel scale.
        // Use the same dimensions before the first draw as during a pan.
        var rect = plate.GetItemRect();
        var scale = plate.PixelSize;
        var lo = rect.Position * scale;
        var hi = rect.End * scale;
        if (hi.X <= lo.X || hi.Y <= lo.Y) return false;
        var transform = plate.GlobalTransform;
        var min = new Vector2(float.MaxValue, float.MaxValue);
        var max = new Vector2(float.MinValue, float.MinValue);
        for (int c = 0; c < 4; c++)
        {
            var corner = transform * new Vector3((c & 1) == 0 ? lo.X : hi.X,
                (c & 2) == 0 ? lo.Y : hi.Y, 0);
            if (_camera.IsPositionBehind(corner)) return false;
            var pixel = _camera.UnprojectPosition(corner);
            min = min.Min(pixel);
            max = max.Max(pixel);
        }
        room = new Rect2(min, max - min);
        // A base fully outside the viewport must not pull a neighbouring card
        // onto the map just because an off-screen army occupies its anchor.
        return room.Intersects(new Rect2(Vector2.Zero, Size));
    }
}
