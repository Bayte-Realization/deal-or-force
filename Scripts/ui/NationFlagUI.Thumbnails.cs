using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // The diplomacy list and map need hundreds of flags at once. Read the
    // existing 128px mip before creating a GPU texture. Keep FlagSpriteTexture
    // independent for the editor and large, explicitly requested artwork.
    private const int FlagThumbnailWidth = 128;
    private const int FlagThumbnailWorkers = 3;
    private static readonly Dictionary<string, Texture2D> FlagThumbnails = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Task<FlagRaster>> ReadingThumbnails = new(StringComparer.Ordinal);
    private static readonly List<Task<FlagRaster>> RetiredThumbnails = new();
    private static readonly HashSet<string> NoThumbnail = new(StringComparer.Ordinal);
    private static readonly List<string> CompletedThumbnails = new(FlagThumbnailWorkers);

    private static bool QueueFlagThumbnail(string sprite, string source)
    {
        if (Platform.PlatformProfile.Current?.IsMobile != true ||
            NoThumbnail.Contains(sprite) ||
            !source.StartsWith("res://game/gfx/flags/", StringComparison.Ordinal) ||
            !source.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return false;
        if (ReadingThumbnails.ContainsKey(sprite)) return true;
        // A counter retries on the next frame when the worker budget is full.
        if (ReadingThumbnails.Count >= FlagThumbnailWorkers) return true;
        ReadingThumbnails.Add(sprite, Task.Run(() => ReadFlagThumbnail(source)));
        ObserveFlagFile?.Invoke(sprite, true);
        return true;
    }

    private static FlagRaster ReadFlagThumbnail(string source)
    {
        // A stock import has a single lossless remap. For platform-specific
        // resources and mod replacements use the regular engine loader.
        var metadata = source + ".import";
        if (!Godot.FileAccess.FileExists(metadata)) return null;
        using var import = new ConfigFile();
        if (import.Load(metadata) != Error.Ok || !import.HasSectionKey("remap", "path")) return null;
        var path = import.GetValue("remap", "path").AsString();
        if (!path.StartsWith("res://.godot/imported/", StringComparison.Ordinal) ||
            !path.EndsWith(".ctex", StringComparison.Ordinal) || path.Contains("..", StringComparison.Ordinal))
            return null;
        using var image = StoredPicture.FromFile(path, FlagThumbnailWidth);
        if (image is null || image.GetWidth() != FlagThumbnailWidth ||
            image.GetHeight() < 1 || image.GetHeight() > FlagThumbnailWidth * 2) return null;
        image.ClearMipmaps();
        image.Convert(Image.Format.Rgba8);
        return new FlagRaster(image.GetWidth(), image.GetHeight(), image.GetData());
    }

    private static void PollFlagThumbnails()
    {
        for (var i = RetiredThumbnails.Count - 1; i >= 0; --i)
        {
            if (!RetiredThumbnails[i].IsCompleted) continue;
            _ = RetiredThumbnails[i].Exception;
            RetiredThumbnails.RemoveAt(i);
        }
        if (ReadingThumbnails.Count == 0) return;
        CompletedThumbnails.Clear();
        foreach (var (sprite, task) in ReadingThumbnails)
            if (task.IsCompleted) CompletedThumbnails.Add(sprite);
        foreach (var sprite in CompletedThumbnails)
        {
            if (!ReadingThumbnails.Remove(sprite, out var task)) continue;
            ObserveFlagFile?.Invoke(sprite, false);
            if (task.IsFaulted) _ = task.Exception;
            if (FlagCache.ContainsKey(sprite)) continue;
            if (task.IsCompletedSuccessfully && task.Result is { } raster)
            {
                FlagThumbnails[sprite] = FlagDesignTexture(raster, forCounter: true);
            }
            else
            {
                NoThumbnail.Add(sprite);
                if (!ApplicationExit.Requested) WaitingFlags.Enqueue(sprite);
            }
        }
    }

    private static void ForgetFlagThumbnails()
    {
        foreach (var sprite in ReadingThumbnails.Keys) ObserveFlagFile?.Invoke(sprite, false);
        RetiredThumbnails.AddRange(ReadingThumbnails.Values);
        ReadingThumbnails.Clear();
        FlagThumbnails.Clear();
        NoThumbnail.Clear();
        CompletedThumbnails.Clear();
    }
}
