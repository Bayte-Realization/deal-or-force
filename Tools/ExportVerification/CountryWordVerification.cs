using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyCountryWords(DealOrForceGame game)
    {
        await ConfigureVerificationWindow();
        var world = game.VerificationWorld;
        var globe = game.VerificationMapControl;
        world.IsPaused = true;
        var lang = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
        if (lang is "russian" or "english")
        {
            Loc.Language = lang;
            game.Call("RefreshLocalisedText");
        }
        var before = CampaignFingerprint.Of(world);
        var expected = System.Environment.GetEnvironmentVariable("DOF_LABEL_BATCH") != "0" &&
            DisplayServer.GetName() != "headless";
        var passes = new[]
        {
            ("europe", false, 51f, 16f, 9.8f),
            ("asia", false, 24f, 100f, 11.6f),
            ("flat", true, 51f, 16f, 7.4f),
            ("seam", true, 1f, 179f, 11.6f),
            ("return", false, 51f, 16f, 9.8f)
        };
        var hierarchy = System.Environment.GetEnvironmentVariable("DOF_LABEL_HIERARCHY") == "1";
        if (hierarchy) passes = passes.Concat(new[]
        {
            ("sahara-far", false, 21f, 13f, 12.5f),
            ("congo-mid", false, 4f, 20f, 9.0f),
            ("coast-near", false, 52f, 5f, 7.0f),
            ("coast-flat", true, 52f, 5f, 5.4f),
            ("sahara-return", false, 21f, 13f, 12.5f)
        }).ToArray();
        foreach (var (name, flat, lat, lon, distance) in passes)
        {
            game.VerificationContinuityView(flat, lat, lon, distance);
            await Wait(.7);
            var until = Time.GetTicksMsec() + 12000;
            while (!game.VerificationCountryLabelReady && Time.GetTicksMsec() < until) await Wait(.1);
            Check(game.VerificationCountryLabelReady, name + " label placement settled");
            var data = globe.VerificationCountryWords();
            if (hierarchy)
            {
                Check(globe.VerificationTypeReadings(world, name), name + " projected type and glyph counts");
                Check(globe.VerificationCaptionErrors(world, checkRendered: true).Length == 0,
                    name + " current country titles and unambiguous atlas captions match drawn words");
            }
            Check((expected ? data.Words > 50 : data.Words == 0) && data.Count > 250, name + " complete names");
            Check(data.Valid, name + " visible, finite, correctly projected letters");
            GD.Print($"WORD_SAMPLE view={name} words={data.Words} letters={data.Count} nodes={data.Nodes} visible={data.Visible} " +
                     $"draws={Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame)} " +
                     $"objects={Performance.GetMonitor(Performance.Monitor.ObjectNodeCount)} " +
                     $"textures={Performance.GetMonitor(Performance.Monitor.RenderTextureMemUsed)} " +
                     $"buffers={Performance.GetMonitor(Performance.Monitor.RenderBufferMemUsed)}");
            await Capture("country-words-" + name);
        }
        Check(CampaignFingerprint.Of(world) == before, "atlas sweep leaves gameplay untouched");
    }
}

public partial class GlobePresentation
{
    // Optional measurement with exactly the same probe in the two exports.
    internal bool VerificationTypeReadings(Campaign world, string view)
    {
        var viewport = ViewportSize();
        var fixedPixel = 2f * Mathf.Tan(Mathf.DegToRad(_camera.Fov * .5f)) / viewport.Y;
        var flatPixel = _camera.Size / viewport.Y;
        var root = _countryLabelRoot.GlobalTransform;
        var camera = _camera.GlobalTransform;
        var valid = true;
        var names = new System.Collections.Generic.List<string>();
        foreach (var tag in new[] { "MLI", "NGA", "COD", "CAF", "AFG", "FRA", "GBR", "NLD", "DEU", "POL", "SRB" })
        {
            var id = world.NationByTag(tag)?.MapIndex ?? 0;
            if (!_countryLabelCache.TryGetValue(id, out var item)) continue;
            _countryWords.TryGetValue(id, out var batch);
            var count = batch?.Letters.Length ?? item.Glyphs.Length;
            valid &= count == item.Text.Count(c => c != ' ');
            if (count < 1 || !TryLetterPosition(item, batch, root, count / 2, out var middle)) continue;
            var depth = camera.Basis.Z.Dot(camera.Origin - middle);
            if (depth <= 0f) continue;
            var unit = _flatMap ? flatPixel : fixedPixel * depth;
            float scale = _countryAppliedScale.TryGetValue(id, out var size) ? size : 1f;
            float em = item.PixelSize * item.FontSize * scale / unit;
            valid &= float.IsFinite(em) && em > 0;
            var shown = _countryLabelGroups.TryGetValue(id, out var group) && group.IsVisibleInTree();
            names.Add($"{tag}={(shown ? 1 : 0)}/{em:F2}");
        }
        var largestCity = 0f;
        foreach (var pin in _cityPins)
            if (IsInstanceValid(pin.Name) && pin.Name.IsVisibleInTree())
                largestCity = MathF.Max(largestCity, pin.CachedNamePixelSize * pin.CachedFontSize / (_flatMap ? 1f : fixedPixel));
        GD.Print($"LABEL_RANGE_EM {view} viewport={viewport} city={largestCity:F2} " + string.Join(" ", names));
        return valid && names.Count > 0;
    }

    internal (int Words, int Count, int Nodes, int Visible, bool Valid) VerificationCountryWords()
    {
        var count = _countryGlyphs.Count;
        if (_wordBatchEnabled == true)
        {
            var unsupported = string.Join("", _wordCharacters.Where(x => !x.Value.Page.IsValid).Select(x => x.Key));
            GD.Print($"WORD_ATLAS pages={_wordCharacters.Values.Select(g => g.Page).Distinct().Count()} missing={unsupported}");
        }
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
            for (var i = 0; i < word.Letters.Length; i++)
            {
                var art = word.Letters[i].Art;
                valid &= art.Page.IsValid && art.UV.Position.X >= 0 && art.UV.Position.Y >= 0 &&
                         art.UV.End.X <= 1 && art.UV.End.Y <= 1 && word.Pages[word.Letters[i].Surface].Instances.GetInstanceTransform(word.Letters[i].Slot).IsFinite();
            }
        }
        return (_countryWords.Count, count, _countryGlyphs.Count + pages, visible, valid);
    }
}
