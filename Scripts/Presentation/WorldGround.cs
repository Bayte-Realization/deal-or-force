using System;
using System.Collections.Generic;
using DealOrForce.Simulation;

namespace DealOrForce;

/// <summary>
/// The world's state, written on its ground: a few rows of four bytes to a province, read by the map
/// shader through <see cref="Uniforms"/> (layers of the packed lookups on a phone, so no texture
/// unit is spent on them).
///
/// It is the night. A province's rows say how bright its fields burn and which cities light it -
/// its own and those near enough in the provinces round it, up to <see cref="Cities"/> of them:
/// where each stands (<see cref="Place"/>) and how bright it is. A city's glow is worked out from
/// its place, not from the province a pixel happens to be in, so it crosses a province's edge
/// without a seam, and the glows of an agglomeration add up. All of it is the wealth the simulation
/// already keeps - a region's share of its country's GDP, by what the region last made - laid over
/// the region: the townspeople's part on its cities, most on the first of them, the countryside's
/// part evenly and dimmer, and all of it put out by what a war has wrecked
/// (<see cref="ScenarioState.WarDamage"/>). Nothing here is saved and nothing here changes the world.
/// </summary>
public static class WorldGround
{
    public const string Uniform = "province_world";
    public const int Side = 256;

    /// <summary>How many cities a province's rows can name: the ones that light it most.</summary>
    public const int Cities = 4;

    /// <summary>
    /// The tables, one a row: the first holds the fields and the first city (red the fields, green
    /// and blue the city's place, alpha its brightness), each of the others one more city (red and
    /// green its place, blue its brightness). A province's cities stand in the order of their light
    /// on it, so the first row with no brightness ends the list.
    /// </summary>
    public static IReadOnlyList<string> Uniforms { get; } = Array.AsReadOnly(new[] { Uniform, "province_city2", "province_city3", "province_city4", "province_city5", "province_city6" }[..Cities]);

    /// <summary>How far a city's own streets glow, in kilometres, for a brightness of nought to one: the shader's core.</summary>
    public static float CoreKilometres(float brightness) => 2f + 5f * brightness;

    /// <summary>How far its halo reaches: its suburbs and the towns round it. The shader's own figure.</summary>
    public static float HaloKilometres(float brightness) => 7f + 26f * brightness;

    /// <summary>A province this many times as rich as the world's average one burns at full brightness.</summary>
    public const float FullAt = 64f;

    /// <summary>
    /// A city's place is kept as where it stands inside a tile, this many tiles round the world and
    /// half as many from pole to pole: a byte each way is 1.2 km, and a tile is 2.8 degrees, wider
    /// than any province and its neighbour together, so the nearest city by that reckoning is the city.
    /// </summary>
    public const int PlaceTiles = 128;

    /// <summary>A tile's side on the ground, in kilometres: 360 degrees of 111.19 km over <see cref="PlaceTiles"/>.</summary>
    public const float TileKilometres = 312.7f;

    /// <summary>What a unit of the countryside's wealth burns against a unit of a town's: fields are dark.</summary>
    public const float CountrysideKeeps = 0.3f;

    /// <summary>In a region with no city on the map, one province in this many is taken for a town nobody named.</summary>
    public const int UnnamedTownEvery = 6;

    /// <summary>Days after a battle in which a region keeps its lamps low, whatever is left standing.</summary>
    public const int BlackoutDays = 14;

    public const float BlackoutKeeps = 0.6f;

    /// <summary>One region as the night sees it.</summary>
    public struct Region
    {
        /// <summary>Its share of the country's GDP, in the country's own money.</summary>
        public float Wealth;

        /// <summary>The share of it that lives in towns.</summary>
        public float Urban;

        /// <summary>What the war has left of its light, 0 to 1.</summary>
        public float Lit;
    }

    /// <summary>
    /// Every region's wealth, townspeople and ruin, by map index. A country whose regions have all
    /// reported what they make is shared out by that; one that has not yet, by people - the same rule
    /// as the region card's own figure (<see cref="RegionalStatistics.EstimatedGdp"/>).
    /// </summary>
    public static Region[] Regions(IEnumerable<ScenarioState> states, IReadOnlyList<Nation> nations, int day, Region[] into = null)
    {
        var top = 0;
        foreach (var state in states) if (state is not null) top = Math.Max(top, state.MapIndex);
        var nationTop = 0;
        for (var i = 0; i < nations.Count; i++) nationTop = Math.Max(nationTop, nations[i].MapIndex);
        if (into is null || into.Length != top + 1) into = new Region[top + 1];
        else Array.Clear(into);

        var output = new double[nationTop + 1];
        var people = new double[nationTop + 1];
        var reported = new bool[nationTop + 1];
        Array.Fill(reported, true);
        foreach (var state in states)
        {
            if (state is null || (uint)state.NationMapIndex > (uint)nationTop) continue;
            var made = state.RegionalOutputValue;
            if (float.IsFinite(made) && made >= 0f) output[state.NationMapIndex] += made;
            else reported[state.NationMapIndex] = false;
            people[state.NationMapIndex] += Math.Max(0L, state.Population);
        }
        var gdp = new double[nationTop + 1];
        for (var i = 0; i < nations.Count; i++)
            if (nations[i].MapIndex >= 0 && float.IsFinite(nations[i].Gdp)) gdp[nations[i].MapIndex] = Math.Max(0f, nations[i].Gdp);

        foreach (var state in states)
        {
            if (state is null || state.MapIndex < 0 || (uint)state.NationMapIndex > (uint)nationTop) continue;
            var nation = state.NationMapIndex;
            var byOutput = reported[nation] && output[nation] > 0;
            var total = byOutput ? output[nation] : people[nation];
            var weight = byOutput ? state.RegionalOutputValue : Math.Max(0L, state.Population);
            var damage = float.IsFinite(state.WarDamage) ? Math.Clamp(state.WarDamage, 0f, 1f) : 0f;
            var lit = (1f - damage) * (1f - damage);
            if (damage > 0f && day - state.LastFoughtDay < BlackoutDays) lit *= BlackoutKeeps;
            into[state.MapIndex] = new Region
            {
                Wealth = total > 0 ? (float)(gdp[nation] * weight / total) : 0f,
                Urban = float.IsFinite(state.Urbanization) ? Math.Clamp(state.Urbanization, 0.02f, 1f) : 0.02f,
                Lit = lit
            };
        }
        return into;
    }

    /// <summary>Where a point stands inside its tile, a byte each way: the green and blue of a row.</summary>
    public static (byte X, byte Y) Place(float latitude, float longitude)
    {
        double u = (longitude + 180.0) / 360.0 * PlaceTiles, v = (90.0 - latitude) / 180.0 * (PlaceTiles / 2);
        return ((byte)Math.Min(255, (int)((u - Math.Floor(u)) * 256.0)), (byte)Math.Min(255, (int)((v - Math.Floor(v)) * 256.0)));
    }

    /// <summary>
    /// Kilometres from a point to the city a row places, by the map shader's own arithmetic, kept
    /// beside it so a test can hold the two together.
    /// </summary>
    public static float KilometresTo(float latitude, float longitude, byte placeX, byte placeY)
    {
        double u = (longitude + 180.0) / 360.0 * PlaceTiles - (placeX + 0.5) / 256.0 + 0.5;
        double v = (90.0 - latitude) / 180.0 * (PlaceTiles / 2) - (placeY + 0.5) / 256.0 + 0.5;
        double east = (u - Math.Floor(u) - 0.5) * Math.Cos(latitude * Math.PI / 180.0), south = v - Math.Floor(v) - 0.5;
        return (float)(Math.Sqrt(east * east + south * south) * TileKilometres);
    }

    /// <summary>Kilometres between two points near each other, as the shader reckons them: flat, the parallel shortened by the latitude.</summary>
    public static float Kilometres(float latitude, float longitude, float otherLatitude, float otherLongitude)
    {
        double east = otherLongitude - longitude;
        if (east > 180.0) east -= 360.0;
        if (east < -180.0) east += 360.0;
        east *= Math.Cos((latitude + otherLatitude) * 0.5 * Math.PI / 180.0);
        double north = otherLatitude - latitude;
        return (float)(Math.Sqrt(east * east + north * north) * 111.19);
    }

    /// <summary>A pixel's width, in kilometres, from which a halo is drawn at its full strength: the view a light's reach is reckoned by.</summary>
    public const float FarPixel = 4f;

    /// <summary>How far from a city its light is still worth a row: past this a full city's halo is under a 255th.</summary>
    public const float ReachKilometres = 70f;

    /// <summary>
    /// Which lights reach which province, and from how far: the map's own geometry, worked out once
    /// for a map and its cities and kept while neither changes. A light is a city of the catalogue,
    /// or the middle of a province that would be a town nobody named (one province in
    /// <see cref="UnnamedTownEvery"/>, whether it is one decided later, by its region). The distance
    /// is from the light to the nearest cell of the province in the map's own raster, so a city by
    /// a border reaches across it exactly as far as its halo does, whatever the province's shape.
    /// </summary>
    public sealed class Reach
    {
        /// <summary>The province each light stands in, where it stands, and whether it is a town nobody named. Cities first, in the catalogue's order.</summary>
        public int[] Province = Array.Empty<int>();
        public float[] Latitude = Array.Empty<float>(), Longitude = Array.Empty<float>();
        public bool[] Unnamed = Array.Empty<bool>();
        public int Count;

        /// <summary>For a light, entries <c>Start[light]</c> to <c>Start[light + 1]</c>: a province its light reaches and the kilometres to it.</summary>
        internal int[] Start = new int[1], Reached = Array.Empty<int>();
        internal float[] Kilometres = Array.Empty<float>();

        public int Provinces { get; private set; }

        /// <summary>
        /// <paramref name="cellToProvince"/> is the map's raster, <paramref name="width"/> by
        /// <paramref name="height"/> cells over the whole world, 0 where no province is.
        /// <paramref name="centreOf"/> places the towns nobody named; without it there are none.
        /// </summary>
        public static Reach Of(ushort[] cellToProvince, int width, int height, int provinceCount, ReadOnlySpan<int> cityProvinces,
            ReadOnlySpan<float> cityLatitudes, ReadOnlySpan<float> cityLongitudes, Func<int, (float Latitude, float Longitude)> centreOf)
        {
            if (cellToProvince is null || width <= 0 || height <= 0 || cellToProvince.Length < width * height)
                throw new ArgumentException("The map's raster is width by height cells.", nameof(cellToProvince));
            if (cityLatitudes.Length < cityProvinces.Length || cityLongitudes.Length < cityProvinces.Length)
                throw new ArgumentException("Every city has a latitude and a longitude.", nameof(cityLatitudes));
            var provinces = Math.Min(provinceCount, Side * Side);
            var reach = new Reach();
            var room = cityProvinces.Length + (centreOf is null ? 0 : provinces / UnnamedTownEvery + 8);
            reach.Province = new int[room];
            reach.Latitude = new float[room];
            reach.Longitude = new float[room];
            reach.Unnamed = new bool[room];
            for (var city = 0; city < cityProvinces.Length; city++)
            {
                var p = cityProvinces[city];
                if (p <= 0 || p >= provinces) continue;
                (reach.Province[reach.Count], reach.Latitude[reach.Count], reach.Longitude[reach.Count]) = (p, cityLatitudes[city], cityLongitudes[city]);
                reach.Count++;
            }
            for (var p = 1; p < provinces && centreOf is not null && reach.Count < room; p++)
            {
                if (((uint)p * 2654435761u >> 16) % UnnamedTownEvery != 0) continue;
                var (latitude, longitude) = centreOf(p);
                (reach.Province[reach.Count], reach.Latitude[reach.Count], reach.Longitude[reach.Count], reach.Unnamed[reach.Count]) = (p, latitude, longitude, true);
                reach.Count++;
            }

            // Round every light, the cells within its reach: the nearest cell of each province found there.
            double cellDegrees = 360.0 / width, cellKilometres = cellDegrees * 111.19;
            var rows = (int)Math.Ceiling(ReachKilometres / (180.0 / height * 111.19)) + 1;
            var found = new List<(int Province, float Kilometres)>(reach.Count * 12);
            reach.Start = new int[reach.Count + 1];
            reach.Provinces = provinces;
            var seen = new int[64];
            var nearest = new float[64];
            for (var light = 0; light < reach.Count; light++)
            {
                float latitude = reach.Latitude[light], longitude = reach.Longitude[light];
                int cy = (int)((90.0 - latitude) / 180.0 * height), cx = (int)Math.Floor((longitude + 180.0) / 360.0 * width);
                var columns = (int)Math.Min(width / 2 - 1, Math.Ceiling(ReachKilometres / (cellKilometres * Math.Max(0.05, Math.Cos(latitude * Math.PI / 180.0)))) + 1);
                var count = 0;
                for (var y = Math.Max(0, cy - rows); y <= Math.Min(height - 1, cy + rows); y++)
                {
                    var cellLatitude = (float)(90.0 - (y + 0.5) * 180.0 / height);
                    for (var dx = -columns; dx <= columns; dx++)
                    {
                        var x = ((cx + dx) % width + width) % width;
                        var p = cellToProvince[y * width + x];
                        if (p == 0 || p >= provinces) continue;
                        // To the cell's nearest point, near enough: its middle, less half a cell.
                        var away = Math.Max(0f, WorldGround.Kilometres(latitude, longitude, cellLatitude, (float)(-180.0 + (x + 0.5) * cellDegrees)) - (float)(cellKilometres * 0.5));
                        if (away > ReachKilometres) continue;
                        var slot = Array.IndexOf(seen, p, 0, count);
                        if (slot < 0)
                        {
                            if (count == seen.Length) { Array.Resize(ref seen, count * 2); Array.Resize(ref nearest, count * 2); }
                            slot = count++;
                            seen[slot] = p;
                            nearest[slot] = away;
                        }
                        else if (away < nearest[slot]) nearest[slot] = away;
                    }
                }
                // Its own province is at its feet even where the raster's cells are too coarse to say so.
                var own = Array.IndexOf(seen, reach.Province[light], 0, count);
                if (own >= 0) nearest[own] = 0f;
                else found.Add((reach.Province[light], 0f));
                for (var i = 0; i < count; i++) found.Add((seen[i], nearest[i]));
                reach.Start[light + 1] = found.Count;
            }

            reach.Reached = new int[found.Count];
            reach.Kilometres = new float[found.Count];
            for (var i = 0; i < found.Count; i++) (reach.Reached[i], reach.Kilometres[i]) = found[i];
            return reach;
        }
    }

    /// <summary>
    /// Every province's rows in <paramref name="tables"/> (<see cref="Cities"/> tables of 256 by 256
    /// rows of four bytes, the row a province's number; see <see cref="Uniforms"/>). 0 is dark, 255
    /// as bright as a lamp gets. <paramref name="provinceToState"/> is the map's own, entry 0 unused
    /// and 0 for water. A region's cities share its townspeople's light in the catalogue's order,
    /// which is their own order of precedence: the first has the largest share, the second half as
    /// much, the third a third. A region with no city on the map has the towns nobody named.
    ///
    /// Then the lights are given their rows, the brightest first. A light is named by every province
    /// its glow reaches or by none: named on one side of a border and not on the other, its glow
    /// would stop at the border and draw it. Where a province's rows are full the light is left
    /// out everywhere - one more town inside the glow of <see cref="Cities"/> brighter ones.
    /// Returns how many lights were left out so.
    /// </summary>
    public static int Lights(Reach reach, ushort[] provinceToState, Region[] regions, byte[][] tables)
    {
        if (tables is null || tables.Length != Cities) throw new ArgumentException("The world's tables are as many as the cities a province names.", nameof(tables));
        foreach (var table in tables)
            if (table is null || table.Length < Side * Side * 4) throw new ArgumentException("A world table is 256 by 256 rows of four bytes.", nameof(tables));
        foreach (var table in tables) Array.Clear(table, 0, Side * Side * 4);
        var provinces = Math.Min(Math.Min(provinceToState.Length, Side * Side), reach.Provinces);
        var land = new int[regions.Length];
        var named = new int[regions.Length];
        var towns = new float[regions.Length];
        for (var p = 1; p < provinces; p++)
            if (provinceToState[p] > 0 && provinceToState[p] < regions.Length) land[provinceToState[p]]++;

        // Each light's share of its region's townspeople: a city's by its place in the catalogue, a
        // town nobody named a whole share, and only where the region has no city on the map.
        var share = new float[reach.Count];
        for (var pass = 0; pass < 2; pass++)
            for (var light = 0; light < reach.Count; light++)
            {
                if (reach.Unnamed[light] != (pass == 1) || reach.Province[light] >= provinces) continue;
                var region = provinceToState[reach.Province[light]];
                if (region == 0 || region >= regions.Length) continue;
                if (pass == 0) share[light] = 1f / ++named[region];
                else if (named[region] == 0) share[light] = 1f;
                towns[region] += share[light];
            }

        double wealth = 0, counted = 0;
        for (var r = 1; r < regions.Length; r++)
            if (land[r] > 0) { wealth += regions[r].Wealth; counted += land[r]; }
        var average = counted > 0 ? wealth / counted : 0;
        if (average <= 0) return 0;

        // How rich each province's fields and each light are against the average province, squeezed
        // for the eye - a city sixty times the average is as bright as a lamp gets - and put out by
        // the war in its own region.
        var scale = 1.0 / Math.Log(1.0 + 4.0 * FullAt);
        double Seen(double rich) => rich <= 0 ? 0 : Math.Min(1.0, Math.Log(1.0 + 4.0 * rich) * scale);
        var first = tables[0];
        for (var p = 1; p < provinces; p++)
        {
            var r = provinceToState[p];
            if (r == 0 || r >= regions.Length || land[r] == 0) continue;
            var region = regions[r];
            var fields = region.Wealth * (1.0 - region.Urban) * CountrysideKeeps / land[r] / average;
            // A region too small to have had a town picked for it keeps its townspeople everywhere in it.
            if (towns[r] <= 0f) fields += region.Wealth * region.Urban / land[r] / average;
            first[p * 4] = (byte)Math.Round(Seen(fields) * region.Lit * 255.0);
        }
        var bright = new float[reach.Count];
        for (var light = 0; light < reach.Count; light++)
        {
            if (share[light] <= 0f) continue;
            var r = provinceToState[reach.Province[light]];
            bright[light] = (float)(Seen(regions[r].Wealth * regions[r].Urban * share[light] / towns[r] / average) * regions[r].Lit);
        }

        // The brightest first: each takes a row in every province its glow reaches, or in none.
        var order = new int[reach.Count];
        var lit = 0;
        for (var light = 0; light < reach.Count; light++) if (bright[light] >= 0.5f / 255f) order[lit++] = light;
        Array.Sort(order, 0, lit, Comparer<int>.Create((a, b) => bright[b] != bright[a] ? bright[b].CompareTo(bright[a]) : a.CompareTo(b)));
        var rows = new byte[provinces];
        var leftOut = 0;
        for (var i = 0; i < lit; i++)
        {
            var light = order[i];
            var glow = (byte)Math.Round(bright[light] * 255.0);
            if (glow == 0) break;
            var room = true;
            for (var entry = reach.Start[light]; entry < reach.Start[light + 1] && room; entry++)
            {
                var p = reach.Reached[entry];
                if (p >= provinces || provinceToState[p] == 0 || provinceToState[p] >= regions.Length) continue;
                room = rows[p] < Cities || CityLight(reach.Kilometres[entry], bright[light], FarPixel).Glow < 1f / 255f;
            }
            if (!room) { leftOut++; continue; }
            var (x, y) = Place(reach.Latitude[light], reach.Longitude[light]);
            for (var entry = reach.Start[light]; entry < reach.Start[light + 1]; entry++)
            {
                var p = reach.Reached[entry];
                if (p >= provinces || provinceToState[p] == 0 || provinceToState[p] >= regions.Length) continue;
                if (CityLight(reach.Kilometres[entry], bright[light], FarPixel).Glow < 1f / 255f) continue;
                var row = tables[rows[p]];
                if (rows[p]++ == 0) (row[p * 4 + 1], row[p * 4 + 2], row[p * 4 + 3]) = (x, y, glow);
                else (row[p * 4], row[p * 4 + 1], row[p * 4 + 2], row[p * 4 + 3]) = (x, y, glow, 255);
            }
        }
        return leftOut;
    }

    /// <summary>
    /// A city's light at a point <paramref name="kilometres"/> from it, as the map shader draws it
    /// when a pixel is <paramref name="pixelKilometres"/> wide: a core as wide as its streets and a
    /// halo over its suburbs, neither ever narrower than the pixel allows, and <c>Lamps</c>, how
    /// thick its lamps stand there. Kept beside the shader so a test can hold the two together.
    /// </summary>
    public static (float Glow, float Lamps) CityLight(float kilometres, float brightness, float pixelKilometres)
    {
        float core = CoreKilometres(brightness), halo = HaloKilometres(brightness);
        float coreSeen = MathF.Max(core, pixelKilometres * 1.1f), haloSeen = MathF.Max(halo, pixelKilometres * 2.4f);
        var square = kilometres * kilometres;
        // Close in the halo is drawn at two fifths, in full from four kilometres to a pixel.
        var near = Math.Clamp((pixelKilometres - 0.6f) / 3.4f, 0f, 1f);
        var haloGain = 0.4f + 0.6f * near * near * (3f - 2f * near);
        // From far away a lesser town's core fades by its own brightness again: only great cities stand out.
        var far = Math.Clamp((pixelKilometres - 2f) / 10f, 0f, 1f);
        var farCore = 1f + (brightness - 1f) * far * far * (3f - 2f * far);
        var glow = brightness * (0.9f * farCore * MathF.Exp(-square / (coreSeen * coreSeen)) * (core / coreSeen) +
                                 0.32f * haloGain * MathF.Exp(-square / (haloSeen * haloSeen)) * (halo / haloSeen));
        return (glow, brightness * MathF.Exp(-square / (halo * halo)));
    }

    /// <summary>How the lights of several cities add up: each alone is itself, many together approach one and never pass it.</summary>
    public static float Together(float sum) => 1f - MathF.Exp(-sum);

    /// <summary>
    /// The season as the map draws it, each number nought to one, north and south of the equator.
    /// It is the simulation's own (<see cref="WaterConditions"/>), which is the calendar and the
    /// latitude and nothing saved: the winter that takes the roads, the rivers above their banks,
    /// the weeks of thaw between them, the lakes under ice. The latitude's part is done by the
    /// shader, per point; a test holds the two halves against the simulation's figures.
    /// </summary>
    public readonly record struct Season(float WinterNorth, float WinterSouth, float FloodNorth, float FloodSouth, float ThawNorth, float ThawSouth);

    public static Season SeasonOf(GameDate date)
    {
        static float Winter(GameDate date, bool south) => MathF.Max(0f, MathF.Cos(WaterConditions.MonthPhase(date, south ? 7f : 1f)));
        static float Flood(GameDate date, bool south) => MathF.Max(0f, MathF.Cos(WaterConditions.MonthPhase(date, south ? 10f : 4f)));
        static float Thaw(GameDate date, bool south)
        {
            // Between winter and the bright months, on the way out of winter only: where the date
            // plate says "The thaw" this is over a half, and it fades to nothing on either side.
            var phase = WaterConditions.MonthPhase(date, south ? 7f : 1f);
            var winter = MathF.Max(0f, MathF.Cos(phase));
            return MathF.Sin(phase) > 0f ? Math.Clamp((winter - 0.1f) / 0.2f, 0f, 1f) * Math.Clamp((0.7f - winter) / 0.2f, 0f, 1f) : 0f;
        }
        return new Season(Winter(date, false), Winter(date, true), Flood(date, false), Flood(date, true), Thaw(date, false), Thaw(date, true));
    }

    /// <summary>How much of a season's winter a latitude feels on its roads (the shader's season_roads).</summary>
    public static float RoadsWeight(float latitude) => Math.Clamp((MathF.Abs(latitude) - 23f) / 42f, 0f, 1f);

    /// <summary>How much of a season's high water a latitude's rivers carry (the shader's flood_here).</summary>
    public static float RiversWeight(float latitude) => Math.Clamp((MathF.Abs(latitude) - 15f) / 35f, 0f, 1f);

    /// <summary>How much of a season's winter a latitude's lakes freeze by (the shader's ice_here).</summary>
    public static float LakesWeight(float latitude) => Math.Clamp((MathF.Abs(latitude) - 35f) / 25f, 0f, 1f);

    /// <summary>How far north of the equator the sun stands at noon on a day of the year, in degrees.</summary>
    public static float Declination(int dayOfYear) => -23.44f * MathF.Cos(MathF.Tau * (dayOfYear + 10) / 365.25f);

    /// <summary>The day of the year a date falls on, near enough for the sun: 1 to 365.</summary>
    public static int DayOfYear(int month, int day) =>
        Math.Clamp((Math.Clamp(month, 1, 12) - 1) * 30 + (Math.Clamp(month, 1, 12) - 1) * 5 / 12 + Math.Clamp(day, 1, 31), 1, 365);

    /// <summary>
    /// Towards a point of the sky in the map shader's own frame (night_sun): x to longitude 0 on the
    /// equator, y to the north pole, z to 90 degrees east.
    /// </summary>
    public static (float X, float Y, float Z) Towards(float latitude, float longitude)
    {
        float lat = latitude * MathF.PI / 180f, lon = longitude * MathF.PI / 180f;
        return (MathF.Cos(lat) * MathF.Cos(lon), MathF.Sin(lat), MathF.Cos(lat) * MathF.Sin(lon));
    }

    /// <summary>
    /// How much of the night the map shader draws at a point, for the sun standing over
    /// <paramref name="sunLatitude"/>, <paramref name="sunLongitude"/>: the shader's own arithmetic,
    /// kept beside it so a test can hold the two together.
    /// </summary>
    public static float Night(float latitude, float longitude, float sunLatitude, float sunLongitude)
    {
        var (x, y, z) = Towards(latitude, longitude);
        var (sx, sy, sz) = Towards(sunLatitude, sunLongitude);
        var t = Math.Clamp((x * sx + y * sy + z * sz + 0.16f) / 0.26f, 0f, 1f);
        return 1f - t * t * (3f - 2f * t);
    }

    /// <summary>
    /// Where the night stands. It does not go by the campaign's clock: a day lasts a tenth of a second
    /// at the top speed and twelve at the lowest, and a shadow crossing the map that often is a
    /// strobe. It goes round the world once in <see cref="TurnSeconds"/> of a running game and stands
    /// still in a paused one, like the clouds; the season - which pole is dark - is the calendar's.
    /// </summary>
    public const float TurnSeconds = 240f;

    /// <summary>The longitude the sun stands over after <paramref name="seconds"/> of a running game, starting over <paramref name="from"/>: westwards, as it goes.</summary>
    public static float SunLongitude(float from, double seconds)
    {
        var at = (from - seconds / TurnSeconds * 360.0) % 360.0;
        if (at > 180.0) at -= 360.0;
        if (at <= -180.0) at += 360.0;
        return (float)at;
    }
}
