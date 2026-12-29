using System;

namespace DealOrForce.Simulation;

/// <summary>Fictional regional branches, reached only after authored flags and mod overrides.
/// Use the founding key to difference the parent's motif, never a campaign random draw.</summary>
internal static class RegionalHeraldry
{
    private const string Parchment = "#fff2cc", White = "#fffdf2", Gold = "#ffca45",
        Scarlet = "#b71d2e", Crimson = "#861132", Azure = "#144f9c", Blue = "#142f72",
        Black = "#191b29", Green = "#075043", Teal = "#076468", Purple = "#4a2759";

    // Finalize the FNV key before splitting it into independent fields. Adjacent
    // tags otherwise exhibit correlated orientation, tint and device choices.
    private static uint Mix(uint value)
    {
        unchecked
        {
            value ^= value >> 16;
            value *= 0x7feb352d;
            value ^= value >> 15;
            value *= 0x846ca68b;
            return value ^ (value >> 16);
        }
    }

    internal static void Put(FlagDesign d, string shape, string colour,
        float size, float x = .5f, float y = .5f, float angle = 0)
    {
        bool sprite = shape.StartsWith("stamp_", StringComparison.Ordinal);
        d.Emblems.Add(new FlagEmblem {
            Shape = sprite ? "diamond" : shape,
            Sprite = sprite && FlagMarks.Find(shape) != null ? shape : "",
            Colour = colour, Size = size, X = x, Y = y, Rotation = angle
        });
    }

    private static void Border(FlagDesign d, string ground, string line, bool atSides)
    {
        d.Pattern = atSides ? "vertical" : "horizontal";
        d.Colours = new() { line, ground, line };
        d.Weights = new() { 1, atSides ? 19 : 13, 1 };
    }

    internal readonly record struct BranchArms(string Field, string Metal, string Device, bool RedField);

    // Only the generic horizontal seal was retired. Give the inherited device its
    // own field with clear space around the silhouette at counter scale.
    internal static void DrawDividedField(FlagDesign d, BranchArms arms, string mark, uint key)
    {
        var (field, metal, device, redField) = arms;
        var second = redField ? Blue : Scarlet;
        switch (Mix(key) % 3)
        {
            case 0:
                d.Pattern = "diagonal";
                d.Colours = new() { field, second, metal };
                Put(d, device, metal, .45f, .205f, .26f);
                Put(d, mark, metal, .34f, .8f, .73f);
                break;
            case 1:
                d.Pattern = "vertical";
                d.Colours = new() { field, metal, second };
                d.Weights = new() { 13, 1, 6 };
                Put(d, device, metal, .71f, .325f);
                Put(d, mark, metal, .25f, .85f, .28f);
                Put(d, mark, metal, .25f, .85f, .72f);
                break;
            default:
                d.Pattern = "hoist_triangle";
                d.Colours = new() { second, field, second };
                d.Weights = new() { 2, 11, 2 };
                d.Accent = metal;
                Put(d, mark, field, .32f, .16f);
                Put(d, device, metal, .58f, .7f);
                break;
        }
    }

    internal static FlagDesign Draw(string family, string period, uint key)
    {
        uint h = Mix(key);
        bool early = period == "1619";
        bool sides = (h & 1) != 0;
        string light = (h & 2) != 0 ? Gold : White;
        string dark = ((h >> 2) % 6) switch
        {
            0 => Blue, 1 => Crimson, 2 => Green, 3 => Black, 4 => Purple, _ => Teal
        };
        var local = ((h >> 7) % 8) switch
        {
            0 => "stamp_gate", 1 => "stamp_lion", 2 => "stamp_peaks", 3 => "stamp_horse",
            4 => "stamp_olive", 5 => "stamp_quill", 6 => "stamp_river", _ => "stamp_eagle"
        };
        var d = new FlagDesign { Ratio = early ? 1.32f : 1.55f };
        switch (family)
        {
            case "ott": case "tur":
                // Hoist and fly carry related but unequal devices: visible at unit-counter size.
                string field = (h & 16) != 0 ? Scarlet : Green;
                string flap = (h & 16) != 0 ? Green : Scarlet;
                d.Pattern = "vertical";
                d.Colours = new() { field, light, flap };
                bool wide = (h & 1024) != 0;
                d.Weights = wide ? new() { 13, 1, 11 } : new() { 16, 1, 8 };
                Put(d, "crescent", light, wide ? .53f : .63f, wide ? .26f : .31f);
                string charge = ((h >> 11) % 5) switch
                {
                    0 => "stamp_gate", 1 => "stamp_palm", 2 => "stamp_dhow",
                    3 => "stamp_olive", _ => "stamp_peaks"
                };
                if (wide)
                {
                    Put(d, charge, light, .49f, .78f);
                    if ((h & 32) != 0) Put(d, "eight_point_star", light, .2f, .33f);
                    break;
                }
                Put(d, charge, light, .34f, .84f);
                if (early || sides)
                    foreach (float y in new[] { .18f, .82f }) Put(d, "eight_point_star", light, .17f, .84f, y);
                if ((h & 32) != 0) Put(d, "eight_point_star", light, .23f, .39f);
                break;

            case "sco": case "esp":
                bool scots = family == "sco";
                d.Pattern = "saltire";
                d.Colours = scots ? new() { (h & 16) != 0 ? Blue : Azure, White } :
                    new() { early ? Parchment : White, (h & 16) != 0 ? Scarlet : Crimson };
                // Keep the saltire clear. The widest field is next to the staff.
                var badge = scots ? light : dark;
                Put(d, local, badge, .34f, .155f);
                if (sides) Put(d, local, badge, .34f, .845f);
                else if ((h & 0x8000) != 0) Put(d, (h & 64) != 0 ? "stamp_gate" : "stamp_lion", badge, .32f, .845f);
                if ((h & 1024) != 0)
                {
                    var small = ((h >> 16) % 4) switch
                    {
                        0 => "diamond", 1 => "eight_point_star", 2 => "disc", _ => "star"
                    };
                    Put(d, small, badge, .16f, .5f, .135f);
                    Put(d, small, badge, .16f, .5f, .865f);
                }
                break;

            case "eng": case "gbr": case "british_isles":
                d.Pattern = "cross";
                d.Colours = new() { White, (h & 16) != 0 ? Scarlet : Crimson };
                Put(d, local, dark, .32f, .2f, .2f);
                if (sides) Put(d, local, dark, .32f, .8f, .8f);
                else Put(d, (h & 64) != 0 ? "stamp_lion" : "stamp_gate", dark, .32f, .8f, .2f);
                break;

            case "fra":
                var arms = early ? "stamp_lily" : "stamp_eagle";
                var sky = (h & 16) != 0 ? Azure : Blue;
                var fly = (h & 32) != 0 ? Crimson : Scarlet;
                if ((h & 1024) != 0)
                {
                    d.Pattern = "horizontal";
                    string tail = ((h >> 16) % 3) switch { 0 => fly, 1 => White, _ => sky };
                    d.Colours = new() { sky, light, tail };
                    d.Weights = new() { 11, 1, 5 };
                    if (sides)
                        Put(d, local, light, .46f, .5f, .32f);
                    else
                    {
                        Put(d, arms, Gold, .42f, .5f, .32f);
                        Put(d, local, tail == White ? sky : White, .245f, .5f, .835f);
                    }
                    Put(d, arms, Gold, .3f, .17f, .32f);
                    Put(d, arms, Gold, .3f, .83f, .32f);
                }
                else
                {
                    d.Pattern = "vertical";
                    d.Colours = new() { fly, light, sky };
                    d.Weights = new() { 10, 1, 14 };
                    Put(d, local, light, .43f, .2f);
                    if (sides)
                    {
                        Put(d, arms, Gold, .33f, .72f, .28f);
                        Put(d, arms, Gold, .33f, .72f, .72f);
                    }
                    else Put(d, arms, Gold, .6f, .72f);
                }
                break;

            case "jpn":
                Border(d, dark, light, sides);
                // A ring of petals, with equally spaced plain negative space.
                int count = 3 + (int)((h >> 11) % 5);
                Put(d, "disc", light, .75f);
                Put(d, "disc", dark, .66f);
                for (int i = 0; i < count; ++i)
                {
                    float angle = MathF.Tau * i / count;
                    Put(d, "disc", light, count < 6 ? .20f : .155f,
                        .5f + MathF.Sin(angle) * .198f / d.Ratio, .5f - MathF.Cos(angle) * .198f);
                }
                Put(d, "disc", light, .148f);
                break;

            case "mig": case "qin": case "chn":
                bool reverse = (h & 32) != 0;
                var silk = reverse ? light : dark;
                var ink = reverse ? dark : light;
                Border(d, silk, ink, sides);
                var stamp = family == "mig" && early && (h & 128) != 0
                    ? "stamp_ming" : (h & 64) != 0 ? "stamp_dragon" : "stamp_cloud";
                Put(d, stamp, ink, .72f);
                if ((h & 256) != 0)
                {
                    Put(d, "stamp_peaks", ink, .19f, .15f, .77f);
                    Put(d, "stamp_peaks", ink, .19f, .85f, .77f);
                }
                break;

            case "swe": case "dnk": case "nor":
                var sea = family == "swe" ? (early ? Blue : Azure) : (early ? Crimson : Scarlet);
                string cloth = family == "swe" ? Gold : White;
                d.Pattern = "nordic_cross";
                d.Colours = family == "nor" ? new() { sea, White, Blue } : new() { sea, cloth };
                Put(d, local, light, .31f, .72f, .2f);
                if (sides) Put(d, local, light, .31f, .72f, .8f);
                if ((h & 0x800) != 0) Put(d, "eight_point_star", cloth, .19f, .13f, .2f);
                break;

            case "nld": case "hab": case "aut":
                d.Pattern = "horizontal";
                bool dutch = family == "nld";
                string upper = dutch && early ? "#df691e" : Scarlet;
                string lower = dutch ? Blue : Scarlet;
                d.Colours = new() { upper, White, lower };
                d.Weights = new() { 3, 5, 3 };
                Put(d, local, dark, .39f);
                var flanking = dutch ? "stamp_dhow" : "stamp_eagle";
                if (sides)
                {
                    Put(d, flanking, dark, .23f, .16f);
                    Put(d, flanking, dark, .23f, .84f);
                }
                else if ((h & 32) != 0) Put(d, flanking, White, .19f, .13f, .14f);
                break;

            case "plc": case "pol": case "prt":
                bool polish = family is "plc" or "pol";
                string baseColour = polish ? (early ? Crimson : Scarlet) : Blue;
                var figure = polish ? "stamp_eagle" : "stamp_gate";
                d.Pattern = "vertical";
                d.Colours = new() { baseColour, light, dark };
                d.Weights = new() { 15, 1, 9 };
                Put(d, figure, polish ? White : light, .59f, .3f);
                Put(d, local, light, .36f, .82f);
                if (sides)
                {
                    Put(d, "diamond", light, .17f, .82f, .18f);
                    Put(d, "diamond", light, .17f, .82f, .82f);
                }
                break;

            case "mug": case "irn":
                bool mughal = family == "mug";
                string ground = mughal ? ((h & 16) != 0 ? Green : Crimson) : dark;
                Border(d, ground, light, sides);
                // Keep the sun and animal readable even on the smallest counters.
                if (mughal)
                {
                    Put(d, "sun", light, .55f, .5f, .37f);
                    Put(d, (h & 32) != 0 ? "stamp_lotus" : "stamp_olive", light, .27f, .5f, .77f);
                }
                else
                {
                    Put(d, "sun", Gold, .41f, .56f, .29f);
                    Put(d, "stamp_lion", light, .55f, .49f, .62f);
                }
                if ((h & 256) != 0 || mughal)
                {
                    Put(d, local, light, .21f, .16f);
                    Put(d, local, light, .21f, .84f);
                }
                break;

            default:
                return null;
        }
        return d;
    }
}
