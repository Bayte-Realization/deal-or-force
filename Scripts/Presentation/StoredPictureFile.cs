using System;
using System.Buffers.Binary;

namespace DealOrForce;

/// <summary>The layout of the engine's imported texture file (.ctex), as far as losslessly stored pictures go.</summary>
internal static class StoredPictureFile
{
    private const int HeaderBytes = 52;
    private const uint Png = 1, WebP = 2;

    /// <summary>Where in an imported texture's file the picture of that width lies. False for a file of another kind.</summary>
    internal static bool TryFind(ReadOnlySpan<byte> file, int atLeastWide, out bool webp, out int at, out int length)
    {
        (webp, at, length) = (false, 0, 0);
        if (file.Length < HeaderBytes + 4 || file[0] != 'G' || file[1] != 'S' || file[2] != 'T' || file[3] != '2') return false;
        var kind = BinaryPrimitives.ReadUInt32LittleEndian(file[36..]);
        if (kind is not (Png or WebP)) return false;
        webp = kind == WebP;
        int width = BinaryPrimitives.ReadUInt16LittleEndian(file[40..]);
        var smaller = BinaryPrimitives.ReadUInt32LittleEndian(file[44..]);
        if (width <= 0 || smaller > 16) return false;
        var offset = HeaderBytes;
        for (var level = 0; level <= smaller; level++)
        {
            if (offset + 4 > file.Length) return length > 0;
            var size = BinaryPrimitives.ReadUInt32LittleEndian(file[offset..]);
            if (size == 0 || size > file.Length - offset - 4) return length > 0;
            if (level > 0 && width >> level < atLeastWide) return true;
            (at, length) = (offset + 4, (int)size);
            offset += 4 + (int)size;
        }
        return length > 0;
    }
}
