using System;
using System.Collections.Generic;
using DealOrForce.Presentation;
using Godot;

namespace DealOrForce;

public sealed partial class CityMiniatureRenderer
{
    // Keep the 32 overview chunks. Just two extra submissions cover nearby landmarks
    // and ordinary streets. No per-city nodes, texture swaps or collider changes.
    private readonly Dictionary<CityDistricts.Key, ArrayMesh> _districts = new();
    private readonly MultiMeshInstance3D[] _closeBlocks = new MultiMeshInstance3D[2];
    private readonly List<(int Chunk, int Kind, int Slot)> _promoted = new(20);
    private ShaderMaterial _districtMaterial;
    private Transform3D _blockView;
    private Vector2 _blockViewport;
    private float _blockLimit;
    private bool _refreshBlocks = true;
    internal int DetailedDistrictCount => _promoted.Count;
    internal bool IsDetailedDistrict(int chunk, int kind, int slot) => _promoted.Contains((chunk, kind, slot));

    private void PrepareDistricts()
    {
        _districtMaterial = new ShaderMaterial { Shader = new Shader { Code = DistrictShaderCode } };
        bool mobile = Platform.PlatformProfile.Current?.IsMobile == true;
        for (int k = 0; k < Harbor; ++k)
        {
            var count = k == (int)CityMiniatureKind.CapitalMonument ? (mobile ? 3 : 8) : (mobile ? 5 : 12);
            var node = new MultiMeshInstance3D
            {
                Name = k == 0 ? "CapitalDetail" : "TownDetail",
                CustomAabb = new Aabb(new Vector3(-120f, -120f, -120f), new Vector3(240f, 240f, 240f)),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                GIMode = GeometryInstance3D.GIModeEnum.Disabled,
                MaterialOverride = _districtMaterial,
                Multimesh = new MultiMesh
                {
                    TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                    UseColors = true, UseCustomData = true,
                    InstanceCount = count, VisibleInstanceCount = 0
                }
            };
            _root.AddChild(node);
            _closeBlocks[k] = node;
        }
    }

    private void SelectDistrictPeriod(HarborPeriod period)
    {
        ResetCloseDistricts();
        for (int k = 0; k < Harbor; ++k)
        {
            var key = new CityDistricts.Key(period, (CityMiniatureKind)k, false);
            var hasModel = _districts.TryGetValue(key, out var model);
            _closeBlocks[k].Multimesh.Mesh = _districts.GetValueOrDefault(key with { Detail = true });
            for (int c = 0; c < CityMiniatureLayout.ChunkCount; ++c)
            {
                var chunk = _batches[c, k];
                chunk.Multimesh.Mesh = hasModel ? model : _meshes[k];
                chunk.MaterialOverride = hasModel ? _districtMaterial : _material;
            }
        }
        _refreshBlocks = true;
    }

    private void ResetCloseDistricts()
    {
        foreach (var (c, k, index) in _promoted)
            _batches[c, k].Multimesh.SetInstanceCustomData(index, default);
        _promoted.Clear();
        foreach (var layer in _closeBlocks) layer.Multimesh.VisibleInstanceCount = 0;
    }

    private void UpdateCloseDistricts(in FrameInput input)
    {
        if (_districts.Count == 0) return;
        var camera = input.Camera;
        var flat = input.FlatMap;
        if (!(flat ? input.FlatZoom < .49f : input.Distance < 5.80f) || !GodotObject.IsInstanceValid(camera))
        {
            if (_promoted.Count > 0) ResetCloseDistricts();
            _refreshBlocks = true;
            return;
        }
        var view = _root.GlobalTransform.AffineInverse() * camera.GlobalTransform;
        var viewport = camera.GetViewport().GetVisibleRect().Size;
        float limit = flat ? input.FlatZoom : MathF.Tan(camera.Fov * MathF.PI / 360f);
        if (!_refreshBlocks && view.IsEqualApprox(_blockView) && viewport == _blockViewport && limit == _blockLimit) return;
        _refreshBlocks = false;
        _blockView = view;
        _blockViewport = viewport;
        _blockLimit = limit;
        ResetCloseDistricts();
        var localView = view.AffineInverse();
        var aspect = viewport.X / MathF.Max(1f, viewport.Y);
        for (int k = 0; k < Harbor; ++k)
        {
            var mm = _closeBlocks[k].Multimesh;
            if (mm.Mesh is null) continue;
            var count = 0;
            var max = mm.InstanceCount;
            for (int c = 0; c < CityMiniatureLayout.ChunkCount && count < max; ++c)
            {
                var slice = _activeBatch.Chunks[c];
                if (slice?.Placements.Length is not > 0 || !_chunkNodes[c].Visible) continue;
                var transforms = (flat ? slice.FlatTransforms : slice.GlobeTransforms)[k];
                var offset = flat ? _chunkNodes[c].Position : Vector3.Zero;
                for (int slot = 0; slot < transforms.Length && count < max; ++slot)
                {
                    var transform = transforms[slot];
                    transform.Origin += offset;
                    var point = localView * transform.Origin;
                    if (point.Z >= 0f || (!flat && point.Z < -1.05f)) continue;
                    float halfHeight = flat ? limit : -point.Z * limit;
                    if (Math.Abs(point.X) > halfHeight * aspect + .015f || Math.Abs(point.Y) > halfHeight + .015f) continue;
                    // At very small projected sizes the extra facets only produce noise.
                    if (transform.Basis.Y.Length() * viewport.Y < 24f * halfHeight) continue;
                    mm.SetInstanceTransform(count, transform);
                    mm.SetInstanceColor(count, slice.Colors[k][slot]);
                    mm.SetInstanceCustomData(count++, default);
                    _batches[c, k].Multimesh.SetInstanceCustomData(slot, new Color(1f, 0f, 0f, 0f));
                    _promoted.Add((c, k, slot));
                }
            }
            mm.VisibleInstanceCount = count;
        }
    }

    // Vertex paint in sRGB. Static local light keeps opposite faces distinct even
    // without real-time shadows on a phone. Preserve the authored roof palette.
    private const string DistrictShaderCode = @"shader_type spatial;
render_mode unshaded, cull_back, depth_draw_opaque;
uniform float zoom_scale = 1.0;
varying vec3 paint;
void vertex() {
    float fade = clamp(zoom_scale, 0.0, 1.0);
    float keep = 1.0 - step(0.5, INSTANCE_CUSTOM.x);
    VERTEX *= vec3(sqrt(fade), sqrt(fade), fade) * keep;
    float sun = max(dot(NORMAL, normalize(vec3(-0.49, 0.33, 0.81))), 0.0);
    float ambient = mix(0.74, 1.0, smoothstep(0.00, 0.13, VERTEX.z));
    vec3 surface = COLOR.rgb * mix(vec3(0.60, 0.66, 0.74), vec3(1.09, 1.05, 0.96), sun) * ambient;
    paint = OUTPUT_IS_SRGB ? surface : surface * surface;
}
void fragment() {
    ALBEDO = paint;
}";
}
