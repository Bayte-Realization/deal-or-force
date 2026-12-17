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
        public string FlagPath, FlagCacheKey;
    }

    private readonly ConcurrentQueue<CounterSketch> _countersToPaint = new();
    private readonly ConcurrentQueue<(CounterSketch Sketch, Image Painted)> _countersPainted = new();
    private readonly HashSet<(int Nation, string Template)> _countersBeingPainted = new();
    private readonly Dictionary<(int Nation, string Template, ulong Flag), (int Nation, string Template)> _countersAsked = new();
    private readonly Dictionary<string, Texture2D> _plainCounters = new();
    // Main-thread only. A texture is held just until its imported data has been decoded.
    private readonly Dictionary<CounterSketch, Texture2D> _flagReadbacks = new();
    private int _counterPainters;
    private static readonly Rect2I ArmySymbolBounds = new(8, 5, 51, 70);

    /// <summary>What a counter shows, or null and its picture when it has been painted already.</summary>
    private CounterSketch SketchCounter(int mapIndex, string nationColorHex, string flagSprite, ulong flagVisualId,
        string templateId, Nation nation, out Texture2D cached, Texture2D snapshotFlag = null)
    {
        // The flag is part of the key. A country that changes its government changes its flag,
        // and a cached card must not go on flying the old one.
        var template = string.IsNullOrWhiteSpace(templateId) ? "line_infantry" : templateId;
        var key = (mapIndex, template + "#" + flagSprite + "#" + flagVisualId);
        if (_armyCounterTextures.TryGetValue(key, out cached) && IsInstanceValid(cached)) return null;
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
            Symbol = Copied(SymbolArtImage(UnitTypeCatalog.Get(template).CounterSymbol))
        };
        var chipKey = (nation?.Tag ?? flagSprite) + "#" + flagVisualId;
        if (snapshotFlag is CompressedTexture2D imported && !DrawnFlags.ContainsKey(flagVisualId) &&
            !FlagChipImages.ContainsKey(chipKey) && imported.LoadPath is { Length: > 0 } path)
        {
            sketch.FlagPath = path;
            sketch.FlagCacheKey = chipKey;
            _flagReadbacks.Add(sketch, imported);
        }
        else sketch.Flag = Copied(FlagChipImage(flagSprite, nation, snapshotFlag));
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
            _flagReadbacks.Remove(sketch);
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
                        using var full = StoredPicture.FromFile(sketch.FlagPath, FlagChipWidth);
                        if (full is not null) sketch.Flag = FlagChipOf(full);
                    }
                    if (sketch.FlagPath is null || sketch.Flag is not null) painted = PaintCounter(sketch);
                }
                catch (Exception e) { GD.PushWarning($"[dof] counter {sketch.Key.Template}: {e.Message}"); }
                if (sketch.FlagPath is null) sketch.Flag?.Dispose();
                if (sketch.FlagPath is null || sketch.Flag is not null) sketch.Symbol?.Dispose();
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
            if (_flagReadbacks.Remove(done.Sketch, out var original))
            {
                var sketch = done.Sketch;
                if (sketch.Flag is null)
                {
                    // A mod may use a different compression. Read back once on the frame thread,
                    // then paint with the same symbol. Never cache the temporary plate as finished.
                    using var full = IsInstanceValid(original) ? original.GetImage() : null;
                    if (full is not null && !full.IsEmpty()) sketch.Flag = FlagChipOf(full);
                    if (sketch.Flag is not null) RememberFlagChipImage(sketch.FlagCacheKey, Copied(sketch.Flag));
                    sketch.FlagPath = null;
                    _countersToPaint.Enqueue(sketch);
                    continue;
                }
                RememberFlagChipImage(sketch.FlagCacheKey, sketch.Flag);
            }
            _countersBeingPainted.Remove(done.Sketch.Key);
            // A failed job is no longer in flight. A still-visible marker can request it again.
            if (done.Painted is null) continue;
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
        return _plainCounters[hex] = ImageTexture.CreateFromImage(image);
    }

    private const int FlagChipWidth = 96, FlagChipHeight = 60;
    private const int FlagChipImageLimit = 384;
    private static readonly Dictionary<string, Image> FlagChipImages = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> FlagChipOrder = new();
    private static readonly Dictionary<ulong, Image> DrawnFlags = new();
    private static readonly Queue<ulong> DrawnFlagOrder = new();
    private static readonly Dictionary<string, Image> SymbolArtImages = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A flag this program has just drawn, at the size of a counter's corner. Reading it back from the card later
    /// waits for everything the card is busy with.
    /// </summary>
    internal static void RememberDrawnFlag(Texture2D texture, Image image)
    {
        if (texture is null || image is null || image.IsEmpty()) return;
        var id = texture.GetInstanceId();
        if (DrawnFlags.Remove(id, out var replaced)) replaced?.Dispose();
        else DrawnFlagOrder.Enqueue(id);
        DrawnFlags[id] = FlagChipOf(image);
        while (DrawnFlags.Count > FlagChipImageLimit && DrawnFlagOrder.Count > 0)
            if (DrawnFlags.Remove(DrawnFlagOrder.Dequeue(), out var retired)) retired?.Dispose();
    }

    private static Image FlagChipOf(Image image)
    {
        var chip = Copied(image);
        if (chip.IsCompressed()) chip.Decompress();
        chip.ClearMipmaps();
        chip.Convert(Image.Format.Rgba8);
        chip.Resize(FlagChipWidth, FlagChipHeight, Image.Interpolation.Trilinear);
        chip.ClearMipmaps();
        return chip;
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

    private static void ClearFlagChipImages()
    {
        foreach (var image in FlagChipImages.Values) image?.Dispose();
        FlagChipImages.Clear(); FlagChipOrder.Clear();
        foreach (var image in DrawnFlags.Values) image?.Dispose();
        DrawnFlags.Clear(); DrawnFlagOrder.Clear();
    }

    private static Image FlagChipImage(string sprite, Nation nation, Texture2D snapshotFlag = null)
    {
        // A seceded regional country's diplomatic flag may be a bespoke provisional
        // banner, not the generic culture sprite FlagCatalog uses as its fallback.
        // Use the exact same final texture as the country UI, including its identity.
        var nationalFlag = snapshotFlag ?? (nation is null ? null : DealOrForceGame.FlagTextureFor(nation.Tag));
        var id = nationalFlag?.GetInstanceId() ?? 0;
        if (id != 0 && DrawnFlags.TryGetValue(id, out var drawn)) return drawn;
        var cacheKey = nation is null && snapshotFlag is null ? sprite ?? "fallback" : (nation?.Tag ?? sprite) + "#" + id;
        if (FlagChipImages.TryGetValue(cacheKey, out var image) && image is not null && !image.IsEmpty()) return image;
        using var full = StoredPicture.Of(nationalFlag ?? DealOrForceGame.FlagSpriteTexture(sprite), FlagChipWidth);
        if (full is null || full.IsEmpty()) return null;
        image = FlagChipOf(full);
        RememberFlagChipImage(cacheKey, image);
        return image;
    }

    private static Image SymbolArtImage(string symbol)
    {
        if (string.IsNullOrWhiteSpace(symbol)) return null;
        var name = "unit_" + symbol.ToLowerInvariant();
        if (!SpriteCatalog.Has(name)) return null;
        var path = SpriteCatalog.TextureOf(name);
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (SymbolArtImages.TryGetValue(path, out var art) && art is not null && !art.IsEmpty()) return art;
        var loose = path.StartsWith("res://", StringComparison.Ordinal) ? ProjectSettings.GlobalizePath(path) : path;
        if (ResourceLoader.Exists(path)) art = StoredPicture.Of(GD.Load<Texture2D>(path));
        else if (System.IO.File.Exists(loose)) art = Image.LoadFromFile(loose);
        if (art is null || art.IsEmpty()) return null;
        if (art.IsCompressed()) art.Decompress();
        art.Convert(Image.Format.Rgba8);
        return SymbolArtImages[path] = art;
    }
}
