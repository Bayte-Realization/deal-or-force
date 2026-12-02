using System;

namespace DealOrForce;

/// <summary>
/// The far light: the smaller levels of the baked light, each lit at its own scale, kept in one
/// picture beside the light (<c>ground_light_far</c>, Tools/TerrainCompiler/bake_ground.py, bake_far).
///
/// A card draws a far-away picture from its mipmaps, and a mipmap is an average. The average of a
/// hillshade is grey: the lit and the shaded side of a ridge a few texels wide cancel, so from the
/// height a country is looked at from the mountains were gone. These levels take the averages' place
/// (<see cref="BlockCompression.Bc4Chain(byte[],int,int,byte[][])"/>); a ground without the picture
/// keeps its averages. Engine-free, so it is tested.
/// </summary>
public static class GroundLightLevels
{
    public const string FileStem = "ground_light_far";

    public readonly record struct Box(int X, int Y, int Width, int Height);

    private static int Up(int value) => (value + 7) / 8 * 8;

    /// <summary>
    /// Where each level lies in the picture, level 1 first, and the picture's size. Level 1 on the
    /// left, the rest in a column beside it; every origin on a multiple of eight with a gutter of
    /// eight, so no JPEG block holds two levels. The same sum as far_layout in bake_ground.py.
    /// </summary>
    public static Box[] Layout(int width, int height, out int sheetWidth, out int sheetHeight)
    {
        var count = 0;
        for (int w = width, h = height; w > 1 || h > 1; w = Math.Max(1, w >> 1), h = Math.Max(1, h >> 1)) count++;
        var boxes = new Box[count];
        sheetWidth = sheetHeight = 0;
        if (count == 0) return boxes;
        int lw = Math.Max(1, width >> 1), lh = Math.Max(1, height >> 1);
        boxes[0] = new Box(0, 0, lw, lh);
        int x = Up(lw) + 8, y = 0;
        for (var level = 1; level < count; level++)
        {
            lw = Math.Max(1, lw >> 1);
            lh = Math.Max(1, lh >> 1);
            boxes[level] = new Box(x, y, lw, lh);
            y += Up(lh) + 8;
        }
        sheetWidth = count > 1 ? x + Up(boxes[1].Width) : Up(boxes[0].Width);
        sheetHeight = Math.Max(Up(boxes[0].Height), y);
        return boxes;
    }

    /// <summary>
    /// The levels cut out of the picture, level 1 first, for a light of this size. Null when the
    /// picture was made for a light of another size: the light then keeps its averages.
    /// </summary>
    public static byte[][] Cut(byte[] sheet, int sheetWidth, int sheetHeight, int lightWidth, int lightHeight)
    {
        if (sheet is null) return null;
        var boxes = Layout(lightWidth, lightHeight, out var wantWidth, out var wantHeight);
        if (boxes.Length == 0 || sheetWidth != wantWidth || sheetHeight != wantHeight || sheet.Length < sheetWidth * sheetHeight)
            return null;
        var levels = new byte[boxes.Length][];
        for (var level = 0; level < boxes.Length; level++)
        {
            var box = boxes[level];
            var pixels = levels[level] = new byte[box.Width * box.Height];
            for (var row = 0; row < box.Height; row++)
                Buffer.BlockCopy(sheet, (box.Y + row) * sheetWidth + box.X, pixels, row * box.Width, box.Width);
        }
        return levels;
    }
}
