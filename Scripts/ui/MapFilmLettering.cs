using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The film's words, written by the engine's text server straight into bytes: no viewport, no
/// graphics card, so a phone, a computer and a headless run write the same letters.
///
/// The text server shapes a line (so a font without a letter falls back to one that has it) and
/// draws each glyph into an atlas it keeps in memory; from there a glyph is copied once and kept.
/// On the main thread only: the fonts belong to it.
/// </summary>
internal sealed class MapFilmLettering : IMapFilmLettering
{
    private const string Ellipsis = "…";
    private const int KeptLines = 96;

    private readonly record struct Glyph(int Width, int Height, Vector2 Offset, byte[] Ink);

    private readonly Dictionary<(string Text, MapFilmFace Face, int Pixels, int MaxWidth), MapFilmText> _lines = new();
    private readonly Dictionary<(ulong Font, int Pixels, long Index), Glyph> _glyphs = new();
    private readonly TextServer _server = TextServerManager.GetPrimaryInterface();

    private static Font FontOf(MapFilmFace face) => PresentationFonts.For(face switch
    {
        MapFilmFace.Year => "shell.serif_bold",
        MapFilmFace.Heading => "shell.serif_semibold",
        _ => "shell.serif"
    });

    public MapFilmText Write(string text, MapFilmFace face, int pixels, int maxWidth)
    {
        if (string.IsNullOrWhiteSpace(text) || pixels <= 0 || maxWidth <= 0) return MapFilmText.Empty;
        var key = (text, face, pixels, maxWidth);
        if (_lines.TryGetValue(key, out var kept)) return kept;
        // A caption lives for some years of the film; the years themselves come once each.
        if (_lines.Count >= KeptLines) _lines.Clear();
        return _lines[key] = Draw(Fit(text, face, pixels, maxWidth), FontOf(face), pixels, maxWidth);
    }

    /// <summary>The text itself, or as much of it as fits with an ellipsis after it.</summary>
    private static string Fit(string text, MapFilmFace face, int pixels, int maxWidth)
    {
        var font = FontOf(face);
        bool Fits(string candidate) => font.GetStringSize(candidate, HorizontalAlignment.Left, -1, pixels).X <= maxWidth;
        if (Fits(text)) return text;
        int low = 0, high = text.Length - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (Fits(text[..middle].TrimEnd() + Ellipsis)) low = middle;
            else high = middle - 1;
        }
        // Not through the middle of a letter written as two.
        if (low > 0 && char.IsHighSurrogate(text[low - 1])) low--;
        return text[..low].TrimEnd() + Ellipsis;
    }

    private MapFilmText Draw(string text, Font font, int pixels, int maxWidth)
    {
        using var line = new TextLine();
        line.AddString(text, font, pixels);
        var size = line.GetSize();
        int width = Math.Clamp((int)MathF.Ceiling(size.X) + 2, 1, maxWidth + 2), height = Math.Max(1, (int)MathF.Ceiling(size.Y) + 2);
        var ink = new byte[width * height];
        var pen = new Vector2(0f, line.GetLineAscent());
        foreach (var shaped in _server.ShapedTextGetGlyphs(line.GetRid()))
        {
            var advance = shaped["advance"].AsSingle();
            var repeat = Math.Max(1, shaped["repeat"].AsInt32());
            var offset = shaped["offset"].AsVector2();
            var face = shaped["font_rid"].AsRid();
            var index = shaped["index"].AsInt64();
            for (var time = 0; time < repeat; time++, pen.X += advance)
                if (face.IsValid && index != 0)
                    Stamp(GlyphOf(face, shaped["font_size"].AsInt32(), index), pen + offset, ink, width, height);
        }
        return new MapFilmText(width, height, ink);
    }

    private static void Stamp(Glyph glyph, Vector2 at, byte[] ink, int width, int height)
    {
        int left = (int)MathF.Round(at.X + glyph.Offset.X), top = (int)MathF.Round(at.Y + glyph.Offset.Y);
        for (var y = 0; y < glyph.Height; y++)
        {
            var row = top + y;
            if (row < 0 || row >= height) continue;
            for (var x = 0; x < glyph.Width; x++)
            {
                var column = left + x;
                if (column < 0 || column >= width) continue;
                var write = row * width + column;
                // Neighbours may overlap by a hair; the darker of the two is the letter's edge.
                ink[write] = Math.Max(ink[write], glyph.Ink[y * glyph.Width + x]);
            }
        }
    }

    private Glyph GlyphOf(Rid font, int pixels, long index)
    {
        var key = (font.Id, pixels, index);
        if (_glyphs.TryGetValue(key, out var known)) return known;
        return _glyphs[key] = ReadGlyph(font, new Vector2I(pixels, 0), index);
    }

    private Glyph ReadGlyph(Rid font, Vector2I size, long index)
    {
        _server.FontRenderGlyph(font, size, index);
        var texture = _server.FontGetGlyphTextureIdx(font, size, index);
        if (texture < 0) return default;
        var area = _server.FontGetGlyphUVRect(font, size, index);
        int width = (int)MathF.Round(area.Size.X), height = (int)MathF.Round(area.Size.Y);
        if (width <= 0 || height <= 0) return default;
        using var atlas = _server.FontGetTextureImage(font, size, texture);
        if (atlas is null || atlas.IsEmpty()) return default;
        using var picture = atlas.GetRegion(new Rect2I((int)MathF.Round(area.Position.X), (int)MathF.Round(area.Position.Y), width, height));
        if (picture.IsCompressed()) picture.Decompress();
        picture.Convert(Image.Format.Rgba8);
        var pixels = picture.GetData();
        var ink = new byte[width * height];
        // The atlas keeps a letter white and its coverage in the fourth byte.
        for (var at = 0; at < ink.Length; at++) ink[at] = pixels[at * 4 + 3];
        return new Glyph(width, height, _server.FontGetGlyphOffset(font, size, index), ink);
    }
}
