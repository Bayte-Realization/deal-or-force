using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    /// <summary>
    /// Flags, cached, because the interface asks for the same dozen every time it refreshes
    /// and loading a texture per frame is a texture load per frame.
    /// </summary>
    private const int DynamicFlagCacheCap = 512;
    private static readonly Dictionary<string, Texture2D> FlagCache = new();
    private static readonly LinkedList<string> DynamicFlagLru = new();
    private static readonly Dictionary<string, LinkedListNode<string>> DynamicFlagNodes = new();

    private static void CacheDynamicFlag(string key, Texture2D texture)
    {
        FlagCache[key] = texture;
        if (DynamicFlagNodes.TryGetValue(key, out var existing))
        {
            DynamicFlagLru.Remove(existing);
            DynamicFlagLru.AddFirst(existing);
            return;
        }
        var node = DynamicFlagLru.AddFirst(key);
        DynamicFlagNodes[key] = node;
        while (DynamicFlagLru.Count > DynamicFlagCacheCap && DynamicFlagLru.Last is { } oldest)
        {
            DynamicFlagLru.RemoveLast();
            DynamicFlagNodes.Remove(oldest.Value);
            // Existing controls can still be drawing this resource.
            FlagCache.Remove(oldest.Value);
        }
    }

    private static void TouchDynamicFlag(string key)
    {
        if (DynamicFlagNodes.TryGetValue(key, out var node) && node != DynamicFlagLru.First)
        {
            DynamicFlagLru.Remove(node);
            DynamicFlagLru.AddFirst(node);
        }
    }

    // One raster per country, keyed by the saved document rather than an ever-growing series
    // of draft IDs. Campaign designs never enter the shared mod/sprite catalogue.
    private static readonly Dictionary<int, (string Document, ImageTexture Texture)> CampaignFlagCache = new();
    private static readonly Dictionary<int, (string Document, FlagDesign Design)> WaitingDesigns = new();

    /// <summary>
    /// A country's flag.
    ///
    /// The same rule as every other picture in the game: the file is the declaration.
    /// `gfx/flags/flag_fra.png` IS the flag of France, so a mod that wants a different one
    /// drops its own `flag_fra.png` into its own `gfx/flags/` and nothing else has to be
    /// written down anywhere. A country the base game has never heard of works the same way.
    ///
    /// They are pictures rather than vectors, which is a decision about who mods this game
    /// rather than about fidelity. Anybody can open a PNG in whatever they already have and
    /// paint over it; an SVG asks them to find and learn a vector editor first, and a
    /// modding format that half the people who want to use it cannot open is not a modding
    /// format. What that costs is bought back with resolution: every flag is stored far
    /// larger than any panel draws it, so it is downsampled rather than stretched, and
    /// downsampling is the direction that looks fine.
    /// </summary>
    /// <summary>The flag the interface shows for this country, for the map's own markers:
    /// one answer everywhere, provisional flag included.</summary>
    internal static Texture2D FlagTextureFor(string tag) => FlagTexture(tag);
    internal static string FlagSpriteFor(string tag) => string.IsNullOrWhiteSpace(tag) ? "" : FlagSprite(tag, out _);

    /// <summary>
    /// A flag beside a name in a list, on the button that carries the name.
    ///
    /// The picker's country rows were built without one while the movement rows under them had
    /// one, so half the list said what a country was called and only the other half said which
    /// country it was. One helper now, so the next list that shows a country cannot forget: the
    /// flag is read now rather than left to the background loader, because the list is built the
    /// moment the screen opens, before the loader has reached flags nobody has asked for yet.
    /// Not expanded: an expanded icon adds nothing to a button's minimum width, and a button in
    /// a flowing row is given exactly its minimum - the flag would get no room at all.
    /// </summary>
    internal static void ListFlag(Button button, Nation nation, int width = 22)
    {
        if (button is null || nation is null || string.IsNullOrWhiteSpace(nation.Tag)) return;
        var name = $"flag_{nation.Tag.ToLowerInvariant()}";
        var path = SpriteCatalog.TextureOf(name, $"res://game/gfx/flags/{name}.png");
        button.Icon = FlagTexture(nation.Tag) ??
            (ResourceLoader.Exists(path) ? GD.Load<Texture2D>(path) : null);
        button.ExpandIcon = false;
        button.AddThemeConstantOverride("icon_max_width", width);
    }


    private static Texture2D FlagTexture(string tag) => ResolveFlagTexture(tag, false, out _);

    // A counter already has a temporary plate and retries on subsequent frames.
    // Its flag lookup must not join an unfinished file load on the frame thread.
    internal static Texture2D FlagForCounter(string tag, out bool pending) =>
        ResolveFlagTexture(tag, true, out pending);

    private static Texture2D ResolveFlagTexture(string tag, bool deferFile, out bool pending)
    {
        pending = false;
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var sprite = FlagSprite(tag, out var nation);
        if (nation is not null)
        {
            var custom = CampaignFlagTexture(nation, deferFile, out pending);
            if (pending || custom is not null) return custom;
        }
        if (nation is not null && FlagCatalog.NeedsRegionalBanner(FlagWorld, nation, sprite))
            return ProvisionalFlag(nation, deferFile, out pending);
        var texture = RequestedFlagSprite(sprite, deferFile, out pending);
        if (pending) return null;
        if (texture is not null || nation is null) return texture;
        return ProvisionalFlag(nation, deferFile, out pending);
    }

    private static Texture2D CampaignFlagTexture(Nation nation, bool defer, out bool pending)
    {
        pending = false;
        var document = nation.CustomFlagDesignJson ?? "";
        if (_paintingDocument is not null && _paintingNationId == nation.Id && _paintingDocument != document)
            _discardFlagPaint = true;
        if (CampaignFlagCache.TryGetValue(nation.Id, out var cached))
        {
            if (cached.Document == document) return cached.Texture;
            CampaignFlagCache.Remove(nation.Id);
            // Existing HUD/counter controls can still hold the previous resource until
            // their next refresh. Let reference counting retire it after those users.
        }
        if (document.Length == 0)
        {
            WaitingDesigns.Remove(nation.Id);
            return null;
        }
        // Give the regular UI immediate access; a counter can keep its old plate.
        if (defer && _pendingDesign is not null) { pending = true; return null; }
        var design = WaitingDesigns.Remove(nation.Id, out var saved) && saved.Document == document
            ? saved.Design : CampaignCosmetics.ReadFlagDesign(nation);
        if (defer && design is not null)
        {
            if (!StartFlagPaint(design, nation.Id, document)) WaitingDesigns[nation.Id] = (document, design);
            pending = true;
            return null;
        }
        var texture = design is null ? null : FlagDesignTexture(design, FlagDesignHeight);
        CampaignFlagCache[nation.Id] = (document, texture);
        return texture;
    }

    /// <summary>
    /// Which flag this country flies today, which is no longer a fixed answer: a country
    /// that has gone communist flies something else, a restored monarchy flies its old
    /// ensign, and a country founded this morning by a secession has no file named after it
    /// at all and falls back to the flag of the people who founded it. See
    /// <see cref="FlagCatalog"/>, where all of that is data.
    /// </summary>
    private static string FlagSprite(string tag, out Nation nation)
    {
        var key = tag.ToLowerInvariant();
        var sprite = $"flag_{key}";
        nation = FlagWorld?.NationByTag(tag);
        var direct = FlagCatalog.DisplayOverride(FlagWorld, nation, sprite, SettingsCatalog.Flag(MovementFlagsSetting),
            out var drawRegional);
        if (direct.Length > 0 || drawRegional) return direct;
        if (nation is null) return sprite;
        return CachedFlag(key, sprite, nation);
    }

    private static string CachedFlag(string key, string sprite, Nation nation)
    {
        var settled = FlagCatalog.UsesSettledRegionalBanner(FlagWorld, nation);
        var allocated = settled || FlagCatalog.UsesAllocatedFlagTag(nation);
        // Kept against what the country is - every value a flag can depend on - and nothing
        // else. It used to carry the map revision too, which changes with every occupation:
        // a few months into a war every answer was stale at once, and the first screen with a
        // list of flags on it worked out a hundred and sixty of them again on the frame that
        // opened it - ten seconds for the conflicts screen. A mod reload clears it instead.
        var situation = FlagAppearance(key, nation, settled, allocated);
        if (!ResolvedFlags.TryGetValue(situation, out var resolved))
            ResolvedFlags[situation] = resolved = FlagCatalog.Resolve(FlagWorld, nation);
        return string.IsNullOrEmpty(resolved) && !allocated ? sprite : resolved;
    }

    private static string FlagAppearance(string key, Nation nation, bool settled, bool allocated) =>
        key + "|" + OpeningBanners.CollectionStamp(FlagWorld) + "|" +
            OpeningBanners.PeriodFor(FlagWorld, nation) + "|" + StateEvolution.Key(nation) + "|" + (nation.CustomFlag ?? "") + "|" + (nation.Movement?.Landless ?? false) + "|" +
            (settled ? "settled-regional" : FlagCatalog.CivilWarParentTag(nation)) + "|" +
            (allocated ? nation.FoundNameKind + "|" + nation.FoundNameId : "") + "|" +
            (nation.Movement?.Exile ?? false) + "|" + string.Join("|", FlagCatalog.All.Select(q =>
            FlagCatalog.ValueOf(q.Source, FlagWorld, nation)));

    /// <summary>
    /// Flags being read from disk in the background, by sprite, with the path each was asked for.
    ///
    /// The first diplomacy screen of a session drew two hundred and sixty flags and read every
    /// one of them from disk on the frame that opened it: thirteen seconds in the editor, the
    /// freeze a right click on a country cost. Every flag the world flies is asked for the
    /// moment a campaign starts, on the loader's own threads, so the screen finds them read.
    /// </summary>
    private static readonly Dictionary<string, FlagTextureRead> FlagsLoading = new();
    // Optional export instrumentation distinguishes request-to-collection time
    // from the foreground cost of a single lookup.
    internal static Action<string, bool> ObserveFlagFile;
    private static readonly Queue<string> WaitingFlags = new();
    // Keep procedural banners out of the ResourceLoader queue. Their resolved CPU
    // pixels can go to the worker. Godot textures always stay on the main thread.
    private const int BadgeHeight = 128;
    private static System.Threading.Tasks.Task<FlagRaster> _pendingDesign;
    private static FlagDesign _preparingDesign;
    private static string _paintingSprite;
    private static int _paintingNationId;
    private static string _paintingDocument;
    private static bool _discardFlagPaint;
    private static bool _paintingDynamic;
    internal static int FlagArtRevision { get; private set; }

    // One worker for both roster warm-up and live counters. Only copied shapes
    // and colours cross this boundary. Godot resources stay on the frame thread.
    private static bool StartFlagPaint(FlagDesign design, int nationId = -1, string document = null, string sprite = null,
        bool dynamicFlag = false, string regionalLand = null)
    {
        if (_pendingDesign is not null || !PrepareEmblems(design, out var emblems)) return false;
        _discardFlagPaint = false;
        _paintingDynamic = dynamicFlag;
        _paintingSprite = sprite;
        _paintingNationId = nationId;
        _paintingDocument = document;
        _preparingDesign = design;
        var input = design.Clone();
        var height = document is null ? BadgeHeight : FlagDesignHeight;
        _pendingDesign = System.Threading.Tasks.Task.Run(() => regionalLand is null
            ? input.RenderPrepared(height, emblems)
            : RegionalBanners.Paint(input, regionalLand));
        return true;
    }

    // A counter never joins the dossier's synchronous loader, even after a
    // missing or rejected request. Known missing pictures use the usual fallback.
    private static Texture2D RequestedFlagSprite(string sprite, bool defer, out bool pending)
    {
        pending = false;
        if (!string.IsNullOrEmpty(sprite) && FlagThumbnails.TryGetValue(sprite, out var small)) return small;
        if (!defer) return FlagSpriteTexture(sprite);
        if (string.IsNullOrEmpty(sprite)) return null;
        pending = BeginCounterSprite(sprite);
        return pending ? null : FlagCache.GetValueOrDefault(sprite);
    }

    private static bool BeginCounterSprite(string sprite)
    {
        if (string.IsNullOrEmpty(sprite) || FlagCache.ContainsKey(sprite)) return false;
        if (FlagsLoading.ContainsKey(sprite) || ReadingThumbnails.ContainsKey(sprite)) return true;
        var design = SpriteCatalog.ActiveDesign(sprite);
        if (design is null)
        {
            if (QueueFlagFile(sprite)) return true;
            // Unimported mod pictures have no ResourceLoader job. Resolve the
            // current pack on the main thread, then decode a private CPU image.
            var path = SpriteCatalog.TextureOf(sprite);
            if (path?.StartsWith("res://game/common/flag_pictures/", StringComparison.Ordinal) != true) return false;
            if (_pendingDesign is not null) return true;
            var file = GameDataLoader.FindDataFile("common", "flag_pictures", System.IO.Path.GetFileName(path));
            if (file is null) return false;
            _paintingSprite = sprite;
            _preparingDesign = null;
            _paintingDocument = null;
            _paintingDynamic = _discardFlagPaint = false;
            _pendingDesign = System.Threading.Tasks.Task.Run(() =>
            {
                using var image = Image.LoadFromFile(file);
                if (image is null || image.IsEmpty()) return null;
                image.ClearMipmaps();
                image.Convert(Image.Format.Rgba8);
                return new FlagRaster(image.GetWidth(), image.GetHeight(), image.GetData());
            });
            return true;
        }
        if (_pendingDesign is null) StartFlagPaint(design, sprite: sprite);
        return true;
    }

    internal static int PendingFlagWarmups => FlagTextureRead.Count +
        ReadingThumbnails.Count + RetiredThumbnails.Count +
        WaitingFlags.Count + CounterArtRequested.Count + (_pendingDesign is null ? 0 : 1);

    internal static void PollFlagWarmups()
    {
        if (PendingFlagWarmups == 0) return;
        PollFlagThumbnails();
        if (CounterArtRequested.Count > 0) PollCounterArt();
        if (_pendingDesign is { IsCompleted: true } ready)
        {
            var design = _preparingDesign;
            _pendingDesign = null;
            _preparingDesign = null;
            var sprite = _paintingSprite;
            _paintingSprite = null;
            var document = _paintingDocument;
            _paintingDocument = null;
            if (ready.IsFaulted) GD.PushWarning(ready.Exception.GetBaseException().Message);
            if (document is not null)
            {
                // Do not overwrite a newer design installed while painting.
                if (!_discardFlagPaint && !CampaignFlagCache.ContainsKey(_paintingNationId))
                    CampaignFlagCache[_paintingNationId] = (document, ready.IsCompletedSuccessfully ? FlagDesignTexture(ready.Result) : null);
            }
            else if (_paintingDynamic)
            {
                if (!FlagCache.ContainsKey(sprite) && ready.IsCompletedSuccessfully && ready.Result is not null)
                    CacheDynamicFlag(sprite, FlagDesignTexture(ready.Result));
            }
            // A catalogue can use different casing than its caller. Keep the
            // requested cache key, otherwise that caller retries indefinitely.
            else if (!FlagCache.ContainsKey(sprite) && ReferenceEquals(design, SpriteCatalog.ActiveDesign(sprite)))
                FlagCache[sprite] = ready.IsCompletedSuccessfully && ready.Result is not null ? FlagDesignTexture(ready.Result) : null;
        }
        RequestNextFlags(4);
        FlagTextureRead.Poll(16);
        foreach (var (sprite, read) in FlagsLoading)
        {
            if (!read.Complete) continue;
            FlagsLoading.Remove(sprite);
            ObserveFlagFile?.Invoke(sprite, false);
            // Cache a failed request until the catalogue reloads.
            FlagCache.TryAdd(sprite, read.Texture);
        }
    }

    /// <summary>Prioritise the first diplomacy rows, then trickle in the rest.</summary>
    private static void WarmFlags(Campaign campaign)
    {
        if (campaign is null || ApplicationExit.Requested) return;
        // The archive keeps a country's identity after retirement. Its flag
        // is still available on demand, but need not delay the living roster.
        // Do not refresh ActiveNations here, since that can wake a returnee.
        var player = campaign.Player;
        var roster = campaign.Nations.Where(n => (n.RetiredDay < 0 || n == player) && !string.IsNullOrWhiteSpace(n.Tag));
        var queued = new HashSet<string>(StringComparer.Ordinal);
        foreach (var nation in roster.OrderByDescending(n => n == player).ThenByDescending(n => n.Gdp))
        {
            var sprite = FlagSprite(nation.Tag, out _);
            if (!string.IsNullOrEmpty(sprite) && queued.Add(sprite)) WaitingFlags.Enqueue(sprite);
        }
        RequestNextFlags(36);
    }

    private static void RequestNextFlags(int budget)
    {
        while (budget-- > 0 && FlagsLoading.Count < 36 && ReadingThumbnails.Count < FlagThumbnailSlots &&
               WaitingFlags.TryDequeue(out var sprite))
        {
            if (string.IsNullOrEmpty(sprite) || FlagCache.ContainsKey(sprite) || FlagsLoading.ContainsKey(sprite) ||
                FlagThumbnails.ContainsKey(sprite) || ReadingThumbnails.ContainsKey(sprite)) continue;
            if (SpriteCatalog.ActiveDesign(sprite) is { } design)
            {
                if (!StartFlagPaint(design, sprite: sprite)) WaitingFlags.Enqueue(sprite);
                continue;
            }
            QueueFlagFile(sprite);
        }
    }

    private static bool QueueFlagFile(string sprite)
    {
        if (ApplicationExit.Requested) return false;
        // RequestNextFlags stops at this same bound. Markers retry when a slot opens.
        if (FlagsLoading.ContainsKey(sprite) || FlagsLoading.Count >= 36) return true;
        var path = SpriteCatalog.TextureOf(sprite, $"res://game/gfx/flags/{sprite}.png");
        if (string.IsNullOrWhiteSpace(path) || !ResourceLoader.Exists(path)) return false;
        if (QueueFlagThumbnail(sprite, path)) return true;
        if (FlagTextureRead.Begin(path) is not { } read) return false;
        FlagsLoading[sprite] = read;
        ObserveFlagFile?.Invoke(sprite, true);
        return true;
    }

    /// <summary>
    /// A flag for a country nobody drew one for (item 42 on the list).
    ///
    /// The search above ends with the people's flag and the ideology's banner, and a state
    /// founded this morning often has neither: there is no flag for "Korean" that is not the
    /// communist one, and no banner for nationalism at all - so the new country's badge was an
    /// empty frame. It gets a provisional flag instead, drawn from its own map colour, the way
    /// a new state's first flag usually is: a bicolour or a tricolour, sometimes a star. The
    /// pattern comes from the tag, so a country keeps the same flag from one session to the
    /// next, and any file a mod names after it still wins.
    /// </summary>
    /// <summary>The flat flag colours the world's flags are drawn in (vexillological standards).</summary>
    private static readonly Color[] FlagPalette =
    {
        Colors.White, Colors.Black, Color.FromHtml("#CE1126"), Color.FromHtml("#8D1B3D"), Color.FromHtml("#FF8200"),
        Color.FromHtml("#FCD116"), Color.FromHtml("#009A44"), Color.FromHtml("#006233"), Color.FromHtml("#75AADB"),
        Color.FromHtml("#0038A8"), Color.FromHtml("#002868"), Color.FromHtml("#00A3DD"), Color.FromHtml("#5B2C83")
    };

    /// <summary>The standard flag colour nearest to this one, by hue first and lightness after.</summary>
    private static Color FlagGrade(Color colour)
    {
        var best = FlagPalette[0];
        var bestScore = float.MaxValue;
        foreach (var candidate in FlagPalette)
        {
            var hue = Mathf.Abs(colour.H - candidate.H);
            hue = Mathf.Min(hue, 1f - hue);
            // Greys and near-whites have no hue worth matching: lightness decides them.
            var chroma = Mathf.Min(colour.S, candidate.S);
            var score = hue * 3f * chroma + Mathf.Abs(colour.S - candidate.S) * 0.8f + Mathf.Abs(colour.V - candidate.V) * 1.2f;
            if (score < bestScore) { bestScore = score; best = candidate; }
        }
        return best;
    }

    private readonly struct RegionalFlag
    {
        internal readonly Nation Nation;
        internal readonly bool Settled;
        private readonly string _kind, _id;

        internal RegionalFlag(Nation nation, bool settled)
        {
            Nation = nation;
            Settled = settled;
            _kind = settled && nation.FoundNameKind == "culture_adj" ? "culture" : nation.FoundNameKind;
            _id = nation.FoundNameId?.ToLowerInvariant() ?? "";
        }

        internal string Land => (_kind, _id) switch
        {
            ("land", var local) => local,
            ("region", "in_jk") or ("culture", "kashmiri") => "kashmir",
            _ => ""
        };

        // Temporary tags can belong to a different country in another bookmark.
        internal string Culture()
        {
            if (_kind == "culture" && _id.Length > 0) return _id;
            if (Nation.DeclaredCulture is { Length: > 0 } declared) return declared.ToLowerInvariant();
            if (Settled || FlagCatalog.UsesAllocatedFlagTag(Nation) || Nation.Tag == "REL") return "";
            return DemographyCatalog.PrimaryCulture(Nation.Tag).ToLowerInvariant();
        }

        internal string Identity()
        {
            if (Settled) return _id + "|" + Nation.Tag.ToLowerInvariant();
            if (_id.Length > 0) return _id;
            return !string.IsNullOrEmpty(Nation.FoundNameBase) ? Nation.FoundNameBase : Nation.Tag ?? "";
        }

        internal bool ShowsFederalStar() =>
            !Settled && Nation is { Government: "federation" } or { FoundedInRevolt: "federal" };

        internal string Key => $"provisional|{_kind}|{Identity()}|{Culture()}|{Nation.Color}|{Nation.Ideology}|{Nation.Government}|{Nation.FoundedInRevolt}";
    }

    private static Texture2D ProvisionalFlag(Nation nation) => ProvisionalFlag(nation, false, out _);
    private static Texture2D ProvisionalFlag(Nation nation, bool defer, out bool pending)
    {
        pending = false;
        if (nation is null) return null;
        var world = FlagWorld;
        if (OpeningBanners.PeriodFor(world, nation) is { Length: > 0 } period)
        {
            // Release previews have no live country row and bypass FlagSprite.
            if (!ReferenceEquals(world.NationByTag(nation.Tag), nation) &&
                OpeningBanners.TryResolve(world, nation, out var art) && art.Length > 0)
            {
                var authored = RequestedFlagSprite(art, defer, out pending);
                if (pending || authored is not null) return authored;
            }
            var standard = OpeningBanners.Standard(world, nation, period);
            if (FlagCache.TryGetValue(standard.Key, out var known))
            {
                TouchDynamicFlag(standard.Key);
                return known;
            }
            if (defer)
            {
                if (_pendingDesign is null) StartFlagPaint(standard.Draw(), sprite: standard.Key, dynamicFlag: true);
                pending = true;
                return null;
            }
            var banner = FlagDesignTexture(standard.Draw(), BadgeHeight);
            CacheDynamicFlag(standard.Key, banner);
            return banner;
        }
        var origin = new RegionalFlag(nation, FlagCatalog.UsesSettledRegionalBanner(world, nation));
        var land = origin.Land;
        // A named local design in a mod has priority over the built-in regional colours.
        // Leave these textures in the sprite cache. Evicting a procedural flag must
        // never dispose a resource which is still displayed by another country.
        if (land.Length > 0)
        {
            var local = "flag_land_" + land;
            if (SpriteCatalog.Has(local))
            {
                var own = RequestedFlagSprite(local, defer, out pending);
                if (pending || own is not null) return own;
            }
            if (RegionalBanners.LocalArt(land) is { } sprite)
            {
                var regional = RequestedFlagSprite(sprite, defer, out pending);
                if (pending || regional is not null) return regional;
            }
        }

        var key = origin.Key;
        if (FlagCache.TryGetValue(key, out var cached))
        {
            TouchDynamicFlag(key);
            return cached;
        }
        // Choose the design against live identity data here. Only the detached
        // geometry and colours go to the painter, never the country or campaign.
        if (defer)
        {
            if (_pendingDesign is null)
                StartFlagPaint(RegionalBanners.Choose(origin),
                    sprite: key, dynamicFlag: true, regionalLand: land);
            pending = true;
            return null;
        }
        var texture = FlagDesignTexture(RegionalBanners.Paint(RegionalBanners.Choose(origin), land));
        CacheDynamicFlag(key, texture);
        return texture;
    }

    private static class RegionalBanners
    {
        // Correspondences checked against game/gfx/CREDITS.md. Only a match to
        // the actual land belongs here. For example, the two Galicias differ.
        internal static string LocalArt(string land) => land switch
        {
            "abkhazia" => "flag_culture_abkhaz",
            "afar" => "flag_culture_afar",
            "altai" => "flag_culture_altai",
            "amhara" => "flag_culture_amhara",
            "balochistan" => "flag_culture_baloch",
            "bangsamoro" => "flag_culture_moro",
            "bashkortostan" => "flag_culture_bashkir",
            "basque" => "flag_culture_basque",
            "bavaria" => "flag_culture_bavarian",
            "biafra" => "flag_culture_igbo",
            "brittany" => "flag_culture_breton",
            "buryatia" => "flag_culture_buryat",
            "catalonia" => "flag_culture_catalan",
            "dagestan" => "flag_culture_dagestani",
            "gagauzia" => "flag_culture_gagauz",
            "hawaii" => "flag_culture_hawaiian",
            "ingushetia" => "flag_culture_ingush",
            "kabylia" => "flag_culture_kabyle",
            "kachin" => "flag_culture_kachin",
            "kalmykia" => "flag_culture_kalmyk",
            "karelia" => "flag_culture_karelian",
            "kashmir" => "flag_culture_kashmiri",
            "kurdistan" => "flag_culture_kurdish",
            "occitania" => "flag_culture_occitan",
            "quebec" => "flag_culture_quebecois",
            "rakhine" => "flag_culture_rakhine",
            "sakha" => "flag_culture_yakut",
            "scotland" => "flag_culture_scottish",
            "shan" => "flag_culture_shan",
            "sicily" => "flag_culture_sicilian",
            "sindh" => "flag_culture_sindhi",
            "szekely" => "flag_culture_szekely",
            "tatarstan" => "flag_culture_tatar",
            "tibet" => "flag_culture_tibetan",
            "tigray" => "flag_culture_tigrayan",
            "tuva" => "flag_culture_tuvan",
            "veneto" => "flag_culture_venetian",
            "wales" => "flag_culture_welsh",
            _ => null
        };

        // Colours for the cloth, independent of the shaded political map.
        private const string White = "#ffffff", Black = "#101820", Red = "#ce1126", Wine = "#8d1b3d";
        private const string Gold = "#fcd116", Green = "#00854a", Pine = "#006233", Orange = "#ff8200";
        private const string Navy = "#002868", Blue = "#005bbb", Sky = "#45a4db";
        private const int Height = 144, Width = Height * 3 / 2;

        internal static FlagDesign Choose(RegionalFlag origin) =>
            LocalDesign(origin.Land) ?? CivicDesign(origin);

        internal static FlagRaster Paint(FlagDesign design, string land)
        {
            // Straight bands need neither a per-pixel engine call nor supersampling.
            // Geometric devices use the same antialiased raster as the flag editor.
            if (design.Emblems.Count == 0 && design.Pattern is ("horizontal" or "vertical"))
                return StraightBands(design);
            if (land == "texas")
            {
                // A vertical hoist covering both bands is different from a canton.
                var raster = design.Render(Height);
                using var image = Image.CreateFromData(Width, Height, false, Image.Format.Rgba8, raster.Pixels);
                image.FillRect(new Rect2I(Width / 3, 0, Width * 2 / 3, Height / 2), Colors.White);
                image.FillRect(new Rect2I(Width / 3, Height / 2, Width * 2 / 3, Height / 2), Color.FromHtml(Red));
                return new FlagRaster(Width, Height, image.GetData());
            }
            return design.Render(Height);
        }

        private static FlagRaster StraightBands(FlagDesign design)
        {
            using var image = Image.CreateEmpty(Width, Height, false, Image.Format.Rgba8);
            var horizontal = design.Pattern == "horizontal";
            var size = horizontal ? Height : Width;
            var weighted = design.Weights.Count == design.Colours.Count;
            var total = weighted ? design.Weights.Sum() : design.Colours.Count;
            var weight = 0f;
            var start = 0;
            for (int i = 0; i < design.Colours.Count; i++)
            {
                weight += weighted ? design.Weights[i] : 1f;
                var end = Mathf.RoundToInt(size * weight / total);
                var rect = horizontal ? new Rect2I(0, start, Width, end - start)
                    : new Rect2I(start, 0, end - start, Height);
                image.FillRect(rect, Color.FromHtml(design.Colours[i]));
                start = end;
            }
            return new FlagRaster(Width, Height, image.GetData());
        }

        private static FlagDesign Bands(params string[] colours) =>
            new() { Pattern = "horizontal", Colours = new(colours) };

        private static FlagDesign BroadCentre(string top, string middle, string bottom, float weight = 2f) =>
            new() { Pattern = "horizontal", Colours = new() { top, middle, bottom }, Weights = new() { 1, weight, 1 } };

        private static FlagDesign Field(string pattern, params string[] colours) =>
            new() { Pattern = pattern, Colours = new(colours) };

        private static FlagDesign Hoist(string accent, params string[] bands) =>
            new() { Pattern = "hoist_triangle", Accent = accent, Colours = new(bands) };

        private static FlagDesign Mark(FlagDesign design, string shape, string colour,
            float size, float x = .5f, float y = .5f)
        {
            design.Emblems.Add(new FlagEmblem { Shape = shape, Colour = colour, Size = size, X = x, Y = y });
            return design;
        }

        // Restrained local motifs when the player has not supplied a full design.
        // Crosses occur only on identified regional patterns, never by inference.
        private static FlagDesign LocalDesign(string land) => land switch
        {
            "siberia" => Bands(White, Green),
            "ural" or "urals" => Bands(White, Green, Black),
            "far_east" => Mark(new FlagDesign { Pattern = "canton", Colours = new() { Red }, Accent = Navy },
                "sun", Gold, .35f, .20f, .25f),
            "kuban" or "don_kuban" => BroadCentre(Navy, "#b21859", Green),
            "don" => Bands(Blue, Gold, Red),
            "pomorye" => Field("nordic_cross", Navy, White, Green),
            "ingria" => Field("nordic_cross", Gold, Navy, Red),
            "prussia" => Bands(Black, White),
            "kaliningrad" => BroadCentre(Red, White, Blue, .35f),
            "donbas" => Bands(Black, Blue, Red),
            "sloboda" => Bands(Wine, Gold, Blue),
            "novorossiya" => Field("saltire", Red, White, Navy),
            "budjak" => BroadCentre(Blue, Gold, Green),
            "zaporizhzhia" => BroadCentre(Wine, Gold, Wine, .55f),
            "galicia" => Bands(Blue, Gold),
            "volhynia" => Field("cross", Red, White),
            "podolia" => Mark(Field("solid", Blue), "sun", Gold, .62f),
            "crimea" => BroadCentre(Blue, White, Red, 4f),
            "texas" => Mark(Field("solid", Navy), "star", White, .37f, 1f / 6f),
            "california" => Mark(Bands(White, White, White, White, Red), "star", Red, .24f, .14f, .21f),
            "cascadia" => Bands(Blue, White, Pine),
            "new_england" => new FlagDesign { Pattern = "canton", Colours = new() { Red },
                Accent = White, Emblems = new() { new FlagEmblem { Shape = "triangle", Colour = Pine, X = .2f, Y = .25f, Size = .36f } } },
            "dixie" => Field("saltire", Red, White, Navy),
            "manchuria" => Field("vertical", Red, Gold, Navy),
            "hadhramaut" => Bands(Sky, White, Green),
            "south_arabia" => Hoist(Sky, Red, White, Black),
            "hejaz" => Hoist(Red, Black, Green, White),
            "asir" => Hoist(Wine, Green, White, Green),
            "cyrenaica" => BroadCentre(Red, Black, Green),
            "fezzan" => Bands(Black, Gold, Wine),
            "volga" => Bands(Gold, Blue, White),
            "chernozemye" => Bands(Black, Gold, Green),
            "central_russia" => BroadCentre(White, Blue, Red),
            "northwest_russia" => Bands(White, Blue, Red, White),
            "novgorod" => Bands(White, Blue, Black),
            "north_caucasus" => BroadCentre(Green, White, Green),
            "primorye" => Field("diagonal", Red, Blue, White),
            "amur" => BroadCentre(Red, White, Blue, .25f),
            "transbaikalia" => Hoist(Gold, Green, Red),
            "kuzbass" => Field("vertical", Navy, Red, Red),
            "tavrida" => Bands(Sky, White, Gold),
            "midwest" => Mark(Bands(Navy, White, Gold), "star", Navy, .26f),
            "rockies" => Field("diagonal", Blue, Green, White),
            "florida" => Mark(Field("saltire", White, Red), "disc", Gold, .25f),
            "alaska" => Alaska(),
            "deseret" => Mark(BroadCentre(Navy, White, Gold), "star", Navy, .33f),
            "scotland" => Field("saltire", Blue, White),
            "wales" => Bands(White, Green),
            "kurdistan" => Mark(Bands(Red, White, Green), "sun", Gold, .46f),
            "balochistan" => Hoist(Navy, Green, Red),
            "bavaria" => Bands(White, Sky),
            "rhineland" => Bands(Green, White, Red),
            "saxony" => Bands(White, Green),
            "lombardy" => Mark(Field("solid", Green), "diamond", White, .58f),
            "veneto" => BroadCentre(Wine, Gold, Wine),
            "sicily" => Field("diagonal", Gold, Red),
            "occitania" => Mark(Field("solid", Red), "eight_point_star", Gold, .52f),
            "brittany" => Bands(Black, White, Black, White, Black),
            "normandy" => BroadCentre(Red, Gold, Red, .6f),
            "rio_grande" => Field("diagonal", Green, Gold, Red),
            "sao_paulo" => new FlagDesign { Pattern = "canton", Colours = new() { Black, White, Black, White, Black }, Accent = Red },
            "yucatan" => Field("vertical", Green, White, Red),
            "zhongyuan" => Mark(Field("solid", Red), "sun", Gold, .44f),
            "xibei" => Mark(Field("solid", Navy), "sun", Gold, .44f),
            "yunnan" => Field("diagonal", Pine, Red, Gold),
            "shanxi" => BroadCentre(Red, Gold, Red, .35f),
            "fujian" => Mark(Bands(Blue, Blue, White), "sun", White, .37f, .5f, .33f),
            "silesia" => Bands(Gold, Blue),
            "andalusia" => Bands(Green, White, Green),
            "kashubia" => Bands(Black, Gold),
            "hanover" => Bands(Gold, White),
            "osetia" or "south_ossetia" => Bands(White, Red, Gold),
            "polesia" => Bands(White, Wine, Green),
            _ => null
        };

        private static FlagDesign Alaska()
        {
            var sky = Mark(Field("solid", "#0f204b"), "star", Gold, .16f, .83f, .17f);
            foreach (var (x, y) in new[] { (.12f, .36f), (.22f, .39f), (.32f, .49f), (.40f, .62f),
                (.52f, .66f), (.54f, .83f), (.42f, .80f) })
                Mark(sky, "star", Gold, .10f, x, y);
            return sky;
        }

        private static FlagDesign CivicDesign(RegionalFlag origin)
        {
            var nation = origin.Nation;
            var culture = origin.Culture();
            // Use the country's non-translated identity, never game RNG or string.GetHashCode().
            var seed = 2166136261u;
            foreach (var ch in origin.Identity() + "|" + culture)
                seed = unchecked((seed ^ ch) * 16777619u);

            var group = DemographyCatalog.Culture(culture)?.Group;
            var map = FlagGrade(Color.FromString(nation.Color ?? "", Color.FromHtml(Navy)));
            var field = "#" + map.ToHtml(false).ToLowerInvariant();
            // Narrow matches before wider families. No generic shield or religious
            // device: an actual authored banner can carry them, a colour guess cannot.
            if (culture == "belarusian")
                return nation.Ideology == "communism" ? Bands(Red, Red, Green) : Bands(White, Red, White);
            if (!origin.Settled && nation.Ideology == "communism")
            {
                var baseBand = field is "#ce1126" or "#8d1b3d" ? Navy : field;
                return Mark(Bands(Red, Red, Red, baseBand), "star", Gold, .31f, .17f, .25f);
            }

            var (a, b, c) = Palette(group, field);

            if ((seed & 16) != 0) (a, c) = (c, a);
            if (origin.ShowsFederalStar())
                return Mark(BroadCentre(a, b, c), "star", a, .34f);
            if (nation.Government?.Contains("monarchy") == true)
                return BroadCentre(a, b, a, (seed & 32) == 0 ? .5f : 2f);

            return Patterns[seed % Patterns.Length](a, b, c);
        }

        private static (string, string, string) Palette(string group, string field)
        {
            if (group is not null && Palettes.TryGetValue(group, out var palette)) return palette;
            if (field is "#ffffff" or "#fcd116" or "#ff8200" or "#75aadb" or "#00a3dd") return (Navy, field, Wine);
            var accent = field is "#ce1126" or "#8d1b3d" ? Navy : Red;
            return (field, White, accent);
        }

        private static readonly Dictionary<string, (string, string, string)> Palettes = new(StringComparer.Ordinal)
        {
            ["east_slavic"] = (Blue, White, Wine),
            ["west_slavic"] = (Blue, White, Wine),
            ["south_slavic"] = (Blue, White, Wine),
            ["finnic"] = (Pine, White, Navy),
            ["uralic"] = (Pine, White, Navy),
            ["baltic"] = (Pine, White, Navy),
            ["arabic"] = (Black, White, Green),
            ["turkic"] = (Blue, White, Pine),
            ["mongolic"] = (Blue, White, Pine),
            ["iranian"] = (Green, White, Red),
            ["bantu"] = (Pine, Gold, Red),
            ["niger_congo"] = (Pine, Gold, Red),
            ["chadic"] = (Pine, Gold, Red),
            ["nilotic"] = (Pine, Gold, Red),
            ["indo_aryan"] = (Orange, Navy, White),
            ["dravidian"] = (Orange, Navy, White),
            ["han"] = (Wine, Gold, Navy),
            ["tibeto_burman"] = (Wine, Gold, Navy),
            ["tibetic"] = (Wine, Gold, Navy),
            ["iberoamerican"] = (Blue, White, Green),
            ["austronesian"] = (Blue, White, Green),
            ["polynesian"] = (Blue, White, Green),
        };

        // Keep this order stable so a saved identity continues to draw the same flag.
        private static readonly Func<string, string, string, FlagDesign>[] Patterns =
        {
            static (a, b, c) => Bands(a, b),
            static (a, b, c) => Field("vertical", c, b, a),
            static (a, b, c) => Field("diagonal", a, c, b),
            static (a, b, c) => BroadCentre(a, b, c),
            static (a, b, c) => Field("vertical", a, b, b, a),
            static (a, b, c) => Hoist(a, b, c),
            static (a, b, c) => BroadCentre(b, a, b),
            static (a, b, c) => Field("vertical", b, c),
            static (a, b, c) => BroadCentre(c, b, a, .5f),
            static (a, b, c) => Hoist(c, a, b, a),
        };
    }

    internal static Texture2D FlagSpriteTexture(string sprite)
    {
        if (string.IsNullOrEmpty(sprite)) return null;
        if (FlagCache.TryGetValue(sprite, out var cached)) return cached;
        // Asked for in the background already: take it, waiting only for what is left of it.
        if (FlagsLoading.Remove(sprite, out var loading))
        {
            var warmed = loading.Take();
            ObserveFlagFile?.Invoke(sprite, false);
            if (warmed is not null) return FlagCache[sprite] = warmed;
        }
        // A flag described in common/flag_designs is drawn, not loaded: there is no file.
        if (SpriteCatalog.ActiveDesign(sprite) is { } design)
            return FlagCache[sprite] = FlagDesignTexture(design, BadgeHeight);
        var path = SpriteCatalog.TextureOf(sprite, $"res://game/gfx/flags/{sprite}.png");
        Texture2D texture = null;
        if (!string.IsNullOrWhiteSpace(path) && ResourceLoader.Exists(path))
            texture = GD.Load<Texture2D>(path);
        else if (path?.StartsWith("res://game/common/flag_pictures/", StringComparison.Ordinal) == true &&
                 GameDataLoader.FindDataFile("common", "flag_pictures", System.IO.Path.GetFileName(path)) is { } file)
        {
            // Loose art is not processed by Godot’s importer. Keep a single set of
            // mipmaps for the roster, dossier and small flags on the map.
            using var image = Image.LoadFromFile(file);
            if (image is not null && !image.IsEmpty())
            {
                if (image.GetHeight() >= 128 && !image.HasMipmaps())
                    image.GenerateMipmaps();
                texture = ImageTexture.CreateFromImage(image);
                GlobePresentation.RememberDrawnFlag(texture, image);
            }
        }
        FlagCache[sprite] = texture;
        return texture;
    }

    /// <summary>
    /// The world the flags are being chosen for, and the answers already worked out for it.
    ///
    /// Which flag a country flies now depends on what that country is, so the interface has
    /// to be able to ask the campaign - and asking per badge per refresh would walk the
    /// candidate list a few hundred times a second. The answer only changes when the country
    /// does, so it is kept against the things it was worked out from.
    /// </summary>
    private static readonly System.WeakReference<Campaign> FlagWorldRef = new(null);
    private static Campaign FlagWorld => FlagWorldRef.TryGetTarget(out var world) ? world : null;
    private FlagClothSettingsPulse _flagClothPulse;
    private static readonly Dictionary<string, string> ResolvedFlags = new();

    /// <summary>The settings id that lets movements fly their own flags.</summary>
    private const string MovementFlagsSetting = "movement_flags";

    /// <summary>Point the flags at a campaign, forgetting what was worked out for the last one.</summary>
    private static void BindFlags(Campaign campaign)
    {
        FlagWorldRef.SetTarget(campaign);
        ForgetFlags();
        WarmFlags(campaign);
    }

    /// <summary>Drop the cache when the sprite catalogue changes under it - a mod reload.</summary>
    private static void ForgetFlags()
    {
        FlagArtRevision++;
        ForgetFlagThumbnails();
        ForgetCounterArt();
        _paintingSprite = _paintingDocument = null;
        CampaignFlagCache.Clear();
        WaitingDesigns.Clear();
        FlagCache.Clear();
        DynamicFlagLru.Clear();
        DynamicFlagNodes.Clear();
        ResolvedFlags.Clear();
        WaitingFlags.Clear();
        _pendingDesign = null;
        _preparingDesign = null;
        foreach (var sprite in FlagsLoading.Keys) ObserveFlagFile?.Invoke(sprite, false);
        FlagsLoading.Clear();
    }

    /// <summary>
    /// A flag at a given height, in its own proportions.
    ///
    /// Every flag file is stored at the same height and its own width, so a Nepalese
    /// pennant and a Swiss square keep their shape instead of being squeezed into one
    /// rectangle. The frame is there for the flags that are mostly white: without it Japan
    /// dissolves into the panel behind it.
    /// </summary>
    private Control FlagBadge(string tag, float height, string tooltip = "")
    {
        if (_flagClothPulse is null)
        {
            _flagClothPulse = new FlagClothSettingsPulse();
            AddChild(_flagClothPulse);
        }
        return FlagFrame(FlagTexture(tag), height, tooltip);
    }

    /// <summary>
    /// The badge itself, for a flag picture already chosen - the same frame and proportions
    /// wherever a flag stands beside words, including screens with no campaign behind them
    /// (the language list draws each language's flag with it).
    /// </summary>
    internal static Control FlagFrame(Texture2D texture, float height, string tooltip = "")
    {
        var width = texture is null || texture.GetHeight() <= 0
            ? height * 1.5f
            : height * texture.GetWidth() / texture.GetHeight();

        var frame = new PanelContainer
        {
            CustomMinimumSize = new Vector2(Mathf.Round(width) + 2, Mathf.Round(height) + 2),
            // Its own width, never the column's: in a vertical list a badge took the whole
            // column, and the deal composer drew Poland as two bands half a screen wide.
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            TooltipText = Ui.Tip(tooltip)
        };
        var border = new StyleBoxFlat
        {
            BgColor = MenuChromeTheme.WellTop,
            BorderColor = MenuChromeTheme.BrassHi,
            ContentMarginLeft = 1, ContentMarginRight = 1,
            ContentMarginTop = 1, ContentMarginBottom = 1
        };
        border.SetBorderWidthAll(1);
        border.SetCornerRadiusAll(2);
        frame.AddThemeStyleboxOverride("panel", border);

        var rect = new TextureRect
        {
            Texture = texture,
            Material = FlagClothPresentation.Material,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            // And in its own proportions whatever the frame is given; filtered through its
            // mipmaps, because a flag stored 512 pixels high and drawn 24 high is otherwise a
            // field of jagged pixels.
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            TextureFilter = TextureFilterEnum.LinearWithMipmaps,
            CustomMinimumSize = new Vector2(Mathf.Round(width), Mathf.Round(height))
        };
        frame.AddChild(rect);
        return frame;
    }

    /// <summary>The side panel's flag: whoever it is about, or nothing when it is about a screen.</summary>
    private void ShowSideFlag(string tag)
    {
        if (_sideFlag is null) return;
        _sideFlag.Visible = !string.IsNullOrWhiteSpace(tag) && FlagTexture(tag) is not null;
        if (_sideFlag.Visible) SetFlag(_sideFlag, tag, 26);
    }

    /// <summary>Point an existing badge at another country without rebuilding it.</summary>
    private static void SetFlag(Control badge, string tag, float height)
    {
        if (badge is null || badge.GetChildCount() == 0 ||
            badge.GetChild(0) is not TextureRect rect) return;
        var texture = FlagTexture(tag);
        if (rect.Texture == texture) return;
        rect.Texture = texture;
        var width = texture is null || texture.GetHeight() <= 0
            ? height * 1.5f
            : height * texture.GetWidth() / texture.GetHeight();
        rect.CustomMinimumSize = new Vector2(Mathf.Round(width), Mathf.Round(height));
        badge.CustomMinimumSize = new Vector2(Mathf.Round(width) + 2, Mathf.Round(height) + 2);
    }
}
