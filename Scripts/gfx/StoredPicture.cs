using System;
using Godot;

namespace DealOrForce;

/// <summary>
/// A texture's pixels from the file it was loaded from. <c>Texture2D.GetImage</c> asks the card for them, and on a phone
/// the card answers when it has finished the frame it is drawing: 60-75 ms of standing still for a flag of two kilobytes.
/// The imported file holds the same picture losslessly, with every smaller size of it, and is read in a fraction of that.
/// </summary>
internal static class StoredPicture
{
    /// <summary>
    /// The texture's picture, the smallest stored size that is at least so wide; null when there is none. The caller owns it.
    /// </summary>
    internal static Image Of(Texture2D texture, int atLeastWide = int.MaxValue)
    {
        if (texture is null) return null;
        if (texture is CompressedTexture2D stored)
        {
            // Image tells of a picture it cannot read by itself, so the bytes are looked at first.
            var path = stored.LoadPath;
            if (FromFile(path, atLeastWide) is { } read)
                return read;
        }
        return texture.GetImage();
    }

    // Called on the frame thread for synchronous counters. Runtime-drawn images already
    // have a chip in the CPU cache, and imported files can be read without contacting the GPU.
    internal static Image CpuOnly(Texture2D texture, int atLeastWide = int.MaxValue) =>
        texture is null ? null : FromFile((texture as CompressedTexture2D)?.LoadPath,
            atLeastWide, texture.ResourcePath);

    // Workers receive only paths. A mod may use a different import codec while shipping
    // the original picture alongside it. Never guess a different country's sprite.
    internal static Image FromFile(string path, int atLeastWide, string original = null)
    {
        if (!string.IsNullOrEmpty(path) && FileAccess.FileExists(path) &&
            Read(FileAccess.GetFileAsBytes(path), atLeastWide) is { } decoded)
            return decoded;
        if (string.IsNullOrEmpty(original) || original == path) return null;
        var extension = System.IO.Path.GetExtension(original).ToLowerInvariant();
        if (extension is not (".png" or ".jpg" or ".jpeg" or ".webp" or ".svg" or ".bmp" or ".tga" or ".dds" or ".ktx"))
            return null;
        if (!FileAccess.FileExists(original)) return null;
        return DecodeOwned(Image.LoadFromFile(original));
    }

    internal static Image DecodeOwned(Image image) =>
        StoredPictureFile.KeepDecoded(image, image is not null && !image.IsEmpty() &&
            (!image.IsCompressed() || image.Decompress() == Error.Ok));

    private static Image Read(byte[] file, int atLeastWide)
    {
        if (StoredPictureFile.TryRawPlane(file, out var w, out var h, out var format, out var start, out var size, atLeastWide))
            return DecodeOwned(Image.CreateFromData(w, h, false, (Image.Format)format, file.AsSpan(start, size)));
        if (!StoredPictureFile.TryFind(file, atLeastWide, out var webp, out var at, out var length)) return null;
        var image = new Image();
        var bytes = file.AsSpan(at, length);
        var error = webp ? image.LoadWebpFromBuffer(bytes) : image.LoadPngFromBuffer(bytes);
        if (error == Error.Ok && !image.IsEmpty()) return image;
        image.Dispose();
        return null;
    }
}
