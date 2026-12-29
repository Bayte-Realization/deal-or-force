using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    private readonly record struct CityCardView(Transform3D Camera, float Size, Vector2I Viewport, bool Flat);
    private CityCardView _cityCardView;
    private readonly List<Rect2> _lastSupportRooms = new();
    private readonly List<Rect2> _cityCardRooms = new();
    private readonly HashSet<int> _citySupportSelection = new();
    private int _checkedCityLayout = -1;

    // Cities can be placed before a support card finds its final slot. Protect the
    // reading this frame, then let the usual city pass choose another side at rest.
    private void KeepCityNamesOffCards()
    {
        if (!CityCardsInView())
        {
            if (_cityCardRooms.Count > 0) _cityCardsPending = true;
            _cityCardRooms.Clear();
            _lastSupportRooms.Clear();
            _citySupportSelection.Clear();
            _checkedCityLayout = -1;
            return;
        }

        var view = new CityCardView(_overlayLastCamTransform, _overlayLastCamSize, _overlayLastViewport, _flatMap);
        var moved = view != _cityCardView;
        var changed = !_lastSupportRooms.SequenceEqual(_supportScreenRooms) || !_citySupportSelection.SetEquals(_selectedSupportIds);
        if (!moved && !changed && _checkedCityLayout == _cityLayoutVersion) return;
        if (changed)
        {
            _lastSupportRooms.Clear();
            _lastSupportRooms.AddRange(_supportScreenRooms);
            _citySupportSelection.Clear();
            _citySupportSelection.UnionWith(_selectedSupportIds);
            _cityCardsPending = true;
        }

        _checkedCityLayout = _cityLayoutVersion;
        _cityCardView = view;
        var bounds = ProjectCityCards();
        if (_cityCardRooms.Count > 0) HideCoveredNames(bounds, moved);
    }

    private bool CityCardsInView() =>
        _mapApplied && _supportMapMarkers.Count > 0 && MilitaryMarkersEnabled &&
        IsInstanceValid(_supportMarkerRoot) && _supportMarkerRoot.IsVisibleInTree() &&
        CityViewReady() && _cityRoot.IsVisibleInTree();

    private Rect2 ProjectCityCards()
    {
        // The layout rectangles may still refer to the previous camera. Project
        // just the player's support plates, keeping the expanded local bounds.
        _cityCardRooms.Clear();
        var bounds = default(Rect2);
        foreach (var marker in _supportMapMarkers.Values)
        {
            if (!TryCounterScreenRoom(marker.Plate, out var box)) continue;
            var room = box.Grow(2f);
            bounds = _cityCardRooms.Count == 0 ? room : bounds.Merge(room);
            _cityCardRooms.Add(room);
        }
        return bounds;
    }

    private void HideCoveredNames(Rect2 bounds, bool moved)
    {
        // Use the active pin pool, including fading names, never the city catalogue.
        var root = _cityRoot.GlobalTransform;
        var pixels = _flatMap ? 1f : _cityCardView.Viewport.Y / (2f * Mathf.Tan(Mathf.DegToRad(_camera.Fov * .5f)));
        foreach (var pin in _cityPins)
        {
            if (!pin.CachedNodeVisible || !pin.CachedNameVisible) continue;
            var point = _camera.UnprojectPosition(root * pin.CachedPosition);
            var width = CityTextWidth(pin.CachedFont, pin.CachedFontSize, pin.CachedText);
            var ink = CityNameInk(pin, point, width, pixels * pin.CachedNamePixelSize);
            if (!TouchesCityCard(ink, bounds)) continue;
            SetPinNameVisible(pin, false);
            _cityCardsPending |= moved;
        }
    }

    private bool TouchesCityCard(Rect2 ink, Rect2 bounds)
    {
        if (!bounds.Intersects(ink)) return false;
        foreach (var room in _cityCardRooms)
            if (room.Intersects(ink)) return true;
        return false;
    }

    private static Rect2 CityNameInk(CityPin pin, Vector2 point, float width, float scale)
    {
        var offset = pin.CachedOffset;
        offset.Y = -offset.Y;
        offset.X -= pin.CachedAlign switch
        {
            HorizontalAlignment.Left => 0f,
            HorizontalAlignment.Right => width,
            _ => width * .5f
        };
        var half = pin.CachedFontSize * .72f;
        offset.Y -= half;
        return new Rect2(point + offset * scale, new Vector2(width, 2f * half) * scale)
            .Grow(MathF.Max(1f, pin.CachedOutlineSize * scale));
    }
}
