using System;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The world's state on the map's own ground (<see cref="WorldGround"/>): the night, and under it
/// the lamps of every province, as bright as its region is rich and dark where a war has been.
///
/// Four tables of 256 by 256 rows, a megabyte on the card, rebuilt when the world's week or its
/// borders change, each sent only when a byte of it differs. The night itself is three
/// numbers handed to the map shader. The player's switch is <see cref="NightLightsSetting"/>.
/// </summary>
public sealed partial class GlobePresentation
{
    public const string NightLightsSetting = "map_night_lights";
    public const string SeasonsSetting = "map_seasons";
    public const string NightLampsSetting = "map_night_brightness";

    private readonly byte[][] _worldTables = NewWorldTables();
    private readonly byte[][] _worldUploadedTables = NewWorldTables();
    // The first table as the card has it: the fields and the city that lights each province most.
    private byte[] _worldUploaded => _worldUploadedTables[0];

    private static byte[][] NewWorldTables()
    {
        var tables = new byte[WorldGround.Cities][];
        for (var k = 0; k < tables.Length; k++) tables[k] = new byte[WorldGround.Side * WorldGround.Side * 4];
        return tables;
    }

    private int[] _worldCityProvinces = Array.Empty<int>();
    private float[] _worldCityLatitudes = Array.Empty<float>(), _worldCityLongitudes = Array.Empty<float>();
    private WorldGround.Region[] _worldRegions;
    private readonly Image[] _worldImages = new Image[WorldGround.Cities];
    private readonly ImageTexture[] _worldTextures = new ImageTexture[WorldGround.Cities];
    private Campaign _worldCampaign;
    private ShaderMaterial _worldMaterial;
    private bool _worldSent;
    private int _worldWeek = int.MinValue;
    private int _worldRevision = int.MinValue;
    private int _worldCityCount = -1;
    private ProvinceTopology _worldCityMap;
    private WorldGround.Reach _worldReach;
    private ProvinceTopology _worldReachMap;
    private int _worldReachCities = -1;
    private ulong _worldBuiltMsec;
    // The tables are worked out again no sooner than this after the last time, whatever the world's speed.
    private const ulong WorldTablesEveryMsec = 3000;
    private const ulong WorldTablesFastMsec = 8000;
    private string _nightChoice;
    // The verification probe's own choice (Tools/ExportVerification): never the player's, never saved.
    private static string _nightChoiceForced;
    private bool _nightStarted;
    private float _nightSunLongitude;
    private float _nightLights = float.NaN;
    private float _nightAll = float.NaN;
    private float _nightLamps = float.NaN;
    // What a switched-off night comes back to: the choice it was switched off from.
    private static string _nightLitChoice = "night";
    private Vector3 _nightSun = new(float.NaN, float.NaN, float.NaN);
    private bool? _nightOwnShade;
    private bool? _seasonsShown;
    private Vector4 _seasonSent = new(float.NaN, float.NaN, float.NaN, float.NaN);
    private Vector4 _frostSent = new(float.NaN, float.NaN, float.NaN, float.NaN);
    // The verification probe's own calendar and switch, as _nightChoiceForced is its own night.
    private static GameDate? _seasonDateForced;
    private static bool? _seasonsForced;

    /// <summary>The player changed the seasons' switch: read it again and draw.</summary>
    public void ApplySeasonsSetting()
    {
        _seasonsShown = null;
        WakeGlobeRendering();
    }

    /// <summary>
    /// The calendar's season handed to the map: eight numbers, when a day has changed one of them.
    /// Each part follows the campaign's own switch for it, so a mod without winter roads has no snow.
    /// </summary>
    private void UpdateSeason()
    {
        _seasonsShown ??= _seasonsForced ?? (SettingsCatalog.Of(SeasonsSetting) is null || SettingsCatalog.Flag(SeasonsSetting));
        Vector4 season = Vector4.Zero, frost = Vector4.Zero;
        if (_seasonsShown == true && !_mapLookPaper && _campaign.FeatureEnabled("seasons"))
        {
            var now = WorldGround.SeasonOf(_seasonDateForced ?? _campaign.Date);
            bool roads = _campaign.FeatureEnabled("seasonal_roads"), water = _campaign.FeatureEnabled("seasonal_water");
            if (roads) { season.X = now.WinterNorth; season.Y = now.WinterSouth; frost.X = now.ThawNorth; frost.Y = now.ThawSouth; }
            if (water) { season.Z = now.FloodNorth; season.W = now.FloodSouth; frost.Z = now.WinterNorth; frost.W = now.WinterSouth; }
        }
        if (!(season.DistanceSquaredTo(_seasonSent) < 1e-6f))
        {
            _seasonSent = season;
            _globeMaterial.SetShaderParameter("world_season", season);
        }
        if (!(frost.DistanceSquaredTo(_frostSent) < 1e-6f))
        {
            _frostSent = frost;
            _globeMaterial.SetShaderParameter("world_frost", frost);
        }
    }

    /// <summary>"night" (the lamps burn on the night side), "always" (the whole map is at night) or "off".</summary>
    internal static string NightLightsChoice()
    {
        var chosen = _nightChoiceForced ?? (SettingsCatalog.Of(NightLightsSetting) is null ? "off" : SettingsCatalog.Chosen(NightLightsSetting));
        return chosen is "always" or "off" ? chosen : "night";
    }

    /// <summary>The player changed the setting: read it again and draw.</summary>
    public void ApplyNightLightsSetting()
    {
        _nightChoice = null;
        _nightLamps = float.NaN;
        WakeGlobeRendering();
    }

    /// <summary>Whether the map draws a night at all: what the map bar's lamp shows.</summary>
    public static bool NightLightsOn => NightLightsChoice() != "off";

    /// <summary>The map bar's lamp, the country picker's button and F12: the night off, and back to what it was.</summary>
    public void ToggleNightLights()
    {
        var now = NightLightsChoice();
        if (now != "off") _nightLitChoice = now;
        var next = now != "off" ? "off" : _nightLitChoice;
        // Over a console's choice for the session too: the last hand on the switch is the player's.
        _nightChoiceForced = null;
        if (SettingsCatalog.Of(NightLightsSetting) is not null) SettingsCatalog.Store(NightLightsSetting, next);
        else _nightChoiceForced = next;
        ApplyNightLightsSetting();
    }

    /// <summary>A choice for this session only, over the setting and never saved: the console's, and the verification probe's. Null gives the setting back.</summary>
    public void ShowNightLightsThisSession(string choice)
    {
        _nightChoiceForced = choice;
        ApplyNightLightsSetting();
    }

    /// <summary>The seasons for this session only: shown or not, and the month looked at, on the fifteenth. Nulls give the setting and the calendar back.</summary>
    public void ShowSeasonThisSession(bool? shown, int? month)
    {
        if (shown is not null || month is null) _seasonsForced = shown;
        _seasonDateForced = month is { } m && _campaign is not null ? new GameDate(_campaign.Date.Year, Math.Clamp(m, 1, 12), 15) : null;
        ApplySeasonsSetting();
    }

    /// <summary>What the console says of the seasons.</summary>
    public string SeasonReport()
    {
        if (_campaign is null) return "No campaign.";
        var date = _seasonDateForced ?? _campaign.Date;
        var now = WorldGround.SeasonOf(date);
        return FormattableString.Invariant(
            $"seasons: {(_seasonsShown == true ? "drawn" : "not drawn")}{(_campaign.FeatureEnabled("seasons") ? "" : " (this campaign has none)")}; month {date.Month}{(_seasonDateForced is null ? "" : " (looked at, not the calendar's)")}; north: winter {now.WinterNorth:0.00}, thaw {now.ThawNorth:0.00}, high water {now.FloodNorth:0.00}; south: winter {now.WinterSouth:0.00}, thaw {now.ThawSouth:0.00}, high water {now.FloodSouth:0.00}");
    }

    /// <summary>The console's own hand on the sun: the night goes on round the world from there.</summary>
    public void StandNightSunOver(float longitude)
    {
        _nightStarted = true;
        _nightSunLongitude = WorldGround.SunLongitude(longitude, 0.0);
        WakeGlobeRendering();
    }

    /// <summary>What the console says of the layer.</summary>
    public string NightLightsReport()
    {
        int lit = 0, brightest = 0;
        for (var p = 0; p < WorldGround.Side * WorldGround.Side; p++)
        {
            if (_worldUploaded[p * 4] > 0 || _worldUploaded[p * 4 + 3] > 0) lit++;
            brightest = Math.Max(brightest, Math.Max(_worldUploaded[p * 4], _worldUploaded[p * 4 + 3]));
        }
        return FormattableString.Invariant(
            $"night lights: {NightLightsChoice()}; sun over longitude {_nightSunLongitude:0.0}; {lit:N0} provinces lit, brightest {brightest}/255; tables {(_worldSent ? "on the card (1 MiB)" : "not sent")}");
    }

    /// <summary>Once a drawn frame: the table when the world has moved on, and where the night stands.</summary>
    private void UpdateWorldGround(double delta)
    {
        if (_campaign is null || !_mapApplied || _globeMaterial is null) return;
        if (!ReferenceEquals(_worldMaterial, _globeMaterial))
        {
            // A new map: nothing it was told is still true.
            _worldMaterial = _globeMaterial;
            _worldSent = false;
            Array.Clear(_worldTextures);
            _nightLights = _nightAll = _nightLamps = float.NaN;
            _nightSun = new Vector3(float.NaN, float.NaN, float.NaN);
            _nightOwnShade = null;
            _seasonSent = _frostSent = new Vector4(float.NaN, float.NaN, float.NaN, float.NaN);
        }
        UpdateSeason();
        _nightChoice ??= NightLightsChoice();
        var shown = _nightChoice != "off" && !_mapLookPaper;
        if (shown) RefreshWorldTable();
        var lights = shown && _worldSent ? 1f : 0f;
        if (lights != _nightLights)
        {
            _nightLights = lights;
            _globeMaterial.SetShaderParameter("world_lights", lights);
        }
        if (lights <= 0f) return;

        var all = _nightChoice == "always" ? 1f : 0f;
        if (all != _nightAll)
        {
            _nightAll = all;
            _globeMaterial.SetShaderParameter("night_all", all);
        }

        if (float.IsNaN(_nightLamps))
        {
            _nightLamps = SettingsCatalog.Of(NightLampsSetting) is null ? 1f : Math.Clamp(SettingsCatalog.Number(NightLampsSetting), 0f, 2f);
            _globeMaterial.SetShaderParameter("night_lamps", _nightLamps);
        }

        // A mod with a day and a night of its own has a sun that already darkens the far side: the
        // lamps follow that sun, and the map adds no shade of its own to it.
        var sceneNight = DayNightEnabled && !_flatMap && IsInstanceValid(_daySun) && IsInstanceValid(_globeNode);
        if (_nightOwnShade != !sceneNight)
        {
            _nightOwnShade = !sceneNight;
            _globeMaterial.SetShaderParameter("night_tint", sceneNight ? new Vector3(1f, 1f, 1f) : new Vector3(0.76f, 0.80f, 0.90f));
        }
        float sunLatitude, sunLongitude;
        if (sceneNight)
        {
            (sunLatitude, sunLongitude) = GeographicFromNormal(_globeNode.GlobalBasis.Inverse() * _daySun.GlobalBasis.Z);
            _nightSunLongitude = sunLongitude;
        }
        else
        {
            var snap = CurrentRenderSnapshot();
            var hasSnap = snap is { Version: > 0 };
            if (!_nightStarted)
            {
                // It starts where the campaign's own clock has it: noon over Greenwich at twelve.
                _nightStarted = true;
                var hours = (hasSnap ? snap.ElapsedHours : _campaign.ElapsedHours) % 24;
                _nightSunLongitude = WorldGround.SunLongitude(180f, hours / 24.0 * WorldGround.TurnSeconds);
            }
            else if (!(hasSnap ? snap.IsPaused : _campaign.IsPaused))
                _nightSunLongitude = WorldGround.SunLongitude(_nightSunLongitude, Math.Clamp(delta, 0.0, 0.25));
            var date = _campaign.Date;
            sunLatitude = WorldGround.Declination(WorldGround.DayOfYear(date.Month, date.Day));
            sunLongitude = _nightSunLongitude;
        }
        var (x, y, z) = WorldGround.Towards(sunLatitude, sunLongitude);
        var sun = new Vector3(x, y, z);
        // A tenth of a degree is less than a pixel of the terminator at any zoom the night is seen from.
        if (!(sun.DistanceSquaredTo(_nightSun) < 3e-6f))
        {
            _nightSun = sun;
            _globeMaterial.SetShaderParameter(FrameUniform.NightSun, sun);
        }
    }

    // The lamps' tables being worked out, and the next of them to go to the card (-1: none waits).
    private System.Threading.Tasks.Task _worldLights;
    private int _worldUploadNext = -1;

    /// <summary>
    /// One of the new tables to the card, if its bytes have changed. Called once a visit, so no frame carries them all.
    /// </summary>
    private void UploadNextWorldTable()
    {
        while (_worldUploadNext < WorldGround.Cities)
        {
            var k = _worldUploadNext++;
            if (_worldSent && _worldTables[k].AsSpan().SequenceEqual(_worldUploadedTables[k])) continue;
            Buffer.BlockCopy(_worldTables[k], 0, _worldUploadedTables[k], 0, _worldTables[k].Length);
            if (_worldImages[k] is null) _worldImages[k] = Image.CreateFromData(WorldGround.Side, WorldGround.Side, false, Image.Format.Rgba8, _worldTables[k]);
            else _worldImages[k].SetData(WorldGround.Side, WorldGround.Side, false, Image.Format.Rgba8, _worldTables[k]);
            UpdateMapImage(WorldGround.Uniforms[k], _worldImages[k], ref _worldTextures[k]);
            if (_worldSent) break;
        }
        if (_worldUploadNext >= WorldGround.Cities) { _worldUploadNext = -1; _worldSent = true; }
    }

    private void RefreshWorldTable()
    {
        if (_worldLights is { } working)
        {
            if (!working.IsCompleted) return;
            _worldLights = null;
            _worldUploadNext = working.IsCompletedSuccessfully ? 0 : -1;
        }
        if (_worldUploadNext >= 0) { UploadNextWorldTable(); return; }
        if (_campaign.ProvinceMap is null) return;
        var week = _campaign.ElapsedDays / 7;
        // Until the cities have been stood on this map's provinces every one of them stands in
        // province nought, and a table made then lights towns nobody named instead of Brussels.
        EnsureCityAnchorsForMap();
        var cities = Math.Min(_cities.Count, _cityAnchors.Length);
        if (_worldSent && ReferenceEquals(_worldCampaign, _campaign) && week == _worldWeek &&
            _campaign.MapRevision == _worldRevision && cities == _worldCityCount && ReferenceEquals(_worldCityMap, _cityAnchorMap))
            return;
        // At the top speeds a week of the world is under a second and a front moves every frame: the
        // lamps do not need to follow that closely, and the tables are a few milliseconds each time.
        var now = Time.GetTicksMsec();
        if (_worldSent && ReferenceEquals(_worldCampaign, _campaign) && cities == _worldCityCount && ReferenceEquals(_worldCityMap, _cityAnchorMap) &&
            now - _worldBuiltMsec < (_campaign is { IsPaused: false, Speed: >= 7 } ? WorldTablesFastMsec : WorldTablesEveryMsec))
            return;
        _worldBuiltMsec = now;
        // The provinces the cities were stood on, which are the ones the map draws.
        var map = _cityAnchorMap ?? _campaign.ProvinceMap;
        using var timer = SimProfiler.Measure("f:world ground");
        _worldCampaign = _campaign;
        _worldWeek = week;
        _worldRevision = _campaign.MapRevision;
        _worldCityCount = cities;
        _worldCityMap = _cityAnchorMap;
        EnsureStateIndex();
        if (_worldCityProvinces.Length != cities)
        {
            _worldCityProvinces = new int[cities];
            _worldCityLatitudes = new float[cities];
            _worldCityLongitudes = new float[cities];
        }
        for (var i = 0; i < cities; i++)
        {
            _worldCityProvinces[i] = _cityAnchors[i].ProvinceId;
            _worldCityLatitudes[i] = _cityAnchors[i].Latitude;
            _worldCityLongitudes[i] = _cityAnchors[i].Longitude;
        }
        // Which lights reach which province is the map's geometry: worked out once, kept while the
        // map and its cities are the same.
        if (_worldReach is null || !ReferenceEquals(_worldReachMap, map) || _worldReachCities != cities)
        {
            using var reachTimer = SimProfiler.Measure("f:world ground reach");
            _worldReach = WorldGround.Reach.Of(map.CellToProvince, map.Width, map.Height, map.ProvinceToState.Length,
                _worldCityProvinces, _worldCityLatitudes, _worldCityLongitudes,
                province => { var centre = map.CenterOf(province); return (centre.Latitude, centre.Longitude); });
            _worldReachMap = map;
            _worldReachCities = cities;
        }
        _worldRegions = WorldGround.Regions(_stateByMapIndex.Values, _campaign.Nations, _campaign.ElapsedDays, _worldRegions);
        // Read off the world here, under its lock; worked out on a worker: on a phone the sums were 21 ms of the frame
        // and of the simulation, which stands still while the map holds the world. The first table of a campaign is
        // made at once, so a night opens with its lamps.
        var (reach, regions, provinceToState, tables) = (_worldReach, _worldRegions, map.ProvinceToState, _worldTables);
        if (!_worldSent)
        {
            WorldGround.Lights(reach, provinceToState, regions, tables);
            _worldUploadNext = 0;
            UploadNextWorldTable();
            return;
        }
        _worldLights = System.Threading.Tasks.Task.Run(() => WorldGround.Lights(reach, provinceToState, regions, tables));
    }
}
