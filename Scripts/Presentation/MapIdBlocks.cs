using System;
using System.Threading.Tasks;

namespace DealOrForce;

/// <summary>
/// Marks, on the phone's copy of the country raster, the places where a boundary cannot be near.
///
/// The map shader rebuilds every boundary from the four by four cells around a pixel: sixteen reads
/// for the country, more for the province, and over nine tenths of the world all sixteen say the
/// same thing. Whether they do is known when the raster is made, so it is written into the two bits
/// a country number never uses, and the shader takes one read instead (id_block in globe_map.gdshader,
/// PackedMapShader). What is drawn does not change: a marked block is one whose rebuild would have
/// answered "inland".
/// </summary>
public static class MapIdBlocks
{
    /// <summary>MapBorders.Unowned: land no state holds. The one number above <see cref="Largest"/> a raster may carry.</summary>
    public const ushort Unowned = ushort.MaxValue;

    /// <summary>Fourteen bits are left for the country, and the last of their values stands for <see cref="Unowned"/>.</summary>
    public const ushort Largest = 0x3FFE;

    private const byte SameNation = 1, SameEverything = 2;

    /// <summary>
    /// Marks <paramref name="nations"/> in place (two bytes a cell, low first). False, and untouched, when
    /// the rasters do not match or a country number needs the bits: the shader then rebuilds everywhere.
    /// </summary>
    public static bool Mark(byte[] regions, byte[] provinces, byte[] nations, int width, int height)
    {
        if (!Fit(regions, provinces, nations, width, height)) return false;
        for (var i = 0; i < nations.Length; i += 2)
        {
            var id = (ushort)(nations[i] | (nations[i + 1] << 8));
            if (id > Largest && id != Unowned) return false;
        }
        Find(regions, provinces, nations, width, height, (cell, marks) =>
            // Unowned keeps its low byte and loses the two bits, which is the number above Largest.
            nations[cell * 2 + 1] = (byte)((nations[cell * 2 + 1] & 0x3F) | ((marks & SameEverything) != 0 ? 0x80 : (marks & SameNation) != 0 ? 0x40 : 0)));
        return true;
    }

    /// <summary>
    /// The same marks as a layer of their own, a byte a cell - 0, 128 for one country, 255 for one province - for a
    /// computer, whose country raster is read by more than the one shader. Null when the rasters do not match.
    /// </summary>
    public static byte[] Layer(byte[] regions, byte[] provinces, byte[] nations, int width, int height)
    {
        if (!Fit(regions, provinces, nations, width, height)) return null;
        var layer = new byte[width * height];
        Find(regions, provinces, nations, width, height, (cell, marks) =>
            layer[cell] = (marks & SameEverything) != 0 ? (byte)255 : (marks & SameNation) != 0 ? (byte)128 : (byte)0);
        return layer;
    }

    private static bool Fit(byte[] regions, byte[] provinces, byte[] nations, int width, int height)
    {
        if (regions is null || provinces is null || nations is null || width < 4 || height < 4) return false;
        var bytes = width * height * 2;
        return regions.Length == bytes && provinces.Length == bytes && nations.Length == bytes;
    }

    private static void Find(byte[] regions, byte[] provinces, byte[] nations, int width, int height, Action<int, int> found)
    {
        // First what each cell shares with the three after it, then nine of those answers are the block.
        var shared = new byte[width * height];
        Parallel.For(0, height - 1, y =>
        {
            for (var x = 0; x < width; x++)
            {
                var right = x + 1 == width ? 0 : x + 1;
                int a = y * width + x, b = y * width + right, c = a + width, d = b + width;
                if (!Same(nations, a, b, c, d)) continue;
                shared[a] = Same(provinces, a, b, c, d) && Same(regions, a, b, c, d) ? (byte)(SameNation | SameEverything) : SameNation;
            }
        });
        Parallel.For(0, height, y =>
        {
            for (var x = 0; x < width; x++)
            {
                var marks = 0;
                // A block that reaches over a pole has no fourth row: never marked.
                if (y >= 1 && y + 2 < height)
                {
                    var left = x == 0 ? width - 1 : x - 1;
                    var right = x + 1 == width ? 0 : x + 1;
                    marks = SameNation | SameEverything;
                    for (var row = (y - 1) * width; row <= (y + 1) * width; row += width)
                        marks &= shared[row + left] & shared[row + x] & shared[row + right];
                }
                found(y * width + x, marks);
            }
        });
    }

    private const string NothingKnown = "vec2 id_block(vec2 cell, vec2 size) { return vec2(0.0); }";

    /// <summary>
    /// Computes the reduced (~1 MB) quantized R8 block marks directly from <paramref name="provinces"/>
    /// plus compact province lookup tables without ever allocating full-res region or nation rasters.
    /// Every coarse block is 255 iff every source 4x4 window inside it shares one province, 128 iff
    /// every source window shares one initial nation, and 0 otherwise.
    /// </summary>
    public static byte[] ReducedLayerFromProvinces(
        byte[] provinces,
        ushort[] provinceToRegion,
        ushort[] provinceToNation,
        int width,
        int height,
        int blockScale,
        out int blockWidth,
        out int blockHeight)
    {
        blockScale = Math.Max(1, blockScale);
        blockWidth = Math.Max(1, width / blockScale);
        blockHeight = Math.Max(1, height / blockScale);
        if (provinces is null || provinceToRegion is null || provinceToNation is null ||
            width < 4 || height < 4 || provinces.Length != width * height * 2)
            return null;

        var shared = new byte[width * height];
        Parallel.For(0, height - 1, y =>
        {
            var row = y * width;
            var nextRow = (y + 1) * width;
            for (var x = 0; x < width; x++)
            {
                var right = x + 1 == width ? 0 : x + 1;
                var pa = ReadProv(provinces, row + x);
                var pb = ReadProv(provinces, row + right);
                var pc = ReadProv(provinces, nextRow + x);
                var pd = ReadProv(provinces, nextRow + right);
                if (pa == pb && pa == pc && pa == pd)
                {
                    shared[row + x] = SameNation | SameEverything;
                    continue;
                }
                var na = pa < provinceToNation.Length ? provinceToNation[pa] : (ushort)0;
                var nb = pb < provinceToNation.Length ? provinceToNation[pb] : (ushort)0;
                var nc = pc < provinceToNation.Length ? provinceToNation[pc] : (ushort)0;
                var nd = pd < provinceToNation.Length ? provinceToNation[pd] : (ushort)0;
                if (na != nb || na != nc || na != nd) continue;

                var ra = pa < provinceToRegion.Length ? provinceToRegion[pa] : (ushort)0;
                var rb = pb < provinceToRegion.Length ? provinceToRegion[pb] : (ushort)0;
                var rc = pc < provinceToRegion.Length ? provinceToRegion[pc] : (ushort)0;
                var rd = pd < provinceToRegion.Length ? provinceToRegion[pd] : (ushort)0;
                shared[row + x] = ra == rb && ra == rc && ra == rd ? (byte)(SameNation | SameEverything) : SameNation;
            }
        });

        var blocks = new byte[blockWidth * blockHeight];
        var bW = blockWidth;
        Parallel.For(0, blockHeight, by =>
        {
            var y0 = by * blockScale;
            var y1 = Math.Min(height, y0 + blockScale);
            for (var bx = 0; bx < bW; bx++)
            {
                var x0 = bx * blockScale;
                var x1 = Math.Min(width, x0 + blockScale);
                var combined = SameNation | SameEverything;
                for (var y = y0; y < y1 && combined != 0; y++)
                {
                    if (y < 1 || y + 2 >= height) { combined = 0; break; }
                    for (var x = x0; x < x1 && combined != 0; x++)
                    {
                        var left = x == 0 ? width - 1 : x - 1;
                        var right = x + 1 == width ? 0 : x + 1;
                        for (var ry = y - 1; ry <= y + 1; ry++)
                        {
                            var r = ry * width;
                            combined &= shared[r + left] & shared[r + x] & shared[r + right];
                        }
                    }
                }
                blocks[by * bW + bx] = (combined & SameEverything) != 0 ? (byte)255
                    : (combined & SameNation) != 0 ? (byte)128 : (byte)0;
            }
        });
        return blocks;
    }

    private static ushort ReadProv(byte[] provinces, int cell)
    {
        var off = cell * 2;
        return (ushort)(provinces[off] | (provinces[off + 1] << 8));
    }

    /// <summary>The full map's program reading reduced <see cref="Layer"/>; a program without the line is left as it is.</summary>
    public static string ReadLayer(string code)
    {
        var at = code?.IndexOf(NothingKnown, StringComparison.Ordinal) ?? -1;
        return at < 0 ? code : code[..at] + @"uniform sampler2D id_block_map : filter_nearest, repeat_disable;
uniform float id_block_ready = 0.0;
vec2 id_block(vec2 cell, vec2 size) {
    if (id_block_ready < 0.5) return vec2(0.0);
    float mark = texture(id_block_map, vec2(fract((cell.x + 0.5) / size.x), clamp((cell.y + 0.5) / size.y, 0.0, 1.0))).r;
    if (mark < 0.25) return vec2(0.0);
    return vec2(0.0, mark > 0.75 ? 2.0 : 1.0);
}" + code[(at + NothingKnown.Length)..];
    }

    /// <summary>
    /// Says in the spare byte of the moved-province table (RG the new owner, B whether it moved), at each
    /// country's own number, whether any province drawn as that country's has moved: 255 or 0.
    /// </summary>
    public static void MarkMoved(byte[] ownerIds, ushort[] paintedOwners)
    {
        for (var i = 3; i < ownerIds.Length; i += 4) ownerIds[i] = 0;
        if (paintedOwners is null) return;
        for (var province = 1; province < paintedOwners.Length && province * 4 + 3 < ownerIds.Length; province++)
            if (ownerIds[province * 4 + 2] != 0) ownerIds[paintedOwners[province] * 4 + 3] = 255;
    }

    /// <summary>What the shader reads back: the country, and 0 (nothing known), 1 (one country) or 2 (one province).</summary>
    public static (ushort Nation, int Block) Read(byte low, byte high)
    {
        var id = (ushort)(low | ((high & 0x3F) << 8));
        return (id == Largest + 1 ? Unowned : id, high >> 6);
    }

    private static bool Same(byte[] ids, int a, int b, int c, int d)
    {
        a *= 2; b *= 2; c *= 2; d *= 2;
        return ids[a] == ids[b] && ids[a + 1] == ids[b + 1] && ids[a] == ids[c] && ids[a + 1] == ids[c + 1] &&
               ids[a] == ids[d] && ids[a + 1] == ids[d + 1];
    }
}
