using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    /// <summary>
    /// The night and its lamps, on a real card: that the map with the layer off is the map as it was,
    /// that the night is darker and lit, that a region a war has wrecked goes dark - and what a frame
    /// of the map costs with the layer off and on (<c>--verify-world-ground-only</c>).
    /// </summary>
    private async Task VerifyWorldGround(DealOrForceGame game)
    {
        Check(DisplayServer.GetName() != "headless", "the night is verified on a real GPU viewport");
        var world = game.VerificationWorld;
        var wasPaused = world.IsPaused;
        world.IsPaused = true;
        var weather = game.VerificationRenderWeather;
        game.VerificationRenderWeather = false;
        var renderer = RenderingServer.GetCurrentRenderingMethod();

        // Europe at dusk, far and near; the whole planet; the flat map; and the war's own ground.
        game.VerificationSeason(false, null);
        var views = new (string Name, bool Flat, float Latitude, float Longitude, float Distance, float Sun)[]
        {
            ("planet", false, 30f, 20f, 15f, -75f),
            ("europe", false, 49f, 12f, 8.2f, -60f),
            ("rhine", false, 50.6f, 7.2f, 5.6f, -110f),
            ("world-flat", true, 30f, 20f, 15f, -75f)
        };
        foreach (var view in views)
        {
            game.VerificationAtlasView(view.Flat, view.Latitude, view.Longitude, view.Distance, StrategicMapMode.Political);
            game.VerificationNightLights = "off";
            await Wait(1.2);
            var before = await MapPicture();
            await Capture($"world-ground-{renderer}-{view.Name}-1-off");
            game.VerificationNightSun = view.Sun;
            game.VerificationNightLights = "night";
            await Wait(0.6);
            await Capture($"world-ground-{renderer}-{view.Name}-2-night");
            game.VerificationNightLights = "always";
            await Wait(0.6);
            var night = await MapPicture();
            await Capture($"world-ground-{renderer}-{view.Name}-3-always");
            var (dayLight, _) = Read(before);
            var (nightLight, _) = Read(night);
            var nightLamps = Lamps(before, night);
            GD.Print(FormattableString.Invariant(
                $"WORLD_GROUND_VIEW renderer={renderer} view={view.Name} light_off={dayLight:F3} light_night={nightLight:F3} lamps_night={nightLamps}"));
            // Since 1 December the night is lighter: it only has to be seen to be one.
            Check(nightLight < dayLight * 0.97f, $"the night is darker than the day ({view.Name})");
            Check(nightLight > dayLight * 0.55f, $"and not so dark that the map under it is lost ({view.Name})");
            Check(nightLamps > 40, $"and its lamps burn ({view.Name}: {nightLamps} points brighter than they were by day)");
            before.Dispose();
            night.Dispose();
        }
        Check(game.VerificationWorldLamps > 2000, $"the simulation's wealth lights the provinces ({game.VerificationWorldLamps:N0} of them)");
        var (placed, askedOf) = game.VerificationCitiesPlaced;
        GD.Print($"WORLD_GROUND_CITIES placed={placed} of={askedOf}");
        foreach (var name in new[] { "Brussels", "Cologne", "Antwerpen" }) GD.Print("WORLD_GROUND_CITY " + game.VerificationCityRow(name));
        Check(askedOf > 300 && placed > askedOf * 0.9, $"the cities' lights stand where the cities do ({placed:N0} of the first {askedOf:N0})");

        // The sky over it: the clouds and the mist as a player has them, at dusk.
        game.VerificationRenderWeather = true;
        game.VerificationAtlasView(false, 30f, 20f, 15f, StrategicMapMode.Political);
        game.VerificationNightSun = -75f;
        game.VerificationNightLights = "night";
        await Wait(1.5);
        await Capture($"world-ground-{renderer}-planet-4-night-weather");
        game.VerificationRenderWeather = false;

        // A war over the Rhine: the same view, the region wrecked.
        game.VerificationAtlasView(false, 50.6f, 7.2f, 6.4f, StrategicMapMode.Political);
        game.VerificationNightLights = "always";
        await Wait(1.0);
        var germany = world.NationByTag("DEU") ?? world.Player;
        var ruined = world.States.Where(state => state.NationMapIndex == germany.MapIndex).OrderByDescending(state => state.Population).Take(3).ToArray();
        var lit = ruined.Select(state => game.VerificationRegionLight(state.MapIndex)).ToArray();
        await Capture($"world-ground-{renderer}-war-1-peace");
        var damage = ruined.Select(state => state.WarDamage).ToArray();
        foreach (var state in ruined) state.WarDamage = 0.8f;
        game.VerificationWorldStale();
        await Wait(0.8);
        await Capture($"world-ground-{renderer}-war-2-wrecked");
        var dark = ruined.Select(state => game.VerificationRegionLight(state.MapIndex)).ToArray();
        GD.Print($"WORLD_GROUND_WAR regions={string.Join(",", ruined.Select(state => state.Id))} lit={string.Join(",", lit)} wrecked={string.Join(",", dark)}");
        Check(lit.All(value => value > 0) && dark.Zip(lit).All(pair => pair.First * 10 <= pair.Second),
            "a region four fifths wrecked keeps a twenty-fifth of its light");
        for (var i = 0; i < ruined.Length; i++) ruined[i].WarDamage = damage[i];
        game.VerificationWorldStale();

        // The seasons, by day: the same ground in four months, and with the switch off.
        game.VerificationNightLights = "off";
        var seasonViews = new (string Name, bool Flat, float Latitude, float Longitude, float Distance)[]
        {
            ("planet", false, 48f, 40f, 15f), ("europe", false, 52f, 22f, 8.2f), ("dnieper", false, 50.2f, 30.6f, 5.5f), ("world-flat", true, 30f, 20f, 15f)
        };
        foreach (var view in seasonViews)
        {
            game.VerificationAtlasView(view.Flat, view.Latitude, view.Longitude, view.Distance, StrategicMapMode.Political);
            game.VerificationSeason(false, new GameDate(2025, 1, 15));
            await Wait(1.2);
            var plain = await MapPicture();
            await Capture($"world-ground-{renderer}-season-{view.Name}-0-off");
            foreach (var (month, name) in new[] { (1, "1-january"), (4, "2-april"), (7, "3-july"), (10, "4-october") })
            {
                game.VerificationSeason(true, new GameDate(2025, month, 15));
                await Wait(0.5);
                if (month == 1)
                {
                    var winter = await MapPicture();
                    var (plainLight, _) = Read(plain);
                    var (winterLight, _) = Read(winter);
                    GD.Print(FormattableString.Invariant($"WORLD_GROUND_SEASON renderer={renderer} view={view.Name} light_off={plainLight:F3} light_january={winterLight:F3}"));
                    if (!view.Flat) Check(winterLight > plainLight * 1.05f, $"January lies white on the north ({view.Name})");
                    winter.Dispose();
                }
                await Capture($"world-ground-{renderer}-season-{view.Name}-{name}");
            }
            plain.Dispose();
        }
        game.VerificationSeason(null, null);

        // What it costs. Three views, in turns so that a card warming up is on both sides of each
        // comparison: nothing drawn; all of the map at night (the most the lamps ever draw); and
        // deep winter with the rivers in flood, by day.
        foreach (var view in views.Take(3))
        {
            game.VerificationAtlasView(view.Flat, view.Latitude, view.Longitude, view.Distance, StrategicMapMode.Political);
            await Wait(1.0);
            var kinds = new[] { "off", "night", "season" };
            var cost = kinds.ToDictionary(kind => kind, _ => new List<double>());
            var cpu = kinds.ToDictionary(kind => kind, _ => new List<double>());
            for (var round = 0; round < 10; round++)
                foreach (var kind in round % 2 == 0 ? kinds : kinds.Reverse())
                {
                    game.VerificationNightLights = kind == "night" ? "always" : "off";
                    game.VerificationSeason(kind == "season", new GameDate(2025, 3, 1));
                    var (gpu, main) = await MapFrameCost(game, 90);
                    cost[kind].AddRange(gpu);
                    cpu[kind].AddRange(main);
                }
            GD.Print(FormattableString.Invariant(
                $"WORLD_GROUND_FRAME renderer={renderer} view={view.Name} size={game.VerificationMapSize} gpu_ms_off={Median(cost["off"]):F3} gpu_ms_night={Median(cost["night"]):F3} gpu_ms_season={Median(cost["season"]):F3} gpu_p25_off={Percentile(cost["off"], 0.25):F3} gpu_p25_night={Percentile(cost["night"], 0.25):F3} gpu_p25_season={Percentile(cost["season"], 0.25):F3} gpu_p95_off={Percentile(cost["off"], 0.95):F3} gpu_p95_night={Percentile(cost["night"], 0.95):F3} gpu_p95_season={Percentile(cost["season"], 0.95):F3} cpu_ms_off={Median(cpu["off"]):F3} cpu_ms_night={Median(cpu["night"]):F3} cpu_ms_season={Median(cpu["season"]):F3} frames={cost["off"].Count}"));
        }

        game.VerificationSeason(null, null);
        game.VerificationNightLights = null;
        game.VerificationRenderWeather = weather;
        world.IsPaused = wasPaused;
    }

    private async Task<Image> MapPicture()
    {
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        return GetTree().Root.GetTexture().GetImage();
    }

    /// <summary>The middle of the screen: how light it is, and how many of its points are a warm lamp.</summary>
    private static (float Light, int Lamps) Read(Image frame)
    {
        double light = 0;
        int samples = 0, lamps = 0;
        for (var y = (int)(frame.GetHeight() * .22); y < frame.GetHeight() * .78; y += 3)
        for (var x = (int)(frame.GetWidth() * .30); x < frame.GetWidth() * .70; x += 3)
        {
            var p = frame.GetPixel(x, y);
            light += 0.2126 * p.R + 0.7152 * p.G + 0.0722 * p.B;
            samples++;
            if (p.R > 0.62f && p.R > p.B + 0.14f && p.G > p.B + 0.04f) lamps++;
        }
        return ((float)(light / Math.Max(1, samples)), lamps);
    }

    /// <summary>Points of the middle of the screen that the night made warmer and brighter than the day had them.</summary>
    private static int Lamps(Image day, Image night)
    {
        var lamps = 0;
        for (var y = (int)(day.GetHeight() * .22); y < day.GetHeight() * .78; y += 2)
        for (var x = (int)(day.GetWidth() * .30); x < day.GetWidth() * .70; x += 2)
        {
            Color was = day.GetPixel(x, y), now = night.GetPixel(x, y);
            if (now.R > was.R + 0.12f && now.R > now.B + 0.08f) lamps++;
        }
        return lamps;
    }

    private async Task<(List<double> Gpu, List<double> Cpu)> MapFrameCost(DealOrForceGame game, int frames)
    {
        var viewport = game.VerificationMapViewport;
        RenderingServer.ViewportSetMeasureRenderTime(viewport, true);
        List<double> gpu = new(frames), cpu = new(frames);
        for (var i = 0; i < frames + 12; i++)
        {
            game.VerificationWakeMap();
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            if (i < 12) continue;
            gpu.Add(RenderingServer.ViewportGetMeasuredRenderTimeGpu(viewport));
            cpu.Add(RenderingServer.ViewportGetMeasuredRenderTimeCpu(viewport));
        }
        return (gpu, cpu);
    }

    private static double Median(List<double> values) => Percentile(values, 0.5);

    private static double Percentile(List<double> values, double share)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(value => value).ToArray();
        return sorted[Math.Clamp((int)Math.Round((sorted.Length - 1) * share), 0, sorted.Length - 1)];
    }
}

public sealed partial class DealOrForceGame
{
    internal string VerificationNightLights { set => _globe.ShowNightLightsThisSession(value); }
    internal float VerificationNightSun { set => _globe.StandNightSunOver(value); }
    internal void VerificationSeason(bool? shown, GameDate? date) => _globe.VerificationSeason(shown, date);
    internal int VerificationWorldLamps => _globe.VerificationWorldLamps();
    internal (int Placed, int Of) VerificationCitiesPlaced => _globe.VerificationCitiesPlaced();
    internal string VerificationCityRow(string name) => _globe.VerificationCityRow(name);
    internal int VerificationRegionLight(int stateMapIndex) => _globe.VerificationRegionLight(stateMapIndex);
    internal void VerificationWorldStale() => _globe.VerificationWorldStale();
    internal Rid VerificationMapViewport => _globe.VerificationMapViewport;
    internal string VerificationMapSize => _globe.VerificationMapSize;
    internal void VerificationWakeMap() => _globe.WakeGlobeRendering();
}

public sealed partial class GlobePresentation
{
    /// <summary>The probe's own calendar and switch for the seasons; nulls give both back.</summary>
    internal void VerificationSeason(bool? shown, GameDate? date)
    {
        _seasonsForced = shown;
        _seasonDateForced = date;
        ApplySeasonsSetting();
    }

    internal int VerificationWorldLamps()
    {
        var lit = 0;
        for (var p = 0; p < WorldGround.Side * WorldGround.Side; p++) if (_worldUploaded[p * 4] > 0 || _worldUploaded[p * 4 + 3] > 0) lit++;
        return lit;
    }

    /// <summary>
    /// Of the catalogue's leading cities that are the first in their province: how many the card's
    /// table places within two kilometres of where the city stands. A table made before the cities
    /// were stood on the map places none of them.
    /// </summary>
    internal (int Placed, int Of) VerificationCitiesPlaced()
    {
        var seen = new HashSet<int>();
        int placed = 0, of = 0;
        for (var i = 0; i < Math.Min(_cityAnchors.Length, 600); i++)
        {
            var anchor = _cityAnchors[i];
            if (anchor.ProvinceId <= 0 || !seen.Add(anchor.ProvinceId)) continue;
            var row = anchor.ProvinceId * 4;
            if (_worldUploaded[row + 3] == 0 && _worldUploaded[row] == 0) continue;
            of++;
            // In any of the province's rows: a brighter city next door may come before its own.
            var found = _worldUploaded[row + 3] > 0 &&
                WorldGround.KilometresTo(anchor.Latitude, anchor.Longitude, _worldUploaded[row + 1], _worldUploaded[row + 2]) < 2f;
            for (var k = 1; k < WorldGround.Cities && !found; k++)
                found = _worldUploadedTables[k][row + 2] > 0 &&
                    WorldGround.KilometresTo(anchor.Latitude, anchor.Longitude, _worldUploadedTables[k][row], _worldUploadedTables[k][row + 1]) < 2f;
            if (found) placed++;
        }
        return (placed, of);
    }

    /// <summary>One city by name: where it stands, the province it was stood on, the province the map draws under it, and that province's row.</summary>
    internal string VerificationCityRow(string name)
    {
        for (var i = 0; i < Math.Min(_cities.Count, _cityAnchors.Length); i++)
        {
            if (!string.Equals(_cities[i].Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            var anchor = _cityAnchors[i];
            var map = _cityAnchorMap;
            var under = 0;
            if (map is not null)
            {
                var x = Math.Clamp((int)((anchor.Longitude + 180f) / 360f * map.Width), 0, map.Width - 1);
                var y = Math.Clamp((int)((90f - anchor.Latitude) / 180f * map.Height), 0, map.Height - 1);
                under = map.CellToProvince[y * map.Width + x];
            }
            var row = under * 4;
            return FormattableString.Invariant(
                $"{name} #{i} at {anchor.Latitude:0.00},{anchor.Longitude:0.00} stood on province {anchor.ProvinceId}, drawn on province {under}: fields {_worldUploaded[row]} city {_worldUploaded[row + 3]} placed {WorldGround.KilometresTo(anchor.Latitude, anchor.Longitude, _worldUploaded[row + 1], _worldUploaded[row + 2]):0.0} km away; region {(map is null ? 0 : map.ProvinceToState[under])} lit {(map is not null && _worldRegions is not null && map.ProvinceToState[under] < _worldRegions.Length ? _worldRegions[map.ProvinceToState[under]].Lit : -1f):0.00}");
        }
        return name + ": no such city";
    }

    /// <summary>
    /// A region's own light as the card has it: its fields, over all its provinces. Its provinces'
    /// city rows do not say: a city across the border lights them too.
    /// </summary>
    internal int VerificationRegionLight(int stateMapIndex)
    {
        var map = _campaign?.ProvinceMap;
        if (map is null) return 0;
        var fields = 0;
        for (var p = 1; p < map.ProvinceToState.Length && p < WorldGround.Side * WorldGround.Side; p++)
            if (map.ProvinceToState[p] == stateMapIndex) fields += _worldUploaded[p * 4];
        return fields;
    }

    internal void VerificationWorldStale()
    {
        _worldWeek = int.MinValue;
        _worldBuiltMsec = 0;
        WakeGlobeRendering();
    }

    internal Rid VerificationMapViewport => _viewport.GetViewportRid();
    internal string VerificationMapSize => $"{_viewport.Size.X}x{_viewport.Size.Y}@{_viewport.Scaling3DScale:0.00}";
}
