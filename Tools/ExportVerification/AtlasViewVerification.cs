using Godot;
using System;
using System.Threading.Tasks;
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class ExportVerification
{
    // Camera positions shared by the desktop and phone comparison. Never edit a player's settings.
    private async Task VerifyAtlasView(DealOrForceGame game)
    {
        await ConfigureVerificationWindow();
        game.VerificationPause();
        Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") == "russian" ? "russian" : "english";
        game.Call("RefreshLocalisedText");
        var world = game.VerificationWorld;
        world.AccessGate.EnterWrite();
        try { world.FinishStep(); world.ConfigureSinglePlayer(world.NationByTag("TUR").Id); }
        finally { world.AccessGate.ExitWrite(); }
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        game.VerificationSelectPlayerCountry();
        var globe = game.VerificationGlobe;
        globe.CountryLabelsEnabled = true;
        game.VerificationRenderWeather = false;
        globe.FogOfWarActive = false;
        await Wait(.6);
        var before = CampaignFingerprint.Of(world);
        GD.Print($"ATLAS_VIEW mode={MapLook.Mode()} size={globe.Size}");
        var views = new (string Name, bool Flat, float Lat, float Lon, float Distance)[]
        {
            ("straits", false, 40.85f, 28.7f, 5.2f),
            ("straits-flat", true, 40.85f, 28.7f, 5.2f),
            ("aegean", false, 39.05f, 26.9f, 6.1f),
            ("alps", false, 46f, 10.1f, 5.62f),
            ("north-africa", false, 28f, 8f, 9.8f),
            ("europe", false, 47f, 16f, 15.8f),
            ("orbit-mid", false, 47f, 16f, 21f),
            ("orbit", false, 47f, 16f, 24f),
            ("orbit-flat", true, 47f, 16f, 24f),
            ("orbit-east", false, 27f, 102f, 24f),
            ("japan", false, 36.2f, 138.5f, 5.8f)
        };
        foreach (var v in views)
        {
            game.VerificationContinuityView(v.Flat, v.Lat, v.Lon, v.Distance);
            await Wait(.75);
            float expectedInk = MapLook.OrbitalPoliticalInk(MapLook.Mode(), v.Flat, v.Distance, 24f);
            float ink = globe.VerificationOrbitalInk;
            Check(Mathf.Abs(ink - expectedInk) <= .002f,
                $"Political shading reaches the live material at {v.Name} ({ink:0.000} of {expectedInk:0.000})");
            if (MapLook.Atlas() && (v.Name is "straits" or "straits-flat" or "aegean") &&
                globe.Size.X >= 1500 && globe.Size.Y >= 700)
            {
                var clear = globe.VerificationCityNameClear("istanbul_tur", out var detail);
                GD.Print($"CITY_INK {v.Name} {detail}");
                Check(clear, $"Istanbul name visible inside the viewport and clear of live counters on {v.Name}");
            }
            await Capture("atlas-" + v.Name);
            if (v.Name == "orbit")
            {
                var previous = globe.SpaceBackdropEnabled;
                try
                {
                    globe.SpaceBackdropEnabled = false;
                    Check(globe.VerificationSky == "plain", "Disabling the sky releases its texture and star material");
                    globe.SpaceBackdropEnabled = true;
                    var stars = MapLook.Atlas() && InterfaceSkin.Metric("shell.space_stars", 0) > 0;
                    Check(globe.VerificationSky == (stars ? "stars" : "picture"),
                        "Restoring the shipped sky selects its map style " + globe.VerificationSky);
                }
                finally { globe.SpaceBackdropEnabled = previous; }
            }
        }
        // On touch profiles the fleet and label passes are staggered. Vary
        // the phase before changing projection to catch a late counter.
        if (MapLook.Atlas() && globe.Size.X >= 1500 && globe.Size.Y >= 700)
        {
            for (int repeat = 0; repeat < 4; repeat++)
            {
                game.VerificationContinuityView(false, 40.85f, 28.7f, 5.2f);
                await Wait(.31 + repeat * .07);
                game.VerificationContinuityView(true, 40.85f, 28.7f, 5.2f);
                await Wait(.71);
                bool clear = globe.VerificationCityNameClear("istanbul_tur", out var detail);
                Check(clear, $"Fleet and city label remain separate after projection switch {repeat} {detail}");
            }
        }
        // Start after capture readback, not in the frame paying for it.
        await Wait(.45);
        var times = new double[96];
        ulong t = Time.GetTicksUsec();
        for (int i = 0; i < times.Length; i++)
        {
            float shift = (i <= 48 ? i : 96 - i) * .035f;
            game.VerificationContinuityView(false, 40.85f, 28.7f + shift, 5.2f);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            ulong now = Time.GetTicksUsec();
            times[i] = (now - t) / 1000d;
            t = now;
        }
        Array.Sort(times);
        GD.Print(FormattableString.Invariant($"ATLAS_VIEW pan={times.Length} median_ms={times[48]:0.00} p95_ms={times[91]:0.00} max_ms={times[^1]:0.00}"));
        Check(CampaignFingerprint.Of(world) == before, "Atlas camera and style comparison leaves the campaign untouched");
    }
}

public sealed partial class GlobePresentation
{
    internal float VerificationOrbitalInk => _globeMaterial.GetShaderParameter("orbital_political_ink").AsSingle();
    internal string VerificationSky => _spaceMesh.Material == _starField && _starField is not null ? "stars"
        : _spaceMaterial.AlbedoTexture is null ? "plain" : "picture";

    internal bool VerificationCityNameClear(string cityId, out string detail)
    {
        detail = "missing or hidden";
        var view = ViewportSize();
        foreach (var pin in _cityPins)
        {
            if (pin.City < 0 || pin.City >= _cities.Count || _cities[pin.City].Id != cityId ||
                !pin.Name.IsVisibleInTree() || pin.TargetAlpha < .5f || pin.Alpha < .5f) continue;
            // Reconstruct from the displayed label and the current camera, independently of the placement cache.
            var label = pin.Name;
            var unit = _flatMap ? 1f : 2f * Mathf.Tan(Mathf.DegToRad(_camera.Fov * .5f)) / view.Y;
            var scale = label.PixelSize / unit;
            var width = CityTextWidth(label.Font, label.FontSize, label.Text) * scale;
            var height = label.FontSize * scale * 1.72f;
            var dot = _camera.UnprojectPosition(pin.Node.GlobalPosition);
            var anchor = dot + new Vector2(label.Offset.X, -label.Offset.Y) * scale;
            float left = label.HorizontalAlignment == HorizontalAlignment.Left ? anchor.X :
                anchor.X - (label.HorizontalAlignment == HorizontalAlignment.Right ? width : width * .5f);
            var ink = new Rect2(left - 2f, anchor.Y - height * .5f, width + 4f, height);
            detail = $"dot={dot} ink={ink} alpha={pin.Alpha} pending={_cityCardsPending} clock={_cityClock:0.00} cards={_cityCardEnd - _cityCardStart}";
            if (width <= 0f || height <= 0f || !new Rect2(2, 2, view.X - 4, view.Y - 4).Encloses(ink)) return false;
            foreach (var army in _armyStacks.Values)
                if (Overlaps(army.Plate)) { detail += " army"; return false; }
            foreach (var support in _supportMapMarkers.Values)
                if (Overlaps(support.Plate)) { detail += " support"; return false; }
            foreach (var fleet in _fleetNodes.Values)
                if (Overlaps(fleet.Plate)) { detail += " fleet"; return false; }
            return true;

            bool Overlaps(Sprite3D plate) => TryCounterScreenRoom(plate, out var box) && box.Grow(4f).Intersects(ink);
        }
        return false;
    }
}
