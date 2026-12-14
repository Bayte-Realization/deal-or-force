using System;
using System.IO;
using System.Text.RegularExpressions;
using DealOrForce;
using DealOrForce.Simulation;

static class GpuAtlasContractTests
{
    private static void Check(bool ok, string label)
    { if (!ok) throw new Exception(label); Console.WriteLine("PASS GPU atlas contract: " + label); }
    public static void Run()
    {
        var source = CompatibilityMapShader.Source;
        Check(Regex.Matches(source, @"uniform\s+sampler\w+\s+").Count == CompatibilityMapShader.TextureUnits &&
            CompatibilityMapShader.TextureUnits <= 12, "compatibility atlas leaves four of the minimum sixteen units for engine internals");
        Check(!Regex.IsMatch(source, @"textureQueryLod\s*\(") && !source.Contains("sampler2DArray"),
            "fallback does not depend on high-end LOD queries or terrain arrays");
        foreach (var uniform in new[] { "province_owner_colors", "province_owner_ids", "province_control_colors", "fog_visibility", "map_mode_colors", "selected_region_members" })
            Check(source.Contains("texture(" + uniform + ","), "live gameplay texture is sampled: " + uniform);
        Check(source.Contains("texture(resource_colors, entry)"),
            "resource layer uses the province lookup, not geographic UV coordinates");
        var full = MapShaderSource.LoadFull();
        Check(full.StartsWith("shader_type spatial;", StringComparison.Ordinal) &&
            full.TrimEnd().EndsWith("}", StringComparison.Ordinal),
            "canonical full shader source loads cleanly from game/shaders/globe_map.gdshader");
        Check(!Regex.IsMatch(full, @"textureQueryLod\s*\(") && full.Contains("dFdx(texels)") && full.Contains("dFdy(texels)"),
            "full atlas seam calculation also avoids the reproduced unsupported call");
        var gfxDir = Path.Combine(GameDataLoader.DataFolder(), "..", "Scripts", "gfx");
        var globeFiles = Directory.GetFiles(gfxDir, "GlobePresentation*.cs");
        Array.Sort(globeFiles, StringComparer.Ordinal);
        var globe = string.Concat(Array.ConvertAll(globeFiles, File.ReadAllText));
        Check(!globe.Contains("shader_type spatial;", StringComparison.Ordinal) &&
            globe.Contains("LoadGlobeShaderSource()", StringComparison.Ordinal),
            "GlobePresentation loads the extracted shader rather than keeping a duplicate inline literal");
        var corrected = MapColorSpaceShader.Build(full);
        Check(corrected.Contains("atlas_color_sample(texture(terrain_tiles, vec3(terrain_uv, near_slot)))") &&
            corrected.Contains("atlas_color_output(mix(base,"), "colour samples decode before mixing; final albedo encodes only for sRGB backends");
        Check(corrected.Contains("texture(front_membership, destruction_uv)") &&
            !corrected.Contains("atlas_color_sample(texture(front_membership,"), "front/ID masks are not colour corrected");
        Check(corrected.Contains("value.rgb = atlas_decode_srgb(value.rgb)") && !corrected.Contains("value.a ="),
            "colour transfer preserves alpha and data channels");
        Check(PackedMapShader.Build(corrected).Contains("atlas_color_sample(packed_lookup(3.0,"),
            "packed palette colours decode once at their callsite, never across the mixed array");
        var duplicateRejected = false;
        try { MapColorSpaceShader.Build(corrected); } catch (InvalidOperationException) { duplicateRejected = true; }
        Check(duplicateRejected, "double colour conversion is rejected at construction");
        var packed = PackedMapShader.Build(full);
        Check(Regex.Matches(packed, @"uniform\s+sampler\w+\s+").Count == PackedMapShader.TextureUnits,
            "full Compatibility material fits twelve bindings without removing visual features");
        Check(packed.Contains("terrain_tiles") && packed.Contains("terrain_coverage") && packed.Contains("relief_height") &&
            packed.Contains("river_contour") && packed.Contains("ocean_depth") && packed.Contains("water_ripple_strength"),
            "terrain, smoothed boundaries, relief, rivers, sea depth and water motion remain in the packed shader");
        Check(PackedMapShader.Lookups.Count == 18 && PackedMapShader.Ids.Count == 1 &&
            PackedMapShader.Layer(PackedMapShader.Lookups, "fog_visibility") == 11 &&
            PackedMapShader.Layer(PackedMapShader.Lookups, "province_to_region_lut") == 16 &&
            PackedMapShader.Layer(PackedMapShader.Lookups, "province_to_nation_lut") == 17 &&
            PackedMapShader.Layer(PackedMapShader.Lookups, "unknown") == -1,
            "upload and sampling share one explicit stable layer layout");
        Check(!packed.Contains("sampler2D ids") && !packed.Contains("texture(map_texture,") &&
            !Regex.IsMatch(packed, @"textureSize\(\s*(nation_ids|region_ids)\b") &&
            !Regex.IsMatch(packed, @"textureSize\(\s*province_ids\s*,") &&
            packed.Contains("textureSize(packed_ids, 0).xy", StringComparison.Ordinal),
            "generic ID helpers and dimension queries address the same lossless array");
        foreach (var name in PackedMapShader.Lookups)
            Check(!Regex.IsMatch(packed, @"texture\(\s*" + name + @"\s*,"), "no obsolete standalone lookup sample: " + name);
        var rejected = false;
        try { PackedMapShader.Build(full.Replace("uniform sampler2D province_ids", "uniform sampler2D missing_ids")); }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "unexpected shader contract fails loudly instead of silently freezing layers");
        Check(QualityProfiles.For("auto", "NVIDIA GeForce RTX 3060", "gl_compatibility").Id == QualityProfiles.Ladder[0].Id &&
            QualityProfiles.For("auto", "Intel HD Graphics 530", "gl_compatibility").CityLabels,
            "Compatibility is not mistaken for a mandatory low-quality preset");
        // The atlas look (Simulation.MapLook) adds no texture: the same twelve units in
        // Compatibility, and not one trace of the frontier field there, which the packed build
        // cannot bind and which frontier_ready must therefore never claim.
        Check(Regex.IsMatch(full, @"uniform\s+float\s+atlas_look\s*=\s*0\.0;") &&
              Regex.IsMatch(full, @"uniform\s+float\s+paper_mix\s*=\s*0\.0;"),
            "the full map declares the atlas switch and the paper share, both off by default");
        var lookPacked = PackedMapShader.Build(corrected);
        Check(Regex.Matches(lookPacked, @"uniform\s+sampler\w+\s+").Count == 12 && !lookPacked.Contains("frontier_field"),
            "with the atlas look the packed build still binds exactly twelve samplers and never the frontier field");
        Check(lookPacked.Contains("uniform float atlas_look") && lookPacked.Contains("if (atlas_look > 0.5") &&
              lookPacked.Contains("uniform float realistic_look") && lookPacked.Contains("uniform float political_fill_translucency") &&
              lookPacked.Contains("beer_transmittance") && lookPacked.Contains("snow_surface_mask"),
            "the packed build carries the atlas and realistic looks and translucent fill without adding samplers");
        Check(!Regex.IsMatch(full, @"uniform\s+sampler\w+\s+(look_|atlas_look|realistic_|political_fill|paper_)"),
            "the atlas and realistic looks declare no sampler of their own");
        MapStyleSettingTests.Run();
    }
}
