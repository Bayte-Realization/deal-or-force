using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    private readonly List<(float Latitude, float Longitude)> _supportTrail = new();

    private void BuildSupportRange()
    {
        if (!HasSupportReach)
        {
            if (_supportRangePending || (IsInstanceValid(_supportRangeNode) && _supportRangeMesh.GetSurfaceCount() != 0))
                ClearSupportReach();
            if (!_supportSelectionPaintPending) return;
        }
        if (_campaign is not { } campaign || !IsInstanceValid(_supportRangeNode)) return;
        _supportRangePending = HasSupportReach;
        if (!campaign.TryEnterRead(0, true)) return;
        try
        {
            if (_supportSelectionPaintPending) RefreshSupportMarkerSelection();
            if (!_supportRangePending || campaign.ProvinceMap is null || !IsInstanceValid(_camera)) return;
            BuildSupportRangeCore();
            _supportRangePending = false;
        }
        finally { campaign.ExitRead(); }
    }

    private const int ReachSegments = 120;
    private const int ReachBands = 6;
    private readonly record struct ReachSample(Vector3 Point, bool Valid);
    private readonly record struct ReachCentre(float SinLat, float CosLat, float Longitude, float Angle);
    private readonly ReachSample[] _reachInner = new ReachSample[ReachSegments + 1];
    private readonly ReachSample[] _reachOuter = new ReachSample[ReachSegments + 1];
    private static readonly (float Sin, float Cos)[] ReachBearings = CreateReachBearings();

    private static (float Sin, float Cos)[] CreateReachBearings()
    {
        var result = new (float, float)[ReachSegments + 1];
        for (var i = 0; i <= ReachSegments; ++i)
            result[i] = MathF.SinCos(MathF.Tau * i / ReachSegments);
        return result;
    }

    private void BuildSupportRangeCore()
    {
        _supportRangeMesh.ClearSurfaces();
        CollectSupportReach();
        RememberReachCamera();
        _supportRangeVerts.Clear();
        _supportRangeColors.Clear();
        if (_supportRingsScratch.Count != 0 || _supportPathsScratch.Count != 0)
        {
            var pen = CreateReachPen();
            // The fills go under every outline, including those of neighbouring formations.
            foreach (var (formation, type, selected) in _supportRingsScratch)
                if (selected && formation.Mission != SupportCore.MissionStandby && !SupportCore.Displaced(_campaign, formation))
                    FillSupportReach(formation, type);
            foreach (var (formation, type, selected) in _supportRingsScratch)
                OutlineSupportReach(formation, type, selected, pen);
            foreach (var (formation, selected) in _supportPathsScratch)
                DrawSupportTrail(formation, selected, pen);
        }
        PublishSupportReach();
    }

    private void CollectSupportReach()
    {
        var player = _campaign.Player;
        var supportMap = _campaign.ProvinceMap;
        var rings = _supportRingsScratch;
        var paths = _supportPathsScratch;
        var deduplicate = _supportDedupScratch;
        rings.Clear();
        paths.Clear();
        deduplicate.Clear();
        foreach (var candidate in _campaign.SupportFormations)
        {
            if (candidate.NationId != player?.Id) continue;
            var selected = _selectedSupportIds.Contains(candidate.Id);
            if (!selected && !_showAllSupportRanges) continue;
            if (!SupportCore.Enabled(_campaign, candidate.TypeId)) continue;
            // A column on the road has no ring - it reaches nothing until it has arrived - but it has a path.
            if (candidate.Route.Count > 0) { paths.Add((candidate, selected)); continue; }
            if (!GlobeLineSanity.TryValidateProvinceId(candidate.BaseProvinceId, supportMap.ProvinceCount, supportMap.ProvinceCenterCell))
                continue;
            if (!SupportTypeCatalog.TryGet(candidate.TypeId, out var candidateType)) continue;
            if (!deduplicate.Add((candidate.BaseProvinceId, candidate.TypeId, candidate.Mission, selected))) continue;
            rings.Add((candidate, candidateType, selected));
        }
    }

    private void RememberReachCamera()
    {
        _supportRangeProjection = _flatMap;
        _supportRangeFlatX = _flatX;
        _supportRangeFlatZoom = _flatZoom;
        _supportRangeViewDistance = ViewDistance;
        _supportRangeCamNormal = _flatMap ? Vector3.Back
            : (GlobeLineSanity.TrySafeNormalize(ToNum(_camera.GlobalPosition), out var camNorm) ? ToGd(camNorm) : Vector3.Back);
        _supportRangeViewport = Size;
        _nextSupportRangeRefreshMs = Time.GetTicksMsec() + 50;
    }

    private void PublishSupportReach()
    {
        if (_supportRangeVerts.Count > 0)
        {
            _supportRangeArrays[(int)Mesh.ArrayType.Vertex] = _supportRangeVerts.ToArray();
            _supportRangeArrays[(int)Mesh.ArrayType.Color] = _supportRangeColors.ToArray();
            _supportRangeMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, _supportRangeArrays);
            _supportRangeArrays[(int)Mesh.ArrayType.Vertex] = default;
            _supportRangeArrays[(int)Mesh.ArrayType.Color] = default;
        }
        _supportRangeNode.Visible = _supportRangeMesh.GetSurfaceCount() > 0 && MilitaryMarkersEnabled && (_flatMap || ViewDistance <=
            Ui.Metric(_supportOverlay ? "support.overlay_distance" : "support.marker_distance", _supportOverlay ? 17f : 10.8f));

    }

    private bool TryReachCentre(SupportFormation formation, SupportTypeDefinition type, out ReachCentre centre)
    {
        centre = default;
        var map = _campaign.ProvinceMap;
        var home = map.CenterOf(formation.BaseProvinceId);
        if (!GlobeLineSanity.IsValidGeo(home.Latitude, home.Longitude)) return false;
        var (sinLat, cosLat) = MathF.SinCos(Mathf.DegToRad(home.Latitude));
        var angle = GlobeLineSanity.SafeClamp(SupportCore.ReachKm(_campaign, type) / 6371f, .002f, MathF.PI, .002f);
        centre = new ReachCentre(sinLat, cosLat, Mathf.DegToRad(home.Longitude), angle);
        return true;
    }

    private void SampleReachBand(ReachCentre centre, int band, ReachSample[] samples)
    {
        var (sin, cos) = MathF.SinCos(centre.Angle * (band / (float)ReachBands));
        for (var i = 0; i <= ReachSegments; i++)
        {
            var bearing = ReachBearings[i];
            var latitude = MathF.Asin(GlobeLineSanity.ClampUnit(
                centre.SinLat * cos + centre.CosLat * sin * bearing.Cos));
            var longitude = centre.Longitude + MathF.Atan2(bearing.Sin * sin * centre.CosLat,
                cos - centre.SinLat * MathF.Sin(latitude));
            samples[i] = ProjectReachPoint(Mathf.RadToDeg(latitude),
                GlobeLineSanity.WrapLongitude(Mathf.RadToDeg(longitude)));
        }
    }

    private ReachSample ProjectReachPoint(float lat, float lon)
    {
        if (!GlobeLineSanity.IsValidGeo(lat, lon)) return default;
        var point = _flatMap ? LocalFlatPoint(lat, lon, FlatLineZ + .001f)
            : LocalSurfacePoint(lat, lon, SurfaceLineRadius * 1.0007f);
        return new(point, GlobeLineSanity.IsValidEmittedVertex(ToNum(point), _flatMap, _flatX));
    }

    private void FillSupportReach(SupportFormation formation, SupportTypeDefinition type)
    {
        if (!TryReachCentre(formation, type, out var centre)) return;
        var fill = SupportArmColour(type.Kind) with { A = Ui.Metric("support.reach_fill_alpha", .08f) };
        // One projection per sample. Adjacent triangles and the next band share their endpoints.
        var inner = _reachInner;
        var outer = _reachOuter;
        SampleReachBand(centre, 0, inner);
        for (var band = 1; band <= ReachBands; band++)
        {
            SampleReachBand(centre, band, outer);
            FillReachBand(inner, outer, band == 1, fill);
            (inner, outer) = (outer, inner);
        }
    }

    private void FillReachBand(ReachSample[] inner, ReachSample[] outer, bool centre, Color fill)
    {
        var edgeCap = _flatMap ? 8.5f : 4.5f;
        for (var i = 0; i < ReachSegments; i++)
        {
            if (!(inner[i].Valid && inner[i+1].Valid && outer[i].Valid && outer[i+1].Valid)) continue;
            var a = inner[i].Point;
            var b = inner[i+1].Point;
            var c = outer[i].Point;
            var d = outer[i+1].Point;
            if (_flatMap && ReachBandWraps(a, b, c, d)) continue;
            ReachTriangle(a, c, d, fill, edgeCap);
            if (!centre) ReachTriangle(a, d, b, fill, edgeCap);
        }
    }

    private static bool ReachBandWraps(Vector3 a, Vector3 b, Vector3 c, Vector3 d) =>
        ReachWraps(a, b) || ReachWraps(a, c) || ReachWraps(c, d) || ReachWraps(a, d) || ReachWraps(d, b);

    private void OutlineSupportReach(SupportFormation formation, SupportTypeDefinition type, bool selected, ReachPen pen)
    {
        if (!TryReachCentre(formation, type, out var centre)) return;
        var resting = formation.Mission == SupportCore.MissionStandby;
        var colour = ReachOutlineColour(SupportArmColour(type.Kind), SupportCore.Displaced(_campaign, formation), selected, resting);
        var width = GlobeLineSanity.SafeClamp(Ui.Metric(selected ? "support.reach_width_pixels" :
            "support.reach_idle_width_pixels", selected ? 1.2f : .7f), .5f, 3f, 1f);
        SampleReachBand(centre, ReachBands, _reachOuter);
        for (var i = 0; i < ReachSegments; i++)
        {
            if (resting && i % 4 >= 2) continue;
            var a = _reachOuter[i];
            var b = _reachOuter[i+1];
            if (a.Valid && b.Valid) ReachRibbon(a.Point, b.Point, colour, width, pen);
        }
    }

    private static Color ReachOutlineColour(Color arm, bool displaced, bool selected, bool resting)
    {
        if (displaced) return new Color(.85f, .35f, .33f, selected ? .9f : .35f);
        if (selected) return arm with { A = resting ? .72f : .95f };
        return arm with { A = resting ? .16f : .34f };
    }

    private void DrawSupportTrail(SupportFormation formation, bool selected, ReachPen pen)
    {
        if (!SupportTypeCatalog.TryGet(formation.TypeId, out var pathType)) return;
        var colour = SupportArmColour(pathType.Kind) with { A = selected ? .92f : .30f };
        LongRangeMovement.Trail(_campaign, formation, _supportTrail);
        var dash = 0;
        for (var leg = 1; leg < _supportTrail.Count; leg++)
        {
            var from = _supportTrail[leg - 1];
            var to = _supportTrail[leg];
            if (!GlobeLineSanity.IsValidGeo(from.Latitude, from.Longitude) ||
                !GlobeLineSanity.IsValidGeo(to.Latitude, to.Longitude))
                continue;
            var legKm = SupportLegKm(from, to);
            if (!float.IsFinite(legKm)) continue;
            var pieces = Math.Clamp((int)(legKm / 40f), 1, 40);
            for (var piece = 0; piece < pieces; piece++, dash++)
            {
                if (dash % 2 == 1) continue;
                if (!TrySupportPathPoint(from, to, piece / (float)pieces, out var a) ||
                    !TrySupportPathPoint(from, to, (piece + 1) / (float)pieces, out var b))
                    continue;
                ReachRibbon(a, b, colour, selected ? 1.6f : .8f, pen);
            }
        }
    }

    private static float SupportLegKm((float Latitude, float Longitude) a, (float Latitude, float Longitude) b)
    {
        var radians = MathF.PI / 180f;
        var sinLat = MathF.Sin((b.Latitude - a.Latitude) * radians * .5f);
        var sinLon = MathF.Sin((b.Longitude - a.Longitude) * radians * .5f);
        var h = sinLat * sinLat + MathF.Cos(a.Latitude * radians) * MathF.Cos(b.Latitude * radians) * sinLon * sinLon;
        return 6371f * 2f * MathF.Asin(GlobeLineSanity.ClampUnit(MathF.Sqrt(MathF.Max(0f, h))));
    }

    private bool TrySupportPathPoint((float Latitude, float Longitude) a, (float Latitude, float Longitude) b, float t, out Vector3 pt)
    {
        // The same great circle the card travels along (LongRangeMovement.Between).
        var (lat, lon) = LongRangeMovement.Between(a, b, t);
        if (!GlobeLineSanity.IsValidGeo(lat, lon))
        {
            pt = default;
            return false;
        }
        pt = _flatMap ? LocalFlatPoint(lat, lon, FlatLineZ + .0012f) : LocalSurfacePoint(lat, lon, SurfaceLineRadius * 1.0008f);
        return GlobeLineSanity.IsValidEmittedVertex(ToNum(pt), _flatMap, _flatX);
    }

    private readonly record struct ReachPen(float MinDepth, float MaxSpan, float MaxEdge, float Horizon, Vector3 View);

    private ReachPen CreateReachPen()
    {
        var pos = _camera.GlobalPosition;
        var horizon = GlobeRadius / Math.Max(GlobeRadius, GlobeLineSanity.FiniteOr(pos.Length(), GlobeRadius));
        var view = GlobeLineSanity.TrySafeNormalize(ToNum(pos), out var normal) ? ToGd(normal) : Vector3.Zero;
        return new(MathF.Max(.05f, GlobeLineSanity.FiniteOr(_camera.Near, .05f)),
            GlobeLineSanity.FiniteOr(MathF.Max(Size.X, Size.Y), 1920f) * 1.5f + 512f,
            _flatMap ? GlobeLineSanity.MaxFlatSegmentLength : GlobeLineSanity.MaxGlobeSegmentLength,
            horizon, view);
    }

    private void ReachRibbon(Vector3 a, Vector3 b, Color colour, float width, ReachPen pen)
    {
        if (_flatMap && ReachWraps(a, b)) return;
        if (!_flatMap && a.Normalized().Dot(pen.View) < pen.Horizon && b.Normalized().Dot(pen.View) < pen.Horizon) return;
        var worldA = _supportRangeNode.ToGlobal(a);
        var worldB = _supportRangeNode.ToGlobal(b);
        if (_camera.IsPositionBehind(worldA) || _camera.IsPositionBehind(worldB)) return;
        var depthA = -_camera.ToLocal(worldA).Z;
        var depthB = -_camera.ToLocal(worldB).Z;
        if (depthA < pen.MinDepth || depthB < pen.MinDepth) return;
        var screenA = _camera.UnprojectPosition(worldA);
        var screenB = _camera.UnprojectPosition(worldB);
        if (!GlobeLineSanity.IsValidScreenRibbonSegment(ToNum(screenA), ToNum(screenB), depthA, depthB, pen.MinDepth, pen.MaxSpan))
            return;
        if (!GlobeLineSanity.TrySafeNormalize(new System.Numerics.Vector3(screenB.X - screenA.X, screenB.Y - screenA.Y, 0f), out var dirNum))
            return;
        var normal = new Vector2(-dirNum.Y, dirNum.X) * GlobeLineSanity.SafeClamp(width, 0.2f, 6f, 1f) * .5f;
        var ai = _supportRangeNode.ToLocal(_camera.ProjectPosition(screenA - normal, depthA));
        var ao = _supportRangeNode.ToLocal(_camera.ProjectPosition(screenA + normal, depthA));
        var bi = _supportRangeNode.ToLocal(_camera.ProjectPosition(screenB - normal, depthB));
        var bo = _supportRangeNode.ToLocal(_camera.ProjectPosition(screenB + normal, depthB));
        ReachTriangle(ai, ao, bo, colour, pen.MaxEdge);
        ReachTriangle(ai, bo, bi, colour, pen.MaxEdge);
    }

    private void ReachTriangle(Vector3 p, Vector3 q, Vector3 r, Color colour, float edgeCap)
    {
        if (_flatMap && (ReachWraps(p, q) || ReachWraps(q, r) || ReachWraps(r, p))) return;
        if (!GlobeLineSanity.IsValidEmittedEdge(ToNum(p), ToNum(q), _flatMap, _flatX, edgeCap) ||
            !GlobeLineSanity.IsValidEmittedEdge(ToNum(q), ToNum(r), _flatMap, _flatX, edgeCap) ||
            !GlobeLineSanity.IsValidEmittedEdge(ToNum(r), ToNum(p), _flatMap, _flatX, edgeCap))
            return;
        _supportRangeVerts.Add(p);
        _supportRangeColors.Add(colour);
        _supportRangeVerts.Add(q);
        _supportRangeColors.Add(colour);
        _supportRangeVerts.Add(r);
        _supportRangeColors.Add(colour);
    }

    private static bool ReachWraps(Vector3 p, Vector3 q) => MathF.Abs(p.X - q.X) > FlatMapWidth * .5f;
}
