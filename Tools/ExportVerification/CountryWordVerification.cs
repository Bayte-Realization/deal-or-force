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
        var expected = System.Environment.GetEnvironmentVariable("DOF_LABEL_BATCH") == "1";
        var passes = new[]
        {
            ("europe", false, 51f, 16f, 9.8f),
            ("asia", false, 24f, 100f, 11.6f),
            ("flat", true, 51f, 16f, 7.4f),
            ("seam", true, 1f, 179f, 11.6f),
            ("return", false, 51f, 16f, 9.8f)
        };
        foreach (var (name, flat, lat, lon, distance) in passes)
        {
            game.VerificationContinuityView(flat, lat, lon, distance);
            await Wait(.7);
            var until = Time.GetTicksMsec() + 12000;
            while (!game.VerificationCountryLabelReady && Time.GetTicksMsec() < until) await Wait(.1);
            Check(game.VerificationCountryLabelReady, name + " label placement settled");
            var data = globe.VerificationCountryWords();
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
