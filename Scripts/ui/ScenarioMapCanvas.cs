using System;
using System.Linq;
using Godot;
using DealOrForce.Simulation;

namespace DealOrForce;

/// <summary>Political raster view: samples the same province IDs for drawing and picking.</summary>
public partial class ScenarioMapCanvas : Control
{
    public ScenarioMapDraft Draft;
    public ScenarioMapSurface Surface;
    private ScenarioBorderMap _borders;
    private bool _showControllers;
    private ScenarioMapDraft.Country[] Palette => _borders?.Countries ?? Draft?.Countries;
    private int OwnerAt(int province) => _borders is null
        ? Draft.OwnerAt(province) : _borders.OwnerAt(province, _showControllers);

    // The border sheet is a picker over the stock CSV tables. It never uses
    // the snapshot brush, starts a globe or loads an extra relief texture.
    internal void PresentBorders(ScenarioBorderMap map, bool controllers = false)
    {
        FinishStroke();
        _borders = map;
        _showControllers = controllers;
        PaintMode = false;
        if (Surface != map?.Surface)
        {
            Surface = map?.Surface;
            SelectedProvince = 0;
            Fit();
        }
        InvalidateMap();
    }

    internal void CentreBorder(int province)
    {
        if (_borders?.IsLand(province) != true) return;
        var cell = Surface.ProvinceCenterCell[province];
        SelectedProvince = province;
        _center = new((cell % Surface.Width + .5f) / Surface.Width, (cell / Surface.Width + .5f) / Surface.Height);
        _zoom = Math.Max(12f, _zoom);
        _dirty = true;
    }

    internal void ZoomBorder(float factor) => ZoomAt(Size * .5f, factor);
    internal void HighlightBorder(int province) { SelectedProvince = province; _dirty = true; }
    public Action<int> Picked;
    public Action Changed;
    public int TargetOwner, TargetRegion;
    public bool PaintMode;
    internal bool UseCampaignMap;
    internal GlobePresentation EditorGlobe { get; private set; }
    private Label _preparingMap;
    private bool _refreshBorders, _refreshCatalog;
    private ScenarioMapDraft.Country[] _paletteSource;
    internal bool ReadyForEditing => EditorGlobe is null || EditorGlobe.IsMapPresentationReady;
    public int SelectedProvince { get; private set; }
    private bool _painting, _pan, _dirty = true;
    // Fingers on the canvas, by index: one paints or selects (or drags the map in select mode), two pan and pinch.
    private readonly System.Collections.Generic.Dictionary<int, Vector2> _touches = new();
    private float _pinchDistance;
    private Vector2 _pinchMiddle;
    // In select mode a press becomes a drag of the map once it has moved this far; a tap that stays put selects.
    private const float DragThreshold = 10f;
    private Vector2 _pressAt;
    private bool _pressPending;
    private float _zoom = 1;
    private Vector2 _center = new(.5f, .5f), _last;
    private ImageTexture _texture;
    private Vector2 _renderedSize;
    private Color[] _colors;
    private ScenarioMapRelief _relief;
    private byte[] _frame = Array.Empty<byte>();
    private int[] _sourceColumns = Array.Empty<int>(), _reliefColumns = Array.Empty<int>();
    private static readonly Color Paper = new(.96f, .90f, .75f);
    private static readonly Color[] Ocean = Enumerable.Range(0, 256).Select(i =>
    {
        var depth = i / 255f;
        var deep = new Color(.028f, .065f, .114f);
        var shelf = new Color(.17f, .326f, .40f);
        return deep.Lerp(shelf, depth * depth);
    }).ToArray();
    public override void _Ready()
    {
        ClipContents = true; MouseFilter = MouseFilterEnum.Stop; MouseForcePassScrollEvents = false;
        FocusMode = FocusModeEnum.All;
        MouseDefaultCursorShape = CursorShape.Cross;
        MouseExited += FinishStroke;
        RefreshColours();
        if (UseCampaignMap)
        {
            EditorGlobe = new GlobePresentation { Name = "EditorGlobe" };
            AddChild(EditorGlobe);
            EditorGlobe.OpenEditorMap(Draft);
            _preparingMap = new Label
            {
                Name = "EditorMapProgress", Text = Loc.Get("Preparing map"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                MouseFilter = MouseFilterEnum.Ignore
            };
            AddChild(_preparingMap);
            _preparingMap.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        }
        else if (Surface is not null) LoadRelief(Surface);
    }

    private async void LoadRelief(ScenarioMapSurface surface)
    {
        try
        {
            var relief = await ScenarioMapRelief.LoadAsync(surface.MapId, Platform.PlatformProfile.Current.IsTouchPrimary);
            if (!IsInstanceValid(this) || !IsInsideTree() || Surface != surface) return;
            _relief = relief;
            _dirty = true;
        }
        catch (Exception ex)
        {
            // Geography is optional for custom maps; the political layer works without it.
            GD.PushWarning($"[scenario-editor] relief unavailable: {ex.Message}");
        }
    }
    private void RefreshColours()
    {
        _paletteSource = Palette;
        _colors = new Color[(_paletteSource?.Select(c => c.MapIndex).DefaultIfEmpty(0).Max() ?? 0) + 1];
        if (_paletteSource is not null) foreach (var c in _paletteSource)
            _colors[c.MapIndex] = Color.FromString(c.Color, Colors.Gray).Lerp(new Color(.65f, .56f, .44f), .16f).Darkened(.055f);
    }
    private float MapScale => Math.Max(.001f, Math.Min(Size.X / Surface.Width, Size.Y / Surface.Height) * _zoom);
    private Vector2 Source(Vector2 local) => (local - Size / 2) / MapScale + _center * new Vector2(Surface.Width, Surface.Height);
    public int ProvinceAt(Vector2 local)
    {
        if (EditorGlobe is not null) return EditorGlobe.EditorProvinceAt(local);
        var s = Source(local); var x = (int)MathF.Floor(s.X); var y = (int)MathF.Floor(s.Y);
        return x < 0 || y < 0 || x >= Surface.Width || y >= Surface.Height ? 0 : Surface.CellToProvince[y * Surface.Width + x];
    }
    public void InvalidateMap()
    {
        // A stroke, Undo or pinch cancellation only changes province assignments.
        // Metadata edits and world replacement publish fresh country and region arrays.
        if (!ReferenceEquals(_paletteSource, Palette))
        {
            RefreshColours();
            _refreshCatalog = true;
        }
        _dirty = _refreshBorders = true;
    }
    public void Fit()
    {
        FinishStroke();
        if (EditorGlobe is not null) EditorGlobe.FocusOn(20f, 10f, 19f);
        _zoom = 1; _center = new(.5f, .5f); _dirty = true;
    }
    internal void ToggleProjection()
    {
        FinishStroke();
        EditorGlobe?.ToggleProjection();
    }
    public void FocusCountry(int owner)
    {
        FinishStroke();
        var provinces = Enumerable.Range(1, Surface.ProvinceCount).Where(p => OwnerAt(p) == owner).ToArray();
        if (provinces.Length == 0) return;
        // Select a real province, not an average that can land between distant overseas territories.
        var cell = Surface.ProvinceCenterCell[provinces[provinces.Length / 2]];
        if (EditorGlobe is not null)
        {
            EditorGlobe.FocusOn(90f - (cell / Surface.Width + .5f) * 180f / Surface.Height,
                (cell % Surface.Width + .5f) * 360f / Surface.Width - 180f, 8.5f);
            return;
        }
        _center = new((cell % Surface.Width + .5f) / Surface.Width, (cell / Surface.Width + .5f) / Surface.Height);
        _zoom = 5; _dirty = true;
    }
    public void FinishStroke()
    {
        _pressPending = false;
        _pan = false;
        if (!_painting) return;
        _painting = false; Draft.EndStroke(); Changed?.Invoke();
    }
    public bool CancelGesture()
    {
        if (!_painting && !_pan && !_pressPending) return false;
        _pressPending = _pan = false;
        if (_painting)
        {
            _painting = false;
            Draft.CancelStroke();
            InvalidateMap();
            Changed?.Invoke();
        }
        return true;
    }
    private void Paint(Vector2 pos)
    {
        var p = ProvinceAt(pos);
        if (p <= 0 || Surface.WaterByProvince[p] || TargetRegion == 0) return;
        if (Draft.Paint(p, TargetOwner, TargetRegion)) _dirty = _refreshBorders = true;
    }
    public override void _GuiInput(InputEvent input)
    {
        if (Surface is null || !ReadyForEditing || Palette is null) return;
        if (input is InputEventKey { Pressed: true, Echo: false } key)
        {
            if (key.Keycode == Key.Escape && CancelGesture()) AcceptEvent();
            return;
        }
        // A phone can send both native touch and a synthetic mouse pair.
        // Consume the synthetic pair here so one tap creates exactly one stroke.
        if (input.Device == -1 && input is InputEventMouseButton or InputEventMouseMotion)
        {
            AcceptEvent();
            return;
        }
        if (input is InputEventMouseButton b)
        {
            if (_touches.Count == 0)
            {
                if (b.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown && b.Pressed)
                {
                    FinishStroke();
                    ZoomAt(b.Position, b.ButtonIndex == MouseButton.WheelUp ? 1.25f : .8f);
                }
                else if (b.ButtonIndex == MouseButton.Middle) { FinishStroke(); _pan = b.Pressed; _last = b.Position; }
                else if (b.ButtonIndex == MouseButton.Left)
                {
                    if (b.Pressed) PressAt(b.Position);
                    else ReleaseAt(b.Position);
                }
            }
            AcceptEvent();
            return;
        }
        if (input is InputEventScreenTouch touch)
        {
            if (touch.Pressed && !touch.Canceled)
            {
                _touches[touch.Index] = touch.Position;
                if (_touches.Count == 1) PressAt(touch.Position);
                else { CancelGesture(); StartPinch(); }
            }
            else if (_touches.Remove(touch.Index))
            {
                if (touch.Canceled) CancelGesture();
                else if (_touches.Count == 0) ReleaseAt(touch.Position);
                if (_touches.Count >= 2) StartPinch();
            }
            AcceptEvent();
            return;
        }
        if (input is InputEventScreenDrag drag)
        {
            if (!_touches.ContainsKey(drag.Index)) return;
            _touches[drag.Index] = drag.Position;
            if (_touches.Count >= 2) Pinch();
            else MoveTo(drag.Position);
            AcceptEvent();
            return;
        }
        if (input is InputEventMagnifyGesture magnify) { ZoomAt(magnify.Position, magnify.Factor); AcceptEvent(); return; }
        if (input is InputEventPanGesture panGesture)
        {
            if (EditorGlobe is not null) { EditorGlobe.PanEditor(-panGesture.Delta * 8f); AcceptEvent(); return; }
            _center += panGesture.Delta * 8f / MapScale / new Vector2(Surface.Width, Surface.Height); _dirty = true; AcceptEvent(); return;
        }
        if (input is InputEventMouseMotion m)
        {
            if (_touches.Count == 0) MoveTo(m.Position);
            AcceptEvent();
        }
    }

    private void PressAt(Vector2 point)
    {
        GrabFocus();
        _last = _pressAt = point;
        if (PaintMode) { _painting = true; Paint(point); }
        else _pressPending = true;
    }

    private void ReleaseAt(Vector2 point)
    {
        if (_pressPending && _pressAt.DistanceTo(point) <= DragThreshold) Select(point);
        FinishStroke();
    }

    private void MoveTo(Vector2 point)
    {
        if (_pressPending && point.DistanceTo(_pressAt) > DragThreshold)
        {
            _pressPending = false;
            _pan = true;
        }
        if (_pan)
        {
            if (EditorGlobe is not null) EditorGlobe.PanEditor(point - _last);
            else _center -= (point - _last) / MapScale / new Vector2(Surface.Width, Surface.Height);
            _dirty = true;
        }
        if (_painting)
        {
            var steps = Math.Clamp((int)MathF.Ceiling(_last.DistanceTo(point) / 3), 1, 512);
            for (var i = 1; i <= steps; i++) Paint(_last.Lerp(point, (float)i / steps));
        }
        _last = point;
    }

    private void Select(Vector2 at)
    {
        SelectedProvince = ProvinceAt(at);
        EditorGlobe?.HighlightEditorProvince(SelectedProvince);
        _dirty = true;
        Picked?.Invoke(SelectedProvince);
    }

    private void StartPinch()
    {
        (_pinchDistance, _pinchMiddle) = PinchGeometry();
    }

    private (float Distance, Vector2 Middle) PinchGeometry()
    {
        using var points = _touches.Values.GetEnumerator();
        points.MoveNext();
        var a = points.Current;
        points.MoveNext();
        var b = points.Current;
        return (Math.Max(1f, a.DistanceTo(b)), (a + b) / 2f);
    }

    private void Pinch()
    {
        var (distance, middle) = PinchGeometry();
        // The map under the fingers' middle follows the middle, and grows as the fingers part.
        if (EditorGlobe is not null) EditorGlobe.PanEditor(middle - _pinchMiddle);
        else _center -= (middle - _pinchMiddle) / MapScale / new Vector2(Surface.Width, Surface.Height);
        ZoomAt(middle, distance / _pinchDistance);
        _pinchDistance = distance;
        _pinchMiddle = middle;
    }

    private void ZoomAt(Vector2 at, float factor)
    {
        if (!float.IsFinite(factor) || factor <= 0f) return;
        if (EditorGlobe is not null) { EditorGlobe.ZoomEditor(at, factor); return; }
        var before = Source(at);
        _zoom = Math.Clamp(_zoom * factor, 1, 40);
        _center += (before - Source(at)) / new Vector2(Surface.Width, Surface.Height);
        _dirty = true;
    }

    public override void _Process(double delta)
    {
        if (Palette is null || Surface is null || Size.X < 1 || Size.Y < 1) return;
        if (EditorGlobe is not null)
        {
            if (!ReadyForEditing)
            {
                if (EditorGlobe.MapLoadingError.Length > 0) _preparingMap.Text = EditorGlobe.MapLoadingError;
                else _preparingMap.Text = Loc.Get("Preparing map") + " · " + (int)EditorGlobe.MapLoadingProgress + "%";
                return;
            }
            if (_preparingMap.Visible) _preparingMap.Hide();
            if (_refreshCatalog) EditorGlobe.RefreshEditorCatalog(Draft);
            else if (_refreshBorders) EditorGlobe.RefreshEditorBorders();
            _refreshBorders = _refreshCatalog = false;
            return;
        }
        if (!_dirty && _renderedSize == Size) return;
        _dirty = false; _renderedSize = Size;
        var w = Math.Clamp((int)Size.X, 1, 1400); var h = Math.Clamp((int)Size.Y, 1, 900);
        if (_frame.Length != w * h * 4) _frame = new byte[w * h * 4];
        if (_sourceColumns.Length != w) { _sourceColumns = new int[w]; _reliefColumns = new int[w]; }
        var bytes = _frame;
        var start = Source(Vector2.Zero); var dx = Size.X / w / MapScale; var dy = Size.Y / h / MapScale;
        var atlas = _relief;
        var cells = Surface.CellToProvince;
        var water = Surface.WaterByProvince;
        int width = Surface.Width, height = Surface.Height;
        int stepX = Math.Max(1, (int)dx), stepY = Math.Max(1, (int)dy);
        for (var x = 0; x < w; x++)
        {
            var sx = _sourceColumns[x] = (int)MathF.Floor(start.X + x * dx);
            if (atlas is not null) _reliefColumns[x] = sx * atlas.Width / width;
        }
        for (var y = 0; y < h; y++)
        {
            var sy = (int)MathF.Floor(start.Y + y * dy);
            var row = sy * width;
            var nextRow = Math.Min(height - 1, sy + stepY) * width;
            var reliefRow = atlas is null ? 0 : sy * atlas.Height / height * atlas.Width;
            for (var x = 0; x < w; x++)
            {
                var sx = _sourceColumns[x];
                var color = new Color(.052f, .067f, .08f);
                if ((uint)sx < width && (uint)sy < height)
                {
                    var p = cells[row + sx];
                    var sample = reliefRow + _reliefColumns[x];
                    if (p == 0 || water[p]) color = Ocean[atlas?.Sea?[sample] ?? 125];
                    else
                    {
                        var owner = OwnerAt(p);
                        color = owner > 0 && owner < _colors.Length ? _colors[owner] : new Color(.3f, .33f, .35f);
                        var light = (atlas?.Land?[sample] ?? 128) - 128;
                        color = light > 0 ? color.Lerp(Paper, light / 350f) : color.Darkened(-light / 245f);

                        // Keep borders and the selection above the relief, in province space.
                        var right = cells[row + Math.Min(width - 1, sx + stepX)];
                        var down = cells[nextRow + sx];
                        if (right == 0 || down == 0 || water[right] || water[down]) color = color.Lerp(Paper, .42f);
                        else if (owner != OwnerAt(right) || owner != OwnerAt(down)) color = color.Darkened(.64f);
                        else if (_zoom >= 3 && (p != right || p != down)) color = color.Darkened(.44f);
                        if (TargetRegion > 0 && Draft.StateAt(p) == TargetRegion)
                            color = color.Lerp(new Color(1, .82f, .4f), p == SelectedProvince ? .55f : .28f);
                        else if (p == SelectedProvince)
                            color = color.Lerp(new Color(1, .82f, .4f), .4f);
                    }
                }
                var offset = (y * w + x) * 4;
                bytes[offset] = (byte)(color.R * 255); bytes[offset + 1] = (byte)(color.G * 255); bytes[offset + 2] = (byte)(color.B * 255); bytes[offset + 3] = 255;
            }
        }
        using var img = Image.CreateFromData(w, h, false, Image.Format.Rgba8, bytes);
        if (_texture is null || _texture.GetWidth() != w || _texture.GetHeight() != h)
        { _texture?.Dispose(); _texture = ImageTexture.CreateFromImage(img); }
        else _texture.Update(img);
        QueueRedraw();
    }
    public override void _Draw() { if (_texture is not null) DrawTextureRect(_texture, new Rect2(Vector2.Zero, Size), false); }
    public override void _ExitTree() { _texture?.Dispose(); }
}
