using System;
using System.Threading.Tasks;

namespace DealOrForce;

/// <summary>
/// The two block formats the world-sized ground pictures are kept in on a desktop card, made as they
/// load: BC4 for the baked light (half a byte a texel) and BC7 mode 6 for the ground's colour (one byte).
/// Uncompressed the pair is about 350 MB of video memory with its mipmaps; like this it is about 130 MB.
/// Plain files stay plain, so a mod replaces a picture without any tool. Engine-free, so it is tested.
/// </summary>
public static class BlockCompression
{
    private static readonly int[] Weights4 = { 0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64 };

    /// <summary>The engine counts mips of the picture itself, down to one texel; a small one still takes a whole block.</summary>
    private const int SmallestSide = 1;

    /// <summary>Bytes of a whole mip chain down to one block, for a format of this many bytes a block.</summary>
    public static int ChainBytes(int width, int height, int blockBytes)
    {
        var total = 0;
        while (true)
        {
            total += (width + 3) / 4 * ((height + 3) / 4) * blockBytes;
            if (width == SmallestSide && height == SmallestSide) return total;
            width = Math.Max(SmallestSide, width >> 1);
            height = Math.Max(SmallestSide, height >> 1);
        }
    }

    /// <summary>One channel, every mip, BC4.</summary>
    public static byte[] Bc4Chain(byte[] pixels, int width, int height) => Bc4Chain(pixels, width, height, null);

    /// <summary>
    /// One channel, every mip, BC4. <paramref name="levels"/>, level 1 first, stand in for the
    /// averages wherever one of the right size is given (<see cref="GroundLightLevels"/>).
    /// </summary>
    public static byte[] Bc4Chain(byte[] pixels, int width, int height, byte[][] levels)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        if (width < 4 || height < 4 || pixels.Length < width * height) throw new ArgumentException("BC4 source size.");
        var result = new byte[ChainBytes(width, height, 8)];
        var at = 0;
        var level = pixels;
        for (var index = 0; ; index++)
        {
            at += Bc4Level(level, width, height, result, at);
            if (width == SmallestSide && height == SmallestSide) return result;
            level = Half(level, ref width, ref height, 1);
            if (levels is not null && index < levels.Length && levels[index] is { } given && given.Length == width * height)
                level = given;
        }
    }

    /// <summary>Three 8-bit channels, every mip, BC7 mode 6 (opaque).</summary>
    public static byte[] Bc7Chain(byte[] rgb, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(rgb);
        if (width < 4 || height < 4 || rgb.Length < width * height * 3) throw new ArgumentException("BC7 source size.");
        var result = new byte[ChainBytes(width, height, 16)];
        var at = 0;
        var level = rgb;
        while (true)
        {
            at += Bc7Level(level, width, height, result, at);
            if (width == SmallestSide && height == SmallestSide) return result;
            level = Half(level, ref width, ref height, 3);
        }
    }

    private static byte[] Half(byte[] source, ref int width, ref int height, int channels)
    {
        int w = width, h = height;
        int nw = Math.Max(SmallestSide, w >> 1), nh = Math.Max(SmallestSide, h >> 1);
        var target = new byte[nw * nh * channels];
        Parallel.For(0, nh, y =>
        {
            var y0 = Math.Min(y * 2, h - 1);
            var y1 = Math.Min(y * 2 + 1, h - 1);
            for (var x = 0; x < nw; x++)
            {
                var x0 = Math.Min(x * 2, w - 1);
                var x1 = Math.Min(x * 2 + 1, w - 1);
                for (var c = 0; c < channels; c++)
                    target[(y * nw + x) * channels + c] = (byte)((source[(y0 * w + x0) * channels + c] +
                        source[(y0 * w + x1) * channels + c] + source[(y1 * w + x0) * channels + c] +
                        source[(y1 * w + x1) * channels + c] + 2) >> 2);
            }
        });
        width = nw;
        height = nh;
        return target;
    }

    private static int Bc4Level(byte[] source, int width, int height, byte[] target, int offset)
    {
        int bw = (width + 3) / 4, bh = (height + 3) / 4;
        Parallel.For(0, bh, by =>
        {
            Span<byte> texels = stackalloc byte[16];
            for (var bx = 0; bx < bw; bx++)
            {
                byte low = 255, high = 0;
                for (var i = 0; i < 16; i++)
                {
                    var x = Math.Min(bx * 4 + (i & 3), width - 1);
                    var y = Math.Min(by * 4 + (i >> 2), height - 1);
                    var v = source[y * width + x];
                    texels[i] = v;
                    if (v < low) low = v;
                    if (v > high) high = v;
                }
                var at = offset + (by * bw + bx) * 8;
                target[at] = high;
                target[at + 1] = low;
                ulong bits = 0;
                if (high > low)
                {
                    var span = high - low;
                    for (var i = 0; i < 16; i++)
                    {
                        // Seven steps from the high end to the low one; codes 0 and 1 are the ends.
                        var step = ((high - texels[i]) * 14 + span) / (span * 2);
                        var code = step == 0 ? 0 : step >= 7 ? 1 : step + 1;
                        bits |= (ulong)code << (i * 3);
                    }
                }
                for (var i = 0; i < 6; i++) target[at + 2 + i] = (byte)(bits >> (i * 8));
            }
        });
        return bw * bh * 8;
    }

    private static int Bc7Level(byte[] source, int width, int height, byte[] target, int offset)
    {
        int bw = (width + 3) / 4, bh = (height + 3) / 4;
        Parallel.For(0, bh, by =>
        {
            Span<int> texels = stackalloc int[48];
            Span<int> codes = stackalloc int[16];
            for (var bx = 0; bx < bw; bx++)
            {
                for (var i = 0; i < 16; i++)
                {
                    var x = Math.Min(bx * 4 + (i & 3), width - 1);
                    var y = Math.Min(by * 4 + (i >> 2), height - 1);
                    for (var c = 0; c < 3; c++) texels[i * 3 + c] = source[(y * width + x) * 3 + c];
                }
                EncodeMode6(texels, codes, out var low, out var high);
                Write(target.AsSpan(offset + (by * bw + bx) * 16, 16), codes, low, high);
            }
        });
        return bw * bh * 16;
    }

    private static void EncodeMode6(Span<int> texels, Span<int> codes, out (int R, int G, int B) low, out (int R, int G, int B) high)
    {
        float mr = 0, mg = 0, mb = 0;
        for (var i = 0; i < 16; i++) { mr += texels[i * 3]; mg += texels[i * 3 + 1]; mb += texels[i * 3 + 2]; }
        mr /= 16; mg /= 16; mb /= 16;
        float rr = 0, gg = 0, bb = 0, rg = 0, rb = 0, gb = 0;
        for (var i = 0; i < 16; i++)
        {
            float r = texels[i * 3] - mr, g = texels[i * 3 + 1] - mg, b = texels[i * 3 + 2] - mb;
            rr += r * r; gg += g * g; bb += b * b; rg += r * g; rb += r * b; gb += g * b;
        }
        // The block's main direction of colour, by a few steps of power iteration.
        float ax = 0.577f, ay = 0.577f, az = 0.577f;
        for (var k = 0; k < 4; k++)
        {
            float nx = rr * ax + rg * ay + rb * az, ny = rg * ax + gg * ay + gb * az, nz = rb * ax + gb * ay + bb * az;
            var length = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
            if (length < 1e-4f) break;
            ax = nx / length; ay = ny / length; az = nz / length;
        }
        float min = float.MaxValue, max = float.MinValue;
        for (var i = 0; i < 16; i++)
        {
            var t = (texels[i * 3] - mr) * ax + (texels[i * 3 + 1] - mg) * ay + (texels[i * 3 + 2] - mb) * az;
            if (t < min) min = t;
            if (t > max) max = t;
        }
        low = (Seven(mr + ax * min), Seven(mg + ay * min), Seven(mb + az * min));
        high = (Seven(mr + ax * max), Seven(mg + ay * max), Seven(mb + az * max));
        int lr = low.R * 2 + 1, lg = low.G * 2 + 1, lb = low.B * 2 + 1;
        int dr = high.R * 2 + 1 - lr, dg = high.G * 2 + 1 - lg, db = high.B * 2 + 1 - lb;
        var squared = dr * dr + dg * dg + db * db;
        for (var i = 0; i < 16; i++)
        {
            if (squared == 0) { codes[i] = 0; continue; }
            var dot = (texels[i * 3] - lr) * dr + (texels[i * 3 + 1] - lg) * dg + (texels[i * 3 + 2] - lb) * db;
            codes[i] = Math.Clamp((dot * 30 + squared) / (squared * 2), 0, 15);
        }
        if (codes[0] < 8) return;
        // The first code has three bits only: turn the line round instead.
        (low, high) = (high, low);
        for (var i = 0; i < 16; i++) codes[i] = 15 - codes[i];

        static int Seven(float value) => Math.Clamp((int)MathF.Round((value - 1f) * 0.5f), 0, 127);
    }

    private static void Write(Span<byte> block, Span<int> codes, (int R, int G, int B) low, (int R, int G, int B) high)
    {
        UInt128 bits = (UInt128)0x40;
        var at = 7;
        Put(ref bits, low.R, 7); Put(ref bits, high.R, 7);
        Put(ref bits, low.G, 7); Put(ref bits, high.G, 7);
        Put(ref bits, low.B, 7); Put(ref bits, high.B, 7);
        Put(ref bits, 127, 7); Put(ref bits, 127, 7);
        Put(ref bits, 1, 1); Put(ref bits, 1, 1);
        Put(ref bits, codes[0], 3);
        for (var i = 1; i < 16; i++) Put(ref bits, codes[i], 4);
        for (var i = 0; i < 16; i++) block[i] = (byte)(bits >> (i * 8));

        void Put(ref UInt128 into, int value, int count)
        {
            into |= (UInt128)(uint)value << at;
            at += count;
        }
    }

    /// <summary>One texel of a BC4 block, for tests.</summary>
    public static int DecodeBc4(ReadOnlySpan<byte> block, int index)
    {
        ulong bits = 0;
        for (var i = 0; i < 6; i++) bits |= (ulong)block[2 + i] << (i * 8);
        var code = (int)(bits >> (index * 3)) & 7;
        int a = block[0], b = block[1];
        if (code == 0) return a;
        if (code == 1) return b;
        return a > b ? ((8 - code) * a + (code - 1) * b + 3) / 7 : code < 6 ? ((6 - code) * a + (code - 1) * b + 2) / 5 : code == 6 ? 0 : 255;
    }

    /// <summary>One texel of a BC7 mode 6 block, for tests.</summary>
    public static (int R, int G, int B, int A) DecodeBc7Mode6(ReadOnlySpan<byte> block, int index)
    {
        UInt128 bits = 0;
        for (var i = 0; i < 16; i++) bits |= (UInt128)block[i] << (i * 8);
        if ((int)(bits & 0x7F) != 0x40) throw new InvalidOperationException("Not a mode 6 block.");
        var at = 7;
        Span<int> e = stackalloc int[8];
        for (var i = 0; i < 8; i++) e[i] = Take(7);
        int p0 = Take(1), p1 = Take(1);
        var code = 0;
        for (var i = 0; i <= index; i++) code = Take(i == 0 ? 3 : 4);
        var w = Weights4[code];
        return (Mix(e[0], e[1]), Mix(e[2], e[3]), Mix(e[4], e[5]), Mix(e[6], e[7]));

        int Mix(int low, int high) => ((64 - w) * (low * 2 + p0) + w * (high * 2 + p1) + 32) >> 6;
        int Take(int count)
        {
            var value = (int)((bits >> at) & (((UInt128)1 << count) - 1));
            at += count;
            return value;
        }
    }
}
