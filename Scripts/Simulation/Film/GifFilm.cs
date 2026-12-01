using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DealOrForce.Simulation;

/// <summary>
/// An animated GIF, written frame by frame into a stream.
///
/// Why a GIF and why our own. Godot's recorder (MovieWriter) is switched on from the command
/// line for a whole run and is not there on a phone; the engine writes still pictures only; and
/// a real video format needs an encoder the game would have to carry for two systems. A GIF
/// plays in every gallery, browser and messenger without any of that, and a political map is
/// what the format was made for: flat colours and lines.
///
/// Only the first frame is a whole picture. Every later one is the smallest rectangle that
/// holds what changed, with a palette of its own and the unchanged pixels left transparent - a
/// year in which a few provinces moved costs a few kilobytes. A frame with more colours than a
/// palette holds keeps the commonest and gives the rest their nearest neighbour.
///
/// One picture is held: the frame before. No engine and no unmanaged code.
/// </summary>
public sealed class GifFilm : IDisposable
{
    private const int PaletteSize = 256;
    private const int MaxCode = 4096;
    private const int HashSize = 1 << 14;

    private readonly Stream _stream;
    private readonly int _width, _height;
    private readonly byte[] _shown;
    private readonly byte[] _indices;
    private readonly int[] _hashKey = new int[HashSize];
    private readonly short[] _hashCode = new short[HashSize];
    private readonly byte[] _block = new byte[256];
    private readonly Dictionary<int, int> _count = new(512);
    private readonly Dictionary<int, byte> _index = new(512);
    private int _blockLength, _bits, _bitCount;
    private bool _finished;

    public int Frames { get; private set; }

    /// <summary>Colours that had to take a neighbour's place, over the whole film.</summary>
    public int ColoursMerged { get; private set; }

    public GifFilm(Stream stream, int width, int height)
    {
        if (width is <= 0 or > ushort.MaxValue || height is <= 0 or > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(width), "A GIF is at most 65535 pixels a side.");
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _width = width;
        _height = height;
        _shown = new byte[width * height * 3];
        _indices = new byte[width * height];
        _stream.Write(Encoding.ASCII.GetBytes("GIF89a"));
        Short(width);
        Short(height);
        // No shared palette; seven bits a channel, as everybody writes; no background, square pixels.
        _stream.Write(new byte[] { 0x70, 0, 0 });
        // Play it again from the beginning for as long as it is looked at.
        _stream.Write(new byte[] { 0x21, 0xFF, 0x0B });
        _stream.Write(Encoding.ASCII.GetBytes("NETSCAPE2.0"));
        _stream.Write(new byte[] { 3, 1, 0, 0, 0 });
    }

    /// <summary>One frame, three bytes a pixel, held for <paramref name="holdCs"/> hundredths of a second.</summary>
    public void Add(ReadOnlySpan<byte> rgb, int holdCs)
    {
        if (_finished) throw new InvalidOperationException("The film is finished.");
        if (rgb.Length != _shown.Length) throw new ArgumentException("The frame is another size.", nameof(rgb));
        int x0 = 0, y0 = 0, x1 = _width, y1 = _height;
        if (Frames > 0)
        {
            Changed(rgb, out x0, out y0, out x1, out y1);
            // Nothing moved: one transparent pixel carries the time.
            if (x1 <= x0) (x0, y0, x1, y1) = (0, 0, 1, 1);
        }
        int wide = x1 - x0, high = y1 - y0;
        var transparent = Palette(rgb, x0, y0, wide, high, out var palette, out var colours);

        var write = 0;
        for (var y = y0; y < y1; y++)
        {
            var at = (y * _width + x0) * 3;
            for (var x = 0; x < wide; x++, at += 3)
                _indices[write++] = Frames > 0 && Same(rgb, at) ? transparent : _index[Pack(rgb, at)];
        }
        rgb.CopyTo(_shown);

        var depth = 1;
        while (1 << depth < colours) depth++;
        _stream.WriteByte(0x21);
        _stream.WriteByte(0xF9);
        _stream.WriteByte(4);
        // Leave the frame where it is for the next one to be drawn over.
        _stream.WriteByte((byte)(1 << 2 | (Frames > 0 ? 1 : 0)));
        Short(Math.Clamp(holdCs, 2, ushort.MaxValue));
        _stream.WriteByte(transparent);
        _stream.WriteByte(0);
        _stream.WriteByte(0x2C);
        Short(x0);
        Short(y0);
        Short(wide);
        Short(high);
        _stream.WriteByte((byte)(0x80 | depth - 1));
        _stream.Write(palette, 0, (1 << depth) * 3);
        Compress(_indices.AsSpan(0, wide * high), Math.Max(2, depth));
        Frames++;
    }

    /// <summary>The end of the file. A film that is not finished has no end and may not play.</summary>
    public void Finish()
    {
        if (_finished) return;
        _finished = true;
        _stream.WriteByte(0x3B);
        _stream.Flush();
    }

    public void Dispose() => _stream.Dispose();

    private bool Same(ReadOnlySpan<byte> rgb, int at) =>
        rgb[at] == _shown[at] && rgb[at + 1] == _shown[at + 1] && rgb[at + 2] == _shown[at + 2];

    private static int Pack(ReadOnlySpan<byte> rgb, int at) => rgb[at] << 16 | rgb[at + 1] << 8 | rgb[at + 2];

    private void Changed(ReadOnlySpan<byte> rgb, out int x0, out int y0, out int x1, out int y1)
    {
        x0 = _width;
        y0 = _height;
        x1 = y1 = 0;
        for (var y = 0; y < _height; y++)
        {
            var row = rgb.Slice(y * _width * 3, _width * 3);
            var old = _shown.AsSpan(y * _width * 3, _width * 3);
            var first = row.CommonPrefixLength(old);
            if (first == row.Length) continue;
            var last = row.Length - 1;
            while (row[last] == old[last]) last--;
            x0 = Math.Min(x0, first / 3);
            x1 = Math.Max(x1, last / 3 + 1);
            if (y < y0) y0 = y;
            y1 = y + 1;
        }
    }

    /// <summary>
    /// The colours of what is drawn, and the index each goes by. Returns the transparent index,
    /// which is the last one used; the first frame has none.
    /// </summary>
    private byte Palette(ReadOnlySpan<byte> rgb, int x0, int y0, int wide, int high, out byte[] palette, out int colours)
    {
        _count.Clear();
        _index.Clear();
        for (var y = y0; y < y0 + high; y++)
        {
            var at = (y * _width + x0) * 3;
            var run = 0;
            var colour = -1;
            for (var x = 0; x < wide; x++, at += 3)
            {
                if (Frames > 0 && Same(rgb, at)) continue;
                var here = Pack(rgb, at);
                if (here == colour) { run++; continue; }
                if (run > 0) _count[colour] = _count.GetValueOrDefault(colour) + run;
                colour = here;
                run = 1;
            }
            if (run > 0) _count[colour] = _count.GetValueOrDefault(colour) + run;
        }
        var ranked = new List<KeyValuePair<int, int>>(_count);
        ranked.Sort((a, b) => a.Value != b.Value ? b.Value.CompareTo(a.Value) : a.Key.CompareTo(b.Key));
        var room = Frames > 0 ? PaletteSize - 1 : PaletteSize;
        var kept = Math.Min(room, ranked.Count);
        palette = new byte[PaletteSize * 3];
        for (var slot = 0; slot < kept; slot++)
        {
            var colour = ranked[slot].Key;
            _index[colour] = (byte)slot;
            palette[slot * 3] = (byte)(colour >> 16);
            palette[slot * 3 + 1] = (byte)(colour >> 8);
            palette[slot * 3 + 2] = (byte)colour;
        }
        for (var rest = kept; rest < ranked.Count; rest++)
        {
            _index[ranked[rest].Key] = Nearest(palette, kept, ranked[rest].Key);
            ColoursMerged++;
        }
        colours = Math.Max(2, kept + (Frames > 0 ? 1 : 0));
        return (byte)(Frames > 0 ? kept : 0);
    }

    private static byte Nearest(byte[] palette, int kept, int colour)
    {
        int best = 0, least = int.MaxValue;
        for (var slot = 0; slot < kept; slot++)
        {
            int r = palette[slot * 3] - (colour >> 16 & 255), g = palette[slot * 3 + 1] - (colour >> 8 & 255), b = palette[slot * 3 + 2] - (colour & 255);
            var distance = r * r * 2 + g * g * 4 + b * b;
            if (distance >= least) continue;
            least = distance;
            best = slot;
        }
        return (byte)best;
    }

    // The LZW of the GIF: codes grow from one bit over the palette's to twelve, then the table is begun again.
    private void Compress(ReadOnlySpan<byte> pixels, int depth)
    {
        _stream.WriteByte((byte)depth);
        int clear = 1 << depth, end = clear + 1, next = end + 1, size = depth + 1;
        _bits = _bitCount = _blockLength = 0;
        Array.Fill(_hashKey, -1);
        Code(clear, size);
        int prefix = pixels[0];
        for (var at = 1; at < pixels.Length; at++)
        {
            var key = prefix << 8 | pixels[at];
            var slot = (int)((uint)key * 0x9E3779B1u >> 18);
            while (_hashKey[slot] != -1 && _hashKey[slot] != key) slot = (slot + 1) & (HashSize - 1);
            if (_hashKey[slot] == key) { prefix = _hashCode[slot]; continue; }
            Code(prefix, size);
            if (next == MaxCode)
            {
                Code(clear, size);
                next = end + 1;
                size = depth + 1;
                Array.Fill(_hashKey, -1);
            }
            else
            {
                if (next >= 1 << size) size++;
                _hashKey[slot] = key;
                _hashCode[slot] = (short)next++;
            }
            prefix = pixels[at];
        }
        Code(prefix, size);
        // The reader has counted one more entry by now than when the last code was sized.
        if (next >= 1 << size && size < 12) size++;
        Code(end, size);
        while (_bitCount > 0) Byte();
        Flush();
        _stream.WriteByte(0);
    }

    private void Code(int code, int size)
    {
        _bits |= code << _bitCount;
        _bitCount += size;
        while (_bitCount >= 8) Byte();
    }

    private void Byte()
    {
        _block[++_blockLength] = (byte)_bits;
        _bits >>= 8;
        _bitCount = Math.Max(0, _bitCount - 8);
        if (_blockLength == 255) Flush();
    }

    private void Flush()
    {
        if (_blockLength == 0) return;
        _block[0] = (byte)_blockLength;
        _stream.Write(_block, 0, _blockLength + 1);
        _blockLength = 0;
    }

    private void Short(int value)
    {
        _stream.WriteByte((byte)value);
        _stream.WriteByte((byte)(value >> 8));
    }
}
