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
        TheBakedGroundKeepsTwelveUnits();
        ThePhoneGroundFileReadsBack();
        ThePhoneGroundGoesWithItsPair();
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
            var layer = MapIdBlocks.Layer(regions, provinces, nations, w, h);
            Check(MapIdBlocks.Mark(regions, provinces, nations, w, h), $"a world of country numbers is marked (seed {seed})");
            Check(layer is not null && Enumerable.Range(0, w * h).All(cell => layer[cell] == MapIdBlocks.Read(nations[cell * 2], nations[cell * 2 + 1]).Block switch { 2 => 255, 1 => 128, _ => 0 }),
                $"a computer's layer says what the phone's marks say (seed {seed})");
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
        var map = Source("game", "shaders", "globe_map.gdshader");
        var computer = MapIdBlocks.ReadLayer(map);
        Check(computer.Contains("uniform sampler2D id_block_map") &&
              computer.Contains("return vec2(0.0, mark > 0.75 ? 2.0 : 1.0);") &&
              !computer.Contains("vec2 id_block(vec2 cell, vec2 size) { return vec2(0.0); }") && MapIdBlocks.ReadLayer("nothing") == "nothing",
            "a computer's map reads the reduced block mask layer, and a program without the line is left alone");
        var (r2, p2, n2) = World(32, 16, 3);
        var p2r = new ushort[1024];
        var p2n = new ushort[1024];
        for (var c = 0; c < 32 * 16; c++)
        {
            var pv = Get(p2, c);
            p2r[pv] = (ushort)Get(r2, c);
            p2n[pv] = (ushort)Get(n2, c);
        }
        var reducedBlocks = MapIdBlocks.ReducedLayerFromProvinces(p2, p2r, p2n, 32, 16, 2, out var bw, out var bh);
        Check(reducedBlocks is not null && bw == 16 && bh == 8 && reducedBlocks.Length == bw * bh,
            "MapIdBlocks.ReducedLayerFromProvinces generates compact reduced R8 block masks directly from province_ids + LUTs");
        // Regression test (#1468): differing provinces inside the same region + same nation must emit <= 128 (SameNation), never 255 (one_province).
        const int rw = 32, rh = 16;
        var splitProv = new byte[rw * rh * 2];
        for (var yy = 0; yy < rh; yy++)
            for (var xx = 0; xx < rw; xx++)
                Put(splitProv, yy * rw + xx, xx < 16 ? 10 : 11);
        var splitP2R = new ushort[16];
        var splitP2N = new ushort[16];
        splitP2R[10] = 50; splitP2R[11] = 50;
        splitP2N[10] = 100; splitP2N[11] = 100;
        var splitBlocks = MapIdBlocks.ReducedLayerFromProvinces(splitProv, splitP2R, splitP2N, rw, rh, 2, out var sbw, out var sbh);
        var midRow = 4 * sbw;
        var seamsAllNationOnly = splitBlocks is not null &&
            Enumerable.Range(1, sbh - 2).All(yy =>
                splitBlocks[yy * sbw + 7] == 128 && splitBlocks[yy * sbw + 8] == 128 &&
                splitBlocks[yy * sbw + 0] == 128 && splitBlocks[yy * sbw + 15] == 128);
        Check(seamsAllNationOnly &&
              splitBlocks![midRow + 3] == 255 && splitBlocks[midRow + 12] == 255,
            "MapIdBlocks.ReducedLayerFromProvinces never writes 255 across differing provinces in the same region");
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
        foreach (var file in new[] { "GlobeLockFreeSync.cs", "GlobePresentation.MapShaderInit.cs" })
            Check(Source("Scripts", "gfx", file).Contains("UploadMovedOwners(ownerIds);", StringComparison.Ordinal), $"{file} marks before it uploads");
    }

    private static string Source(params string[] path) =>
        File.ReadAllText(Path.Combine(new[] { FindRepoRoot() }.Concat(path).ToArray())).Replace("\r\n", "\n");

    private static void TheShaderReadsTheMarks()
    {
        var full = Source("game", "shaders", "globe_map.gdshader");
        var packed = PackedMapShader.Build(full, holes: false, phone: true);
        Check(packed.Contains("uniform sampler2D id_block_map", StringComparison.Ordinal) &&
              packed.Contains("uniform float id_block_ready", StringComparison.Ordinal) &&
              Regex.Matches(packed, @"vec2 id_block\(vec2 cell, vec2 size\) \{").Count == 1 &&
              !packed.Contains("id_block(vec2 cell, vec2 size) { return vec2(0.0); }", StringComparison.Ordinal),
            "the phone's packed map reads the reduced block marks; the desktop packed map stays within 12 units");
        Check(full.Contains("floor(map_uv * id_size - vec2(0.5))", StringComparison.Ordinal) &&
              full.Contains("vec2 grid = uv * size - vec2(0.5);\n    vec2 base_cell = floor(grid);", StringComparison.Ordinal),
            "the block that is looked up is the one the rebuild would have read");
        var boot = Source("Scripts", "gfx", "GlobePresentation.MapBuild.cs") + Source("Scripts", "gfx", "GlobePresentation.Upload.cs");
        Check(boot.Contains("MapIdBlocks.ReducedLayerFromProvinces(", StringComparison.Ordinal) &&
              boot.Contains("SetShaderParameter(\"id_block_ready\"", StringComparison.Ordinal),
            "reduced R8 boundary marks are built from province_ids + LUTs and uploaded as id_block_map");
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
              terrain.Contains("var hasGround = prepared.Ground && (_packedLookups is null || PhoneMap) &&", StringComparison.Ordinal) &&
              style.Contains("var baseDisplacement = isTouchPrimary ? 0f", StringComparison.Ordinal) &&
              style.Contains("var oceanDepth = enabled && !isTouchPrimary ?", StringComparison.Ordinal) &&
              phoneMap.Contains("GraphicsQualityTier: not Platform.PlatformGraphicsTier.DesktopHigh", StringComparison.Ordinal),
            "and the game still tells a phone nothing else");
        Check(full.Contains("ocean_depth_ready > 0.5 ? vec2(textureSize(ocean_depth, 0)) : id_size * id_coarse", StringComparison.Ordinal),
            "a sea without a floor has waves, not one wave");
    }

    private static void TheBakedGroundKeepsTwelveUnits()
    {
        var full = Source("game", "shaders", "globe_map.gdshader");
        string old = PackedMapShader.Build(full, holes: false, phone: true),
            baked = PackedMapShader.Build(full, holes: false, phone: true, phoneGround: true);
        foreach (var shader in new[] { old, baked })
        {
            var skip = shader.IndexOf("if (one_province || one_nation)", StringComparison.Ordinal);
            var rebuild = shader.IndexOf("bool half_res_borders = id_coarse > 1.5 && quality_tier < 1.5 && id_span <= 0.75;", StringComparison.Ordinal);
            var sample = shader.IndexOf("nation_cover = nation_coverage(map_uv, rebuild_nations,", StringComparison.Ordinal);
            var fallback = shader.IndexOf("} else if (!deep_ocean_fast) {", skip < 0 ? 0 : skip, StringComparison.Ordinal);
            // The flag is computed before uniform-block detection. Only taking the expensive
            // sample must happen after the skip, inside the non-uniform fallback branch.
            Check(skip >= 0 && rebuild >= 0 && rebuild < sample && fallback > skip && sample > fallback &&
                  shader.Contains("bool smooth_edges = map_smoothing > 0.5", StringComparison.Ordinal) &&
                  shader.Contains("bool rebuild_nations = smooth_edges && (!fast_mid_far || half_res_borders);", StringComparison.Ordinal) &&
                  shader.Contains("province_cover = boundary_coverage(0.0, map_uv, smooth_edges && !fast_mid_far", StringComparison.Ordinal),
                "half-res country outlines keep the wider vote after uniform blocks are skipped, respecting raw mode and low tier without increasing province work");
        }
        Check(Regex.Matches(baked, @"uniform\s+sampler\w+\s+").Count == PackedMapShader.TextureUnits && Balanced(baked),
            "a phone with the baked ground still binds twelve textures");
        Check(Regex.IsMatch(baked, @"uniform\s+sampler2D\s+relief_light\b") && !Regex.IsMatch(baked, @"(?<!\w)relief_height(?!\w)") &&
              Regex.IsMatch(baked, @"uniform\s+sampler2D\s+id_block_map\b") && !Regex.IsMatch(old, @"uniform\s+sampler2D\s+relief_light\b"),
            "the light takes the unit of the heights and id_block_map takes unused ocean_depth on phones");
        Check(baked.Contains("const float ground_ready = 1.0;", StringComparison.Ordinal) &&
              old.Contains("const float ground_ready = 0.0;", StringComparison.Ordinal) &&
              baked.Contains("const float relief_height_ready = 0.0;", StringComparison.Ordinal),
            "and the map is built knowing which ground it has");
        Check(baked.Contains(PhoneMapShader.LightSignature + " return vec2(texture(relief_light, uv).r, 1.0); }", StringComparison.Ordinal) &&
              !baked.Contains("s00 * g0.x", StringComparison.Ordinal),
            "the light is read once, plainly");
        // The game wraps the colour reads first (MapColorSpaceShader), and the cuts must find their lines after that too.
        var wrapped = MapColorSpaceShader.Build(full);
        var bakedWrapped = PackedMapShader.Build(wrapped, holes: true, phone: true, phoneGround: true);
        Check(Regex.Matches(bakedWrapped, @"uniform\s+sampler\w+\s+").Count == PackedMapShader.TextureUnits && Balanced(bakedWrapped) &&
              bakedWrapped.Contains("atlas_color_sample(texture(relief_color, wrapped))", StringComparison.Ordinal),
            "the map as the game builds it, colours decoded, takes the baked ground too");
        foreach (var (pattern, to) in PhoneMapShader.GroundCuts)
            Check(Regex.Matches(full, pattern).Count == 1 && Regex.Matches(old, pattern).Count == 1 && Regex.Matches(wrapped, pattern).Count == 1 &&
                  baked.Contains(to, StringComparison.Ordinal) && bakedWrapped.Contains(to, StringComparison.Ordinal) &&
                  !Regex.IsMatch(baked, pattern) && !Regex.IsMatch(bakedWrapped, pattern),
                $"the baked ground on a phone reads less: {to}");
        Check(baked.Contains(PhoneMapShader.GrainUniforms, StringComparison.Ordinal) && !old.Contains("phone_grain_layer", StringComparison.Ordinal) &&
              !full.Contains("phone_grain_layer", StringComparison.Ordinal) &&
              baked.Contains("if (province_detail > 0.001 && quality_tier < 1.5) {\n                float grain_slot = phone_grain_layer;", StringComparison.Ordinal) &&
              bakedWrapped.Contains("atlas_color_sample(texture(terrain_tiles, vec3(terrain_uv * 1.15, grain_slot)))", StringComparison.Ordinal),
            "close in it wears the grain of one tile: one read, no slot raster, the mean handed over");
        Check(PackedMapShader.Build(full, phoneGround: true) == PackedMapShader.Build(full) &&
              PackedMapShader.Build(full, holes: false, phone: false, phoneGround: true) == PackedMapShader.Build(full, holes: false),
            "a packed map that is not a phone's is built as it was");
        string terrain = Source("Scripts", "gfx", "GlobeTerrain.cs"), ground = Source("Scripts", "gfx", "GlobePhoneGround.cs"),
            look = Source("Scripts", "gfx", "GlobeMapLook.cs"), modes = Source("Scripts", "gfx", "GlobeProjectionAndModes.cs");
        Check(terrain.Contains("var wantGround = !isTouchPrimary && !UsePackedMapShader &&", StringComparison.Ordinal) &&
              terrain.Contains("else TakePhoneGround(prepared, phoneGround);", StringComparison.Ordinal),
            "the desktop still decodes its own pair and a phone only reads the copy made for it");
        Check(ground.Contains("bakedGround && PhoneMap && _mapLookRealistic && _mapMode is not (StrategicMapMode.Terrain or StrategicMapMode.Relief)", StringComparison.Ordinal) &&
              look.Contains("if (!_mapLookRealistic) EnsureOldGround();", StringComparison.Ordinal) &&
              modes.Contains("if (mode is StrategicMapMode.Terrain or StrategicMapMode.Relief) EnsureOldGround();", StringComparison.Ordinal),
            "the tiles stay off a phone's card only while nothing on screen reads them");
    }

    private static void ThePhoneGroundFileReadsBack()
    {
        var folder = Path.Combine(Path.GetTempPath(), "dof-phone-ground-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "ground_phone.bin");
            byte[] Levels(int seed, params int[] sizes) => sizes.SelectMany((size, level) => Enumerable.Repeat((byte)(seed + level), size)).ToArray();
            void Write(uint magic, long colourBytes, long lightBytes, int cut = 0)
            {
                using var stream = new MemoryStream();
                using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    writer.Write(magic); writer.Write(PhoneGroundFile.Version); writer.Write(colourBytes); writer.Write(lightBytes); writer.Write(2);
                    foreach (var (kind, code, width, height, sizes, seed) in new[] {
                                 (0, 1, 32, 16, new[] { 256, 64, 16, 8 }, 10), (1, 3, 64, 32, new[] { 512, 128, 32, 16 }, 40) })
                    {
                        writer.Write(kind); writer.Write(code); writer.Write(width); writer.Write(height); writer.Write(sizes.Length);
                        foreach (var size in sizes) writer.Write(size);
                        writer.Write(sizes.Sum());
                        writer.Write(Levels(seed, sizes));
                    }
                }
                var bytes = stream.ToArray();
                File.WriteAllBytes(path, bytes[..(bytes.Length - cut)]);
            }

            Write(PhoneGroundFile.Magic, 1000, 2000);
            Check(PhoneGroundFile.TryRead(path, 1000, 2000, 0, out var colour, out var light, out _) &&
                  colour is { Packing: PhoneGroundFile.Packing.Etc2Rgb8, Width: 32, Height: 16, LevelCount: 4 } && colour.Levels.Length == 344 &&
                  light is { Packing: PhoneGroundFile.Packing.Astc8x8, Width: 64, Height: 32, LevelCount: 4 } && light.Levels.Length == 688 &&
                  light.Levels[0] == 40 && light.Levels[^1] == 43,
                "a phone's ground reads back whole: both pictures, their packing and every level");
            Check(PhoneGroundFile.TryRead(path, 0, 0, 1, out colour, out light, out _) &&
                  colour is { Width: 16, Height: 8, LevelCount: 3 } && colour.Levels.Length == 88 && colour.Levels[0] == 11 &&
                  light is { Width: 32, Height: 16, LevelCount: 3 } && light.Levels.Length == 176 && light.Levels[0] == 41,
                "from the second level it is a quarter, and its own first level leads");
            Check(PhoneGroundFile.TryRead(path, 0, 0, 9, out colour, out light, out _) &&
                  colour is { Width: 4, Height: 4, LevelCount: 1 } && light is { Width: 8, Height: 8, LevelCount: 1 } && light.Levels.Length == 16,
                "a device that asks to skip more than there is gets the smallest level, never less than a block");
            Check(!PhoneGroundFile.TryRead(path, 1001, 2000, 0, out colour, out light, out var why) && colour is null && light is null && why.Contains("another pair", StringComparison.Ordinal) &&
                  !PhoneGroundFile.TryRead(path, 1000, 1999, 0, out _, out _, out _),
                "a copy made from another pair of pictures is refused");
            Write(PhoneGroundFile.Magic, 1000, 2000, cut: 20);
            Check(!PhoneGroundFile.TryRead(path, 1000, 2000, 0, out colour, out light, out _) && colour is null && light is null, "a file cut short is refused whole");
            Write(0x12345678, 1000, 2000);
            Check(!PhoneGroundFile.TryRead(path, 1000, 2000, 0, out _, out _, out _) &&
                  !PhoneGroundFile.TryRead(Path.Combine(folder, "missing.bin"), 0, 0, 0, out _, out _, out _),
                "so is a file of another kind, and one that is not there");
        }
        finally { Directory.Delete(folder, recursive: true); }

        // The copy the game ships must be the one made from the pair the game ships.
        var shipped = Path.Combine(FindRepoRoot(), "game", "map_data", "ground");
        var file = Path.Combine(shipped, DealOrForce.Simulation.TerrainCatalog.GroundPhoneFile);
        if (!File.Exists(file)) { Console.WriteLine("SKIP phone map shader: no ground_phone.bin in this checkout"); return; }
        long Bytes(string name) => new FileInfo(Path.Combine(shipped, name)).Length;
        Check(PhoneGroundFile.TryRead(file, Bytes("ground_color.jpg"), Bytes("ground_light.jpg"), 0, out var shippedColour, out var shippedLight, out var shippedWhy) &&
              shippedColour.Packing == PhoneGroundFile.Packing.Etc2Rgb8 && shippedLight.Packing == PhoneGroundFile.Packing.Astc8x8 &&
              shippedLight.Width == shippedLight.Height * 2 && shippedColour.Width == shippedColour.Height * 2 && shippedLight.LevelCount > 8,
            "the shipped ground_phone.bin is made from the shipped pair" + (shippedWhy.Length > 0 ? ": " + shippedWhy : ""));
        Check(PhoneGroundFile.TryRead(file, 0, 0, 1, out var plainColour, out var plainLight, out _) &&
              plainLight.Levels.Length + plainColour.Levels.Length <= 5 * 1024 * 1024 &&
              shippedLight.Levels.Length + shippedColour.Levels.Length <= 17 * 1024 * 1024,
            FormattableString.Invariant($"plain holds {(plainLight.Levels.Length + plainColour.Levels.Length) / 1048576.0:0.0} MiB on the card, sharp {(shippedLight.Levels.Length + shippedColour.Levels.Length) / 1048576.0:0.0} MiB"));
    }

    private static void ThePhoneGroundGoesWithItsPair()
    {
        var folder = Path.Combine(Path.GetTempPath(), "dof-phone-ground-pair-" + Guid.NewGuid().ToString("N"));
        string Package(string name, params string[] files)
        {
            var root = Path.Combine(folder, name);
            foreach (var file in files)
            {
                var path = Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
            }
            Directory.CreateDirectory(root);
            return root;
        }
        try
        {
            const string colour = "map_data/ground/ground_color.jpg", light = "map_data/ground/ground_light.jpg",
                phone = "map_data/ground/" + DealOrForce.Simulation.TerrainCatalog.GroundPhoneFile;
            string game = Package("game", colour, light, phone), ownPair = Package("own_pair", colour, light),
                ownLand = Package("own_land", "map_data/heightmap.png"), phoneOnly = Package("phone_only", phone);
            var errors = new System.Collections.Generic.List<string>();
            static bool In(string path, string root) => path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
            DealOrForce.Simulation.TerrainCatalog.ApplyDirectory(game, errors);
            Check(In(DealOrForce.Simulation.TerrainCatalog.GroundPhonePath, game) && In(DealOrForce.Simulation.TerrainCatalog.GroundColorPath, game),
                "the game's ground has a copy for a phone beside its pair");
            DealOrForce.Simulation.TerrainCatalog.ApplyDirectory(ownPair, errors);
            Check(DealOrForce.Simulation.TerrainCatalog.GroundPhonePath.Length == 0 && In(DealOrForce.Simulation.TerrainCatalog.GroundColorPath, ownPair),
                "a mod with its own pair and no copy leaves a phone on the old ground, and the desktop on the mod's pair");
            DealOrForce.Simulation.TerrainCatalog.ApplyDirectory(game, errors);
            DealOrForce.Simulation.TerrainCatalog.ApplyDirectory(ownLand, errors);
            Check(DealOrForce.Simulation.TerrainCatalog.GroundPhonePath.Length == 0 && DealOrForce.Simulation.TerrainCatalog.GroundColorPath.Length == 0,
                "a mod with land of its own and no ground is drawn the old way everywhere");
            DealOrForce.Simulation.TerrainCatalog.ApplyDirectory(phoneOnly, errors);
            Check(In(DealOrForce.Simulation.TerrainCatalog.GroundPhonePath, phoneOnly) && DealOrForce.Simulation.TerrainCatalog.GroundColorPath.Length == 0,
                "a build that carries only the phone's copy still finds it");
        }
        finally
        {
            DealOrForce.Simulation.TerrainCatalog.ResetCatalog();
            Directory.Delete(folder, recursive: true);
        }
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
