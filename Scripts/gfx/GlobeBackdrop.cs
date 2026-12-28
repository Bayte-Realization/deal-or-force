using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    private const string DefaultSpace = "res://game/gfx/globe/globe_space_background.png";
    private bool _spaceBackdrop = true;
    private SphereMesh _spaceMesh;
    private StandardMaterial3D _spaceMaterial;
    private ShaderMaterial _starField;

    public bool SpaceBackdropEnabled
    {
        get => _spaceBackdrop;
        set
        {
            if (_spaceBackdrop == value) return;
            _spaceBackdrop = value;
            ApplySpaceBackdrop();
        }
    }

    private static Color FlatSpaceColour() =>
        new(InterfaceSkin.Colour(InterfaceSkin.Has("shell.space") ? "shell.space" : "globe.space"));

    private Node3D CreateSpace(Node3D world)
    {
        _spaceMesh = new SphereMesh { Radius = 90f, Height = 180f, RadialSegments = 128, Rings = 64 };
        _spaceMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            CullMode = BaseMaterial3D.CullModeEnum.Front,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic
        };
        ApplySpaceBackdrop();
        var node = new MeshInstance3D
        {
            Name = "SpaceBackground", Mesh = _spaceMesh,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        world.AddChild(node);
        return node;
    }

    private void ApplySpaceBackdrop()
    {
        if (_spaceMesh is null) return;
        var path = _spaceBackdrop && InterfaceSkin.Metric("shell.space_texture", 0) > 0
            ? SpriteCatalog.TextureOf("globe_space_background", DefaultSpace) : null;

        // A skin's own sky wins. Classic keeps its original photograph.
        if (path == DefaultSpace && MapLook.Atlas() && InterfaceSkin.Metric("shell.space_stars", 0) > 0)
        {
            _spaceMaterial.AlbedoTexture = null;
            _spaceMesh.Material = _starField ??= new ShaderMaterial { Shader = new Shader { Code = Stars } };
            return;
        }
        var texture = string.IsNullOrEmpty(path) ? null : GD.Load<Texture2D>(path);
        _spaceMaterial.AlbedoTexture = texture;
        _spaceMaterial.AlbedoColor = texture is null ? FlatSpaceColour() : Colors.White;
        _spaceMesh.Material = _spaceMaterial;
    }

    // One point at most per patch of sky. The centres stay on the sphere and
    // the light falls off in screen pixels, independent of resolution. No time
    // uniform, texture fetch, or extra geometry is needed for an idle map.
    private const string Stars = """
        shader_type spatial;
        render_mode unshaded, cull_front, fog_disabled;

        varying vec3 direction;
        void vertex() {
            direction = VERTEX;
        }

        vec3 star_seed(vec2 cell) {
            vec3 q = fract(cell.xyx * vec3(0.1031, 0.0973, 0.1099));
            q += dot(q, q.yzx + 31.32);
            return fract((q.xxy + q.yxx) * q.zyx);
        }

        void fragment() {
            vec3 ray = normalize(direction);
            vec2 grid = UV * vec2(528.0, 264.0);
            vec3 seed = star_seed(floor(grid));
            vec2 dx = dFdx(grid), dy = dFdy(grid);
            vec2 scale = max(sqrt(dx * dx + dy * dy), vec2(0.001));
            vec2 offset = (fract(grid) - mix(vec2(0.18), vec2(0.82), seed.xy)) / scale;
            float radius2 = dot(offset, offset);
            float light = seed.z * seed.z;
            float bright = light * light;
            float power = exp2(-radius2 / (0.50 + bright * 0.72));
            // Where a patch projects to just a few pixels, let the points fade out.
            power *= 1.0 - smoothstep(0.10, 0.24, max(scale.x, scale.y));
            power *= 0.025 + 0.36 * bright + 0.43 * bright * bright * bright;
            vec3 tint = mix(vec3(0.70, 0.82, 1.0), vec3(1.0, 0.88, 0.74), seed.x);
            float belt = dot(ray, normalize(vec3(0.54, 0.76, -0.37)));
            vec3 sky = vec3(0.012, 0.020, 0.036) + vec3(0.016, 0.024, 0.039) * exp2(-belt * belt * 17.0);
            vec3 display = sky + power * tint;
            ALBEDO = OUTPUT_IS_SRGB ? display : display * (display * (display * 0.3053 + 0.6822) + 0.0125);
        }
        """;
}
