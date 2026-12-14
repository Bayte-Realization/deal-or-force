using System;
using Godot;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    // One common, almost flush overlay shell; physical 3D relief samples the actual
    // terrain heightmap at each overlay's geographic coordinate so coastal/lowland points
    // sit flush on the coast while mountain cities, divisions, and front lines climb peaks.
    private byte[] _reliefHeightGrid;
    private int _reliefHeightWidth;
    private int _reliefHeightHeight;
    private float _reliefDisplacement;
    private float _reliefOceanDepth;
    private ImageTexture _reliefHeightTexture;
    private bool? _cachedReliefMeshEnabled;
    private float _cachedReliefMeshTier = -1f;
    private const float SurfaceLineRadius = GlobeRadius * 1.0012f;
    private const float SurfaceMarkerRadius = GlobeRadius * 1.0022f;
    private const float SurfaceTextRadius = GlobeRadius * 1.0010f;
    private const float FlatLineZ = 0.004f;
    private const float FlatMarkerZ = 0.007f;
    private const float FlatTextZ = 0.009f;

    private void ApplyReliefMeshSubdivision(bool enabled, float tier)
    {
        if (_cachedReliefMeshEnabled == enabled && Mathf.IsEqualApprox(_cachedReliefMeshTier, tier))
            return;
        _cachedReliefMeshEnabled = enabled;
        _cachedReliefMeshTier = tier;

        var high = enabled && tier < 0.5f;
        var medium = enabled && !high && tier < 1.5f;
        if (IsInstanceValid(_globeNode) && _globeNode.Mesh is SphereMesh sphere)
        {
            var targetRadial = high ? 768 : medium ? 384 : 256;
            var targetRings = high ? 384 : medium ? 192 : 128;
            if (sphere.RadialSegments != targetRadial) sphere.RadialSegments = targetRadial;
            if (sphere.Rings != targetRings) sphere.Rings = targetRings;
        }
        if (_flatQuads is not null)
        {
            var subW = high ? 512 : medium ? 256 : 0;
            var subD = high ? 256 : medium ? 128 : 0;
            for (var i = 0; i < _flatQuads.Length; i++)
            {
                var quad = _flatQuads[i];
                if (quad is null) continue;
                if (quad.SubdivideWidth != subW) quad.SubdivideWidth = subW;
                if (quad.SubdivideDepth != subD) quad.SubdivideDepth = subD;
            }
        }
    }

    private static float SmoothStepGlsl(float edge0, float edge1, float x)
    {
        var denom = edge1 - edge0;
        var t = MathF.Abs(denom) < 1e-6f
            ? (x >= edge1 ? 1f : 0f)
            : Math.Clamp((x - edge0) / denom, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private float SampleReliefRaw(float u, float v)
    {
        var grid = _reliefHeightGrid;
        var w = _reliefHeightWidth;
        var h = _reliefHeightHeight;
        if (grid is null || w <= 0 || h <= 0) return 0f;
        u -= MathF.Floor(u);
        v = Math.Clamp(v, 0f, 1f);
        var fx = u * (w - 1);
        var fy = v * (h - 1);
        var x0 = (int)fx;
        var y0 = (int)fy;
        var x1 = x0 + 1 < w ? x0 + 1 : 0;
        var y1 = y0 + 1 < h ? y0 + 1 : y0;
        var tx = fx - x0;
        var ty = fy - y0;
        var s00 = grid[y0 * w + x0];
        var s10 = grid[y0 * w + x1];
        var s01 = grid[y1 * w + x0];
        var s11 = grid[y1 * w + x1];
        var top = s00 + (s10 - s00) * tx;
        var bot = s01 + (s11 - s01) * tx;
        return (top + (bot - top) * ty) / 255f;
    }

    private float ReliefLiftFromHeight(float h, float v, bool flat)
    {
        var hLand = MathF.Max(0f, h - 0.015f) / 0.985f;
        if (hLand <= 0f) return 0f;
        var vClamped = Math.Clamp(v, 0f, 1f);
        var poleFade = flat ? 1f : SmoothStepGlsl(0.495f, 0.435f, MathF.Abs(vClamped - 0.5f));
        var projScale = flat ? 1.95f : 1.0f;
        return MathF.Pow(hLand, 0.85f) * _reliefDisplacement * poleFade * projScale;
    }

    private float LocalReliefLift(float latitude, float longitude, bool flat)
    {
        if (_reliefDisplacement <= 0.0001f || _reliefHeightGrid is null || _reliefHeightWidth <= 0 || _reliefHeightHeight <= 0)
            return 0f;
        var u = (longitude + 180f) / 360f;
        var v = (90f - latitude) / 180f;
        var hCenter = SampleReliefRaw(u, v);
        // Tiny half-triangle neighborhood keeps markers on steep slopes clear of chord faces
        // while keeping sea level and coastal plains strictly at 0.
        var du = 0.5f / _reliefHeightWidth;
        var dv = 0.5f / _reliefHeightHeight;
        var hNb = MathF.Max(
            MathF.Max(SampleReliefRaw(u + du, v), SampleReliefRaw(u - du, v)),
            MathF.Max(SampleReliefRaw(u, v + dv), SampleReliefRaw(u, v - dv)));
        var h = MathF.Max(hCenter, hCenter + (hNb - hCenter) * 0.45f);
        return ReliefLiftFromHeight(h, v, flat);
    }

    /// <summary>
    /// Peak terrain relief across a label's physical footprint on the globe or flat map,
    /// plus spherical tangent-quad sagitta compensation so multi-letter glyphs and offset
    /// labels clear mountain ridges instead of clipping into adjacent peaks.
    /// </summary>
    private float MaxReliefLiftAround(float latitude, float longitude, float radiusWorldUnits, bool flat)
    {
        if (_reliefDisplacement <= 0.0001f || _reliefHeightGrid is null || _reliefHeightWidth <= 0 || _reliefHeightHeight <= 0)
            return 0f;
        if (radiusWorldUnits <= 0f)
            return LocalReliefLift(latitude, longitude, flat);

        var dLatDeg = Math.Clamp(radiusWorldUnits / GlobeRadius * (180f / MathF.PI), 0.12f, 4.5f);
        var cosLat = MathF.Max(0.22f, MathF.Cos(Mathf.DegToRad(latitude)));
        var dLonDeg = Math.Clamp(dLatDeg / cosLat, 0.12f, 8.0f);

        var uniformPoleFade = flat || MathF.Abs(latitude) + dLatDeg <= 78.3f;
        var maxH = 0f;
        var maxLift = 0f;
        for (var iy = -2; iy <= 2; iy++)
        {
            var sLat = Math.Clamp(latitude + iy * 0.5f * dLatDeg, -89.5f, 89.5f);
            var v = (90f - sLat) / 180f;
            for (var ix = -2; ix <= 2; ix++)
            {
                var sLon = longitude + ix * 0.5f * dLonDeg;
                var sample = SampleReliefRaw((sLon + 180f) / 360f, v);
                if (uniformPoleFade)
                {
                    if (sample > maxH) maxH = sample;
                }
                else
                {
                    var lift = ReliefLiftFromHeight(sample, v, flat);
                    if (lift > maxLift) maxLift = lift;
                }
            }
        }
        if (uniformPoleFade)
            maxLift = ReliefLiftFromHeight(maxH, (90f - latitude) / 180f, flat);

        var sagitta = flat ? 0f : (radiusWorldUnits * radiusWorldUnits) / (2f * GlobeRadius);
        return maxLift + sagitta;
    }

    private float LocalGlobeRadius(float latitude, float longitude, float baseRadius) =>
        baseRadius + LocalReliefLift(latitude, longitude, flat: false);

    private float LocalFlatZ(float latitude, float longitude, float baseZ) =>
        baseZ + LocalReliefLift(latitude, longitude, flat: true);

    private Vector3 LocalSurfacePoint(float latitude, float longitude, float baseRadius) =>
        SurfacePoint(latitude, longitude, LocalGlobeRadius(latitude, longitude, baseRadius));

    private Vector3 LocalFlatPoint(float latitude, float longitude, float baseZ) =>
        FlatPoint(latitude, longitude, LocalFlatZ(latitude, longitude, baseZ));

    private Vector3 LocalSurfaceLabelPoint(float latitude, float longitude, float baseRadius, float footprintRadius) =>
        SurfacePoint(latitude, longitude, baseRadius + MaxReliefLiftAround(latitude, longitude, footprintRadius, flat: false));

    private Vector3 LocalFlatLabelPoint(float latitude, float longitude, float baseZ, float footprintRadius) =>
        FlatPoint(latitude, longitude, baseZ + MaxReliefLiftAround(latitude, longitude, footprintRadius, flat: true));

    private Vector3 LocalSurfacePointFromNormal(Vector3 normal, float baseRadius)
    {
        if (normal.LengthSquared() < 1e-8f) return Vector3.Zero;
        var unit = normal.Normalized();
        if (_reliefDisplacement <= 0.0001f || _reliefHeightGrid is null)
            return unit * baseRadius;
        var geo = GeographicFromNormal(unit);
        return unit * LocalGlobeRadius(geo.Latitude, geo.Longitude, baseRadius);
    }

    private Vector3 LocalFlatPointFromWorld(Vector3 point, float baseZ)
    {
        if (_reliefDisplacement <= 0.0001f || _reliefHeightGrid is null)
            return point with { Z = baseZ };
        var lon = WrappedFlatX(point.X) / FlatMapWidth * 360f;
        var lat = Math.Clamp(point.Y / FlatMapHeight * 180f, -89.9f, 89.9f);
        return new Vector3(point.X, point.Y, baseZ + LocalReliefLift(lat, lon, flat: true));
    }

    private void ApplyReliefState(float displacement, float oceanDepth)
    {
        var changed = !Mathf.IsEqualApprox(_reliefDisplacement, displacement) ||
                      !Mathf.IsEqualApprox(_reliefOceanDepth, oceanDepth);
        _reliefDisplacement = displacement;
        _reliefOceanDepth = oceanDepth;
        SyncWeatherReliefShells();
        if (!changed) return;
        _cityDirty = true;
        _settlementClock = 1.0;
        if (!_mapApplied) return;
        _routeFingerprint = int.MinValue;
        _fleetRouteFingerprint = int.MinValue;
        _tradeLaneFingerprint = int.MinValue;
        ReprojectWorldDecorations();
        ReprojectSupportMarkers(true);
        BuildFrontPreview();
    }

    /// <summary>
    /// Names of the shader uniforms that can be set on every frame - while the camera moves, the sun turns, the clouds
    /// drift, a blast burns or the battles are read - made once. A string passed to SetShaderParameter becomes a new StringName on each call.
    /// One-off calls keep their strings, and so does paper_mix (GlobeMapLook): MapLookTests reads the uniforms the look
    /// sets from its string literals, and it is sent only when the share moves by more than 0.002.
    /// </summary>
    private static class FrameUniform
    {
        public static readonly StringName DetailMix = "detail_mix";
        public static readonly StringName ProvinceDetail = "province_detail";
        public static readonly StringName PaperFade = "paper_fade";
        public static readonly StringName FlatMap = "flat_map";
        public static readonly StringName SunDirection = "sun_direction";
        public static readonly StringName SunDir = "sun_dir";
        public static readonly StringName NightSun = "night_sun";
        public static readonly StringName Spread = "spread";
        public static readonly StringName Presence = "presence";
        public static readonly StringName Opacity = "opacity";
        public static readonly StringName Wind = "wind";
        public static readonly StringName RealisticCumulus = "realistic_cumulus";
        public static readonly StringName EdgeSoftness = "edge_softness";
        public static readonly StringName DetailStrength = "detail_strength";
        public static readonly StringName Heat = "heat";
        public static readonly StringName Fade = "fade";
        public static readonly StringName Glow = "glow";
        public static readonly StringName Erode = "erode";
        public static readonly StringName Radius = "radius";
        public static readonly StringName Width = "width";
        public static readonly StringName Scar = "scar";
        public static readonly StringName QualityTier = "quality_tier";
    }

    private bool AnyRegionBadgeActive()
    {
        if (_regionBadges.Count == 0) return false;
        foreach (var badge in _regionBadges.Values)
            if (badge.Alpha > 0f) return true;
        return false;
    }
}
