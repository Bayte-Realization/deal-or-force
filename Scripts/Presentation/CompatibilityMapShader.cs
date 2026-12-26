namespace DealOrForce;

/// <summary>Explicit --safe-map emergency material, not the normal integrated-GPU
/// path. Uses the SAME live ownership, control, fog and map-layer tables; it is not
/// a stale screenshot. Omits detailed terrain/relief/inland water only in this mode.
/// Normal Compatibility uses PackedMapShader with the full visual material.</summary>
public static class CompatibilityMapShader
{
    public const int TextureUnits = 12;
    public const string Source = @"shader_type spatial;
render_mode unshaded, cull_back;
uniform sampler2D political_map : source_color, filter_linear_mipmap;
uniform sampler2D province_ids : filter_nearest;
uniform sampler2D province_to_region_lut : filter_nearest, repeat_disable;
uniform sampler2D province_to_nation_lut : filter_nearest, repeat_disable;
uniform sampler2D province_control_colors : source_color, filter_nearest, repeat_disable;
uniform sampler2D province_owner_colors : source_color, filter_nearest, repeat_disable;
uniform sampler2D province_owner_ids : filter_nearest, repeat_disable;
uniform sampler2D map_mode_colors : source_color, filter_nearest, repeat_disable;
uniform sampler2D resource_colors : source_color, filter_nearest, repeat_disable;
uniform sampler2D front_membership : filter_nearest, repeat_disable;
uniform sampler2D fog_visibility : filter_nearest, repeat_disable;
uniform sampler2D selected_region_members : filter_nearest, repeat_disable;
uniform float owners_moved = 0.0;
uniform float map_mode = 0.0;
uniform float resource_mode = 0.0;
uniform float province_detail = 0.0;
uniform float province_border_opacity = 0.72;
// The same line style the full material is given (Simulation.MapBorderStyle), under the same
// names, so one set of skin tokens draws the borders of every material.
uniform vec3 country_border_color = vec3(0.065, 0.105, 0.13);
uniform float country_border_opacity = 0.85;
uniform vec3 province_border_color = vec3(0.13, 0.19, 0.22);
uniform float selected_region_id = -1.0;
uniform float selected_province_id = -1.0;
uniform float selected_region_live = 0.0;
uniform float highlighted_nation = -1.0;
uniform vec3 selection_ink : source_color = vec3(0.09, 0.075, 0.06);
uniform float fog_viewer = -1.0;
uniform float fog_tint = 1.0;
uniform float fog_darkness = 0.74;
uniform float fog_saturation = 0.65;
uniform vec3 ocean_color = vec3(0.020, 0.075, 0.110);

float code_id(vec4 sample_) {
    vec2 bytes_ = floor(sample_.rg * 255.0 + 0.5);
    return bytes_.r + bytes_.g * 256.0;
}
vec2 lookup(float id) {
    return (vec2(mod(id, 256.0), floor(id / 256.0)) + 0.5) / 256.0;
}
float owner_at(vec2 at) {
    float province_ = code_id(texture(province_ids, at));
    if (province_ < 0.5) return 0.0;
    vec2 prov_entry = lookup(province_);
    float base_id = code_id(texture(province_to_nation_lut, prov_entry));
    if (owners_moved < 0.5) return base_id;
    vec4 live = texture(province_owner_ids, prov_entry);
    return mix(base_id, code_id(live), step(0.5, live.b));
}
float cell_vision(vec2 uv) {
    vec2 wrapped = vec2(fract(uv.x), clamp(uv.y, 0.0, 1.0));
    return texture(fog_visibility, lookup(code_id(texture(province_ids, wrapped)))).r;
}
float map_vision(vec2 at, vec2 texel) {
    vec2 grid = at / texel - 0.5;
    vec2 top = (floor(grid) + 0.5) * texel;
    vec2 f = fract(grid);
    float a = mix(cell_vision(top), cell_vision(top + vec2(texel.x, 0.0)), f.x);
    float b = mix(cell_vision(top + vec2(0.0, texel.y)), cell_vision(top + texel), f.x);
    return mix(a, b, f.y);
}
void fragment() {
    vec2 at = vec2(fract(UV.x), clamp(UV.y, 0.0, 1.0));
    vec4 paint = texture(political_map, at);
    float province_ = code_id(texture(province_ids, at));
    vec2 entry = lookup(province_);
    vec4 control_ = texture(province_control_colors, entry);
    vec4 owner_ = texture(province_owner_colors, entry);
    vec4 front_ = texture(front_membership, entry);
    if (front_.a > 0.5) discard;
    float owner_id = owner_at(at);
    // The plate is repainted from the live owners; this table holds only the provinces it has
    // not caught up with yet, already in the colour and shade it will give them. Land a treaty
    // moved is otherwise painted by the plate, like land nobody ever fought over.
    vec3 land = mix(paint.rgb, owner_.rgb, owner_.a);
    // A treaty is solid ownership; military control remains an occupation ribbon.
    land = mix(land, control_.rgb * 0.82, step(0.95, control_.a));
    float occupied = step(0.10, control_.a) * (1.0 - step(0.75, control_.a));
    float axis = UV.x * 2.0 + UV.y;
    float deriv = max(fwidth(axis), 0.000001);
    float fine_mix = 1.0 - smoothstep(0.018, 0.055, deriv * 260.0);
    float ribbon = smoothstep(0.42, 0.48, abs(fract(axis * mix(260.0, 1560.0, fine_mix)) - 0.5));
    land = mix(land, control_.rgb * 0.88, occupied * ribbon * 0.52);
    float leased = step(0.76, control_.a) * (1.0 - step(0.92, control_.a));
    vec2 dots = fract(UV * vec2(520.0, 260.0)) - 0.5;
    land = mix(land, control_.rgb, leased * (1.0 - smoothstep(0.13, 0.20, length(dots))));
    vec4 thematic = texture(map_mode_colors, lookup(owner_id));
    land = mix(land, thematic.rgb, step(0.5, map_mode) * thematic.a);
    vec4 resource_ = texture(resource_colors, entry);
    land = mix(land, resource_.rgb, resource_mode * resource_.a);

    vec2 texel = 1.0 / vec2(textureSize(province_ids, 0));
    vec2 dx = vec2(texel.x, 0.0);
    vec2 dy = vec2(0.0, texel.y);
    float national = max(max(step(0.5, abs(owner_id - owner_at(at + dx))), step(0.5, abs(owner_id - owner_at(at - dx)))),
                         max(step(0.5, abs(owner_id - owner_at(at + dy))), step(0.5, abs(owner_id - owner_at(at - dy)))));
    float provincial = max(step(0.5, abs(province_ - code_id(texture(province_ids, at + dx)))),
                           step(0.5, abs(province_ - code_id(texture(province_ids, at + dy)))));
    // The highest rank wins: a province line that is also a frontier is drawn as the frontier
    // alone. `national` asks only whether the owner changes here NOW (owner_at).
    land = mix(land, province_border_color, provincial * (1.0 - national) * province_detail * province_border_opacity * 0.65);
    land = mix(land, country_border_color, national * country_border_opacity);
    float planned = step(0.1, front_.b) * provincial;
    land = mix(land, vec3(0.90, 0.66, 0.22), planned * 0.75);

    float region_ = province_ > 0.5 ? code_id(texture(province_to_region_lut, entry)) : 0.0;
    float selected_region = (1.0 - step(0.5, abs(region_ - selected_region_id))) * step(0.0, selected_region_id);
    selected_region = mix(selected_region, texture(selected_region_members, entry).r, step(0.5, selected_region_live));
    float selected = max(selected_region, (1.0 - step(0.5, abs(province_ - selected_province_id))) * step(0.0, selected_province_id));
    land = mix(land, vec3(0.95, 0.78, 0.30), selected * 0.18);
    float highlighted = (1.0 - step(0.5, abs(owner_id - highlighted_nation))) * step(0.0, highlighted_nation) * paint.a;
    // Measure UV derivatives before fract(UV.x) wrapping so the 180-deg antimeridian seam cannot spike highlight_step.
    vec2 highlight_step = max(texel, min(fwidth(UV), texel * 12.0) * 1.5);
    float highlight_edge = max(max(step(0.5, abs(owner_id - owner_at(vec2(fract(at.x + highlight_step.x), at.y)))),
                                   step(0.5, abs(owner_id - owner_at(vec2(fract(at.x - highlight_step.x), at.y))))),
                               max(step(0.5, abs(owner_id - owner_at(vec2(at.x, clamp(at.y + highlight_step.y, 0.0, 1.0))))),
                                   step(0.5, abs(owner_id - owner_at(vec2(at.x, clamp(at.y - highlight_step.y, 0.0, 1.0)))))));
    highlight_edge = max(national, highlight_edge) * highlighted;
    land = mix(land, clamp(land * 1.10 + vec3(0.045, 0.042, 0.036), vec3(0.0), vec3(1.0)), highlighted * 0.55);
    vec2 footprint = fwidth(UV) / texel;
    float fog = 0.0;
    if (fog_viewer >= 0.0 && fog_tint > 0.001 && paint.a > 0.001 && resource_mode < 0.5) {
        float known = max(footprint.x, footprint.y) < 1.0 ? map_vision(at, texel) : texture(fog_visibility, entry).r;
        fog = (1.0 - known) * fog_tint;
    }
    vec3 grey = vec3(dot(land, vec3(0.2126, 0.7152, 0.0722)));
    land = mix(land, mix(grey, land, fog_saturation) * fog_darkness, fog);
    land = mix(land, selection_ink, highlight_edge);
    ALBEDO = mix(ocean_color, land, paint.a);
}";
}
