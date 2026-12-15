// The MIT License(MIT)
//
// Copyright(c) 2022 NVIDIA CORPORATION & AFFILIATES. All rights reserved.
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of
// this software and associated documentation files(the "Software"), to deal in
// the Software without restriction, including without limitation the rights to
// use, copy, modify, merge, publish, distribute, sublicense, and / or sell copies of
// the Software, and to permit persons to whom the Software is furnished to do so,
// subject to the following conditions :
//
// The above copyright notice and this permission notice shall be included in all
// copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS
// FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT.IN NO EVENT SHALL THE AUTHORS OR
// COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER
// IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN
// CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

// NVIDIA Image Scaling SDK v1.0.3 — SDR NVScaler (NIS_Scaler.h, NIS_Config.h).
// Copyright (c) 2022 NVIDIA CORPORATION & AFFILIATES. MIT, see nis-license.md.
// Godot adaptation: run one fragment per destination pixel. The 6x6 tile is sampled
// at clamped texel centres instead of staging a compute workgroup in shared memory.
shader_type canvas_item;
render_mode unshaded;

uniform sampler2D nis_coefficients : filter_nearest, repeat_disable;
uniform vec4 nis_sizes;   // source.xy, destination.xy
uniform vec4 nis_mapping; // kScaleX, kScaleY, kSrcNormX, kSrcNormY
uniform vec4 nis_sharpen; // strength min + span, limit min + span

float nis_y(vec3 rgb) {
    return 0.2126 * rgb.x + 0.7152 * rgb.y + 0.0722 * rgb.z;
}

vec4 nis_row(sampler2D img, ivec4 x, int y) {
    return vec4(nis_y(texelFetch(img, ivec2(x.x, y), 0).rgb),
                nis_y(texelFetch(img, ivec2(x.y, y), 0).rgb),
                nis_y(texelFetch(img, ivec2(x.z, y), 0).rgb),
                nis_y(texelFetch(img, ivec2(x.w, y), 0).rgb));
}

vec2 nis_ends(sampler2D img, ivec2 x, int y) {
    return vec2(nis_y(texelFetch(img, ivec2(x.x, y), 0).rgb),
                nis_y(texelFetch(img, ivec2(x.y, y), 0).rgb));
}

// GetEdgeMap: gradients in a 3x3 neighbourhood, in 0, 90, 45, 135 degree order.
vec4 nis_edge(vec3 top, vec3 mid, vec3 bot) {
    float g0   = abs(top.x + top.y + top.z - bot.x - bot.y - bot.z);
    float g90  = abs(top.x + mid.x + bot.x - top.z - mid.z - bot.z);
    float g45  = abs(mid.x + top.x + top.y - bot.y - bot.z - mid.z);
    float g135 = abs(mid.x + bot.x + bot.y - top.y - top.z - mid.z);
    float major = max(g0, g90);
    float minor = min(g0, g90);
    float diag = max(g45, g135);
    float cross_diag = min(g45, g135);
    float ratio = 2.0 * 1127.0 / 1024.0;
    float threshold = 64.0 / 1024.0;
    bool axial = major > minor * ratio && major > threshold && major > cross_diag;
    bool diagonal = diag > cross_diag * ratio && diag > threshold && diag > minor;
    float weight = 1.0;
    float diag_weight = 1.0;
    if (axial && diagonal) {
        weight = min(major / (major + diag), 1.0);
        diag_weight = 1.0 - weight;
    }
    return vec4(axial && g0 == major ? weight : 0.0, axial && g0 != major ? weight : 0.0,
                diagonal && g45 == diag ? diag_weight : 0.0, diagonal && g45 != diag ? diag_weight : 0.0);
}

// EvalPoly6 + CalcLTI. v holds taps 1..4 and ends holds taps 0 and 5.
float nis_poly(vec4 v, vec2 ends, int phase) {
    vec4 scale = texelFetch(nis_coefficients, ivec2(0, phase), 0);
    vec4 outer_taps = texelFetch(nis_coefficients, ivec2(1, phase), 0);
    vec4 usm = texelFetch(nis_coefficients, ivec2(2, phase), 0);
    float y = dot(v, scale) + dot(ends, outer_taps.xy);
    float detail = dot(v, usm) + dot(ends, outer_taps.zw);
    float ramp = 1.0 - clamp((y - 0.45) * (1.0 / 0.45), 0.0, 1.0);
    detail *= nis_sharpen.x + ramp * nis_sharpen.y;
    float limit = (nis_sharpen.z + ramp * nis_sharpen.w) * y;
    detail = min(limit, max(-limit, detail));
    vec2 neighbour = phase <= 32 ? vec2(ends.x, v.y) : vec2(v.z, ends.y);
    vec2 contrast = max(max(v.xz, v.yw), neighbour) - min(min(v.xz, v.yw), neighbour);
    float ratio = max(contrast.x, contrast.y) / (min(contrast.x, contrast.y) + 1.0 / 255.0);
    float lti = 1.0 - clamp((ratio - 2.0) * (1.0 / 8.0), 0.0, 1.0);
    return y + detail * lti;
}

// NVScaler chooses one of two overlapping six-tap windows on a diagonal.
float nis_diagonal(vec4 even_taps, vec3 odd_taps, float phase) {
    bool shifted = phase >= 1.0;
    vec4 taps = shifted ? vec4(even_taps.y, odd_taps.y, even_taps.z, odd_taps.z)
                        : vec4(odd_taps.x, even_taps.y, odd_taps.y, even_taps.z);
    vec2 ends = shifted ? vec2(odd_taps.x, even_taps.w) : vec2(even_taps.x, odd_taps.z);
    return nis_poly(taps, ends, int(fract(phase) * 64.0));
}

void fragment() {
    // Keep the original texture visible while a resized viewport is being reallocated.
    ivec2 size_px = textureSize(TEXTURE, 0);
    vec4 original = texture(TEXTURE, UV);
    if (all(equal(size_px, ivec2(nis_sizes.xy))) && all(greaterThan(nis_mapping.xy, vec2(0.0)))) {
        vec2 dst = floor(UV * nis_sizes.zw) + 0.5;
#ifdef NIS_FMA
        vec2 src = fma(dst, nis_mapping.xy, vec2(-0.5));
#else
        vec2 src = dst * nis_mapping.xy - 0.5;
#endif
        ivec2 base = ivec2(floor(src));
        vec2 f = fract(src);
        ivec2 phase = ivec2(f * 64.0);
        ivec4 x = clamp(ivec4(base.x) + ivec4(-1, 0, 1, 2), ivec4(0), ivec4(size_px.x - 1));
        ivec4 y = clamp(ivec4(base.y) + ivec4(-1, 0, 1, 2), ivec4(0), ivec4(size_px.y - 1));
        ivec2 xe = clamp(ivec2(base.x) + ivec2(-2, 3), ivec2(0), ivec2(size_px.x - 1));
        ivec2 ye = clamp(ivec2(base.y) + ivec2(-2, 3), ivec2(0), ivec2(size_px.y - 1));
        // The host forces a linear sampler on GlobePicture for NVScaler's chroma tap.
        vec3 colour = textureLod(TEXTURE, (src + 0.5) * nis_mapping.zw, 0.0).rgb;
        vec4 r0 = nis_row(TEXTURE, x, ye.x);
        vec4 r1 = nis_row(TEXTURE, x, y.x);
        vec4 r2 = nis_row(TEXTURE, x, y.y);
        vec4 r3 = nis_row(TEXTURE, x, y.z);
        vec4 r4 = nis_row(TEXTURE, x, y.w);
        vec4 r5 = nis_row(TEXTURE, x, ye.y);
        vec2 e0 = nis_ends(TEXTURE, xe, ye.x);
        vec2 e1 = nis_ends(TEXTURE, xe, y.x);
        vec2 e2 = nis_ends(TEXTURE, xe, y.y);
        vec2 e3 = nis_ends(TEXTURE, xe, y.z);
        vec2 e4 = nis_ends(TEXTURE, xe, y.w);
        vec2 e5 = nis_ends(TEXTURE, xe, ye.y);
        // GetInterpEdgeMap and FilterNormal.
        vec4 w = mix(mix(nis_edge(r1.xyz, r2.xyz, r3.xyz), nis_edge(r1.yzw, r2.yzw, r3.yzw), f.x),
                     mix(nis_edge(r2.xyz, r3.xyz, r4.xyz), nis_edge(r2.yzw, r3.yzw, r4.yzw), f.x), f.y);
        vec4 sx = texelFetch(nis_coefficients, ivec2(0, phase.x), 0);
        vec4 sy = texelFetch(nis_coefficients, ivec2(0, phase.y), 0);
        vec2 ax = texelFetch(nis_coefficients, ivec2(1, phase.x), 0).xy;
        vec2 ay = texelFetch(nis_coefficients, ivec2(1, phase.y), 0).xy;
        vec4 vertical = r0*ay.x + r1*sy.x + r2*sy.y + r3*sy.z + r4*sy.w + r5*ay.y;
        vec2 flanks = e0*ay.x + e1*sy.x + e2*sy.y + e3*sy.z + e4*sy.w + e5*ay.y;
        float result = (dot(vertical, sx) + dot(flanks, ax)) * (1.0 - w.x - w.y - w.z - w.w);
        // AddDirFilters.
        if (w.x > 0.0) {
            vec4 v = mix(vec4(r1.y, r2.y, r3.y, r4.y), vec4(r1.z, r2.z, r3.z, r4.z), f.x);
            result += w.x * nis_poly(v, mix(vec2(r0.y, r5.y), vec2(r0.z, r5.z), f.x), phase.y);
        }
        if (w.y > 0.0) {
            result += w.y * nis_poly(mix(r2, r3, f.y), mix(e2, e3, f.y), phase.x);
        }
        if (w.z > 0.0) {
            float t = 0.5 + 0.5 * (f.x - f.y);
            vec3 odds = mix(vec3(r2.x, r3.y, r4.z), vec3(r1.y, r2.z, r3.w), t);
            vec4 next = t >= 0.5 ? vec4(r0.y, r1.z, r2.w, e3.y) : vec4(e2.x, r3.x, r4.y, r5.z);
            vec4 evens = mix(vec4(r1.x, r2.y, r3.z, r4.w), next, abs(t - 0.5));
            result += w.z * nis_diagonal(evens, odds, f.x + f.y);
        }
        if (w.w > 0.0) {
            float t = 0.5 * (f.x + f.y);
            vec3 odds = mix(vec3(r3.x, r2.y, r1.z), vec3(r4.y, r3.z, r2.w), t);
            vec4 next = t >= 0.5 ? vec4(r5.y, r4.z, r3.w, e2.y) : vec4(e3.x, r2.x, r1.y, r0.z);
            vec4 evens = mix(vec4(r4.x, r3.y, r2.z, r1.w), next, abs(t - 0.5));
            result += w.w * nis_diagonal(evens, odds, 1.0 + (f.x - f.y));
        }
        COLOR = vec4(clamp(colour + vec3(result - nis_y(colour)), vec3(0.0), vec3(1.0)), original.a);
    } else {
        COLOR = original;
    }
}
