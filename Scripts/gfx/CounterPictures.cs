using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Counters' pictures are painted beside the frame. One is seventy thousand pixels, a flag and a symbol: on a phone
/// whose cores count days that was up to 90 ms of one frame, the moment a war put new countries on the map. The frame
/// thread says what a picture must show (<see cref="SketchCounter"/>), a thread of its own paints it, and the frame
/// takes the finished ones a few at a time. Till then a counter wears another of its country's, or a plain plate in
/// the country's colour.
/// </summary>
public sealed partial class GlobePresentation
{
    /// <summary>Everything a counter's picture shows, owned: its pictures are copies no cache can take away.</summary>
    private sealed class CounterSketch
    {
        public (int Nation, string Template) Key;
        public string Template;
        public Color National, Brass, ChipRim;
        public Color? FlagNational;
        public Image Flag, Symbol;
        public string FlagPath, FlagSource, FlagCacheKey;
    }

    private readonly ConcurrentQueue<CounterSketch> _countersToPaint = new();
    private readonly ConcurrentQueue<(CounterSketch Sketch, Image Painted)> _countersPainted = new();
    private readonly HashSet<(int Nation, string Template)> _countersBeingPainted = new();
    private readonly Dictionary<(int Nation, string Template, ulong Flag), (int Nation, string Template)> _countersAsked = new();
    private readonly Dictionary<string, Texture2D> _plainCounters = new();
    private int _counterPainters;
    // The compact plate already has a flag chip. Only the branch bay at
    // y=39..73 belongs in its lower-left cell.
    private static readonly Rect2I ArmySymbolBounds = new(10, 39, 47, 35);

    /// <summary>What a counter shows, or null and its picture when it has been painted already.</summary>
    private CounterSketch SketchCounter(int mapIndex, string nationColorHex, string flagSprite, ulong flagVisualId,
        string templateId, Nation nation, out Texture2D cached, Texture2D snapshotFlag = null)
    {
        // The flag is part of the key. A country that changes its government changes its flag,
        // and a cached card must not go on flying the old one.
        var template = string.IsNullOrWhiteSpace(templateId) ? "line_infantry" : templateId;
        var key = (mapIndex, template + "#" + flagSprite + "#" + flagVisualId);
        if (_armyCounterTextures.TryGetValue(key, out cached) && IsInstanceValid(cached)) return null;
        var symbol = SymbolArtImage(UnitTypeCatalog.Get(template).CounterSymbol, snapshotFlag is not null, out var pending);
        if (pending) return null;
        var sketch = new CounterSketch
        {
            Key = key,
            Template = template,
            National = nation is not null
                ? new Color(nation.Color)
                : Color.FromString(string.IsNullOrEmpty(nationColorHex) ? "#596270" : nationColorHex, new Color(0.35f, 0.39f, 0.44f)),
            Brass = Ui.Colour("map.counter_rim"),
            ChipRim = Ui.Colour("map.counter_rim", 0.96f),
            FlagNational = nation is null ? null : new Color(nation.Color),
            Symbol = Copied(symbol)
        };
        var chipKey = (nation?.Tag ?? flagSprite) + "#" + flagVisualId;
        if (snapshotFlag is null)
            sketch.Flag = Copied(FlagChipImage(flagSprite, nation));
        else if (DrawnFlags.TryGetValue(snapshotFlag, out var drawn))
            sketch.Flag = Copied(drawn);
        else if (FlagChipImages.TryGetValue(chipKey, out var chip))
            sketch.Flag = Copied(chip);
        else
        {
            // Both the stored image and the loose-file fallback belong to the painter.
            sketch.FlagPath = (snapshotFlag as CompressedTexture2D)?.LoadPath ?? "";
            sketch.FlagSource = snapshotFlag.ResourcePath;
            sketch.FlagCacheKey = chipKey;
        }
        return sketch;
    }

    // A copy shares its pixels with the original until one of the two changes.
    private static Image Copied(Image image)
    {
        if (image is null || image.IsEmpty()) return null;
        var copy = new Image();
        copy.CopyFrom(image);
        return copy;
    }

    private void PaintLater(CounterSketch sketch, bool manyAtOnce)
    {
        if (!_countersBeingPainted.Add(sketch.Key))
        {
            sketch.Flag?.Dispose();
            sketch.Symbol?.Dispose();
            return;
        }
        _countersToPaint.Enqueue(sketch);
        StartCounterPainter(manyAtOnce ? Math.Clamp(System.Environment.ProcessorCount / 2, 1, 4) : 1);
    }

    private void StartCounterPainter(int atMost)
    {
        if (Volatile.Read(ref _counterPainters) >= atMost) return;
        Interlocked.Increment(ref _counterPainters);
        Task.Factory.StartNew(PaintCounters, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void PaintCounters()
    {
        try
        {
            while (_countersToPaint.TryDequeue(out var sketch))
            {
                Image painted = null;
                try
                {
                    if (sketch.FlagPath is not null)
                    {
                        using var full = StoredPicture.FromFile(sketch.FlagPath, FlagChipWidth, sketch.FlagSource);
                        if (full is not null) sketch.Flag = FlagChipOf(full);
                    }
                    // Even a missing mod picture gets the ordinary national-colour fallback.
                    // The painter never asks the render thread to fetch pixels from a texture.
                    painted = PaintCounter(sketch);
                }
                catch (Exception e) { GD.PushWarning($"[dof] counter {sketch.Key.Template}: {e.Message}"); }
                if (sketch.FlagPath is null || painted is null) sketch.Flag?.Dispose();
                sketch.Symbol?.Dispose();
                _countersPainted.Enqueue((sketch, painted));
            }
        }
        finally { Interlocked.Decrement(ref _counterPainters); }
    }

    /// <summary>Takes up to so many painted pictures to the card. The rest wait for the next reading.</summary>
    private void TakePaintedCounters(int atMost)
    {
        while (atMost-- > 0 && _countersPainted.TryDequeue(out var done))
        {
            _countersBeingPainted.Remove(done.Sketch.Key);
            // A failed job is no longer in flight. A still-visible marker can request it again.
            if (done.Painted is null) continue;
            // Only a successful file decode transfers chip ownership to the frame's CPU cache.
            if (done.Sketch.FlagPath is not null && done.Sketch.Flag is { } chip)
                RememberFlagChipImage(done.Sketch.FlagCacheKey, chip);
            using var painted = done.Painted;
            var texture = ImageTexture.CreateFromImage(painted);
            _armyCounterTextures[done.Sketch.Key] = texture;
            // The flat map's small card is cut from the same pixels, not from the card's memory.
            if (_flatMap && _flatStrategicCounters)
                CompactCounterTexture(texture, ArmySymbolBounds, painted);
        }
        // A picture asked for while the last painter was leaving.
        if (!_countersToPaint.IsEmpty) StartCounterPainter(1);
    }

    /// <summary>A plate in the country's colour, for a country none of whose counters has been painted yet.</summary>
    private Texture2D PlainCounter(string colorHex)
    {
        var hex = string.IsNullOrEmpty(colorHex) ? "#596270" : colorHex;
        if (_plainCounters.TryGetValue(hex, out var known) && IsInstanceValid(known)) return known;
        var national = Color.FromString(hex, new Color(0.35f, 0.39f, 0.44f));
        using var image = Image.CreateEmpty(176, 104, false, Image.Format.Rgba8);
        image.FillRect(new Rect2I(2, 2, 172, 100), national.Darkened(0.24f));
        image.FillRect(new Rect2I(7, 7, 162, 90), new Color(0.115f, 0.142f, 0.171f, 0.98f));
        image.FillRect(new Rect2I(7, 7, 162, 16), national.Darkened(0.08f));
        image.GenerateMipmaps();
        var texture = ImageTexture.CreateFromImage(image);
        if (_flatMap && _flatStrategicCounters) CompactCounterTexture(texture, ArmySymbolBounds, image, temporary: true);
        _pruneChangedCounterCards = true;
        return _plainCounters[hex] = texture;
    }

    private const int FlagChipWidth = 96, FlagChipHeight = 60;
    private const int FlagChipImageLimit = 384;
    private static readonly Dictionary<string, Image> FlagChipImages = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> FlagChipOrder = new();
    // A runtime texture has no file to read again after an LRU eviction. Its small CPU
    // copy lives as long as that texture, without pinning a retired flag or its country.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Texture2D, Image> DrawnFlags = new();
    private static readonly Dictionary<string, Image> SymbolArtImages = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A flag this program has just drawn, at the size of a counter's corner. Reading it back from the card later
    /// waits for everything the card is busy with.
    /// </summary>
    internal static void RememberDrawnFlag(Texture2D texture, Image image)
    {
        if (texture is null || image is null || image.IsEmpty()) return;
        var chip = FlagChipOf(image);
        if (chip is null) return;
        if (DrawnFlags.TryGetValue(texture, out var replaced)) replaced.Dispose();
        DrawnFlags.AddOrUpdate(texture, chip);
    }

    private static Image FlagChipOf(Image image)
    {
        var chip = StoredPicture.DecodeOwned(Copied(image));
        if (chip is null) return null;
        chip.ClearMipmaps();
        chip.Convert(Image.Format.Rgba8);
        chip.Resize(FlagChipWidth, FlagChipHeight, Image.Interpolation.Trilinear);
        chip.ClearMipmaps();
        return StoredPictureFile.KeepDecoded(chip, chip.GetWidth() == FlagChipWidth &&
            chip.GetHeight() == FlagChipHeight && chip.GetFormat() == Image.Format.Rgba8);
    }

    // These are owned CPU copies, not textures borrowed by UI. A changing world must not retain
    // every decoded full-resolution historic flag, so they are kept at a counter corner's size.
    private static void RememberFlagChipImage(string key, Image image)
    {
        if (FlagChipImages.Remove(key, out var replaced))
        { if (!ReferenceEquals(replaced, image)) replaced?.Dispose(); }
        else FlagChipOrder.Enqueue(key);
        FlagChipImages[key] = image;
        while (FlagChipImages.Count > FlagChipImageLimit && FlagChipOrder.Count > 0)
            if (FlagChipImages.Remove(FlagChipOrder.Dequeue(), out var retired)) retired?.Dispose();
    }

    internal static void ClearFlagChipImages()
    {
        foreach (var image in FlagChipImages.Values) image?.Dispose();
        FlagChipImages.Clear(); FlagChipOrder.Clear();
    }

    private static Image FlagChipImage(string sprite, Nation nation, Texture2D snapshotFlag = null)
    {
        // A seceded regional country's diplomatic flag may be a bespoke provisional
        // banner, not the generic culture sprite FlagCatalog uses as its fallback.
        // Use the exact same final texture as the country UI, including its identity.
        var nationalFlag = snapshotFlag ?? (nation is null ? null : DealOrForceGame.FlagTextureFor(nation.Tag))
            ?? DealOrForceGame.FlagSpriteTexture(sprite);
        var id = nationalFlag?.GetInstanceId() ?? 0;
        if (nationalFlag is not null && DrawnFlags.TryGetValue(nationalFlag, out var drawn)) return drawn;
        var cacheKey = (nation?.Tag ?? sprite) + "#" + id;
        if (FlagChipImages.TryGetValue(cacheKey, out var image) && image is not null && !image.IsEmpty()) return image;
        using var full = StoredPicture.CpuOnly(nationalFlag, FlagChipWidth);
        if (full is null || full.IsEmpty()) return null;
        image = FlagChipOf(full);
        if (image is null) return null;
        RememberFlagChipImage(cacheKey, image);
        return image;
    }

    internal static void ReceiveCounterSymbol(string path, FlagRaster pixels)
    {
        if (SymbolArtImages.ContainsKey(path)) return;
        SymbolArtImages[path] = pixels is null ? null : Image.CreateFromData(
            pixels.Width, pixels.Height, false, Image.Format.Rgba8, pixels.Pixels);
    }

    internal static void ForgetCounterSymbols()
    {
        foreach (var image in SymbolArtImages.Values) image?.Dispose();
        SymbolArtImages.Clear();
    }

    private static Image SymbolArtImage(string symbol, bool defer, out bool pending)
    {
        pending = false;
        if (string.IsNullOrWhiteSpace(symbol)) return null;
        var name = "unit_" + symbol.ToLowerInvariant();
        if (!SpriteCatalog.Has(name)) return null;
        var path = SpriteCatalog.TextureOf(name);
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (SymbolArtImages.TryGetValue(path, out var art)) return art;
        if (defer)
        {
            DealOrForceGame.RequestCounterSymbol(path);
            pending = true;
            return null;
        }
        var loose = path.StartsWith("res://", StringComparison.Ordinal) ? ProjectSettings.GlobalizePath(path) : path;
        if (ResourceLoader.Exists(path)) art = StoredPicture.CpuOnly(GD.Load<Texture2D>(path));
        else if (System.IO.File.Exists(loose)) art = StoredPicture.DecodeOwned(Image.LoadFromFile(loose));
        if (art is null) return null;
        art.Convert(Image.Format.Rgba8);
        if (art.GetFormat() != Image.Format.Rgba8) { art.Dispose(); return null; }
        return SymbolArtImages[path] = art;
    }
}
