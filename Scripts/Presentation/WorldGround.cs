using System;
using System.Collections.Generic;
using DealOrForce.Simulation;

namespace DealOrForce;

/// <summary>
/// The world's state, written on its ground: one row of four bytes to a province, read by the map
/// shader through <see cref="Uniform"/> (a layer of the packed lookups on a phone, so no texture
/// unit is spent on it).
///
/// Red is the night: how bright the province's lamps burn. It is the wealth the simulation already
/// keeps - a region's share of its country's GDP, by what the region last made - laid over the
/// region's provinces: the townspeople's part on the provinces its cities stand in, most of it on
/// the first of them, the countryside's part evenly and dimmer, and all of it put out by what a
/// war has wrecked (<see cref="ScenarioState.WarDamage"/>). Nothing here is saved and nothing here
/// changes the world.
/// </summary>
public static class WorldGround
{
    public const string Uniform = "province_world";
    public const int Side = 256;

    /// <summary>A province this many times as rich as the world's average one burns at full brightness.</summary>
    public const float FullAt = 64f;

    /// <summary>What a province beside a city keeps of the city's own light: its suburbs.</summary>
    public const float Suburbs = 0.16f;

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

    /// <summary>
    /// The red byte of every province's row in <paramref name="table"/> (256 by 256 rows of four
    /// bytes, the row a province's number): 0 dark, 255 as bright as a lamp gets.
    /// <paramref name="provinceToState"/> is the map's own, entry 0 unused and 0 for water;
    /// <paramref name="cityProvinces"/> the province each city stands in, 0 for none, in the
    /// catalogue's order - which is the cities' own order of precedence, so a region's first city
    /// has the largest share of its townspeople's light, the second half as much, the third a third.
    /// </summary>
    public static void Lights(ushort[] provinceToState, int[][] neighbours, ReadOnlySpan<int> cityProvinces,
        Region[] regions, byte[] table)
    {
        if (table is null || table.Length < Side * Side * 4) throw new ArgumentException("The world table is 256 by 256 rows of four bytes.", nameof(table));
        var provinces = Math.Min(provinceToState.Length, Side * Side);
        var land = new int[regions.Length];
        var named = new int[regions.Length];
        var towns = new float[regions.Length];
        var town = new float[provinces];
        for (var p = 1; p < provinces; p++)
            if (provinceToState[p] > 0 && provinceToState[p] < regions.Length) land[provinceToState[p]]++;
        foreach (var p in cityProvinces)
        {
            if (p <= 0 || p >= provinces) continue;
            var region = provinceToState[p];
            if (region == 0 || region >= regions.Length) continue;
            var share = 1f / ++named[region];
            town[p] += share;
            towns[region] += share;
        }
        for (var p = 1; p < provinces; p++)
        {
            // A region with no city on the map still has towns: here and there, always the same ones.
            var region = provinceToState[p];
            if (region == 0 || region >= regions.Length || named[region] > 0 || ((uint)p * 2654435761u >> 16) % UnnamedTownEvery != 0) continue;
            town[p] = 1f;
            towns[region] += 1f;
        }

        double wealth = 0, counted = 0;
        for (var r = 1; r < regions.Length; r++)
            if (land[r] > 0) { wealth += regions[r].Wealth; counted += land[r]; }
        var average = counted > 0 ? wealth / counted : 0;

        // How rich each province is against the average one, before the war and before the eye.
        var rich = new float[provinces];
        if (average > 0)
            for (var p = 1; p < provinces; p++)
            {
                var r = provinceToState[p];
                if (r == 0 || r >= regions.Length || land[r] == 0) continue;
                var region = regions[r];
                // A region too small to have had a town picked for it keeps its townspeople everywhere in it.
                var share = towns[r] <= 0f ? (1.0 - region.Urban) * CountrysideKeeps / land[r] + region.Urban / land[r]
                    : (1.0 - region.Urban) * CountrysideKeeps / land[r] + region.Urban * town[p] / towns[r];
                rich[p] = (float)(region.Wealth * share / average);
            }

        var scale = 1.0 / Math.Log(1.0 + 4.0 * FullAt);
        for (var p = 0; p < provinces; p++)
        {
            var value = rich[p];
            if (p > 0 && town[p] <= 0f && neighbours is not null && p < neighbours.Length && neighbours[p] is { } around && provinceToState[p] > 0)
            {
                var beside = 0f;
                foreach (var other in around)
                    if (other > 0 && other < provinces && town[other] > 0f) beside = Math.Max(beside, rich[other]);
                value += beside * Suburbs;
            }
            var r = p > 0 && provinceToState[p] < regions.Length ? provinceToState[p] : 0;
            var bright = value <= 0f || r == 0 ? 0.0 : Math.Min(1.0, Math.Log(1.0 + 4.0 * value) * scale) * regions[r].Lit;
            table[p * 4] = (byte)Math.Round(bright * 255.0);
        }
        for (var p = provinces; p < Side * Side; p++) table[p * 4] = 0;
    }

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
