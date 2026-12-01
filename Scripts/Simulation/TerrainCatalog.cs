using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>Content, not an enum: mods can introduce terrain without recompiling the game.</summary>
public sealed record TerrainDefinition(
    string Id, string Name, int Color, string Texture,
    float MovementSpeed = 1, float Attack = 1, float Defense = 1,
    float CombatWidth = 1, float Supply = 1, string TextureRelative = "");

public static partial class TerrainCatalog
{
    private static readonly Dictionary<string, TerrainDefinition> Definitions = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<int, string> Overrides = new();
    public static string TerrainPath { get; private set; } = "";
    public static string HeightPath { get; private set; } = "";
    public static string ReliefColorPath { get; private set; } = "";
    /// <summary>The depth of the sea: white along the coast and on the shelves, dark over the abyss.</summary>
    public static string BathymetryPath { get; private set; } = "";
    /// <summary>What the ground looks like from above, and the light on its relief. Pictures only; the
    /// simulation reads terrain.png. Empty where a map brings its own land without them.</summary>
    public static string GroundColorPath { get; private set; } = "";
    public static string GroundLightPath { get; private set; } = "";
    /// <summary>The light's smaller levels, each lit at its own scale (GroundLightLevels): the picture
    /// beside the light, or empty where the ground in use has none and keeps plain mipmaps.</summary>
    public static string GroundLightFarPath => string.IsNullOrEmpty(GroundLightPath) ? ""
        : GroundFile(name => Path.Combine(Path.GetDirectoryName(GroundLightPath) ?? "", name), GroundLightLevels.FileStem);
    /// <summary>The same pair made small and packed for a phone's card (bake_ground_phone.py). It lies
    /// beside the pair it was made from; empty where the ground in use has none.</summary>
    public static string GroundPhonePath { get; private set; } = "";
    public const string GroundPhoneFile = "ground_phone.bin";
    /// <summary>The side of a terrain tile on the GPU. Close in a tile is magnified many times, so
    /// it is kept sharper than the 256 it used to be squeezed to; a slow machine can ask for less.</summary>
    public static int TileResolution { get; private set; } = 512;
    /// <summary>How much fine grain the ground gets back close in, from a second, finer look at the same tile.</summary>
    public static float DetailStrength { get; private set; } = .35f;
    /// <summary>How strongly slopes are shaded, lit from the north-west as an atlas lights them.</summary>
    public static float ReliefShading { get; private set; } = .9f;
    /// <summary>How wide the meeting of two grounds is, in terrain texels.</summary>
    public static float TerrainBlendTexels { get; private set; } = 2.6f;
    /// <summary>Whether ground tiles are made seamless as they load. A mod whose tiles already
    /// repeat cleanly - painted to tile - can switch it off and keep them exactly as drawn.</summary>
    public static bool SeamlessTiles { get; private set; } = true;
    public static float PoliticalOpacity { get; private set; } = .68f;
    public static float TileRepeat { get; private set; } = 180;
    public static float ReliefStrength { get; private set; } = .8f;
    public static float ReliefColorOpacity { get; private set; } = 0;
    public static string LoadError { get; private set; } = "";
    public static IReadOnlyList<TerrainDefinition> All => Definitions.Values.OrderBy(x => x.Id, StringComparer.Ordinal).ToArray();
    public static TerrainDefinition Get(string id) => Definitions.GetValueOrDefault(id ?? "") ?? Definitions["plains"];
    static TerrainCatalog() => ResetCatalog();

    public static void ResetCatalog()
    {
        Definitions.Clear();
        Overrides.Clear();
        Definitions["plains"] = new("plains", "Plains", 0x8DAB68, "");
        TerrainPath = HeightPath = ReliefColorPath = BathymetryPath = GroundColorPath = GroundLightPath = GroundPhonePath = "";
        TileResolution = 512;
        DetailStrength = .35f;
        ReliefShading = .9f;
        TerrainBlendTexels = 2.6f;
        SeamlessTiles = true;
        PoliticalOpacity = .68f;
        TileRepeat = 180;
        ReliefStrength = .8f;
        ReliefColorOpacity = 0;
        Water = new WaterAppearance();
        var root = GameDataLoader.DataFolder();
        var errors = new List<string>();
        if (root is not null) ApplyDirectory(root, errors);
        else errors.Add("Game data directory was not found.");
        if (!string.Equals(MapCatalog.ActiveMapId, MapCatalog.StandardId, StringComparison.Ordinal))
        {
            var packTerrain = MapCatalog.ResolveMapFile("terrain.png");
            if (!string.IsNullOrEmpty(packTerrain)) TerrainPath = packTerrain;
            var packHeight = MapCatalog.ResolveMapFile("heightmap.png");
            if (!string.IsNullOrEmpty(packHeight)) HeightPath = packHeight;
            var packRelief = MapCatalog.ResolveMapFile("relief_color.png");
            if (!string.IsNullOrEmpty(packRelief)) ReliefColorPath = packRelief;
            var packBathymetry = MapCatalog.ResolveMapFile("bathymetry.png");
            if (!string.IsNullOrEmpty(packBathymetry)) BathymetryPath = packBathymetry;
            // A pack with land of its own must not be lit by this Earth's mountains.
            var packGround = GroundFile(name => MapCatalog.ResolveMapFile("ground", name), "ground_color");
            var packLight = GroundFile(name => MapCatalog.ResolveMapFile("ground", name), "ground_light");
            var ownLand = !SameFolder(packHeight, packGround) || !SameFolder(packTerrain, packGround);
            GroundColorPath = ownLand ? "" : packGround;
            GroundLightPath = ownLand ? "" : packLight;
            var packPhone = MapCatalog.ResolveMapFile("ground", GroundPhoneFile) is { Length: > 0 } phone && File.Exists(phone) ? phone : "";
            GroundPhonePath = ownLand || !SameFolder(packHeight, packPhone) || !SameFolder(packTerrain, packPhone) ||
                              !BesidePair(packPhone, packGround, packLight) ? "" : packPhone;
        }
        LoadError = string.Join("\n", errors);
    }

    private static string GroundFile(Func<string, string> resolve, string name)
    {
        foreach (var extension in new[] { ".png", ".webp", ".jpg" })
            if (resolve(name + extension) is { Length: > 0 } found && File.Exists(found)) return found;
        return "";
    }

    /// <summary>Whether a land raster and a baked ground come from one map: the ground lies in its ground folder.</summary>
    private static bool SameFolder(string land, string ground) =>
        string.IsNullOrEmpty(land) || string.IsNullOrEmpty(ground) ||
        string.Equals(Path.GetDirectoryName(land), Path.GetDirectoryName(Path.GetDirectoryName(ground)),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a phone's copy lies in the folder of the pictures in use: it is made from them and goes with them.</summary>
    private static bool BesidePair(string phone, params string[] pair) =>
        pair.All(picture => string.IsNullOrEmpty(phone) || string.IsNullOrEmpty(picture) ||
            string.Equals(Path.GetDirectoryName(phone), Path.GetDirectoryName(picture), StringComparison.OrdinalIgnoreCase));

    /// <summary>Ordered per-field overlays. Paths belong to the package that declares them.</summary>
    public static void ApplyDirectory(string root, List<string> errors)
    {
        ApplyWaterDirectory(root, errors);
        foreach (var previous in Definitions.Values.ToArray())
            if (!string.IsNullOrEmpty(previous.TextureRelative) && File.Exists(LocalPath(root, previous.TextureRelative)))
                Definitions[previous.Id] = previous with { Texture = Asset(root, previous.TextureRelative) };
        // Walked rather than asked for, because a terrain declaration carries texture
        // paths that belong to the package that declared them - so the record the loader
        // keeps of what is moddable has to be told by hand.
        GameDataLoader.Asked.Add("common/terrain");
        foreach (var path in GameDataLoader.TopLevelDataFiles(LocalPath(root, "common/terrain"), "common/terrain", errors))
        try
        {
            using var json = JsonDocument.Parse(StructuredData.ReadJson(path), GameDataLoader.ForgivingJson);
            foreach (var entry in json.RootElement.EnumerateObject())
            {
                var value = entry.Value;
                var previous = Definitions.GetValueOrDefault(entry.Name) ??
                    new TerrainDefinition(entry.Name, entry.Name, -1, "");
                var color = value.TryGetProperty("color", out var c)
                    ? int.Parse(c.GetString()!.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                    : previous.Color;
                if (color <= 0 || color > 0xffffff || Definitions.Values.Any(t => t.Id != entry.Name && t.Color == color))
                    throw new InvalidDataException($"Terrain {entry.Name} needs a unique, nonblack #RRGGBB color.");
                if (!Definitions.ContainsKey(entry.Name) && Definitions.Count >= 256)
                    throw new InvalidDataException("At most 256 terrain types are supported.");
                var texture = value.TryGetProperty("texture", out var t) ? Asset(root, t.GetString()!) : previous.Texture;
                if (value.TryGetProperty("texture", out _) && !File.Exists(texture))
                    throw new InvalidDataException($"Terrain texture not found: {texture}");
                Definitions[entry.Name] = previous with
                {
                    Color = color, Texture = texture,
                    TextureRelative = value.TryGetProperty("texture", out var relative) ? relative.GetString()! : previous.TextureRelative,
                    Name = value.TryGetProperty("name", out var n) ? n.GetString()! : previous.Name,
                    MovementSpeed = Number(value, "movement_speed", previous.MovementSpeed, .05f, 5),
                    Attack = Number(value, "attack", previous.Attack, .05f, 5),
                    Defense = Number(value, "defense", previous.Defense, .05f, 5),
                    CombatWidth = Number(value, "combat_width", previous.CombatWidth, .1f, 4),
                    Supply = Number(value, "supply", previous.Supply, .05f, 3)
                };
            }
        }
        catch (Exception e) { errors.Add($"{path}: {e.Message}"); }

        if (File.Exists(LocalPath(root, "map_data/terrain.png"))) TerrainPath = LocalPath(root, "map_data/terrain.png");
        if (File.Exists(LocalPath(root, "map_data/heightmap.png"))) HeightPath = LocalPath(root, "map_data/heightmap.png");
        if (File.Exists(LocalPath(root, "map_data/relief_color.png"))) ReliefColorPath = LocalPath(root, "map_data/relief_color.png");
        if (File.Exists(LocalPath(root, "map_data/bathymetry.png"))) BathymetryPath = LocalPath(root, "map_data/bathymetry.png");
        // A package that changes the land's shape or cover and brings no baked ground gets the ground
        // drawn from its own tiles and heights, not from this Earth's photographs.
        var ownGround = GroundFile(name => LocalPath(root, "map_data/ground/" + name), "ground_color");
        var ownLight = GroundFile(name => LocalPath(root, "map_data/ground/" + name), "ground_light");
        var ownPhone = LocalPath(root, "map_data/ground/" + GroundPhoneFile);
        if (!File.Exists(ownPhone)) ownPhone = "";
        if (File.Exists(LocalPath(root, "map_data/heightmap.png")) || File.Exists(LocalPath(root, "map_data/terrain.png")))
            GroundColorPath = GroundLightPath = GroundPhonePath = "";
        if (ownGround.Length > 0) GroundColorPath = ownGround;
        if (ownLight.Length > 0) GroundLightPath = ownLight;
        // A phone's copy is made from a pair and goes with it: a package that brings either picture
        // brings its own copy or leaves a phone on the old ground.
        if (ownGround.Length > 0 || ownLight.Length > 0 || ownPhone.Length > 0) GroundPhonePath = ownPhone;
        foreach (var settingsPath in Files(root, "map_data").Where(path =>
                     Path.GetFileNameWithoutExtension(path).Equals("terrain_settings", StringComparison.OrdinalIgnoreCase)))
        try
        {
            using var json = StructuredData.ReadDocument(settingsPath);
            var s = json.RootElement;
            TerrainPath = MapAsset(s, "terrain", root, TerrainPath);
            HeightPath = MapAsset(s, "heightmap", root, HeightPath);
            ReliefColorPath = MapAsset(s, "relief_color", root, ReliefColorPath);
            BathymetryPath = MapAsset(s, "bathymetry", root, BathymetryPath);
            TileResolution = (int)Number(s, "tile_resolution", TileResolution, 64, 2048);
            DetailStrength = Number(s, "detail_strength", DetailStrength, 0, 1);
            ReliefShading = Number(s, "relief_shading", ReliefShading, 0, 2);
            TerrainBlendTexels = Number(s, "terrain_blend_texels", TerrainBlendTexels, 0.2f, 8);
            if (s.TryGetProperty("seamless_tiles", out var seamless) &&
                seamless.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False)
                SeamlessTiles = seamless.GetBoolean();
            PoliticalOpacity = Number(s, "political_opacity", PoliticalOpacity, 0, 1);
            TileRepeat = Number(s, "tile_repeat", TileRepeat, 1, 1000);
            ReliefStrength = Number(s, "relief_strength", ReliefStrength, 0, 8);
            ReliefColorOpacity = Number(s, "relief_color_opacity", ReliefColorOpacity, 0, 1);
        }
        catch (Exception e) { errors.Add($"{settingsPath}: {e.Message}"); }
        foreach (var path in GameDataLoader.TopLevelDataFiles(LocalPath(root, "history/provinces/terrain"), "history/provinces/terrain", errors))
        try
        {
            using var json = JsonDocument.Parse(StructuredData.ReadJson(path), GameDataLoader.ForgivingJson);
            foreach (var entry in json.RootElement.EnumerateObject())
            {
                var id = int.Parse(entry.Name, CultureInfo.InvariantCulture);
                var terrain = entry.Value.GetString()!;
                if (id <= 0 || !Definitions.ContainsKey(terrain)) throw new InvalidDataException($"Invalid terrain override {id}: {terrain}");
                Overrides[id] = terrain;
            }
        }
        catch (Exception e) { errors.Add($"{path}: {e.Message}"); }
    }

    /// <summary>The ground picture, decoded, or null where there is none - for reading it beside the provinces' own.</summary>
    public static RgbDataMap LoadTerrainMap() => string.IsNullOrEmpty(TerrainPath) ? null : DataMapPng.LoadRgb(TerrainPath);

    public static TerrainDefinition[] Bind(ProvinceTopology topology) => Bind(topology, null);

    /// <summary>The terrain of every province, from the ground picture - decoded here unless it already was.</summary>
    public static TerrainDefinition[] Bind(ProvinceTopology topology, RgbDataMap decoded)
    {
        var types = All;
        var result = Enumerable.Repeat(Get("plains"), topology.ProvinceCount + 1).ToArray();
        if (string.IsNullOrEmpty(TerrainPath)) return result; // tiny synthetic topology tests
        var map = decoded ?? DataMapPng.LoadRgb(TerrainPath);
        if (map.Width != topology.Width || map.Height != topology.Height)
            throw new InvalidDataException($"terrain.png must match provinces.png ({topology.Width}x{topology.Height}).");
        var slots = types.Select((t, index) => (t.Color, index)).ToDictionary(t => t.Color, t => t.index);
        var counts = new int[(topology.ProvinceCount + 1) * types.Count];
        var surface = new byte[topology.CellToProvince.Length];
        // Ground comes in runs of one colour: the colour just looked up is the likeliest next.
        var lastColor = -1;
        var lastSlot = 0;
        for (var cell = 0; cell < topology.CellToProvince.Length; cell++)
        {
            var province = topology.CellToProvince[cell];
            if (province == 0 || topology.IsWater(province)) continue;
            var p = cell * 3;
            var color = map.Pixels[p] << 16 | map.Pixels[p + 1] << 8 | map.Pixels[p + 2];
            int slot;
            if (color == lastColor) slot = lastSlot;
            else if (!slots.TryGetValue(color, out slot))
                throw new InvalidDataException($"Unknown terrain color #{color:X6} at {cell % map.Width},{cell / map.Width}, province {province}.");
            else (lastColor, lastSlot) = (color, slot);
            counts[province * types.Count + slot]++;
            surface[cell] = (byte)slot;
        }
        for (var province = 1; province <= topology.ProvinceCount; province++)
        {
            var best = 0;
            for (var slot = 1; slot < types.Count; slot++)
                if (counts[province * types.Count + slot] > counts[province * types.Count + best]) best = slot;
            if (!topology.IsWater(province)) result[province] = types[best];
        }
        foreach (var (province, terrain) in Overrides)
        {
            if (province >= result.Length) throw new InvalidDataException($"Terrain override references missing province {province}.");
            result[province] = Get(terrain);
        }
        if (Overrides.Count > 0)
            for (var cell = 0; cell < surface.Length; cell++)
                if (Overrides.ContainsKey(topology.CellToProvince[cell]))
                    surface[cell] = (byte)slots[result[topology.CellToProvince[cell]].Color];
        topology.TerrainSurfaceSlots = surface;
        return result;
    }

    // Extended Windows paths (\\?\) do not normalize forward slashes for us.
    private static string LocalPath(string root, string relative) => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
    private static IEnumerable<string> Files(string root, string folder) => StructuredData.Files(LocalPath(root, folder));
    private static string Asset(string root, string path)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(LocalPath(root, path));
        if (!full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Terrain asset paths must stay inside their package.");
        return full;
    }
    private static string MapAsset(JsonElement s, string key, string root, string fallback)
    {
        if (!s.TryGetProperty(key, out var p)) return fallback;
        var path = Asset(root, p.GetString()!);
        if (!File.Exists(path)) throw new InvalidDataException($"Missing {key}: {path}");
        return path;
    }
    private static float Number(JsonElement e, string name, float fallback, float min, float max)
    {
        if (!e.TryGetProperty(name, out var p)) return fallback;
        var value = p.GetSingle();
        if (!float.IsFinite(value) || value < min || value > max)
            throw new InvalidDataException($"{name} must be between {min} and {max}.");
        return value;
    }
}
