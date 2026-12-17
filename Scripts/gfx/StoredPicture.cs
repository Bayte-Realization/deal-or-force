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

    // The painter receives only a path. GPU readback, if needed, belongs to the frame thread.
    internal static Image FromFile(string path, int atLeastWide) =>
        !string.IsNullOrEmpty(path) && FileAccess.FileExists(path)
            ? Read(FileAccess.GetFileAsBytes(path), atLeastWide) : null;

    private static Image Read(byte[] file, int atLeastWide)
    {
        if (!StoredPictureFile.TryFind(file, atLeastWide, out var webp, out var at, out var length)) return null;
        var image = new Image();
        var bytes = file.AsSpan(at, length);
        var error = webp ? image.LoadWebpFromBuffer(bytes) : image.LoadPngFromBuffer(bytes);
        if (error == Error.Ok && !image.IsEmpty()) return image;
        image.Dispose();
        return null;
    }
}
