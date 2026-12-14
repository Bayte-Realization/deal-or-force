using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace DealOrForce;

/// <summary>
/// What the packed map (<see cref="PackedMapShader"/>) may leave out, and the marks it reads instead of
/// rebuilding (<see cref="MapIdBlocks"/>). Nothing here changes what is drawn.
/// </summary>
public static class PhoneMapShader
{
    /// <summary>
    /// <paramref name="holes"/>: destroyed provinces are gaps in the ground. A program that may throw a
    /// pixel away has to run before the card knows the pixel's depth, for every pixel of the map, and no
    /// campaign but one with the planet-breaking weapons ever has such a gap: the map starts without it
    /// (GlobePresentation.OpenGroundHoles).
    ///
    /// <paramref name="phone"/>: the OpenGL touch device, which never loads a relief, a sea floor or a
    /// frontier field and never draws at the desktop's tier. What those feed is cut out of the
    /// program rather than skipped by it: a long program costs the phone's card whether or not it runs.
    ///
    /// <paramref name="ground"/>: that phone holds the baked ground (<see cref="PhoneGroundFile"/>). The
    /// light is read plainly, once. Close in the ground wears the grain of one tile, read once and
    /// measured against a mean the game hands over, so neither the slot raster nor the other tiles are
    /// asked for; the coast under a frontier band a phone never draws goes too.
    /// </summary>
    public static string Prepare(string full, bool holes, bool phone, bool ground = false)
    {
        var source = full;
        if (phone)
        {
            foreach (var (name, value) in Constants)
                source = Constant(source, name, ground && name == "ground_ready" ? "1.0" : value);
            source = source.Replace("quality_tier < 0.5", "false", StringComparison.Ordinal);
            if (ground)
            {
                source = Swap(source, LightSignature, GrainUniforms + LightSignature);
                source = Function(source, LightSignature, " return vec2(texture(relief_light, uv).r, 1.0); }");
                foreach (var (pattern, to) in GroundCuts)
                {
                    if (Regex.Matches(source, pattern).Count != 1)
                        throw new InvalidOperationException("Missing or repeated in the map shader: " + pattern);
                    source = Regex.Replace(source, pattern, to);
                }
            }
        }
        if (!holes) source = Swap(source, "if (center_front.a > 0.5) { discard; }", "");
        if (phone)
            source = Swap(source, "vec2 id_block(vec2 cell, vec2 size) { return vec2(0.0); }", IdBlock);
        return source;
    }

    /// <summary>What GlobeTerrain, GlobeVisualStyle and GlobePlatformHooks always tell the map of a phone
    /// that has no baked ground; with one, ground_ready is settled the other way.</summary>
    public static IReadOnlyList<(string Uniform, string Value)> Constants { get; } = Array.AsReadOnly(new[] {
        ("relief_height_ready", "0.0"), ("relief_displacement", "0.0"), ("relief_ocean_depth", "0.0"),
        ("ocean_depth_ready", "0.0"), ("ground_ready", "0.0"), ("frontier_ready", "0.0"), ("compat_renderer", "1.0")
    });

    /// <summary>
    /// What the baked ground stops reading on a phone: the pattern each is found by, once, in the map
    /// shader, before or after its colour reads are wrapped (<see cref="MapColorSpaceShader"/>).
    /// </summary>
    public static IReadOnlyList<(string Pattern, string To)> GroundCuts { get; } = Array.AsReadOnly(new[] {
        (@"float grain_slot = slot_at\([^;]+;", "float grain_slot = phone_grain_layer;"),
        (@"vec3 tile_mean = (?:atlas_color_sample\()?textureLod\(terrain_tiles, vec3\(terrain_uv, grain_slot\), 7\.0\)\)?\.rgb;",
            "vec3 tile_mean = vec3(phone_grain_mean);"),
        // Half as fine as the desktop's, as the phone's pictures are: at 2.3 a grain texel is one
        // screen point at distance 5.6 and the grain shows only from the closest zoom of all.
        (@"texture\(terrain_tiles, vec3\(terrain_uv \* 2\.3, grain_slot\)\)", "texture(terrain_tiles, vec3(terrain_uv * 1.15, grain_slot))"),
        (@"float ground_coast = 1\.0 - [^;]+;", "float ground_coast = 0.0;")
    });

    /// <summary>The layer of the tile array whose grain the baked ground wears, and that tile's mean brightness.</summary>
    public const string GrainUniforms = "uniform float phone_grain_layer = 0.0;\nuniform float phone_grain_mean = 0.2;\n";

    public const string LightSignature = "vec2 relief_light_at(vec2 uv, vec2 footprint) {";

    /// <summary>The relief's broad forms, read from a smaller level of the light (GroundLightLevels).</summary>
    public const string BodySignature = "float relief_body_at(vec2 uv, vec2 footprint) {";

    /// <summary>A whole function of the map shader, given another body.</summary>
    internal static string Function(string source, string signature, string body)
    {
        var at = source.IndexOf(signature, StringComparison.Ordinal);
        var end = at < 0 ? -1 : source.IndexOf("\n}", at, StringComparison.Ordinal);
        if (end < 0) throw new InvalidOperationException("Missing in the map shader: " + signature);
        return source[..at] + signature + body + source[(end + 2)..];
    }

    private static string Constant(string source, string name, string value)
    {
        var pattern = @"uniform\s+float\s+" + name + @"\s*=\s*[^;]+;";
        if (Regex.Matches(source, pattern).Count != 1)
            throw new InvalidOperationException("Missing or duplicate map switch: " + name);
        return Regex.Replace(source, pattern, "const float " + name + " = " + value + ";");
    }

    private static string Swap(string source, string from, string to)
    {
        var at = source.IndexOf(from, StringComparison.Ordinal);
        if (at < 0) throw new InvalidOperationException("Missing in the map shader: " + from);
        return source[..at] + to + source[(at + from.Length)..];
    }

    /// <summary>Reads the single lossless RG8 province_ids layer from packed_ids.</summary>
    public const string PackedId = @"vec4 packed_id(float layer, vec2 uv) {
    return texture(packed_ids, vec3(uv, layer));
}";

    private const string IdBlock = @"uniform sampler2D id_block_map : filter_nearest, repeat_disable;
uniform float id_block_ready = 0.0;
vec2 id_block(vec2 cell, vec2 size) {
    if (id_block_ready < 0.5) return vec2(0.0);
    float mark = texture(id_block_map, vec2(fract((cell.x + 0.5) / size.x), clamp((cell.y + 0.5) / size.y, 0.0, 1.0))).r;
    if (mark < 0.25) return vec2(0.0);
    return vec2(0.0, mark > 0.75 ? 2.0 : 1.0);
}";
}
