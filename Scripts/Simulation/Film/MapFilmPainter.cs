using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>The film's colours, as 0xRRGGBB. The skin's where it has a word for them.</summary>
public sealed class MapFilmStyle
{
    /// <summary>Land no flag flies over: the grey the map itself gives it.</summary>
    public const uint Nobody = MapBorders.UnownedColour >> 8;

    public uint Sea = 0x26333F;
    public uint Border = 0x1C2230;
    public uint Plate = 0x171615;
    public uint Rule = 0x3D3B38;
    public uint Bright = 0xF2F0EC;
    public uint Plain = 0xD4D1CA;
    public uint Quiet = 0x9E9A92;

    public static MapFilmStyle FromSkin() => new()
    {
        Border = Token("map.border_country", 0x1C2230), Plate = Token("shell.plate_bottom", 0x171615),
        Rule = Token("shell.engrave", 0x3D3B38), Bright = Token("shell.paper", 0xF2F0EC),
        Plain = Token("shell.paper_muted", 0xD4D1CA), Quiet = Token("shell.paper_faint", 0x9E9A92)
    };

    private static uint Token(string token, uint fallback) =>
        InterfaceSkin.Has(token) ? Rgb(InterfaceSkin.Colour(token), fallback) : fallback;

    /// <summary>"#RRGGBB" (an alpha after it is dropped), or the fallback for anything else.</summary>
    public static uint Rgb(string hex, uint fallback)
    {
        var text = (hex ?? "").Trim().TrimStart('#');
        if (text.Length is not (6 or 8)) return fallback;
        return uint.TryParse(text.AsSpan(0, 6), System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : fallback;
    }
}

/// <summary>A written line as the film carries it: how much ink each of its pixels holds.</summary>
public sealed record MapFilmText(int Width, int Height, byte[] Ink)
{
    public static readonly MapFilmText Empty = new(0, 0, Array.Empty<byte>());
}

public enum MapFilmFace
{
    /// <summary>The year in the corner.</summary>
    Year,

    /// <summary>The title of a chapter.</summary>
    Heading,

    /// <summary>Everything else.</summary>
    Body
}

/// <summary>Whoever can write: the engine's text server in the game, blocks on the test stand.</summary>
public interface IMapFilmLettering
{
    /// <summary>One line of text, cut with an ellipsis at <paramref name="maxWidth"/> pixels.</summary>
    MapFilmText Write(string text, MapFilmFace face, int pixels, int maxWidth);
}

/// <summary>The words of one frame, written and placed, ready to be laid over the map off the main thread.</summary>
public sealed class MapFilmPage
{
    internal readonly record struct Line(MapFilmText Text, int X, int Y, uint Colour);

    internal readonly List<Line> Lines = new(8);

    internal void Add(MapFilmText text, int x, int y, uint colour)
    {
        if (text is { Width: > 0, Height: > 0 }) Lines.Add(new Line(text, x, y, colour));
    }
}

/// <summary>
/// Where things stand in a frame. The map fills the width from 84 N to 60 S - Antarctica has no
/// countries - and below it lies a plate for the words: the year in the left corner, the chapter
/// and the events beside it. Measured on a 1920 frame and scaled from there.
/// </summary>
public sealed class MapFilmLayout
{
    public const float North = 84f, South = -60f;

    public int Width { get; }
    public int Height { get; }
    public int MapHeight { get; }
    public float Scale { get; }

    public MapFilmLayout(int width, int height)
    {
        Width = Math.Max(64, width);
        Height = Math.Max(36, height);
        MapHeight = Math.Min(Height, (int)MathF.Round(Width * (North - South) / 360f));
        Scale = Width / 1920f;
    }

    private int At(float value) => (int)MathF.Round(value * Scale);

    public int RuleX => At(400f);
    public int RuleTop => MapHeight + At(28f);
    public int RuleBottom => Height - At(28f);

    /// <summary>Writes one frame's words. The caller is on the thread the lettering works on.</summary>
    public MapFilmPage Page(MapFilmShot shot, IMapFilmLettering lettering, MapFilmStyle style)
    {
        var page = new MapFilmPage();
        int left = At(48f), narrow = RuleX - At(24f) - left, column = RuleX + At(36f), wide = Width - At(40f) - column;
        page.Add(lettering.Write(shot.YearText, MapFilmFace.Year, At(108f), narrow), left, MapHeight + At(44f), style.Bright);
        page.Add(lettering.Write(shot.Countries, MapFilmFace.Body, At(26f), narrow), left + At(4f), MapHeight + At(198f), style.Quiet);
        page.Add(lettering.Write(shot.Heading, MapFilmFace.Heading, At(34f), wide), column, MapHeight + At(28f), style.Bright);
        for (var index = 0; index < shot.Lines.Length && index < MapFilmScript.ChapterLines; index++)
            page.Add(lettering.Write(shot.Lines[index], MapFilmFace.Body, At(26f), wide), column, MapHeight + At(80f + 42f * index), style.Plain);
        for (var index = 0; index < shot.News.Length && index < MapFilmScript.NewsSlots; index++)
            page.Add(lettering.Write(shot.News[index], MapFilmFace.Body, At(26f), wide), column, MapHeight + At(196f + 42f * index), style.Quiet);
        return page;
    }
}

/// <summary>
/// Draws one frame into a picture of three bytes a pixel: the sea, every country in its colour,
/// a line of ink where two of them meet, and the plate with the words.
///
/// A film pixel stands for a block of map cells, and which province speaks for it is settled
/// once: the one with the most cells in the block, land before water on a tie, so an island does
/// not go under because it is small. After that a year is one look-up a pixel.
///
/// One ink for every border and no shade for coasts, on purpose: an animated picture has 256
/// colours a frame, and a world of two hundred countries with a darker rim each would need six
/// hundred.
/// </summary>
public sealed class MapFilmPainter
{
    /// <summary>Steps of ink in a letter's edge: enough to look smooth, few enough to spare the palette.</summary>
    private const int InkSteps = 8;

    private readonly MapFilmLayout _layout;
    private readonly MapFilmStyle _style;
    private readonly ushort[] _provinces;
    private readonly uint[] _colours = new uint[ushort.MaxValue + 1];
    private readonly bool _wideBorders;

    public MapFilmPainter(MapFilmLayout layout, MapFilmStyle style, ProvinceTopology map, IReadOnlyDictionary<int, uint> colours)
        : this(layout, style, map.CellToProvince, map.Width, map.Height, map.ProvinceCount, map.IsWater, colours)
    {
    }

    public MapFilmPainter(MapFilmLayout layout, MapFilmStyle style, ushort[] cells, int mapWidth, int mapHeight, int provinceCount,
        Func<int, bool> isWater, IReadOnlyDictionary<int, uint> colours)
    {
        _layout = layout;
        _style = style;
        _wideBorders = layout.Width >= 1600;
        Array.Fill(_colours, MapFilmStyle.Nobody);
        foreach (var (index, colour) in colours)
            if ((uint)index < (uint)_colours.Length && index > 0) _colours[index] = colour;
        var land = new bool[provinceCount + 1];
        for (var province = 1; province <= provinceCount; province++) land[province] = !isWater(province);
        _provinces = Reduce(layout, cells, mapWidth, mapHeight, land);
    }

    /// <summary>The province of a film pixel, 0 for water: for the tests.</summary>
    internal int ProvinceAt(int x, int y) => _provinces[y * _layout.Width + x];

    private static ushort[] Reduce(MapFilmLayout layout, ushort[] cells, int mapWidth, int mapHeight, bool[] land)
    {
        var reduced = new ushort[layout.Width * layout.MapHeight];
        Span<ushort> seen = stackalloc ushort[64];
        Span<int> votes = stackalloc int[64];
        var top = (90f - MapFilmLayout.North) / 180f * mapHeight;
        var span = (MapFilmLayout.North - MapFilmLayout.South) / 180f * mapHeight;
        for (var y = 0; y < layout.MapHeight; y++)
        {
            var y0 = Math.Clamp((int)(top + span * y / layout.MapHeight), 0, mapHeight - 1);
            var y1 = Math.Clamp((int)(top + span * (y + 1) / layout.MapHeight), y0 + 1, mapHeight);
            for (var x = 0; x < layout.Width; x++)
            {
                var x0 = (int)((long)x * mapWidth / layout.Width);
                var x1 = Math.Clamp((int)((long)(x + 1) * mapWidth / layout.Width), x0 + 1, mapWidth);
                var kinds = 0;
                for (var cy = y0; cy < y1; cy++)
                {
                    var row = cy * mapWidth;
                    for (var cx = x0; cx < x1; cx++)
                    {
                        var province = cells[row + cx];
                        if (province >= land.Length || !land[province]) province = 0;
                        var at = 0;
                        while (at < kinds && seen[at] != province) at++;
                        if (at == kinds)
                        {
                            if (kinds == seen.Length) continue;
                            seen[kinds] = province;
                            votes[kinds++] = 0;
                        }
                        votes[at]++;
                    }
                }
                var best = 0;
                for (var at = 1; at < kinds; at++)
                    if (votes[at] > votes[best] || votes[at] == votes[best] && seen[best] == 0) best = at;
                reduced[y * layout.Width + x] = kinds == 0 ? (ushort)0 : seen[best];
            }
        }
        return reduced;
    }

    /// <summary>Bytes a frame's picture takes.</summary>
    public int PictureBytes => _layout.Width * _layout.Height * 3;

    /// <summary>The whole frame: the map as it is owned, the plate under it, and the page's words on the plate.</summary>
    public void Paint(ushort[] owners, MapFilmPage page, byte[] rgb)
    {
        PaintMap(owners, rgb);
        PaintPlate(rgb);
        if (page is null) return;
        foreach (var line in page.Lines) Letter(line, rgb);
    }

    private void PaintMap(ushort[] owners, byte[] rgb)
    {
        int width = _layout.Width, height = _layout.MapHeight, write = 0;
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++, write += 3)
            {
                var province = _provinces[row + x];
                if (province == 0) { Put(rgb, write, _style.Sea); continue; }
                var owner = province < owners.Length ? owners[province] : (ushort)0;
                // East wraps, because the world does; the edges above and below stop.
                var edge = Foreign(owners, owner, row + (x + 1 == width ? 0 : x + 1)) ||
                           y + 1 < height && Foreign(owners, owner, row + width + x) ||
                           _wideBorders && (Foreign(owners, owner, row + (x == 0 ? width - 1 : x - 1)) ||
                                            y > 0 && Foreign(owners, owner, row - width + x));
                Put(rgb, write, edge ? _style.Border : _colours[owner]);
            }
        }
    }

    private bool Foreign(ushort[] owners, ushort owner, int cell)
    {
        var province = _provinces[cell];
        return province != 0 && (province < owners.Length ? owners[province] : 0) != owner;
    }

    private void PaintPlate(byte[] rgb)
    {
        var width = _layout.Width;
        for (var y = _layout.MapHeight; y < _layout.Height; y++)
        {
            var write = y * width * 3;
            // A hairline where the map meets the plate.
            var colour = y == _layout.MapHeight ? _style.Rule : _style.Plate;
            for (var x = 0; x < width; x++, write += 3) Put(rgb, write, colour);
        }
        for (var y = _layout.RuleTop; y < _layout.RuleBottom; y++) Put(rgb, (y * width + _layout.RuleX) * 3, _style.Rule);
    }

    private void Letter(MapFilmPage.Line line, byte[] rgb)
    {
        var text = line.Text;
        for (var y = 0; y < text.Height; y++)
        {
            var row = line.Y + y;
            if (row < _layout.MapHeight || row >= _layout.Height) continue;
            for (var x = 0; x < text.Width; x++)
            {
                var column = line.X + x;
                if (column < 0 || column >= _layout.Width) continue;
                var ink = (text.Ink[y * text.Width + x] * InkSteps + 127) / 255;
                if (ink == 0) continue;
                var write = (row * _layout.Width + column) * 3;
                rgb[write] = Blend(rgb[write], (byte)(line.Colour >> 16), ink);
                rgb[write + 1] = Blend(rgb[write + 1], (byte)(line.Colour >> 8), ink);
                rgb[write + 2] = Blend(rgb[write + 2], (byte)line.Colour, ink);
            }
        }
    }

    private static byte Blend(byte under, byte over, int ink) => (byte)((under * (InkSteps - ink) + over * ink) / InkSteps);

    private static void Put(byte[] rgb, int at, uint colour)
    {
        rgb[at] = (byte)(colour >> 16);
        rgb[at + 1] = (byte)(colour >> 8);
        rgb[at + 2] = (byte)colour;
    }
}
