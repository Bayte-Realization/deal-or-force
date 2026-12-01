using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

/// <summary>
/// The film of the map: the script (captions, pacing), the painter, the animated file and the job
/// that writes them. Everything the film puts on the disk is read back here by somebody else's
/// rules: the pictures by the game's PNG reader, the animation by a GIF reader written from the
/// format and not from the writer.
/// </summary>
public static class MapFilmTests
{
    static int _passed;

    static void Check(bool ok, string text)
    {
        if (!ok) throw new Exception("FAIL map film: " + text);
        _passed++;
        Console.WriteLine("PASS map film: " + text);
    }

    [TestSuite("--map-film-only", Order = 2912, IncludeInDefaultRun = true,
        Description = "The film of the map: captions, frames, the animated file, the job that writes them")]
    public static void Run()
    {
        _passed = 0;
        var language = Loc.Language;
        try
        {
            Loc.Language = "english";
            Animation();
            Colours();
            Painted();
            Scripted();
            Paced();
            Campaigns();
            Filmed();
            GivenUp();
            Words();
        }
        finally { Loc.Language = language; }
        Console.WriteLine("map film: " + _passed + " checks");
    }

    // ---- The animated file ----

    sealed record GifFrame(int X, int Y, int Width, int Height, int DelayCs, byte[] Shown);

    /// <summary>Reads a GIF as a player does: each frame laid over the last, and the whole picture after it.</summary>
    static (int Width, int Height, bool Loops, List<GifFrame> Frames) ReadGif(byte[] file)
    {
        var at = 0;
        int U8() => file[at++];
        int U16() { var value = file[at] | file[at + 1] << 8; at += 2; return value; }
        if (System.Text.Encoding.ASCII.GetString(file, 0, 6) != "GIF89a") throw new Exception("not a GIF89a");
        at = 6;
        int width = U16(), height = U16(), packed = U8();
        at += 2;
        if ((packed & 0x80) != 0) at += 3 << ((packed & 7) + 1);
        var canvas = new byte[width * height * 3];
        var frames = new List<GifFrame>();
        bool loops = false;
        int delay = 0, transparent = -1;
        while (true)
        {
            var block = U8();
            if (block == 0x3B) break;
            if (block == 0x21)
            {
                var label = U8();
                if (label == 0xF9)
                {
                    U8();
                    var flags = U8();
                    delay = U16();
                    var index = U8();
                    transparent = (flags & 1) != 0 ? index : -1;
                    if ((flags >> 2 & 7) != 1) throw new Exception("a frame is not left in place");
                    U8();
                    continue;
                }
                for (var size = U8(); size != 0; size = U8())
                {
                    if (label == 0xFF && size == 11) loops |= System.Text.Encoding.ASCII.GetString(file, at, 11) == "NETSCAPE2.0";
                    at += size;
                }
                continue;
            }
            if (block != 0x2C) throw new Exception("unknown block " + block + " at " + (at - 1));
            int x = U16(), y = U16(), wide = U16(), high = U16(), local = U8();
            if ((local & 0x80) == 0) throw new Exception("a frame without a palette");
            var colours = 1 << ((local & 7) + 1);
            var palette = file.AsSpan(at, colours * 3).ToArray();
            at += colours * 3;
            var depth = U8();
            var data = new MemoryStream();
            for (var size = U8(); size != 0; size = U8()) { data.Write(file, at, size); at += size; }
            var indices = Unpack(data.ToArray(), depth, wide * high);
            for (var row = 0; row < high; row++)
                for (var column = 0; column < wide; column++)
                {
                    var index = indices[row * wide + column];
                    if (index == transparent) continue;
                    Array.Copy(palette, index * 3, canvas, ((y + row) * width + x + column) * 3, 3);
                }
            frames.Add(new GifFrame(x, y, wide, high, delay, (byte[])canvas.Clone()));
        }
        if (at != file.Length) throw new Exception("bytes after the end");
        return (width, height, loops, frames);
    }

    static byte[] Unpack(byte[] data, int depth, int expected)
    {
        int clear = 1 << depth, end = clear + 1, size = depth + 1, bits = 0, held = 0, at = 0, previous = -1;
        var table = new List<byte[]>();
        void Reset()
        {
            table.Clear();
            for (var code = 0; code < clear; code++) table.Add(new[] { (byte)code });
            table.Add(null);
            table.Add(null);
            size = depth + 1;
            previous = -1;
        }
        Reset();
        var output = new List<byte>(expected);
        while (true)
        {
            while (held < size)
            {
                if (at >= data.Length) throw new Exception("the codes end before their end code");
                bits |= data[at++] << held;
                held += 8;
            }
            var code = bits & (1 << size) - 1;
            bits >>= size;
            held -= size;
            if (code == clear) { Reset(); continue; }
            if (code == end) break;
            byte[] run;
            if (previous < 0) run = table[code];
            else
            {
                var before = table[previous];
                run = code < table.Count ? table[code] : before.Append(before[0]).ToArray();
                if (table.Count < 4096) table.Add(before.Append(run[0]).ToArray());
                if (table.Count == 1 << size && size < 12) size++;
            }
            output.AddRange(run);
            previous = code;
        }
        if (output.Count != expected) throw new Exception($"{output.Count} pixels instead of {expected}");
        return output.ToArray();
    }

    static byte[] Film(int width, int height, IEnumerable<(byte[] Rgb, int Hold)> pictures, out int merged)
    {
        using var stream = new MemoryStream();
        var film = new GifFilm(stream, width, height);
        foreach (var (rgb, hold) in pictures) film.Add(rgb, hold);
        film.Finish();
        merged = film.ColoursMerged;
        return stream.ToArray();
    }

    static void Animation()
    {
        const int w = 97, h = 61;
        var random = new Random(1201);
        var pictures = new List<(byte[], int)>();
        var picture = new byte[w * h * 3];
        for (var frame = 0; frame < 12; frame++)
        {
            // Noise of a few colours first: the hardest thing for the code table, which fills and restarts.
            if (frame == 0)
                for (var pixel = 0; pixel < w * h; pixel++)
                {
                    var colour = random.Next(200);
                    (picture[pixel * 3], picture[pixel * 3 + 1], picture[pixel * 3 + 2]) = ((byte)colour, (byte)(255 - colour), (byte)(colour * 7));
                }
            else if (frame != 5)
                for (var spot = 0; spot < 40; spot++)
                {
                    var pixel = random.Next(20, 60) * w + random.Next(10, 50);
                    (picture[pixel * 3], picture[pixel * 3 + 1], picture[pixel * 3 + 2]) = ((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
                }
            pictures.Add(((byte[])picture.Clone(), 10 + frame));
        }
        var file = Film(w, h, pictures, out var merged);
        var (width, height, loops, frames) = ReadGif(file);
        Check(width == w && height == h && loops && frames.Count == 12, "the animation has its size, its frames and plays in a loop");
        Check(merged == 0 && frames.Select((frame, index) => frame.Shown.SequenceEqual(pictures[index].Item1)).All(same => same),
            "a player shows every frame byte for byte as it was drawn");
        Check(frames.Select((frame, index) => frame.DelayCs == 10 + index).All(same => same), "every frame is held as long as it was asked to be");
        Check(frames[0].Width == w && frames[0].Height == h && frames.Skip(1).All(frame => frame.Width <= 40 && frame.Height <= 40),
            "only the first frame is a whole picture");
        Check(frames[5].Width == 1 && frames[5].Height == 1, "a year in which nothing moved is one transparent pixel");

        // One colour and two: the smallest palettes the format knows.
        var flat = new byte[8 * 8 * 3];
        var dotted = (byte[])flat.Clone();
        dotted[30] = 255;
        Check(ReadGif(Film(8, 8, new[] { (flat, 5), (dotted, 5), (flat, 5) }, out _)).Frames.Select(f => f.Shown)
                .Zip(new[] { flat, dotted, flat }, (a, b) => a.SequenceEqual(b)).All(same => same),
            "a picture of one colour and a change of one pixel survive");

        // Long flat runs and sizes round the code table's steps, where an encoder is off by one if it is at all.
        var whole = true;
        foreach (var side in new[] { 1, 2, 3, 15, 16, 17, 31, 63, 64, 65, 127, 128, 129 })
        {
            var sample = new byte[side * 41 * 3];
            for (var pixel = 0; pixel < side * 41; pixel++) sample[pixel * 3] = (byte)(pixel % (side + 1) % 251);
            whole &= ReadGif(Film(side, 41, new[] { (sample, 3) }, out _)).Frames[0].Shown.SequenceEqual(sample);
        }
        Check(whole, "pictures of awkward sizes survive");
    }

    static void Colours()
    {
        const int w = 64, h = 64;
        var picture = new byte[w * h * 3];
        // Three hundred colours; the last hundred hold one pixel each and sit close to a common one.
        for (var pixel = 0; pixel < w * h; pixel++)
        {
            var colour = pixel < 100 ? 200 + pixel : pixel % 200;
            (picture[pixel * 3], picture[pixel * 3 + 1], picture[pixel * 3 + 2]) = colour < 200
                ? ((byte)colour, (byte)(colour * 3), (byte)60) : ((byte)(colour - 200), (byte)((colour - 200) * 3), (byte)61);
        }
        var frames = ReadGif(Film(w, h, new[] { (picture, 5) }, out var merged)).Frames;
        var worst = 0;
        for (var at = 0; at < picture.Length; at++) worst = Math.Max(worst, Math.Abs(picture[at] - frames[0].Shown[at]));
        Check(merged == 44 && worst <= 1, $"a frame with more colours than a palette gives the rarest their nearest neighbour (off by {worst})");
    }

    // ---- The picture ----

    /// <summary>Eight by four provinces, each a block of cells; the last column is water.</summary>
    static (ushort[] Cells, int Width, int Height) Blocks(int columns = 8, int rows = 4, int block = 8)
    {
        int width = columns * block, height = rows * block;
        var cells = new ushort[width * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++) cells[y * width + x] = (ushort)(1 + x / block + y / block * columns);
        return (cells, width, height);
    }

    sealed class BlockLettering : IMapFilmLettering
    {
        public readonly List<(string Text, MapFilmFace Face, int Pixels, int MaxWidth)> Asked = new();

        public MapFilmText Write(string text, MapFilmFace face, int pixels, int maxWidth)
        {
            if (string.IsNullOrEmpty(text)) return MapFilmText.Empty;
            Asked.Add((text, face, pixels, maxWidth));
            int width = Math.Clamp(text.Length * pixels / 2, 1, maxWidth), height = Math.Max(1, pixels);
            var ink = new byte[width * height];
            for (var at = 0; at < ink.Length; at++) ink[at] = (byte)(at % 5 == 0 ? 0 : 255);
            return new MapFilmText(width, height, ink);
        }
    }

    static uint Pixel(byte[] rgb, MapFilmLayout layout, int x, int y)
    {
        var at = (y * layout.Width + x) * 3;
        return (uint)(rgb[at] << 16 | rgb[at + 1] << 8 | rgb[at + 2]);
    }

    static void Painted()
    {
        var (cells, width, height) = Blocks();
        var layout = new MapFilmLayout(320, 180);
        Check(layout.MapHeight == 128 && new MapFilmLayout(1920, 1080).MapHeight == 768 && new MapFilmLayout(1280, 720).MapHeight == 512,
            "the map takes the width of the frame and leaves the words a plate below");
        var style = new MapFilmStyle();
        var colours = new Dictionary<int, uint> { [601] = 0xAA2211, [602] = 0x1122AA };
        bool Water(int province) => (province - 1) % 8 == 7;
        var painter = new MapFilmPainter(layout, style, cells, width, height, 32, Water, colours);
        var owners = new ushort[33];
        for (var province = 1; province <= 32; province++)
            owners[province] = Water(province) ? (ushort)0 : (ushort)((province - 1) % 8 < 4 ? 601 : 602);
        owners[1 + 8 + 2] = 0; // a province nobody holds
        var rgb = new byte[painter.PictureBytes];
        painter.Paint(owners, null, rgb);
        // Row 64 of 128 is 12 degrees north: the second row of provinces. A column is 40 pixels.
        Check(Pixel(rgb, layout, 60, 64) == 0xAA2211 && Pixel(rgb, layout, 220, 64) == 0x1122AA, "a country is painted in its own colour");
        Check(Pixel(rgb, layout, 300, 64) == style.Sea, "water is sea");
        Check(Pixel(rgb, layout, 100, 64) == MapFilmStyle.Nobody, "land nobody holds is grey");
        Check(Pixel(rgb, layout, 159, 100) == style.Border && Pixel(rgb, layout, 158, 100) == 0xAA2211 && Pixel(rgb, layout, 160, 100) == 0x1122AA,
            "two countries meet in one line of ink");
        Check(Pixel(rgb, layout, 279, 64) == 0x1122AA, "a shore is not a border");
        owners[1 + 24 + 1] = 602;
        painter.Paint(owners, null, rgb);
        Check(Pixel(rgb, layout, 60, 120) == 0x1122AA, "the next year is painted from the next owners");
        Check(Pixel(rgb, layout, 10, 170) == style.Plate && Pixel(rgb, layout, 300, 170) == style.Plate, "the plate under the map is clean");

        // A one-cell island between two pieces of sea: it does not go under.
        var sea = new ushort[64 * 32];
        Array.Fill(sea, (ushort)2);
        sea[16 * 64 + 20] = 1;
        var island = new MapFilmPainter(new MapFilmLayout(64, 36), style, sea, 64, 32, 2, p => p == 2, new Dictionary<int, uint>());
        Check(Enumerable.Range(0, 64 * new MapFilmLayout(64, 36).MapHeight).Any(at => island.ProvinceAt(at % 64, at / 64) == 1), "a small island stays on the map");

        var lettering = new BlockLettering();
        var shot = new MapFilmShot
        {
            Year = 2051, YearText = "2051", Countries = "Countries: 2", Heading = "Chapter 1: 2024–2049",
            Lines = new[] { "first", "second" }, News = new[] { "", "an event" }
        };
        var page = layout.Page(shot, lettering, style);
        painter.Paint(owners, page, rgb);
        var written = 0;
        var above = 0;
        for (var y = 0; y < layout.Height; y++)
            for (var x = 0; x < layout.Width; x++)
            {
                if (y < layout.MapHeight) { if (Pixel(rgb, layout, x, y) is 0xF2F0EC or 0xD4D1CA) above++; continue; }
                if (Pixel(rgb, layout, x, y) is 0xF2F0EC or 0xD4D1CA or 0x9E9A92) written++;
            }
        Check(written > 200 && above == 0, "the words are written on the plate and not over the map");
        Check(lettering.Asked.Count == 6 && lettering.Asked[0] is { Text: "2051", Face: MapFilmFace.Year } &&
              lettering.Asked.Any(a => a is { Text: "Chapter 1: 2024–2049", Face: MapFilmFace.Heading }),
            "the year, the countries, the chapter, its lines and the event are asked for, and an empty slot is not");
        foreach (var (wide, high) in new[] { (1280, 720), (1920, 1080) })
        {
            var full = new MapFilmLayout(wide, high);
            var asked = new BlockLettering();
            full.Page(shot, asked, style);
            Check(asked.Asked.All(a => a.Pixels >= 17 && a.MaxWidth > 200 && a.MaxWidth < wide),
                $"at {wide} no word is smaller than 17 pixels and none has more room than the frame");
        }
    }

    // ---- The script ----

    static MapFilmSource Source(MapTimeline timeline)
    {
        var source = new MapFilmSource { Timeline = timeline };
        string[] names = { "Alder", "Birch", "Cedar", "Dogwood", "Elm" };
        for (var index = 0; index < names.Length; index++)
        {
            source.Names[601 + index] = names[index];
            source.Colours[601 + index] = (uint)(0x203040 + index * 0x1A2B3C);
        }
        return source;
    }

    const int Provinces = 400;

    static ushort[] Quarters()
    {
        var owners = new ushort[Provinces + 1];
        for (var province = 1; province <= Provinces; province++) owners[province] = (ushort)(601 + (province - 1) / 100);
        return owners;
    }

    static void Scripted()
    {
        var timeline = new MapTimeline();
        var owners = Quarters();
        timeline.Step(owners, Provinces, 0, 2024);
        Check(MapFilmScript.Compose(Source(timeline)) is null, "one map is not a film");
        for (var province = 101; province <= 140; province++) owners[province] = 601;
        timeline.Step(owners, Provinces, 365, 2025);
        for (var province = 301; province <= 400; province++) owners[province] = 603;
        timeline.Step(owners, Provinces, 730, 2026);
        for (var year = 2027; year <= 2034; year++) timeline.Step(owners, Provinces, (year - 2024) * 365, year);
        for (var province = 1; province <= 30; province++) owners[province] = 605;
        for (var year = 2035; year <= 2040; year++) timeline.Step(owners, Provinces, (year - 2024) * 365, year);
        var source = Source(timeline);
        source.Chapters.Add(new MapFilmSource.Chapter(2024, 2026, "Chapter 1: 2024–2026", new[] { "one", "", "two", "three" }));
        source.Wars.Add(new MapFilmSource.War("the Orchard war", 2029, false, 400_000f, 63));
        source.Wars.Add(new MapFilmSource.War("a war long before", 1990, false, 400_000f, 63));
        var script = MapFilmScript.Compose(source);
        Check(script is not null && script.Shots.Count == 17 && script.FirstYear == 2024 && script.LastYear == 2040, "a frame for the first map and for each year after it");
        Check(script.Shots.Select(shot => shot.YearText).SequenceEqual(Enumerable.Range(2024, 17).Select(year => year.ToString())), "every frame says its year");
        Check(script.Shots.Select(shot => shot.Countries).SequenceEqual(Enumerable.Range(2024, 17).Select(year => year < 2026 || year >= 2035 ? "Countries: 4" : "Countries: 3")),
            "every frame counts its countries: one gone, one born");
        var news = script.Shots.SelectMany(shot => shot.News).Where(line => line.Length > 0).Distinct().ToArray();
        Check(news.Contains("2024: Alder takes 40 provinces of Birch."), "the year's largest gain is told with the year it happened in");
        Check(news.Contains("2025: Dogwood is gone from the map; most of its land went to Cedar."), "a country gone is told, with who holds its land");
        Check(news.Contains("2034: Elm appears on the map."), "a new country is told");
        Check(news.Contains("2029: war begins – the Orchard war.") && !news.Any(line => line.Contains("long before")), "a war is told in its year, and only inside the record");
        Check(script.Shots.Take(3).All(shot => shot.Heading == "Chapter 1: 2024–2026" && shot.Lines.SequenceEqual(new[] { "one", "two" })) &&
              script.Shots[3].Heading.Length == 0 && script.Shots[3].Lines.Length == 0,
            "a chapter stands over the years it covers, with two of its lines");
        Check(script.Shots[0].HoldCs > script.Shots[1].HoldCs && script.Shots[2].HoldCs > script.Shots[1].HoldCs && script.Shots[3].HoldCs == script.Shots[1].HoldCs && script.Shots[^1].HoldCs > script.Shots[2].HoldCs,
            "the first frame, the end of a chapter and the last frame are held longer");
        var again = MapFilmScript.Compose(source);
        Check(script.Shots.Zip(again.Shots, (a, b) => a.News.SequenceEqual(b.News) && a.HoldCs == b.HoldCs).All(same => same), "the same record makes the same film");
    }

    static void Paced()
    {
        var timeline = new MapTimeline();
        var owners = Quarters();
        timeline.Step(owners, Provinces, 0, 2024);
        var random = new Random(77);
        for (var year = 1; year <= 300; year++)
        {
            // A restless world: every year somebody takes something.
            var from = 1 + random.Next(Provinces - 40);
            var to = (ushort)(601 + random.Next(5));
            for (var province = from; province < from + 14 + random.Next(24); province++) owners[province] = to;
            timeline.Step(owners, Provinces, year * 365, 2024 + year);
        }
        var source = Source(timeline);
        for (var chapter = 0; chapter < 12; chapter++)
            source.Chapters.Add(new MapFilmSource.Chapter(2024 + chapter * 25, 2049 + chapter * 25, "Chapter " + (chapter + 1), new[] { "a", "b" }));
        var script = MapFilmScript.Compose(source);
        var seconds = script.Shots.Sum(shot => shot.HoldCs) / 100.0;
        Check(script.Shots.Count == 301 && seconds is > 60 and < 120, $"three hundred years make a film of {seconds:0} seconds");
        // How long each line stays readable in each slot, by the clock of the film.
        var shortest = int.MaxValue;
        var told = 0;
        for (var slot = 0; slot < MapFilmScript.NewsSlots; slot++)
            for (var index = 0; index < script.Shots.Count;)
            {
                var line = script.Shots[index].News[slot];
                var held = 0;
                var start = index;
                while (index < script.Shots.Count && script.Shots[index].News[slot] == line) held += script.Shots[index++].HoldCs;
                if (line.Length == 0 || index == script.Shots.Count) continue;
                told++;
                shortest = Math.Min(shortest, held);
                if (start == index) break;
            }
        Check(shortest >= MapFilmScript.ReadCs && told > 25, $"an event stays up at least {shortest / 100.0:0.0} seconds ({told} events told)");
        Check(script.Shots.Select(shot => shot.Heading).Distinct().Count() == 12, "twelve chapters caption three hundred years");
        Check(MapFilmScript.ShotCs(5) == 120 && MapFilmScript.ShotCs(301) == 19 && MapFilmScript.ShotCs(1001) == 12, "a short record is slowed down and a long one sped up");
        Check(MapFilmScript.WarScore(1_000_000f, 0) == 100 && MapFilmScript.WarScore(0f, 10) == 5 && MapFilmScript.WarScore(-5f, -5) == 0,
            "a war is weighed by its losses and by the land it moved");
    }

    // ---- The campaign ----

    static Campaign World(out ProvinceTopology map)
    {
        var c = new Campaign(20261201) { ScenarioId = "map_film" };
        string[] names = { "Alder", "Birch", "Cedar" };
        for (var id = 0; id < names.Length; id++)
            c.AddNation(new Nation { Tag = "MF" + id, Name = names[id], MapIndex = 701 + id, Gdp = 100f, Population = 1_000_000, Color = id == 0 ? "#aa2211" : "#1122aa" });
        const int side = 16;
        int[] holders = { 0, 1, 2, 0, 1, 2, 0, 1 };
        for (var index = 0; index < holders.Length; index++)
            c.States.Add(new ScenarioState
            {
                Id = "film_region_" + index, Name = "Region " + index, NationId = c.Nations[holders[index]].Tag,
                MapIndex = 2101 + index, NationMapIndex = c.Nations[holders[index]].MapIndex, Population = 100_000
            });
        c.InvalidateStateIndex();
        var regions = new ushort[holders.Length * side * side * 4];
        var nations = new ushort[regions.Length];
        for (var cell = 0; cell < regions.Length; cell++)
        {
            var region = cell % (holders.Length * side) / side;
            regions[cell] = (ushort)c.States[region].MapIndex;
            nations[cell] = (ushort)c.States[region].NationMapIndex;
        }
        map = ProvinceTopology.Build(regions, nations, holders.Length * side, side * 4, _ => false);
        c.AttachProvinceTopology(map);
        for (var province = 1; province <= map.ProvinceCount; province++)
            for (var region = 0; region < holders.Length; region++)
                if (map.ProvinceToState[province] == c.States[region].MapIndex)
                    map.ProvinceToNation[province] = (ushort)c.Nations[holders[region]].MapIndex;
        return c;
    }

    static void Campaigns()
    {
        var c = World(out var map);
        Check(!MapFilmSource.Ready(c) && MapFilmSource.Take(c) is null, "a new campaign has nothing to film");
        c.MapTimeline.Step(map.ProvinceToNation, map.ProvinceCount, 0, c.Date.Year);
        Check(!MapFilmSource.Ready(c), "nor has one in its first year");
        for (var province = 1; province <= map.ProvinceCount; province++)
            if (map.ProvinceToNation[province] == 702 && map.ProvinceToState[province] == 2102) map.ProvinceToNation[province] = 701;
        c.MapTimeline.Step(map.ProvinceToNation, map.ProvinceCount, 366, c.Date.Year + 1);
        c.Wars.Add(new StrategicWar { Id = 1, Name = "Orchard war", AttackerId = 0, DefenderId = 1, StartedDay = 10, AttackerLosses = 900_000f });
        c.Wars.Add(new StrategicWar { Id = 2, Name = "Paper war", AttackerId = 1, DefenderId = 2, StartedDay = 10 });
        var hash = CampaignFingerprint.Of(c);
        var lines = c.Chronicle.Entries.Count;
        var source = MapFilmSource.Take(c);
        Check(source is not null && source.ShotCount == 2 && source.Names[701] == "Alder" && source.Colours[701] == 0xAA2211,
            "the film takes the names and colours of the countries");
        Check(source.Wars.Count == 1 && source.Wars[0].Score > 90, "a war nobody died in is not told");
        var script = MapFilmScript.Compose(source);
        Check(script.Shots.Count == 2, "and makes a script of them");
        Check(CampaignFingerprint.Of(c) == hash && c.Chronicle.Entries.Count == lines, "reading for a film changes nothing in the world");
        Check(MapFilmStyle.Rgb("#A1b2C3", 1) == 0xA1B2C3 && MapFilmStyle.Rgb("#A1b2C3FF", 1) == 0xA1B2C3 && MapFilmStyle.Rgb("red", 7) == 7 && MapFilmStyle.Rgb(null, 7) == 7,
            "a colour is read, and what is not a colour is not");
    }

    static string Scratch(string name)
    {
        var folder = Path.Combine(Path.GetTempPath(), "dof-map-film-" + Guid.NewGuid().ToString("N")[..8], name);
        return folder;
    }

    /// <summary>A restless record on a small world: thirty years, or three hundred.</summary>
    static (MapFilmScript Script, ProvinceTopology Map) Record(int years)
    {
        var c = World(out var map);
        var owners = (ushort[])map.ProvinceToNation.Clone();
        c.MapTimeline.Step(owners, map.ProvinceCount, 0, 2024);
        var random = new Random(5);
        for (var year = 1; year <= years; year++)
        {
            var state = 2101 + random.Next(8);
            var to = (ushort)(701 + random.Next(3));
            if (year % 3 == 0)
                for (var province = 1; province <= map.ProvinceCount; province++)
                    if (map.ProvinceToState[province] == state) owners[province] = to;
            c.MapTimeline.Step(owners, map.ProvinceCount, year * 365, 2024 + year);
        }
        return (MapFilmScript.Compose(MapFilmSource.Take(c)), map);
    }

    static void Filmed()
    {
        var (script, map) = Record(300);
        var folder = Scratch("2024-2324");
        try
        {
            GC.Collect();
            var before = GC.GetTotalMemory(true);
            var most = 0L;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            using (var job = new MapFilmJob(script, map, folder, 640, 360, new MapFilmStyle(), hideFrames: true))
            {
                Check(job.ShotCount == 301 && !job.Complete && File.Exists(job.AnimationPath + ".part") && !File.Exists(job.AnimationPath),
                    "an unfinished animation goes by another name");
                var lettering = new BlockLettering();
                while (!job.Complete)
                {
                    foreach (var page in job.NextPages(lettering, 3)) job.Step(page);
                    if (job.Done % 60 == 0) most = Math.Max(most, GC.GetTotalMemory(true) - before);
                }
                job.Finish();
                Check(File.Exists(job.AnimationPath) && !File.Exists(job.AnimationPath + ".part"), "a finished one gets its name");
            }
            var pictures = Directory.GetFiles(Path.Combine(folder, MapFilmJob.FramesFolder), "*.png").Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            Check(pictures.Length == 301 && pictures[0] == "frame_0001.png" && pictures[^1] == "frame_0301.png", "three hundred and one numbered pictures");
            Check(File.Exists(Path.Combine(folder, MapFilmJob.FramesFolder, ".nomedia")), "a phone's gallery is asked to leave them alone");
            Check(most < 12_000_000, $"the film holds {most / 1e6:0.0} MB while it is made, not the {301 * 640 * 360 * 3 / 1e6:0} MB of its frames");
            var gif = ReadGif(File.ReadAllBytes(Path.Combine(folder, MapFilmJob.AnimationName)));
            Check(gif.Frames.Count == 301 && gif.Width == 640 && gif.Height == 360, "the animation has a frame for each of them");
            var same = true;
            foreach (var index in new[] { 0, 1, 150, 299, 300 })
                same &= DataMapPng.LoadRgb(Path.Combine(folder, MapFilmJob.FramesFolder, MapFilmJob.FrameName(index))).Pixels.SequenceEqual(gif.Frames[index].Shown);
            Check(same, "and shows the same pictures");
            Check(gif.Frames.Select((frame, index) => frame.DelayCs == script.Shots[index].HoldCs).All(one => one), "at the pace of the script");
            Console.WriteLine($"map film: 301 frames of 640x360 in {watch.ElapsedMilliseconds} ms, animation {new FileInfo(Path.Combine(folder, MapFilmJob.AnimationName)).Length / 1024} KB, " +
                              $"pictures {Directory.GetFiles(Path.Combine(folder, MapFilmJob.FramesFolder)).Sum(path => new FileInfo(path).Length) / 1024} KB");
        }
        finally { Clean(folder); }
    }

    static void GivenUp()
    {
        var (script, map) = Record(30);
        var folder = Scratch("stopped");
        try
        {
            var job = new MapFilmJob(script, map, folder, 320, 180, new MapFilmStyle());
            var lettering = new BlockLettering();
            for (var frame = 0; frame < 5; frame++) job.Step(job.NextPages(lettering)[0]);
            Check(Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length == 6, "five frames and the animation are on the disk");
            job.Abandon();
            Check(!Directory.Exists(folder), "a film given up takes everything it wrote back");
            job.Step(null);
            Check(job.Done == 5 && !Directory.Exists(folder), "and writes nothing more");

            job = new MapFilmJob(script, map, folder, 320, 180, new MapFilmStyle());
            job.Step(job.NextPages(lettering)[0]);
            File.WriteAllText(Path.Combine(folder, "mine.txt"), "not the film's");
            job.Abandon();
            Check(File.Exists(Path.Combine(folder, "mine.txt")) && Directory.GetFileSystemEntries(folder).Length == 1, "what somebody else put there stays");
        }
        finally { Clean(folder); }
    }

    static void Clean(string folder)
    {
        try { Directory.Delete(Path.GetDirectoryName(folder)!, true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or DirectoryNotFoundException) { }
    }

    static void Words()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "project.godot"))) root = Path.GetDirectoryName(root);
        Check(root is not null, "the project is found");
        Dictionary<string, string> Table(string language, string name) =>
            System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
                File.ReadAllText(Path.Combine(root, "game", "localization", language, name)),
                new System.Text.Json.JsonSerializerOptions { ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip });
        foreach (var name in new[] { "341_map_film.json", "342_while_away.json" })
        {
            var english = Table("english", name);
            var russian = Table("russian", name);
            Check(english.Keys.OrderBy(key => key).SequenceEqual(russian.Keys.OrderBy(key => key)), name + " says the same things in both languages");
            var dropped = english.Keys.Where(key => Enumerable.Range(0, 5).Any(hole => english[key].Contains("{" + hole + "}") != russian[key].Contains("{" + hole + "}"))).ToArray();
            Check(dropped.Length == 0, name + " keeps every number and name" + string.Join(", ", dropped));
        }
        var film = Table("english", "341_map_film.json");
        var source = string.Join("\n", Directory.GetFiles(Path.Combine(root, "Scripts", "Simulation", "Film"), "*.cs")
            .Append(Path.Combine(root, "Scripts", "ui", "MapFilmUI.cs")).Append(Path.Combine(root, "Scripts", "ui", "Shell", "ShellFilmButton.cs"))
            .Append(Path.Combine(root, "Scripts", "ui", "StrategicReportsUI.cs")).Select(File.ReadAllText));
        var used = System.Text.RegularExpressions.Regex.Matches(source, "\"(film\\.[a-z_]+)\"").Select(match => match.Groups[1].Value).Distinct().ToArray();
        Check(used.Length > 15 && used.All(film.ContainsKey) && film.Keys.All(used.Contains), "every word of the film is used, and every word used is written");
        Loc.Language = "russian";
        Check(Loc.Format("film.gone_to", "2051", "Германия", "Польша") == "2051: с карты исчезает Германия. Большую часть земли получает Польша.", "the captions speak Russian");
        Loc.Language = "english";
        var folders = GameFolders.For(Path.Combine(Path.GetTempPath(), "documents"));
        Check(folders.Films == Path.Combine(folders.Root, "films"), "films lie in the game's folder");
    }
}
