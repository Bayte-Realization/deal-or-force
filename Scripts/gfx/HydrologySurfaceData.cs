using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce;

/// <summary>Renderer-only shoreline distances. Never fed back into movement or ownership.</summary>
public static class HydrologySurfaceData
{
    internal const int RiverTileSide = 32;
    private const int AtlasWidth = 2048;
    private const int AtlasColumns = AtlasWidth / RiverTileSide;
    private const int TileBytes = RiverTileSide * RiverTileSide * 4;
    private const int TilesPerPage = 16; // 64 KiB, below the large-object threshold

    internal static readonly HydrologyProjection MobileCache = new(ReadHalfLake, ReadRiverAtlas);

    /// <summary>Same 2x2 filter as the full raster path. Only two source rows are live.</summary>
    private static byte[] ReadHalfLake(Stream input, int width, int height)
    {
        var rows = new byte[checked(width * 2)];
        var pixels = new byte[checked(width / 2 * (height / 2))];
        var write = 0;
        for (var y = 0; y < height; y += 2)
        {
            input.ReadExactly(rows);
            for (var x = 0; x < width; x += 2)
            {
                var sum = rows[x] + rows[x + 1] + rows[width + x] + rows[width + x + 1];
                pixels[write++] = (byte)((sum + 2) >> 2);
            }
        }
        return pixels;
    }

    /// <summary>Pack only tiles containing river samples. The header maps source tiles
    /// to one-based atlas indices in little-endian RG. Zero means dry land.</summary>
    internal static CachedRiverAtlas? PackRiverCentreline(byte[] source, int width, int height)
    {
        if (source is null || width <= 0 || height <= 0 || source.Length != (long)width * height * 4)
            return null;
        return BuildRiverAtlas(width, height, source, null);
    }

    private static CachedRiverAtlas? ReadRiverAtlas(Stream input, int width, int height) =>
        BuildRiverAtlas(width, height, null, input);

    // In-memory and compressed sources share wet-tile detection, numbering and layout.
    // Deflate cannot seek back to a tile when the final height becomes known. Hold one
    // band of rows, keeping wet tiles in small pages until the exact atlas can be allocated.
    private static CachedRiverAtlas? BuildRiverAtlas(int width, int height, byte[] source, Stream input,
        List<RiverStroke>[] strokes = null)
    {
        var columns = (width - 1) / RiverTileSide + 1;
        var rows = (height - 1) / RiverTileSide + 1;
        var tileCount = columns * rows;
        var maxSide = Math.Max(width, height);
        if (tileCount > ushort.MaxValue || maxSide < AtlasWidth) return null;
        var headerRows = (tileCount + AtlasWidth - 1) / AtlasWidth;
        var sourceBytes = checked(width * height * 4);
        var maxHeight = Math.Min(maxSide, (sourceBytes - 1) / (AtlasWidth * 4));
        if (maxHeight < headerRows) return null;
        var maxTiles = (maxHeight - headerRows) / RiverTileSide * AtlasColumns;
        var stride = width * 4;
        var wetTiles = new List<int>();
        byte[][] band = null;
        float[][] distances = null;
        List<byte[]> pages = null;
        if (source is null)
        {
            // Unusually dense maps go through the full reader before staging
            // more than 16 MiB. They still use the same atlas decision below.
            maxTiles = Math.Min(maxTiles, 16 * 1024 * 1024 / TileBytes);
            band = new byte[Math.Min(RiverTileSide, height)][];
            for (var row = 0; row < band.Length; row++) band[row] = new byte[stride];
            if (strokes is not null)
            {
                distances = new float[band.Length][];
                for (var row = 0; row < band.Length; row++) distances[row] = new float[width];
            }
            pages = new List<byte[]>();
        }

        for (var ty = 0; ty < rows; ty++)
        {
            var top = ty * RiverTileSide;
            var tileHeight = Math.Min(RiverTileSide, height - top);
            if (input is not null)
                for (var y = 0; y < tileHeight; y++) input.ReadExactly(band[y]);
            else if (strokes is not null)
            {
                if (strokes[ty] is not { } batch) continue;
                for (var y = 0; y < tileHeight; y++)
                {
                    ClearRiverRow(band[y]);
                    Array.Fill(distances[y], float.MaxValue);
                }
                foreach (var stroke in batch)
                    DrawStroke(stroke, width, height, null, null, top, band, distances);
            }
            for (var tx = 0; tx < columns; tx++)
            {
                var left = tx * RiverTileSide;
                var rowBytes = Math.Min(RiverTileSide, width - left) * 4;
                var wet = false;
                for (var y = 0; y < tileHeight && !wet; y++)
                {
                    var bytes = source ?? band[y];
                    var start = (source is null ? 0 : (top + y) * stride) + left * 4;
                    for (var at = start + 2; at < start + rowBytes; at += 4)
                        if (bytes[at] != 0) { wet = true; break; }
                }
                if (!wet) continue;
                if (wetTiles.Count == maxTiles) return null;
                var index = wetTiles.Count;
                wetTiles.Add(ty * columns + tx);
                if (pages is null) continue;
                var slot = index % TilesPerPage;
                if (slot == 0) pages.Add(new byte[TilesPerPage * TileBytes]);
                for (var y = 0; y < tileHeight; y++)
                    Buffer.BlockCopy(band[y], left * 4, pages[^1], slot * TileBytes + y * RiverTileSide * 4, rowBytes);
            }
        }

        var atlasHeight = headerRows + (wetTiles.Count + AtlasColumns - 1) / AtlasColumns * RiverTileSide;
        var pixels = new byte[AtlasWidth * atlasHeight * 4];
        for (var index = 0; index < wetTiles.Count; index++)
        {
            var tile = wetTiles[index];
            var ordinal = index + 1;
            pixels[tile * 4] = (byte)ordinal;
            pixels[tile * 4 + 1] = (byte)(ordinal >> 8);
            var sourceX = tile % columns * RiverTileSide;
            var sourceY = tile / columns * RiverTileSide;
            var targetX = index % AtlasColumns * RiverTileSide;
            var targetY = headerRows + index / AtlasColumns * RiverTileSide;
            var rowBytes = Math.Min(width - sourceX, RiverTileSide) * 4;
            var tileHeight = Math.Min(height - sourceY, RiverTileSide);
            var from = pages is null ? source : pages[index / TilesPerPage];
            var start = pages is null ? sourceY * stride + sourceX * 4 : index % TilesPerPage * TileBytes;
            var pitch = pages is null ? stride : RiverTileSide * 4;
            for (var y = 0; y < tileHeight; y++)
                Buffer.BlockCopy(from, start + y * pitch, pixels, ((targetY + y) * AtlasWidth + targetX) * 4, rowBytes);
        }
        return new CachedRiverAtlas(pixels, AtlasWidth, atlasHeight, headerRows);
    }

    /// <summary>
    /// Compact 1-channel R8 lake signed-distance field (128 = shore, 16 steps/texel) saving 47.5 MiB VRAM
    /// vs RGB8 at 5760x2880 (rivers render from <see cref="BuildCentreline"/>).
    /// </summary>
    public static byte[] BuildLakeSdf(HydrologyRaster source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Width < 1 || source.Height < 1 ||
            source.Pixels.Length != checked(source.Width * source.Height * 2))
            throw new ArgumentException("Hydrology dimensions do not match coverage.", nameof(source));
        var width = source.Width;
        var height = source.Height;
        var count = width * height;
        var distance = new byte[count];
        Array.Fill(distance, (byte)127);

        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var cell = y * width + x;
            var wet = source.Pixels[cell * 2] > 0;
            if (Different(y * width + (x + 1 == width ? 0 : x + 1)) ||
                Different(y * width + (x == 0 ? width - 1 : x - 1)) ||
                (y > 0 && Different(cell - width)) ||
                (y + 1 < height && Different(cell + width)))
                distance[cell] = 8;
            bool Different(int other) => (source.Pixels[other * 2] > 0) != wet;
        }
        for (var cell = 0; cell < count; cell++)
        {
            var x = cell % width;
            if (x > 0) Relax(cell, cell - 1, 16);
            if (cell >= width)
            {
                Relax(cell, cell - width, 16);
                Relax(cell, cell - width + (x > 0 ? -1 : width - 1), 23);
                Relax(cell, cell - width + (x + 1 < width ? 1 : 1 - width), 23);
            }
        }
        for (var cell = count - 1; cell >= 0; cell--)
        {
            var x = cell % width;
            if (x + 1 < width) Relax(cell, cell + 1, 16);
            if (cell + width < count)
            {
                Relax(cell, cell + width, 16);
                Relax(cell, cell + width + (x > 0 ? -1 : width - 1), 23);
                Relax(cell, cell + width + (x + 1 < width ? 1 : 1 - width), 23);
            }
        }
        if (width >= 2)
        {
            for (var pass = 0; pass < 2; pass++)
            {
                for (var y = 0; y < height; y++)
                {
                    var row = y * width;
                    var last = row + width - 1;
                    Relax(row, last, 16);
                    Relax(last, row, 16);
                    for (var x = 1; x < width; x++) Relax(row + x, row + x - 1, 16);
                    for (var x = width - 2; x >= 0; x--) Relax(row + x, row + x + 1, 16);
                }
                for (var y = 1; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var cell = y * width + x;
                    var up = cell - width;
                    Relax(cell, up, 16);
                    Relax(cell, up + (x == 0 ? width - 1 : -1), 23);
                    Relax(cell, up + (x == width - 1 ? 1 - width : 1), 23);
                }
                for (var y = height - 2; y >= 0; y--)
                for (var x = 0; x < width; x++)
                {
                    var cell = y * width + x;
                    var down = cell + width;
                    Relax(cell, down, 16);
                    Relax(cell, down + (x == 0 ? width - 1 : -1), 23);
                    Relax(cell, down + (x == width - 1 ? 1 - width : 1), 23);
                }
            }
        }

        // Reuse distance buffer in place for the R8 output to avoid a second 15.8 MiB allocation.
        for (var cell = 0; cell < count; cell++)
            distance[cell] = (byte)(128 + (source.Pixels[cell * 2] > 0 ? -distance[cell] : distance[cell]));
        return distance;

        void Relax(int cell, int other, int step)
        {
            var next = distance[other] + step;
            if (next < distance[cell]) distance[cell] = (byte)next;
        }
    }

    // RGB: lake SDF, river SDF, authored river importance. 128 is shore, 16 steps/texel.
    // A bounded chamfer transform is linear in map area, built once on the map worker.
    public static byte[] Build(HydrologyRaster source, IReadOnlyList<RiverVisualProfile> profiles = null,
        IReadOnlyList<RiverFeature> rivers = null, bool connectRiverDiagonals = true, float widthReach = 0f)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Width < 1 || source.Height < 1 ||
            source.Pixels.Length != checked(source.Width * source.Height * 2))
            throw new ArgumentException("Hydrology dimensions do not match coverage.", nameof(source));
        var count = source.Width * source.Height;
        var result = new byte[checked(count * 3)];
        var distance = new byte[count];
        for (var channel = 0; channel < 2; channel++)
        {
            Array.Fill(distance, (byte)127);
            // Cell boundaries begin halfway between opposing cell centres. Longitude
            // wraps, latitude does not; a polar shoreline must not sample the other pole.
            for (var y = 0; y < source.Height; y++)
            for (var x = 0; x < source.Width; x++)
            {
                var cell = y * source.Width + x;
                var wet = source.Pixels[cell * 2 + channel] > 0;
                if (Different(y * source.Width + (x + 1) % source.Width) ||
                    Different(y * source.Width + (x - 1 + source.Width) % source.Width) ||
                    y > 0 && Different(cell - source.Width) ||
                    y + 1 < source.Height && Different(cell + source.Width)) distance[cell] = 8;
                bool Different(int other) => (source.Pixels[other * 2 + channel] > 0) != wet;
            }
            for (var cell = 0; cell < count; cell++)
            {
                var x = cell % source.Width;
                if (x > 0) Relax(cell, cell - 1, 16);
                if (cell >= source.Width)
                {
                    Relax(cell, cell - source.Width, 16);
                    Relax(cell, cell - source.Width + (x > 0 ? -1 : source.Width - 1), 23);
                    Relax(cell, cell - source.Width + (x + 1 < source.Width ? 1 : 1 - source.Width), 23);
                }
            }
            for (var cell = count - 1; cell >= 0; cell--)
            {
                var x = cell % source.Width;
                if (x + 1 < source.Width) Relax(cell, cell + 1, 16);
                if (cell + source.Width < count)
                {
                    Relax(cell, cell + source.Width, 16);
                    Relax(cell, cell + source.Width + (x > 0 ? -1 : source.Width - 1), 23);
                    Relax(cell, cell + source.Width + (x + 1 < source.Width ? 1 : 1 - source.Width), 23);
                }
            }
            // The two passes above walk a row only as far as its array ends. A shore
            // on the last column never reaches the first, so a lake or river that
            // crosses longitude 180 was pinched there. The sheet still wraps; this
            // only lets the distance already computed on one edge continue onto the other.
            StitchDateLine();
            for (var cell = 0; cell < count; cell++)
                result[cell * 3 + channel] = (byte)(128 +
                    (source.Pixels[cell * 2 + channel] > 0 ? -distance[cell] : distance[cell]));
        }
        for (var cell = 0; cell < count; cell++) result[cell * 3 + 2] = source.Pixels[cell * 2 + 1];
        if (connectRiverDiagonals) ConnectRiverDiagonals(source, result);
        if (profiles is not null && rivers is not null)
            foreach (var profile in profiles)
            foreach (var river in rivers)
            {
                if (!profile.FeatureNames.Contains(river.Name, StringComparer.OrdinalIgnoreCase)) continue;
                foreach (var part in river.Parts)
                    for (var index = 1; index < part.Length; index++)
                        Stroke(part[index - 1], part[index], profile);
            }
        ScaleRiverWidth(source, result, widthReach);
        return result;

        void Relax(int cell, int other, int step)
        {
            var next = distance[other] + step;
            if (next < distance[cell]) distance[cell] = (byte)next;
        }

        void StitchDateLine()
        {
            var width = source.Width;
            var height = source.Height;
            if (width < 2) return;
            for (var pass = 0; pass < 2; pass++)
            {
                for (var y = 0; y < height; y++)
                {
                    var row = y * width;
                    var last = row + width - 1;
                    Relax(row, last, 16);
                    Relax(last, row, 16);
                    for (var x = 1; x < width; x++) Relax(row + x, row + x - 1, 16);
                    for (var x = width - 2; x >= 0; x--) Relax(row + x, row + x + 1, 16);
                }
                for (var y = 1; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var cell = y * width + x;
                    var up = cell - width;
                    Relax(cell, up, 16);
                    Relax(cell, up + (x == 0 ? width - 1 : -1), 23);
                    Relax(cell, up + (x == width - 1 ? 1 - width : 1), 23);
                }
                for (var y = height - 2; y >= 0; y--)
                for (var x = 0; x < width; x++)
                {
                    var cell = y * width + x;
                    var down = cell + width;
                    Relax(cell, down, 16);
                    Relax(cell, down + (x == 0 ? width - 1 : -1), 23);
                    Relax(cell, down + (x == width - 1 ? 1 - width : 1), 23);
                }
            }
        }

        // Analytic capsule distances retain sub-texel geography and join diagonal segments.
        // The original binary mask remains the simulation's authority; only RGB display
        // data is extended. Work is bounded to the named river's small segment rectangles.
        void Stroke(HydroPoint start, HydroPoint end, RiverVisualProfile profile)
        {
            var ax = (start.Longitude + 180f) / 360f * source.Width - .5f;
            var ay = (90f - start.Latitude) / 180f * source.Height - .5f;
            var bx = (end.Longitude + 180f) / 360f * source.Width - .5f;
            var by = (90f - end.Latitude) / 180f * source.Height - .5f;
            if (MathF.Abs(bx - ax) > source.Width * .5f)
            {
                if (ax < bx) ax += source.Width;
                else bx += source.Width;
            }
            var dx = bx - ax;
            var dy = by - ay;
            var lengthSquared = dx * dx + dy * dy;
            var margin = profile.Width * .5f + 1.5f;
            var minX = (int)MathF.Floor(MathF.Min(ax, bx) - margin);
            var maxX = (int)MathF.Ceiling(MathF.Max(ax, bx) + margin);
            var minY = Math.Clamp((int)MathF.Floor(MathF.Min(ay, by) - margin), 0, source.Height - 1);
            var maxY = Math.Clamp((int)MathF.Ceiling(MathF.Max(ay, by) + margin), 0, source.Height - 1);
            for (var y = minY; y <= maxY; y++)
            for (var x = minX; x <= maxX; x++)
            {
                var t = lengthSquared > .00001f
                    ? Math.Clamp(((x - ax) * dx + (y - ay) * dy) / lengthSquared, 0f, 1f) : 0f;
                var latitude = start.Latitude + (end.Latitude - start.Latitude) * t;
                var downstream = Math.Clamp((profile.UpstreamLatitude - latitude) /
                    (profile.UpstreamLatitude - profile.FullWidthLatitude), 0f, 1f);
                var radius = (profile.UpstreamWidth + (profile.Width - profile.UpstreamWidth) * downstream) * .5f;
                var ox = x - (ax + dx * t);
                var oy = y - (ay + dy * t);
                var signed = MathF.Sqrt(ox * ox + oy * oy) - radius;
                if (signed > 1.5f) continue;
                var wrapX = (x % source.Width + source.Width) % source.Width;
                var write = (y * source.Width + wrapX) * 3;
                var encoded = (byte)Math.Clamp((int)MathF.Round(128 + signed * 16), 1, 255);
                result[write + 1] = Math.Min(result[write + 1], encoded);
                result[write + 2] = 255; // Reserved visual prominence, never crossing strength.
            }
        }
    }

    /// <summary>
    /// How far each texel lies from the nearest river's real course, and how great that river is.
    ///
    /// The raster paints a river as a corridor one to five cells wide - seven to thirty-five
    /// kilometres - and a river drawn as its corridor is a sausage that swells as the camera comes
    /// down. The course itself is in the vectors. Each texel holds where the nearest river line
    /// is from its centre - R and G the offset in sixteenths of a texel (128 = none), up to eight
    /// texels - B that river's importance (the raster's own 225 - 22 per rank, 0 = no river
    /// near) and A the course's direction there (0..255 over half a turn): the four nearest
    /// texels' points alone left a dotted line, a texel apart; through each point runs the river. A distance field would not do: filtered, its V-shaped valley never reaches zero, so
    /// a line thinner than half a texel vanished. The shader finds the true distance to the
    /// course from the four nearest texels and draws a line as wide as it chooses along it.
    /// </summary>
    public static byte[] BuildCentreline(int width, int height, IReadOnlyList<RiverFeature> rivers, int maxRank = 6)
    {
        if (TryNativeSurface(width, height, rivers, maxRank, packed: false, out var surface)) return surface.Pixels;
        var result = new byte[checked(width * height * 4)];
        var best = new float[width * height];
        Array.Fill(best, float.MaxValue);
        ClearRiverRow(result);
        foreach (var stroke in Strokes(width, height, rivers, maxRank))
            DrawStroke(stroke, width, height, result, best);
        return result;
    }

    // The rank, input order, dateline wrap and tie rule are shared with the
    // desktop painter. One stroke may touch several adjacent 32-row bands.
    private const float RiverReach = 7.9f;
    private readonly record struct RiverStroke(float Ax, float Ay, float Bx, float By, byte Importance)
    {
        public byte Heading
        {
            get
            {
                var angle = MathF.Atan2(By - Ay, Bx - Ax);
                if (angle < 0f) angle += MathF.PI;
                return (byte)Math.Clamp((int)MathF.Round(angle / MathF.PI * 255f), 0, 255);
            }
        }

        public int FirstRow(int height) => Math.Clamp((int)MathF.Floor(MathF.Min(Ay, By) - RiverReach), 0, height - 1);
        public int LastRow(int height) => Math.Clamp((int)MathF.Ceiling(MathF.Max(Ay, By) + RiverReach), 0, height - 1);
    }

    private static IEnumerable<RiverStroke> Strokes(
        int width, int height, IReadOnlyList<RiverFeature> rivers, int maxRank)
    {
        if (rivers is null) yield break;
        foreach (var river in rivers)
        {
            if (river.Rank > maxRank) continue;
            var importance = (byte)Math.Clamp(225 - river.Rank * 22, river.Rank > 6 ? 24 : 72, 225);
            foreach (var part in river.Parts)
            for (var index = 1; index < part.Length; index++)
            {
                var start = part[index - 1];
                var end = part[index];
                var ax = (start.Longitude + 180f) / 360f * width - .5f;
                var ay = (90f - start.Latitude) / 180f * height - .5f;
                var bx = (end.Longitude + 180f) / 360f * width - .5f;
                var by = (90f - end.Latitude) / 180f * height - .5f;
                if (MathF.Abs(bx - ax) > width * .5f)
                {
                    if (ax < bx) ax += width;
                    else bx += width;
                }
                yield return new RiverStroke(ax, ay, bx, by, importance);
            }
        }
    }

    internal static CachedRiverAtlas? BuildMobileRiverAtlas(
        int width, int height, IReadOnlyList<RiverFeature> rivers, int maxRank = 6)
    {
        if (TryNativeSurface(width, height, rivers, maxRank, packed: true, out var sheet)) return sheet;
        if (width <= 0 || height <= 0 || (long)width * height > int.MaxValue / 4 ||
            Math.Max(width, height) < AtlasWidth) return null;
        var bandCount = (height - 1) / RiverTileSide + 1;
        if ((long)bandCount * ((width - 1) / RiverTileSide + 1) > ushort.MaxValue) return null;
        var bands = new List<RiverStroke>[bandCount];
        // Stock mobile courses need about 126k entries. Bound list growth
        // independently of the output atlas and fall back for denser inputs.
        var budget = 256 * 1024;
        foreach (var stroke in Strokes(width, height, rivers, maxRank))
        {
            var first = stroke.FirstRow(height) / RiverTileSide;
            var last = stroke.LastRow(height) / RiverTileSide;
            budget -= last - first + 1;
            if (budget < 0) return null;
            for (var band = first; band <= last; band++)
                (bands[band] ??= new List<RiverStroke>()).Add(stroke);
        }
        return BuildRiverAtlas(width, height, null, null, bands);
    }

    // Keep source order, projection, rank filtering and the libm-dependent
    // heading identical across backends. Only materialized catalogues can be
    // enumerated twice safely. Other providers keep the ordinary single pass.
    private static bool TryNativeSurface(int width, int height, IReadOnlyList<RiverFeature> rivers,
        int maxRank, bool packed, out CachedRiverAtlas surface)
    {
        surface = default;
        if (!NativeRiverSurface.TryBegin(width, height, packed, out var request)) return false;
        if (rivers is not RiverFeature[] && rivers?.GetType() != typeof(List<RiverFeature>))
            return NativeRiverSurface.Unsupported(request);
        var count = 0;
        foreach (var river in rivers)
        {
            if (river.Rank > maxRank) continue;
            foreach (var part in river.Parts)
            {
                var added = Math.Max(0, part.Length - 1);
                if (added > NativeRiverSurface.MaxSegments - count) return NativeRiverSurface.Unsupported(request);
                count += added;
            }
        }
        if (count == 0) return NativeRiverSurface.Unsupported(request);
        var segments = new NativeRiverSurface.Segment[count];
        var index = 0;
        foreach (var s in Strokes(width, height, rivers, maxRank))
        {
            if (index >= count) return NativeRiverSurface.Unsupported(request);
            segments[index++] = new(s.Ax, s.Ay, s.Bx, s.By, s.Importance, s.Heading);
        }
        return index == count && NativeRiverSurface.TryRender(request, segments, out surface);
    }

    private static void DrawStroke(RiverStroke stroke, int width, int height,
        byte[] fullPixels, float[] fullDistances, int top = 0, byte[][] rows = null, float[][] distances = null)
    {
        var (ax, ay, bx, by, importance) = stroke;
        var dx = bx - ax;
        var dy = by - ay;
        var lengthSquared = dx * dx + dy * dy;
        var heading = stroke.Heading;
        var minX = (int)MathF.Floor(MathF.Min(ax, bx) - RiverReach);
        var maxX = (int)MathF.Ceiling(MathF.Max(ax, bx) + RiverReach);
        var minY = Math.Max(top, stroke.FirstRow(height));
        var maxY = Math.Min(top + (rows?.Length ?? height) - 1, stroke.LastRow(height));
        for (var y = minY; y <= maxY; y++)
        {
            var result = rows is null ? fullPixels : rows[y - top];
            var best = distances is null ? fullDistances : distances[y - top];
            var offset = rows is null ? y * width : 0;
            for (var x = minX; x <= maxX; x++)
            {
                var t = lengthSquared > .00001f
                    ? Math.Clamp(((x - ax) * dx + (y - ay) * dy) / lengthSquared, 0f, 1f) : 0f;
                var ox = x - (ax + dx * t);
                var oy = y - (ay + dy * t);
                var distance = MathF.Sqrt(ox * ox + oy * oy);
                if (distance > RiverReach) continue;
                var cell = offset + (x % width + width) % width;
                // The nearer river owns the texel; at equal distance the greater one.
                if (distance > best[cell] || distance == best[cell] && importance <= result[cell * 4 + 2]) continue;
                best[cell] = distance;
                result[cell * 4] = (byte)Math.Clamp((int)MathF.Round(128 - ox * 16f), 0, 255);
                result[cell * 4 + 1] = (byte)Math.Clamp((int)MathF.Round(128 - oy * 16f), 0, 255);
                result[cell * 4 + 2] = importance;
                result[cell * 4 + 3] = heading;
            }
        }
    }

    // A cold sparse atlas only omits tiles containing the default river texel.
    // Reconstruct those gaps while deflating v2 for desktop and legacy readers.
    private static void ClearRiverRow(Span<byte> pixels) =>
        MemoryMarshal.Cast<byte, uint>(pixels).Fill(BitConverter.IsLittleEndian ? 0x00008080u : 0x80800000u);

    internal static Action<int, byte[]> RiverRowWriter(CachedRiverAtlas atlas, int width, int height)
    {
        var columns = (width - 1) / RiverTileSide + 1;
        return (y, row) =>
        {
            if (y < 0 || y >= height || row.Length != width * 4) throw new InvalidDataException("Invalid river row.");
            var directory = y / RiverTileSide * columns * 4;
            for (var column = 0; column < columns; column++, directory += 4)
            {
                var ordinal = atlas.Pixels[directory] | atlas.Pixels[directory + 1] << 8;
                var left = column * RiverTileSide;
                var target = row.AsSpan(left * 4, Math.Min(RiverTileSide, width - left) * 4);
                if (ordinal == 0) { ClearRiverRow(target); continue; }
                var x0 = (ordinal - 1) % AtlasColumns * RiverTileSide;
                var y0 = atlas.HeaderRows + (ordinal - 1) / AtlasColumns * RiverTileSide + y % RiverTileSide;
                atlas.Pixels.AsSpan((y0 * AtlasWidth + x0) * 4, target.Length).CopyTo(target);
            }
        };
    }

    /// <summary>
    /// A one-cell-wide diagonal raster river is a chain of squares touching at a point.
    /// Linear SDF filtering turns those contacts into narrow, regularly spaced necks.
    /// Round just those 8-connected contacts with short capsules, not a global dilation:
    /// a gap between non-neighbouring cells, a lake and a mod's authored route stay intact.
    /// </summary>
    private static void ConnectRiverDiagonals(HydrologyRaster source, byte[] surface)
    {
        var width = source.Width;
        var height = source.Height;
        if (width < 2 || height < 2) return;
        var pixels = source.Pixels;
        for (var y = 0; y < height - 1; y++)
        for (var x = 0; x < width; x++)
        {
            var east = (x + 1) % width;
            var northWest = pixels[(y * width + x) * 2 + 1];
            var northEast = pixels[(y * width + east) * 2 + 1];
            var southWest = pixels[((y + 1) * width + x) * 2 + 1];
            var southEast = pixels[((y + 1) * width + east) * 2 + 1];
            if (northWest > 0 && southEast > 0 && northEast == 0 && southWest == 0)
                Join(x, y, 1, Math.Max(northWest, southEast));
            else if (northEast > 0 && southWest > 0 && northWest == 0 && southEast == 0)
                Join(x + 1, y, -1, Math.Max(northEast, southWest));
        }

        void Join(int ax, int ay, int dx, byte importance)
        {
            // Sub-texel width compensates for bilinear sampling at the diagonal saddle.
            // This is display geometry in raster texels, never a crossing-strength value.
            const float radius = .65f;
            var left = Math.Min(ax, ax + dx) - 1;
            var right = Math.Max(ax, ax + dx) + 1;
            for (var py = Math.Max(0, ay - 1); py <= Math.Min(height - 1, ay + 2); py++)
            for (var px = left; px <= right; px++)
            {
                var t = Math.Clamp(((px - ax) * dx + py - ay) * .5f, 0f, 1f);
                var ox = px - (ax + dx * t);
                var oy = py - (ay + t);
                var signed = MathF.Sqrt(ox * ox + oy * oy) - radius;
                if (signed > 1.5f) continue;
                var wrapX = (px % width + width) % width;
                var write = (py * width + wrapX) * 3;
                var encoded = (byte)Math.Clamp((int)MathF.Round(128 + signed * 16), 1, 255);
                surface[write + 1] = Math.Min(surface[write + 1], encoded);
                surface[write + 2] = Math.Max(surface[write + 2], importance);
            }
        }
    }

    /// <summary>
    /// The plate stores three river classes in one cell (96, 160, 225) and the chamfer
    /// draws every class as a one-cell shore. This pushes that shore out on the display
    /// field. Crossing bytes, lakes and a named stroke (importance 255) stay as authored.
    /// <paramref name="reach"/> is the extra half-width, in texels, of class 225.
    /// Zero leaves every earlier caller byte-identical.
    /// </summary>
    private static void ScaleRiverWidth(HydrologyRaster source, byte[] surface, float reach)
    {
        if (reach <= 0f || float.IsNaN(reach)) return;
        reach = MathF.Min(reach, 2.5f);
        var width = source.Width;
        var height = source.Height;
        var margin = (int)MathF.Ceiling(reach + 2f);
        var pixels = source.Pixels;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var cell = y * width + x;
            var importance = pixels[cell * 2 + 1];
            if (importance < 160) continue;
            if (surface[cell * 3 + 2] == 255) continue;
            var extra = reach * Math.Clamp((importance - 96f) / (225f - 96f), 0f, 1f);
            if (extra < 0.02f) continue;
            var radius = 0.5f + extra;
            var limit = radius + 1.5f;
            var limitSq = limit * limit;
            var minY = Math.Max(0, y - margin);
            var maxY = Math.Min(height - 1, y + margin);
            for (var py = minY; py <= maxY; py++)
            {
                var dy = py - y;
                for (var px = x - margin; px <= x + margin; px++)
                {
                    var dx = px - x;
                    var distSq = dx * dx + dy * dy;
                    if (distSq > limitSq) continue;
                    var signed = MathF.Sqrt(distSq) - radius;
                    if (signed > 1.5f) continue;
                    var wrapX = px % width;
                    if (wrapX < 0) wrapX += width;
                    var target = py * width + wrapX;
                    if (surface[target * 3 + 2] == 255) continue;
                    var write = target * 3 + 1;
                    var encoded = (byte)Math.Clamp((int)MathF.Round(128f + signed * 16f), 1, 255);
                    if (encoded < surface[write]) surface[write] = encoded;
                }
            }
        }
    }
}
