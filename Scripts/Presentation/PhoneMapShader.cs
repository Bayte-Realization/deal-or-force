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
    /// light is read plainly, once, and what the ground then no longer asks for goes: the tiles' grain
    /// and the coast under a frontier band a phone never draws.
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
        return Swap(source, "vec2 id_block(vec2 cell, vec2 size) { return vec2(0.0); }", IdBlock);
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
        (@"if \(province_detail > 0\.001 && quality_tier < 1\.5\) \{", "if (false) {"),
        (@"float ground_coast = [^;]+;", "float ground_coast = 0.0;")
    });

    public const string LightSignature = "vec2 relief_light_at(vec2 uv, vec2 footprint) {";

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

    /// <summary>Any id layer, read: a country without the marks it may carry.</summary>
    public const string PackedId = @"// 1 when the country layer carries the marks of MapIdBlocks in its two highest bits.
uniform float id_blocks = 0.0;
vec4 packed_id(float layer, vec2 uv) {
    vec4 value = texture(packed_ids, vec3(uv, layer));
    if (layer > 1.5 && id_blocks > 0.5) {
        float high = mod(floor(value.g * 255.0 + 0.5), 64.0);
        value.g = (high > 62.5 && value.r > 0.999 ? 255.0 : high) / 255.0;
    }
    return value;
}";

    private const string IdBlock = @"vec2 id_block(vec2 cell, vec2 size) {
    if (id_blocks < 0.5) return vec2(0.0);
    vec2 uv = (cell + vec2(0.5)) / size;
    vec2 value = floor(texture(packed_ids, vec3(fract(uv.x), clamp(uv.y, 0.0, 1.0), 2.0)).rg * 255.0 + 0.5);
    float mark = floor(value.y / 64.0);
    float high = value.y - mark * 64.0;
    return vec2(high > 62.5 && value.x > 254.5 ? 65535.0 : value.x + high * 256.0, mark);
}";
}
