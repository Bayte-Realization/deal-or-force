using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace DealOrForce;

/// <summary>
/// The same map shader with fewer texture bindings, not fewer visual features.
/// GLES 3 guarantees sixteen fragment texture units; the renderer needs some too.
/// Sixteen small, nearest-filtered tables share one array, the three geographic ID
/// rasters another, and the two equally sized water photographs a third. Layers do
/// not interpolate into each other. No province, artwork or terrain resolution is lost.
/// </summary>
public static class PackedMapShader
{
    public const int TextureUnits = 12;
    public static IReadOnlyList<string> Lookups { get; } = Array.AsReadOnly(new[] {
        "province_control_colors", "province_owner_colors", "province_owner_ids",
        "nation_palette", "front_membership", "map_mode_colors", "resource_colors",
        "province_terrain", "border_plan_targets", "border_controller_ids",
        "selected_region_members", "fog_visibility", WorldGround.Uniforms[0], WorldGround.Uniforms[1], WorldGround.Uniforms[2], WorldGround.Uniforms[3],
        "province_to_region_lut", "province_to_nation_lut"
    });
    public static IReadOnlyList<string> Ids { get; } = Array.AsReadOnly(new[] {
        "province_ids"
    });

    public static int Layer(IReadOnlyList<string> names, string uniform)
    {
        for (var i = 0; i < names.Count; i++) if (names[i] == uniform) return i;
        return -1;
    }

    // These transformations operate only on our owned shader, once at construction.
    // Refuse an unexpected contract instead of silently shipping a half-packed map.
    public static string Build(string full, bool holes = true, bool phone = false, bool phoneGround = false)
    {
        phoneGround &= phone;
        var source = PhoneMapShader.Prepare(full, holes, phone, phoneGround);
        foreach (var name in Lookups) source = RemoveUniform(source, name);
        foreach (var name in Ids) source = RemoveUniform(source, name);
        source = RemoveUniform(RemoveUniform(source, "lake_surface"), "river_surface");
        // Twelve texture units is the whole budget here, and the frontier field would be a
        // thirteenth: the compatibility map keeps the per-pixel rebuild at every zoom. The read
        // answers "inland" everywhere, and frontier_ready stays nought, so the branch is never
        // taken.
        source = RemoveUniform(source, "frontier_field")
            .Replace("texture(frontier_field, UV)", "vec4(1.0)", StringComparison.Ordinal);
        if (phone)
        {
            // A phone never loads the sea-floor bathymetry (ocean_depth_ready == 0.0): give that unit
            // to id_block_map so the 12-sampler budget stays exact with working reduced block masks.
            source = RemoveUniform(source, "ocean_depth");
            source = PhoneMapShader.Function(source, "vec4 seam_lod0_ocean_depth(vec2 uv) {", " return vec4(0.0); }");
            source = PhoneMapShader.Function(source, "vec4 seam_sample_ocean_depth(vec2 uv, vec2 uv_dx, vec2 uv_dy) {", " return vec4(0.0); }");
            source = Regex.Replace(source, @"textureSize\(\s*ocean_depth\s*,\s*0\s*\)", "ivec2(1)");
            source = ReplaceSamplerCalls(source, "ocean_depth", "vec4(0.5)");
        }
        if (phoneGround)
        {
            // A phone with the baked ground keeps the light's unit and gives up the heights', which it
            // never loads: replace unused relief_height reads with constants so relief_light keeps its
            // exact two calls (relief_light_at + relief_body_at) and twelve units stay twelve.
            source = RemoveUniform(source, "relief_height");
            source = PhoneMapShader.Function(source, "vec4 seam_lod0_relief_height(vec2 uv) {", " return vec4(0.5); }");
            source = PhoneMapShader.Function(source, "float sample_relief_grad(vec2 uv, vec2 grad_x, vec2 grad_y, float at_seam) {", " return 0.5; }");
            source = Regex.Replace(source, @"textureSize\(\s*relief_height\s*,\s*0\s*\)", "ivec2(1)");
            source = ReplaceSamplerCalls(source, "relief_height", "vec4(0.5)");
        }
        else
        {
            // The baked light is a desktop picture, and a thirteenth unit here as well.
            source = RemoveUniform(source, "relief_light");
            source = PhoneMapShader.Function(source, PhoneMapShader.LightSignature, " return vec2(0.625, 1.0); }");
            source = PhoneMapShader.Function(source, PhoneMapShader.BodySignature, " return 1.0; }");
        }

        source = source.Replace("sampler2D map_texture", "float map_texture", StringComparison.Ordinal)
            .Replace("sampler2D ids", "float ids", StringComparison.Ordinal)
            .Replace("texture(map_texture,", "packed_id(map_texture,", StringComparison.Ordinal)
            .Replace("textureSize(ids, 0)", "textureSize(packed_ids, 0).xy", StringComparison.Ordinal);
        for (var i = 0; i < Ids.Count; i++)
        {
            source = Regex.Replace(source, @"textureSize\(\s*" + Ids[i] + @"\s*,\s*0\s*\)", "textureSize(packed_ids, 0).xy");
            source = Regex.Replace(source, @"\b" + Ids[i] + @"\b", i + ".0");
        }
        for (var i = 0; i < Lookups.Count; i++)
            source = Regex.Replace(source, @"texture\(\s*" + Lookups[i] + @"\s*,", "packed_lookup(" + i + ".0,");
        source = source.Replace("texture(lake_surface,", "packed_water(0.0,", StringComparison.Ordinal)
            .Replace("texture(river_surface,", "packed_water(1.0,", StringComparison.Ordinal);

        const string helpers = @"
uniform sampler2DArray packed_ids : filter_nearest, repeat_enable;
// Store raw bytes because these layers mix colours and identifiers. Colour-only
// fetches (layers 0, 1, 3, 5, 6) are decoded by atlas_color_sample (sRGB backends)
// or packed_decode_srgb (linear Mobile/Forward+ backends); data layers stay untouched.
uniform sampler2DArray packed_lookups : filter_nearest, repeat_disable;
uniform sampler2DArray packed_water_tiles : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
vec3 packed_decode_srgb(vec3 value) {
    return mix(value / 12.92, pow((max(value, vec3(0.0)) + 0.055) / 1.055, vec3(2.4)),
        step(vec3(0.04045), value));
}
" + PhoneMapShader.PackedId + @"
vec4 packed_lookup(float layer, vec2 uv) {
    vec4 value = texture(packed_lookups, vec3(uv, layer));
    if (!OUTPUT_IS_SRGB && (layer < 1.5 || abs(layer - 3.0) < 0.5 || abs(layer - 5.0) < 0.5 || abs(layer - 6.0) < 0.5))
        value.rgb = packed_decode_srgb(value.rgb);
    return value;
}
vec4 packed_water(float layer, vec2 uv) { return texture(packed_water_tiles, vec3(uv, layer)); }
";
        source = source.Replace("float map_id(", helpers + "\nfloat map_id(", StringComparison.Ordinal);
        if (Regex.Matches(source, @"uniform\s+sampler\w+\s+").Count != TextureUnits)
            throw new InvalidOperationException("Packed map shader sampler contract changed; review the layout before exporting.");
        return source;
    }

    private static string RemoveUniform(string source, string name)
    {
        var pattern = @"uniform\s+sampler2D\s+" + name + @"\s*:[^;]+;";
        if (Regex.Matches(source, pattern).Count != 1)
            throw new InvalidOperationException("Missing or duplicate map sampler: " + name);
        return Regex.Replace(source, pattern, "");
    }

    private static string ReplaceSamplerCalls(string source, string sampler, string replacement)
    {
        var callRegex = new Regex(@"(?<!\w)texture(?:Lod|Grad)?\s*\(\s*" + Regex.Escape(sampler) + @"\s*,");
        while (true)
        {
            var m = callRegex.Match(source);
            if (!m.Success) return source;
            var openParen = source.IndexOf('(', m.Index);
            var depth = 0;
            var end = -1;
            for (var i = openParen; i < source.Length; i++)
            {
                if (source[i] == '(') depth++;
                else if (source[i] == ')')
                {
                    depth--;
                    if (depth == 0) { end = i; break; }
                }
            }
            if (end < 0) throw new InvalidOperationException("Unbalanced texture call for sampler: " + sampler);
            source = source[..m.Index] + replacement + source[(end + 1)..];
        }
    }
}
