using System;
using System.Buffers.Binary;

namespace DealOrForce;

/// <summary>The layout of the engine's imported texture file (.ctex), as far as losslessly stored pictures go.</summary>
internal static class StoredPictureFile
{
    private const int HeaderBytes = 52;
    private const uint Png = 1, WebP = 2;

    internal static bool IsStockFlagPng(string source)
    {
        const string root = "res://game/gfx/flags/";
        return source is not null && source.StartsWith(root, StringComparison.Ordinal) &&
            source.EndsWith(".png", StringComparison.OrdinalIgnoreCase) &&
            source.AsSpan(root.Length).IndexOfAny('/', '\\') < 0;
    }

    // Work on the smallest decoded level. An existing mip already at the target
    // needs no filtering. Without mips, halve only while the result stays wide
    // enough for a dossier. Leave small originals and malformed imports alone.
    internal static int FlagThumbnailHalvings(int width, int height, int minimumWidth)
    {
        if (minimumWidth < 1 || width < minimumWidth || height < 1 || height > 2L * width) return -1;
        if (width == minimumWidth) return 0;
        var count = 0;
        while (width / 2 >= minimumWidth)
        {
            width /= 2;
            height /= 2;
            count++;
        }
        return count == 0 || height == 0 ? -1 : count;
    }

    // GST2 DATA_FORMAT_IMAGE stores one continuous buffer, without the per-level
    // lengths of the PNG/WebP variant. Use the smallest complete level wide enough.
    // The format numbers follow Godot 4's Image.Format, also used in the file.
    internal static bool TryRawPlane(ReadOnlySpan<byte> file, out int width, out int height,
        out int format, out int at, out int length, int atLeastWide = int.MaxValue)
    {
        width = height = format = at = length = 0;
        if (file.Length <= HeaderBytes || !file.StartsWith("GST2"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(file[36..]) != 0) return false;
        int w = BinaryPrimitives.ReadUInt16LittleEndian(file[40..]);
        int h = BinaryPrimitives.ReadUInt16LittleEndian(file[42..]);
        uint smaller = BinaryPrimitives.ReadUInt32LittleEndian(file[44..]);
        int kind = BinaryPrimitives.ReadInt32LittleEndian(file[48..]);
        if (w == 0 || h == 0 || w > 16384 || h > 16384 || smaller > 16) return false;
        // Common uncompressed imports and block compression (DXT, RGTC, BPTC, ETC, ASTC).
        // For another codec the caller can still open the mod's source image.
        var (block, bytes) = kind switch
        {
            0 or 2 => (1, 1),
            1 or 3 or 6 or 7 => (1, 2),
            4 => (1, 3),
            5 => (1, 4),
            17 or 20 or 25 or 26 or 27 or 30 or 32 => (4, 8),
            18 or 19 or 21 or 22 or 23 or 24 or 28 or 29 or 31 or 33 or 34 => (4, 16),
            35 or 36 => (4, 16),
            37 or 38 => (8, 16),
            47 or 48 => (6, 16),
            _ => (1, 0)
        };
        if (bytes == 0) return false;
        int offset = HeaderBytes;
        for (int level = 0; level <= smaller; level++)
        {
            if (level > 0 && w < atLeastWide) break;
            // Each stored level uses whole blocks. Halve the logical dimensions only.
            long size = (long)((w + block - 1) / block) * ((h + block - 1) / block) * bytes;
            if (size > file.Length - offset) break;
            (width, height, format, at, length) = (w, h, kind, offset, (int)size);
            if (w == 1 && h == 1) break;
            offset += length;
            w = Math.Max(1, w >> 1);
            h = Math.Max(1, h >> 1);
        }
        return length > 0;
    }

    // Only owned images may be passed here. A missing decoder must not populate a cache.
    internal static T KeepDecoded<T>(T owned, bool decoded) where T : class, IDisposable
    {
        if (decoded) return owned;
        owned?.Dispose();
        return null;
    }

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
