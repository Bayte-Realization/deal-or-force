// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private MapPlaceMarker _placeMarker;

    private void FocusRegionOnMap(int region) => LocateGround(0, region);

    private void FocusDealProvinceOnMap(int province) => LocateGround(province, 0);

    // Keep an in-progress order or map tool as it was. A search result is never a map click.
    private void LocateGround(int province, int region)
    {
        if (_campaign?.ProvinceMap is null || !IsInstanceValid(_globe)) return;
        if (IsInstanceValid(_placeMarker)) _placeMarker.QueueFree();
        _placeMarker = new MapPlaceMarker { Name = "LocatedGround", MouseFilter = MouseFilterEnum.Ignore };
        _hudLayer.AddChild(_placeMarker);
        _hudLayer.MoveChild(_placeMarker, 1);
        _placeMarker.Locate(_globe, () => _campaign, province, region);
    }
}

/// <summary>A short-lived point on the moving map, below panels. Reproject even while time is paused.</summary>
internal sealed partial class MapPlaceMarker : Control
{
    private GlobePresentation _view;
    private Campaign _world;
    private Func<Campaign> _current;
    private int _province, _region;
    private (float Latitude, float Longitude) _point;
    private float _seconds;
    private bool _ready;
    private Color _ink, _brass;

    internal void Locate(GlobePresentation view, Func<Campaign> current, int province, int region)
    {
        _current = current;
        _view = view;
        _world = current();
        _province = province;
        _region = region;
        _ink = Ui.Colour("shell.well");
        _brass = Ui.Colour("shell.brass_hi");
        Visible = false;
        ProcessPriority = 80;
    }

    public override void _ExitTree()
    {
        // The HUD can outlive a campaign and retain the last marker wrapper.
        _current = null;
        _world = null;
        _view = null;
    }

    public override void _Process(double delta)
    {
        if (_seconds > 6f || !OnCurrentMap())
        {
            QueueFree();
            return;
        }
        if (!_ready && !FindPoint()) return;
        _seconds += (float)delta;
        PositionMark();
    }

    private bool OnCurrentMap() => IsInstanceValid(_view) && ReferenceEquals(_current(), _world);

    private bool FindPoint()
    {
        if (!_world.TryEnterRead()) return false;
        try
        {
            var map = _world.ProvinceMap;
            var p = _province > 0 ? _province : ResourceAtlas.FocusProvince(_world, _region);
            if (!DealPlaceLinks.IsLand(map, p))
            {
                QueueFree();
                return false;
            }
            _point = map.CenterOf(p);
            var state = _world.StateByMapIndex(map.ProvinceToState[p]);
            Caption(RegionNames.DisplayName(_world, state) ?? "");
            _view.FocusOn(_point.Latitude, _point.Longitude, 5.2f);
            _ready = true;
            return true;
        }
        finally { _world.ExitRead(); }
    }

    private void Caption(string name)
    {
        var label = new Label
        {
            Name = "LocatedName", Text = name, MouseFilter = MouseFilterEnum.Ignore,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, ClipText = true
        };
        label.AddThemeFontSizeOverride("font_size", Ui.Text(15));
        label.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        label.AddThemeColorOverride("font_outline_color", _ink);
        label.AddThemeConstantOverride("outline_size", 5);
        label.Position = new Vector2(-155f, 27f);
        label.Size = new Vector2(310f, 30f);
        AddChild(label);
    }

    private void PositionMark()
    {
        var at = _view.ProjectMapPointToScreen(_point.Latitude, _point.Longitude);
        Visible = at is { } p && new Rect2(Vector2.Zero, _view.Size).HasPoint(p);
        if (!Visible) return;
        GlobalPosition = _view.GetGlobalTransform() * at.Value;
        Modulate = Colors.White with { A = Mathf.Clamp(6f - _seconds, 0f, 1f) };
        if (_seconds < .8f) QueueRedraw();
    }

    public override void _Draw()
    {
        var radius = 16f + 15f * Mathf.Pow(Mathf.Max(0, 1 - _seconds / .65f), 2f);
        DrawArc(Vector2.Zero, radius, 0f, Mathf.Tau, 60, _ink, 5f, true);
        DrawArc(Vector2.Zero, radius, 0f, Mathf.Tau, 60, _brass, 2f, true);
        for (int i = 0; i < 4; i++)
        {
            var axis = Vector2.Up.Rotated(i * Mathf.Pi / 2f);
            DrawLine(axis * (radius - 6f), axis * (radius + 7f), _ink, 5f, true);
            DrawLine(axis * (radius - 6f), axis * (radius + 7f), _brass, 2f, true);
        }
    }
}
