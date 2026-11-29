using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The rivers and lake shores the base map is drawn with (Tools/TerrainCompiler/bake_waters.py).
///
/// Picture only. Crossings, navigability and supply read the rasters, which this never touches. A mod
/// or a map pack that brings its own rivers.png or lakes.png is drawn from its own file, as before.
/// </summary>
public static class PictureWaters
{
    private const uint Magic = 0x52464F44; // "DOFR"

    public static IReadOnlyList<RiverFeature> Rivers(HydrologyRaster hydrology)
    {
        if (IsBaseFile(MapRasterCatalog.RiverPath, MapRasterCatalog.RiverFile) && TryReadRivers(out var courses))
            return courses;
        return hydrology.AuthoredRivers ? RasterRiverCourses.Extract(hydrology) : HydrologyCatalog.RiverFeatures;
    }

    public static byte[] LakeSdf(HydrologyRaster hydrology)
    {
        if (IsBaseFile(MapRasterCatalog.LakePath, MapRasterCatalog.LakeFile) &&
            TryReadLakeShores(hydrology.Width, hydrology.Height, out var shores))
            return shores;
        return HydrologySurfaceData.BuildLakeSdf(hydrology);
    }

    private static bool IsBaseFile(string path, string name)
    {
        var root = GameDataLoader.DataFolder();
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root)) return false;
        return string.Equals(Path.GetFullPath(path), Path.GetFullPath(Path.Combine(root, "map_data", name)),
            StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryReadRivers(out IReadOnlyList<RiverFeature> rivers)
    {
        rivers = Array.Empty<RiverFeature>();
        var path = GameDataLoader.FindDataFile("gfx", "water", "river_courses.bin.gz");
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
        try
        {
            using var file = File.OpenRead(path);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var reader = new BinaryReader(gzip);
            if (reader.ReadUInt32() != Magic) return false;
            var count = reader.ReadInt32();
            if (count is < 1 or > 100_000) return false;
            var read = new List<RiverFeature>(count);
            for (var i = 0; i < count; i++)
            {
                var rank = reader.ReadByte();
                var points = new HydroPoint[Math.Clamp(reader.ReadInt32(), 0, 1_000_000)];
                for (var p = 0; p < points.Length; p++)
                    points[p] = new HydroPoint(reader.ReadSingle(), reader.ReadSingle());
                if (points.Length > 1) read.Add(new RiverFeature("", rank, new[] { points }));
            }
            rivers = read;
            return true;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            GD.PushWarning($"[dof] river courses could not be read, drawing the raster's: {exception.Message}");
            return false;
        }
    }

    private static bool TryReadLakeShores(int width, int height, out byte[] shores)
    {
        shores = Array.Empty<byte>();
        var path = GameDataLoader.FindDataFile("gfx", "water", "lake_shores.png");
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
        using var image = Image.LoadFromFile(path);
        if (image is null || image.IsEmpty() || image.GetWidth() != width || image.GetHeight() != height) return false;
        if (image.GetFormat() != Image.Format.L8 && image.GetFormat() != Image.Format.R8) image.Convert(Image.Format.L8);
        var data = image.GetData();
        if (data.Length != width * height) return false;
        shores = data;
        return true;
    }
}
