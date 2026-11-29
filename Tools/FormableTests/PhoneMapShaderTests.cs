using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using DealOrForce;

/// <summary>
/// What the phone's map may skip, and that skipping it draws the same map: the marks on the country
/// raster against the rebuild itself, the clouds' picture cut from the one cloud shader, and the
/// ground that is only allowed to have holes once it has one.
/// </summary>
public static class PhoneMapShaderTests
{
    [TestSuite("--phone-map-shader-only", Order = 2747, IncludeInDefaultRun = true,
        Description = "The phone's map shader: known blocks, baked clouds, holes")]
    public static void Run()
    {
        MarksSayWhatTheRebuildWouldSay();
        RastersThatNeedTheBitsAreLeftAlone();
        ReadsBackWhatWasThere();
        CountriesWhoseLandMoved();
        TheShaderReadsTheMarks();
        HolesOnlyWhenAsked();
        OnlyWhatAPhoneNeverHasIsCut();
        OneSkyTwoShaders();
    }

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new Exception("FAIL phone map shader: " + what);
        Console.WriteLine("PASS phone map shader: " + what);
    }

    private static (byte[] Regions, byte[] Provinces, byte[] Nations) World(int w, int h, int seed)
    {
        // Patches of cells, so that uniform blocks and boundaries both abound.
        var random = new Random(seed);
        var points = Enumerable.Range(0, 24).Select(i => (X: random.Next(w), Y: random.Next(h), Id: i + 1)).ToArray();
        byte[] regions = new byte[w * h * 2], provinces = new byte[w * h * 2], nations = new byte[w * h * 2];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var id = points.OrderBy(p => Math.Min(Math.Abs(p.X - x), w - Math.Abs(p.X - x)) + Math.Abs(p.Y - y)).First().Id;
                Put(provinces, y * w + x, id <= 4 ? 0 : 700 + id);
                Put(regions, y * w + x, id <= 4 ? 0 : id / 2);
                Put(nations, y * w + x, id <= 4 ? 0 : id <= 8 ? ushort.MaxValue : 300 + id / 4);
            }
        return (regions, provinces, nations);
    }

    private static void Put(byte[] ids, int cell, int id) { ids[cell * 2] = (byte)id; ids[cell * 2 + 1] = (byte)(id >> 8); }
    private static int Get(byte[] ids, int cell) => ids[cell * 2] | (ids[cell * 2 + 1] << 8);

    private static void MarksSayWhatTheRebuildWouldSay()
    {
        const int w = 96, h = 48;
        int wrong = 0, missed = 0, nation = 0, province = 0;
        for (var seed = 0; seed < 8; seed++)
        {
            var (regions, provinces, nations) = World(w, h, seed);
            var before = (byte[])nations.Clone();
            Check(MapIdBlocks.Mark(regions, provinces, nations, w, h), $"a world of country numbers is marked (seed {seed})");
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    // The shader's own block: the column before, its two columns, the one after; rows
                    // the same, and longitude goes round.
                    var inside = y >= 1 && y + 2 < h;
                    bool sameNation = inside, sameAll = inside;
                    for (var dy = -1; dy <= 2 && inside; dy++)
                        for (var dx = -1; dx <= 2; dx++)
                        {
                            int here = y * w + x, there = (y + dy) * w + (x + dx + w) % w;
                            if (Get(before, here) != Get(before, there)) sameNation = sameAll = false;
                            if (Get(provinces, here) != Get(provinces, there) || Get(regions, here) != Get(regions, there)) sameAll = false;
                        }
                    var (id, block) = MapIdBlocks.Read(nations[(y * w + x) * 2], nations[(y * w + x) * 2 + 1]);
                    if (id != Get(before, y * w + x)) wrong++;
                    if (block != (sameAll ? 2 : sameNation ? 1 : 0)) { if (block > (sameAll ? 2 : sameNation ? 1 : 0)) wrong++; else missed++; }
                    if (block == 1) nation++;
                    if (block == 2) province++;
                }
        }
        Check(wrong == 0, $"no mark claims more than the sixteen cells say ({wrong} do), and every country still reads as itself");
        Check(missed == 0 && nation > 500 && province > 500, $"and none is missed ({missed}; {nation} of one country, {province} of one province)");
    }

    private static void RastersThatNeedTheBitsAreLeftAlone()
    {
        foreach (var id in new[] { 0x3FFF, 0x4000, 0x8001, 0xFFFE })
        {
            var (regions, provinces, nations) = World(32, 16, 1);
            Put(nations, 40, id);
            var before = (byte[])nations.Clone();
            Check(!MapIdBlocks.Mark(regions, provinces, nations, 32, 16) && nations.SequenceEqual(before), $"a world with country {id} keeps its raster as it is");
        }
        var (r, p, n) = World(32, 16, 2);
        Check(!MapIdBlocks.Mark(r, p, n[..^2], 32, 16) && !MapIdBlocks.Mark(null, p, n, 32, 16) && !MapIdBlocks.Mark(r, p, n, 3, 16),
            "rasters of different sizes are refused");
    }

    private static void ReadsBackWhatWasThere()
    {
        foreach (var id in new ushort[] { 0, 1, 255, 256, 999, MapIdBlocks.Largest, MapIdBlocks.Unowned })
        {
            const int w = 8, h = 8;
            byte[] regions = new byte[w * h * 2], provinces = new byte[w * h * 2], nations = new byte[w * h * 2];
            for (var i = 0; i < w * h; i++) Put(nations, i, id);
            MapIdBlocks.Mark(regions, provinces, nations, w, h);
            var middle = (3 * w + 3) * 2;
            Check(MapIdBlocks.Read(nations[middle], nations[middle + 1]) == (id, 2), $"country {id} survives being marked");
        }
    }

    private static void CountriesWhoseLandMoved()
    {
        var painted = new ushort[] { 0, 7, 7, 9, 0, MapIdBlocks.Unowned };
        var table = new byte[256 * 256 * 4];
        Array.Fill(table, (byte)255);
        for (var i = 0; i < table.Length; i += 4) table[i + 2] = 0;
        table[2 * 4 + 2] = 255;
        MapIdBlocks.MarkMoved(table, painted);
        Check(table[7 * 4 + 3] == 255 && table[9 * 4 + 3] == 0 && table[MapIdBlocks.Unowned * 4 + 3] == 0 && table[2 * 4 + 3] == 0,
            "a country is marked when one of its provinces has moved, and no other");
        Check(table[2 * 4] == 255 && table[2 * 4 + 1] == 255 && table[2 * 4 + 2] == 255, "and the table itself still says where the province went");
        table[5 * 4 + 2] = 255; table[2 * 4 + 2] = 0;
        MapIdBlocks.MarkMoved(table, painted);
        Check(table[7 * 4 + 3] == 0 && table[MapIdBlocks.Unowned * 4 + 3] == 255, "a province that came home clears its country; unclaimed land counts like one");
        MapIdBlocks.MarkMoved(table, null);
        Check(table[7 * 4 + 3] == 0, "a map not painted yet marks nothing");
        foreach (var file in new[] { "GlobeLockFreeSync.cs", "GlobePresentation.cs" })
            Check(Source("Scripts", "gfx", file).Contains("UploadMovedOwners(ownerIds);", StringComparison.Ordinal), $"{file} marks before it uploads");
    }

    private static string Source(params string[] path) =>
        File.ReadAllText(Path.Combine(new[] { FindRepoRoot() }.Concat(path).ToArray())).Replace("\r\n", "\n");

    private static void TheShaderReadsTheMarks()
    {
        var full = Source("game", "shaders", "globe_map.gdshader");
        var packed = PackedMapShader.Build(full);
        Check(packed.Contains("uniform float id_blocks", StringComparison.Ordinal) &&
              Regex.Matches(packed, @"vec2 id_block\(vec2 cell, vec2 size\) \{").Count == 1 &&
              !packed.Contains("id_block(vec2 cell, vec2 size) { return vec2(0.0); }", StringComparison.Ordinal),
            "the packed map reads the marks; the full one never asks");
        Check(full.Contains("floor(map_uv * id_size - vec2(0.5))", StringComparison.Ordinal) &&
              full.Contains("vec2 grid = uv * size - vec2(0.5);\n    vec2 base_cell = floor(grid);", StringComparison.Ordinal),
            "the block that is looked up is the one the rebuild would have read");
        var boot = Source("Scripts", "gfx", "GlobePresentation.cs");
        Check(boot.Contains("halfResGpuMaps && !reducedMap && MapIdBlocks.Mark(", StringComparison.Ordinal) &&
              boot.Contains("SetShaderParameter(\"id_blocks\"", StringComparison.Ordinal),
            "only the phone's own copy of the raster is marked");
    }

    private static void HolesOnlyWhenAsked()
    {
        var full = Source("game", "shaders", "globe_map.gdshader");
        Check(Regex.IsMatch(PackedMapShader.Build(full), @"\bdiscard\b") && !Regex.IsMatch(PackedMapShader.Build(full, holes: false), @"\bdiscard\b"),
            "a map without destroyed provinces throws no pixel away");
        foreach (var file in new[] { "GlobeLockFreeSync.cs", "GlobePresentation.BordersAndOverlays.cs" })
            Check(Source("Scripts", "gfx", file).Contains("* 4 + 3] = 255; OpenGroundHoles(); }", StringComparison.Ordinal),
                $"{file} opens the ground with its first destroyed province");
    }

    private static void OnlyWhatAPhoneNeverHasIsCut()
    {
        var full = Source("game", "shaders", "globe_map.gdshader");
        var phone = PackedMapShader.Build(full, holes: false, phone: true);
        foreach (var (name, value) in PhoneMapShader.Constants)
            Check(phone.Contains($"const float {name} = {value};", StringComparison.Ordinal) && !Regex.IsMatch(phone, $@"uniform\s+float\s+{name}\b"),
                $"a phone's map is built with {name} settled");
        Check(!phone.Contains("quality_tier < 0.5", StringComparison.Ordinal) && phone.Contains("quality_tier > 0.5", StringComparison.Ordinal),
            "the desktop's tier is cut, the phone's own two tiers stay");
        Check(Regex.Matches(phone, @"uniform\s+sampler\w+\s+").Count == PackedMapShader.TextureUnits, "the twelve texture units stay twelve");
        // The promise behind each of those constants, where it is kept.
        string terrain = Source("Scripts", "gfx", "GlobeTerrain.cs"), style = Source("Scripts", "gfx", "GlobeVisualStyle.cs"),
            phoneMap = Source("Scripts", "gfx", "GlobePhoneMap.cs");
        Check(terrain.Contains("var hasReliefHeight = !isTouchPrimary &&", StringComparison.Ordinal) &&
              terrain.Contains("var hasFloor = !isTouchPrimary &&", StringComparison.Ordinal) &&
              terrain.Contains("var hasGround = prepared.Ground && _packedLookups is null &&", StringComparison.Ordinal) &&
              style.Contains("var baseDisplacement = isTouchPrimary ? 0f", StringComparison.Ordinal) &&
              style.Contains("var oceanDepth = enabled && !isTouchPrimary ?", StringComparison.Ordinal) &&
              phoneMap.Contains("GraphicsQualityTier: not Platform.PlatformGraphicsTier.DesktopHigh", StringComparison.Ordinal),
            "and the game still tells a phone nothing else");
        Check(full.Contains("ocean_depth_ready > 0.5 ? vec2(textureSize(ocean_depth, 0)) : id_size * id_coarse", StringComparison.Ordinal),
            "a sea without a floor has waves, not one wave");
    }

    private static void OneSkyTwoShaders()
    {
        var weather = Source("Scripts", "gfx", "GlobeWeather.cs");
        const string opens = "CloudShader = @\"";
        var from = weather.IndexOf(opens, StringComparison.Ordinal) + opens.Length;
        var full = weather[from..weather.IndexOf("\";", from, StringComparison.Ordinal)];
        string sky = BakedCloudShader.Sky(full), bake = BakedCloudShader.Bake(full);
        Check(!sky.Contains("gnoise", StringComparison.Ordinal) && !sky.Contains("field(n)", StringComparison.Ordinal) &&
              sky.Contains("texture(cloud_field", StringComparison.Ordinal) && sky.Contains("shader_type spatial;", StringComparison.Ordinal),
            "the phone's shells work out no noise");
        Check(Regex.Matches(bake, @"float gnoise\(").Count == 1 && bake.Contains("float deck_field(", StringComparison.Ordinal) &&
              bake.Contains("float shade_field(", StringComparison.Ordinal) && bake.Contains("COLOR = vec4(", StringComparison.Ordinal) &&
              !bake.Contains("wind * 0.0016", StringComparison.Ordinal) && bake.Contains("wind * 0.0011", StringComparison.Ordinal) &&
              !Regex.IsMatch(bake, @"\bfloat field\(") && !bake.Contains("shade_pass", StringComparison.Ordinal),
            "its picture holds the whole field, standing still and changing shape");
        foreach (var uniform in new[] { "presence", "opacity", "edge_softness", "sun_dir", "flat_map", "realistic_cumulus", "wind" })
            Check(Regex.IsMatch(sky, @"uniform \w+ " + uniform + @"\b"), $"the phone's sky still answers to {uniform}");
        Check(Balanced(sky) && Balanced(bake), "both shaders are whole");
        var refused = false;
        try { BakedCloudShader.Sky(full.Replace("float field(", "float other(")); } catch (InvalidOperationException) { refused = true; }
        Check(refused, "a cloud shader that is not recognised is refused");
    }

    private static bool Balanced(string code) => code.Count(c => c == '{') == code.Count(c => c == '}') && code.Count(c => c == '(') == code.Count(c => c == ')');

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "DealOrForce.csproj"))) return dir.FullName;
        throw new Exception("repository root not found");
    }
}
