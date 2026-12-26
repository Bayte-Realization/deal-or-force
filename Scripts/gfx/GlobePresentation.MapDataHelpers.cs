using static DealOrForce.TerritoryLabelLayout;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    private static ushort[] BuildFrontierHoldersFromProvinceIds(byte[] provinceIds, ushort[] provinceToNation)
    {
        if (provinceIds is null || provinceToNation is null) return null;
        var count = provinceIds.Length / 2;
        var holders = new ushort[count];
        for (var i = 0; i < count; i++)
        {
            var off = i * 2;
            var prov = (ushort)(provinceIds[off] | (provinceIds[off + 1] << 8));
            holders[i] = prov > 0 && prov < provinceToNation.Length ? provinceToNation[prov] : (ushort)0;
        }
        return holders;
    }

    private static Simulation.CachedRiverAtlas? BuildHydrologySurfaceLayers(
        Simulation.HydrologyRaster hydrology,
        bool lowMemoryMobile,
        bool tryRiverBands,
        out byte[] hydrologyPixels,
        out byte[] riverCentrePixels)
    {
        if (lowMemoryMobile)
        {
            hydrologyPixels = PictureWaters.LakeSdf(hydrology);
            var rivers = PictureWaters.Rivers(hydrology);
            if (tryRiverBands && HydrologySurfaceData.BuildMobileRiverAtlas(MapWidth, MapHeight, rivers) is { } atlas)
            {
                riverCentrePixels = null;
                return atlas;
            }
            riverCentrePixels = HydrologySurfaceData.BuildCentreline(MapWidth, MapHeight, rivers);
            return null;
        }
        var centreTask = Task.Run(() => HydrologySurfaceData.BuildCentreline(MapWidth, MapHeight,
            PictureWaters.Rivers(hydrology), 9));
        hydrologyPixels = PictureWaters.LakeSdf(hydrology);
        riverCentrePixels = centreTask.GetAwaiter().GetResult();
        return null;
    }

    private static Simulation.CachedLabelAnchor[] ToCachedAnchors(Dictionary<int, TerritoryLabelAnchor> source)
    {
        if (source is null || source.Count == 0) return Array.Empty<Simulation.CachedLabelAnchor>();
        var list = new Simulation.CachedLabelAnchor[source.Count];
        var i = 0;
        foreach (var kv in source)
        {
            var a = kv.Value;
            list[i++] = new Simulation.CachedLabelAnchor(
                kv.Key, a.CenterX, a.CenterY, a.AxisX, a.AxisY, a.HalfSpanPixels, a.ThicknessPixels, a.Cells);
        }
        return list;
    }

    private static Dictionary<int, TerritoryLabelAnchor> FromCachedAnchors(Simulation.CachedLabelAnchor[] cached)
    {
        var dict = new Dictionary<int, TerritoryLabelAnchor>(cached?.Length ?? 0);
        if (cached is null) return dict;
        for (var i = 0; i < cached.Length; i++)
        {
            var a = cached[i];
            dict[a.Key] = new TerritoryLabelAnchor(
                a.CenterX, a.CenterY, a.AxisX, a.AxisY, a.HalfSpanPixels, a.ThicknessPixels, a.Cells);
        }
        return dict;
    }

    private static Simulation.CachedRiverAnchor[] ToCachedRiverAnchors(IReadOnlyList<RiverLabelAnchor> source)
    {
        if (source is null || source.Count == 0) return Array.Empty<Simulation.CachedRiverAnchor>();
        var list = new Simulation.CachedRiverAnchor[source.Count];
        for (var i = 0; i < source.Count; i++)
        {
            var a = source[i];
            list[i] = new Simulation.CachedRiverAnchor(
                a.Key, a.DefaultName, a.Rank, a.Latitude, a.Longitude, a.AxisX, a.AxisY, a.SpanDegrees);
        }
        return list;
    }

    private static IReadOnlyList<RiverLabelAnchor> FromCachedRiverAnchors(Simulation.CachedRiverAnchor[] cached)
    {
        if (cached is null || cached.Length == 0) return Array.Empty<RiverLabelAnchor>();
        var list = new RiverLabelAnchor[cached.Length];
        for (var i = 0; i < cached.Length; i++)
        {
            var a = cached[i];
            list[i] = new RiverLabelAnchor(
                a.Key, a.DefaultName, a.Rank, a.Latitude, a.Longitude, a.AxisX, a.AxisY, a.SpanDegrees);
        }
        return list;
    }

    /// <summary>
    /// What the map worker built, and what it lets go of on the way in.
    /// Each large raster is dropped the moment its stage has uploaded it so generation-2 GC reclaims LOH peaks immediately.
    /// </summary>
    private sealed class MapBuildResult
    {
        public byte[] PoliticalPixels;
        public Simulation.PoliticalPlateSource PlateSource;
        public ushort[] PlateOwners;
        public ushort[] FrontierAuthored;
        public Image Frontier;
        public byte[] ProvinceIds;
        public int GpuMapWidth = MapWidth;
        public int GpuMapHeight = MapHeight;
        public byte[] HydrologyPixels;
        public int GpuHydrologyWidth = MapWidth;
        public int GpuHydrologyHeight = MapHeight;
        public byte[] RiverCentrePixels;
        public int RiverTextureWidth, RiverTextureHeight, RiverAtlasHeaderRows;
        public Simulation.ProvinceTopology Provinces;
        public Dictionary<int, TerritoryLabelAnchor> LabelAnchors;
        public Dictionary<int, TerritoryLabelAnchor> RegionAnchors;
        public IReadOnlyList<RiverLabelAnchor> RiverAnchors;
        public bool ProvinceRasterLoaded, IdBlocks;
        public byte[] IdBlockLayer;
        public int IdBlockWidth, IdBlockHeight;
        public string ProvinceSource = "";
        public string HydrologySource = "";
    }

    internal static void DownsampleMobileGpuIdLayersHalfRes(
        byte[] regionIds,
        byte[] provinceIds,
        byte[] nationIds,
        int sourceWidth,
        int sourceHeight,
        out byte[] halfRegionIds,
        out byte[] halfProvinceIds,
        out byte[] halfNationIds,
        out int halfWidth,
        out int halfHeight)
    {
        if (sourceWidth < 2 || sourceHeight < 2)
        {
            halfWidth = sourceWidth;
            halfHeight = sourceHeight;
            halfRegionIds = regionIds;
            halfProvinceIds = provinceIds;
            halfNationIds = nationIds;
            return;
        }

        halfWidth = sourceWidth / 2;
        halfHeight = sourceHeight / 2;
        var expectedSourceBytes = sourceWidth * sourceHeight * 2;
        var halfBytes = halfWidth * halfHeight * 2;
        var hasRegion = regionIds is not null && regionIds.Length == expectedSourceBytes;
        var hasProvince = provinceIds is not null && provinceIds.Length == expectedSourceBytes;
        var hasNation = nationIds is not null && nationIds.Length == expectedSourceBytes;

        halfRegionIds = hasRegion ? new byte[halfBytes] : null;
        halfProvinceIds = hasProvince ? new byte[halfBytes] : null;
        halfNationIds = hasNation ? new byte[halfBytes] : null;
        var driver = hasProvince ? provinceIds : (hasNation ? nationIds : regionIds);
        if (driver is null) return;

        var outRegion = halfRegionIds;
        var outProvince = halfProvinceIds;
        var outNation = halfNationIds;
        var dstW = halfWidth;
        var srcW = sourceWidth;

        Parallel.For(0, halfHeight, hy =>
        {
            var sy0 = hy * 2;
            var sy1 = sy0 + 1;
            var row0 = sy0 * srcW;
            var row1 = sy1 * srcW;
            var dstRow = hy * dstW;
            for (var hx = 0; hx < dstW; hx++)
            {
                var sx0 = hx * 2;
                var sx1 = sx0 + 1;
                var i00 = (row0 + sx0) * 2;
                var i10 = (row0 + sx1) * 2;
                var i01 = (row1 + sx0) * 2;
                var i11 = (row1 + sx1) * 2;

                var a = (ushort)(driver[i00] | (driver[i00 + 1] << 8));
                var b = (ushort)(driver[i10] | (driver[i10 + 1] << 8));
                var c = (ushort)(driver[i01] | (driver[i01 + 1] << 8));
                var d = (ushort)(driver[i11] | (driver[i11 + 1] << 8));

                var chosen = a == b && a == c && a == d
                    ? i00
                    : PickWinningQuadOffset(a, b, c, d, i00, i10, i01, i11, (hx ^ hy) & 1);

                var dstOff = (dstRow + hx) * 2;
                if (outRegion is not null)
                {
                    outRegion[dstOff] = regionIds[chosen];
                    outRegion[dstOff + 1] = regionIds[chosen + 1];
                }
                if (outProvince is not null)
                {
                    outProvince[dstOff] = provinceIds[chosen];
                    outProvince[dstOff + 1] = provinceIds[chosen + 1];
                }
                if (outNation is not null)
                {
                    outNation[dstOff] = nationIds[chosen];
                    outNation[dstOff + 1] = nationIds[chosen + 1];
                }
            }
        });
    }

    private static int PickWinningQuadOffset(
        ushort a, ushort b, ushort c, ushort d,
        int i00, int i10, int i01, int i11, int checker)
    {
        var c0 = 1 + (a == b ? 1 : 0) + (a == c ? 1 : 0) + (a == d ? 1 : 0);
        var c1 = 1 + (b == a ? 1 : 0) + (b == c ? 1 : 0) + (b == d ? 1 : 0);
        var c2 = 1 + (c == a ? 1 : 0) + (c == b ? 1 : 0) + (c == d ? 1 : 0);
        var c3 = 1 + (d == a ? 1 : 0) + (d == b ? 1 : 0) + (d == c ? 1 : 0);

        static int Score(int count, ushort id, bool preferredParity) =>
            (count << 3) + (id != 0 ? 4 : 0) + (preferredParity ? 1 : 0);

        var bestOff = i00;
        var bestScore = Score(c0, a, checker == 0);
        var s1 = Score(c1, b, checker == 1);
        if (s1 > bestScore) { bestScore = s1; bestOff = i10; }
        var s2 = Score(c2, c, checker == 1);
        if (s2 > bestScore) { bestScore = s2; bestOff = i01; }
        var s3 = Score(c3, d, checker == 0);
        if (s3 > bestScore) bestOff = i11;
        return bestOff;
    }

    internal static byte[] DownsampleMobileHydrologyHalfRes(
        byte[] source, int sourceWidth, int sourceHeight, out int halfWidth, out int halfHeight)
    {
        if (source is null || sourceWidth < 2 || sourceHeight < 2 || source.Length != sourceWidth * sourceHeight)
        {
            halfWidth = sourceWidth;
            halfHeight = sourceHeight;
            return source;
        }

        halfWidth = sourceWidth / 2;
        halfHeight = sourceHeight / 2;
        var dst = new byte[halfWidth * halfHeight];
        var dstW = halfWidth;
        var srcW = sourceWidth;

        Parallel.For(0, halfHeight, hy =>
        {
            var sy0 = hy * 2;
            var row0 = sy0 * srcW;
            var row1 = (sy0 + 1) * srcW;
            var dstRow = hy * dstW;
            for (var hx = 0; hx < dstW; hx++)
            {
                var sx0 = hx * 2;
                var sum = source[row0 + sx0] + source[row0 + sx0 + 1] + source[row1 + sx0] + source[row1 + sx0 + 1];
                dst[dstRow + hx] = (byte)((sum + 2) >> 2);
            }
        });
        return dst;
    }

    internal static byte[] DownsampleMobileRiverCentreHalfRes(
        byte[] source, int sourceWidth, int sourceHeight, out int halfWidth, out int halfHeight)
    {
        if (source is null || sourceWidth < 2 || sourceHeight < 2 || source.Length != sourceWidth * sourceHeight * 4)
        {
            halfWidth = sourceWidth;
            halfHeight = sourceHeight;
            return source;
        }

        halfWidth = sourceWidth / 2;
        halfHeight = sourceHeight / 2;
        var dst = new byte[halfWidth * halfHeight * 4];
        var dstW = halfWidth;
        var srcW = sourceWidth;

        Parallel.For(0, halfHeight, hy =>
        {
            var sy0 = hy * 2;
            var row0 = sy0 * srcW;
            var row1 = (sy0 + 1) * srcW;
            var dstRow = hy * dstW;
            for (var hx = 0; hx < dstW; hx++)
            {
                var sx0 = hx * 2;
                var i00 = (row0 + sx0) * 4;
                var i10 = (row0 + sx0 + 1) * 4;
                var i01 = (row1 + sx0) * 4;
                var i11 = (row1 + sx0 + 1) * 4;
                var chosen = i00;
                var bestImp = source[i00 + 2];
                if (source[i10 + 2] > bestImp) { bestImp = source[i10 + 2]; chosen = i10; }
                if (source[i01 + 2] > bestImp) { bestImp = source[i01 + 2]; chosen = i01; }
                if (source[i11 + 2] > bestImp) chosen = i11;
                var dstOff = (dstRow + hx) * 4;
                dst[dstOff] = source[chosen];
                dst[dstOff + 1] = source[chosen + 1];
                dst[dstOff + 2] = source[chosen + 2];
                dst[dstOff + 3] = source[chosen + 3];
            }
        });
        return dst;
    }

    private static Dictionary<int, TerritoryLabelAnchor> BuildRegionAnchorsDownsampled(
        ushort[] states, int width, int height)
    {
        const int scale = 4;
        var downW = Math.Max(1, width / scale);
        var downH = Math.Max(1, height / scale);
        var down = new ushort[downW * downH];
        for (var dy = 0; dy < downH; dy++)
        {
            var sRow = (dy * scale) * width;
            var dRow = dy * downW;
            for (var dx = 0; dx < downW; dx++)
                down[dRow + dx] = states[sRow + dx * scale];
        }
        return BuildTerritoryLabelAnchors(down, downW, downH, scale);
    }
}
