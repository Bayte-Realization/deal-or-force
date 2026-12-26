using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task<bool> WaitForCounterArt(Func<bool> ready)
    {
        var deadline = Time.GetTicksMsec() + 20000;
        do
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (ready()) return true;
        } while (Time.GetTicksMsec() < deadline);
        return false;
    }

    private async Task VerifyCounterRoster(DealOrForceGame game, string[] tags)
    {
        var live = game.VerificationMapControl;
        var world = game.VerificationWorld;
        var settled = await WaitForCounterArt(() => live.VerificationCounterIdle);
        Check(settled && live.VerificationAllCounterCards(), "every rendered army uses the current national flag and a completed card");
        var source = tags.Select(DealOrForceGame.FlagTextureFor).ToArray();
        // A large mod may alias existing pictures. Give 1,500 different tags
        // real textures without allocating 1,500 duplicate copies of them.
        var aliases = Enumerable.Range(0, 1500).Select(i => "QABURST" + i).ToArray();
        var fixture = new GlobePresentation();
        try
        {
            DealOrForceGame.VerificationCounterAliases(aliases, source);
            var oneCountry = Enumerable.Repeat(aliases[0], 1500).ToArray();
            Check(fixture.VerificationEnqueueRoster(oneCountry) == 1,
                "1,500 stacks of one country schedule exactly one flag request");
            var start = Time.GetTicksUsec();
            var count = fixture.VerificationEnqueueRoster(aliases);
            var queuedUs = Time.GetTicksUsec() - start;
            var drained = await WaitForCounterArt(() => fixture.VerificationServiceRoster(1));
            GD.Print($"COUNTER_ROSTER tags={aliases.Length} enqueue_us={queuedUs} elapsed_us={Time.GetTicksUsec()-start} {fixture.VerificationFlagStats()}");
            Check(count == aliases.Length && drained && fixture.VerificationWarmRoster(aliases, source),
                "all 1,500 aliases survive a warm pass with no repeat request or wholesale eviction");
            var alloc = GC.GetAllocatedBytesForCurrentThread();
            start = Time.GetTicksUsec();
            var requeued = fixture.VerificationEnqueueRoster(oneCountry);
            var hitUs = Time.GetTicksUsec() - start;
            var hitBytes = GC.GetAllocatedBytesForCurrentThread() - alloc;
            GD.Print($"COUNTER_HOT stacks=1500 tags=1 elapsed_us={hitUs} allocated_bytes={hitBytes} queued={requeued}");
            Check(requeued == 0, "the same 1,500 stacks need no new load after their flag arrives");
            Check(fixture.VerificationRetiredCard(source[0]), "reused country slot cannot inherit a prior flag and releases obsolete aliases");
        }
        finally
        {
            DealOrForceGame.VerificationCounterAliases(aliases, null);
            fixture.Free();
        }
        // The active map may show only one player's two armies. Exercise both
        // card assignment paths independently of fog or the player's map filters.
        var ruler = world.NationByTag("RUS");
        var original = ruler.Ideology;
        var countries = tags.Select(world.NationByTag).Prepend(ruler).DistinctBy(n => n.Id).Take(100).ToArray();
        var templates = UnitTypeCatalog.All.Select(unit => unit.Id).ToArray();
        var cards = new GlobePresentation();
        var supplySymbol = !SpriteCatalog.Has("unit_artillery");
        try
        {
            if (supplySymbol)
                SpriteCatalog.Merge("""{"unit_artillery":"res://game/gfx/interface/icons/icon_artillery.png"}""",
                    "res://game", "counter probe", null);
            GlobePresentation.ForgetCounterSymbols();
            var start = Time.GetTicksUsec();
            cards.VerificationAssignCards(world, countries, templates);
            var firstUs = Time.GetTicksUsec() - start;
            var ready = await WaitForCounterArt(() => cards.VerificationAssignCards(world, countries, templates));
            GD.Print($"COUNTER_ASSIGN tags={countries.Length} stacks=1500 first_us={firstUs} elapsed_us={Time.GetTicksUsec()-start} {cards.VerificationFlagStats()}");
            Check(ready && cards.VerificationAllCounterCards() && cards.VerificationCardsBounded(countries.Length),
                "1,500 live and snapshot marker assignments share one finished card per country and release every temporary plate");
            if (!ready) return;
            Check(cards.VerificationSymbolLoaded("unit_artillery"),
                "a mod's cold artillery picture was decoded before painting the branch symbol");
            Check(cards.VerificationCardPixels(templates), "all branch symbols and flag chips match full and compact reference pixels");
            var oldId = cards.VerificationFlagId(ruler.Tag);
            var former = DealOrForceGame.FlagSpriteFor(ruler.Tag);
            ruler.Ideology = original == "communism" ? "nationalism" : "communism";
            var renewed = await WaitForCounterArt(() => cards.VerificationAssignCards(world, countries, templates));
            Check(renewed && oldId != 0 && former != DealOrForceGame.FlagSpriteFor(ruler.Tag) &&
                cards.VerificationFlagId(ruler.Tag) != oldId &&
                cards.VerificationFlagId(ruler.Tag) == DealOrForceGame.FlagTextureFor(ruler.Tag)?.GetInstanceId() &&
                cards.VerificationAllCounterCards() && cards.VerificationCardsBounded(countries.Length),
                "all stationary cards switch regimes and retire the previous texture without a new army order");
        }
        finally
        {
            ruler.Ideology = original;
            if (supplySymbol)
                SpriteCatalog.Merge("""{"unit_artillery":{"remove":true}}""", "res://game", "counter probe", null);
            cards.Free();
        }
    }

    private async Task VerifyCounterEmblems(DealOrForceGame game, string[] countries)
    {
        var globe = game.VerificationMapControl;
        var pictures = countries.Select(DealOrForceGame.FlagSpriteFor)
            .Where(s => !string.IsNullOrEmpty(SpriteCatalog.TextureOf(s)) && FlagMarks.Find(s) is null).Take(13).ToArray();
        Check(pictures.Length == 13, "independent imported sprites are available for the emblem fixture");
        if (pictures.Length != 13) return;
        var tags = Enumerable.Range(0, 12).Select(i => "QAMARK" + i).ToArray();
        var designs = tags.Select((tag, i) => new FlagDesign
        {
            Id = "flag_" + tag.ToLowerInvariant(), Pattern = "vertical", Colours = new() { "#532312", "#207852" },
            Emblems = new() { new FlagEmblem { Shape = "", Colour = "", Sprite = pictures[i], Size = .75f } }
        }).ToArray();
        foreach (var design in designs) FlagDesignCatalog.Put(design);
        var cold = DealOrForceGame.FlagForCounter(tags[0], out var pending);
        Check(pending && cold is null, "an imported emblem does not synchronously paint on its first lookup");
        DealOrForceGame.PollFlagWarmups();
        // Replace a design while its old picture is being loaded or decoded.
        designs[0].Emblems[0].Sprite = pictures[^1];
        FlagDesignCatalog.Put(designs[0]);
        var start = Time.GetTicksUsec();
        globe.VerificationCounterRequests(tags);
        var ready = await WaitForCounterArt(() => globe.VerificationFlagsReady(tags, 0) &&
            globe.VerificationCounterIdle && DealOrForceGame.PendingFlagWarmups == 0);
        GD.Print($"COUNTER_EMBLEMS tags={tags.Length} settle_us={Time.GetTicksUsec()-start} {globe.VerificationFlagStats()}");
        Check(ready, "unique emblem imports, paints and counter requests all drain on a paused map");
        if (!ready) return;
        Check(tags.Select((tag, index) => DealOrForceGame.VerificationEmblemPixels(
                tag, designs[index], globe.VerificationFlagId(tag))).All(match => match),
            "each streamed emblem matches a fresh editor raster pixel for pixel after a catalogue reload");
        Check(globe.VerificationAllCounterCards(), "reloading mod artwork also refreshes every existing army card");
        var regional = new Nation { Id = 64000, MapIndex = 64000, Tag = "QATX", FoundNameKind = "land",
            FoundNameId = "texas", Color = "#291955", DeclaredCulture = "american" };
        var first = DealOrForceGame.VerificationDeferredBanner(regional, out var waiting);
        var completed = await WaitForCounterArt(() => DealOrForceGame.PendingFlagWarmups == 0);
        var banner = DealOrForceGame.VerificationDeferredBanner(regional, out var stillWaiting);
        Check(first is null && waiting && completed && !stillWaiting && banner is not null &&
            DealOrForceGame.VerificationRegionalPixels(banner), "a new regional country defers its banner and preserves the hoist and both bands");
    }
}

public partial class DealOrForceGame
{
    internal static Texture2D VerificationDeferredBanner(Nation nation, out bool pending) =>
        ProvisionalFlag(nation, true, out pending);

    internal static bool VerificationRegionalPixels(Texture2D texture)
    {
        using var image = texture.GetImage();
        return image.GetWidth() == 216 && image.GetHeight() == 144 &&
            image.GetPixel(10, 10) == Color.FromHtml("#002868") &&
            image.GetPixel(180, 30) == Colors.White && image.GetPixel(180, 110) == Color.FromHtml("#ce1126");
    }

    internal static void VerificationCounterAliases(string[] tags, Texture2D[] sources)
    {
        for (int i = 0; i < tags.Length; ++i)
        {
            var sprite = "flag_" + tags[i].ToLowerInvariant();
            if (sources is null) FlagCache.Remove(sprite);
            else FlagCache[sprite] = sources[i % sources.Length];
        }
    }

    internal static bool VerificationEmblemPixels(string tag, FlagDesign design, ulong flagId)
    {
        var texture = FlagTextureFor(tag);
        if (texture is null || texture.GetInstanceId() != flagId) return false;
        // Explicit readback belongs to this post-measurement oracle only.
        using var rendered = texture.GetImage();
        rendered.ClearMipmaps();
        rendered.Convert(Image.Format.Rgba8);
        using var original = GD.Load<Texture2D>(SpriteCatalog.TextureOf(design.Emblems[0].Sprite)).GetImage();
        var pixels = CounterArtPixels(original, emblem: true);
        return pixels is not null && rendered.GetData().SequenceEqual(design.Render(BadgeHeight, _ => pixels).Pixels);
    }
}

public sealed partial class GlobePresentation
{
    internal bool VerificationAssignCards(Campaign world, Nation[] countries, string[] templates)
    {
        _campaign = world;
        _flatMap = _flatStrategicCounters = true;
        _lastLockFreeArmyVersion = 1;
        var state = CounterFlagState(FlagCatalog.VisualStateHash(world));
        var changed = state != _flagsOfHash;
        RefreshFlagsOfThisSync(state, true);
        ServiceCounterFlags();
        for (int i = 0; i < 1500; ++i)
        {
            int index = i % countries.Length;
            var country = countries[index];
            var template = templates[index % templates.Length];
            var key = (country.Id, i, 0, 0);
            var creating = !_armyStacks.TryGetValue(key, out var marker);
            if (creating)
            {
                _nationByMapIndex[country.MapIndex] = country;
                _armyStacks[key] = marker = new ArmyStackMarker { NationId = country.Id, TemplateId = template };
            }
            if (!creating && !changed && marker.FlagVisualId != ulong.MaxValue && !_changedFlagTags.Contains(country.Tag)) continue;
            if ((i / countries.Length) % 2 == 0) RefreshLiveCounterArt(marker, country, template, creating);
            else
            {
                var st = new VisualArmyStack { NationId = country.Id, NationTag = country.Tag,
                    NationMapIndex = (ushort)country.MapIndex, TemplateId = template };
                var flag = FlagThisSync(st.NationTag).Id;
                marker.FullPlateTexture = CounterTextureThisSync(in st, country.Color, flag, out var drawn);
                marker.FlagVisualId = drawn ? flag : ulong.MaxValue;
            }
        }
        FinishCounterPass();
        return VerificationCounterIdle && _countersAsked.Count == 0;
    }

    internal bool VerificationCardsBounded(int countries) => _armyStacks.Count == 1500 &&
        _armyCounterTextures.Count == countries && _compactCounterTextures.Count == countries &&
        _countersBySnapshot.Count == countries && _counterOfNation.Count == countries && _plainCounters.Count == 0;

    internal bool VerificationSymbolLoaded(string name) =>
        SymbolArtImages.TryGetValue(SpriteCatalog.TextureOf(name), out var image) && image is not null && !image.IsEmpty();

    internal bool VerificationCardPixels(string[] templates)
    {
        var reference = new GlobePresentation { _campaign = _campaign };
        try
        {
            foreach (var template in templates)
            {
                var marker = _armyStacks.Values.First(m => m.TemplateId == template);
                var expected = reference.ArmyCounterTexture(_campaign.NationById(marker.NationId), template);
                using var first = expected.GetImage();
                using var second = marker.FullPlateTexture.GetImage();
                if (!first.GetData().SequenceEqual(second.GetData())) return false;
                using var compact = reference.CompactCounterTexture(expected, ArmySymbolBounds).GetImage();
                using var streamed = _compactCounterTextures[marker.FullPlateTexture.GetInstanceId()].GetImage();
                if (!compact.GetData().SequenceEqual(streamed.GetData())) return false;
            }
            return true;
        }
        finally { reference.Free(); }
    }

    internal bool VerificationCounterIdle => _counterFlagQueue.Count == 0 && _queuedFlagTags.Count == 0 &&
        _countersBeingPainted.Count == 0 && !_countersPending && _changedFlagTags.Count == 0;

    internal bool VerificationAllCounterCards()
    {
        int checkedCards = 0, unmatched = 0;
        foreach (var marker in _armyStacks.Values)
        {
            if (_campaign.NationById(marker.NationId) is not { } nation) { unmatched++; continue; }
            checkedCards++;
            if (marker.FlagVisualId == 0 || marker.FlagVisualId != VerificationFlagId(nation.Tag) ||
                !_countersBySnapshot.TryGetValue((nation.MapIndex, marker.TemplateId ?? "", marker.FlagVisualId), out var expected) ||
                !ReferenceEquals(expected, marker.FullPlateTexture)) unmatched++;
        }
        GD.Print($"COUNTER_CARDS stacks={checkedCards} unmatched={unmatched} cards={_armyCounterTextures.Count} snapshot={_countersBySnapshot.Count} compact={_compactCounterTextures.Count} temporary={_plainCounters.Count}");
        return checkedCards > 0 && unmatched == 0;
    }

    internal int VerificationEnqueueRoster(string[] tags, int state = 1)
    {
        RefreshFlagsOfThisSync(state, true);
        foreach (var tag in tags) FlagThisSync(tag);
        return _counterFlagQueue.Count;
    }

    internal bool VerificationServiceRoster(int state)
    {
        RefreshFlagsOfThisSync(state, true);
        ServiceCounterFlags();
        return _counterFlagQueue.Count == 0 && _queuedFlagTags.Count == 0;
    }

    internal bool VerificationWarmRoster(string[] tags, Texture2D[] source)
    {
        RefreshFlagsOfThisSync(1, true);
        for (int i = 0; i < tags.Length; ++i)
            if (FlagThisSync(tags[i]).Id != source[i % source.Length]?.GetInstanceId()) return false;
        return _counterFlagQueue.Count == 0;
    }

    internal bool VerificationRetiredCard(Texture2D old)
    {
        var id = old.GetInstanceId();
        _armyCounterTextures[(7, "old")] = old;
        _countersBySnapshot[(7, "old", id)] = old;
        _counterOfNation[7] = ("old", id, old);
        var next = CounterTextureThisSync(7, "new", "line_infantry", "#223344", 0, out _);
        var pooled = new ArmyStackMarker { FullPlateTexture = old, FlagVisualId = id };
        _armyMarkerPool.Push(pooled);
        PruneArmyCounterTextureCaches();
        return !ReferenceEquals(old, next) && _countersBySnapshot.Count == 0 && _counterOfNation.Count == 0 &&
            _plainCounters.Count == 0 && pooled.FullPlateTexture is null && pooled.FlagVisualId == ulong.MaxValue;
    }
}
