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
        var table = new byte[WorldGround.Side * WorldGround.Side * 4];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        WorldGround.Lights(map.ProvinceToState, map.Neighbors, cities, latitudes, longitudes,
            province => { var centre = map.CenterOf(province); return (centre.Latitude, centre.Longitude); }, regions, table);
        var took = clock.Elapsed.TotalMilliseconds;

        int Row(float latitude, float longitude)
        {
            var x = Math.Clamp((int)((longitude + 180f) / 360f * map.Width), 0, map.Width - 1);
            var y = Math.Clamp((int)((90f - latitude) / 180f * map.Height), 0, map.Height - 1);
            return map.CellToProvince[y * map.Width + x] * 4;
        }
        int Fields(float latitude, float longitude) => table[Row(latitude, longitude)];
        // The city's light at the point itself: the row's city, as far away as the row says it stands.
        int City(float latitude, float longitude)
        {
            var row = Row(latitude, longitude);
            if (table[row + 3] == 0) return 0;
            double km = WorldGround.KilometresTo(latitude, longitude, table[row + 1], table[row + 2]), reach = 3.0 + 9.0 * table[row + 3] / 255.0;
            return (int)Math.Round(table[row + 3] * Math.Exp(-km * km / (reach * reach * 6.0)));
        }
        int[] histogram = new int[6], cityHistogram = new int[6];
        int land = 0, lit = 0;
        for (var p = 1; p <= map.ProvinceCount; p++)
        {
            if (map.ProvinceToState[p] == 0) continue;
            land++;
            if (table[p * 4] > 0 || table[p * 4 + 3] > 0) lit++;
            histogram[table[p * 4] == 0 ? 0 : 1 + Math.Min(4, table[p * 4] / 52)]++;
            cityHistogram[table[p * 4 + 3] == 0 ? 0 : 1 + Math.Min(4, table[p * 4 + 3] / 52)]++;
        }
        Console.WriteLine(FormattableString.Invariant(
            $"WORLD_GROUND_TABLE provinces={land} lit={lit} cities={cities.Count(p => p > 0)} fields={string.Join("/", histogram)} city={string.Join("/", cityHistogram)} build_ms={took:0.00}"));
        foreach (var (name, latitude, longitude) in new[]
                 {
                     ("Paris", 48.86f, 2.35f), ("Champagne", 48.9f, 4.6f), ("Moscow", 55.75f, 37.62f), ("Tver countryside", 57.4f, 34.2f), ("Tokyo", 35.68f, 139.76f),
                     ("New York", 40.71f, -74.0f), ("Lagos", 6.52f, 3.38f), ("Delhi", 28.61f, 77.21f), ("Bihar", 25.6f, 85.9f), ("Sahara", 23.5f, 12.0f),
                     ("Siberia", 64f, 105f), ("Amazon", -4.5f, -64f), ("Outback", -25f, 130f), ("Donetsk", 48.0f, 37.8f), ("Kyiv", 50.45f, 30.52f)
                 })
            Console.WriteLine($"WORLD_GROUND_PLACE {name}: city {City(latitude, longitude)}, fields {Fields(latitude, longitude)}");
        // Asked for by name (DOF_WORLD_GROUND_CITIES, comma separated): where a city stands and what its province's row says.
        foreach (var wanted in (Environment.GetEnvironmentVariable("DOF_WORLD_GROUND_CITIES") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            for (var i = 0; i < CityCatalog.All.Count; i++)
            {
                if (!CityCatalog.All[i].Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)) continue;
                var row = cities[i] * 4;
                var firstHere = Array.IndexOf(cities, cities[i]);
                Console.WriteLine(FormattableString.Invariant(
                    $"WORLD_GROUND_CITY {wanted} #{i} at {latitudes[i]:0.00},{longitudes[i]:0.00} (file {CityCatalog.All[i].Latitude:0.00},{CityCatalog.All[i].Longitude:0.00}) province {cities[i]} region {map.ProvinceToState[cities[i]]}; row fields {table[row]} city {table[row + 3]}, placed {WorldGround.KilometresTo(latitudes[i], longitudes[i], table[row + 1], table[row + 2]):0.0} km away; the province's first city is {CityCatalog.All[firstHere].Name}; cities in it {cities.Count(c => c == cities[i])}"));
            }
        Check(City(48.86f, 2.35f) > 150 && City(35.68f, 139.76f) > 150 && City(40.71f, -74.0f) > 150, "Paris, Tokyo and New York are among the brightest places on Earth");
        Check(Fields(23.5f, 12.0f) < 12 && Fields(64f, 105f) < 20 && Fields(-25f, 130f) < 20 && City(23.5f, 12.0f) < 12, "the Sahara, Siberia and the Australian desert are all but dark");
        Check(City(48.86f, 2.35f) > Fields(48.9f, 4.6f) * 2 && City(55.75f, 37.62f) > Fields(57.4f, 34.2f) * 2 && Fields(48.86f, 2.35f) < 90,
            "a capital outshines the countryside, its own fields too");
        Check(lit > land / 2, $"more than half of the world's provinces have a light of some kind ({lit:N0} of {land:N0})");
        Check(took < 50, $"the whole world's table takes {took:0.0} ms to work out");

        var path = Environment.GetEnvironmentVariable("DOF_WORLD_GROUND_PICTURE");
        if (string.IsNullOrEmpty(path)) { Console.WriteLine("SKIP world ground: no DOF_WORLD_GROUND_PICTURE, no picture written"); return; }
        // The far view's own arithmetic at seven kilometres to a pixel: the fields' glow and every
        // city a point where it stands, in the lamps' colours, over a night ground.
        int width = map.Width, height = map.Height;
        var pixels = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            var latitude = 90f - (y + 0.5f) * 180f / height;
            for (var x = 0; x < width; x++)
            {
                var cell = y * width + x;
                var province = map.CellToProvince[cell];
                var isLand = province > 0 && map.ProvinceToState[province] > 0;
                float fields = table[province * 4] / 255f, city = table[province * 4 + 3] / 255f, seen = 0f;
                if (city > 0f)
                {
                    double km = WorldGround.KilometresTo(latitude, -180f + (x + 0.5f) * 360f / width, table[province * 4 + 1], table[province * 4 + 2]);
                    double reach = 3.0 + 9.0 * city, wide = Math.Max(reach, 7.0 * 1.3);
                    seen = (float)(city * Math.Exp(-km * km / (wide * wide)) * (0.4 + 0.6 * reach / wide));
                }
                float lamp = MathF.Max(fields, seen), glow = (fields * fields * 0.25f + seen) * 1.2f;
                float r = (isLand ? 0.020f : 0.004f) + glow, g = (isLand ? 0.024f : 0.010f) + glow * (0.66f + 0.24f * lamp), b = (isLand ? 0.034f : 0.022f) + glow * (0.30f + 0.40f * lamp);
                static byte Encode(float linear) => (byte)Math.Round(255.0 * Math.Pow(Math.Clamp(linear, 0f, 1f), 1 / 2.2));
                pixels[cell * 3] = Encode(r); pixels[cell * 3 + 1] = Encode(g); pixels[cell * 3 + 2] = Encode(b);
            }
        }
        WritePng(path, width, height, pixels);
        Console.WriteLine($"PASS world ground: the night is written to {path} ({width} by {height})");
    }

    private static void WritePng(string path, int width, int height, byte[] rgb)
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
                zlib.Write(rgb, y * width * 3, width * 3);
            }
        var header = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)height);
        header[8] = 8; header[9] = 2;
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

    /// <summary>
    /// Sixty provinces in a row along the tenth parallel, a degree each, six regions of ten: 1 rich
    /// with a city, 2 rich without one, 3 poor with a city, 4 as 1 was but fought over, 5 empty
    /// desert, 6 as 1. Province 0 and 61 are sea.
    /// </summary>
    private static (ushort[] ToState, int[][] Around, int[] Cities, float[] Latitudes, float[] Longitudes, WorldGround.Region[] Regions) World(float damage = 0.5f, float scale = 1f)
    {
        var toState = new ushort[62];
        var around = new int[62][];
        for (var p = 1; p <= 60; p++)
        {
            toState[p] = (ushort)((p - 1) / 10 + 1);
            around[p] = new[] { p - 1, p + 1 };
        }
        around[0] = Array.Empty<int>();
        around[61] = new[] { 60 };
        var regions = new WorldGround.Region[7];
        regions[1] = new WorldGround.Region { Wealth = 900f * scale, Urban = 0.8f, Lit = 1f };
        regions[2] = new WorldGround.Region { Wealth = 900f * scale, Urban = 0.8f, Lit = 1f };
        regions[3] = new WorldGround.Region { Wealth = 30f * scale, Urban = 0.3f, Lit = 1f };
        regions[4] = new WorldGround.Region { Wealth = 900f * scale, Urban = 0.8f, Lit = (1f - damage) * (1f - damage) };
        regions[5] = new WorldGround.Region { Wealth = 0f, Urban = 0.02f, Lit = 1f };
        regions[6] = new WorldGround.Region { Wealth = 900f * scale, Urban = 0.8f, Lit = 1f };
        // Cities in provinces 5, 25, 35 and 55, a quarter of a degree into each, and a second, lesser
        // one in province 5; a city off the map and one in the sea are nobody's.
        var cities = new[] { 5, 25, 35, 55, 0, 61, 5 };
        return (toState, around, cities, cities.Select(_ => 10f).ToArray(), new[] { 5.25f, 25.25f, 35.25f, 55.25f, 0f, 61f, 5.75f }, regions);
    }

    private static (float Latitude, float Longitude) Centre(int province) => (10f, province + 0.5f);

    private static byte[] Lit(float damage = 0.5f, float scale = 1f, bool centres = true)
    {
        var (toState, around, cities, latitudes, longitudes, regions) = World(damage, scale);
        var table = new byte[WorldGround.Side * WorldGround.Side * 4];
        for (var i = 0; i < table.Length; i++) table[i] = 77;
        WorldGround.Lights(toState, around, cities, latitudes, longitudes, centres ? Centre : null, regions, table);
        return table;
    }

    private static void TheLampsSayWhatTheWorldIs()
    {
        var table = Lit();
        int Fields(int province) => table[province * 4];
        int City(int province) => table[province * 4 + 3];
        (byte, byte) Place(int province) => (table[province * 4 + 1], table[province * 4 + 2]);
        Check(City(5) > Fields(5) * 2 && Fields(5) > 0 && Enumerable.Range(1, 10).All(p => Fields(p) == Fields(5)),
            $"a region's city burns brighter than its fields, which are lit alike in every province ({City(5)} against {Fields(5)})");
        Check(Place(5) == WorldGround.Place(10f, 5.25f) && Place(5) != WorldGround.Place(10f, 5.75f), "a province is placed by the first of its cities");
        Check(City(4) == City(5) && City(6) == City(5) && Place(4) == Place(5) && Place(6) == Place(5) && City(3) == 0 && City(7) == 0,
            "the provinces beside a city are lit by that city, standing where it stands, and no province further off is");
        // The second region has no city on the map: its townspeople's light goes to the towns nobody named.
        static bool Unnamed(int p) => ((uint)p * 2654435761u >> 16) % WorldGround.UnnamedTownEvery == 0;
        var unnamed = Enumerable.Range(11, 10).Where(Unnamed).ToArray();
        var fields = Enumerable.Range(11, 10).Where(p => !Unnamed(p) && !Unnamed(p - 1) && !Unnamed(p + 1)).ToArray();
        Check(unnamed.Length > 0 && fields.Length > 0 && unnamed.All(p => City(p) > Fields(p) * 2 && City(p) <= City(5) && Place(p) == WorldGround.Place(10f, p + 0.5f)) &&
              fields.All(p => City(p) == 0 && Fields(p) == Fields(1)),
            $"a region with no city on the map has towns nobody named, always the same ones, at the middle of their provinces ({unnamed.Length} of ten, {City(unnamed[0])})");
        Check(Enumerable.Range(1, 60_000).Count(Unnamed) is > 9_000 and < 11_000, "about one province in six of such a region is a town");
        var plain = Lit(centres: false);
        Check(Enumerable.Range(11, 10).All(p => plain[p * 4 + 3] == 0 && plain[p * 4] > Fields(1)) && plain[5 * 4 + 3] == City(5),
            "where nobody can say where a province's middle is no town is made up, and the region's townspeople are lit with its fields");
        Check(City(25) < City(5) && City(25) > 0 && Fields(21) < Fields(1) && Fields(21) > 0, $"a poor region is dimmer in town and out of it ({City(25)} and {Fields(21)})");
        Check(Enumerable.Range(41, 10).All(p => Fields(p) == 0 && City(p) == 0), "a region that makes nothing is dark");
        Check(new[] { 0, 61, 62, 40_000 }.All(p => table.AsSpan(p * 4, 4).SequenceEqual(new byte[4])), "the sea and the rows no province has are dark, all four bytes");
        Check(City(5) <= 255 && City(55) == City(5) && Fields(55) == Fields(5), $"two regions alike are lit alike ({City(5)})");
        var richer = Lit(scale: 1000f);
        Check(richer.SequenceEqual(table), "a world a thousand times richer in its own money looks the same: brightness is against the world's average province");
        // One region, six provinces, three cities in the catalogue's order: the first has the most.
        var order = new byte[WorldGround.Side * WorldGround.Side * 4];
        var one = new[] { default, new WorldGround.Region { Wealth = 600f, Urban = 0.5f, Lit = 1f } };
        WorldGround.Lights(new ushort[] { 0, 1, 1, 1, 1, 1, 1 }, null, new[] { 2, 6, 4 }, new float[3], new float[3], null, one, order);
        Check(order[2 * 4 + 3] > order[6 * 4 + 3] && order[6 * 4 + 3] > order[4 * 4 + 3] && order[4 * 4 + 3] > order[1 * 4] && order[1 * 4 + 3] == 0 &&
              order[1 * 4] == order[2 * 4] && order[1 * 4] > 0,
            $"a region's first city has the largest share of its light, the next half as much, the third a third ({order[2 * 4 + 3]}, {order[6 * 4 + 3]}, {order[4 * 4 + 3]}; fields {order[1 * 4]})");
        Check(WorldGround.CountrysideKeeps is > 0f and < 1f, "and a field burns less than a street does");
        bool refused = false, unplaced = false;
        try { var (s, n, c, a, o, r) = World(); WorldGround.Lights(s, n, c, a, o, Centre, r, new byte[100]); } catch (ArgumentException) { refused = true; }
        try { var (s, n, c, a, o, r) = World(); WorldGround.Lights(s, n, c, a[..3], o, Centre, r, new byte[WorldGround.Side * WorldGround.Side * 4]); } catch (ArgumentException) { unplaced = true; }
        Check(refused && unplaced, "a table of another size is refused, and so are cities without a place");
    }

    private static void WarPutsThemOut()
    {
        byte[] whole = Lit(damage: 0f), half = Lit(damage: 0.5f), gone = Lit(damage: 1f);
        Check(whole[35 * 4 + 3] == whole[5 * 4 + 3] && whole[31 * 4] == whole[1 * 4], "an untouched region is lit as its twin is");
        Check(half[35 * 4 + 3] > 0 && Math.Abs(half[35 * 4 + 3] - whole[35 * 4 + 3] * 0.25) <= 1.0 && Math.Abs(half[31 * 4] - whole[31 * 4] * 0.25) <= 1.0 &&
              half[34 * 4 + 3] == half[35 * 4 + 3],
            $"a region half wrecked keeps a quarter of its light, city, suburbs and fields ({whole[35 * 4 + 3]} -> {half[35 * 4 + 3]})");
        Check(Enumerable.Range(31, 10).All(p => gone[p * 4] == 0 && gone[p * 4 + 3] == 0), "a region wholly wrecked is dark");
        Check(half[5 * 4 + 3] == whole[5 * 4 + 3] && half[25 * 4 + 3] == whole[25 * 4 + 3] && half[1 * 4] == whole[1 * 4], "and its neighbours burn on");
        // A city on a border: its light crosses it, as far as the darker side lets it.
        byte[] Border(float cityLit, float besideLit)
        {
            var table = new byte[WorldGround.Side * WorldGround.Side * 4];
            WorldGround.Lights(new ushort[] { 0, 1, 2 }, new[] { Array.Empty<int>(), new[] { 2 }, new[] { 1 } }, new[] { 1 }, new[] { 10f }, new[] { 1.2f }, Centre,
                new[] { default, new WorldGround.Region { Wealth = 500f, Urban = 0.9f, Lit = cityLit }, new WorldGround.Region { Wealth = 5f, Urban = 0.9f, Lit = besideLit } }, table);
            return table;
        }
        byte[] peace = Border(1f, 1f), besideWrecked = Border(1f, 0.25f), cityWrecked = Border(0f, 1f);
        Check(peace[2 * 4 + 3] == peace[1 * 4 + 3] && peace[1 * 4 + 3] > 60 && Math.Abs(besideWrecked[2 * 4 + 3] - peace[1 * 4 + 3] * 0.25) <= 1.0 &&
              besideWrecked[1 * 4 + 3] == peace[1 * 4 + 3] && cityWrecked[2 * 4 + 3] == 0 && cityWrecked[1 * 4 + 3] == 0,
            "a city lights the province across the border as far as the darker of the two regions allows, and a dark city lights nobody");
    }

    private static void ACityStandsWhereTheTableSaysItDoes()
    {
        var full = Source("game", "shaders", "globe_map.gdshader");
        Check(full.Contains("vec2 to_city = fract(UV * vec2(128.0, 64.0) - (world.gb * 0.99609375 + 0.001953125) + 0.5) - 0.5;", StringComparison.Ordinal) &&
              full.Contains("float km = length(to_city * vec2(sun_cos, 1.0)) * 312.7;", StringComparison.Ordinal) &&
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
        Check(full.Contains("float town_km = 3.0 + 9.0 * world.a;", StringComparison.Ordinal) &&
              full.Contains("city = world.a * exp(-km * km / (town_km * town_km * 6.0));", StringComparison.Ordinal) &&
              full.Contains("float seen_km = clamp(town_km, pixel_km * 1.3, pixel_km * 2.2);", StringComparison.Ordinal) &&
              full.Contains("float pixel_km = span * 40030.0;", StringComparison.Ordinal),
            "a city's streets reach three to twelve kilometres, its suburbs two and a half times that, and from far away it is a point between one and two pixels across, never a glow wide enough to be cut by its province's edge");
        Check((3.0 + 9.0) * Math.Sqrt(6.0) * 2.5 < WorldGround.TileKilometres / 2, "which is well inside half a tile, so no city is ever seen twice");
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
        Check(block.Contains("if (night > 0.001) {", StringComparison.Ordinal) && block.Contains("if (world.r + world.a > 0.004) {", StringComparison.Ordinal) &&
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
        Check(block.Contains("float burn = (world.r * world.r * 0.25 + city_seen) * (1.0 - towns) + lamps * (0.25 + 0.55 * lit);", StringComparison.Ordinal) &&
              block.Contains("float share = max(world.r * world.r * 0.6, city);", StringComparison.Ordinal) && !full.Contains("city_core", StringComparison.Ordinal),
            "once the lamps show there is no wash over a province and no glow round a city: either ends at the province's edge and draws it. The city is its lamps, every cell of its middle lit");
        var brightest = Regex.Match(block, @"\* burn \* night \* political\.a \* ([\d.]+);");
        Check(brightest.Success && double.Parse(brightest.Groups[1].Value, CultureInfo.InvariantCulture) * (0.25 + 0.55) <= 0.8 &&
              full.Contains("uniform vec3 night_tint = vec3(0.46, 0.52, 0.66);", StringComparison.Ordinal) &&
              Source("Scripts", "gfx", "GlobeWorldGround.cs").Contains("new Vector3(0.46f, 0.52f, 0.66f)", StringComparison.Ordinal),
            "the lamps stay under the map's own colours and the night keeps half of the day's: the layer is there to be noticed, not to be read first");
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
        Check(layer == PackedMapShader.Lookups.Count - 1 && layer == 12 && PackedMapShader.Layer(PackedMapShader.Lookups, "fog_visibility") == 11,
            "the world's table is the thirteenth layer of the lookups, after every layer that was there");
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
                  code.Contains("uniform float world_lights = 0.0;", StringComparison.Ordinal),
                $"{name} reads the night from the lookups it already binds: twelve units stay twelve");
        var packed = PackedMapShader.Build(full);
        Check(packed.Contains("if (!OUTPUT_IS_SRGB && (layer < 1.5 || abs(layer - 3.0) < 0.5 || abs(layer - 5.0) < 0.5 || abs(layer - 6.0) < 0.5))", StringComparison.Ordinal),
            "and layer twelve is not among the colours the packed map decodes");
        var textures = Source("Scripts", "gfx", "GlobePackedTextures.cs");
        Check(textures.Contains("_packedLookups = CreateArray(lookup, PackedMapShader.Lookups.Count);", StringComparison.Ordinal) &&
              Source("Scripts", "MainMenuScene.cs").Contains("BuildDummyTextureArray(rgbaImg, PackedMapShader.Lookups.Count)", StringComparison.Ordinal),
            "the game and the menu make the array as deep as the list is long");
        Check(WorldGround.Side * WorldGround.Side * 4 == 262_144, "a quarter of a mebibyte on the card, and nothing else");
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
        Check(values.SequenceEqual(new[] { "night", "always", "off" }) && setting.GetProperty("default").GetString() == "night" &&
              setting.GetProperty("kind").GetString() == "choice" && labels.Length == 3,
            "the setting is a choice of three, and the night side is what a new player sees");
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
        Check(apply.Contains("case GlobePresentation.NightLightsSetting:\n                _globe?.ApplyNightLightsSetting();", StringComparison.Ordinal) &&
              frame.Contains("UpdateSky(skyDelta);\n            UpdateWorldGround(skyDelta);", StringComparison.Ordinal),
            "the switch works at once, and the night is moved only on a frame that is drawn");
        var anchored = game.IndexOf("EnsureCityAnchorsForMap();", StringComparison.Ordinal);
        Check(anchored > 0 && anchored < game.IndexOf("var cities = Math.Min(_cities.Count, _cityAnchors.Length);", StringComparison.Ordinal) &&
              game.Contains("&& ReferenceEquals(_worldCityMap, _cityAnchorMap))", StringComparison.Ordinal) &&
              game.Contains("var map = _cityAnchorMap ?? _campaign.ProvinceMap;", StringComparison.Ordinal),
            "the cities are stood on the map's provinces before the table is made, and it is made again if they are stood anew");
        Check(game.Contains("week == _worldWeek &&", StringComparison.Ordinal) && game.Contains("_worldTable.AsSpan().SequenceEqual(_worldUploaded)", StringComparison.Ordinal),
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
        Check(full.Contains("float river_spill = river_line.g > 0.0 ? flood_here * river_shown", StringComparison.Ordinal) &&
              full.Contains("inland_water = mix(inland_water, vec3(0.62, 0.70, 0.76), ice_here * 0.75);", StringComparison.Ordinal),
            "a river in flood is wider and stands on its meadows; a lake in winter is ice");
        var wrapped = MapColorSpaceShader.Build(full);
        foreach (var (name, code) in new[]
                 {
                     ("the desktop's packed map", PackedMapShader.Build(full)),
                     ("a phone's map on the baked ground", PackedMapShader.Build(wrapped, holes: false, phone: true, phoneGround: true))
                 })
            Check(Regex.Matches(code, @"uniform\s+sampler\w+\s+").Count == PackedMapShader.TextureUnits && code.Contains("uniform vec4 world_season = vec4(0.0);", StringComparison.Ordinal) &&
                  Regex.Matches(code, @"\bworld_(season|frost)\b").Count == Regex.Matches(full, @"\bworld_(season|frost)\b").Count,
                $"{name} draws the seasons from numbers alone: no picture, no texture unit");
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
