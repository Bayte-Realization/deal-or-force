using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using DealOrForce;
using DealOrForce.Simulation;

/// <summary>
/// The world's state drawn on its ground: the night and the lamps under it. That the lamps say what
/// the simulation says (wealth, towns, ruin), that the map shader and the game agree on where the
/// night is, and that a phone's map spends no texture unit and no work on it while it is off.
/// And the season: that the snow, the mud, the floods and the ice on the map are the calendar and
/// the latitude the simulation's own roads, crossings and lakes go by.
/// </summary>
public static class WorldGroundTests
{
    [TestSuite("--world-ground-only", Order = 2749, IncludeInDefaultRun = true,
        Description = "Night lights and seasons on the map's ground: wealth, ruin, the night's place, the simulation's own winter, the phone's twelve units")]
    public static void Run()
    {
        TheLampsSayWhatTheWorldIs();
        WarPutsThemOut();
        ACityStandsWhereTheTableSaysItDoes();
        RegionsAreSharedAsTheRegionCardSharesThem();
        TheNightStandsWhereTheShaderDrawsIt();
        TheShaderDrawsNothingUntilAsked();
        ThePackedMapSpendsNoUnit();
        ALampStaysInItsCell();
        ThePlayerCanSwitchItOff();
        TheSeasonIsTheSimulations();
        TheShaderDrawsTheSeasonTheGameHandsIt();
        TheMenuGlobeWearsTheMapsOwnLights();
    }

    /// <summary>
    /// The opening world's night as the map's table has it, without the engine: a picture to look at
    /// (<c>DOF_WORLD_GROUND_PICTURE</c> names the PNG; none is written without it) and what the real
    /// world must show. Not in the default run: it builds the whole province map.
    /// </summary>
    [TestSuite("--world-ground-picture", Order = 2750, IncludeInDefaultRun = false,
        Description = "The opening world's night lights as a picture, and that Europe outshines the Sahara")]
    public static void Picture()
    {
        var campaign = Campaign.CreateBootstrap(20261130);
        MapRasterCatalog.ResetCatalog();
        Check(MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
            WorldMapSource.Width, WorldMapSource.Height, out var map, out var mapError), "the world map loads: " + mapError);
        campaign.AttachProvinceTopology(map);
        var anchors = CityCatalog.All.Select(city => CityCatalog.AnchorOnLand(map, city.Latitude, city.Longitude)).ToArray();
        int[] cities = anchors.Select(anchor => anchor.ProvinceId).ToArray();
        float[] latitudes = anchors.Select(anchor => anchor.Latitude).ToArray(), longitudes = anchors.Select(anchor => anchor.Longitude).ToArray();
        var regions = WorldGround.Regions(campaign.States, campaign.Nations, campaign.ElapsedDays);
        var tables = Tables();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var reach = WorldGround.Reach.Of(map.CellToProvince, map.Width, map.Height, map.ProvinceToState.Length, cities, latitudes, longitudes,
            province => { var centre = map.CenterOf(province); return (centre.Latitude, centre.Longitude); });
        var planned = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        var leftOut = WorldGround.Lights(reach, map.ProvinceToState, regions, tables);
        var took = clock.Elapsed.TotalMilliseconds;

        int Province(float latitude, float longitude)
        {
            var x = Math.Clamp((int)((longitude + 180f) / 360f * map.Width), 0, map.Width - 1);
            var y = Math.Clamp((int)((90f - latitude) / 180f * map.Height), 0, map.Height - 1);
            return map.CellToProvince[y * map.Width + x];
        }
        int Fields(float latitude, float longitude) => tables[0][Province(latitude, longitude) * 4];
        // The cities' glow at a point, as the shader adds it up when a pixel is so many kilometres wide.
        (float Glow, float Lamps) Glow(int province, float latitude, float longitude, float pixelKilometres)
        {
            float glow = 0f, lamps = 0f;
            foreach (var (x, y, bright) in Named(tables, province))
            {
                var (g, l) = WorldGround.CityLight(WorldGround.KilometresTo(latitude, longitude, x, y), bright / 255f, pixelKilometres);
                glow += g;
                lamps += l;
            }
            return (WorldGround.Together(glow), MathF.Min(lamps, 1f));
        }
        int City(float latitude, float longitude) => (int)Math.Round(255f * Glow(Province(latitude, longitude), latitude, longitude, 0.5f).Glow);
        var histogram = new int[6];
        var named = new int[WorldGround.Cities + 1];
        int land = 0, lit = 0;
        for (var p = 1; p <= map.ProvinceCount; p++)
        {
            if (map.ProvinceToState[p] == 0) continue;
            land++;
            var count = Named(tables, p).Count;
            named[count]++;
            if (tables[0][p * 4] > 0 || count > 0) lit++;
            histogram[tables[0][p * 4] == 0 ? 0 : 1 + Math.Min(4, tables[0][p * 4] / 52)]++;
        }
        Console.WriteLine(FormattableString.Invariant(
            $"WORLD_GROUND_TABLE provinces={land} lit={lit} cities={cities.Count(p => p > 0)} fields={string.Join("/", histogram)} cities_named={string.Join("/", named)} reach_ms={planned:0.0} lights={reach.Count} left_out={leftOut} build_ms={took:0.00}"));
        foreach (var (name, latitude, longitude) in new[]
                 {
                     ("Paris", 48.86f, 2.35f), ("Champagne", 48.9f, 4.6f), ("Moscow", 55.75f, 37.62f), ("Tver countryside", 57.4f, 34.2f), ("Tokyo", 35.68f, 139.76f),
                     ("New York", 40.71f, -74.0f), ("Dusseldorf", 51.22f, 6.78f), ("Delhi", 28.61f, 77.21f), ("Bihar", 25.6f, 85.9f), ("Sahara", 23.5f, 12.0f),
                     ("Siberia", 64f, 105f), ("Amazon", -4.5f, -64f), ("Outback", -25f, 130f), ("Donetsk", 48.0f, 37.8f), ("Kyiv", 50.45f, 30.52f)
                 })
            Console.WriteLine($"WORLD_GROUND_PLACE {name}: glow {City(latitude, longitude)}, fields {Fields(latitude, longitude)}, cities named {Named(tables, Province(latitude, longitude)).Count}");
        Check(City(48.86f, 2.35f) > 130 && City(35.68f, 139.76f) > 130 && City(40.71f, -74.0f) > 130, "Paris, Tokyo and New York are among the brightest places on Earth");
        Check(Fields(23.5f, 12.0f) < 12 && Fields(64f, 105f) < 20 && Fields(-25f, 130f) < 20 && City(23.5f, 12.0f) < 12, "the Sahara, Siberia and the Australian desert are all but dark");
        Check(City(48.86f, 2.35f) > Fields(48.9f, 4.6f) * 2 && City(55.75f, 37.62f) > Fields(57.4f, 34.2f) * 2 && Fields(48.86f, 2.35f) < 90,
            "a capital outshines the countryside, its own fields too");
        Check(City(51.22f, 6.78f) > 100, $"a city that is not the first of its province glows where it stands all the same (Dusseldorf, beside Cologne: {City(51.22f, 6.78f)})");
        Check(lit > land / 2, $"more than half of the world's provinces have a light of some kind ({lit:N0} of {land:N0})");
        Check(took < 40 && planned < 2000, $"which lights reach which province takes {planned:0} ms, once for a map; the whole world's tables then take {took:0.0} ms a time");

        // The seam a table by province could leave: across every border between two provinces, the
        // cities' glow a few kilometres either side of it must be all but the same.
        double worstStep = 0;
        (int Here, int There, float Latitude, float Longitude) worst = default;
        int borders = 0, steps = 0;
        var random = new Random(7);
        for (var tries = 0; tries < 400_000 && borders < 20_000; tries++)
        {
            int x = random.Next(map.Width - 1), y = random.Next(map.Height / 6, map.Height * 5 / 6);
            int here = map.CellToProvince[y * map.Width + x], there = map.CellToProvince[y * map.Width + x + 1];
            if (here == there || here == 0 || there == 0 || map.ProvinceToState[here] == 0 || map.ProvinceToState[there] == 0) continue;
            borders++;
            float latitude = 90f - (y + 0.5f) * 180f / map.Height, longitude = -180f + (x + 1f) * 360f / map.Width;
            var step = Math.Abs(Glow(here, latitude, longitude, 0.5f).Glow - Glow(there, latitude, longitude, 0.5f).Glow);
            if (step > worstStep) worst = (here, there, latitude, longitude);
            worstStep = Math.Max(worstStep, step);
            if (step > 0.03) steps++;
        }
        // The worst of them, spelt out: which cities each side names and how far off they stand.
        foreach (var side in new[] { worst.Here, worst.There })
            Console.WriteLine(FormattableString.Invariant($"WORLD_GROUND_SEAM province {side} (region {map.ProvinceToState[side]}) at {worst.Latitude:0.00},{worst.Longitude:0.00} glow {Glow(side, worst.Latitude, worst.Longitude, 0.5f).Glow:0.000}: ") +
                string.Join("; ", Named(tables, side).Select(city => FormattableString.Invariant($"{city.Bright} at {WorldGround.KilometresTo(worst.Latitude, worst.Longitude, city.X, city.Y):0} km [{city.X},{city.Y}]"))));
        Console.WriteLine(FormattableString.Invariant($"WORLD_GROUND_SEAMS borders={borders} over_3_percent={steps} worst={worstStep:0.000}"));
        Check(borders > 5_000 && steps <= borders / 200 && worstStep < 0.12,
            $"a city's glow crosses a province's edge without a seam: of {borders:N0} borders tried {steps} step by more than 3% of full brightness, the worst by {worstStep:P1}");

        var path = Environment.GetEnvironmentVariable("DOF_WORLD_GROUND_PICTURE");
        var lights = Environment.GetEnvironmentVariable("DOF_WORLD_GROUND_LIGHTS");
        // The menu globe's lights (2048 by 1024, MenuGlobe.ShippedLights) are this world's, drawn here.
        var menu = MenuPicture(tables, map);
        var shippedPath = Path.Combine(FindRepoRoot(), "game", "gfx", "interface", "brand", MenuLights);
        if (!string.IsNullOrEmpty(lights))
        {
            WritePng(lights, 2048, 1024, menu, grey: true);
            Console.WriteLine($"PASS world ground: the menu globe's lights are written to {lights} (2048 by 1024, grey)");
        }
        if (File.Exists(shippedPath))
        {
            var shipped = ReadGreyPng(shippedPath, out _, out _);
            var differ = shipped is null || shipped.Length != menu.Length ? -1 : Enumerable.Range(0, menu.Length).Count(i => shipped[i] != menu[i]);
            Check(differ == 0, differ == 0 ? "the shipped menu globe's lights are the campaign map's own for the first day's world, cell for cell"
                : $"the shipped menu globe's lights are not what the map draws for the first day's world ({differ} cells differ): bake them again with DOF_WORLD_GROUND_LIGHTS");
        }
        if (string.IsNullOrEmpty(path)) { Console.WriteLine("SKIP world ground: no DOF_WORLD_GROUND_PICTURE, no coloured picture written"); return; }
        // The far view's own arithmetic, a pixel to a cell of the picture: the fields' wash and the
        // cities' glow. The coloured picture is to look at; the grey one is the menu globe's lights
        // (MenuGlobe.ShippedLights), which the menu's shader colours as the map's does.
        int width = map.Width, height = map.Height;
        float pixel = 360f / width * 111.19f;
        var pixels = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            var latitude = 90f - (y + 0.5f) * 180f / height;
            for (var x = 0; x < width; x++)
            {
                var longitude = -180f + (x + 0.5f) * 360f / width;
                var province = Province(latitude, longitude);
                var isLand = province > 0 && map.ProvinceToState[province] > 0;
                var fields = tables[0][province * 4] / 255f;
                var (seen, lamps) = isLand ? Glow(province, latitude, longitude, pixel) : (0f, 0f);
                var burn = MathF.Min(1f, fields * fields * 0.25f + seen);
                // The shader's colours: sodium orange in the halo, pale gold in the middle, at 0.7.
                var warm = Math.Clamp((MathF.Max(seen, MathF.Max(fields, lamps) * 0.5f) - 0.08f) / 0.62f, 0f, 1f);
                warm = warm * warm * (3f - 2f * warm);
                float glow = burn * 0.7f;
                float r = (isLand ? 0.020f : 0.004f) + glow, g = (isLand ? 0.024f : 0.010f) + glow * (0.58f + 0.28f * warm), b = (isLand ? 0.034f : 0.022f) + glow * (0.24f + 0.38f * warm);
                static byte Encode(float linear) => (byte)Math.Round(255.0 * Math.Pow(Math.Clamp(linear, 0f, 1f), 1 / 2.2));
                var cell = y * width + x;
                pixels[cell * 3] = Encode(r); pixels[cell * 3 + 1] = Encode(g); pixels[cell * 3 + 2] = Encode(b);
            }
        }
        WritePng(path, width, height, pixels);
        Console.WriteLine($"PASS world ground: the night is written to {path} ({width} by {height})");
    }

    /// <summary>
    /// The lights of a world as the map shows them from far away, a pixel to a cell of a picture
    /// 2048 by 1024: the fields' wash and the cities' glow, 0 to 255. The menu globe's own picture.
    /// </summary>
    private static byte[] MenuPicture(byte[][] tables, ProvinceTopology map)
    {
        const int width = 2048, height = 1024;
        const float pixel = 360f / width * 111.19f;
        var grey = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            var latitude = 90f - (y + 0.5f) * 180f / height;
            var row = Math.Clamp((int)((90f - latitude) / 180f * map.Height), 0, map.Height - 1) * map.Width;
            for (var x = 0; x < width; x++)
            {
                var longitude = -180f + (x + 0.5f) * 360f / width;
                var province = map.CellToProvince[row + Math.Clamp((int)((longitude + 180f) / 360f * map.Width), 0, map.Width - 1)];
                if (province == 0 || map.ProvinceToState[province] == 0) continue;
                var fields = tables[0][province * 4] / 255f;
                var glow = 0f;
                foreach (var (placeX, placeY, bright) in Named(tables, province))
                    glow += WorldGround.CityLight(WorldGround.KilometresTo(latitude, longitude, placeX, placeY), bright / 255f, pixel).Glow;
                grey[y * width + x] = (byte)Math.Round(255.0 * MathF.Min(1f, fields * fields * 0.25f + WorldGround.Together(glow)));
            }
        }
        return grey;
    }

    private const string MenuLights = "menu_globe_lights.png";

    private static void TheMenuGlobeWearsTheMapsOwnLights()
    {
        string map = Source("game", "shaders", "globe_map.gdshader"), menu = Source("game", "gfx", "interface", "shaders", "menu_globe.gdshader");
        // One colour ramp, one strength, one dusk: read out of the map's shader and looked for in the menu's.
        var ramp = Regex.Match(map, @"world_glow = (mix\(vec3\([\d., ]+\), vec3\([\d., ]+\), smoothstep\(([\d.]+), ([\d.]+), )max\(glow, lit \* 0\.5\)\)\) \*\s+burn \* lamps_on \* political\.a \* ([\d.]+);");
        var dusk = Regex.Match(map, @"float lamps_on = max\(night_all, 1\.0 - (smoothstep\(-?[\d.]+, [\d.]+, )sun_up\)\)");
        Check(ramp.Success && dusk.Success, "the map's lamp colours and its dusk are where the test can read them");
        Check(menu.Contains(ramp.Groups[1].Value + "lamps)) * lamps * lamps_on * " + ramp.Groups[4].Value + " * lamp_colour;", StringComparison.Ordinal) &&
              menu.Contains("float lamps_on = 1.0 - " + dusk.Groups[1].Value + "lit);", StringComparison.Ordinal),
            $"the menu's globe colours its lights and brings them on through the dusk exactly as the campaign's map does ({ramp.Groups[1].Value}...) at {ramp.Groups[4].Value})");
        Check(Regex.IsMatch(menu, @"uniform vec3 lamp_colour : source_color = vec3\(1\.0, 1\.0, 1\.0\);") &&
              Source("Scripts", "MenuGlobe.cs").Contains("var lampTone = new Color(1f, 1f, 1f);", StringComparison.Ordinal),
            "and lays no tint of its own over them");
        var script = Source("Tools", "bake-menu-globe.py");
        Check(script.Contains("return Image.open(path).convert(\"L\")", StringComparison.Ordinal) && !script.Contains("GaussianBlur(0.6)", StringComparison.Ordinal) &&
              script.Contains("--world-ground-picture", StringComparison.Ordinal),
            "the menu's bake script reads the lights the map's own code drew, and scatters no points of its own");

        var shipped = Path.Combine(FindRepoRoot(), "game", "gfx", "interface", "brand", MenuLights);
        if (!File.Exists(shipped)) { Console.WriteLine("SKIP world ground: no menu_globe_lights.png in this checkout"); return; }
        var lights = ReadGreyPng(shipped, out var width, out var height);
        Check(width == 2048 && height == 1024 && lights is not null, "the shipped picture of the menu globe's lights is 2048 by 1024, grey, as this tool writes it");
        int lit = 0, faint = 0, full = 0;
        var levels = new bool[256];
        foreach (var value in lights)
        {
            levels[value] = true;
            if (value == 0) continue;
            lit++;
            if (value < 64) faint++;
            if (value > 200) full++;
        }
        var distinct = levels.Count(level => level);
        Check(lit > lights.Length / 200 && lit < lights.Length / 4 && distinct > 120 && faint > lit * 0.6 && lights.Max() >= 150 && full < lit / 50,
            $"it is soft glows of every size, not a scatter of equal points: {distinct} levels of brightness, {100.0 * faint / lit:0}% of the lit ground a faint halo, the brightest cell {lights.Max()}");
    }

    /// <summary>A grey PNG as <see cref="WritePng"/> writes one (eight bits, no filter); null if it is any other kind.</summary>
    private static byte[] ReadGreyPng(string path, out int width, out int height)
    {
        width = height = 0;
        var file = File.ReadAllBytes(path);
        if (file.Length < 33 || file[1] != 'P' || file[2] != 'N' || file[3] != 'G') return null;
        using var packed = new MemoryStream();
        var colour = -1;
        for (var at = 8; at + 12 <= file.Length;)
        {
            var length = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
            var kind = System.Text.Encoding.ASCII.GetString(file, at + 4, 4);
            if (kind == "IHDR")
            {
                width = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at + 8));
                height = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at + 12));
                if (file[at + 16] != 8) return null;
                colour = file[at + 17];
            }
            else if (kind == "IDAT") packed.Write(file, at + 8, length);
            at += 12 + length;
        }
        if (colour != 0 || width <= 0 || height <= 0) return null;
        packed.Position = 0;
        using var zlib = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionMode.Decompress);
        var rows = new byte[(width + 1) * height];
        zlib.ReadExactly(rows);
        var pixels = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            if (rows[y * (width + 1)] != 0) return null;
            Buffer.BlockCopy(rows, y * (width + 1) + 1, pixels, y * width, width);
        }
        return pixels;
    }

    private static void WritePng(string path, int width, int height, byte[] rgb, bool grey = false)
    {
        static uint Crc(ReadOnlySpan<byte> bytes, uint crc = 0xFFFFFFFF)
        {
            foreach (var value in bytes)
            {
                crc ^= value;
                for (var bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
            }
            return crc;
        }
        static void Chunk(Stream to, string kind, byte[] data)
        {
            Span<byte> head = stackalloc byte[8];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(head, (uint)data.Length);
            System.Text.Encoding.ASCII.GetBytes(kind, head[4..]);
            to.Write(head);
            to.Write(data);
            Span<byte> tail = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(tail, ~Crc(data, Crc(head[4..])));
            to.Write(tail);
        }
        using var packed = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            for (var y = 0; y < height; y++)
            {
                zlib.WriteByte(0);
                zlib.Write(rgb, y * width * (grey ? 1 : 3), width * (grey ? 1 : 3));
            }
        var header = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)height);
        header[8] = 8; header[9] = (byte)(grey ? 0 : 2);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var file = File.Create(path);
        file.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        Chunk(file, "IHDR", header);
        Chunk(file, "IDAT", packed.ToArray());
        Chunk(file, "IEND", Array.Empty<byte>());
    }

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new Exception("FAIL world ground: " + what);
        Console.WriteLine("PASS world ground: " + what);
    }

    private static string Source(params string[] path) =>
        File.ReadAllText(Path.Combine(new[] { FindRepoRoot() }.Concat(path).ToArray())).Replace("\r\n", "\n");

    private static byte[][] Tables(byte fill = 0)
    {
        var tables = new byte[WorldGround.Cities][];
        for (var k = 0; k < tables.Length; k++)
        {
            tables[k] = new byte[WorldGround.Side * WorldGround.Side * 4];
            if (fill != 0) Array.Fill(tables[k], fill);
        }
        return tables;
    }

    /// <summary>The cities a province's rows name, in their order: where each stands and how bright it is.</summary>
    private static List<(byte X, byte Y, byte Bright)> Named(byte[][] tables, int province)
    {
        var named = new List<(byte, byte, byte)>();
        if (tables[0][province * 4 + 3] == 0) return named;
        named.Add((tables[0][province * 4 + 1], tables[0][province * 4 + 2], tables[0][province * 4 + 3]));
        for (var k = 1; k < WorldGround.Cities && tables[k][province * 4 + 2] > 0; k++)
            named.Add((tables[k][province * 4], tables[k][province * 4 + 1], tables[k][province * 4 + 2]));
        return named;
    }

    /// <summary>How bright the rows of a province say the city at a place is, or 0 if they do not name it.</summary>
    private static int Bright(byte[][] tables, int province, float latitude, float longitude)
    {
        var place = WorldGround.Place(latitude, longitude);
        foreach (var (x, y, bright) in Named(tables, province)) if ((x, y) == place) return bright;
        return 0;
    }

    // The made-up world's raster: a quarter of a degree to a cell, a province to a cell, in one row.
    private const int RasterWidth = 1440, RasterHeight = 720, RasterRow = 320;
    private const float Row = 9.875f, Apart = 0.25f;

    /// <summary>How far east of their province's middle the cities of the made-up agglomeration stand, in the catalogue's order: one more than a province's rows can name.</summary>
    private static readonly float[] Agglomeration = Enumerable.Range(0, WorldGround.Cities + 1).Select(i => (i + 1) / 2 * 0.012f * (i % 2 == 1 ? 1 : -1)).ToArray();

    /// <summary>The middle of a province of the made-up world: a row along a parallel, a quarter of a degree apart (27 km).</summary>
    private static (float Latitude, float Longitude) Centre(int province) => (Row, province * Apart + Apart / 2);

    private static ushort[] Raster(int provinces)
    {
        var cells = new ushort[RasterWidth * RasterHeight];
        for (var p = 1; p <= provinces; p++) cells[RasterRow * RasterWidth + RasterWidth / 2 + p] = (ushort)p;
        return cells;
    }

    /// <summary>
    /// Sixty provinces in a row, six regions of ten: 1 rich with a city (and a lesser one beside
    /// it), 2 rich with none on the map, 3 poor with a city, 4 as 1 but fought over, 5 empty desert,
    /// 6 rich with an agglomeration in one province. Province 0 and 61 are sea.
    /// </summary>
    private static (ushort[] ToState, int[] Cities, float[] Latitudes, float[] Longitudes, WorldGround.Region[] Regions) World(float damage = 0.5f, float scale = 1f)
    {
        var toState = new ushort[62];
        for (var p = 1; p <= 60; p++) toState[p] = (ushort)((p - 1) / 10 + 1);
        var regions = new WorldGround.Region[7];
        regions[1] = new WorldGround.Region { Wealth = 900f * scale, Urban = 0.8f, Lit = 1f };
        regions[2] = new WorldGround.Region { Wealth = 900f * scale, Urban = 0.8f, Lit = 1f };
        regions[3] = new WorldGround.Region { Wealth = 30f * scale, Urban = 0.3f, Lit = 1f };
        regions[4] = new WorldGround.Region { Wealth = 900f * scale, Urban = 0.8f, Lit = (1f - damage) * (1f - damage) };
        regions[5] = new WorldGround.Region { Wealth = 0f, Urban = 0.02f, Lit = 1f };
        regions[6] = new WorldGround.Region { Wealth = 900f * scale, Urban = 0.8f, Lit = 1f };
        // In the catalogue's order. Province 53 is an agglomeration, a kilometre or two apart; a city
        // off the map and one in the sea are nobody's; the last is the lesser city of province 5.
        var cities = new[] { 5, 25, 35 }.Concat(Agglomeration.Select(_ => 53)).Concat(new[] { 0, 61, 5 }).ToArray();
        var longitudes = cities.Select(p => Centre(p).Longitude).ToArray();
        for (var i = 0; i < Agglomeration.Length; i++) longitudes[3 + i] += Agglomeration[i];
        longitudes[^1] += 0.05f;
        return (toState, cities, cities.Select(_ => Row).ToArray(), longitudes, regions);
    }

    private static byte[][] Lit(float damage = 0.5f, float scale = 1f, bool centres = true)
    {
        var (toState, cities, latitudes, longitudes, regions) = World(damage, scale);
        var tables = Tables(fill: 77);
        var reach = WorldGround.Reach.Of(Raster(60), RasterWidth, RasterHeight, toState.Length, cities, latitudes, longitudes, centres ? Centre : null);
        WorldGround.Lights(reach, toState, regions, tables);
        return tables;
    }

    private static int OwnCity(byte[][] tables, int province) => Bright(tables, province, Row, Centre(province).Longitude);

    private static void TheLampsSayWhatTheWorldIs()
    {
        var tables = Lit();
        int Fields(int province) => tables[0][province * 4];
        Check(OwnCity(tables, 5) > Fields(5) * 2 && Fields(5) > 0 && Enumerable.Range(1, 10).All(p => Fields(p) == Fields(5)),
            $"a region's city burns brighter than its fields, which are lit alike in every province ({OwnCity(tables, 5)} against {Fields(5)})");
        var five = Named(tables, 5);
        Check(five.Count == 2 && (five[0].X, five[0].Y) == WorldGround.Place(Row, Centre(5).Longitude) && (five[1].X, five[1].Y) == WorldGround.Place(Row, Centre(5).Longitude + 0.05f) &&
              five[0].Bright > five[1].Bright && five[1].Bright > 0,
            $"a province names every city that stands in it, the brighter first ({five[0].Bright} and {five[1].Bright})");
        Check(new[] { 3, 4, 6, 7 }.All(p => Bright(tables, p, Row, Centre(5).Longitude) == OwnCity(tables, 5)) &&
              new[] { 2, 8 }.All(p => Named(tables, p).Count == 0),
            "the provinces round a city name it too, as bright and in the same place, so its glow does not stop at its province's edge; three provinces off nobody does");
        // The second region has no city on the map: its townspeople's light goes to the towns nobody named.
        static bool Unnamed(int p) => ((uint)p * 2654435761u >> 16) % WorldGround.UnnamedTownEvery == 0;
        var unnamed = Enumerable.Range(11, 10).Where(Unnamed).ToArray();
        Check(unnamed.SequenceEqual(new[] { 18 }) && OwnCity(tables, 18) > Fields(18) * 2 &&
              Bright(tables, 17, Row, Centre(18).Longitude) == OwnCity(tables, 18) &&
              Enumerable.Range(11, 5).All(p => Named(tables, p).Count == 0 && Fields(p) == Fields(1)),
            $"a region with no city on the map has towns nobody named, always the same ones, at the middle of their provinces ({OwnCity(tables, 18)})");
        Check(Enumerable.Range(1, 60_000).Count(Unnamed) is > 9_000 and < 11_000, "about one province in six of such a region is a town");
        var plain = Lit(centres: false);
        Check(Enumerable.Range(11, 10).All(p => Named(plain, p).Count == 0 && plain[0][p * 4] > Fields(1)) && OwnCity(plain, 5) == OwnCity(tables, 5) &&
              Bright(plain, 4, Row, Centre(5).Longitude) == OwnCity(tables, 5),
            "where nobody can say where a province's middle is no town is made up, and the region's townspeople are lit with its fields; the cities shine as they did");
        Check(OwnCity(tables, 25) < OwnCity(tables, 5) && OwnCity(tables, 25) > 0 && Fields(21) < Fields(1) && Fields(21) > 0,
            $"a poor region is dimmer in town and out of it ({OwnCity(tables, 25)} and {Fields(21)})");
        Check(Enumerable.Range(41, 10).All(p => Fields(p) == 0 && Named(tables, p).Count == 0), "a region that makes nothing is dark");
        Check(tables.All(table => new[] { 0, 61, 62, 40_000 }.All(p => table.AsSpan(p * 4, 4).SequenceEqual(new byte[4]))), "the sea and the rows no province has are dark in every table");
        // An agglomeration, one city more than the rows can name: the townspeople's light is shared
        // by their order, and the rows name the ones that light the province most.
        var shares = Agglomeration.Select(east => Bright(tables, 53, Row, Centre(53).Longitude + east)).ToArray();
        Check(shares.Take(WorldGround.Cities).Zip(shares.Skip(1)).Take(WorldGround.Cities - 1).All(pair => pair.First > pair.Second) && shares[^2] > 0 && shares[^1] == 0,
            $"a region's first city has the largest share of its light, the next half as much, the third a third ({string.Join(", ", shares)}); the rows name {WorldGround.Cities} cities and leave the faintest out");
        var middle = Named(tables, 53);
        Check(middle.Count == WorldGround.Cities && middle.Select(city => (city.X, city.Y)).Distinct().Count() == WorldGround.Cities &&
              (middle[0].X, middle[0].Y) == WorldGround.Place(Row, Centre(53).Longitude) && middle.Zip(middle.Skip(1)).All(pair => pair.First.Bright >= pair.Second.Bright) &&
              Named(tables, 52).Count == WorldGround.Cities && Named(tables, 54).Count == WorldGround.Cities && Bright(tables, 52, Row, Centre(53).Longitude) == shares[0],
            "an agglomeration's cities are named together, by the province they stand in and by its neighbours, so their glows run into one");
        var richer = Lit(scale: 1000f);
        Check(richer.Zip(tables).All(pair => pair.First.SequenceEqual(pair.Second)), "a world a thousand times richer in its own money looks the same: brightness is against the world's average province");
        Check(WorldGround.CountrysideKeeps > 0f && WorldGround.CountrysideKeeps < 1f &&
              Fields(1) > 0 && Fields(1) < OwnCity(tables, 5), "and a field burns less than a street does");
        bool refused = false, unplaced = false, fewer = false, unmapped = false;
        var (toState, cities, latitudes, longitudes, regions) = World();
        var reach = WorldGround.Reach.Of(Raster(60), RasterWidth, RasterHeight, toState.Length, cities, latitudes, longitudes, Centre);
        try { WorldGround.Lights(reach, toState, regions, Enumerable.Range(0, WorldGround.Cities).Select(_ => new byte[100]).ToArray()); } catch (ArgumentException) { refused = true; }
        try { WorldGround.Lights(reach, toState, regions, Tables()[..^1]); } catch (ArgumentException) { fewer = true; }
        try { WorldGround.Reach.Of(Raster(60), RasterWidth, RasterHeight, toState.Length, cities, latitudes[..3], longitudes, Centre); } catch (ArgumentException) { unplaced = true; }
        try { WorldGround.Reach.Of(new ushort[100], RasterWidth, RasterHeight, toState.Length, cities, latitudes, longitudes, Centre); } catch (ArgumentException) { unmapped = true; }
        Check(refused && fewer && unplaced && unmapped, "tables of another size or number are refused, and so are cities without a place and a raster that is not the map's");
        Check(reach.Count > cities.Count(p => p is > 0 and <= 60) && reach.Unnamed.Take(reach.Count).Count(town => town) == Enumerable.Range(1, 61).Count(Unnamed) &&
              reach.Provinces == toState.Length,
            "what reaches what is kept for the map: every city on it, and every province that would be a town nobody named");
    }

    private static void WarPutsThemOut()
    {
        byte[][] whole = Lit(damage: 0f), half = Lit(damage: 0.5f), gone = Lit(damage: 1f);
        Check(OwnCity(whole, 35) > OwnCity(whole, 5), "an untouched region's one city is brighter than its twin's first of two: it has all its townspeople's light");
        Check(whole[0][31 * 4] == whole[0][1 * 4], "and its fields are lit as its twin's are");
        Check(OwnCity(half, 35) > 0 && Math.Abs(OwnCity(half, 35) - OwnCity(whole, 35) * 0.25) <= 1.0 && Math.Abs(half[0][31 * 4] - whole[0][31 * 4] * 0.25) <= 1.0 &&
              Bright(half, 34, Row, Centre(35).Longitude) == OwnCity(half, 35),
            $"a region half wrecked keeps a quarter of its light, city and fields, wherever the city is named ({OwnCity(whole, 35)} -> {OwnCity(half, 35)})");
        Check(Enumerable.Range(31, 10).All(p => gone[0][p * 4] == 0) && Enumerable.Range(33, 5).All(p => Bright(gone, p, Row, Centre(35).Longitude) == 0),
            "a region wholly wrecked is dark, and its city lights nobody");
        Check(OwnCity(half, 5) == OwnCity(whole, 5) && OwnCity(half, 25) == OwnCity(whole, 25) && half[0][1 * 4] == whole[0][1 * 4], "and its neighbours burn on");
        // A city beside a border: its light crosses it at its own brightness; the land it falls on keeps its own fields.
        byte[][] Border(float cityLit, float besideLit)
        {
            var tables = Tables();
            var toState = new ushort[] { 0, 1, 2 };
            var reach = WorldGround.Reach.Of(Raster(2), RasterWidth, RasterHeight, toState.Length, new[] { 1 }, new[] { Row }, new[] { Centre(1).Longitude }, Centre);
            WorldGround.Lights(reach, toState,
                new[] { default, new WorldGround.Region { Wealth = 500f, Urban = 0.9f, Lit = cityLit }, new WorldGround.Region { Wealth = 500f, Urban = 0.1f, Lit = besideLit } }, tables);
            return tables;
        }
        byte[][] peace = Border(1f, 1f), besideWrecked = Border(1f, 0.25f), cityWrecked = Border(0f, 1f);
        Check(OwnCity(peace, 1) > 60 && Bright(peace, 2, Row, Centre(1).Longitude) == OwnCity(peace, 1) &&
              Bright(besideWrecked, 2, Row, Centre(1).Longitude) == OwnCity(peace, 1) && Math.Abs(besideWrecked[0][2 * 4] - peace[0][2 * 4] * 0.25) <= 1.0 &&
              Named(cityWrecked, 1).Count == 0 && Bright(cityWrecked, 2, Row, Centre(1).Longitude) == 0 && cityWrecked[0][2 * 4] == peace[0][2 * 4],
            "a living city shines over a wrecked neighbour's border while that neighbour's own fields go dark; a wrecked city lights nobody, and its neighbour's fields burn on");
    }

    private static void ACityStandsWhereTheTableSaysItDoes()
    {
        var full = Source("game", "shaders", "globe_map.gdshader");
        Check(full.Contains("vec2 to_city = fract(uv * vec2(128.0, 64.0) - (place * 0.99609375 + 0.001953125) + 0.5) - 0.5;", StringComparison.Ordinal) &&
              full.Contains("float km = length(to_city * vec2(lat_cos, 1.0)) * 312.7;", StringComparison.Ordinal) &&
              WorldGround.PlaceTiles == 128 && WorldGround.TileKilometres == 312.7f && 255.0 / 256.0 == 0.99609375 && 0.5 / 256.0 == 0.001953125,
            "the shader reads a city's place as WorldGround writes it: 128 tiles round the world, the middle of a byte");
        Check(Math.Abs(360.0 / WorldGround.PlaceTiles * 111.19 - WorldGround.TileKilometres) < 0.1, "and a tile is as many kilometres as the shader takes it for");
        double worstHome = 0, worstEast = 0, worstNorth = 0;
        foreach (var latitude in new[] { -54.8f, -33.9f, -0.02f, 0.03f, 10f, 35.68f, 48.86f, 59.94f, 69.65f })
            foreach (var longitude in new[] { -179.97f, -122.42f, -74f, -2.8125f + 0.004f, -0.001f, 0.002f, 2.35f, 2.8125f - 0.003f, 37.62f, 139.76f, 179.96f })
            {
                var (x, y) = WorldGround.Place(latitude, longitude);
                double degree = 111.19 * Math.Cos(latitude * Math.PI / 180.0);
                worstHome = Math.Max(worstHome, WorldGround.KilometresTo(latitude, longitude, x, y));
                var east = longitude + (float)(20.0 / degree);
                worstEast = Math.Max(worstEast, Math.Abs(WorldGround.KilometresTo(latitude, east > 180f ? east - 360f : east, x, y) - 20.0));
                worstNorth = Math.Max(worstNorth, Math.Abs(WorldGround.KilometresTo(latitude + 0.27f, longitude, x, y) - 0.27 * 111.19));
            }
        Check(worstHome < 1.3 && worstEast < 1.8 && worstNorth < 1.8,
            $"a city is found where it stands to a kilometre or so, at any latitude, at a tile's edge and across the date line (off by {worstHome:0.0}, {worstEast:0.0} and {worstNorth:0.0} km)");
        Check(Math.Abs(WorldGround.Kilometres(50f, 10f, 50f, 11f) - 111.19 * Math.Cos(50 * Math.PI / 180)) < 0.1 && Math.Abs(WorldGround.Kilometres(0f, 179.9f, 0f, -179.9f) - 22.24) < 0.1,
            "and the table reckons distances as the shader does: flat, the parallel shortened, the date line no further than any other");

        // The glow itself: the shader's lines, and the same arithmetic here.
        Check(full.Contains("float core_km = 2.0 + 5.0 * bright;", StringComparison.Ordinal) && full.Contains("float halo_km = 7.0 + 26.0 * bright;", StringComparison.Ordinal) &&
              WorldGround.CoreKilometres(0f) == 2f && WorldGround.CoreKilometres(1f) == 7f && WorldGround.HaloKilometres(0f) == 7f && WorldGround.HaloKilometres(1f) == 33f,
            "a city's core is two to seven kilometres wide and its halo seven to thirty-three, by its brightness: a great city is a wider light, not only a brighter one");
        Check(full.Contains("float core_seen = max(core_km, pixel_km * 1.1);", StringComparison.Ordinal) && full.Contains("float halo_seen = max(halo_km, pixel_km * 3.4);", StringComparison.Ordinal) &&
              full.Contains("float glow = bright * (0.9 * far_core * exp(-square / (core_seen * core_seen)) * (core_km / core_seen) +\n        0.32 * halo_gain * exp(-square / (halo_seen * halo_seen)) * (halo_km / halo_seen));", StringComparison.Ordinal) &&
              full.Contains("float far_core = mix(1.0, bright, smoothstep(2.0, 12.0, pixel_km));", StringComparison.Ordinal) &&
              full.Contains("float halo_gain = mix(0.4, 1.0, smoothstep(0.6, 4.0, pixel_km));", StringComparison.Ordinal) &&
              full.Contains("return vec2(glow, bright * exp(-square / (halo_km * halo_km)));", StringComparison.Ordinal),
            "the shader's glow is the one WorldGround.CityLight works out");
        float atHome = WorldGround.CityLight(0f, 1f, 0.5f).Glow, small = WorldGround.CityLight(0f, 0.2f, 0.5f).Glow;
        Check(Math.Abs(atHome - (0.9f + 0.32f * 0.4f)) < 1e-4f && Math.Abs(small - 0.2f * (0.9f + 0.32f * 0.4f)) < 1e-4f &&
              Math.Abs(WorldGround.CityLight(0f, 1f, WorldGround.FarPixel).Glow - (0.9f + 0.32f)) < 1e-4f &&
              WorldGround.CityLight(15f, 1f, 0.5f).Glow < WorldGround.CityLight(15f, 1f, 2f).Glow && WorldGround.CityLight(15f, 1f, 2f).Glow < WorldGround.CityLight(15f, 1f, WorldGround.FarPixel).Glow,
            "at its middle a city glows by its brightness; close in its halo is drawn at two fifths, growing to the full with the distance of the view");
        Check(WorldGround.CityLight(20f, 1f, 0.5f).Glow > WorldGround.CityLight(20f, 0.2f, 0.5f).Glow * 20f && WorldGround.CityLight(20f, 0.2f, 0.5f).Glow > 0f,
            "twenty kilometres out a great city still glows and a small town all but does not: the spot's size goes by the city");
        var falling = Enumerable.Range(0, 60).Select(km => WorldGround.CityLight(km, 0.7f, 0.5f).Glow).ToArray();
        Check(falling.Zip(falling.Skip(1)).All(pair => pair.First > pair.Second) && falling[^1] < 0.01f && falling[10] / falling[9] > 0.8f,
            "the glow falls away smoothly from the middle, with no edge to it, and is gone before sixty kilometres");
        var (fromAfar, _) = WorldGround.CityLight(0f, 0.2f, 12f);
        Check(fromAfar < small * 0.5f && fromAfar > 0.02f && WorldGround.CityLight(12f, 0.2f, 12f).Glow > fromAfar * 0.3f,
            "from far away a small town is a faint soft spot a pixel or two wide, not a bright dot the size of a great city's");
        float great = WorldGround.CityLight(0f, 1f, 20f).Glow, middling = WorldGround.CityLight(0f, 0.4f, 20f).Glow, closeGreat = WorldGround.CityLight(0f, 1f, 1f).Glow,
            closeMiddling = WorldGround.CityLight(0f, 0.4f, 1f).Glow;
        Check(great / middling > closeGreat / closeMiddling * 1.5f && great / middling > 4f && middling > 0.01f,
            $"and from far away the great cities stand out of the rest ({great / middling:0.0} times a middling town there, {closeGreat / closeMiddling:0.0} times close in): a country of middling towns is a faint glow, not a rash of equal spots");
        Check(Math.Abs(WorldGround.Together(0.05f) - 0.05f) < 0.002f && WorldGround.Together(1.22f) < 0.71f && WorldGround.Together(3f) > WorldGround.Together(1.22f) && WorldGround.Together(30f) <= 1f &&
              full.Contains("float glow = 1.0 - exp(-cities.x);", StringComparison.Ordinal),
            "the glows of an agglomeration add up into one brighter light, and never past full brightness");
        Check(WorldGround.HaloKilometres(1f) * 2.5 < WorldGround.TileKilometres / 2, "a halo ends well inside half a tile, so no city is ever seen twice");
    }

    private static void RegionsAreSharedAsTheRegionCardSharesThem()
    {
        var nations = new List<Nation> { new() { Id = 0, MapIndex = 3, Gdp = 1000f }, new() { Id = 1, MapIndex = 5, Gdp = 600f }, new() { Id = 2, MapIndex = 6, Gdp = float.NaN } };
        var states = new List<ScenarioState>
        {
            new() { MapIndex = 1, NationMapIndex = 3, Population = 1_000_000, RegionalOutputValue = 30f, Urbanization = 0.9f },
            new() { MapIndex = 2, NationMapIndex = 3, Population = 9_000_000, RegionalOutputValue = 10f, Urbanization = 0.4f, WarDamage = 0.5f, LastFoughtDay = 100 },
            // One region of the second country has not reported: the whole country goes by its people.
            new() { MapIndex = 4, NationMapIndex = 5, Population = 2_000_000, RegionalOutputValue = 50f, Urbanization = 1.7f },
            new() { MapIndex = 7, NationMapIndex = 5, Population = 1_000_000, RegionalOutputValue = -1f, Urbanization = float.NaN, WarDamage = 0.5f, LastFoughtDay = 100 },
            new() { MapIndex = 8, NationMapIndex = 6, Population = 1_000_000 },
            new() { MapIndex = 9, NationMapIndex = 99, Population = 1_000_000 }
        };
        var regions = WorldGround.Regions(states, nations, day: 105);
        Check(regions.Length == 10 && Math.Abs(regions[1].Wealth - 750f) < 0.01f && Math.Abs(regions[2].Wealth - 250f) < 0.01f,
            "a country whose regions have all reported is shared out by what they make");
        Check(Math.Abs(regions[4].Wealth - 400f) < 0.01f && Math.Abs(regions[7].Wealth - 200f) < 0.01f,
            "one that has not yet, by its people");
        Check(regions[8].Wealth == 0f && regions[9].Wealth == 0f && regions[3].Wealth == 0f, "a country without a GDP, and a region without a country, have no lamps");
        Check(regions[1].Lit == 1f && Math.Abs(regions[2].Lit - 0.25f * WorldGround.BlackoutKeeps) < 1e-5f,
            "a region fought over this fortnight keeps its lamps lower still");
        Check(Math.Abs(WorldGround.Regions(states, nations, day: 100 + WorldGround.BlackoutDays)[2].Lit - 0.25f) < 1e-5f, "and puts them back up when the fighting has moved on");
        Check(regions[4].Urban == 1f && regions[7].Urban == 0.02f && regions[1].Urban == 0.9f, "a share of townspeople is a share");
        var again = WorldGround.Regions(states, nations, day: 105, regions);
        Check(ReferenceEquals(again, regions) && Math.Abs(again[1].Wealth - 750f) < 0.01f, "the same array is filled again, not a new one each week");
    }

    private static void TheNightStandsWhereTheShaderDrawsIt()
    {
        var full = Source("game", "shaders", "globe_map.gdshader");
        // The game and the shader must name the same frame and the same twilight.
        Check(full.Contains("float sun_lon = (UV.x - 0.5) * 6.2831853;", StringComparison.Ordinal) &&
              full.Contains("float sun_lat = (0.5 - UV.y) * 3.1415927;", StringComparison.Ordinal) &&
              full.Contains("float sun_cos = cos(sun_lat);", StringComparison.Ordinal) &&
              full.Contains("dot(vec3(sun_cos * cos(sun_lon), sin(sun_lat), sun_cos * sin(sun_lon)), night_sun)", StringComparison.Ordinal),
            "the shader's frame is the one WorldGround.Towards speaks: x to longitude 0, y north, z to 90 east");
        var (x, y, z) = WorldGround.Towards(0f, 90f);
        var (nx, ny, nz) = WorldGround.Towards(90f, 0f);
        Check(Math.Abs(z - 1f) < 1e-6f && Math.Abs(x) < 1e-6f && Math.Abs(y) < 1e-6f && Math.Abs(ny - 1f) < 1e-6f && Math.Abs(nx) < 1e-6f && Math.Abs(nz) < 1e-6f,
            "ninety east is z and the pole is y");
        var twilight = Regex.Match(full, @"1\.0 - smoothstep\((-?[\d.]+), ([\d.]+), sun_up\)");
        Check(twilight.Success && float.Parse(twilight.Groups[1].Value, CultureInfo.InvariantCulture) == -0.16f &&
              float.Parse(twilight.Groups[2].Value, CultureInfo.InvariantCulture) == 0.10f,
            "and its twilight is the one WorldGround.Night works out");
        Check(WorldGround.Night(10f, 20f, 10f, 20f) == 0f && WorldGround.Night(-10f, -160f, 10f, 20f) == 1f, "noon under the sun, midnight opposite it");
        float dusk = WorldGround.Night(0f, 90f, 0f, 0f), day = WorldGround.Night(0f, 80f, 0f, 0f), dark = WorldGround.Night(0f, 100f, 0f, 0f);
        Check(dusk > 0.2f && dusk < 0.8f && day < 0.02f && dark > 0.98f, $"the edge of the night is some twenty degrees of dusk ({day:0.00}, {dusk:0.00}, {dark:0.00})");
        Check(WorldGround.Night(80f, 0f, WorldGround.Declination(172), 180f) < WorldGround.Night(80f, 0f, WorldGround.Declination(355), 180f) &&
              WorldGround.Night(80f, 0f, WorldGround.Declination(355), 0f) == 1f,
            "the pole's night is the calendar's: light at midsummer midnight, dark at midwinter noon");
        Check(Math.Abs(WorldGround.Declination(172) - 23.44f) < 0.1f && Math.Abs(WorldGround.Declination(355) + 23.44f) < 0.1f &&
              Math.Abs(WorldGround.Declination(80)) < 1f && Math.Abs(WorldGround.Declination(266)) < 1f,
            "the sun stands over the tropics at the solstices and the equator at the equinoxes");
        Check(WorldGround.DayOfYear(1, 1) == 1 && WorldGround.DayOfYear(6, 21) is > 168 and < 176 && WorldGround.DayOfYear(12, 31) is > 360 and <= 365 &&
              WorldGround.DayOfYear(0, 0) == 1 && WorldGround.DayOfYear(13, 40) <= 365,
            "a date gives its day of the year, near enough for the sun");
        Check(Math.Abs(WorldGround.SunLongitude(0f, WorldGround.TurnSeconds / 4) + 90f) < 1e-3f &&
              Math.Abs(WorldGround.SunLongitude(-170f, WorldGround.TurnSeconds / 12) - 160f) < 1e-3f &&
              Math.Abs(WorldGround.SunLongitude(33f, WorldGround.TurnSeconds * 3) - 33f) < 1e-3f && WorldGround.SunLongitude(540f, 0) == 180f,
            "the night goes west round the world, once in a turn, and over the date line");
        var game = Source("Scripts", "gfx", "GlobeWorldGround.cs");
        Check(game.Contains("else if (!(hasSnap ? snap.IsPaused : _campaign.IsPaused))", StringComparison.Ordinal) &&
              game.Contains("WorldGround.SunLongitude(_nightSunLongitude, Math.Clamp(delta, 0.0, 0.25))", StringComparison.Ordinal),
            "it stands still while the game is paused");
    }

    private static void TheShaderDrawsNothingUntilAsked()
    {
        var full = Source("game", "shaders", "globe_map.gdshader");
        Check(Regex.IsMatch(full, @"uniform\s+float\s+world_lights\s*=\s*0\.0;") && Regex.IsMatch(full, @"uniform\s+float\s+night_all\s*=\s*0\.0;"),
            "a map nobody has told anything has no night (the menu's globe, a map before its first table)");
        var at = full.IndexOf("float night_drawn = world_lights * (1.0 - paper_mix) * (1.0 - max(map_mode, resource_mode));", StringComparison.Ordinal);
        var gate = full.IndexOf("if (night_drawn > 0.001) {", at, StringComparison.Ordinal);
        var read = full.IndexOf("texture(province_world,", StringComparison.Ordinal);
        Check(full.Contains("? texture(province_world, resource_uv) : vec4(0.0);", StringComparison.Ordinal), "the row is read whole: fields, the city's place, the city");
        var albedo = full.IndexOf("ALBEDO = mix(base, selection_ink, selection_edge);", StringComparison.Ordinal);
        Check(at > 0 && gate > at && read > gate && albedo > read && Regex.Matches(full, @"texture\(province_world,").Count == 1 &&
              Regex.Matches(full, @"lamp_field\(UV").Count == 2,
            "the table is read once, and neither it nor a lamp is worked out unless the night is drawn: not on paper, not under a map mode's colours");
        var block = full[gate..albedo];
        Check(block.Contains("if (night > 0.001) {", StringComparison.Ordinal) && block.Contains("if (lamps_on * night_lamps > 0.001 && world.r + world.a > 0.004) {", StringComparison.Ordinal) &&
              block.IndexOf("if (night > 0.001) {", StringComparison.Ordinal) < block.IndexOf("texture(province_world,", StringComparison.Ordinal) &&
              block.Contains("political.a > 0.001 && province > 0.5", StringComparison.Ordinal),
            "the day side pays for four sines and no more; the sea and dark provinces for no lamp");
        Check(block.Contains("base *= mix(vec3(1.0), night_tint, night);", StringComparison.Ordinal) &&
              Regex.Matches(full, @"\bEMISSION\s*=").Count == 1 && Regex.Matches(full, @"\bALBEDO\s*=").Count == 1 &&
              full.Contains("+ world_glow * (1.0 - selection_edge);", StringComparison.Ordinal),
            "the night darkens the ground before the one place its colour is handed over, and the lamps join the one emission");
        var wrapped = MapColorSpaceShader.Build(full);
        Check(Regex.Matches(wrapped, @"EMISSION = atlas_color_output\(").Count == 1 && wrapped.Contains("+ world_glow * (1.0 - selection_edge));", StringComparison.Ordinal) &&
              !Regex.IsMatch(wrapped, @"atlas_color_sample\(texture\(province_world"),
            "so both renderers light them alike, and the table is numbers, never a colour to decode");
        Check(block.Contains("quality_tier < 1.5 ? 1.0 - smoothstep(0.10, 0.167, span * 8192.0) : 0.0", StringComparison.Ordinal),
            "a device of the low tier draws towns and no streets");
        Check(block.Contains("if (towns > 0.001) lamps = towns * lamp_field(UV, uv_dx, uv_dy, 2048.0,", StringComparison.Ordinal) &&
              block.Contains("if (streets > 0.001) lamps += streets * 0.80 * lamp_field(UV, uv_dx, uv_dy, 8192.0,", StringComparison.Ordinal),
            "towns and streets each wait until their cell is wide enough to hold a lamp");
        Check(block.Contains("float burn = world.r * world.r * 0.25 * (1.0 - towns) + glow + lamps * (0.25 + 0.55 * lit) * (1.0 - 0.6 * glow);", StringComparison.Ordinal) &&
              block.Contains("float share = max(world.r * world.r * 0.6, city * 0.8);", StringComparison.Ordinal) && !full.Contains("city_core", StringComparison.Ordinal),
            "the fields' own wash is for far away only, where a province is a point: closer it would draw the province. The cities' glow has no such edge and stays at every zoom");
        int two = block.IndexOf("texture(province_city2, resource_uv)", StringComparison.Ordinal), three = block.IndexOf("texture(province_city3, resource_uv)", StringComparison.Ordinal),
            four = block.IndexOf("texture(province_city4, resource_uv)", StringComparison.Ordinal);
        int one = block.IndexOf("if (world.a > 0.004) {", StringComparison.Ordinal), afterTwo = block.IndexOf("if (second.b > 0.004) {", StringComparison.Ordinal),
            afterThree = block.IndexOf("if (third.b > 0.004) {", StringComparison.Ordinal);
        Check(one > 0 && two > one && afterTwo > two && three > afterTwo && afterThree > three && four > afterThree &&
              Regex.Matches(block, @"city_light\(").Count == WorldGround.Cities,
            "a province's rows are read only as far as they name a city: fields alone cost one read, a lone town two");
        Check(block.Contains("float lamps_on = max(night_all, 1.0 - smoothstep(-0.13, 0.03, sun_up)) * night_drawn;", StringComparison.Ordinal) &&
              block.Contains("burn * lamps_on * political.a * 0.34;", StringComparison.Ordinal) && block.Contains("world_glow *= night_lamps;", StringComparison.Ordinal),
            "the lamps come on through the dusk, a little after the ground has begun to darken, and nowhere at a step");
        var brightest = Regex.Match(block, @"burn \* lamps_on \* political\.a \* ([\d.]+);");
        Check(brightest.Success && double.Parse(brightest.Groups[1].Value, CultureInfo.InvariantCulture) <= 0.4 &&
              full.Contains("uniform vec3 night_tint = vec3(0.76, 0.80, 0.90);", StringComparison.Ordinal) &&
              Source("Scripts", "gfx", "GlobeWorldGround.cs").Contains("new Vector3(0.76f, 0.80f, 0.90f)", StringComparison.Ordinal),
            "the lamps stay well under the map's own colours and the night keeps three quarters of the day's: the owner found half of it dull and the lamps too bright (1 December 2026)");
        var leans = Regex.Matches(block, @"vec2\((0\.\d+), (0\.\d+)\), share, \d\.\d \* wide\);").Select(m =>
            (Cos: double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), Sin: double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture))).ToArray();
        Check(leans.Length == 2 && leans.All(lean => Math.Abs(lean.Cos * lean.Cos + lean.Sin * lean.Sin - 1.0) < 0.003) &&
              leans.Select(lean => Math.Round(Math.Atan2(lean.Sin, lean.Cos) * 180 / Math.PI)).Distinct().Count() == 2 &&
              leans.All(lean => lean.Sin > 0.2 && lean.Cos > 0.2),
            "the two grids lie at two angles, neither of them along a parallel or a meridian");
    }

    private static void ThePackedMapSpendsNoUnit()
    {
        var full = Source("game", "shaders", "globe_map.gdshader");
        var layer = PackedMapShader.Layer(PackedMapShader.Lookups, WorldGround.Uniform);
        Check(layer == 12 && PackedMapShader.Layer(PackedMapShader.Lookups, "fog_visibility") == 11 &&
              PackedMapShader.Layer(PackedMapShader.Lookups, "province_to_region_lut") == 16 &&
              PackedMapShader.Layer(PackedMapShader.Lookups, "province_to_nation_lut") == 17 &&
              WorldGround.Uniforms.Select((uniform, k) => PackedMapShader.Layer(PackedMapShader.Lookups, uniform) == 12 + k).All(ok => ok) && WorldGround.Uniforms[0] == WorldGround.Uniform,
            "the world's tables stay at lookup layers 12..15 alongside compact province LUTs");
        var wrapped = MapColorSpaceShader.Build(full);
        foreach (var (name, code) in new[]
                 {
                     ("the desktop's packed map", PackedMapShader.Build(full)),
                     ("a phone's map", PackedMapShader.Build(full, holes: false, phone: true)),
                     ("a phone's map on the baked ground", PackedMapShader.Build(full, holes: false, phone: true, phoneGround: true)),
                     ("a phone's map as the game builds it", PackedMapShader.Build(wrapped, holes: true, phone: true, phoneGround: true))
                 })
            Check(Regex.Matches(code, @"uniform\s+sampler\w+\s+").Count == PackedMapShader.TextureUnits && Balanced(code) &&
                  !Regex.IsMatch(code, @"sampler2D\s+province_world") && !Regex.IsMatch(code, @"texture\(\s*province_world") &&
                  code.Contains("? packed_lookup(12.0, resource_uv) : vec4(0.0);", StringComparison.Ordinal) &&
                  code.Contains("packed_lookup(13.0, resource_uv)", StringComparison.Ordinal) && code.Contains("packed_lookup(14.0, resource_uv)", StringComparison.Ordinal) &&
                  code.Contains("packed_lookup(15.0, resource_uv)", StringComparison.Ordinal) && !Regex.IsMatch(code, @"sampler2D\s+province_city\d") &&
                  code.Contains("uniform float world_lights = 0.0;", StringComparison.Ordinal),
                $"{name} reads the night from the lookups it already binds: twelve units stay twelve");
        var packed = PackedMapShader.Build(full);
        Check(packed.Contains("if (!OUTPUT_IS_SRGB && (layer < 1.5 || abs(layer - 3.0) < 0.5 || abs(layer - 5.0) < 0.5 || abs(layer - 6.0) < 0.5))", StringComparison.Ordinal),
            "and layers twelve to fifteen are not among the colours the packed map decodes");
        var textures = Source("Scripts", "gfx", "GlobePackedTextures.cs");
        Check(textures.Contains("_packedLookups = CreateArray(lookup, PackedMapShader.Lookups.Count);", StringComparison.Ordinal) &&
              Source("Scripts", "MainMenuScene.cs").Contains("BuildDummyTextureArray(rgbaImg, PackedMapShader.Lookups.Count)", StringComparison.Ordinal),
            "the game and the menu make the array as deep as the list is long");
        Check(WorldGround.Side * WorldGround.Side * 4 * WorldGround.Cities == 1_048_576, "a mebibyte on the card, and nothing else");
    }

    private static void ALampStaysInItsCell()
    {
        var full = Source("game", "shaders", "globe_map.gdshader");
        var centre = Regex.Match(full, @"vec2 away = at - cell - \(vec2\(([\d.]+)\) \+ ([\d.]+) \* vec2\(float\(\(h >> 10u\) & 1023u\), float\(\(h >> 20u\) & 1023u\)\) / 1023\.0\);");
        var reach = Regex.Match(full, @"float reach = min\(pixels \* \(0\.6 \+ 0\.4 \* float\(h >> 30u\) / 3\.0\), ([\d.]+) \* cell_pixels\);");
        Check(centre.Success && reach.Success, "the lamp's place and reach are where the test can read them");
        decimal from = decimal.Parse(centre.Groups[1].Value, CultureInfo.InvariantCulture), wander = decimal.Parse(centre.Groups[2].Value, CultureInfo.InvariantCulture),
            widest = decimal.Parse(reach.Groups[1].Value, CultureInfo.InvariantCulture);
        Check(from - widest >= 0m && from + wander + widest <= 1m,
            $"a lamp never reaches past its cell ({from} to {from + wander}, reach {widest} at most), so one cell answers for a pixel");
        Check(full.Contains("if (float(h & 1023u) >= share * 1024.0) return 0.0;", StringComparison.Ordinal),
            "and a dim province lights few of its cells before anything else is worked out");
        // The shader's hash, bit for bit. A fract of a product repeated every ten rows of a grid and
        // drew the lamps in ranks; this one must not.
        Check(full.Contains("uint h = uint(int(cell.x)) * 1597334677u ^ uint(int(cell.y)) * 3812015801u;", StringComparison.Ordinal) &&
              full.Contains("h = (h ^ (h >> 16u)) * 2246822519u;", StringComparison.Ordinal) && full.Contains("h = h ^ (h >> 13u);", StringComparison.Ordinal),
            "the cells are told apart by an integer hash");
        static uint Hash(int x, int y)
        {
            var h = unchecked((uint)x * 1597334677u ^ (uint)y * 3812015801u);
            h = unchecked((h ^ (h >> 16)) * 2246822519u);
            return h ^ (h >> 13);
        }
        const int side = 400;
        int lit = 0, sameAsTenUp = 0, sameAsNext = 0, left = 0;
        for (var y = -side / 2; y < side / 2; y++)
            for (var x = -side / 2; x < side / 2; x++)
            {
                var on = (Hash(x, y) & 1023u) < 256u;
                if (on) lit++;
                if (on == (Hash(x, y + 10) & 1023u) < 256u) sameAsTenUp++;
                if (on == (Hash(x + 1, y) & 1023u) < 256u) sameAsNext++;
                if (((Hash(x, y) >> 10) & 1023u) < 512u) left++;
            }
        double cells = side * side, agree = 0.25 * 0.25 + 0.75 * 0.75;
        Check(Math.Abs(lit / cells - 0.25) < 0.01 && Math.Abs(sameAsTenUp / cells - agree) < 0.01 && Math.Abs(sameAsNext / cells - agree) < 0.01 &&
              Math.Abs(left / cells - 0.5) < 0.01,
            $"a quarter asked for is a quarter lit ({lit / cells:P1}), and a cell says nothing of its neighbour or of the cell ten rows up ({sameAsNext / cells:P1}, {sameAsTenUp / cells:P1} agree; chance is {agree:P1})");
    }

    private static void ThePlayerCanSwitchItOff()
    {
        using var settings = JsonDocument.Parse(Source("game", "common", "settings", "10_map_visibility.json"));
        var setting = settings.RootElement.GetProperty(GlobePresentationNames.NightLightsSetting);
        var values = setting.GetProperty("values").EnumerateArray().Select(v => v.GetString()).ToArray();
        var labels = setting.GetProperty("labels").EnumerateArray().Select(v => v.GetString()).ToArray();
        Check(values.SequenceEqual(new[] { "night", "always", "off" }) && setting.GetProperty("default").GetString() == "off" &&
              setting.GetProperty("kind").GetString() == "choice" && labels.Length == 3,
            "the setting is a choice of three, and a new player sees the map by day until they ask for the lights");
        foreach (var language in new[] { "english", "russian" })
        {
            using var table = JsonDocument.Parse(Source("game", "localization", language, "330_world_ground.json"));
            Check(labels.Append(setting.GetProperty("name").GetString()).Append(setting.GetProperty("description").GetString())
                    .All(key => table.RootElement.TryGetProperty(key!, out var text) && text.GetString()!.Length > 0),
                $"its name, its description and its three values are written in {language}");
        }
        string game = Source("Scripts", "gfx", "GlobeWorldGround.cs"), apply = Source("Scripts", "ui", "SettingsApply.cs"),
            frame = Source("Scripts", "gfx", "GlobePresentation.cs");
        Check(game.Contains($"public const string NightLightsSetting = \"{GlobePresentationNames.NightLightsSetting}\";", StringComparison.Ordinal) &&
              game.Contains("var shown = _nightChoice != \"off\" && !_mapLookPaper;", StringComparison.Ordinal) &&
              game.Contains("if (shown) RefreshWorldTable();", StringComparison.Ordinal) &&
              game.Contains("var lights = shown && _worldSent ? 1f : 0f;", StringComparison.Ordinal),
            "switched off, the game builds no table and tells the map there is no night");
        Check(apply.Contains("case GlobePresentation.NightLightsSetting:\n            case GlobePresentation.NightLampsSetting:\n                _globe?.ApplyNightLightsSetting();", StringComparison.Ordinal) &&
              frame.Contains("UpdateSky(skyDelta);\n            UpdateWorldGround(skyDelta);", StringComparison.Ordinal),
            "the switch works at once, and the night is moved only on a frame that is drawn");
        var anchored = game.IndexOf("EnsureCityAnchorsForMap();", StringComparison.Ordinal);
        Check(anchored > 0 && anchored < game.IndexOf("var cities = Math.Min(_cities.Count, _cityAnchors.Length);", StringComparison.Ordinal) &&
              game.Contains("&& ReferenceEquals(_worldCityMap, _cityAnchorMap))", StringComparison.Ordinal) &&
              game.Contains("var map = _cityAnchorMap ?? _campaign.ProvinceMap;", StringComparison.Ordinal),
            "the cities are stood on the map's provinces before the table is made, and it is made again if they are stood anew");
        Check(game.Contains("Speed: >= 7 } ? WorldTablesFastMsec : WorldTablesEveryMsec))", StringComparison.Ordinal) &&
              game.Contains("private const ulong WorldTablesFastMsec = 8000;", StringComparison.Ordinal) &&
              game.Contains("System.Threading.Tasks.Task.Run(() => WorldGround.Lights(", StringComparison.Ordinal) && game.Contains("private const ulong WorldTablesEveryMsec = 3000;", StringComparison.Ordinal) &&
              game.Contains("if (_worldReach is null || !ReferenceEquals(_worldReachMap, map) || _worldReachCities != cities)", StringComparison.Ordinal),
            "the tables are worked out on a worker, no more than once in three seconds and in eight at the top speeds, and which lights reach which province once for a map");
        Check(game.Contains("week == _worldWeek &&", StringComparison.Ordinal) && game.Contains("_worldTables[k].AsSpan().SequenceEqual(_worldUploadedTables[k])", StringComparison.Ordinal),
            "the table is worked out once a week of the world or when a border moves, and sent only when a byte differs");
    }

    private static readonly float[] Latitudes = { -78f, -61f, -47f, -36f, -24f, -15.5f, -8f, 0f, 9f, 16f, 23f, 31f, 38f, 44f, 51f, 58f, 65f, 72f, 85f };

    private static void TheSeasonIsTheSimulations()
    {
        var campaign = new Campaign(7);
        Check(campaign.FeatureEnabled("seasons") && campaign.FeatureEnabled("seasonal_roads") && campaign.FeatureEnabled("seasonal_water"),
            "a campaign has its seasons unless its defines say otherwise");
        float roads = Math.Clamp(campaign.Defines.RoadSeasonAmplitude, 0f, .40f), rivers = Math.Clamp(campaign.Defines.RiverSeasonalAmplitude, 0f, .5f),
            lakes = Math.Clamp(campaign.Defines.LakeWinterLogisticsLoss, 0f, .9f);
        double worstRoad = 0, worstRiver = 0, worstLake = 0;
        int thawDays = 0, thawWrong = 0, snowDays = 0;
        for (var month = 1; month <= 12; month++)
            foreach (var day in new[] { 1, 9, 17, 25 })
            {
                campaign.Date = new GameDate(2025, month, day);
                var season = WorldGround.SeasonOf(campaign.Date);
                foreach (var latitude in Latitudes)
                {
                    var south = latitude < 0f;
                    float winter = south ? season.WinterSouth : season.WinterNorth, flood = south ? season.FloodSouth : season.FloodNorth,
                        thaw = south ? season.ThawSouth : season.ThawNorth;
                    worstRoad = Math.Max(worstRoad, Math.Abs(1f - WaterConditions.RoadThroughput(campaign, latitude) - roads * WorldGround.RoadsWeight(latitude) * winter));
                    worstRiver = Math.Max(worstRiver, Math.Abs(Math.Max(0f, WaterConditions.CrossingDifficulty(campaign, latitude) - 1f) - rivers * WorldGround.RiversWeight(latitude) * flood));
                    worstLake = Math.Max(worstLake, Math.Abs(1f - WaterConditions.LakeAvailability(campaign, latitude) - lakes * WorldGround.LakesWeight(latitude) * winter));
                    if (winter * WorldGround.RoadsWeight(latitude) > 0.56f) snowDays++;
                    if (MathF.Abs(latitude) < 16f) continue;
                    var said = WaterConditions.SeasonCaption(campaign, latitude) == "The thaw";
                    if (said) thawDays++;
                    if (said != thaw > 0.5f) thawWrong++;
                }
            }
        Check(worstRoad < 1e-5, $"the snow lies where winter takes the roads, as deep as it takes them (off by {worstRoad:0.0e0} at most)");
        Check(worstRiver < 1e-5, $"the rivers are out of their banks when the crossings are at their hardest (off by {worstRiver:0.0e0})");
        Check(worstLake < 1e-5, $"the lakes freeze as their supply does (off by {worstLake:0.0e0})");
        Check(thawWrong == 0 && thawDays > 20, $"the mud is the weeks the date plate calls the thaw ({thawDays} days of it, {thawWrong} disagreed)");
        Check(snowDays > 50, $"and a year has its snow ({snowDays} of the days and latitudes tried)");
        WorldGround.Season january = WorldGround.SeasonOf(new GameDate(2025, 1, 1)), april = WorldGround.SeasonOf(new GameDate(2025, 4, 1)),
            july = WorldGround.SeasonOf(new GameDate(2025, 7, 1)), march = WorldGround.SeasonOf(new GameDate(2025, 3, 15));
        Check(january.WinterNorth == 1f && january.WinterSouth == 0f && july.WinterSouth == 1f && july.WinterNorth == 0f,
            "January is the north's deep winter and July the south's, and neither has both");
        Check(april.FloodNorth == 1f && april.FloodSouth == 0f && january.ThawNorth == 0f && march.ThawNorth > 0.5f && march.ThawSouth == 0f && july.ThawNorth == 0f,
            "the north's rivers are highest in April and its mud is March's");
        Check(WorldGround.RoadsWeight(23f) == 0f && WorldGround.RoadsWeight(-65f) == 1f && WorldGround.RiversWeight(10f) == 0f && WorldGround.LakesWeight(60f) == 1f,
            "the tropics have no winter at all, and the far north all of it");
    }

    private static void TheShaderDrawsTheSeasonTheGameHandsIt()
    {
        var full = Source("game", "shaders", "globe_map.gdshader");
        Check(Regex.IsMatch(full, @"uniform\s+vec4\s+world_season\s*=\s*vec4\(0\.0\);") && Regex.IsMatch(full, @"uniform\s+vec4\s+world_frost\s*=\s*vec4\(0\.0\);"),
            "a map nobody has told anything has no season");
        // The latitude's part of each, as WorldGround spells it and the simulation uses it.
        Check(full.Contains("float season_roads = clamp((season_latitude - 23.0) / 42.0, 0.0, 1.0);", StringComparison.Ordinal) &&
              full.Contains("float flood_here = season_here.y * clamp((season_latitude - 15.0) / 35.0, 0.0, 1.0);", StringComparison.Ordinal) &&
              full.Contains("float ice_here = season_here.w * clamp((season_latitude - 35.0) / 25.0, 0.0, 1.0);", StringComparison.Ordinal) &&
              full.Contains("float season_latitude = abs(0.5 - UV.y) * 180.0;", StringComparison.Ordinal),
            "the shader gives each latitude the share of the season the simulation gives it");
        var game = Source("Scripts", "gfx", "GlobeWorldGround.cs");
        Check(full.Contains("(UV.y < 0.5 ? vec4(world_season.xz, world_frost.xz) : vec4(world_season.yw, world_frost.yw)) * season_drawn", StringComparison.Ordinal) &&
              game.Contains("if (roads) { season.X = now.WinterNorth; season.Y = now.WinterSouth; frost.X = now.ThawNorth; frost.Y = now.ThawSouth; }", StringComparison.Ordinal) &&
              game.Contains("if (water) { season.Z = now.FloodNorth; season.W = now.FloodSouth; frost.Z = now.WinterNorth; frost.W = now.WinterSouth; }", StringComparison.Ordinal),
            "north is the upper half of the map and the first of each pair, and each part follows the campaign's own switch for it");
        Check(game.Contains("if (_seasonsShown == true && !_mapLookPaper && _campaign.FeatureEnabled(\"seasons\"))", StringComparison.Ordinal) &&
              full.Contains("float season_drawn = (1.0 - paper_mix) * (1.0 - max(map_mode, resource_mode));", StringComparison.Ordinal),
            "a campaign without seasons, a paper map and a map mode's colours have none on the ground");
        var snow = full.IndexOf("if (political.a > 0.001 && season_here.x + season_here.z > 0.001) {", StringComparison.Ordinal);
        var rivers = full.IndexOf("* (1.0 + 0.7 * flood_here);", StringComparison.Ordinal);
        var borders = full.IndexOf("bool need_region_bounds", StringComparison.Ordinal);
        var ragged = snow > 0 ? full.IndexOf("atlas_noise(UV, 320.0, flat_projection) - 0.5) * 0.16", snow, StringComparison.Ordinal) : -1;
        Check(snow > 0 && ragged > snow && rivers > ragged && borders > rivers,
            "summer pays for one comparison; the snow lies under the rivers, and both under every border and line drawn after");
        CheckSeasonalWater("the full map", full);
        var wrapped = MapColorSpaceShader.Build(full);
        foreach (var (name, code) in new[]
                 {
                     ("the desktop's packed map", PackedMapShader.Build(full)),
                     ("a phone's map on the baked ground", PackedMapShader.Build(wrapped, holes: false, phone: true, phoneGround: true))
                 })
        {
            Check(Regex.Matches(code, @"uniform\s+sampler\w+\s+").Count == PackedMapShader.TextureUnits && code.Contains("uniform vec4 world_season = vec4(0.0);", StringComparison.Ordinal) &&
                  Regex.Matches(code, @"\bworld_(season|frost)\b").Count == Regex.Matches(full, @"\bworld_(season|frost)\b").Count,
                $"{name} draws the seasons from numbers alone: no picture, no texture unit");
            CheckSeasonalWater(name, code);
        }
        using var settings = JsonDocument.Parse(Source("game", "common", "settings", "10_map_visibility.json"));
        var setting = settings.RootElement.GetProperty("map_seasons");
        Check(setting.GetProperty("kind").GetString() == "toggle" && setting.GetProperty("default").GetBoolean() &&
              game.Contains("public const string SeasonsSetting = \"map_seasons\";", StringComparison.Ordinal) &&
              Source("Scripts", "ui", "SettingsApply.cs").Contains("case GlobePresentation.SeasonsSetting:\n                _globe?.ApplySeasonsSetting();", StringComparison.Ordinal),
            "the seasons have their own switch, on for a new player, and it works at once");
        foreach (var language in new[] { "english", "russian" })
        {
            using var table = JsonDocument.Parse(Source("game", "localization", language, "330_world_ground.json"));
            Check(new[] { setting.GetProperty("name").GetString(), setting.GetProperty("description").GetString() }
                    .All(key => table.RootElement.TryGetProperty(key!, out var text) && text.GetString()!.Length > 0),
                $"and is named and described in {language}");
        }
    }

    private static void CheckSeasonalWater(string name, string shader)
    {
        // Check the path into the map colour, ignoring comments and line wrapping.
        var code = Regex.Replace(shader, @"//[^\r\n]*|/\*[\s\S]*?\*/|\s+", "").Split(';', '{', '}');
        static string Statement(string text) => text.Replace(" ", "").TrimEnd(';');
        bool InOrder(params string[] steps)
        {
            int after = 0;
            foreach (var step in steps)
            {
                int at = Array.IndexOf(code, Statement(step), after);
                if (at < 0) return false;
                after = at + 1;
            }
            return true;
        }

        Check(InOrder(
            "float flood_here = season_here.y * clamp((season_latitude - 15.0) / 35.0, 0.0, 1.0);",
            "float river_overview = atlas_look * smoothstep(0.90, 2.65, river_texel_px);",
            "float river_half = max(mix(0.25, 1.0, river_size) * river_real_half, " +
                "mix(river_thread_px, river_great_px, river_size) * river_texel_px * (1.0 - 0.64 * river_overview)) * (1.0 + 0.7 * flood_here);",
            "float river_distance = river_line.g > 0.0 ? river_centre - river_half : 1.0e4;",
            "float river_shown = smoothstep(river_need - 0.07, river_need + 0.05, river_importance);",
            "river_shown *= 1.0 - river_overview * mix(0.72, 0.32, river_size);",
            "river_water = (1.0 - smoothstep(-river_edge, river_edge, river_distance)) * river_shown;",
            "float river_spill = river_line.g > 0.0 ? flood_here * river_shown * (1.0 - river_water) * (1.0 - lake_water) * " +
                "(1.0 - smoothstep(river_half, river_half * 3.0 + river_edge * 2.0, river_centre)) : 0.0;",
            "base = mix(base, river_color, river_spill * 0.42);",
            "base = mix(base, river_color, river_water * river_opacity * (1.0 - lake_water));"),
            $"{name} widens a flooded river and wets the meadows beyond its banks");
        // Grain and ripples may modulate the frozen lake, but a new colour
        // assignment before compositing would discard the ice altogether.
        var ice = Statement("inland_water = mix(inland_water, vec3(0.62, 0.70, 0.76), ice_here * (0.75 - 0.45 * lake_overview));");
        var lake = Statement("base = mix(base, inland_water, lake_water);");
        var surface = code.TakeWhile(s => s != lake)
            .LastOrDefault(s => s.StartsWith("inland_water=", StringComparison.Ordinal));
        Check(surface == ice && InOrder(
            "float ice_here = season_here.w * clamp((season_latitude - 35.0) / 25.0, 0.0, 1.0);",
            "float hydro_px = max(max(length(uv_dx * hydro_size), length(uv_dy * hydro_size)), 0.0001);",
            "lake_water = 1.0 - smoothstep(-lake_edge, lake_edge, lake_distance);",
            "float lake_overview = atlas_look * smoothstep(0.90, 2.65, hydro_px);",
            "lake_water *= 1.0 - lake_overview * (0.32 - 0.18 * lake_water);",
            ice, lake),
            $"{name} shows winter ice on lakes at 75% up close and 30% in the atlas overview");
    }

    /// <summary>The setting's key, as the settings file must spell it (the class that owns it needs the engine).</summary>
    private static class GlobePresentationNames
    {
        public const string NightLightsSetting = "map_night_lights";
    }

    private static bool Balanced(string code) => code.Count(c => c == '{') == code.Count(c => c == '}') && code.Count(c => c == '(') == code.Count(c => c == ')');

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "DealOrForce.csproj"))) return dir.FullName;
        throw new Exception("repository root not found");
    }
}
