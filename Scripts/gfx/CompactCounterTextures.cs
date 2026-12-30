using System;
using System.Collections.Generic;
using Godot;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    private readonly Dictionary<ulong, Texture2D> _compactCounterTextures = new();
    private readonly HashSet<ulong> _liveArmyCounterTextureIds = new();
    private readonly List<(int Nation, string Template)> _obsoleteArmyCounterTextureKeys = new();

    /// <summary>
    /// Reuse the authored unit symbol, authentic national flag chip, and nation color banner
    /// in the strategic/compact view. Preserves quick visual country recognition and branch role.
    /// </summary>
    private Texture2D CompactCounterTexture(Texture2D full, Rect2I symbolBounds, Image painted = null,
        bool temporary = false)
    {
        if (_compactCounterTextures.TryGetValue(full.GetInstanceId(), out var texture)) return texture;
        using var source = painted is null ? full.GetImage() : Copied(painted);
        if (source.IsCompressed()) source.Decompress();

        const int cardW = 72;
        const int cardH = 46;
        using var card = Image.CreateEmpty(cardW, cardH, false, Image.Format.Rgba8);

        // Sample the full plate's rim and header national color
        var rim = source.GetPixel(Math.Min(3, source.GetWidth() - 1), source.GetHeight() / 2);
        var headerCol = source.GetPixel(Math.Min(20, source.GetWidth() - 1), Math.Min(12, source.GetHeight() - 1));
        var brass = Ui.Colour("map.counter_rim", 0.95f);

        // The same inclusive edges as the old per-pixel loops. A cold roster
        // used to cross the managed/engine boundary thousands of times per card.
        card.Fill(rim);
        card.FillRect(new Rect2I(2, 2, cardW - 4, cardH - 4), rim.Lightened(0.20f));
        card.FillRect(new Rect2I(3, 3, cardW - 6, cardH - 6), new Color(0.045f, 0.065f, 0.088f, 0.98f));
        card.FillRect(new Rect2I(2, 2, cardW - 4, 13), headerCol.Lerp(rim, 0.30f));
        card.FillRect(new Rect2I(2, 15, cardW - 4, 1), brass);

        // 3. Extract and place miniature flag chip in the top-left canton (x = 3..24, y = 2..14)
        if (!temporary && source.GetWidth() >= 100 && source.GetHeight() >= 70)
        {
            using var flagSrc = source.GetRegion(new Rect2I(10, 7, 47, 29));
            flagSrc.Resize(22, 12, Image.Interpolation.Lanczos);
            // Draw 1px golden border around flag chip
            card.FillRect(new Rect2I(2, 2, 24, 1), brass);
            card.FillRect(new Rect2I(2, 3, 1, 12), brass);
            card.FillRect(new Rect2I(25, 3, 1, 12), brass);
            card.BlendRect(flagSrc, new Rect2I(0, 0, 22, 12), new Vector2I(3, 3));
        }

        // 4. Center recessed bay for DivisionCount label (x = 25..47, y = 16..43)
        var bayCol = new Color(0.035f, 0.048f, 0.062f, 0.95f);
        var bayBorder = new Color(0.20f, 0.25f, 0.30f, 0.90f);
        card.FillRect(new Rect2I(25, 16, 23, 28), bayBorder);
        card.FillRect(new Rect2I(26, 17, 21, 26), bayCol);

        // 5. Extract and place tactical branch symbol badge in the lower-left plate (x = 4..24, y = 17..42)
        var branchPlateCol = new Color(0.12f, 0.16f, 0.20f, 0.95f);
        card.FillRect(new Rect2I(4, 17, 20, 26), branchPlateCol);
        // A temporary plate has no flag, branch art or silhouette to resample.
        if (!temporary)
        {
            using var symbol = source.GetRegion(symbolBounds);
            var scale = Mathf.Min(18f / Math.Max(1, symbol.GetWidth()), 18f / Math.Max(1, symbol.GetHeight()));
            var targetW = Math.Max(1, Mathf.RoundToInt(symbol.GetWidth() * scale));
            // Unfold the low deck into the badge. Leave room above and below it.
            var targetH = IsHistoricalFleetPlate(full) ? 14 : Math.Max(1, Mathf.RoundToInt(symbol.GetHeight() * scale));
            symbol.Resize(targetW, targetH, Image.Interpolation.Lanczos);
            card.BlendRect(symbol, new Rect2I(0, 0, targetW, targetH),
                new Vector2I(4 + (20 - targetW) / 2, 17 + (26 - targetH) / 2));
        }

        // 6. Right silhouette medallion plate (x = 49..68, y = 17..42)
        if (!temporary && source.GetWidth() >= 160)
        {
            using var silh = source.GetRegion(new Rect2I(124, 25, 42, 48));
            silh.Resize(18, 20, Image.Interpolation.Lanczos);
            card.BlendRect(silh, new Rect2I(0, 0, 18, 20), new Vector2I(49, 20));
        }

        card.GenerateMipmaps();
        return _compactCounterTextures[full.GetInstanceId()] = ImageTexture.CreateFromImage(card);
    }

    /// <summary>Keep only cards that this reconciliation left on an army marker.</summary>
    private void PruneArmyCounterTextureCaches()
    {
        // A small cache can still retain an entire discarded country's cards.
        // Skip the scan only when there are enough live stacks to use all of it.
        if (!_pruneChangedCounterCards && _armyCounterTextures.Count <= 1024 &&
            _armyCounterTextures.Count <= _armyStacks.Count) return;
        // A newly completed picture may still be waiting for its marker's turn.
        // Scan once after the batch settles, never evict it between paint and use.
        if (_countersPending || _counterFlagQueue.Count > 0)
        {
            _pruneChangedCounterCards = true;
            return;
        }
        _pruneChangedCounterCards = false;
        _liveArmyCounterTextureIds.Clear();
        foreach (var marker in _armyStacks.Values)
            if (marker.FullPlateTexture is not null)
                _liveArmyCounterTextureIds.Add(marker.FullPlateTexture.GetInstanceId());

        _obsoleteArmyCounterTextureKeys.Clear();
        foreach (var (key, texture) in _armyCounterTextures)
            if (!_liveArmyCounterTextureIds.Contains(texture.GetInstanceId()))
                _obsoleteArmyCounterTextureKeys.Add(key);
        foreach (var key in _obsoleteArmyCounterTextureKeys)
        {
            var id = _armyCounterTextures[key].GetInstanceId();
            _armyCounterTextures.Remove(key);
            _compactCounterTextures.Remove(id);
        }

        // The snapshot aliases are strong references too. Release the same obsolete
        // cards here so a succession of regimes cannot pin hundreds of old textures.
        foreach (var (key, texture) in _countersBySnapshot)
            if (!_liveArmyCounterTextureIds.Contains(texture.GetInstanceId())) _countersBySnapshot.Remove(key);
        foreach (var (nation, fallback) in _counterOfNation)
            if (!_liveArmyCounterTextureIds.Contains(fallback.Texture.GetInstanceId())) _counterOfNation.Remove(nation);
        foreach (var (key, request) in _countersAsked)
            if (!_armyCounterTextures.ContainsKey(request) && !_countersBeingPainted.Contains(request))
                _countersAsked.Remove(key);
        foreach (var (colour, plate) in _plainCounters)
        {
            var id = plate.GetInstanceId();
            if (_liveArmyCounterTextureIds.Contains(id)) continue;
            _compactCounterTextures.Remove(id);
            _plainCounters.Remove(colour);
        }
        foreach (var marker in _armyMarkerPool)
        {
            if (marker.FullPlateTexture is null || _liveArmyCounterTextureIds.Contains(marker.FullPlateTexture.GetInstanceId())) continue;
            marker.FullPlateTexture = null;
            if (IsInstanceValid(marker.Plate)) marker.Plate.Texture = null;
            marker.FlagVisualId = ulong.MaxValue;
        }

        // A removed marker can still await QueueFree at the end of this frame. Drop our
        // cache references only; its sprites/materials keep their textures until then.
        // Army entries in both caches are bounded by the distinct current marker cards.
        // The compact cache is shared with fleet/support cards: leave those entries alone.
    }
}
