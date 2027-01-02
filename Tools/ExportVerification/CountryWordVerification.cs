using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;
using WordSample = (int Words, int Count, int Nodes, int Visible, bool Valid);

namespace DealOrForce;

public partial class ExportVerification
{
    // The map paints only part of the list in a frame. Wait for deferred captions before reading them.
    private async Task<bool> CountryLabelsReady(DealOrForceGame game, TimeSpan? timeout = null)
    {
        var until = Time.GetTicksMsec() + (timeout ?? TimeSpan.FromSeconds(12)).TotalMilliseconds;
        while (!game.VerificationCountryLabelReady && Time.GetTicksMsec() < until) await Wait(.1);
        return game.VerificationCountryLabelReady;
    }

    private async Task VerifyCountryWords(DealOrForceGame game)
    {
        await ConfigureVerificationWindow();
        var world = game.VerificationWorld;
        var globe = game.VerificationMapControl;
        world.IsPaused = true;
        ApplyCountryTourLanguage(game);
        await VerifyMapToggleLabelsIfRequested(game);
        var before = CampaignFingerprint.Of(world);
        var expected = ExpectCountryBatches;
        var passes = CountryWordViews(out var hierarchy);
        var firstView = true;
        foreach (var (name, flat, lat, lon, distance) in passes)
        {
            game.VerificationContinuityView(flat, lat, lon, distance);
            await Wait(.7);
            Check(await CountryLabelsReady(game), name + " label placement settled");
            if (firstView)
            {
                Check(globe.VerificationCaptionReuse(), "unchanged captions reuse their layout, changed inputs invalidate it");
                firstView = false;
            }
            var data = globe.VerificationCountryWords();
            if (hierarchy)
            {
                Check(globe.VerificationTypeReadings(world, name), name + " projected type and glyph counts");
                Check(globe.VerificationCaptionErrors(world, checkRendered: true).Length == 0,
                    name + " current country titles and unambiguous atlas captions match drawn words");
            }
            Check(CompleteNames(globe, world, data, expected), name + " complete names");
            Check(data.Valid, name + " visible, finite, correctly projected letters");
            PrintCountryWordSample(name, data);
            await Capture("country-words-" + name);
        }
        Check(CampaignFingerprint.Of(world) == before, "atlas sweep leaves gameplay untouched");
    }

    private static bool ExpectCountryBatches =>
        System.Environment.GetEnvironmentVariable("DOF_LABEL_BATCH") != "0" && DisplayServer.GetName() != "headless";

    private static bool CompleteNames(GlobePresentation globe, Campaign world, WordSample data, bool expected) =>
        Loc.Language is "hindi" or "chinese_simplified" or "chinese_traditional" or "cantonese"
            ? globe.VerificationNativeNames(world)
            : (expected ? data.Words > 50 : data.Words == 0) && data.Count > 250;

    private static void ApplyCountryTourLanguage(DealOrForceGame game)
    {
        var lang = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
        if (lang is "russian" or "english" or "hindi" or "chinese_simplified" or "chinese_traditional" or "cantonese")
        {
            Loc.Language = lang;
            game.Call("RefreshLocalisedText");
        }
    }

    private static (string Name, bool Flat, float Latitude, float Longitude, float Distance)[] CountryWordViews(
        out bool hierarchy)
    {
        var passes = new[]
        {
            ("europe", false, 51f, 16f, 9.8f),
            ("asia", false, 24f, 100f, 11.6f),
            ("flat", true, 51f, 16f, 7.4f),
            ("seam", true, 1f, 179f, 11.6f),
            ("return", false, 51f, 16f, 9.8f)
        };
        hierarchy = System.Environment.GetEnvironmentVariable("DOF_LABEL_HIERARCHY") == "1";
        if (System.Environment.GetEnvironmentVariable("DOF_TERRAIN_ZOOM") == "1")
            return TerrainZoomViews();
        if (hierarchy) passes = passes.Concat(new[]
        {
            ("sahara-far", false, 21f, 13f, 12.5f),
            ("congo-mid", false, 4f, 20f, 9.0f),
            ("coast-near", false, 52f, 5f, 7.0f),
            ("coast-flat", true, 52f, 5f, 5.4f),
            ("sahara-return", false, 21f, 13f, 12.5f)
        }).ToArray();
        if (Loc.Language == "hindi")
            return passes.Concat(new[] { ("india", false, 24f, 80f, 8.3f), ("india-flat", true, 24f, 80f, 6.9f) }).ToArray();
        return passes;
    }

    // Sample both sides of the India terrain detail transition, then return
    // to the original camera distance to catch stale tiles.
    private static (string, bool, float, float, float)[] TerrainZoomViews()
    {
        int[] steps = [830, 840, 844, 848, 852, 856, 860, 864, 869, 875, 880, 910, 950, 1000, 1100, 1200, 830];
        return steps.Select((step, index) =>
            ($"terrain-{index:D2}-{step}", false, 24f, 80f, step / 100f)).ToArray();
    }

    private static void PrintCountryWordSample(string name, WordSample data)
    {
        GD.Print($"WORD_SAMPLE view={name} words={data.Words} letters={data.Count} nodes={data.Nodes} visible={data.Visible} " +
                 $"draws={Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame)} " +
                 $"objects={Performance.GetMonitor(Performance.Monitor.ObjectNodeCount)} " +
                 $"textures={Performance.GetMonitor(Performance.Monitor.RenderTextureMemUsed)} " +
                 $"buffers={Performance.GetMonitor(Performance.Monitor.RenderBufferMemUsed)}");
    }
}

public partial class GlobePresentation
{
    internal bool VerificationCaptionReuse()
    {
        int hits = 0;
        foreach (var (id, cached) in _countryLabelCache)
        {
            if (!CanReuseLayout(cached, cached.Source, cached.Anchor)) continue;
            hits++;
            var fresh = FitCountryName(id, cached.Anchor, cached.Source);
            if (!cached.Matches(fresh)) return false;
            if (cached.Plan != fresh.Plan) return false;
            if (!InvalidatesChanges(cached)) return false;
        }
        var original = MeasureCaptionFits(FitCountryName);
        var retained = MeasureCaptionFits(ResolveCaption);
        GD.Print($"CAPTION_REUSE hits={hits} total={_countryLabelCache.Count} " +
                 $"fit_bytes={original.Bytes} reuse_bytes={retained.Bytes} " +
                 $"fit_us={original.Micros} reuse_us={retained.Micros}");
        return hits > 0;
    }

    private static bool InvalidatesChanges(in CountryLabelCacheEntry cached)
    {
        var source = cached.Source;
        var anchor = cached.Anchor;
        var font = source.Type with { Revision = source.Type.Revision + 1 };
        var groundChecked = cached with { DependsOnGround = true };
        return !cached.CanReuse(source with { Name = source.Name + "!" }, anchor) &&
               !cached.CanReuse(source with { Tag = source.Tag + "!" }, anchor) &&
               !cached.CanReuse(source with { Type = font }, anchor) &&
               !cached.CanReuse(source, anchor with { CenterX = anchor.CenterX + 1 }) &&
               !groundChecked.CanReuse(source, anchor);
    }

    private (long Bytes, ulong Micros) MeasureCaptionFits(
        Func<int, TerritoryLabelLayout.TerritoryLabelAnchor, CaptionSource, CountryLabelCacheEntry> fit)
    {
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var started = Time.GetTicksUsec();
        foreach (var (id, cached) in _countryLabelCache)
        {
            _ = fit(id, cached.Anchor, cached.Source);
        }
        return (GC.GetAllocatedBytesForCurrentThread() - allocated, Time.GetTicksUsec() - started);
    }

    // Optional measurement with exactly the same probe in the two exports.
    internal bool VerificationTypeReadings(Campaign world, string view)
    {
        var viewport = ViewportSize();
        var fixedPixel = 2f * Mathf.Tan(Mathf.DegToRad(_camera.Fov * .5f)) / viewport.Y;
        var flatPixel = _camera.Size / viewport.Y;
        var root = _countryLabelRoot.GlobalTransform;
        var camera = _camera.GlobalTransform;
        var valid = true;
        var names = new List<string>();
        foreach (var tag in new[] { "MLI", "NGA", "COD", "CAF", "AFG", "FRA", "GBR", "NLD", "DEU", "POL", "SRB" })
        {
            var id = world.NationByTag(tag)?.MapIndex ?? 0;
            if (_countryLabelCache.TryGetValue(id, out var item)) MeasureCountry(tag, id, item);
        }
        var largestCity = LargestVisibleCityType(fixedPixel);
        GD.Print($"LABEL_RANGE_EM {view} viewport={viewport} city={largestCity:F2} " + string.Join(" ", names));
        return valid && names.Count > 0;

        void MeasureCountry(string tag, int id, in CountryLabelCacheEntry item)
        {
            _countryWords.TryGetValue(id, out var batch);
            var count = batch is null ? item.Glyphs.Length : batch.Letters.Length;
            valid &= count == (item.Joined?.Words.Length ?? item.Text.Count(c => c != ' '));
            if (count < 1 || !TryLetterPosition(item, batch, root, count / 2, out var middle)) return;
            var depth = camera.Basis.Z.Dot(camera.Origin - middle);
            if (depth <= 0f) return;
            float em = ProjectedEm(id, item, depth);
            valid &= float.IsFinite(em) && em > 0;
            var shown = _countryLabelGroups.TryGetValue(id, out var group) && group.IsVisibleInTree();
            names.Add($"{tag}={(shown ? 1 : 0)}/{em:F2}");
        }

        float ProjectedEm(int id, in CountryLabelCacheEntry item, float depth)
        {
            var unit = _flatMap ? flatPixel : fixedPixel * depth;
            float scale = _countryAppliedScale.GetValueOrDefault(id, 1f);
            return item.PixelSize * item.FontSize * scale / unit;
        }
    }

    private float LargestVisibleCityType(float fixedPixel)
    {
        var largestCity = 0f;
        foreach (var pin in _cityPins)
            if (IsInstanceValid(pin.Name) && pin.Name.IsVisibleInTree())
                largestCity = MathF.Max(largestCity, pin.CachedNamePixelSize * pin.CachedFontSize / (_flatMap ? 1f : fixedPixel));
        return largestCity;
    }

    internal bool VerificationNativeNames(Campaign world)
    {
        if (_countryLabelCache.Count < 100) return false;
        int shaped = 0;
        foreach (var (id, label) in _countryLabelCache)
        {
            if (_countryWords.ContainsKey(id)) continue;
            if (!CompleteNativeRuns(label)) return false;
            if (label.Joined != null) shaped++;
        }
        return SampleNativeName(world, shaped);
    }

    private static bool CompleteNativeRuns(in CountryLabelCacheEntry label)
    {
        var native = label.Glyphs.Select(g => g.Node.Text);
        if (!JoinedMapWords.NeedsShaping(label.Text))
            return string.Concat(native) == label.Text.Replace(" ", "");
        return native.SequenceEqual(label.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private bool SampleNativeName(Campaign world, int shaped)
    {
        var tag = Loc.Language == "hindi" ? "IND" : "CHN";
        var idToRead = world.NationByTag(tag).MapIndex;
        if (!_countryLabelCache.TryGetValue(idToRead, out var item)) return false;
        GD.Print($"NATIVE_NAMES locale={Loc.Language} captions={_countryLabelCache.Count} joined={shaped} " +
                 $"sample={item.Text} pieces={item.Glyphs.Length}");
        return Loc.Language == "hindi" ? shaped > 80 && item.Joined is not null : item.Glyphs.Length > 0;
    }

    internal WordSample VerificationCountryWords()
    {
        var count = _countryGlyphs.Count;
        if (_wordBatchEnabled == true) ReportWordAtlas();
        var valid = true;
        var visible = 0;
        var pages = 0;
        foreach (var (id, word) in _countryWords)
        {
            count += word.Letters.Length;
            if (word.Pages[0].Layer.IsVisibleInTree()) visible++;
            if (!_countryLabelCache.TryGetValue(id, out var item)) { valid = false; continue; }
            pages += word.Pages.Length;
            valid &= item.Glyphs.Length == 0 && word.Pages.Sum(p => p.Instances.InstanceCount) == item.Text.Count(c => c != ' ');
            valid &= word.IsFlat == _flatMap;
            valid &= ValidCountryLetters(word);
        }
        return (_countryWords.Count, count, _countryGlyphs.Count + pages, visible, valid);
    }

    private void ReportWordAtlas()
    {
        var unsupported = string.Join("", _wordCharacters.Where(x => !x.Value.Page.IsValid).Select(x => x.Key));
        GD.Print($"WORD_ATLAS pages={_wordCharacters.Values.Select(g => g.Page).Distinct().Count()} missing={unsupported}");
    }

    private static bool ValidCountryLetters(CountryWord word)
    {
        var valid = true;
        for (var i = 0; i < word.Letters.Length; i++)
        {
            ref readonly var letter = ref word.Letters[i];
            valid &= WithinWordAtlas(letter.Art) &&
                     word.Pages[letter.Surface].Instances.GetInstanceTransform(letter.Slot).IsFinite();
        }
        return valid;
    }

    private static bool WithinWordAtlas(in AtlasGlyph art) =>
        art.Page.IsValid && art.UV.Position.X >= 0 && art.UV.Position.Y >= 0 &&
        art.UV.End.X <= 1 && art.UV.End.Y <= 1;
}
