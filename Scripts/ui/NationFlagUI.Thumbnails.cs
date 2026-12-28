using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // The diplomacy list and map need hundreds of flags at once. Read the
    // smallest suitable mip or reduce a private CPU image on the worker.
    // Keep FlagSpriteTexture independent for the editor and large artwork.
    private const int FlagThumbnailWidth = 128;
    // Queue enough small results for a frame, but decode at most two
    // full-size sources at once. Polling and texture creation stay on the main thread.
    private const int FlagThumbnailSlots = 6;
    private static readonly TaskFactory<FlagRaster> FlagReaders = new(
        new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, 2).ConcurrentScheduler);
    private static readonly Dictionary<string, Texture2D> FlagThumbnails = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Task<FlagRaster>> ReadingThumbnails = new(StringComparer.Ordinal);
    private static readonly List<Task<FlagRaster>> RetiredThumbnails = new();
    private static readonly HashSet<string> NoThumbnail = new(StringComparer.Ordinal);
    private static readonly List<string> CompletedThumbnails = new(FlagThumbnailSlots);

    private static bool QueueFlagThumbnail(string sprite, string source)
    {
        if (Platform.PlatformProfile.Current?.IsMobile != true ||
            NoThumbnail.Contains(sprite) || !StoredPictureFile.IsStockFlagPng(source)) return false;
        if (ReadingThumbnails.ContainsKey(sprite)) return true;
        // A counter retries on the next frame when the worker budget is full.
        if (ReadingThumbnails.Count >= FlagThumbnailSlots) return true;
        ReadingThumbnails.Add(sprite, FlagReaders.StartNew(() => ReadFlagThumbnail(source)));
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
        if (image is null) return null;
        int width = image.GetWidth(), height = image.GetHeight();
        var levels = StoredPictureFile.FlagThumbnailHalvings(width, height, FlagThumbnailWidth);
        if (levels < 0) return null;
        image.ClearMipmaps();
        image.Convert(Image.Format.Rgba8);
        for (var i = 0; i < levels; ++i) image.ShrinkX2();
        if (image.GetWidth() != width >> levels || image.GetHeight() != height >> levels) return null;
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
