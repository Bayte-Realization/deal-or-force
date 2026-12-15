using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>Single-colour stamp art for editable banners. A contour contains x, y pairs
/// on a 100-unit square. Scan-convert once at catalogue load, never once per badge.</summary>
internal static class FlagMarks
{
    private static readonly Dictionary<string, FlagRaster> Marks = new(StringComparer.OrdinalIgnoreCase);
    public static void Clear() => Marks.Clear();
    public static FlagRaster Find(string sprite) => Marks.GetValueOrDefault(sprite);

    public static void Merge(JsonElement root, List<string> errors)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("flag_marks", out var body)) return;
        if (body.ValueKind != JsonValueKind.Object) { errors?.Add("flag_marks: expected an object."); return; }
        foreach (var mark in body.EnumerateObject())
        {
            if (!mark.Name.StartsWith("stamp_", StringComparison.Ordinal) || mark.Value.ValueKind != JsonValueKind.Array ||
                mark.Value.GetArrayLength() is < 1 or > 48 || (Marks.Count >= 128 && !Marks.ContainsKey(mark.Name)))
            {
                errors?.Add($"Invalid stamp name or contour count: {mark.Name}");
                continue;
            }
            var raster = new FlagRaster(200, 200);
            bool valid = true;
            foreach (var contour in mark.Value.EnumerateArray())
                if (!Paint(raster, contour)) { valid = false; break; }
            if (valid) Marks[mark.Name] = raster;
            else errors?.Add($"Invalid outline in {mark.Name}. Expected 3–128 x,y pairs in [0,100].");
        }
    }

    private static bool Paint(FlagRaster mask, JsonElement contour)
    {
        if (contour.ValueKind != JsonValueKind.Array || contour.GetArrayLength() is < 6 or > 256 ||
            contour.GetArrayLength() % 2 != 0) return false;
        Span<int> points = stackalloc int[contour.GetArrayLength()];
        int next = 0;
        foreach (var item in contour.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out int n) || n is < 0 or > 100)
                return false;
            points[next++] = n * 2;
        }
        Span<float> crossings = stackalloc float[points.Length / 2];
        for (int row = 0; row < mask.Height; row++)
        {
            float y = row + 0.5f;
            int count = 0;
            for (int i = 0, j = points.Length - 2; i < points.Length; j = i, i += 2)
            {
                int a = points[j + 1], b = points[i + 1];
                if ((a > y) == (b > y)) continue;
                crossings[count++] = points[j] + (points[i] - points[j]) * ((y - a) / (b - a));
            }
            crossings[..count].Sort();
            for (int i = 1; i < count; i += 2)
                for (int x = (int)MathF.Ceiling(crossings[i - 1] - .5f); x + .5f < crossings[i]; x++)
                    mask.Set(x, row, 1, 1, 1, 1);
        }
        return true;
    }
}
