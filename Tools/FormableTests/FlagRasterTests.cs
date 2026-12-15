using System;
using DealOrForce.Simulation;

internal static class FlagRasterTests
{
    [TestSuite("--flag-raster-only", Order = 3318,
        Description = "Flag scanlines: subpixel edges, clipped rotations, transparent sprites and layer order.")]
    public static void Run()
    {
        var flag = new FlagDesign { Ratio = 1, Pattern = "vertical", Colours = new() { "#000", "#fff" } };
        // At an odd width the two left samples and the two right samples straddle
        // the stripe boundary. A reused scanline must not leak the previous ink.
        var vertical = flag.Render(5);
        for (int y = 0; y < 5; y++) Pixel(vertical, 2, y, "#808080");
        flag.Pattern = "horizontal";
        flag.Weights = new() { 1, 3 };
        var horizontal = flag.Render(6);
        for (int x = 0; x < 6; x++) Pixel(horizontal, x, 1, "#808080");

        // A 45-degree square extends beyond its unrotated radius in both axes.
        flag.Pattern = "solid";
        flag.Colours = new() { "#000" };
        flag.Weights.Clear();
        var stamp = new FlagEmblem { Sprite = "raster_test", Rotation = 45, Size = 0.5f };
        flag.Emblems.Add(stamp);
        var opaque = new FlagRaster(1, 1, new byte[] { 255, 255, 255, 255 });
        var turned = flag.Render(80, _ => opaque);
        Pixel(turned, 66, 39, "#ffffff");
        Pixel(turned, 13, 39, "#ffffff");
        Pixel(turned, 39, 66, "#ffffff");
        Pixel(turned, 39, 13, "#ffffff");
        Pixel(turned, 70, 39, "#000000");
        Pixel(flag.Render(80), 39, 39, "#000000");

        // Off-sheet centre and a wide uncoloured sprite. Only the green half
        // reaches the flag. The sprite must preserve its 2:1 aspect ratio.
        var wide = new FlagRaster(2, 1, new byte[] { 255, 0, 0, 255, 0, 255, 0, 255 });
        stamp.X = -0.05f;
        stamp.Colour = "";
        stamp.Rotation = 0;
        var edge = flag.Render(80, _ => wide);
        Pixel(edge, 3, 39, "#00ff00");
        Pixel(edge, 3, 25, "#000000");
        Pixel(edge, 17, 39, "#000000");

        // Two 128/255 alpha masks on #002040. Changing paint order swaps the
        // dominant channel, without changing any pixels returned by a prior call.
        flag.Colours[0] = "#002040";
        stamp.X = 0.5f;
        stamp.Colour = "#ff0000";
        stamp.Size = 2;
        flag.Emblems.Add(new FlagEmblem { Sprite = "raster_test", Colour = "#0000ff", Size = 2 });
        var half = new FlagRaster(1, 1, new byte[] { 255, 255, 255, 128 });
        var calls = 0;
        var blueLast = flag.Render(80, _ => { calls++; return half; });
        if (calls != 2) throw new Exception($"Sprite lookup count {calls}, expected once per layer.");
        flag.Emblems.Reverse();
        var redLast = flag.Render(80, _ => half);
        Pixel(blueLast, 0, 0, "#400890");
        Pixel(redLast, 0, 0, "#800850");
        Pixel(turned, 13, 39, "#ffffff");
        Console.WriteLine("PASS flag raster edges, clipped sprites, layer order and buffer reuse");
    }

    private static void Pixel(FlagRaster image, int x, int y, string expected)
    {
        if (image.Hex(x, y) != expected || image.Get(x, y).A != 1f)
            throw new Exception($"Flag pixel ({x},{y}) expected opaque {expected}, got {image.Hex(x, y)}.");
    }
}
