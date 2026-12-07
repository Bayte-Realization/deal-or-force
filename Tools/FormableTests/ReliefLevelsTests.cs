using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using DealOrForce;

/// <summary>
/// The relief seen from far away: the light's smaller levels lit at their own scale and put in place
/// of the averages, the one extra read that lays whole ranges over single ridges, and the builds of
/// the map that have no light to read it from.
/// </summary>
public static class ReliefLevelsTests
{
    [TestSuite("--relief-levels-only", Order = 2748, IncludeInDefaultRun = true,
        Description = "The relief's far light: levels lit at their own scale, the broad forms in the map shader, the strength setting")]
    public static void Run()
    {
        TheLevelsLieWhereTheBakePutThem();
        TheLevelsAreCutOutWhole();
        TheChainTakesTheLevelsGiven();
        TheMapReadsTheBroadFormsOnce();
        ABuildWithoutTheLightReadsNothing();
        ThePlayerOwnsTheStrength();
        TheShippedPictureFitsTheShippedLight();
    }

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new Exception("FAIL relief levels: " + what);
        Console.WriteLine("PASS relief levels: " + what);
    }

    private static string Root()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "game", "shaders", "globe_map.gdshader")))
            root = Path.GetDirectoryName(root);
        return root ?? throw new Exception("FAIL relief levels: the repository root was not found");
    }

    private static string Source(params string[] parts) => File.ReadAllText(Path.Combine(parts.Prepend(Root()).ToArray()));

    private static void TheLevelsLieWhereTheBakePutThem()
    {
        // The numbers bake_ground.py prints for the shipped light (far_layout): two languages, one sum.
        var boxes = GroundLightLevels.Layout(16200, 8100, out var width, out var height);
        Check(boxes.Length == 13 && width == 12168 && height == 4184, "the far light of a 16200x8100 light is thirteen levels in 12168x4184");
        Check(boxes[0] == new GroundLightLevels.Box(0, 0, 8100, 4050) && boxes[1] == new GroundLightLevels.Box(8112, 0, 4050, 2025) &&
              boxes[2] == new GroundLightLevels.Box(8112, 2040, 2025, 1012) && boxes[3] == new GroundLightLevels.Box(8112, 3064, 1012, 506) &&
              boxes[^1].Width == 1 && boxes[^1].Height == 1,
            "level 1 on the left, the rest in a column, halving as the card's chain does");
        var apart = true;
        for (var a = 0; a < boxes.Length; a++)
        {
            apart &= boxes[a].X % 8 == 0 && boxes[a].Y % 8 == 0 && boxes[a].X + boxes[a].Width <= width && boxes[a].Y + boxes[a].Height <= height;
            for (var b = a + 1; b < boxes.Length; b++)
                apart &= boxes[a].X + boxes[a].Width + 8 <= boxes[b].X || boxes[a].Y + boxes[a].Height + 8 <= boxes[b].Y ||
                         boxes[b].X + boxes[b].Width + 8 <= boxes[a].X || boxes[b].Y + boxes[b].Height + 8 <= boxes[a].Y;
        }
        Check(apart, "no JPEG block holds two levels: origins on eights, a gutter of eight between");
        Check(GroundLightLevels.Layout(1, 1, out var none, out _).Length == 0 && none == 0, "a light of one texel has no smaller level");
    }

    private static void TheLevelsAreCutOutWhole()
    {
        const int w = 64, h = 32;
        var boxes = GroundLightLevels.Layout(w, h, out var sheetWidth, out var sheetHeight);
        var sheet = new byte[sheetWidth * sheetHeight];
        for (var level = 0; level < boxes.Length; level++)
            for (var y = 0; y < boxes[level].Height; y++)
                for (var x = 0; x < boxes[level].Width; x++)
                    sheet[(boxes[level].Y + y) * sheetWidth + boxes[level].X + x] = (byte)(20 + level * 30 + (x + y) % 7);
        var levels = GroundLightLevels.Cut(sheet, sheetWidth, sheetHeight, w, h);
        var whole = levels is not null && levels.Length == boxes.Length;
        for (var level = 0; whole && level < boxes.Length; level++)
        {
            whole &= levels[level].Length == boxes[level].Width * boxes[level].Height;
            for (var y = 0; whole && y < boxes[level].Height; y++)
                for (var x = 0; x < boxes[level].Width; x++)
                    whole &= levels[level][y * boxes[level].Width + x] == (byte)(20 + level * 30 + (x + y) % 7);
        }
        Check(whole, "every level comes out of the picture texel for texel");
        Check(GroundLightLevels.Cut(sheet, sheetWidth, sheetHeight, w * 2, h * 2) is null &&
              GroundLightLevels.Cut(sheet, sheetWidth - 8, sheetHeight, w, h) is null && GroundLightLevels.Cut(null, 0, 0, w, h) is null,
            "a picture made for a light of another size is refused, and the light keeps its averages");
    }

    private static void TheChainTakesTheLevelsGiven()
    {
        const int w = 64, h = 32;
        var bright = Enumerable.Repeat((byte)200, w * h).ToArray();
        var levels = new[] { Enumerable.Repeat((byte)40, 32 * 16).ToArray(), new byte[5], Enumerable.Repeat((byte)90, 8 * 4).ToArray() };
        var chain = BlockCompression.Bc4Chain(bright, w, h, levels);
        var plain = BlockCompression.Bc4Chain(bright, w, h);
        int level1 = 16 * 8 * 8, level2 = level1 + 8 * 4 * 8, level3 = level2 + 4 * 2 * 8, level4 = level3 + 2 * 1 * 8;
        Check(chain.Length == plain.Length && plain.SequenceEqual(BlockCompression.Bc4Chain(bright, w, h, null)), "the chain is as long with levels given as without");
        Check(BlockCompression.DecodeBc4(chain.AsSpan(0, 8), 3) == 200 && BlockCompression.DecodeBc4(chain.AsSpan(level1, 8), 3) == 40 &&
              BlockCompression.DecodeBc4(plain.AsSpan(level1, 8), 3) == 200,
            "the level given stands where the average stood, and the light itself is untouched");
        // A level of the wrong size is left out and the average is taken of the level above - the one given.
        Check(BlockCompression.DecodeBc4(chain.AsSpan(level2, 8), 0) == 40 && BlockCompression.DecodeBc4(chain.AsSpan(level3, 8), 0) == 90 &&
              BlockCompression.DecodeBc4(chain.AsSpan(level4, 8), 0) == 90,
            "a level of the wrong size is averaged instead, and past the last one given the chain averages on");
    }

    private static void TheMapReadsTheBroadFormsOnce()
    {
        var full = Source("game", "shaders", "globe_map.gdshader");
        Check(Regex.Matches(full, Regex.Escape(PhoneMapShader.BodySignature)).Count == 1 &&
              Regex.Matches(full, @"relief_body_at\(").Count == 2, "the broad forms are one function, called from one place");
        Check(full.Contains("uniform float relief_body = 0.0;", StringComparison.Ordinal) &&
              Regex.IsMatch(full, @"if \(relief_body > 0\.001 && political\.a > 0\.001\)\s+ground_body = \(relief_body_at\(UV, uv_fwidth\) - 1\.0\) \* relief_body \* mix\(1\.35, 1\.0, province_detail\);"),
            "a material nobody configured, and the sea, do not read them at all");
        Check(Regex.Matches(full, @"textureLod\(relief_light, uv, max\(").Count == 1 && full.Contains("+ 2.0, finest)", StringComparison.Ordinal),
            "they are one read of the same light from a smaller level, never finer than the forms are");
        Check(full.Contains("+ ground_body * (1.0 - 0.4 * paper_mix)) * clamp(relief_shading / 0.55, 0.0, 2.4);", StringComparison.Ordinal) &&
              full.Contains("lit = 1.0 - 0.62 * tanh(max(1.0 - lit, 0.0) / 0.62) + max(lit - 1.0, 0.0);", StringComparison.Ordinal),
            "they are added to the light the country's tint is seen in, the relief strength scales both, and no shade hides the tint");
        var baked = PackedMapShader.Build(MapColorSpaceShader.Build(full), holes: false, phone: true, phoneGround: true);
        Check(Regex.Matches(baked, @"uniform\s+sampler\w+\s+").Count == PackedMapShader.TextureUnits &&
              Regex.Matches(baked, @"texture(?:Lod)?\(relief_light,").Count == 2,
            "a phone with the baked ground reads the light twice and still binds twelve textures");
    }

    private static void ABuildWithoutTheLightReadsNothing()
    {
        var full = Source("game", "shaders", "globe_map.gdshader");
        foreach (var (name, built) in new[] {
                     ("the desktop's packed map", PackedMapShader.Build(full)),
                     ("a phone on the old ground", PackedMapShader.Build(full, holes: false, phone: true)) })
            Check(built.Contains(PhoneMapShader.BodySignature + " return 1.0; }", StringComparison.Ordinal) &&
                  !Regex.IsMatch(built, @"(?<!\w)relief_light(?!\w)") &&
                  Regex.Matches(built, @"uniform\s+sampler\w+\s+").Count == PackedMapShader.TextureUnits,
                name + " has no light, so the broad forms are a constant there");
    }

    private static void ThePlayerOwnsTheStrength()
    {
        var settings = Source("game", "common", "settings", "12_map_style.json");
        Check(Regex.IsMatch(settings, @"""map_relief_strength"": \{\s*""category"": ""map_style"", ""order"": 319, ""kind"": ""slider""") &&
              Regex.IsMatch(settings, @"Relief strength[\s\S]*?""minimum"": 0, ""maximum"": 2, ""step"": 0\.05, ""default"": 1, ""unit"": ""percent"""),
            "relief strength is a slider from none to double, at the designed look by default");
        string style = Source("Scripts", "gfx", "GlobeVisualStyle.cs"), apply = Source("Scripts", "ui", "SettingsApply.cs");
        Check(style.Contains("public const string ReliefStrengthSetting = \"map_relief_strength\";", StringComparison.Ordinal) &&
              style.Contains("TerrainCatalog.ReliefShading * relief * strength, 0f, 1.35f)", StringComparison.Ordinal) &&
              style.Contains("SetShaderParameter(\"relief_body\", strength > 0f ? ReliefBody : 0f);", StringComparison.Ordinal) &&
              Source("Scripts", "ui", "Console", "ConsoleDebugCommands.cs").Contains("add(\"relief\", \"MAP\", \"relief [0..200]\",", StringComparison.Ordinal) &&
              apply.Contains("case GlobePresentation.ReliefStrengthSetting:", StringComparison.Ordinal),
            "the slider scales the relief of every look, is applied the moment it moves, and at nought the map reads no broad forms");
        Check(style.Contains("SettingsCatalog.Of(ReliefStrengthSetting) is null ? 1f", StringComparison.Ordinal),
            "a content pack older than the setting keeps the designed strength");
        foreach (var language in new[] { "english", "russian" })
            Check(Source("game", "localization", language, "324_map_style.json").Contains("\"Relief strength\":", StringComparison.Ordinal),
                "the setting has a name in " + language);
    }

    private static void TheShippedPictureFitsTheShippedLight()
    {
        var folder = Path.Combine(Root(), "game", "map_data", "ground");
        string light = Path.Combine(folder, "ground_light.jpg"), far = Path.Combine(folder, GroundLightLevels.FileStem + ".jpg");
        Check(File.Exists(light) && File.Exists(far), "the far light lies beside the light it was made for");
        var (lightWidth, lightHeight) = JpegSize(light);
        var (farWidth, farHeight) = JpegSize(far);
        GroundLightLevels.Layout(lightWidth & ~3, lightHeight & ~3, out var wantWidth, out var wantHeight);
        Check(farWidth == wantWidth && farHeight == wantHeight,
            $"and is the size the game cuts its levels from ({farWidth}x{farHeight} for a light of {lightWidth}x{lightHeight})");
        Check(Source("Scripts", "gfx", "GlobeTerrain.cs").Contains("BlockCompression.Bc4Chain(plain, width, height, FarLightLevels(width, height))", StringComparison.Ordinal) &&
              Source("Scripts", "Simulation", "TerrainCatalog.cs").Contains("GroundLightLevels.FileStem", StringComparison.Ordinal),
            "the desktop packs them into the light's chain as it loads");
    }

    /// <summary>The size a JPEG says it has, from its frame header.</summary>
    private static (int Width, int Height) JpegSize(string path)
    {
        using var stream = File.OpenRead(path);
        var head = new byte[2];
        if (stream.Read(head, 0, 2) != 2 || head[0] != 0xFF || head[1] != 0xD8) throw new Exception("FAIL relief levels: not a JPEG: " + path);
        var segment = new byte[7];
        while (stream.Read(segment, 0, 4) == 4 && segment[0] == 0xFF)
        {
            int marker = segment[1], length = (segment[2] << 8) | segment[3];
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                if (stream.Read(segment, 0, 5) != 5) break;
                return ((segment[3] << 8) | segment[4], (segment[1] << 8) | segment[2]);
            }
            stream.Seek(length - 2, SeekOrigin.Current);
        }
        throw new Exception("FAIL relief levels: no frame header in " + path);
    }
}
