using System;
using System.Collections.Generic;
using System.IO;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The baked ground on a phone (<see cref="PhoneGroundFile"/>): which device takes it and how much of
/// it, the map program built for it, and the old ground's own textures, which a phone showing the
/// baked ground does not hold until something on screen needs them.
///
/// Cost on the Galaxy S22, measured: docs/PHONE_GROUND_2026_11_30_RU.md.
/// </summary>
public sealed partial class GlobePresentation
{
    public const string PhoneGroundSetting = "map_phone_ground";

    /// <summary>What a worker needs to read the phone's ground. No path: the old ground stays.</summary>
    private readonly record struct PhoneGroundAsk(string Path, int SkipLevels, bool Astc)
    {
        public bool Wanted => !string.IsNullOrEmpty(Path);
        public string Key => Wanted ? Path + "#" + SkipLevels : "";
    }

    /// <summary>The slot raster of the old ground, packed, for the day a look or a map mode asks for it.</summary>
    private sealed record OldGroundWaiting(byte[] PackedSlots, int Width, int Height);

    // The program the map runs was built for the baked ground (PackedMapShader, phoneGround).
    private bool _phoneGroundShader;
    private PhoneGroundAsk _phoneGroundShown;
    private bool _terrainPresented;
    private OldGroundWaiting _oldGroundWaiting;

    /// <summary>"old", "plain" (a quarter of the pictures) or "sharp" (all of them): what this device draws its ground from.</summary>
    internal static string PhoneGroundChoice()
    {
        if (!PhoneMap) return "old";
        var chosen = SettingsCatalog.Of(PhoneGroundSetting) is null ? "auto" : SettingsCatalog.Chosen(PhoneGroundSetting);
        if (chosen is "old" or "plain" or "sharp") return chosen;
        // Nothing weaker than the S22 has been measured, so a device of the low tier keeps what it had.
        return Platform.PlatformProfile.Current?.GraphicsQualityTier == Platform.PlatformGraphicsTier.MobileLow ? "old" : "plain";
    }

    /// <summary>Main thread: what this device, this setting and this map's files allow.</summary>
    private static PhoneGroundAsk PhoneGroundRequest()
    {
        var choice = PhoneGroundChoice();
        var path = TerrainCatalog.GroundPhonePath;
        if (choice == "old" || TerrainCatalog.ReliefColorOpacity > 0f || string.IsNullOrEmpty(path) || !File.Exists(path))
            return default;
        return new PhoneGroundAsk(path, choice == "sharp" ? 0 : 1, RenderingServer.HasOsFeature("astc"));
    }

    /// <summary>Any thread: the phone's two pictures as the card takes them. False leaves the old ground.</summary>
    private static bool TakePhoneGround(TerrainImages prepared, PhoneGroundAsk ask)
    {
        if (!ask.Wanted) return false;
        static long Bytes(string path) => !string.IsNullOrEmpty(path) && File.Exists(path) ? new FileInfo(path).Length : 0;
        if (!PhoneGroundFile.TryRead(ask.Path, Bytes(TerrainCatalog.GroundColorPath), Bytes(TerrainCatalog.GroundLightPath),
                ask.SkipLevels, out var colour, out var light, out var why))
        {
            GD.PushWarning($"[dof] phone ground left out ({why}): {ask.Path}");
            return false;
        }
        if (!ask.Astc && (colour.Packing == PhoneGroundFile.Packing.Astc8x8 || light.Packing == PhoneGroundFile.Packing.Astc8x8))
        {
            GD.PushWarning("[dof] phone ground left out: this card does not read ASTC");
            return false;
        }
        Image colourImage = PhoneGroundImage(colour), lightImage = PhoneGroundImage(light);
        if (colourImage is null || lightImage is null)
        {
            colourImage?.Dispose();
            lightImage?.Dispose();
            GD.PushWarning($"[dof] phone ground left out (the engine refused a picture): {ask.Path}");
            return false;
        }
        prepared.Colour = colourImage;
        prepared.Light = lightImage;
        prepared.Ground = true;
        return true;
    }

    private static Image PhoneGroundImage(PhoneGroundFile.Picture picture)
    {
        var format = picture.Packing switch
        {
            PhoneGroundFile.Packing.Etc2Rgb8 => Image.Format.Etc2Rgb8,
            PhoneGroundFile.Packing.Etc2R11 => Image.Format.Etc2R11,
            _ => Image.Format.Astc8X8
        };
        var image = Image.CreateFromData(picture.Width, picture.Height, picture.LevelCount > 1, format, picture.Levels);
        if (image is not null && !image.IsEmpty()) return image;
        image?.Dispose();
        return null;
    }

    /// <summary>The program that goes with the ground on screen. A change is a recompile, so it is made only when it must be.</summary>
    private void SetPhoneGroundShader(bool ground)
    {
        if (_packedLookups is null || !PhoneMap || _phoneGroundShader == ground) return;
        _phoneGroundShader = ground;
        _globeMaterial.Shader.Code = PackedMapCode();
        GD.Print("[dof] map program rebuilt for " + (ground ? "the baked ground" : "the old ground"));
    }

    /// <summary>Whether the slot raster and all tiles but the grain's may stay off the card: nothing drawn now reads them.</summary>
    private bool OldGroundNotOnScreen(bool bakedGround) =>
        bakedGround && PhoneMap && _mapLookRealistic && _mapMode is not (StrategicMapMode.Terrain or StrategicMapMode.Relief);

    /// <summary>
    /// The old ground's tiles and slots, put on the card when a look or a map mode first reads them.
    /// A phone on the baked ground never does in an ordinary game, and until then holds 5 MB less.
    /// </summary>
    private void EnsureOldGround()
    {
        var waiting = _oldGroundWaiting;
        if (waiting is null || _globeMaterial is null) return;
        _oldGroundWaiting = null;
        var definitions = TerrainCatalog.All;
        var activeProfile = Platform.PlatformProfile.Current;
        var isTouchPrimary = activeProfile?.IsTouchPrimary == true || ShouldUseHalfResMobileMapTextures(activeProfile);
        var prepared = TakeTerrainImages(definitions, isTouchPrimary, default);
        UploadTerrainTiles(definitions, prepared);
        using (var surface = Image.CreateFromData(waiting.Width, waiting.Height, false, Image.Format.R8,
                   K4os.Compression.LZ4.LZ4Pickler.Unpickle(waiting.PackedSlots)))
            UpdateTerrainTexture(ref _terrainSurfaceTexture, "terrain_surface", surface);
        foreach (var unused in new[] { prepared.Height, prepared.Colour, prepared.Floor, prepared.Lake, prepared.River, prepared.Light })
            unused?.Dispose();
        WakeGlobeRendering();
        GD.Print("[dof] old ground put on the card: " + definitions.Count + " tiles, slots " + waiting.Width + "x" + waiting.Height);
    }

    /// <summary>The setting changed while a map is up: take or give back the pictures without another load.</summary>
    public void ApplyPhoneGroundSetting()
    {
        if (!_terrainPresented || _globeMaterial is null || _packedLookups is null || !PhoneMap) return;
        var ask = PhoneGroundRequest();
        if (ask == _phoneGroundShown) return;
        var loaded = new TerrainImages();
        var has = TakePhoneGround(loaded, ask);
        ShowGroundPictures(has, has ? loaded.Colour : ReliefImage("", new Color(.57f, .58f, .47f)), loaded.Light);
        if (!OldGroundNotOnScreen(has)) EnsureOldGround();
        _phoneGroundShown = has ? ask : default;
        WakeGlobeRendering();
    }

    /// <summary>For the console: what the ground is drawn from and what that holds on the card.</summary>
    public string PhoneGroundReport()
    {
        if (!PhoneMap) return "Not a phone's map: the ground is the desktop's.";
        static string Shape(ImageTexture texture, bool mipmaps = true) => texture is null ? "none"
            : FormattableString.Invariant($"{texture.GetWidth()}x{texture.GetHeight()} {texture.GetFormat()} {MemoryReport.Size(texture.GetWidth(), texture.GetHeight(), 1, texture.GetFormat(), mipmaps && texture.GetWidth() > 8) / 1048576.0:0.0} MB");
        return $"setting {SettingsCatalog.Chosen(PhoneGroundSetting)} -> {PhoneGroundChoice()}; " +
               (_phoneGroundShown.Wanted ? $"baked ground from level {_phoneGroundShown.SkipLevels}" : "old ground") +
               $"; program for {(_phoneGroundShader ? "baked" : "old")} ground\n" +
               $"colour {Shape(_reliefColorTexture)}; light {Shape(_groundLightTexture)}; " +
               $"slots {Shape(_terrainSurfaceTexture, mipmaps: false)}; tiles and slots {(_oldGroundWaiting is null ? "on the card" : "not on the card, but the one grain tile")}";
    }

    /// <summary>The colour and the light the map reads, and the switch and program that go with them. Takes the images.</summary>
    private void ShowGroundPictures(bool hasGround, Image colour, Image light)
    {
        var previousColour = _reliefColorTexture;
        UpdateTerrainTexture(ref _reliefColorTexture, "relief_color", colour);
        if (!ReferenceEquals(previousColour, _reliefColorTexture)) previousColour?.Dispose();
        colour.Dispose();
        var previousLight = _groundLightTexture;
        if (hasGround) UpdateTerrainTexture(ref _groundLightTexture, "relief_light", light);
        else if (_groundLightTexture is not null)
        {
            _globeMaterial.SetShaderParameter("relief_light", default(Variant));
            _groundLightTexture = null;
        }
        if (!ReferenceEquals(previousLight, _groundLightTexture)) previousLight?.Dispose();
        light?.Dispose();
        _globeMaterial.SetShaderParameter("ground_ready", hasGround ? 1f : 0f);
        SetPhoneGroundShader(hasGround);
    }

    /// <summary>Which tile lends the baked ground its grain close in: the plains, the commonest ground there is.</summary>
    private static int GrainTile(IReadOnlyList<TerrainDefinition> definitions)
    {
        for (var index = 0; index < definitions.Count; index++)
            if (string.Equals(definitions[index].Id, "plains", StringComparison.OrdinalIgnoreCase)) return index;
        return 0;
    }

    /// <summary>
    /// Tells the phone's program where the grain tile lies in the array on the card and how bright it
    /// is on average, so the program reads the tile once and never its smallest level. The mean is
    /// taken the way the program would have read it: bytes averaged, then decoded from sRGB.
    /// </summary>
    private void SetPhoneGrain(Image tile, int layer)
    {
        var mean = 0.2f;
        if (tile is not null && !tile.IsEmpty() && tile.GetFormat() == Image.Format.Rgba8)
        {
            var count = tile.GetWidth() * tile.GetHeight();
            var data = tile.GetData();
            long red = 0, green = 0, blue = 0;
            for (var i = 0; i < count; i++) { red += data[i * 4]; green += data[i * 4 + 1]; blue += data[i * 4 + 2]; }
            static float Linear(double value) => (float)(value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4));
            mean = 0.2126f * Linear(red / 255.0 / count) + 0.7152f * Linear(green / 255.0 / count) + 0.0722f * Linear(blue / 255.0 / count);
        }
        _globeMaterial.SetShaderParameter("phone_grain_layer", (float)layer);
        _globeMaterial.SetShaderParameter("phone_grain_mean", Math.Max(mean, 0.02f));
    }

    private void UploadTerrainTiles(IReadOnlyList<TerrainDefinition> definitions, TerrainImages prepared)
    {
        if (PhoneMap && definitions.Count > 0) SetPhoneGrain(prepared.Tiles[GrainTile(definitions)], GrainTile(definitions));
        var images = new Godot.Collections.Array<Image>();
        for (var index = 0; index < definitions.Count; index++) images.Add(prepared.Tiles[index]);
        var tiles = new Texture2DArray();
        try
        {
            var error = tiles.CreateFromImages(images);
            if (error != Error.Ok) throw new InvalidDataException($"Terrain texture array: {error}");
            _globeMaterial.SetShaderParameter("terrain_tiles", tiles);
        }
        finally
        {
            images.Clear();
            Array.Clear(prepared.Tiles);
        }
    }
}
