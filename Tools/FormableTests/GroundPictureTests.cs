using System;
using System.IO;
using DealOrForce;

/// <summary>The block encoders the ground pictures are packed with, and the shader's contract with them.</summary>
public static class GroundPictureTests
{
    private static int _passed;

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("ground pictures: " + label);
        _passed++;
        Console.WriteLine("PASS ground pictures: " + label);
    }

    [TestSuite("--ground-pictures-only", IncludeInDefaultRun = true,
        Description = "BC4 and BC7 encoders of the baked ground, and the shader's fallback without it")]
    public static void Run()
    {
        _passed = 0;
        const int w = 64, h = 32;
        var grey = new byte[w * h];
        var rgb = new byte[w * h * 3];
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            grey[y * w + x] = (byte)(128 + 80 * Math.Sin(x * 0.21) * Math.Cos(y * 0.17));
            rgb[(y * w + x) * 3] = (byte)(90 + 60 * Math.Sin(x * 0.11 + y * 0.05));
            rgb[(y * w + x) * 3 + 1] = (byte)(110 + 50 * Math.Sin(x * 0.09 + y * 0.07));
            rgb[(y * w + x) * 3 + 2] = (byte)(70 + 40 * Math.Sin(x * 0.10 + y * 0.06));
        }
        var bc4 = BlockCompression.Bc4Chain(grey, w, h);
        var bc7 = BlockCompression.Bc7Chain(rgb, w, h);
        // 64x32, 32x16, 16x8, 8x4, 4x2, 2x1, 1x1: the engine counts down to one texel, a block each.
        Check(bc4.Length == (16 * 8 + 8 * 4 + 4 * 2 + 2 * 1 + 3) * 8, "a BC4 chain is as long as the engine reads it");
        Check(bc7.Length == (16 * 8 + 8 * 4 + 4 * 2 + 2 * 1 + 3) * 16, "a BC7 chain is as long as the engine reads it");
        int worst4 = 0, worst7 = 0;
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var block = y / 4 * (w / 4) + x / 4;
            var index = (y & 3) * 4 + (x & 3);
            worst4 = Math.Max(worst4, Math.Abs(BlockCompression.DecodeBc4(bc4.AsSpan(block * 8, 8), index) - grey[y * w + x]));
            var (r, g, b, a) = BlockCompression.DecodeBc7Mode6(bc7.AsSpan(block * 16, 16), index);
            if (a != 255) throw new Exception("ground pictures: an opaque texel lost its opacity");
            worst7 = Math.Max(worst7, Math.Max(Math.Abs(r - rgb[(y * w + x) * 3]),
                Math.Max(Math.Abs(g - rgb[(y * w + x) * 3 + 1]), Math.Abs(b - rgb[(y * w + x) * 3 + 2]))));
        }
        Check(worst4 <= 6, $"BC4 keeps light within a few steps of its source (worst {worst4})");
        Check(worst7 <= 14, $"BC7 keeps ground colour close to its source (worst {worst7})");

        var flat = new byte[16 * 16 * 3];
        Array.Fill(flat, (byte)137);
        var one = BlockCompression.DecodeBc7Mode6(BlockCompression.Bc7Chain(flat, 16, 16).AsSpan(0, 16), 5);
        Check(Math.Abs(one.R - 137) <= 1 && Math.Abs(one.G - 137) <= 1 && Math.Abs(one.B - 137) <= 1, "a flat block stays flat");

        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "game", "shaders", "globe_map.gdshader")))
            root = Path.GetDirectoryName(root);
        var shader = File.ReadAllText(Path.Combine(root, "game", "shaders", "globe_map.gdshader")).Replace("\r\n", "\n");
        Check(shader.Contains("uniform float ground_ready = 0.0;", StringComparison.Ordinal),
            "without the baked pictures the map keeps its old ground");
        var packed = PackedMapShader.Build(shader);
        Check(!packed.Contains("sampler2D relief_light", StringComparison.Ordinal) &&
              packed.Contains("return vec2(0.625, 1.0);", StringComparison.Ordinal),
            "the packed phone shader takes no new texture unit for the light");
        Console.WriteLine($"ground pictures: {_passed} PASS");
    }
}
