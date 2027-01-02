shader_type spatial;
render_mode diffuse_burley, cull_back;
uniform sampler2D political_map : source_color, filter_linear_mipmap_anisotropic;
uniform sampler2D province_ids : filter_nearest;
uniform sampler2D province_to_region_lut : filter_nearest, repeat_disable;
uniform sampler2D province_to_nation_lut : filter_nearest, repeat_disable;
uniform float mobile_fast_shader = 0.0;
uniform sampler2D hydrology_map : filter_linear, repeat_enable;
// Where the nearest river's real course lies from each texel (RG, 16ths of a texel from 128) and
// that river's importance (B, 0 = none near). Read texel by texel, never filtered.
uniform sampler2D river_centre_map : filter_nearest, repeat_enable;
uniform int river_atlas_header_rows = 0;
uniform vec2 river_source_size = vec2(0.0);
uniform sampler2D crossover_excavations : filter_nearest, repeat_enable;
uniform float crossover_excavations_active = 0.0;
uniform sampler2D lake_surface : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D river_surface : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform float river_inset = -0.10;
uniform float river_curve_filter = 1.0;
uniform float river_near_opacity = 0.92;
uniform float river_far_opacity = 0.58;
// River width on screen, as half-widths in pixels: a headwater's thread and a great river's line.
// Close in, a river is never wider than water that size is (river_real_half, in map texels).
uniform float river_thread_px = 0.75;
uniform float river_great_px = 1.9;
uniform float river_real_half = 0.11;
uniform float water_shore_width = 0.75;
uniform float water_depth_reach = 5.0;
uniform float water_texture_strength = 0.65;
uniform float water_repeat = 640.0;
uniform float water_ripple_strength = 0.12;
uniform float water_animation_speed = 0.0;
uniform sampler2D province_control_colors : source_color, filter_nearest, repeat_disable;
// The provinces the far plate (political_map) has not caught up with yet, in the colour it is
// about to give them (PoliticalPlate.PackCatchUp). Empty except for the moment between a
// border moving and the repainted plate arriving, and laid over the plate sample only.
uniform sampler2D province_owner_colors : source_color, filter_nearest, repeat_disable;
// Who owns each province now, for the provinces whose owner has changed since the country id
// map was drawn: owner id in r/g, and b set where the entry means anything. Read as data, so
// no source_color on it.
uniform sampler2D province_owner_ids : filter_nearest, repeat_disable;
uniform float owners_moved = 0.0;
uniform sampler2D nation_palette : source_color, filter_nearest, repeat_disable;
// The lines of the map, one style a rank (Simulation.MapBorderStyle, game/gui/77_map_borders.json).
// A rank is decided below from who holds the two sides NOW and from nothing else, so there is
// no second set of these for a border that a treaty drew. Colours are linear, widths are in
// screen pixels. border_pixels is the country line's width and the unit its cushion and the
// selection outlines are measured in.
uniform float border_pixels = 1.35;
// Below 1 while a moving map is drawn with fewer pixels than it rests with (MotionRenderScale). Every
// derivative of the map coordinate is multiplied by it, so a line keeps its width on the glass and the map
// keeps the detail it chose: without this a frontier doubled in width the moment the camera moved.
uniform float pixel_share = 1.0;
uniform vec3 country_border_color = vec3(0.035, 0.05, 0.075);
uniform float country_border_opacity = 0.86;
// The least of its weight a country line keeps as the camera pulls back to the world view.
uniform float country_border_far_weight = 0.62;
// How far each cell is from the nearest frontier, in cells over FrontierField.Cap, smoothed and
// mipmapped (Simulation.FrontierField). From the middle zoom out the country line is drawn off
// this rather than off the per-pixel rebuild, which there is a staircase a pixel high.
uniform sampler2D frontier_field : filter_linear_mipmap, repeat_enable;
uniform float frontier_ready = 0.0;
uniform float frontier_cap = 20.0;
// The smoothed field never quite reaches nought: what it holds at the frontier itself.
uniform float frontier_offset = 0.72;
// How far from the frontier, in cells, the field still counts as standing on it. The rebuild it
// stands in for sees a block of four by four cells and never anything further, so this is the
// same reach: without it the inner cushion and glow, drawn by pixel widths meant for close in,
// spread eight cells into every country from the middle zoom out and the frontiers went dark and fat.
uniform float frontier_reach = 1.65;
uniform float region_border_pixels = 3.78;
uniform vec3 region_border_color = vec3(0.0, 0.0, 0.0);
uniform float region_border_opacity = 0.0416;
uniform float province_border_pixels = 2.0;
uniform vec3 province_border_color = vec3(0.055, 0.075, 0.09);
uniform float province_border_opacity = 0.72;
uniform vec3 province_halo_color = vec3(0.78, 0.80, 0.77);
uniform float province_border_halo = 0.15;
// Not a rank: where held ground ends inside one owner's land. A pale line over a dark key.
uniform vec3 occupation_line_color = vec3(0.92, 0.88, 0.71);
uniform vec3 occupation_key_color = vec3(0.045, 0.065, 0.08);
uniform float front_pixels = 1.6;
uniform sampler2D front_membership : filter_nearest, repeat_disable;
uniform sampler2D map_mode_colors : source_color, filter_nearest, repeat_disable;
uniform sampler2D resource_colors : source_color, filter_nearest, repeat_disable;
uniform float resource_mode = 0.0;
uniform sampler2DArray terrain_tiles : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D province_terrain : filter_nearest, repeat_disable;
uniform sampler2D terrain_surface : filter_nearest, repeat_enable;
uniform sampler2D border_plan_targets : filter_nearest, repeat_disable;
uniform sampler2D border_controller_ids : filter_nearest, repeat_disable;
uniform sampler2D relief_height : filter_linear_mipmap, repeat_enable;
uniform sampler2D relief_color : source_color, filter_linear_mipmap, repeat_enable;
// The depth of the sea (map_data/bathymetry.png): 1 at the coast and on the shelves, 0 over the abyss.
uniform sampler2D ocean_depth : filter_linear_mipmap, repeat_enable;
uniform float ocean_depth_ready = 0.0;
// How many cells of the authored world one cell of the id rasters stands for: 2 on a phone.
uniform float id_coarse = 1.0;
uniform vec3 ocean_shelf_color = vec3(0.050, 0.185, 0.225);
uniform float terrain_detail = 0.35;
// The atlas hillshade: slopes lit from the north-west, as a printed relief map lights them. It is
// worked out on the surface itself, so the flat map - which the scene's sun meets face on -
// shows its mountains as plainly as the globe does.
uniform float relief_shading = 0.9;
// Toggleable physical 3D heightmap vertex displacement (0 = flat legacy silhouette; Paper mode always fades to 0).
uniform float relief_displacement = 0.0;
uniform float relief_ocean_depth = 0.0;
uniform float relief_height_ready = 1.0;
// The ground as it looks from above and the light that falls on its relief, both baked offline from
// real data (Tools/TerrainCompiler/bake_ground.py). relief_color carries the colour; this carries the
// light, flat ground at 1 (stored over 1.6). One sample stands in for the four to eight height reads.
uniform sampler2D relief_light : filter_linear_mipmap, repeat_enable;
uniform float ground_ready = 0.0;
// How strongly the relief's broad forms lie over the fine light (relief_body_at); nought reads nothing.
uniform float relief_body = 0.0;
// The map is drawn in finished colours; this takes back the light the scene adds on flat ground.
uniform float ground_exposure = 0.76;
uniform float compat_renderer = 0.0;
uniform float terrain_ready = 0.0;
uniform float terrain_mode = 0.0;
uniform float political_opacity = 0.62;
// The nation palette a little short of full strength, so the paint reads as ink over ground
// rather than as a poster: the relief under China is a country, not a yellow sheet.
uniform float political_saturation = 0.86;
// 1 on the flat map: an atlas sheet read straight on, without the globe's light and curvature
// to soften it. The terrain tiles showing through the country colours read there as blotches
// and their fine grain as noise, so the flat map wears the colours thicker and the grain thinner.
uniform float flat_projection = 0.0;
uniform float terrain_repeat = 180.0;
// From which latitude tiled textures leave the latitude-longitude grid for a plane about the
// nearer pole, and over how many degrees the two are blended (polar_plane).
uniform float polar_tiling_from = 50.0;
uniform float polar_tiling_band = 14.0;
uniform float terrain_blend_texels = 1.15;
// Small: the noise's slope must stay below the line's width, or a province line wobbles,
// splits into strands and swells into blots (0.62 did; tested live against 0 and 0.15).
uniform float id_wander_texels = 0.15;

// Whether the map is smoothed at all, as a switch the player owns.
//
// Off is not a degraded version of on, it is a different picture: the raster exactly as it
// was authored, sampled at the nearest texel, with the texel grid visible. That is a real
// preference and this project has reasons to respect it - a map whose pixels you can count
// is a map whose data a modder can see - and it is also the cheaper picture, because the two
// octaves of value noise that take the boundaries off the grid are not evaluated at all.
uniform float map_smoothing = 1.0;
uniform float terrain_warp_texels = 2.20;
uniform float relief_strength = 0.8;
uniform float relief_color_opacity = 0.0;
// Matches the source scenario's Ocean terrain (#0f4a6b). The relief texture stays
// deliberately disabled: at strategic scale it reads as visual noise, not water.
// Darkened here to compensate for Godot's directional + ambient lighting; the final
// lit result is the source scenario's #0f4a6b rather than a washed-out cyan.
uniform vec3 ocean_color = vec3(0.012, 0.065, 0.105);
uniform float selection_active = 0.0;
// The country the player last right-clicked, by map index, or -1 for none.
uniform float highlighted_nation = -1.0;
uniform float selected_region_id = -1.0;
uniform float selected_province_id = -1.0;
// The live region the player picked, province by province (SelectedRegionMembers): a region a border
// has cut or a treaty has stitched together is no longer the region the raster was drawn with.
uniform sampler2D selected_region_members : filter_nearest, repeat_disable;
uniform float selected_region_live = 0.0;
uniform float detail_mix = 0.0;
uniform float province_detail = 0.0;
uniform float map_mode = 0.0;
// The atlas look (Simulation.MapLook, game/gui/78_map_look.json): warm paper and ink, and a sheet
// of paper from far away. Every term it adds stands behind atlas_look, and both switches start at
// nought, so a material nobody has configured - and the classic setting - draws the old map.
uniform float atlas_look = 0.0;
// 1 in the physical AAA mood ("realistic"); 0 in atlas, paper and classic.
uniform float realistic_look = 0.0;
// Optional Imperator-style interior translucency (0 = solid, 0.5 = balanced, 1 = translucent).
uniform float political_fill_translucency = 0.0;
// 0 close in, 1 where the map has become paper; worked out from the camera once a frame.
uniform float paper_mix = 0.0;
uniform float orbital_political_ink = 0.0;
// Rendering quality tier: 0 = DesktopHigh, 1 = MobileMedium, 2 = MobileLow (driven by PlatformProfile + QualityProfile).
uniform float quality_tier = 0.0;
// Linear colours; the defaults are the design's starting table, the game sets them from the skin.
uniform vec3 look_paper = vec3(0.8388, 0.8228, 0.7758);
// Cool Rayleigh slate shadow and neutral D65 daylight highlight (brightness stays exact grey hillshade).
uniform vec3 look_shade = vec3(0.0742, 0.0887, 0.1248);
uniform vec3 look_lamp = vec3(0.9560, 0.9473, 0.9216);
uniform float look_relief_tint = 0.28;
uniform vec3 look_sea_deep = vec3(0.0091, 0.0319, 0.0497);
uniform vec3 look_sea_mid = vec3(0.0168, 0.0704, 0.0976);
uniform vec3 look_sea_shelf = vec3(0.0467, 0.1470, 0.1620);
uniform vec3 look_sea_coast = vec3(0.1441, 0.3050, 0.2789);
uniform vec3 look_sea_chart = vec3(0.0232, 0.0578, 0.0802);
uniform vec3 look_foam = vec3(0.8879, 0.8796, 0.8550);
uniform vec3 look_coast_ink = vec3(0.0273, 0.0513, 0.0648);
uniform vec3 look_unowned = vec3(0.7379, 0.7231, 0.6724);
uniform float look_ground_show_near = 0.30;
uniform float look_cover_far = 0.95;
uniform float look_saturation_far = 0.80;
uniform float look_relief_far = 0.45;
uniform float look_far_band = 0.36;
uniform float look_far_band_pixels = 4.5;
uniform float look_foam_strength = 0.55;
uniform float look_waterline = 0.0;
uniform float look_sea_sheen = 0.30;
uniform float look_selection_width = 1.3;
// The selection stroke: ink, not gold light.
uniform vec3 selection_ink : source_color = vec3(0.09, 0.075, 0.06);
// Width, in screen pixels, of the solid ink just inside the picked region's boundary.
uniform float selected_region_pixels = 2.0;
float map_id(sampler2D map_texture, vec2 uv) {
    vec4 encoded = texture(map_texture, vec2(fract(uv.x), clamp(uv.y, 0.0, 1.0)));
    return floor(encoded.r * 255.0 + 0.5) + floor(encoded.g * 255.0 + 0.5) * 256.0;
}
float id_at(sampler2D ids, vec2 cell, vec2 size) {
    return map_id(ids, (cell + vec2(0.5)) / size);
}
vec4 nation_paint(float nation) {
    float low = mod(nation, 256.0);
    float high = floor(nation / 256.0);
    return texture(nation_palette, (vec2(low, high) + vec2(0.5)) / 256.0);
}
vec2 province_lut_uv(float province) {
    return (vec2(mod(province, 256.0), floor(province / 256.0)) + vec2(0.5)) / 256.0;
}
vec4 nation_lut_entry(float province) {
    return province > 0.5 ? texture(province_to_nation_lut, province_lut_uv(province)) : vec4(0.0);
}
float region_of(float province) {
    if (province < 0.5) return 0.0;
    vec4 encoded = texture(province_to_region_lut, province_lut_uv(province));
    return floor(encoded.r * 255.0 + 0.5) + floor(encoded.g * 255.0 + 0.5) * 256.0;
}
float nation_of(float province) {
    if (province < 0.5) return 0.0;
    vec4 encoded = texture(province_to_nation_lut, province_lut_uv(province));
    return floor(encoded.r * 255.0 + 0.5) + floor(encoded.g * 255.0 + 0.5) * 256.0;
}

/// A number between zero and one that depends only on where you are, and looks like nothing.
///
/// Two of these steer the terrain boundary off the grid it was stored on. A boundary
/// reconstructed from the raster alone is exact but straight, and a coastline of exact
/// straight segments meeting at texel corners reads as a machine drew it. Pushing the point
/// of sampling around by a texel or two first makes the same boundary wander the way ground
/// actually does, at no cost in fidelity: it is the same line, walked unevenly.
float hash21(vec2 p) {
    p = fract(p * vec2(127.31, 311.7));
    p += dot(p, p + 34.53);
    return fract(p.x * p.y);
}

float value_noise(vec2 p) {
    vec2 cell = floor(p);
    vec2 f = p - cell;
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(hash21(cell), hash21(cell + vec2(1.0, 0.0)), f.x),
               mix(hash21(cell + vec2(0.0, 1.0)), hash21(cell + vec2(1.0, 1.0)), f.x), f.y);
}

/// One row of atlas_noise: `period` cells round the world, so the row closes on itself at the
/// date line.
float atlas_noise_row(float u, float period, float row) {
    float x = fract(u) * period;
    float cell = floor(x);
    float f = x - cell;
    f = f * f * (3.0 - 2.0 * f);
    return mix(hash21(vec2(mod(cell, period), row)), hash21(vec2(mod(cell + 1.0, period), row)), f);
}

/// value_noise laid on the map, `across` cells round the equator, that meets itself at the date
/// line instead of drawing a seam there. On the globe a parallel at latitude L is cos(L) as long
/// as the equator, so a noise laid straight on the map would be squashed east to west into stripes
/// along the meridians near a pole. Each row of cells is given as many cells as fit round its own
/// parallel instead - a whole number, so it still closes - and the two rows either side of a point
/// are blended north to south as usual. On the flat map the parallels are as long as the equator
/// on screen, so there every row keeps the equator's count.
float atlas_noise(vec2 uv, float across, float flat_share) {
    float rows = max(round(across * 0.5), 1.0);
    float y = clamp(uv.y, 0.0, 1.0) * rows;
    float row = floor(y);
    float f = y - row;
    f = f * f * (3.0 - 2.0 * f);
    float shrink0 = mix(cos((row / rows - 0.5) * 3.1415927), 1.0, flat_share);
    float shrink1 = mix(cos(((row + 1.0) / rows - 0.5) * 3.1415927), 1.0, flat_share);
    float period0 = max(round(across * shrink0), 1.0);
    float period1 = max(round(across * shrink1), 1.0);
    return mix(atlas_noise_row(uv.x, period0, row), atlas_noise_row(uv.x, period1, row + 1.0), f);
}

/// Two octaves, centred on zero: a slow wander with a finer one riding on it.
float grain(vec2 p) {
    return value_noise(p) * 0.66 + value_noise(p * 2.7 + 11.3) * 0.34 - 0.5;
}

/// One row of the four-by-four block of ids around a cell: the column before it, its own two
/// columns, and the one after.
vec4 id_row(sampler2D ids, vec2 cell, vec2 size) {
    return vec4(id_at(ids, cell + vec2(-1.0, 0.0), size), id_at(ids, cell, size),
                id_at(ids, cell + vec2(1.0, 0.0), size), id_at(ids, cell + vec2(2.0, 0.0), size));
}

/// Which of four ids are the one asked about, as ones and zeroes.
vec4 same_id(vec4 ids, float id) {
    return step(abs(ids - vec4(id)), vec4(0.5));
}

/// How strongly one label claims a point of a cell, smoothed over the texels around it.
///
/// Each of the cell's four corners is blurred with its eight neighbours - a tent of one texel
/// either way - and the point is interpolated between the blurred corners rather than the raw
/// ones. A blur alone would also dissolve anything a texel wide, and a one-texel island or a
/// city state is exactly the ground a player most wants to see, so a corner the blur would
/// hand to its neighbours is pulled most of the way back to the label it was painted with.
float label_claim(vec4 m0, vec4 m1, vec4 m2, vec4 m3, vec2 f) {
    vec2 r0 = vec2(m0.x * 0.5 + m0.y + m0.z * 0.5, m0.y * 0.5 + m0.z + m0.w * 0.5);
    vec2 r1 = vec2(m1.x * 0.5 + m1.y + m1.z * 0.5, m1.y * 0.5 + m1.z + m1.w * 0.5);
    vec2 r2 = vec2(m2.x * 0.5 + m2.y + m2.z * 0.5, m2.y * 0.5 + m2.z + m2.w * 0.5);
    vec2 r3 = vec2(m3.x * 0.5 + m3.y + m3.z * 0.5, m3.y * 0.5 + m3.z + m3.w * 0.5);
    vec2 top = (r0 * 0.5 + r1 + r2 * 0.5) * 0.25;
    vec2 bottom = (r1 * 0.5 + r2 + r3 * 0.5) * 0.25;
    vec2 own_top = m1.yz;
    vec2 own_bottom = m2.yz;
    // C1-continuous, two-label-symmetric preservation: keeps 1-texel islands and narrow strips
    // visible without snapping shallow diagonal staircase bends or triple junctions back onto
    // the square texel grid.
    vec2 top_own = mix(vec2(1.0) - top, top, own_top);
    vec2 bottom_own = mix(vec2(1.0) - bottom, bottom, own_bottom);
    top = mix(top, own_top, 0.50 * (vec2(1.0) - smoothstep(vec2(0.22), vec2(0.58), top_own)));
    bottom = mix(bottom, own_bottom, 0.50 * (vec2(1.0) - smoothstep(vec2(0.22), vec2(0.58), bottom_own)));
    return mix(mix(top.x, top.y, f.x), mix(bottom.x, bottom.y, f.x), f.y);
}

// A label is evaluated by resolve_block when it first appears.

/// Boundaries recovered from the four-by-four block of ids around a cell.
///
/// The four-texel reconstruction recovers a boundary to within half a texel, which is exact
/// for a straight edge at forty-five degrees and wrong for everything else: a coast running at
/// a shallow angle was digitised as runs of four texels and a one-texel step, and half a texel
/// of reconstruction keeps every step. Close in a texel is several screen pixels, and the
/// steps are the staircase the map was criticised for.
///
/// So every label in the block makes its smoothed claim, the strongest takes the pixel, and
/// the coverage is how far it leads the runner-up. The half-way line is where the two claims
/// are equal - the coast as it ran before it was digitised, a shallow slope as a slope and a
/// round bay as a round bay. Every label in the block is asked, not only those at the cell's
/// corners: a label two texels away still has a claim here, and leaving it out makes the
/// answer jump at every cell edge, which is a staircase again by another route. With two
/// labels the lead changes by one a texel across a straight edge, as the raw coverage did,
/// so the lines drawn off it keep their width in screen pixels.
///
/// `reach` is how far away that edge is, in texels. The coverage cannot say: it is full half a
/// texel from the boundary, and every pixel beyond that read as standing half a texel off it.
/// Once a texel was a few pixels across, the shoulder and the stroke of every line reached
/// right out to the edge of the block - a pale band two texels wide down each side of each
/// province line, its outer edge the texel grid, and a grey one down every coast. The lead
/// itself keeps growing: one a texel for the first half texel, as the coverage does, then a
/// half a texel as the blur runs out, to one at a texel and a half.
float resolve_block(vec4 r0, vec4 r1, vec4 r2, vec4 r3, vec2 f, out float near_id, out float other_id, out float reach) {
    // Fast exit for uniform 4x4 interiors (~92%+ of pixels): avoids 16 weigh_label + label_claim evaluations.
    float center_id = r1.y;
    vec4 center_v = vec4(center_id);
    if (all(lessThan(abs(r0 - center_v), vec4(0.5))) &&
        all(lessThan(abs(r1 - center_v), vec4(0.5))) &&
        all(lessThan(abs(r2 - center_v), vec4(0.5))) &&
        all(lessThan(abs(r3 - center_v), vec4(0.5)))) {
        near_id = center_id;
        other_id = center_id;
        reach = 1.5;
        return 1.0;
    }
    float best = -1.0;
    float best_id = -1.0;
    float second = 0.0;
    float second_id = -1.0;
    // Visit each distinct label once, keeping the old corner-first order even at ties.
    // A label's claim depends only on the unmodified block and f. If it has already lost
    // to the top two, later votes cannot put it ahead of either. Reuse its four masks to
    // retire every occurrence. -1 is outside the unsigned IDs, including the sea (0).
    vec4 corners = vec4(r1.yz, r2.yz);
    vec4 upper = r0;
    vec4 sides = vec4(r1.x, r1.w, r2.x, r2.w);
    vec4 lower = r3;
    for (int vote = 0; vote < 16; vote++) {
        vec4 candidates = corners;
        if (all(lessThan(candidates, vec4(-0.5)))) candidates = upper;
        if (all(lessThan(candidates, vec4(-0.5)))) candidates = sides;
        if (all(lessThan(candidates, vec4(-0.5)))) candidates = lower;
        if (all(lessThan(candidates, vec4(-0.5)))) break;
        float label = candidates.x >= 0.0 ? candidates.x : (candidates.y >= 0.0 ? candidates.y :
            (candidates.z >= 0.0 ? candidates.z : candidates.w));
        vec4 m0 = same_id(r0, label);
        vec4 m1 = same_id(r1, label);
        vec4 m2 = same_id(r2, label);
        vec4 m3 = same_id(r3, label);
        float claim = label_claim(m0, m1, m2, m3, f);
        if (claim > best) { second = best; second_id = best_id; best = claim; best_id = label; }
        else if (claim > second) { second = claim; second_id = label; }
        corners = mix(corners, vec4(-1.0), vec4(m1.yz, m2.yz));
        upper = mix(upper, vec4(-1.0), m0);
        sides = mix(sides, vec4(-1.0), vec4(m1.x, m1.w, m2.x, m2.w));
        lower = mix(lower, vec4(-1.0), m3);
    }
    near_id = best_id;
    other_id = second_id < -0.5 ? best_id : second_id;
    float lead = clamp(best - second, 0.0, 1.0);
    reach = lead < 0.5 ? lead : lead * 2.0 - 0.5;
    return clamp(0.5 + best - second, 0.0, 1.0);
}

/// The terrain type this point stands on, as the slot number of its ground texture.
float slot_at(sampler2D surface, vec2 cell, vec2 size) {
    vec2 uv = (cell + vec2(0.5)) / size;
    return floor(texture(surface, vec2(fract(uv.x), clamp(uv.y, 0.0, 1.0))).r * 255.0 + 0.5);
}

/// The same reconstruction the borders use, applied to which ground is underfoot.
///
/// The terrain map is an id map like any other - the number in it selects a texture, and the
/// average of two texture numbers is not a texture number - so it was read nearest and
/// rounded, and the ground changed abruptly at the edge of a texel. That is the single most
/// visible grid on the map: not a line anywhere, but every square of grass meeting every
/// square of rock, over the whole world.
vec4 slot_row(sampler2D surface, vec2 cell, vec2 size) {
    return vec4(slot_at(surface, cell + vec2(-1.0, 0.0), size), slot_at(surface, cell, size),
                slot_at(surface, cell + vec2(1.0, 0.0), size), slot_at(surface, cell + vec2(2.0, 0.0), size));
}

float terrain_coverage(sampler2D surface, vec2 uv, bool smooth_edges, out float near_slot, out float other_slot) {
    vec2 size = vec2(textureSize(surface, 0));
    vec2 g = uv * size - vec2(0.5);
    vec2 base_cell = floor(g);
    vec2 f = g - base_cell;
    if (smooth_edges) {
        float reach;
        return resolve_block(slot_row(surface, base_cell + vec2(0.0, -1.0), size), slot_row(surface, base_cell, size),
                             slot_row(surface, base_cell + vec2(0.0, 1.0), size), slot_row(surface, base_cell + vec2(0.0, 2.0), size),
                             f, near_slot, other_slot, reach);
    }

    float s00 = slot_at(surface, base_cell, size);
    float s10 = slot_at(surface, base_cell + vec2(1.0, 0.0), size);
    float s01 = slot_at(surface, base_cell + vec2(0.0, 1.0), size);
    float s11 = slot_at(surface, base_cell + vec2(1.0, 1.0), size);

    float w00 = (1.0 - f.x) * (1.0 - f.y);
    float w10 = f.x * (1.0 - f.y);
    float w01 = (1.0 - f.x) * f.y;
    float w11 = f.x * f.y;

    near_slot = f.x < 0.5 ? (f.y < 0.5 ? s00 : s01) : (f.y < 0.5 ? s10 : s11);

    float coverage = 0.0;
    coverage += abs(s00 - near_slot) < 0.5 ? w00 : 0.0;
    coverage += abs(s10 - near_slot) < 0.5 ? w10 : 0.0;
    coverage += abs(s01 - near_slot) < 0.5 ? w01 : 0.0;
    coverage += abs(s11 - near_slot) < 0.5 ? w11 : 0.0;

    other_slot = near_slot;
    float claim = 0.0;
    if (abs(s00 - near_slot) >= 0.5 && w00 > claim) { claim = w00; other_slot = s00; }
    if (abs(s10 - near_slot) >= 0.5 && w10 > claim) { claim = w10; other_slot = s10; }
    if (abs(s01 - near_slot) >= 0.5 && w01 > claim) { claim = w01; other_slot = s01; }
    if (abs(s11 - near_slot) >= 0.5 && w11 > claim) { claim = w11; other_slot = s11; }
    return coverage;
}

/// Coverage of the nearest id over this pixel, and the neighbour with the next best claim.
///
/// This is the whole of the technique. An id map sampled nearest gives a hard staircase at
/// the texel grid; sampled linearly it gives mush, because ids are labels and the average of
/// two labels is not a label. So the ids are read at the four texels around the point and
/// turned into a coverage instead: how much of this pixel belongs to the label the pixel is
/// nearest to. That is a smooth field whose half-way line is a straight edge cutting through
/// the texel grid at any angle, which is exactly the boundary the raster was drawn from -
/// recovered rather than approximated. Everything else here is reading off that one number.
float boundary_coverage(sampler2D ids, vec2 uv, bool smooth_edges, out float near_id, out float other_id, out float reach) {
    vec2 size = vec2(textureSize(ids, 0));
    vec2 grid = uv * size - vec2(0.5);
    vec2 base_cell = floor(grid);
    vec2 f = grid - base_cell;

    if (smooth_edges) {
        return resolve_block(id_row(ids, base_cell + vec2(0.0, -1.0), size), id_row(ids, base_cell, size),
                             id_row(ids, base_cell + vec2(0.0, 1.0), size), id_row(ids, base_cell + vec2(0.0, 2.0), size),
                             f, near_id, other_id, reach);
    }
    float i00 = id_at(ids, base_cell, size);
    float i10 = id_at(ids, base_cell + vec2(1.0, 0.0), size);
    float i01 = id_at(ids, base_cell + vec2(0.0, 1.0), size);
    float i11 = id_at(ids, base_cell + vec2(1.0, 1.0), size);

    float w00 = (1.0 - f.x) * (1.0 - f.y);
    float w10 = f.x * (1.0 - f.y);
    float w01 = (1.0 - f.x) * f.y;
    float w11 = f.x * f.y;

    near_id = f.x < 0.5 ? (f.y < 0.5 ? i00 : i01) : (f.y < 0.5 ? i10 : i11);

    float coverage = 0.0;
    coverage += abs(i00 - near_id) < 0.5 ? w00 : 0.0;
    coverage += abs(i10 - near_id) < 0.5 ? w10 : 0.0;
    coverage += abs(i01 - near_id) < 0.5 ? w01 : 0.0;
    coverage += abs(i11 - near_id) < 0.5 ? w11 : 0.0;

    other_id = near_id;
    float claim = 0.0;
    if (abs(i00 - near_id) >= 0.5 && w00 > claim) { claim = w00; other_id = i00; }
    if (abs(i10 - near_id) >= 0.5 && w10 > claim) { claim = w10; other_id = i10; }
    if (abs(i01 - near_id) >= 0.5 && w01 > claim) { claim = w01; other_id = i01; }
    if (abs(i11 - near_id) >= 0.5 && w11 > claim) { claim = w11; other_id = i11; }
    reach = abs(coverage - 0.5);
    return coverage;
}

/// The country a map cell belongs to NOW. Derived directly from the lossless province_ids
/// raster via the compact 256x256 province_to_nation_lut (updated incrementally on ownership
/// changes), eliminating the redundant 5760x2880 region_ids and nation_ids textures.
float nation_at(vec2 cell, vec2 size) {
    float province = id_at(province_ids, cell, size);
    return nation_of(province);
}

float nation_at_cached(vec2 cell, vec2 size, inout float cache_prov, inout float cache_nation) {
    float province = id_at(province_ids, cell, size);
    if (province < 0.5) return 0.0;
    if (abs(province - cache_prov) >= 0.5) {
        cache_prov = province;
        cache_nation = nation_of(province);
    }
    return cache_nation;
}

vec4 nation_row_cached(vec2 cell, vec2 size, inout float cp, inout float cn) {
    return vec4(nation_at_cached(cell + vec2(-1.0, 0.0), size, cp, cn),
                nation_at_cached(cell, size, cp, cn),
                nation_at_cached(cell + vec2(1.0, 0.0), size, cp, cn),
                nation_at_cached(cell + vec2(2.0, 0.0), size, cp, cn));
}

float region_at_cached(vec2 cell, vec2 size, inout float cache_prov, inout float cache_region) {
    float province = id_at(province_ids, cell, size);
    if (province < 0.5) return 0.0;
    if (abs(province - cache_prov) >= 0.5) {
        cache_prov = province;
        cache_region = region_of(province);
    }
    return cache_region;
}

vec4 region_row_cached(vec2 cell, vec2 size, inout float cp, inout float cr) {
    return vec4(region_at_cached(cell + vec2(-1.0, 0.0), size, cp, cr),
                region_at_cached(cell, size, cp, cr),
                region_at_cached(cell + vec2(1.0, 0.0), size, cp, cr),
                region_at_cached(cell + vec2(2.0, 0.0), size, cp, cr));
}

/// What is known beforehand about the four by four cells a boundary is rebuilt from: 0 (nothing known),
/// 1 (all share initial nation) or 2 (all share one province). Keep the signature exact (PhoneMapShader / MapIdBlocks).
vec2 id_block(vec2 cell, vec2 size) { return vec2(0.0); }

/// The same for countries - and, the sea being a country id like any other here, for every
/// shore on the map as well.
float nation_coverage(vec2 uv, bool smooth_edges, out float near_id, out float other_id, out float reach) {
    vec2 size = vec2(textureSize(province_ids, 0));
    vec2 grid = uv * size - vec2(0.5);
    vec2 base_cell = floor(grid);
    vec2 f = grid - base_cell;
    float cp = -1.0;
    float cn = 0.0;

    if (smooth_edges) {
        return resolve_block(nation_row_cached(base_cell + vec2(0.0, -1.0), size, cp, cn),
                             nation_row_cached(base_cell, size, cp, cn),
                             nation_row_cached(base_cell + vec2(0.0, 1.0), size, cp, cn),
                             nation_row_cached(base_cell + vec2(0.0, 2.0), size, cp, cn),
                             f, near_id, other_id, reach);
    }
    float i00 = nation_at_cached(base_cell, size, cp, cn);
    float i10 = nation_at_cached(base_cell + vec2(1.0, 0.0), size, cp, cn);
    float i01 = nation_at_cached(base_cell + vec2(0.0, 1.0), size, cp, cn);
    float i11 = nation_at_cached(base_cell + vec2(1.0, 1.0), size, cp, cn);

    float w00 = (1.0 - f.x) * (1.0 - f.y);
    float w10 = f.x * (1.0 - f.y);
    float w01 = (1.0 - f.x) * f.y;
    float w11 = f.x * f.y;

    near_id = f.x < 0.5 ? (f.y < 0.5 ? i00 : i01) : (f.y < 0.5 ? i10 : i11);

    float coverage = 0.0;
    coverage += abs(i00 - near_id) < 0.5 ? w00 : 0.0;
    coverage += abs(i10 - near_id) < 0.5 ? w10 : 0.0;
    coverage += abs(i01 - near_id) < 0.5 ? w01 : 0.0;
    coverage += abs(i11 - near_id) < 0.5 ? w11 : 0.0;

    other_id = near_id;
    float claim = 0.0;
    if (abs(i00 - near_id) >= 0.5 && w00 > claim) { claim = w00; other_id = i00; }
    if (abs(i10 - near_id) >= 0.5 && w10 > claim) { claim = w10; other_id = i10; }
    if (abs(i01 - near_id) >= 0.5 && w01 > claim) { claim = w01; other_id = i01; }
    if (abs(i11 - near_id) >= 0.5 && w11 > claim) { claim = w11; other_id = i11; }
    reach = abs(coverage - 0.5);
    return coverage;
}

float region_coverage(vec2 uv, bool smooth_edges, out float near_id, out float other_id, out float reach) {
    vec2 size = vec2(textureSize(province_ids, 0));
    vec2 grid = uv * size - vec2(0.5);
    vec2 base_cell = floor(grid);
    vec2 f = grid - base_cell;
    float cp = -1.0;
    float cr = 0.0;

    if (smooth_edges) {
        return resolve_block(region_row_cached(base_cell + vec2(0.0, -1.0), size, cp, cr),
                             region_row_cached(base_cell, size, cp, cr),
                             region_row_cached(base_cell + vec2(0.0, 1.0), size, cp, cr),
                             region_row_cached(base_cell + vec2(0.0, 2.0), size, cp, cr),
                             f, near_id, other_id, reach);
    }
    float i00 = region_at_cached(base_cell, size, cp, cr);
    float i10 = region_at_cached(base_cell + vec2(1.0, 0.0), size, cp, cr);
    float i01 = region_at_cached(base_cell + vec2(0.0, 1.0), size, cp, cr);
    float i11 = region_at_cached(base_cell + vec2(1.0, 1.0), size, cp, cr);

    float w00 = (1.0 - f.x) * (1.0 - f.y);
    float w10 = f.x * (1.0 - f.y);
    float w01 = (1.0 - f.x) * f.y;
    float w11 = f.x * f.y;

    near_id = f.x < 0.5 ? (f.y < 0.5 ? i00 : i01) : (f.y < 0.5 ? i10 : i11);

    float coverage = 0.0;
    coverage += abs(i00 - near_id) < 0.5 ? w00 : 0.0;
    coverage += abs(i10 - near_id) < 0.5 ? w10 : 0.0;
    coverage += abs(i01 - near_id) < 0.5 ? w01 : 0.0;
    coverage += abs(i11 - near_id) < 0.5 ? w11 : 0.0;

    other_id = near_id;
    float claim = 0.0;
    if (abs(i00 - near_id) >= 0.5 && w00 > claim) { claim = w00; other_id = i00; }
    if (abs(i10 - near_id) >= 0.5 && w10 > claim) { claim = w10; other_id = i10; }
    if (abs(i01 - near_id) >= 0.5 && w01 > claim) { claim = w01; other_id = i01; }
    if (abs(i11 - near_id) >= 0.5 && w11 > claim) { claim = w11; other_id = i11; }
    reach = abs(coverage - 0.5);
    return coverage;
}

vec4 plate_catch_up(float province) {
    float low = mod(province, 256.0);
    float high = floor(province / 256.0);
    return texture(province_owner_colors, (vec2(low, high) + vec2(0.5)) / 256.0);
}
vec4 control_color(float province) {
    float low = mod(province, 256.0);
    float high = floor(province / 256.0);
    return texture(province_control_colors, (vec2(low, high) + vec2(0.5)) / 256.0);
}
float occupation_mask(vec4 control) {
    return step(0.10, control.a) * (1.0 - step(0.75, control.a));
}
vec3 occupation_ribbons(vec3 owner, vec3 controller, vec2 at, float detail, float active) {
    float axis = at.x * 2.0 + at.y;
    float deriv = max(fwidth(axis) * pixel_share, 0.000001);
    float freq_lo = mix(72.0, 360.0, detail);
    float fp_lo = deriv * freq_lo;
    float d_lo = abs(fract(axis * freq_lo) - 0.5);
    float freq_hi = 1800.0;
    float fp_hi = deriv * freq_hi;
    float d_hi = abs(fract(axis * freq_hi) - 0.5);
    float fine_mix = 1.0 - smoothstep(0.018, 0.055, fp_lo);
    float d = mix(d_lo, d_hi, fine_mix);
    float footprint = max(mix(fp_lo, fp_hi, fine_mix), 0.0001);
    // Held ground wears the colour of whoever holds it, hatched subtly with the owner's
    // across two world-anchored octaves; at orbit distance it reads cleanly as the holder's.
    float visible = 1.0 - smoothstep(0.18, 0.42, footprint);
    float aa = min(footprint * 0.6, 0.055);
    float key = 1.0 - smoothstep(0.095 - aa, 0.095 + aa, d);
    float ribbon = 1.0 - smoothstep(0.060 - aa, 0.060 + aa, d);
    vec3 inked = mix(controller, vec3(0.055, 0.075, 0.085), key * 0.45);
    inked = mix(inked, owner, ribbon * 0.50);
    return mix(owner, mix(controller, inked, visible), active);
}
float lease_mask(vec4 control) {
    return step(0.76, control.a) * (1.0 - step(0.92, control.a));
}
// A lease leaves sovereignty with the owner. Stagger the tenant's
// dots on a fixed world grid and draw their radii in screen pixels.
// Crossfade two grids instead of sliding them across every province.
float lease_dots(vec2 cell, vec2 span) {
    cell.x += mod(floor(cell.y), 2.0) * 0.5;
    vec2 d = (fract(cell) - 0.5) / max(span, vec2(0.0001));
    return 1.0 - smoothstep(0.9, 2.1, length(d));
}
vec3 lease_weave(vec3 owner, vec3 tenant, vec2 at, float active) {
    vec2 cell = at * vec2(576.0, 288.0);
    vec2 span = fwidth(cell) * pixel_share;
    if (active < 0.5) return owner;
    float footprint = max(span.x, span.y);
    float fine = 1.0 - smoothstep(0.008, 0.026, footprint);
    float dots = mix(lease_dots(cell, span), lease_dots(4.0 * cell, 4.0 * span), fine);
    float visibility = 1.0 - smoothstep(0.10, 0.23, footprint);
    return mix(owner, tenant, visibility * (0.10 + dots * 0.85));
}
float occupation_controller(float province) {
    vec2 at = (vec2(mod(province, 256.0), floor(province / 256.0)) + 0.5) / 256.0;
    vec2 code = round(texture(border_controller_ids, at).rg * 255.0);
    return code.r + code.g * 256.0;
}
vec4 map_mode_color(float nation) {
    float low = mod(nation, 256.0);
    float high = floor(nation / 256.0);
    return texture(map_mode_colors, (vec2(low, high) + vec2(0.5)) / 256.0);
}
float selected_member(float province) {
    float low = mod(province, 256.0);
    float high = floor(province / 256.0);
    return texture(selected_region_members, (vec2(low, high) + vec2(0.5)) / 256.0).r;
}
vec3 front_data(float province) {
    float low = mod(province, 256.0);
    float high = floor(province / 256.0);
    return texture(front_membership, (vec2(low, high) + vec2(0.5)) / 256.0).rgb;
}
float front_crossing(float province, vec3 here, vec2 uv) {
    float other_province = map_id(province_ids, uv);
    vec3 other = front_data(other_province);
    float both = step(0.002, here.r) * step(0.002, other.r);
    float same_war = 1.0 - step(0.002, abs(here.r - other.r));
    float opposite_sides = step(0.20, abs(here.g - other.g));
    return both * same_war * opposite_sides * step(0.5, abs(province - other_province));
}
float planned_border(float province, vec2 uv) {
    vec2 lookup = (vec2(mod(province, 256.0), floor(province / 256.0)) + 0.5) / 256.0;
    vec4 target = round(texture(border_plan_targets, lookup) * 255.0);
    float own = target.r + target.g * 256.0;
    float enemy = target.b + target.a * 256.0;
    float neighbor = map_id(province_ids, uv);
    vec2 neighbor_lookup = (vec2(mod(neighbor, 256.0), floor(neighbor / 256.0)) + 0.5) / 256.0;
    // Decode this lookup directly: map_id's repeating raster sampler is incompatible
    // with repeat_disable controller lookups in Godot's shader compiler.
    vec4 here_code = round(texture(border_controller_ids, lookup) * 255.0);
    vec2 other_code = round(texture(border_controller_ids, neighbor_lookup).rg * 255.0);
    float here_owner = here_code.r + here_code.g * 256.0;
    float other_owner = other_code.r + other_code.g * 256.0;
    // A corner post between two enemies carries the second one in blue and alpha (nought when there is none).
    float enemy2 = here_code.b + here_code.a * 256.0;
    float meets_enemy = max(1.0 - step(0.5, abs(enemy - other_owner)),
        step(0.5, enemy2) * (1.0 - step(0.5, abs(enemy2 - other_owner))));
    return step(0.5, enemy) * (1.0 - step(0.5, abs(own - here_owner))) * meets_enemy;
}
uniform float fog_viewer = -1.0;
uniform sampler2D fog_visibility : filter_nearest, repeat_disable;
// How much of the tint to apply, which is a function of how close the camera is. What fog
// HIDES is not here and never was - that is the vision model, and it applies at every zoom.
// This is only the grey wash, and a grey wash over half a globe helps nobody read it.
uniform float fog_tint = 1.0;
uniform float fog_darkness = 0.74;
uniform float fog_saturation = 0.65;

// Province ids are discrete. Blend the two visibility bits using the same
// coverage as the province border, leaving intelligence and picking untouched.
float fog_known(float first, float second, float cover) {
    float here = texture(fog_visibility, province_lut_uv(first)).r;
    if (first == second || cover >= 0.999 || second < 0.5) return here;
    float there = texture(fog_visibility, province_lut_uv(second)).r;
    return mix(there, here, cover);
}
// The world's state on its own ground, by province (WorldGround): the night. Red is how bright
// a province's fields burn; alpha how bright the first of the cities that light it, and green
// and blue where that city stands inside a tile of the world, 128 tiles round it and 64 from
// pole to pole. The three tables after it name up to three more cities, nearest light first:
// red and green the place, blue the brightness. A city may stand in the province or near it.
uniform sampler2D province_world : filter_nearest, repeat_disable;
uniform sampler2D province_city2 : filter_nearest, repeat_disable;
uniform sampler2D province_city3 : filter_nearest, repeat_disable;
uniform sampler2D province_city4 : filter_nearest, repeat_disable;
// How much of the night is drawn: nought is a map without one (the player's setting).
uniform float world_lights = 0.0;
// Towards the sun in the map's own frame: x to longitude 0 on the equator, y to the north pole,
// z to 90 degrees east. The same on the globe and on the flat map.
uniform vec3 night_sun = vec3(1.0, 0.0, 0.0);
// One when the whole map is drawn at night, wherever the sun stands.
uniform float night_all = 0.0;
// What the night side keeps of its daylight colour. White where the scene's own sun already
// darkens it (a mod with a day and a night of its own).
uniform vec3 night_tint = vec3(0.76, 0.80, 0.90);
// The player's own share of the lamps' strength; nought leaves the night and no lamp under it.
uniform float night_lamps = 1.0;
// The season, as the simulation's roads and rivers have it (WaterConditions, WorldGround.SeasonOf),
// north and south: x and y how deep the winter is on the roads, z and w how far the rivers stand
// above their banks. All nought is a map without seasons (the player's setting, a campaign
// without them).
uniform vec4 world_season = vec4(0.0);
// x and y: how far into its thaw each half of the world is, the weeks of mud. z and w: how hard
// its lakes are frozen.
uniform vec4 world_frost = vec4(0.0);
/// One city's light at a point: x its glow, y how thick its lamps stand there. The glow is a core
/// as wide as the city's own streets and a fainter halo over its suburbs, both wider for a
/// brighter city and neither ever narrower than a pixel allows, so that from far away a city is a
/// soft point and not a hard one. It is reckoned from where the city stands (`place`, inside its
/// tile) and not from the province the pixel is in: it crosses a province's edge without a seam.
vec2 city_light(vec2 place, float bright, vec2 uv, float lat_cos, float pixel_km) {
    vec2 to_city = fract(uv * vec2(128.0, 64.0) - (place * 0.99609375 + 0.001953125) + 0.5) - 0.5;
    float km = length(to_city * vec2(lat_cos, 1.0)) * 312.7;
    float square = km * km;
    float core_km = 2.0 + 5.0 * bright;
    float halo_km = 7.0 + 26.0 * bright;
    float core_seen = max(core_km, pixel_km * 1.1);
    float halo_seen = max(halo_km, pixel_km * 3.4);
    // Close in the halo is drawn at two fifths: a wide glow over the ground the player is
    // reading is the first thing on the screen, and it is not the first thing on the map.
    float halo_gain = mix(0.4, 1.0, smoothstep(0.6, 4.0, pixel_km));
    // From far away only the great cities stand out as points: a lesser town's core fades by its
    // own brightness again, into the halo it shares with the towns round it. Without this a
    // country of a hundred middling towns is a rash of a hundred equal spots.
    float far_core = mix(1.0, bright, smoothstep(2.0, 12.0, pixel_km));
    float glow = bright * (0.9 * far_core * exp(-square / (core_seen * core_seen)) * (core_km / core_seen) +
        0.32 * halo_gain * exp(-square / (halo_seen * halo_seen)) * (halo_km / halo_seen));
    return vec2(glow, bright * exp(-square / (halo_km * halo_km)));
}
/// One lamp to a cell of a grid `across` cells round the world, anywhere in the middle half of its
/// cell, burning in `share` of the cells. The grid is laid at an angle (`lean`, its cosine and
/// sine), so no row of lamps runs along a parallel and no two grids line up. A lamp is a round
/// point `pixels` across on the screen whatever the latitude, the projection and the zoom, and
/// never wider than a quarter of its cell: it cannot leave the cell, so one cell is all a pixel
/// has to ask about. `uv_dx` and `uv_dy` are what one screen pixel is in UV.
float lamp_field(vec2 uv, vec2 uv_dx, vec2 uv_dy, float across, vec2 lean, float share, float pixels) {
    vec2 scale = vec2(across, across * 0.5);
    mat2 turn = mat2(vec2(lean.x, lean.y), vec2(-lean.y, lean.x));
    vec2 at = turn * (uv * scale);
    vec2 cell = floor(at);
    // An integer hash: a sine or a fract of a product repeats every few cells of a grid.
    uint h = uint(int(cell.x)) * 1597334677u ^ uint(int(cell.y)) * 3812015801u;
    h = (h ^ (h >> 16u)) * 2246822519u;
    h = h ^ (h >> 13u);
    if (float(h & 1023u) >= share * 1024.0) return 0.0;
    vec2 away = at - cell - (vec2(0.25) + 0.5 * vec2(float((h >> 10u) & 1023u), float((h >> 20u) & 1023u)) / 1023.0);
    // The same step in screen pixels: the grid's two screen derivatives, inverted.
    vec2 across_x = turn * (uv_dx * scale);
    vec2 across_y = turn * (uv_dy * scale);
    float det = across_x.x * across_y.y - across_x.y * across_y.x;
    if (abs(det) < 1.0e-12) return 0.0;
    float away_pixels = length(vec2(away.x * across_y.y - away.y * across_y.x, across_x.x * away.y - across_x.y * away.x) / det);
    float cell_pixels = 1.0 / max(max(length(across_x), length(across_y)), 1.0e-6);
    float reach = min(pixels * (0.6 + 0.4 * float(h >> 30u) / 3.0), 0.25 * cell_pixels);
    return 1.0 - smoothstep(reach * 0.35, reach, away_pixels);
}
// Positive cubic B-spline weights round raster bends without the overshoot of a
// sharpening cubic. Four hardware-linear fetches reproduce a 4x4 footprint.
// Called only near a river: most globe fragments retain the single-fetch path.
float river_contour(vec2 uv, float linear_distance) {
    if (river_curve_filter < 0.001 || abs(linear_distance) > 2.0) return linear_distance;
    vec2 size = vec2(textureSize(hydrology_map, 0));
    vec2 point = uv * size - 0.5;
    vec2 cell = floor(point);
    vec2 f = fract(point);
    vec2 inverse_f = vec2(1.0) - f;
    vec2 w0 = inverse_f * inverse_f * inverse_f / 6.0;
    vec2 w1 = (3.0 * f * f * f - 6.0 * f * f + 4.0) / 6.0;
    vec2 w2 = (-3.0 * f * f * f + 3.0 * f * f + 3.0 * f + 1.0) / 6.0;
    vec2 w3 = f * f * f / 6.0;
    vec2 first = w0 + w1;
    vec2 second = w2 + w3;
    vec2 a = (cell - 1.0 + w1 / first + 0.5) / size;
    vec2 b = (cell + 1.0 + w3 / second + 0.5) / size;
    // Longitude repeats, but neither pole may sample the opposite hemisphere.
    a.y = clamp(a.y, 0.5 / size.y, 1.0 - 0.5 / size.y);
    b.y = clamp(b.y, 0.5 / size.y, 1.0 - 0.5 / size.y);
    float north = texture(hydrology_map, a).g * first.x +
        texture(hydrology_map, vec2(b.x, a.y)).g * second.x;
    float south = texture(hydrology_map, vec2(a.x, b.y)).g * first.x +
        texture(hydrology_map, b).g * second.x;
    float curved = ((north * first.y + south * second.y) * 255.0 - 128.0) / 16.0;
    // Keep tiny authored headwaters: cubic averaging must not erase a one-cell source.
    curved = min(curved, linear_distance + 0.25);
    return mix(linear_distance, curved, river_curve_filter);
}
// Same rounding as DateLineSeam.WrappedFrequency: a whole number of cycles
// around the world, so the wave at longitude 180 is the wave at -180.
float seam_frequency(float freq, float width) {
    return sign(freq) * max(1.0, round(abs(freq) * width / 6.2831853)) * 6.2831853 / max(width, 1.0);
}
// The poles. Every meridian meets there, so anything tiled in latitude and longitude - a
// terrain tile, a wave train - is squeezed into ever thinner wedges towards them, and the
// ice caps wore a sunburst of streaks. Near a pole the tiles are laid instead on the
// stereographic plane about it: conformal, so a tile keeps its shape, and with no seam and no
// point where the columns meet. Measured in radians of the Earth's surface at the pole, so
// `per_radian` repeats match the grid's own density and the two blend without a jump in size.
// Only on the globe: the flat map is the grid, and a tile there is meant to follow it.
float polar_blend(vec2 uv) {
    if (flat_projection > 0.99) return 0.0;
    float latitude = abs(0.5 - clamp(uv.y, 0.0, 1.0)) * 180.0;
    if (latitude < polar_tiling_from) return 0.0;
    return smoothstep(polar_tiling_from, polar_tiling_from + max(polar_tiling_band, 0.1), latitude)
        * (1.0 - flat_projection);
}
vec2 polar_plane(vec2 uv, float per_radian) {
    float lon = uv.x * 6.2831853;
    float lat = (0.5 - clamp(uv.y, 0.0, 1.0)) * 3.1415927;
    float c = cos(lat);
    return vec2(c * sin(lon), c * cos(lon)) * (2.0 / (1.0 + abs(sin(lat)))) * per_radian;
}
float sea_wave_field(vec2 at, vec3 fx) {
    return (sin(dot(at, vec2(fx.x, 0.0062)) + TIME * 0.55)
          + 0.62 * sin(dot(at, vec2(fx.y, 0.0094)) + TIME * 0.41)
          + 0.38 * sin(dot(at, vec2(fx.z, -0.0230)) + TIME * 0.72)) / 2.0;
}
float sea_crest_field(vec2 at) {
    return sin(dot(at, vec2(-0.0180, 0.0094)) + TIME * 0.41
             + 1.1 * sin(dot(at, vec2(0.0330, 0.0195)) + TIME * 0.9));
}
// Mipmaps are averaged inward, so the column at u=0 never meets the column at
// u=1 and the date line reads as a second border. Near that cut, bilinear-sample
// the base level with longitude wrapped and latitude clamped. Poles stay put.
vec4 seam_lod0_political_map(vec2 uv) {
    vec2 size = vec2(textureSize(political_map, 0));
    vec2 p = vec2(fract(uv.x), clamp(uv.y, 0.0, 1.0)) * size - 0.5;
    vec2 f = fract(p);
    vec2 i = floor(p);
    float x0 = mod(i.x, size.x);
    float x1 = mod(i.x + 1.0, size.x);
    float y0 = clamp(i.y, 0.0, size.y - 1.0);
    float y1 = clamp(i.y + 1.0, 0.0, size.y - 1.0);
    vec2 texel = 1.0 / size;
    vec4 a = textureLod(political_map, (vec2(x0, y0) + 0.5) * texel, 0.0);
    vec4 b = textureLod(political_map, (vec2(x1, y0) + 0.5) * texel, 0.0);
    vec4 c = textureLod(political_map, (vec2(x0, y1) + 0.5) * texel, 0.0);
    vec4 d = textureLod(political_map, (vec2(x1, y1) + 0.5) * texel, 0.0);
    return mix(mix(a, b, f.x), mix(c, d, f.x), f.y);
}
vec4 seam_sample_political_map(vec2 uv) {
    vec2 wrapped = vec2(fract(uv.x), clamp(uv.y, 0.0, 1.0));
    vec4 mipped = texture(political_map, wrapped);
    float width = max(float(textureSize(political_map, 0).x), 1.0);
    // Derivatives are supported by Compatibility too; textureQueryLod is not.
    // Measure the unwrapped UV so crossing the date line cannot create a huge footprint.
    vec2 texels = uv * vec2(textureSize(political_map, 0));
    float footprint = max(length(dFdx(texels)), length(dFdy(texels)));
    float span = max(footprint, 1.0) * 1.5 / width;
    float along = min(wrapped.x, 1.0 - wrapped.x);
    float at_seam = 1.0 - smoothstep(span * 0.35, max(span, 0.000001), along);
    if (at_seam <= 0.0) return mipped;
    return mix(mipped, seam_lod0_political_map(wrapped), at_seam);
}
vec4 seam_lod0_ocean_depth(vec2 uv) {
    vec2 size = vec2(textureSize(ocean_depth, 0));
    vec2 p = vec2(fract(uv.x), clamp(uv.y, 0.0, 1.0)) * size - 0.5;
    vec2 f = fract(p);
    vec2 i = floor(p);
    float x0 = mod(i.x, size.x);
    float x1 = mod(i.x + 1.0, size.x);
    float y0 = clamp(i.y, 0.0, size.y - 1.0);
    float y1 = clamp(i.y + 1.0, 0.0, size.y - 1.0);
    vec2 texel = 1.0 / size;
    vec4 a = textureLod(ocean_depth, (vec2(x0, y0) + 0.5) * texel, 0.0);
    vec4 b = textureLod(ocean_depth, (vec2(x1, y0) + 0.5) * texel, 0.0);
    vec4 c = textureLod(ocean_depth, (vec2(x0, y1) + 0.5) * texel, 0.0);
    vec4 d = textureLod(ocean_depth, (vec2(x1, y1) + 0.5) * texel, 0.0);
    return mix(mix(a, b, f.x), mix(c, d, f.x), f.y);
}
vec4 seam_sample_ocean_depth(vec2 uv, vec2 uv_dx, vec2 uv_dy) {
    vec2 wrapped = vec2(fract(uv.x), clamp(uv.y, 0.0, 1.0));
    vec4 mipped = texture(ocean_depth, wrapped);
    vec2 size = vec2(textureSize(ocean_depth, 0));
    float width = max(size.x, 1.0);
    // Measure the unwrapped UV footprint from uniform-control-flow screen derivatives
    // so crossing the date line or branching on ocean pixels avoids GLES3 derivative stalls.
    float footprint = max(length(uv_dx * size), length(uv_dy * size));
    float span = max(footprint, 1.0) * 1.5 / width;
    float along = min(wrapped.x, 1.0 - wrapped.x);
    float at_seam = 1.0 - smoothstep(span * 0.35, max(span, 0.000001), along);
    if (at_seam <= 0.0) return mipped;
    return mix(mipped, seam_lod0_ocean_depth(wrapped), at_seam);
}
vec4 seam_lod0_relief_color(vec2 uv) {
    vec2 size = vec2(textureSize(relief_color, 0));
    vec2 p = vec2(fract(uv.x), clamp(uv.y, 0.0, 1.0)) * size - 0.5;
    vec2 f = fract(p);
    vec2 i = floor(p);
    float x0 = mod(i.x, size.x);
    float x1 = mod(i.x + 1.0, size.x);
    float y0 = clamp(i.y, 0.0, size.y - 1.0);
    float y1 = clamp(i.y + 1.0, 0.0, size.y - 1.0);
    vec2 texel = 1.0 / size;
    vec4 a = textureLod(relief_color, (vec2(x0, y0) + 0.5) * texel, 0.0);
    vec4 b = textureLod(relief_color, (vec2(x1, y0) + 0.5) * texel, 0.0);
    vec4 c = textureLod(relief_color, (vec2(x0, y1) + 0.5) * texel, 0.0);
    vec4 d = textureLod(relief_color, (vec2(x1, y1) + 0.5) * texel, 0.0);
    return mix(mix(a, b, f.x), mix(c, d, f.x), f.y);
}
vec4 seam_sample_relief_color(vec2 uv, vec2 uv_dx, vec2 uv_dy) {
    vec2 wrapped = vec2(fract(uv.x), clamp(uv.y, 0.0, 1.0));
    vec4 mipped = texture(relief_color, wrapped);
    vec2 size = vec2(textureSize(relief_color, 0));
    float width = max(size.x, 1.0);
    float footprint = max(length(uv_dx * size), length(uv_dy * size));
    float span = max(footprint, 1.0) * 1.5 / width;
    float along = min(wrapped.x, 1.0 - wrapped.x);
    float at_seam = 1.0 - smoothstep(span * 0.35, max(span, 0.000001), along);
    if (at_seam <= 0.0) return mipped;
    return mix(mipped, seam_lod0_relief_color(wrapped), at_seam);
}
vec4 seam_lod0_relief_height(vec2 uv) {
    vec2 size = vec2(textureSize(relief_height, 0));
    vec2 p = vec2(fract(uv.x), clamp(uv.y, 0.0, 1.0)) * size - 0.5;
    vec2 f = fract(p);
    vec2 i = floor(p);
    float x0 = mod(i.x, size.x);
    float x1 = mod(i.x + 1.0, size.x);
    float y0 = clamp(i.y, 0.0, size.y - 1.0);
    float y1 = clamp(i.y + 1.0, 0.0, size.y - 1.0);
    vec2 texel = 1.0 / size;
    vec4 a = textureLod(relief_height, (vec2(x0, y0) + 0.5) * texel, 0.0);
    vec4 b = textureLod(relief_height, (vec2(x1, y0) + 0.5) * texel, 0.0);
    vec4 c = textureLod(relief_height, (vec2(x0, y1) + 0.5) * texel, 0.0);
    vec4 d = textureLod(relief_height, (vec2(x1, y1) + 0.5) * texel, 0.0);
    return mix(mix(a, b, f.x), mix(c, d, f.x), f.y);
}
float sample_relief_grad(vec2 uv, vec2 grad_x, vec2 grad_y, float at_seam) {
    vec2 wrapped = vec2(fract(uv.x), clamp(uv.y, 0.0, 1.0));
    float mipped;
    if (compat_renderer > 0.5) {
        vec2 ht_size = vec2(textureSize(relief_height, 0));
        float h_lod = clamp(log2(max(max(length(grad_x * ht_size), length(grad_y * ht_size)), 1.0)), 0.0, 5.0);
        mipped = textureLod(relief_height, wrapped, h_lod).r;
    } else {
        mipped = textureGrad(relief_height, wrapped, grad_x, grad_y).r;
    }
    if (at_seam <= 0.0) return mipped;
    return mix(mipped, seam_lod0_relief_height(wrapped).r, at_seam);
}
// The baked light, read through a B-spline close in: at the closest zoom one of its texels is nine
// pixels wide, and a bilinear read of it shows the grid.
// Returns the light and how many of its texels a pixel spans. Keep the signature spelt exactly as it
// is: the packed Compatibility build swaps the whole function for a constant (PackedMapShader).
vec2 relief_light_at(vec2 uv, vec2 footprint) {
    vec2 size = vec2(textureSize(relief_light, 0));
    float span = length(footprint * size);
    float plain = texture(relief_light, uv).r;
    if (span > 0.45 || quality_tier > 0.5) return vec2(plain, span);
    vec2 p = uv * size - 0.5;
    vec2 f = fract(p);
    p -= f;
    vec2 w0 = (1.0 - f) * (1.0 - f) * (1.0 - f) / 6.0;
    vec2 w1 = (4.0 - 6.0 * f * f + 3.0 * f * f * f) / 6.0;
    vec2 w2 = (1.0 + 3.0 * f + 3.0 * f * f - 3.0 * f * f * f) / 6.0;
    vec2 w3 = f * f * f / 6.0;
    vec2 g0 = w0 + w1;
    vec2 g1 = w2 + w3;
    vec2 h0 = (p - 0.5 + w1 / g0) / size;
    vec2 h1 = (p + 1.5 + w3 / g1) / size;

    float s00 = textureLod(relief_light, vec2(h0.x, h0.y), 0.0).r;
    float s10 = textureLod(relief_light, vec2(h1.x, h0.y), 0.0).r;
    float s01 = textureLod(relief_light, vec2(h0.x, h1.y), 0.0).r;
    float s11 = textureLod(relief_light, vec2(h1.x, h1.y), 0.0).r;
    float spline = (s00 * g0.x + s10 * g1.x) * g0.y + (s01 * g0.x + s11 * g1.x) * g1.y;
    // A B-spline blurs; taking part of the difference back keeps the ridges crisp.
    return vec2(spline + (plain - spline) * 0.35, span);
}
// The relief's broad forms: the same light read from a smaller level. Every level was lit at its own
// scale (GroundLightLevels), so a smaller one is the relief map of a smaller scale: whole ranges with
// a lit and a shaded flank, where the level a pixel reads by itself draws single ridges. Two levels
// down, so the forms are four pixels and wider, and never finer than a light 2048 texels wide
// (twenty kilometres), which is as fine as a range gets. Keep the signature spelt exactly as it is:
// a build without the light swaps the body for a constant (PackedMapShader).
float relief_body_at(vec2 uv, vec2 footprint) {
    vec2 size = vec2(textureSize(relief_light, 0));
    float finest = log2(max(size.x / 2048.0, 1.0));
    return textureLod(relief_light, uv, max(log2(max(length(footprint * size), 0.0001)) + 2.0, finest)).r * 1.6;
}
// Spurs and gullies finer than the data: ridged noise, lit from the north-west like everything else.
float spur_height(vec2 p) {
    float sum = 0.0;
    float amp = 0.5;
    for (int k = 0; k < 3; k++) {
        float n = 1.0 - abs(value_noise(p) * 2.0 - 1.0);
        sum += n * n * amp;
        p = mat2(vec2(0.80, 0.60), vec2(-0.60, 0.80)) * p * 2.13 + vec2(17.3, 9.1);
        amp *= 0.5;
    }
    return sum;
}
void vertex() {
    float paper_fade = smoothstep(0.92, 0.25, paper_mix);
    float disp_scale = relief_displacement * paper_fade;
    float ocean_scale = relief_ocean_depth * paper_fade;
    if ((disp_scale > 0.0001 || ocean_scale > 0.0001) && terrain_ready > 0.5 && relief_height_ready > 0.5) {
        vec2 uv = vec2(fract(UV.x), clamp(UV.y, 0.0, 1.0));
        // Smooth pole fade prevents SphereMesh pole vertex pinching while preserving mid-latitude ranges.
        float pole_fade = flat_projection > 0.5 ? 1.0 : smoothstep(0.495, 0.435, abs(uv.y - 0.5));
        // Fine LOD on DesktopHigh preserves crisp Alpine/Caucasus/Andean crests while coastlines anchor smoothly at 0.
        float sample_lod = quality_tier < 0.5 ? 0.5 : 1.0;
        float h = textureLod(relief_height, uv, sample_lod).r;
        float h_land = max(0.0, h - 0.015) / 0.985;
        float land_lift = pow(h_land, 0.85) * disp_scale;
        float ocean_dip = 0.0;
        if (ocean_scale > 0.0001 && ocean_depth_ready > 0.5) {
            float is_sea = 1.0 - smoothstep(0.005, 0.025, h);
            float sea_floor = textureLod(ocean_depth, uv, 1.5).r;
            float abyss = smoothstep(0.62, 0.05, sea_floor);
            ocean_dip = -abyss * is_sea * ocean_scale;
        }
        float proj_scale = mix(1.0, 1.95, flat_projection);
        float offset = (land_lift + ocean_dip) * pole_fade * proj_scale;
        vec3 up_dir = flat_projection > 0.5 ? vec3(0.0, 0.0, 1.0) : normalize(NORMAL);
        VERTEX += up_dir * offset;

        // Analytical vertex normal perturbation for unmistakable grazing 3D mountain light.
        // With the light baked the mesh keeps its own normal: two lights on one slope burn it.
        if (quality_tier < 1.5 && pole_fade > 0.01 && !(ground_ready > 0.5 && realistic_look > 0.5)) {
            vec2 step_uv = quality_tier < 0.5 ? vec2(1.0 / 1536.0, 1.0 / 768.0) : vec2(1.0 / 1024.0, 1.0 / 512.0);
            float norm_lod = quality_tier < 0.5 ? 1.0 : 1.5;
            float h_e = textureLod(relief_height, vec2(fract(uv.x + step_uv.x), uv.y), norm_lod).r;
            float h_w = textureLod(relief_height, vec2(fract(uv.x - step_uv.x), uv.y), norm_lod).r;
            float h_n = textureLod(relief_height, vec2(uv.x, clamp(uv.y - step_uv.y, 0.0, 1.0)), norm_lod).r;
            float h_s = textureLod(relief_height, vec2(uv.x, clamp(uv.y + step_uv.y, 0.0, 1.0)), norm_lod).r;
            float grad_scale = disp_scale * pole_fade * proj_scale * 24.0;
            vec3 t_east;
            vec3 t_south;
            if (flat_projection > 0.5) {
                t_east = vec3(1.0, 0.0, 0.0);
                t_south = vec3(0.0, -1.0, 0.0);
            } else {
                vec3 raw_east = cross(vec3(0.0, 1.0, 0.0), up_dir);
                float east_len = length(raw_east);
                t_east = east_len > 0.001 ? (raw_east / east_len) : vec3(1.0, 0.0, 0.0);
                t_south = -normalize(cross(up_dir, t_east));
            }
            NORMAL = normalize(up_dir + t_east * ((h_w - h_e) * grad_scale) + t_south * ((h_n - h_s) * grad_scale));
        }
    }
}
// The compact atlas stores exact texels in 32x32 tiles. RG in the header gives
// the one-based tile ordinal. Empty tiles need no river samples.
const int RIVER_TILE_SIDE = 32;

ivec2 river_fetch_cell(ivec2 at, ivec2 size) {
    return ivec2((at.x % size.x + size.x) % size.x, clamp(at.y, 0, size.y - 1));
}

ivec2 river_atlas_origin(ivec2 tile, ivec2 source_size, ivec2 storage_size) {
    int source_columns = (source_size.x + RIVER_TILE_SIDE - 1) / RIVER_TILE_SIDE;
    int index = tile.y * source_columns + tile.x;
    ivec2 header_at = ivec2(index % storage_size.x, index / storage_size.x);
    ivec2 encoded = ivec2(texelFetch(river_centre_map, header_at, 0).rg * 255.0 + 0.5);
    int ordinal = encoded.x + 256 * encoded.y - 1;
    if (ordinal < 0) return ivec2(-1);
    int atlas_columns = storage_size.x / RIVER_TILE_SIDE;
    return ivec2((ordinal % atlas_columns) * RIVER_TILE_SIDE,
        river_atlas_header_rows + (ordinal / atlas_columns) * RIVER_TILE_SIDE);
}

// A cell-wide shoulder can fill an entire small country at regional scale.
// The field has already subtracted its blur offset. The short 2x2 stencil
// and the distant printed line need their full weight to stay continuous.
float atlas_border_weight(float span, float pixels, float field_mix, bool rebuilt) {
    float regional = smoothstep(0.26, 0.65, span) * (1.0 - smoothstep(1.48, 2.0, span));
    // JFA spans two cells per sample. Keep the centre weight steadier
    // across the two raster phases while the 4x4 vote still narrows fully.
    float extent = max(border_pixels, 1.0);
    float shoulder = smoothstep(0.12 * extent, extent, pixels);
    float trim = mix(0.06 + 0.82 * shoulder, 0.25 + 0.42 * shoulder, field_mix);
    return 1.0 - regional * (rebuilt ? 1.0 : field_mix) * trim;
}

void fragment() {
    float excavation = crossover_excavations_active * texture(crossover_excavations, UV).r;
    // How far this point is from the nearest frontier or shore, in cells (FrontierField). Read
    // once, here, outside every branch that depends on the pixel: the far stroke, the atlas's far
    // band and its surf all use this one sample. Keep the call spelt exactly as it is: it is the
    // one form the packed Compatibility build knows how to cut (PackedMapShader).
    float frontier_cells_all = frontier_cap;
    if (frontier_ready > 0.5) frontier_cells_all = texture(frontier_field, UV).r * frontier_cap;
    vec2 uv_dx = dFdx(UV) * pixel_share;
    vec2 uv_dy = dFdy(UV) * pixel_share;
    vec2 uv_fwidth = abs(uv_dx) + abs(uv_dy);
    // One wander, and every boundary on the map reads through it.
    //
    // Reconstructing a boundary from the four ids around a point puts it within half a texel
    // of the truth, which is exact enough at any zoom where a texel is smaller than a pixel.
    // Close up it is not: a texel of a 5760-wide world covers ten screen pixels, half a texel
    // is five, and five pixels of error laid along a grid is a staircase. No amount of
    // sharpening helps, because there is nothing left in the raster to sharpen - the
    // information simply is not there.
    //
    // So the boundary is moved off the grid instead. The point of sampling is pushed around
    // by rather less than a texel, which is inside the error the reconstruction already has,
    // and the staircase becomes a coastline. It is the same thing the ground does where two
    // terrains meet, and the same thing a Paradox map does with a baked noise layer.
    //
    // Shared, and that is the whole reason it lives here rather than in three places:
    // country, region and province all read through this one offset, so they wander together
    // and continue to agree. Warped separately, a country border and the province border
    // that runs along it would sit a texel apart and the map would look torn.
    //
    // Faded out as the camera pulls back: once a texel is smaller than a pixel the wander
    // would only be a way of making small islands flicker.
    vec2 id_size = vec2(textureSize(province_ids, 0));
    float id_span = max(length(uv_fwidth * id_size), 0.0001);
    // How wide a screen pixel is, measured in coverage. A coverage field crosses from one
    // to zero over about a texel, so a pixel that spans `id_span` texels spans about that
    // much coverage - and that is the width every soft edge on this map wants to be.
    //
    // It cannot be had from `fwidth` of the coverage itself once the lookup below is warped:
    // fwidth would then be measuring how fast the noise wiggles, which is fast, and every
    // border on the map would come out several pixels wide and washed out instead of one
    // pixel wide and crisp. The camera says how big a pixel is; the noise does not get a
    // vote.
    float id_aa = max(id_span, 0.0001);
    // Four hashes apiece and two octaves each, so this pair is the most expensive thing on
    // the map that is not a texture fetch - and it is wanted three times over: by the
    // political boundary, by the ground, and by the shore. It is a pair of numbers between
    // minus a half and a half, in no units at all, so each of the three can scale it into
    // its own texels and they all end up wandering the same way. Computed three times it
    // cost forty hashes a pixel; computed once it costs sixteen.
    bool fast_mobile = mobile_fast_shader > 0.5;
    bool fast_mid_far = fast_mobile && (id_span > 0.45 || paper_mix > 0.35 || province_detail < 0.25);
    vec2 map_drift = vec2(0.0);
    bool need_ground_drift = false;
    vec2 map_uv = UV;
    if (map_smoothing > 0.5) {
        if (!(fast_mobile && id_span > 0.75)) {
            // At 2.6 cells to a pixel the wander below has faded to nothing.
            bool need_map_wander = id_span < 2.6;
            bool need_terrain_drift = terrain_ready > 0.5 && !(atlas_look > 0.5 && paper_mix > 0.999 && terrain_mode < 0.5);
            if (need_map_wander) {
                map_drift = vec2(grain(UV * id_size * 0.9), grain(UV * id_size * 0.9 + 71.3));
                map_uv = UV + map_drift * id_wander_texels * (1.0 - smoothstep(0.8, 2.6, id_span)) / id_size;
            }
            need_ground_drift = need_terrain_drift && !need_map_wander;
        }
    }

    // Far away the authored raster is right: a screen pixel covers many map texels and what
    // the eye wants is the average, mipmapped and anisotropic. Close up the raster is exactly
    // wrong - one texel covers many pixels, so nearest sampling shows the grid it was stored
    // on. So close up the colour is rebuilt from the country id map instead, and the boundary
    // between two countries is recovered as a straight edge at whatever angle it really runs,
    // antialiased over one screen pixel. The raster is not being filtered; it is not being
    // asked.
    vec4 political_smooth = seam_sample_political_map(UV);
    // The plate is repainted from the live owners whenever a border moves, on a worker, and
    // for the moment that takes it still shows the old owner. The provinces it has not caught
    // up with are painted here in the colour it is about to give them - over the plate sample
    // alone, before it is mixed with anything, so the saturation, the land shade and every
    // line below treat moved land exactly as they treat the rest. Once the plate arrives the
    // table is empty and this does nothing.
    float province = map_id(province_ids, map_uv);
    if (owners_moved > 0.5 && province > 0.5) {
        vec4 plate_patch = plate_catch_up(province);
        political_smooth.rgb = mix(political_smooth.rgb, plate_patch.rgb, plate_patch.a);
    }
    // Smoothed boundaries only where a texel is bigger than a pixel - further out the raster
    // is averaged by its mipmaps and has no staircase to show - and only for a player who
    // has the map smoothed at all. On Mobile, step down to fast 2x2 bilinear once texels
    // shrink below ~0.55px (while keeping full 4x4 reconstruction up close for razor-sharp coasts).
    // On a computer too, once a texel is less than a pixel: the sixteen-cell vote changed nothing that could be
    // seen there and was 4 ms of an RTX 3060's frame, with the two below 8 of 19 (1 December 2026).
    bool smooth_edges = map_smoothing > 0.5 && id_span < (quality_tier > 1.5 ? 1.25 : (quality_tier > 0.5 ? 1.85 : 1.15));
    // On a half-resolution map the 2x2 vote cuts the stroke off half a cell
    // from the border. Keep the 4x4 vote for country ink and selection up to
    // the mobile wander cutoff. Uniform blocks already skipped this work.
    bool half_res_borders = id_coarse > 1.5 && quality_tier < 1.5 && id_span <= 0.75;
    bool rebuild_nations = smooth_edges && (!fast_mid_far || half_res_borders);
    float near_nation = 0.0;
    float other_nation = 0.0;
    float nation_reach = 1.5;
    float nation_cover = 1.0;
    bool deep_ocean_fast = frontier_ready > 0.5 && frontier_cells_all > 3.5 && political_smooth.a < 0.001 && province < 0.5;
    vec2 id_here = id_block(floor(map_uv * id_size - vec2(0.5)), id_size);
    bool one_province = id_here.y > 1.5;
    // One country as drawn is one country still where neither this province nor any province of
    // that nation moved (MapIdBlocks.MarkMoved + province_to_nation_lut moved bit).
    bool one_nation = false;
    if (id_here.y > 0.5 && !one_province) {
        if (owners_moved < 0.5) {
            one_nation = true;
        } else {
            vec4 nlut = nation_lut_entry(province);
            if (nlut.b < 0.5) {
                float base_nat = floor(nlut.r * 255.0 + 0.5) + floor(nlut.g * 255.0 + 0.5) * 256.0;
                one_nation = base_nat > 0.5
                    ? texture(province_owner_ids, province_lut_uv(base_nat)).a < 0.5
                    : (province < 0.5);
            }
        }
    }
    if (one_province || one_nation) {
        // What the rebuild would have answered, without its sixteen reads.
        near_nation = nation_of(province);
        other_nation = near_nation;
        nation_reach = smooth_edges ? 1.5 : 0.5;
    } else if (fast_mobile && id_span > 1.35 && detail_mix < 0.15) {
        near_nation = nation_of(province);
        other_nation = near_nation;
        nation_reach = 0.5;
    } else if (!deep_ocean_fast) {
        nation_cover = nation_coverage(map_uv, rebuild_nations, near_nation, other_nation, nation_reach);
    }
    float nation_aa = id_aa;
    float nation_share = smoothstep(0.5 - nation_aa, 0.5 + nation_aa, nation_cover);

    // One screen pixel, measured in texels. Wanted for deciding when a line is finer than
    // the screen can carry.
    float pixel_texels = id_span;

    // A real edge, one pixel wide.
    //
    // This used to fade the fill over most of a texel - nine screen pixels close in - and let
    // a stroke on top carry the boundary. The reason was sound at the time: a hard threshold
    // laid on a reconstruction that is only accurate to a texel shows the texel pattern, and
    // a soft fade at least hid it. What it actually produced was a grey halo round every
    // coast and every border, which is how the whole map came to look slightly out of focus.
    //
    // The wander is what makes the compromise unnecessary. The boundary is no longer on the
    // grid, so there is no grid left to show, and the edge can be exactly as sharp as the
    // screen allows.
    // Smoothed, the colour is rebuilt across the reconstructed boundary. Unsmoothed, it is
    // simply the nearest texel's country - which is what nearest sampling means, and what
    // puts the texel grid back on the screen for anybody who wants it there.
    vec4 political_crisp = map_smoothing > 0.5
        ? mix(nation_paint(other_nation), nation_paint(near_nation), nation_share)
        : nation_paint(near_nation);
    vec4 political = mix(political_smooth, political_crisp, detail_mix);
    political.rgb = mix(vec3(dot(political.rgb, vec3(0.2126, 0.7152, 0.0722))), political.rgb, political_saturation);
    if (atlas_look > 0.5) {
        // The paper map is a printed atlas, a little quieter than a poster. Applied as a second
        // step over the first so the classic line above stays as it was: both keep luminance, so
        // the two compose to exactly the target saturation.
        float paper_saturation = mix(political_saturation, look_saturation_far, paper_mix);
        political.rgb = mix(vec3(dot(political.rgb, vec3(0.2126, 0.7152, 0.0722))), political.rgb,
            paper_saturation / max(political_saturation, 0.001));
        // Land no state holds is the paper itself, as in a printed atlas - not the classic slate
        // grey, which from far away sat so close to the chart sea in value and hue that unclaimed
        // land melted into the water. Shared out by the same coverage the country colours use,
        // so its edge against a country is as smooth as theirs. (65535 is MapBorders.Unowned.)
        float unowned_share = abs(near_nation - 65535.0) < 0.5 ? mix(1.0, nation_share, step(0.5, map_smoothing))
            : (abs(other_nation - 65535.0) < 0.5 ? (1.0 - nation_share) * step(0.5, map_smoothing) : 0.0);
        political.rgb = mix(political.rgb, look_unowned, unowned_share);
        // Open land keeps the neutral paper hue. Leave headroom for sunlit
        // slopes instead of clipping the entire interior to white at orbit.
        if (terrain_mode < 0.5 && resource_mode < 0.5 && map_mode < 0.5)
            political.rgb *= 1.0 - 0.27 * unowned_share;
    }
    // Pull faded map inks back toward their palette only at the global end of the globe.
    // Keep analytical map colours, flat projection, unowned land and water out of this grade.
    float orbital_ink = 0.0;
    if (orbital_political_ink > 0.001 && terrain_mode < 0.5 && map_mode < 0.5 && resource_mode < 0.5 &&
        political.a > 0.001 && near_nation > 0.5 && near_nation < 65534.5) {
        orbital_ink = orbital_political_ink;
        float value = dot(political.rgb, vec3(0.2126, 0.7152, 0.0722));
        political.rgb = clamp(mix(vec3(value), political.rgb, 1.0 + (0.12 + 0.16 * realistic_look) * orbital_ink)
            * (1.0 - (0.035 + 0.075 * realistic_look) * orbital_ink), vec3(0.0), vec3(1.0));
    }
    vec3 water = vec3(0.0);
    float littoral = 0.0;
    float sea_polar = 0.0;
    vec2 sea_polar_at = vec2(0.0);
    float wave_fade = political.a < 0.999 ? clamp(1.0 - id_span, 0.0, 1.0) : 0.0;
    // The swell fades with the authored world's cells, whatever raster this machine carries.
    float swell_fade = political.a < 0.999 ? clamp(1.0 - id_span * id_coarse, 0.0, 1.0) : 0.0;
    vec2 wave_at = vec2(0.0);
    vec3 wave_fx = vec3(0.0);
    vec2 warp = vec2(0.0);
    if (political.a < 0.999) {
        float rim = pow(1.0 - max(dot(normalize(NORMAL), normalize(VIEW)), 0.0), 2.0);
        float sea_floor = 0.0;
        // The waves are written in texels of the sea floor. A phone loads none, and its stand-in is four
        // texels wide: the pattern became one wave the size of the planet, and the whole sea flashed.
        vec2 sea_size = ocean_depth_ready > 0.5 ? vec2(textureSize(ocean_depth, 0)) : id_size * id_coarse;
        sea_polar = polar_blend(UV);
        if (sea_polar > 0.001) {
            sea_polar_at = polar_plane(UV, sea_size.x / 6.2831853);
        }
        if (ocean_depth_ready > 0.5) {
            sea_floor = seam_sample_ocean_depth(UV, uv_dx, uv_dy).r;
            float sea_wander = grain(UV * sea_size * 0.85 + 17.0);
            if (sea_polar > 0.001) {
                sea_wander = mix(sea_wander, grain(sea_polar_at * 0.85 + 17.0), sea_polar);
            }
            sea_floor = clamp(sea_floor + sea_wander * 0.014, 0.0, 1.0);
        }
        float slope_rise = smoothstep(0.52, 0.89, sea_floor);
        float shelf = smoothstep(0.84, 0.988, sea_floor);
        littoral = smoothstep(0.972, 0.999, sea_floor);
        vec3 abyss_color = ocean_color * 0.76;
        vec3 sea = mix(abyss_color, ocean_color * 1.24, slope_rise);
        sea = mix(sea, ocean_shelf_color, shelf * 0.82);
        sea = mix(sea, ocean_shelf_color * 1.22 + vec3(0.015, 0.045, 0.055), littoral * 0.55);
        if (atlas_look > 0.5) {
            vec3 atlas_sea = mix(look_sea_deep, look_sea_mid, slope_rise);
            atlas_sea = mix(atlas_sea, look_sea_shelf, shelf * 0.82);
            atlas_sea = mix(atlas_sea, look_sea_coast, littoral * 0.55);
            if (realistic_look > 0.5) {
                float water_col_depth = pow(clamp(1.0 - sea_floor, 0.0, 1.0), 0.68) * 4.4;
                vec3 beer_transmittance = exp(-vec3(0.72, 0.24, 0.11) * water_col_depth);
                vec3 shoal_floor = vec3(0.038, 0.121, 0.139) * beer_transmittance;
                vec3 abyss_scatter = mix(vec3(0.008, 0.026, 0.050), vec3(0.022, 0.064, 0.113), slope_rise);
                vec3 physical_sea = abyss_scatter + shoal_floor * (0.10 + 0.56 * shelf + 0.28 * littoral);
                atlas_sea = mix(atlas_sea, physical_sea, (1.0 - paper_mix) * 0.86);
            }
            float step_width = max(id_span * 0.02, 0.001);
            float step_slope = smoothstep(0.80 - step_width, 0.80 + step_width, sea_floor);
            float step_shelf = smoothstep(0.968 - step_width, 0.968 + step_width, sea_floor);
            vec3 chart = look_sea_chart * (0.72 + 0.14 * (step_slope + step_shelf));
            // Even at orbit the realistic globe keeps a shallow coastal shelf.
            float shelf_visibility = terrain_mode < 0.5 && resource_mode < 0.5 && map_mode < 0.5
                ? 0.62 * realistic_look * orbital_political_ink : 0.0;
            sea = mix(atlas_sea, chart, paper_mix * (1.0 - shelf_visibility));
        }
        vec2 sea_texels = vec2(fract(UV.x) * sea_size.x, clamp(UV.y, 0.0, 1.0) * sea_size.y);
        wave_at = sea_texels;
        wave_fx = vec3(seam_frequency(0.0105, sea_size.x), seam_frequency(-0.0180, sea_size.x),
                            seam_frequency(0.0072, sea_size.x));
        float waves = 0.0;
        float crest = 0.0;
        if (quality_tier < 1.5 && swell_fade > 0.001) {
            float warp_x = seam_frequency(0.002, sea_size.x);
            warp = vec2(sin(TIME * 0.05 + sea_texels.y * 0.002), cos(TIME * 0.04 + sea_texels.x * warp_x));
            wave_at = sea_texels + warp * 26.0;
            waves = sea_wave_field(wave_at, wave_fx);
            if (sea_polar > 0.001) {
                vec2 wave_polar_at = sea_polar_at + warp * 26.0;
                waves = mix(waves, sea_wave_field(wave_polar_at, vec3(0.0105, -0.0180, 0.0072)), sea_polar);
            }
            crest = sea_crest_field(wave_at);
            if (sea_polar > 0.001) {
                vec2 wave_polar_at = sea_polar_at + warp * 26.0;
                crest = mix(crest, sea_crest_field(wave_polar_at), sea_polar);
            }
        } else if (swell_fade > 0.001) {
            waves = 0.5 * sin(dot(sea_texels, vec2(wave_fx.x, 0.0062)) + TIME * 0.55);
        }
        water = sea * (0.74 + rim * 0.26);
        float ocean_motion_gate = 1.0 - paper_mix * step(0.5, atlas_look);
        water *= 1.0 + waves * mix(0.085, 0.145, realistic_look) * swell_fade * ocean_motion_gate;
        float glint = quality_tier < 1.5 ? pow(clamp(crest * 0.5 + 0.5, 0.0, 1.0), 6.0) * ocean_motion_gate : 0.0;
        water += mix(vec3(0.58, 0.75, 0.84), look_foam, step(0.5, atlas_look)) * glint * mix(0.18, 0.065, realistic_look) * swell_fade;
        if (realistic_look > 0.5 && PROJECTION_MATRIX[3][3] < 0.5 && paper_mix < 0.999) {
            vec3 n_view = normalize(NORMAL);
            vec3 v_dir = normalize(VIEW);
            float ndotv = clamp(dot(n_view, v_dir), 0.0, 1.0);
            float schlick_fresnel = 0.02 + 0.98 * pow(1.0 - ndotv, 5.0);
            vec3 sky_reflect = vec3(0.14, 0.28, 0.48) * schlick_fresnel * 0.20;
            water += sky_reflect * (1.0 - paper_mix);
        }
        // Alpha is bounded. An ever larger footprint used to tint the open ocean
        // as a reef on the globe, even at alpha zero. Leave classic unchanged.
        float shore_band = max(id_span * 0.55, 0.022);
        if (atlas_look > 0.5) shore_band = min(shore_band, 0.13);
        float shore_edge = smoothstep(shore_band, 0.0, abs(political.a - 0.5));
        float reef_halo = (1.0 - smoothstep(0.0, shore_band * 3.8, abs(political.a - 0.5))) * (1.0 - political.a);
        vec3 reef_color = ocean_shelf_color * 1.38 + vec3(0.03, 0.09, 0.11);
        vec3 surf_color = vec3(0.84, 0.91, 0.95);
        float surf_edge = shore_edge;
        if (atlas_look > 0.5) {
            reef_color = look_sea_coast;
            surf_color = look_foam;
            surf_edge *= 1.0 - step(0.5, frontier_ready);
        }
        water = mix(water, reef_color, reef_halo * 0.42);
        water += surf_color * surf_edge * 0.50 * wave_fade;
        water = mix(water, water * 0.58, shore_edge * 0.38 * (1.0 - political.a));
        if (atlas_look > 0.5) {
            float sea_side = 1.0 - political.a;
            // A continental wash printed beneath the surf. Two low-resolution
            // alpha footprints of the existing plate follow islands, bays and
            // modded coastlines even on phones with no bathymetric texture.
            // Never use the country colours as depth or as a water tint.
            vec2 chart_uv = vec2(fract(UV.x), clamp(UV.y, 0.0, 1.0));
            float chart_lod = max(1.0, log2(float(textureSize(political_map, 0).x) / 1024.0));
            float outer_bank = textureLod(political_map, chart_uv, chart_lod + 2.65).a;
            float inner_bank = textureLod(political_map, chart_uv, chart_lod).a;
            // The broad bank and the narrow shallows use the same two plate
            // samples at every zoom. Keep headlands crisp in small bays.
            float wash = smoothstep(0.005, 0.53, outer_bank);
            float shoal = smoothstep(0.02, 0.65, inner_bank);
            float chart_weight = (1.0 - 0.19 * paper_mix) * sea_side;
            vec3 ink_sea = water * vec3(0.64, 0.82, 0.96);
            ink_sea = mix(ink_sea, look_sea_shelf * vec3(0.47, 0.82, 1.12), wash * 0.43);
            ink_sea = mix(ink_sea, look_sea_coast * vec3(0.68, 0.95, 1.08), shoal * 0.37);
            // A soft keyline along the inner bank. Steep gradients in the
            // foreshortened portion of a globe should fade rather than crawl.
            float bank_line = 1.0 - smoothstep(0.02, 0.09, abs(inner_bank - 0.245));
            ink_sea += look_sea_coast * (bank_line * 0.050 * (1.0 - smoothstep(1.0, 4.0, id_span)));
            water = mix(water, ink_sea, chart_weight * (1.0 - 0.23 * ocean_depth_ready));
            float coast_drop = smoothstep(shore_band * 2.2, 0.0, abs(political.a - 0.5)) * sea_side;
            water = mix(water, look_coast_ink * 1.15, coast_drop * 0.24 * (1.0 - paper_mix * 0.5));
            float foam_fade = clamp(1.0 - id_span, 0.0, 1.0);
            if (frontier_ready > 0.5 && foam_fade > 0.0 && quality_tier < 1.5) {
                float shore_cells = frontier_cells_all;
                // The shore line, a thin calm stroke measured in screen pixels (23 November 2026,
                // round 2). It was a band 0.6 cells wide, 0.9 cells off the coast, breathing in
                // and out: a cell is many pixels at the tactical zoom, so the Korean coasts wore
                // a wide white band. Now about a pixel and a half of foam, two pixels off the
                // shore, still, and at a little over half the foam's strength.
                float shore_offset = min(0.9, 2.0 * id_aa);
                float shore_pixels = abs(shore_cells - shore_offset) / max(id_aa, 0.0001);
                float foam_line = 1.0 - smoothstep(0.45, 1.20, shore_pixels);
                float foam = foam_line * foam_fade * sea_side;
                water = mix(water, look_foam, foam * look_foam_strength * 0.52);
                if (look_waterline > 0.001) {
                    float line_width = 0.25 + id_aa;
                    float waterlines = (1.0 - smoothstep(0.0, line_width, abs(shore_cells - 2.0))) * 0.6
                        + (1.0 - smoothstep(0.0, line_width, abs(shore_cells - 3.5))) * 0.4
                        + (1.0 - smoothstep(0.0, line_width, abs(shore_cells - 5.0))) * 0.25;
                    waterlines *= look_waterline * foam_fade * (1.0 - paper_mix) * sea_side;
                    water = mix(water, look_foam, waterlines);
                }
            }
            if (PROJECTION_MATRIX[3][3] < 0.5) {
                float sheen = pow(max(dot(reflect(-VIEW, NORMAL), normalize(vec3(-0.45, 0.55, 0.70))), 0.0), 6.0)
                    * (1.0 - 0.72 * realistic_look);
                water *= 1.0 + sheen * look_sea_sheen * (1.0 - paper_mix) * sea_side;
            }
        }
    }
    vec2 texel = 1.0 / vec2(textureSize(province_ids, 0));
    vec2 destruction_uv = (vec2(mod(province, 256.0), floor(province / 256.0)) + 0.5) / 256.0;
    vec4 center_front = (province > 0.5) ? texture(front_membership, destruction_uv) : vec4(0.0);
    if (center_front.a > 0.5) { discard; }
    vec4 live_control = (political.a > 0.001 && province > 0.5) ? control_color(province) : vec4(0.0);
    float political_light = clamp(max(max(political.r, political.g), political.b) * 1.25, 0.58, 0.94);

    // Who owns this ground now is already in `political`: close up through nation_at, which
    // reads the moved owners, and from far away through the plate, which is repainted from
    // them. Owner remains the ground; keylined controller ribbons mean occupation,
    // never annexation. One shared style for flat map and globe.
    float treaty = step(0.95, live_control.a);
    float occupied = occupation_mask(live_control);
    float leased = lease_mask(live_control);
    political.rgb = mix(political.rgb, live_control.rgb * political_light, treaty);
    political.rgb = occupation_ribbons(political.rgb, live_control.rgb, UV,
        province_detail, occupied);
    political.rgb = lease_weave(political.rgb, live_control.rgb, UV, leased);
    // The map modes colour the country that owns this ground now (near_nation reads the moved
    // owners), not the one the raster was painted with.
    vec4 strategic = (map_mode > 0.5 && political.a > 0.001) ? map_mode_color(near_nation) : vec4(0.0);
    political.rgb = mix(political.rgb, strategic.rgb * mix(0.84, 1.02, political_light),
        map_mode * strategic.a);
    vec2 resource_uv = (vec2(mod(province, 256.0), floor(province / 256.0)) + 0.5) / 256.0;
    vec4 resource = (resource_mode > 0.5 && political.a > 0.001 && province > 0.5) ? texture(resource_colors, resource_uv) : vec4(0.0);
    political.rgb = mix(political.rgb, resource.rgb, resource_mode * resource.a);
    vec3 base = mix(water, political.rgb, political.a);
    float snow_surface_mask = 0.0;
    bool ground_look = ground_ready > 0.5 && realistic_look > 0.5 && terrain_mode < 0.5;
    float ground_lit = 1.0;
    float ground_body = 0.0;
    float ground_open = 0.4;
    // Keep a separate copy of the measured slope light, before any tile grain or spurs.
    // The packed phone material has no height image. Data overlays and control stripes
    // keep their original colours, including on the highest ground.
    float mountain_view = 0.0;
    float mountain_light = 1.0;
    float mountain_height = 0.0;
    if (atlas_look > 0.5 && !fast_mobile && quality_tier < 1.5 && relief_height_ready > 0.5
            && terrain_mode < 0.5 && map_mode < 0.5 && resource_mode < 0.5 && political.a > 0.001) {
        mountain_view = smoothstep(0.05, 0.88, province_detail) * (1.0 - paper_mix)
            * clamp(relief_shading / 0.55, 0.0, 1.0) * (1.0 - max(treaty, max(occupied, leased)));
    }
    if (ground_look) {
        vec2 light_here = relief_light_at(UV, uv_fwidth);
        float light_span = light_here.y;
        ground_lit = light_here.x * 1.6;
        if (mountain_view > 0.001) {
            mountain_light = ground_lit;
            mountain_height = textureLod(relief_height, vec2(fract(UV.x), clamp(UV.y, 0.001, 0.999)), 0.0).r;
        }
        // From far away a range is a few pixels wide and the paint is at its thickest: there the forms weigh most.
        if (relief_body > 0.001 && political.a > 0.001)
            ground_body = (relief_body_at(UV, uv_fwidth) - 1.0) * relief_body * mix(1.35, 1.0, province_detail);
        if (quality_tier < 0.5 && light_span < 0.6 && political.a > 0.001) {
            // Only where the land is rough already, and only as fine as the camera can see.
            float rough = smoothstep(0.05, 0.30, abs(ground_lit - 1.0));
            if (rough > 0.001) {
                vec2 spur_at = UV * vec2(2.0, 1.0) * 5400.0;
                vec2 lean_by = vec2(-0.22, -0.22);
                float spur = spur_height(spur_at + lean_by) - spur_height(spur_at - lean_by);
                ground_lit += spur * rough * 0.55 * (1.0 - smoothstep(0.18, 0.6, light_span)) * ground_lit;
            }
        }
        // The sea in its own deep palette: pale shelf, quick fall to a dark quiet blue.
        if (political.a < 0.999) {
            float sea_at = ocean_depth_ready > 0.5 ? seam_sample_ocean_depth(UV, uv_dx, uv_dy).r : 0.5;
            vec3 ground_sea = mix(vec3(0.0085, 0.030, 0.052), vec3(0.018, 0.062, 0.090), smoothstep(0.30, 0.80, sea_at));
            ground_sea = mix(ground_sea, vec3(0.028, 0.092, 0.118), smoothstep(0.78, 0.975, sea_at));
            ground_sea = mix(ground_sea, vec3(0.052, 0.138, 0.152), smoothstep(0.965, 0.999, sea_at) * 0.75);
            water = mix(water, ground_sea, 0.82 * (1.0 - paper_mix));
        }
        water *= mix(1.0, ground_lit, 1.0 - paper_mix * 0.4);
        base = mix(water, political.rgb, political.a);
    }
    if (terrain_ready > 0.5) {
        vec2 terrain_size = vec2(textureSize(terrain_surface, 0));
        // Too far out for the boundaries to wander: then only the ground does, and the sea has none.
        if (need_ground_drift && political.a > 0.001) {
            map_drift = vec2(grain(UV * id_size * 0.9), grain(UV * id_size * 0.9 + 71.3));
        }
        vec2 terrain_lookup = UV + map_drift * terrain_warp_texels / terrain_size;
        vec2 rdx = uv_dx;
        vec2 rdy = uv_dy;

        // All paper: the ground is the sheet, and the tile rebuild (sixteen samples), the two
        // tiles and their detail are not asked at all. Ocean pixels (political.a <= 0.001, ~70% of
        // the globe) skip the entire 16-fetch terrain_surface + terrain_tiles block as well.
        bool paper_only = atlas_look > 0.5 && paper_mix > 0.999 && terrain_mode < 0.5;
        vec3 ground = look_paper;
        vec3 relief_tint = look_paper;
        vec2 micro_slope = vec2(0.0);
        vec2 terrain_uv = UV * vec2(terrain_repeat, terrain_repeat * 0.5);
        vec2 tdx = uv_dx * vec2(terrain_repeat, terrain_repeat * 0.5);
        vec2 tdy = uv_dy * vec2(terrain_repeat, terrain_repeat * 0.5);
        float slot_span = max(length(uv_fwidth * terrain_size), 0.0001);
        float terrain_polar = polar_blend(UV);
        vec2 terrain_polar_uv = vec2(0.0);
        vec2 pdx = vec2(0.0), pdy = vec2(0.0);
        if (terrain_polar > 0.001) {
            terrain_polar_uv = polar_plane(UV, terrain_repeat / 6.2831853);
            if (compat_renderer < 0.5) {
                pdx = dFdx(terrain_polar_uv);
                pdy = dFdy(terrain_polar_uv);
            }
        }
        if (ground_look && political.a > 0.001) {
            ground = seam_sample_relief_color(UV, uv_dx, uv_dy).rgb;
            // Close in the painted tiles give their grain and nothing else: how far the tile is from
            // its own average. Their colour stays out, so a slot border is not a seam any more.
            if (province_detail > 0.001 && quality_tier < 1.5) {
                float grain_slot = slot_at(terrain_surface, floor(vec2(fract(UV.x), clamp(UV.y, 0.0, 1.0)) * terrain_size), terrain_size);
                vec3 tile = compat_renderer < 0.5
                    ? textureGrad(terrain_tiles, vec3(terrain_uv * 2.3, grain_slot), tdx * 2.3, tdy * 2.3).rgb
                    : texture(terrain_tiles, vec3(terrain_uv * 2.3, grain_slot)).rgb;
                vec3 tile_mean = textureLod(terrain_tiles, vec3(terrain_uv, grain_slot), 7.0).rgb;
                float grain_ratio = dot(tile, vec3(0.2126, 0.7152, 0.0722)) / max(dot(tile_mean, vec3(0.2126, 0.7152, 0.0722)), 0.02);
                ground *= mix(1.0, clamp(grain_ratio, 0.6, 1.5), min(terrain_detail * 1.35, 0.6) * province_detail * (1.0 - terrain_polar));
            }
        } else if (!paper_only && political.a > 0.001) {
            float near_slot = 0.0;
            if (fast_mid_far) {
                vec2 slot_cell = vec2(fract(UV.x), clamp(UV.y, 0.0, 1.0)) * terrain_size;
                // On the unbaked political map, keep one tile read per pixel.
                bool soften_tiles = ground_ready < 0.5 && map_smoothing > 0.5 && max(terrain_mode, max(map_mode, resource_mode)) < 0.5;
                if (soften_tiles && id_span < 0.75) {
                    // Reuse the border drift, capped at 3/8 of a terrain cell.
                    float sway = clamp(terrain_warp_texels, 0.0, 0.75) * (1.0 - smoothstep(0.45, 0.75, id_span));
                    slot_cell += map_drift * sway;
                    slot_cell.y = clamp(slot_cell.y, 0.0, terrain_size.y - 1.0);
                }
                near_slot = slot_at(terrain_surface, floor(slot_cell), terrain_size);
                ground = texture(terrain_tiles, vec3(terrain_uv, near_slot)).rgb;
                if (soften_tiles && id_span < 1.05) {
                    // Soften the bright end of the tile range (ice, sand) in linear light.
                    // One scale keeps the hue. Fade at both zoom limits to avoid a new seam.
                    float mid_scale = smoothstep(0.45, 0.48, id_span) * (1.0 - smoothstep(0.65, 1.05, id_span));
                    float excess_light = max(dot(ground, vec3(0.2126, 0.7152, 0.0722)) - 0.20, 0.0);
                    ground /= 1.0 + 2.2 * mid_scale * excess_light;
                }
            } else {
            float other_slot;
            float slot_cover = terrain_coverage(terrain_surface, terrain_lookup, smooth_edges && quality_tier < 0.5, near_slot, other_slot);
            float slot_band = max(terrain_blend_texels * 0.30, slot_span);
            float slot_share = smoothstep(0.5 - slot_band, 0.5 + slot_band, slot_cover);

            bool blend_slots = map_smoothing > 0.5 && abs(near_slot - other_slot) >= 0.5 && slot_share > 0.002 && slot_share < 0.998;
            if (blend_slots && compat_renderer < 0.5)
                ground = mix(textureGrad(terrain_tiles, vec3(terrain_uv, other_slot), tdx, tdy).rgb,
                             textureGrad(terrain_tiles, vec3(terrain_uv, near_slot), tdx, tdy).rgb, slot_share);
            else if (blend_slots)
                ground = mix(texture(terrain_tiles, vec3(terrain_uv, other_slot)).rgb,
                             texture(terrain_tiles, vec3(terrain_uv, near_slot)).rgb, slot_share);
            else if (map_smoothing > 0.5 && abs(near_slot - other_slot) >= 0.5 && slot_share <= 0.002)
                ground = (compat_renderer < 0.5)
                    ? textureGrad(terrain_tiles, vec3(terrain_uv, other_slot), tdx, tdy).rgb
                    : texture(terrain_tiles, vec3(terrain_uv, other_slot)).rgb;
            else
                ground = texture(terrain_tiles, vec3(terrain_uv, near_slot)).rgb;
            if (terrain_polar > 0.001) {
                vec3 polar_ground;
                if (blend_slots && compat_renderer < 0.5)
                    polar_ground = mix(textureGrad(terrain_tiles, vec3(terrain_polar_uv, other_slot), pdx, pdy).rgb,
                                       textureGrad(terrain_tiles, vec3(terrain_polar_uv, near_slot), pdx, pdy).rgb, slot_share);
                else if (blend_slots)
                    polar_ground = mix(texture(terrain_tiles, vec3(terrain_polar_uv, other_slot)).rgb,
                                       texture(terrain_tiles, vec3(terrain_polar_uv, near_slot)).rgb, slot_share);
                else {
                    float polar_slot = (map_smoothing > 0.5 && slot_share <= 0.002) ? other_slot : near_slot;
                    polar_ground = (compat_renderer < 0.5)
                        ? textureGrad(terrain_tiles, vec3(terrain_polar_uv, polar_slot), pdx, pdy).rgb
                        : texture(terrain_tiles, vec3(terrain_polar_uv, polar_slot)).rgb;
                }
                ground = mix(ground, polar_ground, terrain_polar);
            }
            }
            // Close-up micro-grain detail: DesktopHigh only (quality_tier < 0.5).
            // Painterly softened scale under political ink so flatlands stay silky; full tactile crispness in bare terrain modes.
            if (quality_tier < 0.5 && terrain_detail > 0.001 && province_detail > 0.001 && flat_projection < 0.5) {
                vec2 fine_uv = mix(terrain_uv, terrain_polar_uv, step(0.5, terrain_polar));
                vec2 fdx = mix(tdx, pdx, step(0.5, terrain_polar)), fdy = mix(tdy, pdy, step(0.5, terrain_polar));
                float is_bare_terrain = step(0.5, terrain_mode);
                vec3 fine = compat_renderer < 0.5
                    ? textureGrad(terrain_tiles, vec3(fine_uv * 2.4, near_slot), fdx * 2.8, fdy * 2.8).rgb
                    : texture(terrain_tiles, vec3(fine_uv * 2.4, near_slot)).rgb;
                vec3 tile_mean = textureLod(terrain_tiles, vec3(fine_uv, near_slot), 7.0).rgb;
                float grain_shift = dot(fine - tile_mean, vec3(0.2126, 0.7152, 0.0722));
                ground *= 1.0 + terrain_detail * province_detail * grain_shift * mix(1.05, 1.95, is_bare_terrain);
                if (realistic_look > 0.5 && compat_renderer < 0.5) {
                    float mip_footprint = max(length(fdx), length(fdy)) * 28.0;
                    float micro_fade = (1.0 - smoothstep(0.30, 1.25, mip_footprint)) * (1.0 - paper_mix);
                    vec2 luma_grad = vec2(dFdx(grain_shift), dFdy(grain_shift)) / max(id_span * 0.35, 0.015);
                    micro_slope = clamp(luma_grad * mix(0.085, 0.22, is_bare_terrain), vec2(-0.12), vec2(0.12)) * micro_fade;
                }
            }
            if (relief_color_opacity > 0.001 || terrain_mode > 1.5) {
                relief_tint = seam_sample_relief_color(UV, uv_dx, uv_dy).rgb;
                ground = mix(ground, relief_tint, relief_color_opacity);
            }
            if (realistic_look > 0.5) {
                ground *= mix(vec3(1.0), vec3(0.95, 1.01, 1.04), (1.0 - paper_mix) * 0.48);
            }
        }
        if (atlas_look > 0.5 && !ground_look) {
            ground = mix(ground, look_paper, paper_mix * (1.0 - step(0.5, terrain_mode)));
        }
        vec3 land_normal_map = vec3(0.5, 0.5, 1.0);
        if (ground_look && political.a > 0.001) {
            float ground_lum = dot(ground, vec3(0.2126, 0.7152, 0.0722));
            // A country is a tint over its ground, deeper towards its frontier, so relief and politics
            // are read together. The player's fill setting thickens it; a map mode's colour is data
            // and covers nearly all of it.
            float ground_span = min(frontier_cap * 0.90, frontier_offset + max(look_far_band_pixels * 2.3 * id_aa, mix(6.2, 1.8, province_detail)));
            // Along a coast the sea already says where the country ends, so the band stays thin there.
            float ground_coast = 1.0 - smoothstep(0.45, 0.96, textureLod(political_map, UV, 2.0).a);
            float ground_band = pow(max(1.0 - smoothstep(frontier_offset * 0.45, ground_span, frontier_cells_all), 0.0), 1.22)
                * frontier_ready * (1.0 - 0.8 * ground_coast);
            // The country leads and its ground is read through it: at half strength the world looked washed out
            // (the owner, 1 December 2026: the map must be rich, not pale).
            float open_cover = mix(mix(0.66, 0.46, province_detail), 0.70, paper_mix);
            float ground_cover = mix(open_cover, mix(mix(0.84, 0.72, province_detail), 0.86, paper_mix), ground_band);
            ground_cover = mix(0.90, ground_cover, political_fill_translucency);
            float ground_snow = smoothstep(0.40, 0.60, ground_lum);
            ground_cover *= 1.0 - mix(0.5, 0.75, province_detail) * ground_snow * (1.0 - 0.44 * orbital_ink);
            ground_cover = mix(ground_cover, 0.94, max(map_mode * strategic.a, resource_mode * resource.a));
            float ground_rel = clamp(ground_lum / 0.150, 0.45, 1.75);
            ground_open = smoothstep(0.42, 1.24, ground_rel);
            // The country's hue at the ground's own value, so a pale state does not glow nor a dark one sink.
            float state_lum = max(dot(political.rgb, vec3(0.2126, 0.7152, 0.0722)), 0.004);
            vec3 state_hue = max(mix(vec3(state_lum), political.rgb, 1.08), vec3(0.0)) * mix(1.0, 0.170 / state_lum, 0.40);
            vec3 ground_tint = min(state_hue, vec3(0.56)) * (0.49 + 0.51 * ground_rel) * 0.98;
            vec3 ground_land = mix(ground, ground_tint, ground_cover);
            // Warm where the sun lands, cool in the valleys; never black, never burnt.
            float lit = 1.0 + ((ground_lit - 1.0) * mix(mix(1.65, 1.25, province_detail), 0.58, paper_mix) + ground_body * (1.0 - 0.4 * paper_mix)) * clamp(relief_shading / 0.55, 0.0, 2.4);
            // Shade eases towards 0.38 and never reaches it: a country lying on a dark flank keeps its tint.
            lit = 1.0 - 0.62 * tanh(max(1.0 - lit, 0.0) / 0.62) + max(lit - 1.0, 0.0);
            float lean = clamp((lit - 1.0) * 2.5, -1.0, 1.0);
            ground_land *= lit * mix(vec3(1.0), lean > 0.0 ? vec3(1.06, 1.0, 0.90) : vec3(0.84, 0.95, 1.16), abs(lean));
            snow_surface_mask = ground_snow * 0.5;
            base = mix(water, ground_land, political.a);
        } else if (political.a > 0.001) {
            float ground_lum = dot(ground, vec3(0.2126, 0.7152, 0.0722));
            float ground_light = clamp(ground_lum * 1.18 + 0.60, 0.84, 1.06);
            ground_light = mix(ground_light, clamp(ground_light, 0.93, 1.02), flat_projection);
            float colour_cover = mix(political_opacity, min(0.93, political_opacity + 0.17), flat_projection);
            if (atlas_look > 0.5) {
                float near_light = clamp(ground_lum * 1.18 + 0.60, 1.0 - look_ground_show_near, 1.0 + look_ground_show_near * 0.5);
                ground_light = mix(ground_light, near_light, province_detail * (1.0 - paper_mix));
                ground_light = mix(ground_light, 1.0, paper_mix);
                colour_cover = mix(colour_cover, look_cover_far, paper_mix);
            }
            colour_cover = mix(colour_cover, 1.0, 0.20 * orbital_ink);
            vec3 colored_ground = mix(ground, political.rgb * ground_light, colour_cover);
            vec3 land_surface = terrain_mode > 1.5 ? relief_tint : (terrain_mode > 0.5 ? ground : colored_ground);
            base = mix(water, land_surface, political.a);
            float elev = 0.5;
            float ridge_convexity = 0.0;
            vec2 raw_slope = vec2(0.0);
            if (relief_height_ready > 0.5 && political.a > 0.001 && (relief_shading > 0.001 || realistic_look > 0.5)) {
                vec2 ht_size = vec2(textureSize(relief_height, 0));
                vec2 ht = 1.0 / ht_size;
                float relief_cos = max(cos((0.5 - clamp(UV.y, 0.0, 1.0)) * 3.1415927), 0.035);
                float ew_step = ht.x * mix(1.0 / relief_cos, 1.0, flat_projection);
                float h_footprint = max(length(rdx * ht_size), length(rdy * ht_size));
                float h_span = max(h_footprint, 1.0) * 1.5 * ht.x + ew_step * 1.1;
                float h_along = min(fract(UV.x), 1.0 - fract(UV.x));
                float at_h_seam = 1.0 - smoothstep(h_span * 0.35, max(h_span, 0.000001), h_along);
                float west = sample_relief_grad(vec2(UV.x - ew_step, clamp(UV.y, ht.y, 1.0 - ht.y)), rdx, rdy, at_h_seam);
                float east = sample_relief_grad(vec2(UV.x + ew_step, clamp(UV.y, ht.y, 1.0 - ht.y)), rdx, rdy, at_h_seam);
                float north = sample_relief_grad(vec2(UV.x, clamp(UV.y - ht.y, 0.0, 1.0)), rdx, rdy, at_h_seam);
                float south = sample_relief_grad(vec2(UV.x, clamp(UV.y + ht.y, 0.0, 1.0)), rdx, rdy, at_h_seam);
                elev = (west + east + north + south) * 0.25;
                vec2 macro_slope = vec2(0.0);
                if (quality_tier < 1.5) {
                    float macro_elev = textureLod(relief_height, vec2(fract(UV.x), clamp(UV.y, 0.0, 1.0)), 2.2).r;
                    if (quality_tier < 0.5) {
                        float macro_e = textureLod(relief_height, vec2(fract(UV.x + ew_step * 4.0), clamp(UV.y, ht.y, 1.0 - ht.y)), 2.2).r;
                        float macro_s = textureLod(relief_height, vec2(fract(UV.x), clamp(UV.y + ht.y * 4.0, 0.0, 1.0)), 2.2).r;
                        macro_slope = vec2(macro_elev - macro_e, macro_s - macro_elev) * 0.65;
                    }
                    ridge_convexity = clamp((elev - macro_elev) * 5.2, -1.0, 1.0);
                }
                raw_slope = vec2(west - east, south - north) * 0.78 + macro_slope * 0.55;
            }
            vec2 slope = clamp(raw_slope * relief_strength * mix(8.5, 10.6, realistic_look) + micro_slope, vec2(-0.94), vec2(0.94));
            float slope_mag = length(slope);
            float snow_cover = 0.0;
            if (realistic_look > 0.5 && paper_mix < 0.999) {
                float abs_lat = abs(0.5 - clamp(UV.y, 0.0, 1.0)) * 2.0;
                float snow_noise = quality_tier < 1.5 ? (atlas_noise(UV, 320.0, flat_projection) - 0.5) * 0.09 : 0.0;
                float snow_threshold = clamp(0.76 - pow(abs_lat, 1.65) * 0.44 + snow_noise, 0.25, 0.78);
                float cliff_shed = 1.0 - smoothstep(0.62, 0.90, slope_mag);
                snow_cover = smoothstep(snow_threshold - 0.06, snow_threshold + 0.08, elev) * cliff_shed * (1.0 - paper_mix) * political.a;
                snow_surface_mask = snow_cover;
                ground = mix(ground, vec3(0.92, 0.945, 0.98), snow_cover * 0.85);
            }
            if (political_fill_translucency > 0.001 && map_mode < 0.5 && resource_mode < 0.5) {
                float interior_span = min(frontier_cap * 0.90, frontier_offset + max(look_far_band_pixels * 2.3 * id_aa, 6.2));
                float coastal_soft = 1.0 - smoothstep(0.45, 0.96, textureLod(political_map, UV, 2.0).a);
                float border_band = pow(max(1.0 - smoothstep(frontier_offset * 0.45, interior_span, frontier_cells_all), 0.0), 1.22)
                    * frontier_ready * (1.0 - 0.35 * coastal_soft);
                float near_open = mix(0.47, 0.52, flat_projection);
                float mid_open = mix(0.55, 0.60, flat_projection);
                float open_terrain_cover = mix(mix(mid_open, near_open, province_detail), 0.85, border_band);
                float open_paper_cover = mix(0.64 + 0.22 * orbital_ink * realistic_look, 0.90, border_band);
                float target_open_cover = atlas_look > 0.5
                    ? mix(open_terrain_cover, open_paper_cover, paper_mix)
                    : open_terrain_cover;
                colour_cover = mix(colour_cover, target_open_cover, political_fill_translucency);
                colour_cover = mix(colour_cover, 1.0, 0.20 * orbital_ink);
                vec3 crisp_nation = mix(vec3(dot(political.rgb, vec3(0.2126, 0.7152, 0.0722))), political.rgb,
                    mix(1.0, 1.18, political_fill_translucency * (1.0 - paper_mix)));
                colored_ground = mix(ground, clamp(crisp_nation, vec3(0.0), vec3(1.0)) * ground_light, colour_cover);
                land_surface = terrain_mode > 1.5 ? relief_tint : (terrain_mode > 0.5 ? ground : colored_ground);
                base = mix(water, land_surface, political.a);
            } else if (snow_cover > 0.001) {
                colored_ground = mix(ground, political.rgb * ground_light, colour_cover);
                land_surface = terrain_mode > 1.5 ? relief_tint : (terrain_mode > 0.5 ? ground : colored_ground);
                base = mix(water, land_surface, political.a);
            }
            vec3 relief_normal = normalize(vec3(slope * political.a, 1.0));
            float normal_scale = mix(0.62, mix(0.92, 0.28, paper_mix), realistic_look);
            land_normal_map = normalize(vec3(slope * political.a * normal_scale, 1.0)) * 0.5 + 0.5;
            vec3 atlas_light = normalize(vec3(-0.62, 0.62, 0.46));
            float flat_lit = atlas_light.z;
            float lit = dot(relief_normal, atlas_light);
            float valley_ao = clamp(1.0 - slope_mag * 0.20 * (1.0 - smoothstep(0.42, 0.80, elev)) + ridge_convexity * 0.13, 0.68, 1.08);
            float hillshade = clamp((1.0 + (lit - flat_lit) * mix(1.50, 1.76, realistic_look)) * valley_ao, 0.46, 1.50);
            if (mountain_view > 0.001 && elev > 0.05) {
                // The four samples used for the normal average away narrow ridgelines.
                // Keep the summit or valley at the centre, with a soft transition at low elevations.
                float centre = textureLod(relief_height, UV, 0.0).r;
                mountain_height = mix(elev, centre, 0.85 * smoothstep(0.05, 0.13, elev));
            }
            mountain_light = 1.0 + (hillshade - 1.0) * 0.52;
            float alpine_ridge = smoothstep(0.30, 0.78, elev) * smoothstep(0.08, 0.44, slope_mag) * clamp(lit - flat_lit + 0.20, 0.0, 1.0);
            if (atlas_look > 0.5) {
                vec3 shaded = base * hillshade;
                vec3 relief_tint_colour = hillshade < 1.0 ? look_shade : look_lamp;
                vec3 relief_lean = relief_tint_colour / max(dot(relief_tint_colour, vec3(0.2126, 0.7152, 0.0722)), 0.0001) - 1.0;
                shaded = max(shaded + relief_lean * dot(shaded, vec3(0.2126, 0.7152, 0.0722)) * abs(hillshade - 1.0) * look_relief_tint, vec3(0.0));
                if (realistic_look > 0.5 && paper_mix < 0.999) {
                    float shadow_weight = clamp(flat_lit - lit, 0.0, 0.58) + clamp(-ridge_convexity, 0.0, 0.6) * 0.24;
                    vec3 cool_valley = vec3(0.25, 0.43, 0.74) * (0.5 + 0.5 * relief_normal.z) * shadow_weight * 0.125;
                    vec3 warm_ridge = vec3(1.00, 0.92, 0.80) * alpine_ridge * (0.085 + 0.065 * clamp(ridge_convexity, 0.0, 1.0));
                    shaded = shaded * (1.0 - shadow_weight * 0.06) + (cool_valley + warm_ridge + vec3(0.95, 0.96, 0.99) * snow_cover * 0.07) * (1.0 - paper_mix);
                }
                float relief_weight = clamp(relief_shading * mix(1.0, 1.24, realistic_look * (1.0 - paper_mix)), 0.0, 1.0);
                base = mix(base, shaded + look_lamp * 0.112 * alpine_ridge,
                    political.a * relief_weight * (terrain_mode > 1.5 ? 1.0 : 0.88) * mix(1.0, look_relief_far, paper_mix));
            } else {
                base = mix(base, base * hillshade + vec3(0.09, 0.095, 0.105) * alpine_ridge,
                    political.a * relief_shading * (terrain_mode > 1.5 ? 1.0 : 0.88));
            }
        }
        // The small height image sets broad belts. The much finer baked hillshade
        // separates sunlit faces from shaded cirques inside each height cell.
        // Keep the owner's paint strongest where the frontier ink will go down.
        if (mountain_view > 0.001 && mountain_height > 0.09) {
            // Work in the same light as the underlying relief. Do not light a
            // second procedural surface over the measured mountain range.
            float face = clamp((mountain_light - 1.0) * 2.85, -1.0, 1.0);
            float latitude = abs(UV.y - 0.5) * 2.0;
            float snow_line = mix(0.56, 0.24, smoothstep(0.12, 0.76, latitude));
            float rock = smoothstep(0.09, 0.30, mountain_height);
            float snow = smoothstep(snow_line - 0.068, snow_line + 0.085, mountain_height + face * 0.048);
            float interior = mix(1.0, smoothstep(0.5, 3.5, frontier_cells_all), frontier_ready);
            float wash = mountain_view * political.a * mix(0.50, 1.0, interior)
                * mix(0.40, 1.0, political_fill_translucency);
            vec3 stone = mix(vec3(0.043, 0.065, 0.097), vec3(0.52, 0.45, 0.31), 0.38 + face * 0.38);
            vec3 ice = mix(vec3(0.125, 0.192, 0.285), vec3(0.87, 0.87, 0.82), 0.52 + face * 0.44);
            base = mix(base, stone, rock * wash * (0.17 + 0.21 * abs(face)));
            base = mix(base, ice, snow * wash * (0.37 + face * 0.065));
            snow_surface_mask = max(snow_surface_mask, snow * wash * 0.28);
        }
        if (realistic_look > 0.5 && quality_tier < 1.5 && paper_mix < 0.999 && political.a < 0.999 && swell_fade > 0.001) {
            vec2 wave_p = mix(wave_at, sea_polar_at + warp * 26.0, sea_polar);
            vec2 w_grad1 = vec2(cos(wave_p.x * wave_fx.x + wave_p.y * 0.0145 + TIME * 0.22) * wave_fx.x,
                                cos(wave_p.x * wave_fx.x + wave_p.y * 0.0145 + TIME * 0.22) * 0.0145);
            vec2 sea_slope = w_grad1 * 3.8;
            if (quality_tier < 0.5) {
                vec2 w_grad2 = vec2(cos(wave_p.x * wave_fx.y + wave_p.y * 0.0210 - TIME * 0.17) * wave_fx.y,
                                    cos(wave_p.x * wave_fx.y + wave_p.y * 0.0210 - TIME * 0.17) * 0.0210);
                sea_slope += w_grad2 * 2.4;
            }
            sea_slope *= swell_fade * (1.0 - paper_mix);
            vec3 sea_normal_map = normalize(vec3(sea_slope, 1.0)) * 0.5 + 0.5;
            land_normal_map = mix(sea_normal_map, land_normal_map, political.a);
        }
        NORMAL_MAP = land_normal_map;
        NORMAL_MAP_DEPTH = 1.0;
    }
    // The season on the ground, by the calendar and the latitude alone, as the simulation works
    // it out: snow where winter takes the roads, mud while it thaws, and below, the rivers out of
    // their banks and the lakes under ice. A paper map and a map mode's colours have no weather.
    float season_latitude = abs(0.5 - UV.y) * 180.0;
    float season_drawn = (1.0 - paper_mix) * (1.0 - max(map_mode, resource_mode));
    vec4 season_here = (UV.y < 0.5 ? vec4(world_season.xz, world_frost.xz) : vec4(world_season.yw, world_frost.yw)) * season_drawn;
    float flood_here = season_here.y * clamp((season_latitude - 15.0) / 35.0, 0.0, 1.0);
    float ice_here = season_here.w * clamp((season_latitude - 35.0) / 25.0, 0.0, 1.0);
    if (political.a > 0.001 && season_here.x + season_here.z > 0.001) {
        float season_roads = clamp((season_latitude - 23.0) / 42.0, 0.0, 1.0);
        float snow_depth = season_here.x * season_roads;
        float snow_lying = 0.0;
        if (snow_depth > 0.2) {
            float ragged = quality_tier < 1.5 ? (atlas_noise(UV, 320.0, flat_projection) - 0.5) * 0.16 : 0.0;
            snow_lying = smoothstep(0.36, 0.56, snow_depth + ragged) * political.a;
            // Winter lies where the ground is open: the fields and the steppe whiten, the forest stands dark out of it
            // and keeps the country's colour, and the slopes turn it to the light. The pattern is the ground's own, so it
            // holds at every height; a pattern of its own was fog from afar and lichen close in (1 December 2026).
            float held = clamp(ground_open + (snow_depth - 0.72) * 0.5, 0.0, 1.0);
            vec3 snow_tone = mix(vec3(0.82, 0.89, 1.0), min(political.rgb * 1.22, vec3(1.0)), 0.58) * clamp(ground_lit, 0.74, 1.22);
            base = mix(base, snow_tone, snow_lying * mix(0.02, mix(0.25, 0.34, province_detail), held) * (ground_look ? 1.0 : 0.5));
            snow_surface_mask = max(snow_surface_mask, snow_lying * held * 0.4);
        }
        base *= mix(vec3(1.0), vec3(0.80, 0.73, 0.62), season_here.z * season_roads * (1.0 - snow_lying) * 0.45 * political.a);
    }
    // Distance fields describe the drawn shore, never the simulation's river strength.
    // hydrology_map is compact R8: pure ocean pixels (~70% of globe) skip hydrology_map & river_centre_map fetches.
    vec2 hydro_size = vec2(textureSize(hydrology_map, 0));
    float hydro_px = max(max(length(uv_dx * hydro_size), length(uv_dy * hydro_size)), 0.0001);
    ivec2 river_storage_size = max(textureSize(river_centre_map, 0), ivec2(1));
    bool river_packed = river_atlas_header_rows > 0;
    ivec2 river_map_size = river_packed ? ivec2(river_source_size) : river_storage_size;
    vec2 river_size_f = vec2(river_map_size);
    float river_texel_px = max(max(length(uv_dx * river_size_f), length(uv_dy * river_size_f)), 0.0001);
    vec2 water_uv = vec2(UV.x * 2.0, UV.y) * water_repeat;
    vec2 water_uv_scale = vec2(2.0, 1.0) * water_repeat;
    float water_ripple_fade = 1.0 - smoothstep(0.12, 0.45, max(length(uv_dx * water_uv_scale), length(uv_dy * water_uv_scale)));
    vec3 inland_water = vec3(0.0);
    float lake_water = 0.0;
    float river_water = 0.0;
    float inland_coverage = 0.0;
    if (political.a > 0.001) {
        float lake_sdf_r = texture(hydrology_map, vec2(fract(UV.x), clamp(UV.y, 0.0, 1.0))).r;
        float lake_distance = (lake_sdf_r * 255.0 - 128.0) / 16.0;
        float lake_edge = max(hydro_px * 0.65, 0.08);
        float river_centre = 1.0e4;
        float river_importance = 0.0;
        vec2 river_uv_pos = vec2(fract(UV.x), clamp(UV.y, 0.0, 1.0)) * vec2(river_map_size);
        vec2 river_point = river_uv_pos - 0.5;
        ivec2 river_cell = ivec2(floor(river_point));
        // Through each of the four nearest course points runs the river, at the heading stored with
        // it: the distance to that line, signed and averaged, is the distance to the river. Averaging
        // the points instead pulled the line off course and broke it at every bend.
        float river_across_sum = 0.0;
        float river_weight = 0.0;
        float river_importance_sum = 0.0;
        vec2 river_fraction = fract(river_point);
        vec2 river_first_course = vec2(0.0);
        vec2 river_first_dir = vec2(1.0, 0.0);
        bool river_has_course = false;
        bool river_coherent = true;
        bool same_tile = false;
        ivec2 shared_origin = ivec2(-1);
        if (river_packed) {
            ivec2 tile = river_fetch_cell(river_cell, river_map_size) / RIVER_TILE_SIDE;
            same_tile = all(equal(tile, river_fetch_cell(river_cell + ivec2(1), river_map_size) / RIVER_TILE_SIDE));
            if (same_tile) shared_origin = river_atlas_origin(tile, river_map_size, river_storage_size);
        }
        if (!(fast_mobile && river_texel_px > 1.65) && (!same_tile || shared_origin.x >= 0)) {
            if (fast_mobile && river_texel_px > 0.85) {
                ivec2 at = ivec2(round(river_point));
                ivec2 fetch = river_fetch_cell(at, river_map_size);
                bool ok = true;
                if (river_packed) {
                    ivec2 tile = fetch / RIVER_TILE_SIDE;
                    ivec2 origin = same_tile ? shared_origin : river_atlas_origin(tile, river_map_size, river_storage_size);
                    if (origin.x < 0) ok = false;
                    else fetch = origin + fetch - tile * RIVER_TILE_SIDE;
                }
                if (ok) {
                    vec4 entry = texelFetch(river_centre_map, fetch, 0);
                    if (entry.b > 0.0) {
                        vec2 course = vec2(at) + (entry.rg * 255.0 - 128.0) / 16.0;
                        float river_heading = entry.a * PI;
                        vec2 river_dir = vec2(cos(river_heading), sin(river_heading));
                        vec2 river_away = river_point - course;
                        river_centre = abs(river_dir.x * river_away.y - river_dir.y * river_away.x);
                        river_importance = entry.b;
                    }
                }
            } else
            for (int ry = 0; ry < 2; ry++) {
                for (int rx = 0; rx < 2; rx++) {
                    ivec2 at = river_cell + ivec2(rx, ry);
                    ivec2 fetch = river_fetch_cell(at, river_map_size);
                    if (river_packed) {
                        ivec2 tile = fetch / RIVER_TILE_SIDE;
                        ivec2 origin = same_tile ? shared_origin : river_atlas_origin(tile, river_map_size, river_storage_size);
                        if (origin.x < 0) continue;
                        fetch = origin + fetch - tile * RIVER_TILE_SIDE;
                    }
                    vec4 entry = texelFetch(river_centre_map, fetch, 0);
                    if (entry.b <= 0.0) continue;
                    vec2 course = vec2(at) + (entry.rg * 255.0 - 128.0) / 16.0;
                    float river_heading = entry.a * PI;
                    vec2 river_dir = vec2(cos(river_heading), sin(river_heading));
                    if (!river_has_course) { river_first_course = course; river_first_dir = river_dir; river_has_course = true; }
                    else {
                        float river_turn = dot(river_dir, river_first_dir);
                        if (length(course - river_first_course) > 2.4 || abs(river_turn) < 0.45) river_coherent = false;
                        if (river_turn < 0.0) river_dir = -river_dir;
                    }
                    vec2 river_away = river_point - course;
                    float weight = (rx == 0 ? 1.0 - river_fraction.x : river_fraction.x) *
                        (ry == 0 ? 1.0 - river_fraction.y : river_fraction.y);
                    river_across_sum += (river_dir.x * river_away.y - river_dir.y * river_away.x) * weight;
                    river_importance_sum += entry.b * weight;
                    river_weight += weight;
                    float reach = length(river_away - river_dir * clamp(dot(river_away, river_dir), -0.7, 0.7));
                    if (reach < river_centre) { river_centre = reach; river_importance = entry.b; }
                }
            }
        }
        if (river_coherent && river_weight > 0.0001) {
            river_centre = abs(river_across_sum / river_weight);
            river_importance = river_importance_sum / river_weight;
        }
        vec2 river_line = vec2(river_centre, river_importance);
        float river_size = smoothstep(0.55, 0.98, river_importance);
        // Beyond the scale of a river cell, a fixed stroke paints broken
        // strips of ice over whole countries. Thin the ink before drawing
        // the bank. Leave the local crossing, flood and classic style intact.
        float river_overview = atlas_look * smoothstep(0.90, 2.65, river_texel_px);
        float river_half = max(mix(0.25, 1.0, river_size) * river_real_half,
            mix(river_thread_px, river_great_px, river_size) * river_texel_px * (1.0 - 0.64 * river_overview)) * (1.0 + 0.7 * flood_here);
        float river_distance = river_line.g > 0.0 ? river_centre - river_half : 1.0e4;
        // Small rivers belong to the close view: from far away a thousand threads are only a mesh.
        float river_need = mix(0.04, 0.50, smoothstep(0.10, 0.95, river_texel_px));
        float river_shown = smoothstep(river_need - 0.07, river_need + 0.05, river_importance);
        river_shown *= 1.0 - river_overview * mix(0.72, 0.32, river_size);
        float river_edge = max(river_texel_px * 0.75, 0.005);
        lake_water = 1.0 - smoothstep(-lake_edge, lake_edge, lake_distance);
        float lake_overview = atlas_look * smoothstep(0.90, 2.65, hydro_px);
        lake_water *= 1.0 - lake_overview * (0.32 - 0.18 * lake_water);
        river_water = (1.0 - smoothstep(-river_edge, river_edge, river_distance)) * river_shown;
        float prominent_river = smoothstep(0.78, 0.88, river_line.g);
        inland_coverage = max(lake_water, river_water);
        float lake_depth = smoothstep(0.0, water_depth_reach, -lake_distance);
        float lake_bank = (1.0 - smoothstep(0.0, water_shore_width + lake_edge, abs(lake_distance))) * lake_water;
        vec2 water_motion = vec2(TIME * water_animation_speed, 0.0);
        float water_detail = max(detail_mix, province_detail) * water_texture_strength;
        inland_water = mix(vec3(0.028, 0.145, 0.185), vec3(0.014, 0.080, 0.125), lake_depth);
        vec3 river_color = mix(vec3(0.045, 0.190, 0.330), vec3(0.065, 0.260, 0.430), prominent_river);
        float river_current = (1.0 - smoothstep(0.0, river_half * 0.45 + river_edge, river_centre)) * prominent_river;
        river_color = mix(river_color, vec3(0.200, 0.470, 0.620), river_current * 0.55);
        if (ground_look) river_color = mix(vec3(0.040, 0.125, 0.165), vec3(0.030, 0.105, 0.150), prominent_river);
        inland_water = mix(inland_water, vec3(0.62, 0.70, 0.76), ice_here * (0.75 - 0.45 * lake_overview));
        river_color = mix(river_color, vec3(0.58, 0.66, 0.72), ice_here * (0.60 - 0.28 * river_overview));
        // The meadows beside a river in flood: water as far again on each bank, thinning out.
        float river_spill = river_line.g > 0.0 ? flood_here * river_shown * (1.0 - river_water) * (1.0 - lake_water) *
            (1.0 - smoothstep(river_half, river_half * 3.0 + river_edge * 2.0, river_centre)) : 0.0;
        base = mix(base, river_color, river_spill * 0.42);
        float river_bank = (1.0 - smoothstep(0.0, river_edge * 2.5, abs(river_distance))) * (1.0 - river_water);
        if (inland_coverage > 0.001 && water_detail > 0.001) {
            if (lake_water > 0.001) {
                vec3 lake_tile = texture(lake_surface, water_uv + water_motion * 0.30).rgb;
                float lake_grain = clamp(dot(lake_tile, vec3(0.2126, 0.7152, 0.0722)) * 12.0 - 0.55, -0.5, 0.7);
                inland_water *= 1.0 + lake_grain * water_detail;
                float ripple = sin(water_uv.x * 9.0 + water_uv.y * 11.0 +
                    sin(water_uv.y * 2.7) * 1.7 - TIME * water_animation_speed * 24.0);
                inland_water *= 1.0 + ripple * water_ripple_strength * water_detail * water_ripple_fade;
            }
            if (river_water > 0.001) {
                vec3 river_tile = texture(river_surface, water_uv + water_motion).rgb;
                float river_grain = clamp(dot(river_tile, vec3(0.2126, 0.7152, 0.0722)) * 12.0 - 0.55, -0.5, 0.7);
                river_color *= 1.0 + river_grain * water_detail;
            }
        }
        base = mix(base, inland_water, lake_water);
        base = mix(base, vec3(0.075, 0.175, 0.185), lake_bank * 0.20);
        float river_opacity = mix(river_far_opacity, river_near_opacity, max(detail_mix, province_detail));
        float local_ink = max(river_opacity, 0.85);
        local_ink = mix(local_ink, max(local_ink, 0.92), prominent_river);
        river_opacity = mix(local_ink, river_opacity, river_overview);
        base = mix(base, river_color, river_water * river_opacity * (1.0 - lake_water));
        if (realistic_look > 0.5 && PROJECTION_MATRIX[3][3] < 0.5 && paper_mix < 0.999 && inland_coverage > 0.001) {
            float river_glint = pow(max(dot(reflect(-normalize(VIEW), normalize(NORMAL)), normalize(vec3(-0.42, 0.56, 0.71))), 0.0), 16.0);
            base += vec3(0.96, 0.98, 1.00) * river_glint * (ground_look ? 0.0 : 0.24 * (1.0 - lake_overview)) * inland_coverage * (1.0 - paper_mix);
        }
        base = mix(base, base * vec3(0.78, 0.86, 0.74), river_bank * river_opacity * (0.50 - 0.42 * river_overview) * (1.0 - lake_water));
        inland_coverage *= 1.0 - 0.72 * lake_overview;
        NORMAL_MAP = mix(NORMAL_MAP, vec3(0.5, 0.5, 1.0), inland_coverage);
    }
    // Region and province coverage blocks (16 fetches each) are gated behind land & visibility checks:
    // pure ocean pixels (~70% of globe) and global zoomed-out orbits skip unnecessary 4x4 votes.
    float near_region = 0.0;
    float other_region_id = 0.0;
    float region_reach = 10.0;
    float region_cover = 0.0;
    float region_aa = id_aa;
    float region_edge = 0.0;
    float region_line_weight = detail_mix * region_border_opacity * (1.0 - step(0.5, terrain_mode));
    bool need_region_bounds = political.a > 0.001 &&
        !(fast_mobile && id_span > 0.85 && selection_active < 0.5) &&
        ((id_span < 1.65 && region_line_weight > 0.06) || (selection_active > 0.5 && selected_region_live < 0.5));
    if (need_region_bounds) {
        if (one_province) {
            near_region = region_of(province);
            other_region_id = near_region;
            region_cover = 1.0;
            region_reach = smooth_edges && quality_tier < 0.5 ? 1.5 : 0.5;
        } else {
            region_cover = region_coverage(map_uv, smooth_edges && !fast_mobile && quality_tier < 0.5, near_region, other_region_id, region_reach);
        }
        // The picked region's edge (23 November 2026, round 2): about two pixels of solid ink on
        // the region's own side of the boundary, clearly heavier than a country border. The
        // earlier ramp over one border width read as a hairline beside the country edge.
        region_edge = 1.0 - smoothstep(selected_region_pixels, selected_region_pixels + 0.8, region_reach / region_aa);
        region_edge *= step(0.5, abs(near_region - other_region_id));
    }

    vec3 front = (political.a > 0.001) ? center_front.rgb : vec3(0.0);
    float near_province = province;
    float other_province_id = province;
    float province_reach = 10.0;
    float province_cover = 1.0;
    float province_aa = id_aa;
    float province_distance = 100.0;
    float province_edge = 0.0;
    float province_halo = 0.0;
    bool need_province_bounds = political.a > 0.001 &&
        !(fast_mobile && id_span > 0.85 && selection_active < 0.5 && front.r <= 0.002 && occupation_mask(live_control) < 0.5 && lease_mask(live_control) < 0.5) && (
        province_detail > 0.15 ||
        selection_active > 0.5 ||
        front.r > 0.002 ||
        occupation_mask(live_control) > 0.5 ||
        lease_mask(live_control) > 0.5);
    if (need_province_bounds) {
        if (one_province) {
            province_reach = smooth_edges && (quality_tier < 0.5 || id_span < 1.15) ? 1.5 : 0.5;
        } else {
            province_cover = boundary_coverage(province_ids, map_uv, smooth_edges && !fast_mid_far && (quality_tier < 0.5 || id_span < 1.15), near_province, other_province_id, province_reach);
        }
        province_distance = province_reach / province_aa;
        float province_width = mix(border_pixels, province_border_pixels, province_detail);
        province_edge = 1.0 - smoothstep(province_width * 0.3, province_width, province_distance);
        province_edge *= step(0.5, abs(near_province - other_province_id));
        province_halo = (1.0 - smoothstep(province_width, province_width + 1.0, province_distance)) *
            step(0.5, abs(near_province - other_province_id));
    }
    float region_selected = (abs(near_region - selected_region_id) < 0.5 ? region_cover
        : abs(other_region_id - selected_region_id) < 0.5 ? 1.0 - region_cover : 0.0)
        * selection_active * political.a;
    if (selection_active > 0.5 && selected_region_live > 0.5 && political.a > 0.001) {
        float near_member = selected_member(near_province);
        float other_member = selected_member(other_province_id);
        float live_selected = ((near_member > 0.5 ? province_cover : 0.0) + (other_member > 0.5 ? 1.0 - province_cover : 0.0))
            * selection_active * political.a;
        float live_edge = (1.0 - smoothstep(selected_region_pixels, selected_region_pixels + 0.8, province_reach / province_aa))
            * step(0.5, abs(near_member - other_member));
        region_selected = mix(region_selected, live_selected, step(0.5, selected_region_live));
        region_edge = mix(region_edge, live_edge, step(0.5, selected_region_live));
    }
    float province_selected = (abs(near_province - selected_province_id) < 0.5 ? province_cover
        : abs(other_province_id - selected_province_id) < 0.5 ? 1.0 - province_cover : 0.0)
        * selection_active * political.a;

    // The country line, off the same coverage field as the province and region lines rather
    // than off a distance field.
    //
    // A distance field gives a smoother zero line, which is why it was here - but its value
    // is a distance, and a distance read through a warped lookup is no longer a distance. The
    // wander changes the field's gradient as well as its position, so wherever the wander
    // happened to run along the border the stroke swelled into a blotch. Coverage does not
    // have that problem: it is recomputed from the ids at the warped point, so it is a
    // correct reconstruction of a boundary that has been moved, rather than a distorted
    // reading of one that has not.
    //
    // Wider than a province line, and it fades out rather than aliasing once a screen pixel
    // covers more map than a line could carry.
    // Solid to a pixel and a bit, then two more pixels of shoulder. Written as a distance
    // in screen pixels rather than in coverage, so the line is the same weight at every zoom
    // - which is what makes it read as a drawn border and not as an artefact of the data.
    float nation_edge_pixels = nation_reach / nation_aa;
    float has_nation_border = step(0.5, abs(near_nation - other_nation)) * step(0.5, near_nation);
    // In the 2x2 vote, reach tends to 0.5 as the last competing label's weight
    // goes to zero. Fade the ink before that label drops out, rather than clipping
    // a still-opaque screen-space stroke to a square cell boundary. Keep the
    // label mask for border ranking unchanged, and do not alter the raw mode.
    float nation_stencil_fade = map_smoothing > 0.5 && !rebuild_nations
        ? 1.0 - smoothstep(0.27, 0.50, nation_reach) : 1.0;
    float nation_ink_mask = has_nation_border * nation_stencil_fade;
    // From the middle zoom out, where a cell is a pixel or two and the rebuild above is asked at
    // one point a pixel, the frontier is read from the filtered distance field instead: an even
    // stroke where the rebuild gives the raster's staircase. Both say the same thing where they
    // meet - the edge between two holders - so the change is a blend over a short span of zoom,
    // and everything drawn off these two numbers (the stroke, the cushion, the rim, the outline
    // of a picked country) changes with it.
    // Only where the rebuild would alias: a cell under about two pixels. Closer in, where a cell
    // is two pixels or more, the rebuild is sharper than any filtered field.
    float frontier_weight = frontier_ready * smoothstep(0.68, 1.05, id_span);
    if (frontier_weight > 0.001) {
        float frontier_cells = frontier_cells_all;
        float frontier_pixels = max(frontier_cells - frontier_offset, 0.0) / id_aa;
        float frontier_near = 1.0 - smoothstep(frontier_reach - 0.3, frontier_reach + 0.3, frontier_cells);
        nation_edge_pixels = mix(nation_edge_pixels, frontier_pixels, frontier_weight);
        has_nation_border = mix(has_nation_border, frontier_near, frontier_weight);
        nation_ink_mask = mix(nation_ink_mask, frontier_near, frontier_weight);
    }
    float country_edge = 1.0 - smoothstep(border_pixels * 0.85, border_pixels * 2.05, nation_edge_pixels);
    // Off the field the line can be kept to the world view: it is filtered, so it thins rather
    // than breaking into dots. Off the rebuild it has to fade once a pixel holds more than a
    // cell and a half, or it would.
    float far_line = mix(clamp(2.4 - pixel_texels, 0.0, 1.0),
                         clamp(1.15 - (pixel_texels - 1.5) * 0.09, 0.5, 1.0), frontier_weight);
    float rebuild_reach_fade = mix(1.0 - smoothstep(1.15, 1.48, nation_reach), 1.0, frontier_weight);
    country_edge *= nation_ink_mask * far_line * rebuild_reach_fade;
    // Where one side is the sea the line is a coast, not a frontier, and the atlas inks it lighter
    // and bluer, so the eye can tell where a state ends from where the land does. The two inks
    // split one stroke; nothing is drawn twice.
    //
    // Close in, whether one side is the sea is read off the block of ids the stroke itself is rebuilt
    // from. From the middle zoom out the stroke comes from the filtered frontier field, which
    // reaches further than that block, and a block read at one point a pixel aliases: the land
    // half of a coast stroke came out two-toned, and the ink crawled as the camera moved. There
    // the question is put to something filtered instead - the far plate's land mask, averaged
    // over about four cells by its mipmaps: under one wherever the sea is within about two cells.
    // A frontier running down to a coast takes the coast's ink for its last few cells, which is
    // where the two lines meet anyway.
    // When the mobile sampler limit rules out the distance field keep
    // distant political borders legible on the filtered plate.
    float print_fade = smoothstep(0.94, 2.70, pixel_texels) * (1.0 - frontier_ready)
        * atlas_look * (1.0 - step(0.5, max(terrain_mode, max(map_mode, resource_mode))));
    float coast_edge = 0.0;
    float coast_far = 0.0;
    if (atlas_look > 0.5 && country_edge > 0.001) {
        float coast_side = max(1.0 - step(0.5, near_nation), 1.0 - step(0.5, other_nation));
        if (frontier_weight > 0.001) {
            vec2 plate_size = vec2(textureSize(political_map, 0));
            float coast_lod = log2(max(4.0 * plate_size.x / id_size.x, 1.0));
            float land_around = textureLod(political_map, vec2(fract(UV.x), clamp(UV.y, 0.0, 1.0)), coast_lod).a;
            coast_far = 1.0 - smoothstep(0.92, 0.995, land_around);
            coast_side = mix(coast_side, coast_far, frontier_weight);
        }
        coast_edge = country_edge * coast_side;
        country_edge -= coast_edge;
    }
    // The highest rank wins. Where the province boundary under this pixel IS the country
    // boundary - the same edge, reconstructed twice from the same block of ids, so the two
    // reaches agree - only the country border is drawn: no province line and pale shoulder
    // under it, and no occupation contour over it. A province line that merely runs up to a
    // frontier is another edge with another reach, and is drawn to the junction as before.
    float on_country_border = has_nation_border * step(0.5, abs(near_province - other_province_id)) *
        (1.0 - smoothstep(0.10, 0.30, abs(nation_reach - province_reach)));
    float province_line = province_edge * (1.0 - on_country_border);
    float province_shoulder = province_halo * (1.0 - on_country_border);
    // Paradox-style inner frontier cushion: deepens and enriches each country's colour along the
    // inside of its international border and coastline, giving territories physical volume.
    // Wide cushions extend past the 4x4 block's 1.5-texel reach at regional zoom; use the smooth
    // filtered frontier field when available, or taper cleanly before the block edge on GLES3.
    float cushion_pixels = nation_edge_pixels;
    float cushion_gate = nation_ink_mask * (1.0 - smoothstep(1.00, 1.48, nation_reach));
    if (frontier_ready > 0.5 && map_smoothing > 0.5) {
        float f_px = max(frontier_cells_all - frontier_offset, 0.0) / id_aa;
        float f_blend = smoothstep(0.55, 1.15, nation_reach);
        cushion_pixels = has_nation_border > 0.5 ? mix(nation_edge_pixels, f_px, max(f_blend, frontier_weight)) : f_px;
        cushion_gate = 1.0 - smoothstep(frontier_cap * 0.85, frontier_cap * 0.98, frontier_cells_all);
    }
    float country_cushion = (1.0 - smoothstep(border_pixels * 1.0, border_pixels * 6.8, cushion_pixels)) *
        cushion_gate * clamp(2.8 - pixel_texels * 0.85, 0.0, 1.0) * (1.0 - step(0.5, terrain_mode));
    float country_inner_rim = smoothstep(border_pixels * 0.75, border_pixels * 1.35, cushion_pixels) *
        (1.0 - smoothstep(border_pixels * 1.35, border_pixels * 2.35, cushion_pixels)) *
        cushion_gate * clamp(2.2 - pixel_texels, 0.0, 1.0) * (1.0 - step(0.5, terrain_mode));
    // The region line is a shade rather than a stroke, and it gives way to a country border.
    float region_cushion = (1.0 - smoothstep(region_border_pixels * 0.1786, region_border_pixels, region_reach / region_aa)) *
        step(0.5, abs(near_region - other_region_id)) * (1.0 - has_nation_border) * (1.0 - step(0.5, terrain_mode));
    region_cushion *= 1.0 - smoothstep(1.00, 1.48, region_reach);
    // Use the same reconstructed boundary as the province contour, not a stripe
    // one/two source texels wide. Source texels become giant steps at close zoom.
    bool crosses_province = need_province_bounds && abs(near_province - other_province_id) >= 0.5;
    vec3 near_front = crosses_province ? (abs(near_province - province) < 0.5 ? front : front_data(near_province)) : front;
    vec3 other_front = (crosses_province && near_front.r > 0.002)
        ? (abs(other_province_id - province) < 0.5 ? front : front_data(other_province_id))
        : vec3(0.0);
    float front_pair = step(0.002, near_front.r) * step(0.002, other_front.r) *
        (1.0 - step(0.002, abs(near_front.r - other_front.r))) *
        step(0.20, abs(near_front.g - other_front.g)) *
        step(0.5, abs(near_province - other_province_id));
    float front_edge = (1.0 - smoothstep(front_pixels * 0.70, front_pixels + 0.45, province_distance)) * front_pair;
    float front_outer = (1.0 - smoothstep(front_pixels + 0.45, front_pixels + 1.25, province_distance)) * front_pair;
    // The terrain/relief views contain no political front shading.
    front_edge *= 1.0 - step(0.5, terrain_mode);
    front_outer *= 1.0 - step(0.5, terrain_mode);

    // Apply the inner border cushion and subtle regional border shading before crisp strokes.
    // Two-stage Paradox/Victoria-grade frontier vignette: a wide velvet chroma band (0..8.5px) that
    // enriches each nation's true hue along its border without muddy brown darkening, plus a subtle
    // bright inner rim (0.9..2.6px) right inside the dark cartographic ink line.
    float country_wide_glow = (1.0 - smoothstep(border_pixels * 1.2, border_pixels * 8.5, cushion_pixels)) *
        cushion_gate * clamp(2.9 - pixel_texels * 0.80, 0.0, 1.0) * (1.0 - step(0.5, terrain_mode));
    vec3 saturated_nation = clamp(mix(vec3(dot(political.rgb, vec3(0.2126, 0.7152, 0.0722))), political.rgb, 1.38) * 0.88, vec3(0.06), vec3(0.96));
    // Keep analytic overlays literal. Warm the lit face of the political
    // print, cool its shadow and let a little paper show through dense ink.
    if (atlas_look > 0.5 && terrain_mode < 0.5 && map_mode < 0.5 && resource_mode < 0.5) {
        float tone = dot(base, vec3(0.2126, 0.7152, 0.0722));
        float sunlit = smoothstep(0.062, 0.36, tone);
        vec3 pigment = mix(vec3(tone), base, mix(0.94, 0.88, orbital_ink));
        pigment *= mix(vec3(0.91, 1.00, 1.12), vec3(1.11, 1.07, 0.98), sunlit);
        pigment += vec3(0.010, 0.013, 0.017) + sunlit * vec3(0.018, 0.013, 0.006);
        base = mix(base, max(pigment, vec3(0.0)), political.a * (1.0 - 0.66 * paper_mix));
    }
    vec3 cushioned = mix(base * 0.84, base * 0.34 + saturated_nation * 0.56, 0.62);
    base = mix(base, cushioned, country_cushion * max(detail_mix, 0.48) * political.a * 0.58);
    float frontier_quiet = ground_look ? 0.25 : 1.0;
    base = mix(base, mix(base, saturated_nation, 0.42), country_wide_glow * max(detail_mix, 0.38) * political.a * 0.36 * frontier_quiet);
    base = mix(base, region_border_color, region_cushion * detail_mix * political.a * region_border_opacity);
    base = mix(base, clamp(base * 1.18 + vec3(0.048, 0.048, 0.046), vec3(0.0), vec3(1.0)),
        country_inner_rim * detail_mix * political.a * 0.34 * frontier_quiet);
    if (atlas_look > 0.5) {
        // The far band (Imperator): from the middle zoom out, where the cushion above has gone
        // because it is measured in pixels, the colour deepens towards every frontier and coast
        // off the frontier field instead. The border keeps its volume all the way out. Its width
        // is a few screen pixels, capped by what the field holds: measured in cells it covered a
        // growing share of a small state as the camera pulled back, until Belgium, Switzerland or
        // an island nation read darker and more saturated than its real colour. Half as deep
        // along a coast, which has its own ink already. Not in Compatibility, which has no field
        // (frontier_ready stays nought there).
        float band_end = min(frontier_cap * 0.85, frontier_offset + look_far_band_pixels * id_aa);
        float zoom_band_gate = mix(clamp((id_span - 0.8) / 1.2, 0.0, 1.0), 1.0,
            max(realistic_look, political_fill_translucency) * (1.0 - paper_mix));
        float raw_far_band = (1.0 - smoothstep(frontier_offset, band_end, frontier_cells_all)) * frontier_ready
            * zoom_band_gate * political.a * (1.0 - step(0.5, terrain_mode))
            * (1.0 - 0.5 * coast_far);
        float far_band = pow(max(raw_far_band, 0.0), 1.45);
        base = mix(base, saturated_nation * 0.86, far_band * look_far_band * mix(1.0, 0.35, float(ground_look)));
    }

    // Zoom-gated, screen-space strokes: readable through relief at tactical distance,
    // absent on the world map. A restrained light shoulder also works on dark terrain.
    // They come in from where the map starts to look for them, so none of them pops.
    float province_drawn = province_detail * smoothstep(0.15, 0.34, province_detail);
    base = mix(base, province_halo_color, province_shoulder * province_drawn * political.a * province_border_halo);
    base = mix(base, province_border_color, province_line * province_drawn * political.a * province_border_opacity);
    // The country border, drawn rather than baked. It replaces the one-texel darkening the
    // political raster used to carry, which was the most visible pixel grid on the map.
    // Full weight on the world map too: at 0.35 the frontier between two states was a hairline
    // under the province grid, and the strategic view lost the one line it is for.
    // One ink for every frontier: has_nation_border asks only whether the holder changes here.
    // Share the occupation pass's two existing reads with the ink decision.
    bool check_neighbor_control = need_province_bounds && abs(near_province - other_province_id) > 0.5 &&
        political.a > 0.001 && map_mode < 0.5 && resource_mode < 0.5;
    vec4 near_control = live_control;
    vec4 other_control = live_control;
    if (check_neighbor_control) {
        near_control = control_color(near_province);
        other_control = control_color(other_province_id);
    }
    // A slim reflected edge between the national ink and the print. The
    // existing coverage field keeps its thickness stable at different zooms.
    if (atlas_look > 0.5 && terrain_mode < 0.5 && map_mode < 0.5 && resource_mode < 0.5) {
        // The spherical page falls away from the top left. Grade only
        // ordinary political ink, before drawing strokes and selections.
        if (orbital_political_ink > 0.001 && live_control.a < 0.10 && front.r < 0.002 && front.b < 0.125) {
            float facing = clamp(dot(NORMAL, VIEW), 0.0, 1.0);
            float oblique = (1.0 - facing) * (1.0 - facing);
            float light = dot(NORMAL.xy, vec2(-0.09, 0.14));
            float paper_value = dot(base, vec3(0.2126, 0.7152, 0.0722));
            vec3 printed = mix(base, vec3(paper_value), 0.12 * political.a);
            printed *= 0.97 + light - 0.39 * oblique;
            base = mix(base, printed + look_shade * (0.16 * oblique), orbital_political_ink);
        }
        float bevel = country_inner_rim * political.a * (1.0 - paper_mix) * country_border_opacity;
        base = mix(base, vec3(0.95, 0.85, 0.67), bevel * 0.14);
        // Only the remaining inland stroke. Preserve fronts, plans, both
        // sides of occupation/leases, treaty previews and the picked state.
        if (map_smoothing > 0.5 && country_edge > 0.001 && front.r < 0.002 && front.b < 0.125 &&
                front_pair < 0.5 && max(live_control.a, max(near_control.a, other_control.a)) < 0.10 &&
                abs(near_nation - highlighted_nation) > 0.5 && abs(other_nation - highlighted_nation) > 0.5) {
            country_edge *= atlas_border_weight(id_span, nation_edge_pixels, frontier_weight, rebuild_nations);
        }
    }
    if (print_fade > 0.001 && political.a > 0.02) {
        // Plate country strokes are darker than the live palette. Retain the
        // locally shaded line rather than taking the gradient of its two sides.
        float paint_luma = max(dot(political_crisp.rgb, vec3(0.2126, 0.7152, 0.0722)), 0.004);
        float plate_luma = dot(political_smooth.rgb, vec3(0.2126, 0.7152, 0.0722));
        float pressure = 1.0 - smoothstep(0.12, 0.50, plate_luma / paint_luma);
        float coast_print = 1.0 - smoothstep(0.36, 0.96, political_smooth.a);
        country_edge = max(country_edge, print_fade * pressure * (1.0 - coast_print) * 0.68);
        coast_edge = max(coast_edge, print_fade * coast_print * 0.62);
    }
    base = mix(base, country_border_color,
        country_edge * max(detail_mix, country_border_far_weight) * political.a * country_border_opacity);
    if (atlas_look > 0.5)
        base = mix(base, look_coast_ink,
            coast_edge * max(detail_mix, country_border_far_weight) * political.a * country_border_opacity);
    // The country the player has asked about, drawn as one. Off the same coverage field as
    // the border above - the same stroke at a different weight and colour, rather than a
    // second idea of where a country ends - with a faint wash inside it so the outline reads
    // as a country rather than as a region that happens to be lit.
    float country_hit = step(0.0, highlighted_nation) * political.a;
    float picked_cover = abs(near_nation - highlighted_nation) < 0.5 ? nation_cover
        : abs(other_nation - highlighted_nation) < 0.5 ? (1.0 - nation_cover) : 0.0;
    float country_highlighted = picked_cover * country_hit;
    // Match Selected Region's crisp screen-pixel selection_ink outline and pale parchment interior
    // lift so an inspected country stays legible at every zoom on frontiers and coastlines.
    float selection_width = mix(1.0, look_selection_width, step(0.5, atlas_look));
    float highlight_px = selected_region_pixels * selection_width;
    // Two edges need coverage. Clipping the outer side by a single owner ID
    // produces steps even with a smooth distance field. The inner shoulder must
    // fade before the 4x4 ID neighbourhood runs out of competing owners (1.5 cells).
    // Reuse the existing votes, distances and frontier blend at zero extra reads.
    float side_aa = clamp(nation_aa * 0.8, 0.015, 0.5);
    float picked_side = smoothstep(0.5 - side_aa, 0.5 + side_aa, picked_cover);
    float picked_reach = mix(1.0 - smoothstep(0.72, 1.5, nation_reach), 1.0, frontier_weight);
    float highlight_edge = (1.0 - smoothstep(highlight_px - 0.35, highlight_px + 1.05, nation_edge_pixels))
        * nation_ink_mask * picked_reach * picked_side * country_hit;
    // A line the player drew. Blue holds it, amber takes it, grey falls back to it.
    float plan = round(front.b * 4.0);
    vec3 plan_color = plan < 1.5 ? vec3(0.24, 0.56, 0.96)
        : (plan < 2.5 ? vec3(0.96, 0.52, 0.16) : vec3(0.70, 0.73, 0.78));
    float plan_on = step(0.5, plan) * max(province_detail, detail_mix * 0.70);
    if (plan < 1.5) plan_on = 0.0;
    float border_plan = 0.0;
    if (plan > 0.5 && plan < 1.5) border_plan = max(max(planned_border(province, UV + vec2(texel.x, 0.0)),
        planned_border(province, UV - vec2(texel.x, 0.0))),
        max(planned_border(province, UV + vec2(0.0, texel.y)), planned_border(province, UV - vec2(0.0, texel.y))));
    base = mix(base, plan_color, plan_on * 0.40);
    if (check_neighbor_control) {
        float near_occupied = occupation_mask(near_control);
        float other_occupied = occupation_mask(other_control);
        float control_change = 0.0;
        if (near_occupied * other_occupied > 0.5)
            control_change = step(0.5, abs(occupation_controller(near_province) - occupation_controller(other_province_id)));
        float occupation_pair = max(abs(near_occupied - other_occupied), control_change * max(near_occupied, other_occupied));
        float occupation_edge = occupation_pair * step(0.5, abs(near_province - other_province_id)) * political.a *
            (1.0 - step(0.5, terrain_mode)) * (1.0 - resource_mode) * (1.0 - map_mode) * (1.0 - on_country_border);
        float occupation_key = 1.0 - smoothstep(1.1, 2.5, province_distance);
        float occupation_stroke = 1.0 - smoothstep(0.35, 1.1, province_distance);
        base = mix(base, occupation_key_color, occupation_edge * occupation_key * 0.90);
        base = mix(base, occupation_line_color, occupation_edge * occupation_stroke * 0.94);
        float lease_edge = abs(lease_mask(near_control) - lease_mask(other_control)) *
            step(0.5, abs(near_province - other_province_id)) * political.a *
            (1.0 - step(0.5, terrain_mode)) * (1.0 - resource_mode) * (1.0 - map_mode) * (1.0 - on_country_border);
        if (lease_edge > 0.001) {
            float phase = UV.x * 2.0 - UV.y;
            float lease_dash = mix(step(0.42, fract(phase * 300.0)),
                step(0.42, fract(phase * 1200.0)), province_detail);
            vec3 tenant = max(near_control.a, other_control.a) > 0.0
                ? (lease_mask(near_control) > 0.5 ? near_control.rgb : other_control.rgb) : vec3(0.9);
            base = mix(base, tenant * 1.08, lease_edge * occupation_stroke * lease_dash * 0.95);
        }
    }
    // A live hostile front takes precedence over the pale occupation contour. Crimson ink, the
    // battle rings' colour (23 November 2026, round 2): the old light salmon core (1.0, 0.25,
    // 0.13) over a soft shoulder read as a glowing line on dark ground. Now one solid dark
    // crimson stroke with a darker edge, so nothing pale is left at its rim.
    base = mix(base, vec3(0.10, 0.008, 0.006), front_outer * 0.75);
    base = mix(base, vec3(0.22, 0.012, 0.008), front_edge);
    // One narrow cartographic stroke on the shared boundary, never a filled province.
    base = mix(base, vec3(0.30, 0.72, 0.96), border_plan * 0.95);
    // A flat, slightly lighter paper wash inside the picked region or country, not a gold light.
    base = mix(base, clamp(base * 1.10 + vec3(0.045, 0.042, 0.036), vec3(0.0), vec3(1.0)),
        max(region_selected, country_highlighted) * 0.55);
    base = mix(base, vec3(1.0, 0.84, 0.30), province_selected * province_detail * 0.18);
    float selection_edge = max(max(region_edge * region_selected, province_edge * province_selected * province_detail),
        highlight_edge);
    // Excavation exposes earth in its exact footprint, never the space behind the globe.
    base = mix(base, vec3(0.20, 0.13, 0.09), clamp(excavation, 0.0, 1.0));
    float fog = 0.0;
    if (fog_viewer >= 0.0 && fog_tint > 0.001 && political.a > 0.001 && resource_mode < 0.5) {
        // Even with province lines turned off, reconstruct a magnified edge.
        // Inside uniform blocks the single province lookup is sufficient.
        if (!need_province_bounds && !one_province && id_span < 1.0) {
            province_cover = boundary_coverage(province_ids, map_uv, false, near_province, other_province_id, province_reach);
        }
        float known = fog_known(near_province, other_province_id, province_cover);
        fog = (1.0 - known) * political.a * fog_tint * (1.0 - resource_mode);
    }
    base = mix(base, mix(vec3(dot(base, vec3(0.2126, 0.7152, 0.0722))), base, fog_saturation) * fog_darkness, fog);
    // The picked region's edge is the same solid ink; neither it, the picked country's edge nor
    // a front line emits light or pulses any more (the front keeps its red stroke in ALBEDO).
    if (ground_look) {
        // A soft shoulder instead of a clip: snow and pale deserts keep their shape.
        base = min(base, vec3(0.62)) + 0.38 * (1.0 - exp(-max(base - 0.62, vec3(0.0)) / 0.38));
        base *= ground_exposure;
    }
    // Night, and the lamps under it. A map mode's colours are data and a paper map has no night,
    // so neither is darkened; the lines the player reads (selection, plans) are drawn after it.
    vec3 world_glow = vec3(0.0);
    float night_drawn = world_lights * (1.0 - paper_mix) * (1.0 - max(map_mode, resource_mode));
    if (night_drawn > 0.001) {
        float sun_lon = (UV.x - 0.5) * 6.2831853;
        float sun_lat = (0.5 - UV.y) * 3.1415927;
        float sun_cos = cos(sun_lat);
        float sun_up = dot(vec3(sun_cos * cos(sun_lon), sin(sun_lat), sun_cos * sin(sun_lon)), night_sun);
        float night = max(night_all, 1.0 - smoothstep(-0.16, 0.10, sun_up)) * night_drawn;
        // The lamps come on a little after the ground has begun to darken, and as gently.
        float lamps_on = max(night_all, 1.0 - smoothstep(-0.13, 0.03, sun_up)) * night_drawn;
        if (night > 0.001) {
            base *= mix(vec3(1.0), night_tint, night);
            vec4 world = (political.a > 0.001 && province > 0.5) ? texture(province_world, resource_uv) : vec4(0.0);
            if (lamps_on * night_lamps > 0.001 && world.r + world.a > 0.004) {
                float span = max(uv_fwidth.x, uv_fwidth.y * 0.5);
                float pixel_km = span * 40030.0;
                // The cities that light this province, its own and those near it, brightest here
                // first: the rows end at the first with no light. Their glows add up, so the cities
                // of an agglomeration run together.
                vec2 cities = vec2(0.0);
                if (world.a > 0.004) {
                    cities = city_light(world.gb, world.a, UV, sun_cos, pixel_km);
                    if (!fast_mid_far) {
                        vec4 second = texture(province_city2, resource_uv);
                        if (second.b > 0.004) {
                            cities += city_light(second.rg, second.b, UV, sun_cos, pixel_km);
                            vec4 third = texture(province_city3, resource_uv);
                            if (third.b > 0.004) {
                                cities += city_light(third.rg, third.b, UV, sun_cos, pixel_km);
                                vec4 fourth = texture(province_city4, resource_uv);
                                if (fourth.b > 0.004) cities += city_light(fourth.rg, fourth.b, UV, sun_cos, pixel_km);
                            }
                        }
                    }
                }
                // Many together approach full brightness and never pass it.
                float glow = 1.0 - exp(-cities.x);
                float city = min(cities.y, 1.0);
                float lit = max(world.r, city);
                // Closer, once a town's cell is six to ten pixels wide, single lamps come out in
                // the glow and across the fields, and closest the streets between them.
                float towns = 1.0 - smoothstep(0.10, 0.167, span * 2048.0);
                float streets = quality_tier < 1.5 ? 1.0 - smoothstep(0.10, 0.167, span * 8192.0) : 0.0;
                float lamps = 0.0;
                // How many of the cells burn: few in the fields, most in the middle of a city.
                float share = max(world.r * world.r * 0.6, city * 0.8);
                // A lamp in a city is a little wider.
                float wide = 1.0 + 0.4 * city;
                if (towns > 0.001) lamps = towns * lamp_field(UV, uv_dx, uv_dy, 2048.0, vec2(0.921, 0.391), share, 2.0 * wide);
                if (streets > 0.001) lamps += streets * 0.80 * lamp_field(UV, uv_dx, uv_dy, 8192.0, vec2(0.602, 0.799), share, 1.5 * wide);
                // The fields' own wash is for far away only, where a province is a point: closer
                // it would draw the province. The cities' glow has no such edge and stays.
                float burn = world.r * world.r * 0.25 * (1.0 - towns) + glow + lamps * (0.25 + 0.55 * lit) * (1.0 - 0.6 * glow);
                // Sodium orange in the halo, pale gold in the middle. Kept low: the lamps are there
                // to be noticed on the map, not to be read before it.
                world_glow = mix(vec3(1.0, 0.58, 0.24), vec3(1.0, 0.86, 0.62), smoothstep(0.08, 0.70, max(glow, lit * 0.5))) *
                    burn * lamps_on * political.a * 0.34;
                world_glow *= night_lamps;
            }
        }
    }
    ALBEDO = mix(base, selection_ink, selection_edge);
    EMISSION = water * 0.025 * (1.0 - political.a) * (1.0 - selection_edge) +
        plan_color * plan_on * 0.16 +
        inland_water * (lake_water * 0.035 + river_water * 0.025) + world_glow * (1.0 - selection_edge);
    // The sea is a map colour, not a mirror. At the physical F0 (SPECULAR 0.25, roughness 0.32)
    // the sun's highlight sat on the sea beside the player's country as a soft white blob - east
    // of Korea at the campaign's opening camera (23 November 2026). Now a quarter of that, on a
    // rougher surface: what is left is a faint broad gradient of light, never a glare.
    float realistic_sea_rough = mix(0.52, 0.60, littoral);
    float sea_rough = mix(0.56, mix(realistic_sea_rough, 0.92, paper_mix), realistic_look);
    float river_rough = mix(0.40, mix(0.22, 0.90, paper_mix), realistic_look);
    float land_rough = mix(0.84, 0.66, snow_surface_mask);
    ROUGHNESS = mix(sea_rough, mix(land_rough, river_rough, inland_coverage), political.a);
    ROUGHNESS = mix(ROUGHNESS, 0.94, paper_mix * step(0.5, atlas_look));
    METALLIC = 0.0;
    float sea_spec = ground_look ? 0.025 : mix(0.07, mix(0.07, 0.02, paper_mix), realistic_look);
    float river_spec = ground_look ? 0.05 : mix(0.40, mix(0.32, 0.02, paper_mix), realistic_look);
    float land_spec = ground_look ? 0.05 : mix(0.12, 0.34, snow_surface_mask);
    SPECULAR = mix(sea_spec, mix(land_spec, river_spec, inland_coverage), political.a);
    SPECULAR *= 1.0 - paper_mix * step(0.5, atlas_look);
    // A flat map is a map: under the orthographic camera the sun's glint on the water landed as
    // a white haze across whole seas (the Sea of Japan, the open Pacific). The globe keeps it.
    SPECULAR *= 1.0 - step(0.5, PROJECTION_MATRIX[3][3]);
}
