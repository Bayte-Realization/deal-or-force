using System;
using System.IO;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>One byte of land light and one byte of sea depth per sample, aligned to the
/// province raster. Only the editor uses these reduced layers; neither affects picking.</summary>
internal sealed record ScenarioMapRelief(int Width, int Height, byte[] Land, byte[] Sea)
{
    internal static Task<ScenarioMapRelief> LoadAsync(string mapId, bool phone)
    {
        // TerrainCatalog includes the active map and enabled data overlays. A format
        // preview can be on another map; never change the game's active map to read it.
        string PathFor(string file, string active)
        {
            if (mapId == MapCatalog.ActiveMapId) return active;
            if (MapCatalog.TryGet(mapId, out var pack) && !string.IsNullOrEmpty(pack.Directory))
            {
                var local = Path.Combine(pack.Directory, file);
                if (File.Exists(local)) return local;
            }
            return GameDataLoader.FindDataFile("map_data", file);
        }

        var height = PathFor("heightmap.png", TerrainCatalog.HeightPath);
        var depth = PathFor("bathymetry.png", TerrainCatalog.BathymetryPath);
        var strength = TerrainCatalog.ReliefShading;
        int w = phone ? 1440 : 2880, h = w / 2;
        return Task.Run(() =>
        {
            // Decode in sequence: release each full-sized source before opening the next.
            var land = Read(height, w, h);
            var sea = Read(depth, w, h);
            if (land is not null) Shade(land, w, h, strength, water: false);
            if (sea is not null) Shade(sea, w, h, strength, water: true);
            return new ScenarioMapRelief(w, h, land, sea);
        });
    }

    private static byte[] Read(string path, int width, int height)
    {
        if (!File.Exists(path)) return null;
        using var image = Image.LoadFromFile(path);
        if (image is null || image.IsEmpty()) return null;
        if (image.GetFormat() is not (Image.Format.L8 or Image.Format.R8)) image.Convert(Image.Format.L8);
        image.Resize(width, height, Image.Interpolation.Bilinear);
        return image.GetData();
    }

    private static void Shade(byte[] pixels, int width, int height, float strength, bool water)
    {
        // Light from the north-west. Preserve the previous unmodified scanline so
        // gradients can be computed in place. Longitude wraps at the date line.
        var north = new byte[width];
        Array.Copy(pixels, north, width);
        var step = width / 2880f;
        var gain = Math.Clamp(strength, 0f, 1f);
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var south = Math.Min(row + width, pixels.Length - width);
            var west = pixels[row + width - 1];
            var first = pixels[row];
            for (var x = 0; x < width; x++)
            {
                int i = row + x;
                var value = pixels[i];
                var east = x + 1 < width ? pixels[i + 1] : first;
                var slope = (east - west + pixels[south + x] - north[x]) * step;
                north[x] = west = value;
                // The height map spans 0–6400 m. Broad high plateaus get a slight
                // lift even where the local slope is flat. Bathymetry is light at
                // the shelf and dark in the abyss, as in the campaign's map shader.
                var tone = water
                    ? value + gain * 46 * slope / (21 + MathF.Abs(slope))
                    : 128 + gain * (155 * slope / (10 + MathF.Abs(slope)) + .29f * value);
                pixels[i] = (byte)Math.Clamp(tone, 0f, 255f);
            }
        }
    }
}
