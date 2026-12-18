using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // One exported process per map. These IDs belong to the stock province rasters.
    // The camera is positioned by the probe. Selection goes through the window's real input path.
    private readonly record struct AtlasSite(string Name, float Latitude, float Longitude, string Tag,
        int Tactical, int Standard);
    private const float Atlas1854Distance = 6.05f;
    private static AtlasSite[] Atlas1854Sites() => new AtlasSite[]
    {
        new("caspian", 37.28f, 49.58f, "IRN", 10678, 20985),
        new("aras", 38.92f, 45.62f, "IRN", 10540, 20458),
        new("nakhchivan", 39.209f, 45.405f, "RUS", 10341, 20163),
        new("salyan-west", 39.59375f, 48.21875f, "RUS", 10251, 20035),
        new("krakow", 50.0619f, 19.9581f, "AUT", 7312, 15449),
        new("lviv", 49.835f, 24.03f, "AUT", 7351, 15688),
        new("cieszyn", 49.75f, 18.63f, "AUT", 7413, 15737),
        new("katowice", 50.2604f, 19.02f, "PRU", 7174, 15384),
        new("orhei", 47.38f, 28.83f, "RUS", 7997, 16988),
        new("bessarabia", 46.59375f, 28.78125f, "RUS", 8252, 17167),
        new("akkerman", 46.19f, 30.34f, "RUS", 8269, 17045),
        new("perekop", 46.15625f, 33.71875f, "RUS", 8596, 17540),
        new("henichesk", 46.17f, 34.8f, "RUS", 8547, 17370),
        new("dubai", 25.21875f, 55.28125f, "TRM", 13705, 25087),
        new("gondar", 12.61f, 37.47f, "ETH", 16144, 29835),
        new("gedaref", 14.035f, 35.4f, "EGY", 15945, 29411),
        new("shanghai", 31.23f, 121.47f, "QIN", 12313, 23116),
        new("nagasaki", 32.78f, 129.84f, "JPN", 11784, 22379),
        new("tsushima", 34.207f, 129.29f, "JPN", 11608, 22025),
        new("dandong", 40.15625f, 124.40625f, "QIN", 10099, 19868),
        new("sinuiju", 40.09375f, 124.40625f, "KOR", 10240, 19869),
        // The city coordinate itself is water on both rasters. This is adjacent land on the estuary.
        new("anadyr", 64.71875f, 177.40625f, "RUS", 3494, 7867)
    };

    private static string AtlasOption(string[] args, string key, string fallback)
    {
        var i = Array.IndexOf(args, key);
        if (i < 0) return fallback;
        if (i + 1 == args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException($"Missing value for {key}");
        return args[i + 1];
    }

    private async Task OpenAtlas1854(MainMenuScene menu, string[] args)
    {
        if (!HasIsolatedDocuments || DisplayServer.GetName() == "headless" ||
            string.IsNullOrWhiteSpace(_captureDirectory))
            throw new InvalidOperationException("The 1854 map requires isolated documents, a rendered window and --verify-build-output.");
        var map = AtlasOption(args, "--atlas-map", MapCatalog.TacticalId);
        if (map is not (MapCatalog.TacticalId or MapCatalog.StandardId))
            throw new ArgumentException("--atlas-map must be world_tactical or world_standard");
        var names = AtlasOption(args, "--atlas-sites", "").Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var name in names)
            if (!Atlas1854Sites().Any(s => s.Name == name)) throw new ArgumentException("Unknown atlas site " + name);

        SettingsCatalog.Store("map_pack", map);
        SettingsCatalog.Store("language", Loc.Language);
        menu.Call("ApplyMenuSetting", "language");
        await Wait(.35);
        Check(menu.FindChild("MenuGameLogo", true, false) is TextureRect { Texture: not null } plaque &&
            plaque.IsVisibleInTree(), "Deal or Force logo is visible on the actual menu");
        await Capture("Deal-or-Force-1854-" + map + "-menu");
        if (!await ClickCampaignIdentity(menu.FindChild("NewCampaign", true, false) as Button, "New campaign"))
            throw new InvalidOperationException("Cannot enter the scenario picker");
        await Wait(.6);
        var list = menu.FindChild("ScenarioList", true, false);
        var card = list?.FindChildren("*", "Button", true, false).OfType<Button>().SingleOrDefault(b =>
            b.HasMeta("scenario_id") && b.GetMeta("scenario_id").AsString() == "1854");
        if (!await ClickCampaignIdentity(card, "select 1854"))
            throw new InvalidOperationException("1854 is unavailable in the scenario picker");
        await Wait(.25);
        await Capture("Deal-or-Force-1854-" + map + "-bookmark");
        if (!await ClickCampaignIdentity(menu.FindChild("StartSelectedScenario", true, false) as Button, "open 1854"))
            throw new InvalidOperationException("Cannot start 1854 from the menu");
    }

    private async Task VerifyAtlas1854(DealOrForceGame game, string[] args)
    {
        var world = game.VerificationWorld;
        var map = AtlasOption(args, "--atlas-map", MapCatalog.TacticalId);
        var globe = game.VerificationGlobe;
        var until = Time.GetTicksMsec() + 20000;
        while (Time.GetTicksMsec() < until && (!globe.IsMapPresentationReady || globe.LoadingInputBlocked ||
            game.FindChild("PickerBeginButton", true, false) is not Button begin || !begin.IsVisibleInTree()))
            await Wait(.15);
        var ready = world.ScenarioId == "1854" && world.Date.Year == 1854 && world.HistoryFolder == "1854" &&
            world.ElapsedDays == 0 && world.MapId == map && MapCatalog.ActiveMapId == map &&
            globe.IsMapPresentationReady && !globe.LoadingInputBlocked;
        Check(ready, $"1854 ready: scenario={world.ScenarioId} date={world.Date} map={world.MapId} history={world.HistoryFolder}");
        if (!ready) return;
        var sites = Atlas1854Sites();
        var subset = AtlasOption(args, "--atlas-sites", "").Split('/', StringSplitOptions.RemoveEmptyEntries);
        var prefix = "Deal-or-Force-1854-" + map + "-";
        GD.Print($"ATLAS1854_START map={map} language={Loc.Language} shell={SettingsCatalog.Chosen("ui_shell")} zoom={Atlas1854Distance} size={GetTree().Root.Size}");

        // Select Persia on the map in the normal country picker, and actually begin the session.
        if (!await Visit(sites[0], true)) return;
        if (!await ClickCampaignIdentity(game.FindChild("PickerBeginButton", true, false) as Button, "begin as IRN")) return;
        await Wait(1.6);
        bool OpeningDay() => world.ElapsedDays == 0 && world.IsPaused && world.Player?.Tag == "IRN" &&
            world.ScenarioId == "1854" && world.MapId == map && game.VerificationWorld == world;
        Check(OpeningDay(), "paused IRN campaign entered on the 1854 opening day");
        if (!OpeningDay()) return;
        foreach (var site in sites)
        {
            if (subset.Length > 0 && !subset.Contains(site.Name)) continue;
            await Visit(site, false);
        }
        Check(OpeningDay(), "1854 atlas kept the same campaign, player and opening day");

        async Task<bool> Visit(AtlasSite site, bool picker)
        {
            var id = map == MapCatalog.TacticalId ? site.Tactical : site.Standard;
            var label = prefix + (picker ? "picker-" : "") + site.Name + "-" + site.Tag + "-" + id;
            game.VerificationContinuityView(false, site.Latitude, site.Longitude, Atlas1854Distance);
            await Wait(.5, 5);
            var centre = game.VerificationCentrePick();
            var point = globe.VerificationAtlasGround(id);
            if (point is null)
            {
                Check(false, $"no clickable ground for {label}, center={centre.Nation?.Tag}/{centre.ProvinceId}");
                await Capture("FAILED-" + label);
                return false;
            }
            var p = globe.GetGlobalTransformWithCanvas() * point.Value;
            var root = GetTree().Root;
            var count = 0;
            GlobePick actual = default;
            void Selected(GlobePick picked) { actual = picked; count++; }
            globe.CountryPicked += Selected;
            try
            {
                root.PushInput(new InputEventMouseMotion { Position = p }, true);
                root.PushInput(new InputEventMouseButton { Position = p, ButtonIndex = MouseButton.Left,
                    ButtonMask = MouseButtonMask.Left, Pressed = true }, true);
                root.PushInput(new InputEventMouseButton { Position = p, ButtonIndex = MouseButton.Left, Pressed = false }, true);
                await Wait(.25, 4);
                if (globe.VerificationMapSelectionPending) await Wait(.5);
            }
            finally { globe.CountryPicked -= Selected; }
            var camera = globe.DirectorViewNow;
            var stable = Math.Abs(camera.Distance - Atlas1854Distance) < .001f &&
                Math.Abs(camera.Latitude - site.Latitude) < .005f && Math.Abs(camera.Longitude - site.Longitude) < .005f;
            var owner = world.Nations.FirstOrDefault(n => n.MapIndex == world.ProvinceMap.ProvinceToNation[id])?.Tag;
            var controller = world.Nations.FirstOrDefault(n => n.MapIndex == world.ProvinceController[id])?.Tag;
            var shown = game.VerificationAtlasSelection(id, site.Tag, picker);
            var pass = stable && count == 1 && actual.ProvinceId == id && actual.Nation?.Tag == site.Tag &&
                owner == site.Tag && shown && (picker || OpeningDay());
            GD.Print(FormattableString.Invariant($"ATLAS1854 site={site.Name} map={map} picker={picker} aim={site.Latitude:F5},{site.Longitude:F5} zoom={camera.Distance:F3} centre={centre.ProvinceId} xy={p.X:F0},{p.Y:F0} clicks={count} hit={actual.Latitude:F5},{actual.Longitude:F5} province={actual.ProvinceId} tag={actual.Nation?.Tag} title={owner} control={controller} expected={site.Tag}/{id} visible={shown} stable={stable} ok={pass}"));
            Check(pass, "map input, ownership, camera and visible selection " + label);
            await Capture((pass ? "" : "FAILED-") + label);
            return pass;
        }
    }
}

public partial class DealOrForceGame
{
    internal bool VerificationAtlasSelection(int id, string tag, bool picker)
    {
        if (_selectedNation?.Tag != tag || _selectedProvinceId != id) return false;
        if (picker) return _pickerNation?.Tag == tag && _pickerBegin is { Disabled: false } && _pickerBegin.IsVisibleInTree();
        if (!_globe.VerificationShowsRegionSelection(id)) return false;
        if (IsNewShellActive)
            return _shell?.WorkPanel is { IsVisible: true, Mode: ShellWorkPanelView.DossierMode.Region } panel &&
                panel.TargetNationId == _selectedNation.Id;
        return MapSelectionShowing && _mapSelectionNation == _selectedNation && _regionCard.IsVisibleInTree();
    }
}

public sealed partial class GlobePresentation
{
    // Search only inside the requested province. Never hide units, change tools, move a border,
    // or call a UI handler directly if a marker intercepts the intended point.
    internal Vector2? VerificationAtlasGround(int province)
    {
        if (!_campaign.TryEnterRead(250, true)) return null;
        try
        {
            var centre = GetViewport().GetVisibleRect().Size * .5f;
            for (var radius = 0; radius <= 96; radius += 4)
            for (var i = 0; i < (radius == 0 ? 1 : 24); i++)
            {
                var point = centre + Vector2.Right.Rotated(i * Mathf.Tau / 24) * radius;
                if (!TryPick(point, out var hit, updateSelection: false) || hit.ProvinceId != province) continue;
                if (!CountrySelectionOnly &&
                    ((_movementLayer is not null && _movementLayer.TryPickAt(point, out _)) ||
                    TryPickBattle(point, out _) || TryPickArmyStack(point, out _) ||
                    TryPickFleet(point, out _) || TryPickSupport(point, out _))) continue;
                return point;
            }
            return null;
        }
        finally { _campaign.ExitRead(); }
    }
}
