using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // Imported pictures need a resource to identify their stored CPU image. Requests
    // start in the warm-up poll, never in the army walk. At most one extra image is
    // being decoded, even when a mod gives every country a different coat of arms.
    private readonly record struct CounterArt(string Sprite, string Path, bool Emblem);
    private static readonly Queue<CounterArt> CounterArtWaiting = new();
    private static readonly HashSet<CounterArt> CounterArtRequested = new();
    private static CounterArt _readingCounterArt;
    private static Texture2D _counterArtSource;
    private static Task<FlagRaster> _counterArtPixels;
    private static bool _loadingCounterArt;

    internal static void RequestCounterSymbol(string path) => QueueCounterArt(new("", path, false));

    private static void QueueCounterArt(CounterArt request)
    {
        if (CounterArtRequested.Add(request)) CounterArtWaiting.Enqueue(request);
    }

    // FlagMarks outranks an imported picture in FlagDesign.Render. Freeze that
    // choice while the catalogue is safe to read, before giving a worker the design.
    private static bool PrepareEmblems(FlagDesign design, out Dictionary<string, FlagRaster> pixels)
    {
        pixels = null;
        var ready = true;
        foreach (var emblem in design.Emblems)
        {
            var name = emblem.Sprite;
            if (string.IsNullOrEmpty(name)) continue;
            pixels ??= new(StringComparer.OrdinalIgnoreCase);
            if (FlagMarks.Find(name) is { } mark) pixels[name] = mark;
            else if (FlagEmblemRasters.TryGetValue(name, out var cached)) pixels[name] = cached;
            else
            {
                var path = SpriteCatalog.TextureOf(name);
                if (string.IsNullOrEmpty(path) || path.StartsWith(FlagDesignCatalog.TexturePrefix, StringComparison.Ordinal))
                    continue;
                QueueCounterArt(new(name, path, true));
                ready = false;
            }
        }
        return ready;
    }

    private static void PollCounterArt()
    {
        if (_counterArtPixels is { } job)
        {
            if (!job.IsCompleted) return;
            var pixels = job.IsCompletedSuccessfully ? job.Result : null;
            if (job.IsFaulted) GD.PushWarning(job.Exception.GetBaseException().Message);
            // Some imported mod codecs have no decodable stored plane or raw PNG.
            // Use the editor's last resort here, never while walking army markers.
            if (pixels is null && _readingCounterArt.Emblem && _counterArtSource is not null)
            {
                using var source = _counterArtSource.GetImage();
                pixels = CounterArtPixels(source, emblem: true);
            }
            if (_readingCounterArt.Emblem) FlagEmblemRasters.TryAdd(_readingCounterArt.Sprite, pixels);
            else GlobePresentation.ReceiveCounterSymbol(_readingCounterArt.Path, pixels);
            CounterArtRequested.Remove(_readingCounterArt);
            _counterArtPixels = null;
            _counterArtSource = null;
        }
        if (!_loadingCounterArt)
        {
            if (!CounterArtWaiting.TryDequeue(out _readingCounterArt)) return;
            var path = _readingCounterArt.Path;
            _loadingCounterArt = ResourceLoader.Exists(path) && ResourceLoader.LoadThreadedRequest(path) == Error.Ok;
        }
        var request = _readingCounterArt;
        if (_loadingCounterArt)
        {
            var status = ResourceLoader.LoadThreadedGetStatus(request.Path);
            if (status == ResourceLoader.ThreadLoadStatus.InProgress) return;
            _loadingCounterArt = false;
            if (status != ResourceLoader.ThreadLoadStatus.InvalidResource)
                _counterArtSource = ResourceLoader.LoadThreadedGet(request.Path) as Texture2D;
        }
        var imported = (_counterArtSource as CompressedTexture2D)?.LoadPath;
        _counterArtPixels = Task.Run(() =>
        {
            using var image = StoredPicture.FromFile(imported, int.MaxValue, request.Path);
            return CounterArtPixels(image, request.Emblem);
        });
    }

    private static void ForgetCounterArt()
    {
        if (_loadingCounterArt) RetiredFlagLoads.Add(_readingCounterArt.Path);
        _loadingCounterArt = false;
        _counterArtPixels = null;
        _counterArtSource = null;
        CounterArtWaiting.Clear();
        CounterArtRequested.Clear();
        FlagEmblemRasters.Clear();
        GlobePresentation.ForgetCounterSymbols();
    }
}
