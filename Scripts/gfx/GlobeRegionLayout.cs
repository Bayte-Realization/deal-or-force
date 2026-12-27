using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;
using RegionInkKernel = DealOrForce.Simulation.Kernels.NativeRegionInk;
using Float4 = System.Numerics.Vector4;
using Float3 = System.Numerics.Vector3;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    private readonly record struct RegionPass(Transform3D Root, Vector2I Viewport, Font Font,
        float Scale, float Horizon, Vector3 CameraNormal, float Measure, float StepDt,
        Color Fill, Color Outline, string FillHex, string OutlineHex, float Threshold);

    private readonly record struct RegionPaint(RegionLabelCandidate Item, Vector3 Position, string Text);
    private readonly record struct RegionDraw(RegionPaint Paint, float Alpha, float Target);
    private sealed class RegionBatch
    {
        internal readonly RegionPaint[] Paint = new RegionPaint[MaxActiveRegionLabels];
        internal readonly RegionDraw[] Visible = new RegionDraw[MaxActiveRegionLabels];
        internal readonly RegionInkKernel.Candidate[] Geometry = new RegionInkKernel.Candidate[MaxActiveRegionLabels];
        internal readonly RegionInkKernel.Placement[] Results = new RegionInkKernel.Placement[MaxActiveRegionLabels];
        internal Float4[] Reserved = Array.Empty<Float4>();
    }

    private RegionBatch _regionBatch;

    private (int Used, float Peak, bool Settled) PlaceRegionNames(in RegionPass pass)
    {
        var batch = _regionBatch ??= new RegionBatch();
        _regionTaken.Clear();
        var native = RegionInkKernel.Enabled && RegionInkKernel.Available;
        var camera = native ? CaptureRegionProjection(pass.StepDt) : default;
        var reserved = native ? CopyRegionObstacles(batch) : 0;
        var used = 0;
        var maxAlpha = 0f;
        var allSettled = true;
        var cursor = 0;
        while (cursor < _regionFrustumCandidates.Count && used < MaxActiveRegionLabels)
        {
            // Fill at most the free slots. Rejected labels free places for the
            // next batch, preserving the original traversal and fade cut-off.
            var count = FillRegionBatch(batch, pass, ref cursor, MaxActiveRegionLabels - used);
            if (count == 0) break;
            var accelerated = native && reserved >= 0 &&
                RegionInkKernel.TryPlace(camera, batch.Geometry.AsSpan(0, count), batch.Reserved.AsSpan(0, reserved), batch.Results);
            if (!accelerated) native = false;
            for (var i = 0; i < count; ++i)
            {
                var paint = batch.Paint[i];
                batch.Paint[i] = default;
                var result = accelerated ? batch.Results[i] : PlaceSingleRegion(batch.Geometry[i], pass.StepDt);
                var next = result.Opacity;
                _regionAlphas[paint.Item.State.MapIndex] = next;
                if (MathF.Abs(next - result.Target) > .002f) allSettled = false;
                if (next <= .01f) continue;
                if (result.Target > .01f)
                {
                    var b = result.Box;
                    _regionTaken.Add(new Rect2(b.X, b.Y, b.Z, b.W));
                    if (native) batch.Reserved[reserved++] = b;
                }
                batch.Visible[used++] = new RegionDraw(paint, next, result.Target);
                maxAlpha = Math.Max(maxAlpha, next);
            }
        }
        return (used, maxAlpha, allSettled);
    }

    // Keep an existing Label3D attached to its region even when higher priority
    // names enter or leave the view. Choose the survivors before reusing a slot
    // for a newcomer. The visual priority list still follows layout order.
    private void PaintRegionNames(int used, in RegionPass pass)
    {
        if (used == 0) return;
        RegionLabelAt(used - 1);
        var draws = _regionBatch.Visible;
        for (int i = 0; i < used; i++)
        {
            int id = draws[i].Paint.Item.State.MapIndex;
            if (_regionSlotStates[i].RegionId == id) continue;
            for (int j = 0; j < _regionSlotStates.Count; j++)
            {
                if (_regionSlotStates[j].RegionId != id) continue;
                (_regionSlotStates[i], _regionSlotStates[j]) = (_regionSlotStates[j], _regionSlotStates[i]);
                (_regionLabelPool[i], _regionLabelPool[j]) = (_regionLabelPool[j], _regionLabelPool[i]);
                break;
            }
        }
        for (int i = 0; i < used; i++)
        {
            var (paint, alpha, target) = draws[i];
            ApplyRegionLabel(i, paint.Item, paint.Text, paint.Position, alpha, target, pass);
            draws[i] = default;
        }
    }

    private int FillRegionBatch(RegionBatch batch, in RegionPass pass, ref int cursor, int capacity)
    {
        var count = 0;
        while (cursor < _regionFrustumCandidates.Count && count < capacity)
        {
            var item = _regionFrustumCandidates[cursor++];
            var id = item.State.MapIndex;
            if (_dividedRegionLabels.Contains(id)) continue;
            var old = _regionAlphas.GetValueOrDefault(id);
            if (!_flatMap && (pass.Root.Basis * item.Normal).Dot(pass.CameraNormal) <= pass.Horizon)
            {
                if (old > .01f) _regionAlphas[id] = 0f;
                continue;
            }
            var target = MapLabelPriority.RegionTargetAlpha(_mapLookAtlas, _flatMap, pass.Measure, item.Cells, true);
            string display = null;
            if (target > .01f && !CanLabelRegion(item, out display)) target = 0f;
            if (target <= .01f && old <= .01f)
            {
                if (old > 0) _regionAlphas[id] = 0;
                continue;
            }

            var position = RegionLabelPosition(item);
            if (target > .01f && !RegionCenterOnScreen(pass.Root * position, pass.Viewport))
            {
                target = 0f;
                if (old <= 0f) continue;
            }
            display ??= item.State.DisplayName;
            var title = string.IsNullOrWhiteSpace(display) ? "" : item.UpperName(display);
            batch.Paint[count] = new RegionPaint(item, position, title);
            ref var geometry = ref batch.Geometry[count++];
            geometry.Previous = old;
            geometry.Target = target;
            if (target > .01f) RegionCorners(item, title, position, pass, ref geometry);
        }
        return count;
    }

    private bool CanLabelRegion(RegionLabelCandidate item, out string display)
    {
        display = null;
        if (_lastLabelNames.TryGetValue(item.State.NationMapIndex, out var owner) &&
            string.Equals(owner, item.State.Name, StringComparison.OrdinalIgnoreCase)) return false;
        display = item.State.DisplayName;
        return !string.IsNullOrWhiteSpace(display) && !_placedCityNames.Contains(display);
    }

    private bool RegionCenterOnScreen(Vector3 world, Vector2I viewport)
    {
        if (_camera.IsPositionBehind(world)) return false;
        var point = _camera.UnprojectPosition(world);
        return point.X >= -60f && point.Y >= -30f && point.X <= viewport.X + 60f && point.Y <= viewport.Y + 30f;
    }

    private void RegionCorners(RegionLabelCandidate item, string title, Vector3 center, in RegionPass pass,
        ref RegionInkKernel.Candidate row)
    {
        var halfW = CityTextWidth(pass.Font, 36, title) * item.PixelSize * pass.Scale * .5f;
        var halfH = 36f * item.PixelSize * pass.Scale * .62f;
        var right = item.SurfaceBasis.X * halfW;
        var up = item.SurfaceBasis.Y * halfH;
        if (_flatMap)
        {
            var cos = Mathf.Cos(item.FlatRotation);
            var sin = Mathf.Sin(item.FlatRotation);
            right = new Vector3(cos, sin, 0) * halfW;
            up = new Vector3(-sin, cos, 0) * halfH;
        }
        row.BottomLeft = ToNum(pass.Root * (center - right - up));
        row.TopLeft = ToNum(pass.Root * (center - right + up));
        row.BottomRight = ToNum(pass.Root * (center + right - up));
        row.TopRight = ToNum(pass.Root * (center + right + up));
    }

    private int CopyRegionObstacles(RegionBatch batch)
    {
        var capacity = _cityTaken.Count + _countryLetterBoxes.Count + _starMarks.Count + MaxActiveRegionLabels;
        if (capacity > RegionInkKernel.MaxTaken) return -1;
        if (batch.Reserved.Length < capacity)
            batch.Reserved = new Float4[checked((int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)capacity))];
        var index = 0;
        foreach (var b in _cityTaken) batch.Reserved[index++] = InkBox(b);
        foreach (var b in _countryLetterBoxes) batch.Reserved[index++] = InkBox(b);
        foreach (var (point, _) in _starMarks) batch.Reserved[index++] = new Float4(point.X - 8, point.Y - 8, 16, 16);
        return index;
    }

    private RegionInkKernel.Frame CaptureRegionProjection(float delta)
    {
        // Godot culls against the global optical axis but includes camera
        // offsets in projection. Keep the two transforms independent.
        var view = _camera.GetViewport().GetVisibleRect().Size;
        var global = _camera.GlobalTransform;
        var optics = _camera.GetCameraTransform();
        var p = _camera.GetCameraProjection();
        return new RegionInkKernel.Frame
        {
            Origin = ToNum(global.Origin), Front = ToNum(-global.Basis.Z.Normalized()),
            Eye = ToNum(optics.Origin), Right = ToNum(optics.Basis.X),
            Up = ToNum(optics.Basis.Y), Back = ToNum(optics.Basis.Z),
            RowX = new Float4(p.X.X, p.Y.X, p.Z.X, p.W.X),
            RowY = new Float4(p.X.Y, p.Y.Y, p.Z.Y, p.W.Y),
            RowW = new Float4(p.X.W, p.Y.W, p.Z.W, p.W.W),
            Width = view.X, Height = view.Y, Near = _camera.Near,
            Step = MapLabelPriority.DefaultFadeSpeed * delta
        };
    }

    private static Float4 InkBox(Rect2 r) => new(r.Position.X, r.Position.Y, r.Size.X, r.Size.Y);

    private RegionInkKernel.Placement PlaceSingleRegion(in RegionInkKernel.Candidate row, float delta)
    {
        var target = row.Target;
        var box = default(Rect2);
        if (target > .01f)
        {
            box = ProjectRegionBounds(row);
            if (RegionCollidesWithHigherPriority(box)) target = 0;
        }
        return new RegionInkKernel.Placement { Box = InkBox(box), Target = target,
            Opacity = MapLabelPriority.StepOpacity(row.Previous, target, delta) };
    }

    private Rect2 ProjectRegionBounds(in RegionInkKernel.Candidate row)
    {
        Vector2 min = new(float.MaxValue, float.MaxValue);
        Vector2 max = new(float.MinValue, float.MinValue);
        if (!Project(row.BottomLeft) || !Project(row.TopLeft) || !Project(row.BottomRight) || !Project(row.TopRight))
            return new Rect2(-10000, -10000, 1, 1);
        return new Rect2(min, max - min).Grow(4);

        bool Project(Float3 v)
        {
            var world = new Vector3(v.X, v.Y, v.Z);
            if (_camera.IsPositionBehind(world)) return false;
            var point = _camera.UnprojectPosition(world);
            min = min.Min(point);
            max = max.Max(point);
            return true;
        }
    }
}
