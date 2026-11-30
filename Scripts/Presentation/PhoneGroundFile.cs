using System;
using System.IO;

namespace DealOrForce;

/// <summary>
/// The baked ground as a phone holds it: <c>ground_phone.bin</c>, beside the pair of pictures it was
/// made from (Tools/TerrainCompiler/bake_ground_phone.py; found by TerrainCatalog.GroundPhonePath).
///
/// The desktop decodes <c>ground_color</c> and <c>ground_light</c> and packs them for its card as it
/// loads. A phone can do neither: the light alone is 131 million points, and its card reads other
/// formats. So the pair is made smaller and packed once, offline, into formats every OpenGL ES 3 card
/// reads, and this file is handed to the card as it is. Its levels are the engine's own mipmap chain,
/// largest first: a device short of memory starts from a later one and holds a quarter.
/// </summary>
public static class PhoneGroundFile
{
    public const uint Magic = 0x47464F44; // DOFG
    public const int Version = 1;

    public enum Packing { Etc2Rgb8 = 1, Etc2R11 = 2, Astc8x8 = 3 }

    /// <summary>One picture from its first kept level down: what the engine's image is made of.</summary>
    public sealed record Picture(Packing Packing, int Width, int Height, int LevelCount, byte[] Levels);

    /// <summary>The smallest side a level of this packing has; the chain stops halving there.</summary>
    public static int SmallestSide(Packing packing) => packing == Packing.Astc8x8 ? 8 : 4;

    /// <summary>
    /// Reads both pictures, leaving out the <paramref name="skipLevels"/> largest levels of each.
    /// <paramref name="colourBytes"/> and <paramref name="lightBytes"/> are the sizes of the pair lying
    /// beside the file, or nought where the pair is not there: a file made from another pair is refused.
    /// </summary>
    public static bool TryRead(string path, long colourBytes, long lightBytes, int skipLevels,
        out Picture colour, out Picture light, out string why)
    {
        if (Read(path, colourBytes, lightBytes, skipLevels, out colour, out light, out why)) return true;
        colour = light = null;
        return false;
    }

    private static bool Read(string path, long colourBytes, long lightBytes, int skipLevels,
        out Picture colour, out Picture light, out string why)
    {
        colour = light = null;
        why = "";
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = new BinaryReader(stream);
            if (reader.ReadUInt32() != Magic || reader.ReadInt32() != Version) { why = "not a phone ground of this version"; return false; }
            long madeFromColour = reader.ReadInt64(), madeFromLight = reader.ReadInt64();
            if ((colourBytes > 0 && madeFromColour > 0 && colourBytes != madeFromColour) ||
                (lightBytes > 0 && madeFromLight > 0 && lightBytes != madeFromLight))
            { why = "made from another pair of pictures"; return false; }
            var pictures = reader.ReadInt32();
            if (pictures is < 2 or > 8) { why = "unexpected number of pictures"; return false; }
            for (var index = 0; index < pictures; index++)
            {
                int kind = reader.ReadInt32(), code = reader.ReadInt32();
                int width = reader.ReadInt32(), height = reader.ReadInt32(), levels = reader.ReadInt32();
                if (width < 8 || height < 8 || width > 16384 || height > 16384 || levels is < 1 or > 16 ||
                    !Enum.IsDefined(typeof(Packing), code))
                { why = "a picture's header is not sound"; return false; }
                var sizes = new int[levels];
                long sum = 0;
                for (var level = 0; level < levels; level++) { sizes[level] = reader.ReadInt32(); if (sizes[level] <= 0) { why = "an empty level"; return false; } sum += sizes[level]; }
                var total = reader.ReadInt32();
                if (total != sum || stream.Position + total > stream.Length) { why = "the levels do not add up"; return false; }
                var packing = (Packing)code;
                var skip = Math.Clamp(skipLevels, 0, levels - 1);
                long skipped = 0;
                for (var level = 0; level < skip; level++)
                {
                    skipped += sizes[level];
                    width = Math.Max(SmallestSide(packing), width >> 1);
                    height = Math.Max(SmallestSide(packing), height >> 1);
                }
                stream.Seek(skipped, SeekOrigin.Current);
                var kept = reader.ReadBytes((int)(total - skipped));
                if (kept.Length != total - skipped) { why = "the file is cut short"; return false; }
                var picture = new Picture(packing, width, height, levels - skip, kept);
                if (kind == 0) colour = picture;
                else if (kind == 1) light = picture;
            }
            if (colour is null || light is null) { why = "the colour or the light is missing"; return false; }
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            why = exception.Message;
            return false;
        }
    }
}
