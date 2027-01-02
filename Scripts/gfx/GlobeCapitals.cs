using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Capital marks (thin ink ring around the capital star) + 1-draw-call night city lights scaled by population and GDP.
/// Presentation-only: zero simulation mutation, zero texture units added to globe shader.
/// </summary>
public sealed partial class GlobePresentation
{
    private const int UrbanGlowMaxClusters = 240;

    // One material for this globe's star texture. Each capital needs only its existing sprite.
    private ShaderMaterial _capitalInk;

    private MultiMeshInstance3D _urbanGlowNode;
    private ShaderMaterial _urbanGlowMaterial;
    private int _urbanGlowRevision = int.MinValue;
    private int _urbanGlowCityCount = -1;
    private float _urbanGlowQualityTier = -1f;
    private readonly List<(float Lat, float Lon, float Intensity, float Radius)> _urbanGlowAnchors = new(UrbanGlowMaxClusters);

    private const string CapitalHaloShader = """
shader_type spatial;
render_mode unshaded, blend_mix, cull_disabled, depth_draw_never, shadows_disabled;
uniform vec3 ink_color : source_color = vec3(0.10, 0.09, 0.08);
uniform sampler2D insignia : source_color, filter_linear_mipmap_anisotropic, repeat_disable;
uniform vec2 extent;
void vertex() {
    VERTEX.xy *= extent;
}
void fragment() {
    vec2 p = UV * 2.0 - 1.0;
    float r = length(p);
    float aa = max(fwidth(r), 0.01);
    vec2 glyph = p * extent;
    vec4 star = texture(insignia, glyph * 0.5 + 0.5) * COLOR;
    if (max(abs(glyph.x), abs(glyph.y)) > 1.0) star.a = 0.0;
    float ring = 1.0 - smoothstep(0.04, 0.04 + aa, abs(r - 0.80));
    float wash = 0.25 * (1.0 - smoothstep(0.73, 0.84, r));
    float under = max(wash, ring * 0.90) * (1.0 - star.a);
    float opacity = star.a + under;
    if (opacity < 0.01) discard;
    ALBEDO = (star.rgb * star.a + ink_color * under) / opacity;
    ALPHA = opacity;
}
""";

    private const string UrbanGlowShader = """
shader_type spatial;
render_mode unshaded, blend_add, cull_disabled, depth_draw_never, shadows_disabled;
uniform vec3 sun_direction = vec3(0.35, 0.55, 0.75);
uniform float paper_fade = 1.0;
varying vec3 world_norm;
void vertex() {
    world_norm = normalize((MODEL_MATRIX * vec4(0.0, 0.0, 1.0, 0.0)).xyz);
}
void fragment() {
    vec2 p = UV * 2.0 - 1.0;
    float r = length(p);
    if (r > 1.0) discard;
    float core = exp(-r * r * 5.6);
    float halo = pow(max(1.0 - r, 0.0), 2.4) * 0.45;
    float sun_dot = dot(normalize(world_norm), normalize(sun_direction));
    // City lights belong to the night: nothing on the day side or on the flat map (no glow).
    float twilight = 1.0 - smoothstep(-0.30, 0.05, sun_dot);
    float energy = (core * 0.72 + halo) * COLOR.a * twilight * paper_fade;
    vec3 warm = mix(vec3(0.96, 0.62, 0.26), vec3(1.00, 0.88, 0.58), core);
    ALBEDO = warm * energy;
    ALPHA = clamp(energy, 0.0, 0.92);
}
""";

    private ShaderMaterial CapitalInk()
    {
        if (_capitalInk is not null) return _capitalInk;
        _capitalInk = new ShaderMaterial
        {
            Shader = new Shader { Code = CapitalHaloShader },
            RenderPriority = 6
        };
        _capitalInk.SetShaderParameter("insignia", _capitalTexture);
        _capitalInk.SetShaderParameter("extent", CapitalHaloScale * new Vector2(1f,
            (float)_capitalTexture.GetWidth() / Math.Max(1, _capitalTexture.GetHeight())));
        return _capitalInk;
    }

    private void ApplyCapitalAndUrbanQualityTier(float tier)
    {
        if (!Mathf.IsEqualApprox(_urbanGlowQualityTier, tier))
        {
            _urbanGlowQualityTier = tier;
            _urbanGlowRevision = int.MinValue;
        }
    }

    /// <summary>
    /// A capital is a mark on the map, not a sign facing the viewer. Geographic east/north
    /// are its permanent axes; only a projection change replaces that frame with flat axes.
    /// Attaches one thin ink ring, identical on the globe and the flat atlas.
    /// </summary>
    private Vector3 CapitalMarkerPosition(float latitude, float longitude)
    {
        var reliefActive = _reliefDisplacement > 0.0001f;
        var reliefBias = reliefActive ? 0.004f : 0f;
        var footprint = reliefActive ? 0.045f : 0f;
        return _flatMap
            ? LocalFlatLabelPoint(latitude, longitude, FlatMarkerZ + reliefBias, footprint)
            : LocalSurfaceLabelPoint(latitude, longitude, SurfaceMarkerRadius + reliefBias, footprint);
    }

    private void PlaceCapitalMarker(Node3D node, Vector3 normal)
    {
        var geographic = GeographicFromNormal(normal);
        node.Position = CapitalMarkerPosition(geographic.Latitude, geographic.Longitude);
        OrientSurfaceCounter(node, normal);
        if (node is Sprite3D star)
        {
            if (ReferenceEquals(star.Texture, _capitalTexture)) star.MaterialOverride = CapitalInk();
            star.PixelSize = 1f / Math.Max(1, _capitalTexture.GetWidth());
            if (IsInstanceValid(_camera)) SizeCapitalMarker(star, CapitalSizing());
        }
    }

    private const float CapitalHaloScale = 1.85f;
    private const float CapitalRingOuter = 0.86f;

    // Project once per view, then apply the depth of each tangent sprite. Projection is
    // linear in depth on the globe, and independent of depth on the flat map.
    private readonly record struct StarSizing(Transform3D View, float Pixel, float Cap, float Ground);

    private StarSizing CapitalSizing()
    {
        if (_flatMap)
            return new(Transform3D.Identity, _camera.Size / Math.Max(1f, _camera.GetViewport().GetVisibleRect().Size.Y),
                Math.Clamp(Ui.Metric("map.flat_capital_pixels", 14f), 8f, 24f), float.PositiveInfinity);
        var pixel = _camera.ProjectPosition(Vector2.Zero, 1f).DistanceTo(_camera.ProjectPosition(Vector2.Down, 1f));
        return new(_camera.GlobalTransform.AffineInverse(), Math.Max(1e-7f, pixel),
            Math.Clamp(Ui.Metric("map.globe_capital_pixels", 18f), 8f, 30f),
            Math.Clamp(Ui.Metric("map.globe_capital_world_width", .026f), .008f, .08f));
    }

    // Reserve the largest visible ring at this zoom. Always reserving the close-up
    // size detached names from small stars on a zoomed-out globe.
    private float CapitalRingAcrossPixels()
    {
        var sizing = CapitalSizing();
        var depth = Math.Max(.001f, -sizing.View.Origin.Z - SurfaceMarkerRadius - .005f);
        var pixels = Math.Min(sizing.Cap, sizing.Ground / (sizing.Pixel * depth));
        return pixels * CapitalHaloScale * CapitalRingOuter;
    }

    private void SizeCapitalMarker(Sprite3D star, in StarSizing sizing)
    {
        var depth = _flatMap ? 1f : Math.Max(.001f, -(sizing.View * star.GlobalPosition).Z);
        star.Scale = Vector3.One * Math.Min(sizing.Ground, sizing.Cap * sizing.Pixel * depth);
    }

    private void UpdateCapitalMarkerScale(bool force = false)
    {
        if (!IsInstanceValid(_camera)) return;
        var sizing = CapitalSizing();
        foreach (var (node, _) in _capitalMarkers)
        {
            if (node is not Sprite3D star || !IsInstanceValid(star)) continue;
            if (force || star.Visible) SizeCapitalMarker(star, sizing);
        }
    }

    /// <summary>
    /// 1-draw-call city lights on the night side, scaled by real state population and GDP.
    /// Zero invented settlements, zero per-frame allocations, cleanly muted in paper mode & MobileLow.
    /// </summary>
    private bool? _cachedUrbanGlowVisible;
    private Vector3 _cachedUrbanSunDir = new(float.NaN, float.NaN, float.NaN);
    private float _cachedUrbanPaperFade = float.NaN;

    private bool ShowCityLights(float tier) =>
        !_mapLookPaper && tier < 1.5f && !_flatMap && DayNightEnabled && Simulation.WorldLayers.On("cities");

    private void UpdateUrbanGlowClusters()
    {
        if (!_mapApplied || _campaign is null) return;
        if (!IsInstanceValid(_skyWorld)) return;
        var tier = CurrentShaderQualityTier();
        var show = ShowCityLights(tier);
        if (show && !IsInstanceValid(_urbanGlowNode)) CreateUrbanGlow();
        if (_cachedUrbanGlowVisible != show && IsInstanceValid(_urbanGlowNode))
        {
            _cachedUrbanGlowVisible = show;
            _urbanGlowNode.Visible = show;
        }
        if (!show) return;
        SyncUrbanLighting();
        RefreshUrbanLights(tier);
    }

    private void RefreshUrbanLights(float tier)
    {
        var rev = _campaign.MapRevision;
        var cityCount = Math.Min(_cities.Count, _cityAnchors.Length);
        if (rev == _urbanGlowRevision && cityCount == _urbanGlowCityCount && Mathf.IsEqualApprox(_urbanGlowQualityTier, tier))
            return;

        _urbanGlowRevision = rev;
        _urbanGlowCityCount = cityCount;
        _urbanGlowQualityTier = tier;
        RebuildUrbanGlowInstances(tier);
    }

    private void CreateUrbanGlow()
    {
        _urbanGlowMaterial = new ShaderMaterial
        {
            Shader = new Shader { Code = UrbanGlowShader },
            RenderPriority = 4
        };
        _cachedUrbanSunDir = new(float.NaN, float.NaN, float.NaN);
        _cachedUrbanPaperFade = float.NaN;
        _cachedUrbanGlowVisible = true;
        _urbanGlowRevision = int.MinValue;
        var mm = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            Mesh = new QuadMesh { Size = Vector2.One },
            InstanceCount = UrbanGlowMaxClusters,
            VisibleInstanceCount = 0
        };
        _urbanGlowNode = new MultiMeshInstance3D
        {
            Name = "UrbanDuskGlow",
            CustomAabb = new Aabb(new Vector3(-120f, -120f, -120f), new Vector3(240f, 240f, 240f)),
            Multimesh = mm,
            MaterialOverride = _urbanGlowMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            GIMode = GeometryInstance3D.GIModeEnum.Disabled
        };
        _skyWorld.AddChild(_urbanGlowNode);
    }

    private void SyncUrbanLighting()
    {
        if (IsInstanceValid(_daySun))
        {
            var sunDir = _daySun.GlobalBasis.Z;
            if (!sunDir.IsEqualApprox(_cachedUrbanSunDir))
            {
                _cachedUrbanSunDir = sunDir;
                _urbanGlowMaterial.SetShaderParameter(FrameUniform.SunDirection, sunDir);
            }
        }
        var paperFade = 1f - Math.Clamp(_cachedPaperMix, 0f, 1f);
        if (paperFade == _cachedUrbanPaperFade) return;
        if (paperFade is > 0f and < 1f && MathF.Abs(paperFade - _cachedUrbanPaperFade) <= 0.001f) return;
        _cachedUrbanPaperFade = paperFade;
        _urbanGlowMaterial.SetShaderParameter(FrameUniform.PaperFade, paperFade);
    }

    private void RebuildUrbanGlowInstances(float tier)
    {
        if (_urbanGlowNode?.Multimesh is not { } mm || _campaign?.ProvinceMap is null) return;
        EnsureStateIndex();
        var limit = tier > 0.5f ? 110 : UrbanGlowMaxClusters;
        _urbanGlowAnchors.Clear();

        var countCities = Math.Min(_cities.Count, _cityAnchors.Length);
        if (countCities > 0) CollectCityLights(countCities);
        else CollectCapitalLights();

        _urbanGlowAnchors.Sort((a, b) => b.Intensity.CompareTo(a.Intensity));
        var count = Math.Min(limit, _urbanGlowAnchors.Count);
        for (var i = 0; i < count; i++)
        {
            var anchor = _urbanGlowAnchors[i];
            var normal = SurfacePoint(anchor.Lat, anchor.Lon, 1f).Normalized();
            var pos = LocalSurfacePoint(anchor.Lat, anchor.Lon, GlobeRadius * 1.0007f);
            var right = normal.Cross(Vector3.Up);
            if (right.LengthSquared() < 1e-6f) right = Vector3.Right;
            right = right.Normalized();
            var up = right.Cross(normal).Normalized();
            var scale = anchor.Radius;
            mm.SetInstanceTransform(i, new Transform3D(new Basis(right * scale, up * scale, normal * scale), pos));
            mm.SetInstanceColor(i, new Color(1f, 0.85f, 0.55f, anchor.Intensity));
        }
        mm.VisibleInstanceCount = count;
    }

    private Simulation.ScenarioState CityLightState(int province)
    {
        var states = _campaign.ProvinceMap.ProvinceToState;
        if (province <= 0 || province >= states.Length) return null;
        return _stateByMapIndex.GetValueOrDefault(states[province]);
    }

    private void CollectCityLights(int countCities)
    {
        // Place warm twilight glow clusters on real metropolises scaled by live state population & urbanization.
        for (var i = 0; i < countCities; i++)
        {
            var city = _cities[i];
            var state = CityLightState(_cityAnchors[i].ProvinceId);
            if (state is null) continue;
            var urbanPop = CityLife.Urban(state);
            if (urbanPop < 400_000) continue;
            if (TerrainGone(city.Latitude, city.Longitude)) continue;

            var urbanNorm = Math.Clamp(MathF.Log10(MathF.Max(1f, urbanPop / 350_000f)) / 2.2f, 0.15f, 1.0f);
            var density = Math.Clamp(state.Urbanization, 0.15f, 1.0f);
            var boost = i < _cityIsCapital.Length && _cityIsCapital[i] ? 1f : 0f;
            var intensity = Math.Clamp(0.24f + 0.44f * urbanNorm + 0.24f * density + 0.16f * boost, 0.22f, 1.0f);
            var radius = Math.Clamp(0.018f + 0.038f * urbanNorm + 0.008f * boost, 0.018f, 0.064f);
            _urbanGlowAnchors.Add((city.Latitude, city.Longitude, intensity, radius));
        }
    }

    private void CollectCapitalLights()
    {
        // Fallback before cities finish loading: use real national capitals scaled by nation population.
        var nations = _campaign.Nations;
        for (var i = 0; i < nations.Count; i++)
        {
            var n = nations[i];
            if (n.Population < 600_000 || !CapitalCore.HasSeat(_campaign, n)) continue;
            var lat = CapitalCore.EffectiveLatitude(_campaign, n);
            var lon = CapitalCore.EffectiveLongitude(_campaign, n);
            if (TerrainGone(lat, lon)) continue;
            var popNorm = Math.Clamp(MathF.Log10(MathF.Max(1f, n.Population / 500_000f)) / 2.5f, 0.20f, 1.0f);
            _urbanGlowAnchors.Add((lat, lon, Math.Clamp(0.32f + 0.62f * popNorm, 0.30f, 1.0f), 0.024f + 0.034f * popNorm));
        }
    }
}
