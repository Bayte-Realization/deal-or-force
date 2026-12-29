// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

internal readonly record struct DialTargets(Army Army, SupportFormation Support, Fleet Fleet)
{
    internal (float Latitude, float Longitude) Location(Campaign world, string id) => id switch
    {
        CounterSizes.ArmyId => world.ProvinceMap.CenterOf(Army.ProvinceId),
        CounterSizes.SupportId => LongRangeMovement.Position(world, Support),
        _ => (Fleet.Latitude, Fleet.Longitude)
    };
}

internal readonly record struct DialReading(Vector2 Centre, float Width, (int Inside, int Outside) Hits)
{
    // One centre and four inner edges must hit. Every point just outside belongs to the map.
    internal bool ExactEdges => Hits == (5, 4);
}

public partial class ExportVerification
{
    private static readonly string[] DialIds = { CounterSizes.ArmyId, CounterSizes.SupportId, CounterSizes.FleetId };
    private sealed class DialTour
    {
        public DealOrForceGame Game { get; }
        public bool Touch { get; } = PlatformProfile.Current?.IsTouchPrimary == true;
        public GlobePresentation Globe => Game.VerificationGlobe;
        public DialTargets Targets { get; set; }
        public DialTour(DealOrForceGame game) => Game = game;
    }

    private readonly record struct DialView(DialTour Tour, string Id, bool Flat)
    {
        public string Title => (Flat ? "flat " : "globe ") + Id;
        public bool CompactSupport => Id == CounterSizes.SupportId && Flat && Tour.Touch;
    }

    private async Task VerifyCounterDials(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments || DisplayServer.GetName() == "headless")
            throw new InvalidOperationException("Counter dials need a rendered client with isolated settings.");
        await ConfigureVerificationWindow();
        var tour = new DialTour(game);
        if (tour.Touch && GodotPlatformBridge.EmulatedPhone) GetTree().Root.Size = GodotPlatformBridge.EmulatedCanvas;
        var saved = DialIds.Append(CounterSizes.SharedId).Append("language").Append("ui_shell")
            .ToDictionary(id => id, SettingsCatalog.Chosen);
        var motion = SettingsCatalog.Flag("map_motion_detail");
        var markers = game.VerificationGlobe.MilitaryMarkersEnabled;
        try
        {
            PrepareDials(game);
            await VerifyCounterSizeControls(tour);
            tour.Targets = await PrepareDialTargets(game);
            await CheckDialProjections(tour);
        }
        finally
        {
            foreach (var (key, value) in saved) game.ApplySettingChoice(key, value);
            SetDialDetail(game, motion);
            game.VerificationGlobe.MilitaryMarkersEnabled = markers;
            game.VerificationSelectSupportView(-1);
        }
    }

    private static void SetDialDetail(DealOrForceGame game, bool keep)
    {
        SettingsCatalog.Store("map_motion_detail", keep);
        game.Call("ApplySetting", "map_motion_detail");
    }

    private void PrepareDials(DealOrForceGame game)
    {
        game.VerificationPause();
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        var shell = System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL");
        if (shell is "classic" or "new") game.ApplySettingChoice("ui_shell", shell);
        game.ApplySettingChoice("language", System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") == "russian" ? "russian" : "english");
        foreach (var id in DialIds) SettingsCatalog.Store(id, CounterSizes.Inherit);
        game.ApplySettingChoice(CounterSizes.SharedId, "1.4");
    }

    private async Task<DialTargets> PrepareDialTargets(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        var player = world.NationByTag("RUS");
        game.CommitImmediateCampaignWrite(c =>
        {
            c.FinishStep();
            c.ConfigureSinglePlayer(player.Id);
            c.IsPaused = true;
            if (!c.SupportFormations.Any(f => f.NationId == player.Id)) AddDialBattery(c, player);
        }, refreshHud: false);
        game.VerificationSelectPlayerCountry();
        game.VerificationGlobe.MilitaryMarkersEnabled = true;
        await Wait(.5);
        var army = world.Armies.First(a => a.NationId == player.Id && a.ProvinceId > 0 && a.EmbarkedFleetId < 0);
        var fleet = world.Fleets.Where(f => f.NationId == player.Id).GroupBy(f => (f.Latitude, f.Longitude)).OrderBy(g => g.Count()).First().First();
        var support = world.SupportFormations.Where(f => f.NationId == player.Id).GroupBy(f => f.BaseProvinceId).OrderBy(g => g.Count()).First().First();
        return new DialTargets(army, support, fleet);
    }

    private static void AddDialBattery(Campaign world, Nation player)
    {
        int province = player.CapitalProvinceId;
        world.SupportFormations.Add(new SupportFormation
        {
            Id = world.SupportFormations.Select(x => x.Id).DefaultIfEmpty().Max() + 1,
            NationId = player.Id, TypeId = "artillery_brigade", BaseProvinceId = province,
            ProvinceId = province, StateMapIndex = world.ProvinceMap.ProvinceToState[province]
        });
        world.MarkStrategicChange();
    }

    private async Task CheckDialProjections(DialTour tour)
    {
        var world = tour.Game.VerificationWorld;
        var before = CampaignFingerprint.Of(world);
        var rng = world.Random.State;
        foreach (var flat in new[] { false, true })
            foreach (var id in DialIds) await CheckDial(new DialView(tour, id, flat));
        Check(CampaignFingerprint.Of(world) == before && world.Random.State == rng, "counter settings and camera never issue orders or change the campaign");
    }

    private async Task FocusDial(DialView view)
    {
        var (tour, id, flat) = view;
        var game = tour.Game;
        var place = tour.Targets.Location(game.VerificationWorld, id);
        game.VerificationContinuityView(flat, place.Latitude, place.Longitude, 5.35f);
        await Wait(.45);
        game.VerificationSelectSupportView(id == CounterSizes.SupportId ? tour.Targets.Support.Id : -1);
        await Wait(.2);
        Check(await WaitForCounterArt(() => tour.Globe.VerificationCounterIdle), view.Title + " roster and flags settled");
    }

    private async Task CheckDial(DialView view)
    {
        await FocusDial(view);
        var (tour, id, flat) = view;
        await SweepDialSizes(view);
        await Capture("counter-dials-" + (flat ? "flat-" : "globe-") + id);
        if (id == CounterSizes.SupportId)
            CheckSupportImage(tour.Globe, tour.Targets.Support.Id, view.Title + " after scale");
        if (id == CounterSizes.ArmyId) await CheckDialCamera(view);
        if (view.CompactSupport) await CheckIdleSupport(tour);
        await CheckDialLayer(view);
        if (id == CounterSizes.SupportId)
            await VerifySupportAfterPan(tour.Game, tour.Targets.Support.Id, tour.Touch);
    }

    private async Task SweepDialSizes(DialView view)
    {
        var (tour, id, _) = view;
        var title = view.Title;
        var reference = 0f;
        foreach (var (value, factor) in new[] { ("1.0", 1f), ("0.85", .85f), ("1.25", 1.25f), ("1.5", 1.5f) })
        {
            tour.Game.ApplySettingChoice(id, value);
            if (id == CounterSizes.SupportId)
                Check(tour.Globe.VerificationFrontSupport(tour.Targets.Support.Id, out _),
                    title + " first visible slot after scale " + value);
            await Wait(.22);
            var sample = tour.Globe.VerificationDialReading(id, tour.Targets);
            GD.Print($"COUNTER_DIAL {title} factor={value} width={sample.Width:F3} hit={sample.Hits.Inside} free={sample.Hits.Outside} at={sample.Centre}");
            if (factor == 1f) reference = sample.Width;
            float expected = reference * (tour.Touch ? CounterSizes.TouchFactor(factor, reference) : factor);
            Check(reference > 1 && Math.Abs(sample.Width - expected) < Math.Max(1f, expected * .035f),
                $"{title} {value} absolute size at 140% shared, expected {expected:F2} got {sample.Width:F2}");
            Check(sample.ExactEdges, title + " centre and both sides of all four edges " + value);
        }
    }

    private async Task CheckDialLayer(DialView view)
    {
        var (tour, id, _) = view;
        var title = view.Title;
        var globe = tour.Globe;
        var visible = globe.VerificationDialReading(id, tour.Targets);
        globe.MilitaryMarkersEnabled = false;
        Check(globe.VerificationDialsHidden(visible.Centre), title + " hidden layer rejects tap and marquee immediately");
        globe.MilitaryMarkersEnabled = true;
        await Wait(.55);
        var restored = globe.VerificationDialReading(id, tour.Targets);
        var sameSize = Math.Abs(restored.Width - visible.Width) < 2f;
        Check(restored.ExactEdges && sameSize, title + " restored without an extra size multiplier");
    }

    private async Task CheckIdleSupport(DialTour tour)
    {
        tour.Game.VerificationSelectSupportView(-1);
        tour.Game.ApplySettingChoice(CounterSizes.SupportId, "1.0");
        await Wait(.25);
        var idle = tour.Globe.VerificationDialReading(CounterSizes.SupportId, tour.Targets);
        tour.Game.ApplySettingChoice(CounterSizes.SupportId, "0.85");
        await Wait(.25);
        var compact = tour.Globe.VerificationDialReading(CounterSizes.SupportId, tour.Targets);
        var target = idle.Width > 1f && compact.Width >= Math.Min(36f, idle.Width) - .5f;
        Check(target && compact.ExactEdges, "compact idle support card stays pickable at 85%");
    }

    private async Task CheckDialCamera(DialView view)
    {
        var tour = view.Tour;
        var title = view.Title;
        if (!tour.Touch && !view.Flat) await CheckDialResize(view);
        foreach (var keep in new[] { false, true })
        {
            SetDialDetail(tour.Game, keep);
            await Wait(.2);
            await VerifyCounterDrag(tour.Globe, tour.Touch, keep, title);
            var after = tour.Globe.VerificationDialReading(CounterSizes.ArmyId, tour.Targets);
            await Wait(.3);
            var stable = tour.Globe.VerificationDialReading(CounterSizes.ArmyId, tour.Targets);
            var steady = Math.Abs(after.Width - stable.Width) < .75f && after.Centre.DistanceTo(stable.Centre) < 1f;
            var hits = after.Hits.Inside == 5 && stable.ExactEdges;
            Check(steady && hits, title + " same selectable division and stable size after release, keep detail " + keep);
        }
    }

    private async Task CheckDialResize(DialView view)
    {
        var tour = view.Tour;
        var window = GetTree().Root;
        if (window.Mode != Window.ModeEnum.Windowed || window.Size.Y < 850) return;
        var old = window.Size;
        float Scale() => Math.Abs(tour.Globe.GetViewport().GetScreenTransform().Scale.Y);
        var logical = tour.Globe.VerificationDialReading(CounterSizes.ArmyId, tour.Targets).Width / Scale();
        try
        {
            window.Size = new Vector2I(old.X * 9 / 10, old.Y * 9 / 10);
            await Wait(.6);
            var resized = tour.Globe.VerificationDialReading(CounterSizes.ArmyId, tour.Targets);
            var unchanged = Math.Abs(logical - resized.Width / Scale()) < 1f;
            Check(window.Size != old && unchanged && resized.ExactEdges, view.Title + " fixed camera keeps its counter width and edges across a viewport resize");
        }
        finally { window.Size = old; }
        await Wait(.5);
    }

    private async Task VerifyCounterSizeControls(DialTour tour)
    {
        var game = tour.Game;
        game.VerificationShowSettings("map");
        await Wait(.3);
        try
        {
            var show = game.FindChild("CounterSizesByKind", true, false) as Button;
            var reset = game.FindChild("CounterSizesReset", true, false) as Button;
            Check(show is { ButtonPressed: false } && reset is { Visible: false }, "one folded set of type choices");
            await PressRosterTarget(show, "counter types", tour.Touch);
            await Wait(.2);
            foreach (var id in DialIds) ApplyDialOption(tour, id);
            await Wait(.15);
            await Capture("counter-dials-controls");
            await PressRosterTarget(reset, "reset type sizes", tour.Touch);
            await Wait(.15);
            var shared = DialIds.All(id => SettingsCatalog.Chosen(id) == CounterSizes.Inherit);
            Check(shared && SettingsCatalog.Chosen(CounterSizes.SharedId) == "1.4" && reset is { Visible: false },
                "single tap restores inheritance while preserving shared size");
        }
        finally { game.VerificationHideSettings(); }
    }

    private static OptionButton FindDialOption(DialTour tour, string id)
    {
        var row = tour.Game.FindChild("SettingRow_" + id, true, false) as Control;
        return row?.FindChildren("*", "OptionButton", true, false).OfType<OptionButton>().SingleOrDefault();
    }

    private void ApplyDialOption(DialTour tour, string id)
    {
        var picker = FindDialOption(tour, id);
        var ready = picker is { ItemCount: 5, Selected: 0 } && picker.IsVisibleInTree();
        Check(ready && picker.GetItemText(0) == Loc.Get("counter.sizes.inherit") && (!tour.Touch || picker.Size.Y >= 44), "reachable type picker " + id);
        if (picker is null) return;
        picker.Select(3);
        picker.EmitSignal(OptionButton.SignalName.ItemSelected, 3L);
        Check(SettingsCatalog.Chosen(id) == "1.25", "type picker applies 125% " + id);
    }

    private async Task VerifyCounterDrag(GlobePresentation globe, bool touch, bool keep, string title)
    {
        var point = await PanDialMap(globe, touch);
        var active = globe.VerificationDialMotion;
        SendDialPress(globe.GetViewport(), point, touch, false);
        await WaitForDialCamera(globe);
        var released = globe.VerificationDialMotion;
        GD.Print($"COUNTER_RELEASE {title} keep={keep} active={active} stop={released}");
        var moving = active.Moving && (!touch || active.Drag);
        var detail = !keep || Math.Abs(active.Scale - active.StillScale) < .001f;
        Check(moving && active.HighDetail == keep && detail, title + " drag obeys motion setting " + keep);
        Check(released.Settled && Math.Abs(released.Scale - released.StillScale) < .001f, title + " released map regains resting detail");
    }

    private async Task WaitForDialCamera(GlobePresentation globe)
    {
        var timeout = Time.GetTicksMsec() + 5000;
        do { await Wait(.1); } while (!globe.VerificationDialMotion.Settled && Time.GetTicksMsec() < timeout);
    }

    private async Task<Vector2> PanDialMap(GlobePresentation globe, bool touch)
    {
        var viewport = globe.GetViewport();
        var point = globe.GetGlobalTransformWithCanvas() * (globe.Size * .5f);
        SendDialPress(viewport, point, touch, true);
        var step = new Vector2(18, 0);
        for (int i = 0; i < 3; i++)
        {
            point += step;
            using InputEvent move = touch ? new InputEventScreenDrag { Index = 0, Position = point, Relative = step }
                : new InputEventMouseMotion { Position = point, Relative = step, ButtonMask = MouseButtonMask.Left };
            viewport.PushInput(move, true);
            await Wait(.08);
        }
        return point;
    }

    private static void SendDialPress(Viewport viewport, Vector2 point, bool touch, bool pressed)
    {
        using InputEvent ev = touch ? new InputEventScreenTouch { Index = 0, Position = point, Pressed = pressed }
            : new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = point, Pressed = pressed,
                ButtonMask = pressed ? MouseButtonMask.Left : 0 };
        viewport.PushInput(ev, true);
    }
}

public sealed partial class GlobePresentation
{
    internal (bool Moving, bool Drag, bool HighDetail, bool Settled, float Scale, float StillScale) VerificationDialMotion =>
        (_isActivelyPanning || _dragging, _touchDragRenderScaleActive, _keepMotionDetail,
            !_isActivelyPanning && !_dragging && !_touchDragRenderScaleActive && !_motionScale.Moving,
            _appliedMapScale, _keepMotionDetail ? _baseRestRenderScale : Math.Min(1f, _baseRestRenderScale));

    internal bool VerificationDialsHidden(Vector2 centre)
    {
        var roots = !_armyRoot.IsVisibleInTree() && !_fleetRoot.IsVisibleInTree() && !_supportMarkerRoot.IsVisibleInTree();
        var taps = !TryPickArmyStack(centre, out _) && !TryPickFleet(centre, out _) && !TryPickSupport(centre, out _);
        return roots && taps && NoDialBoxSelection(centre);
    }

    private bool NoDialBoxSelection(Vector2 centre)
    {
        var box = new Rect2(centre - Vector2.One * 3, Vector2.One * 6);
        return ArmiesInScreenRect(box).Count == 0 && FleetsInScreenRect(box).Count == 0 && SupportInScreenRect(box).Count == 0;
    }

    private Sprite3D DialPlate(string id, DialTargets targets)
    {
        if (id == CounterSizes.ArmyId) return VerificationArmyPlate(targets.Army);
        if (id == CounterSizes.SupportId && _supportMapMarkers.TryGetValue(targets.Support.Id, out var battery))
            return battery.Plate;
        if (id == CounterSizes.FleetId && _fleetNodes.TryGetValue(targets.Fleet.Id, out var navy))
            return navy.Plate;
        return null;
    }

    private Sprite3D VerificationArmyPlate(Army army)
    {
        if (!_armyStacks.TryGetValue(ArmyPresentationBucket(_campaign, army), out var marker)) return null;
        return marker.Plate.IsVisibleInTree() ? marker.Plate : MergedArmyPlate(marker);
    }

    private Sprite3D MergedArmyPlate(ArmyStackMarker source)
    {
        // Only a host that actually absorbed this formation is a valid target.
        var groups = _flatMap ? _strategicMerges : _globeMerges;
        foreach (var (host, folded) in groups)
            if (folded.Contains(source) && VisibleCounterPlate(host.Plate)) return host.Plate;
        return null;
    }

    private Vector2 DialPoint(Sprite3D plate, Vector2 offset)
    {
        if (_touchArmyOverview && _touchCardForPlate.TryGetValue(plate, out var card))
            return card.Room.GetCenter() + card.Room.Size * offset * .5f;
        var rect = plate.GetItemRect();
        var local = (rect.GetCenter() + rect.Size * offset * .5f) * plate.PixelSize;
        return _camera.UnprojectPosition(plate.GlobalTransform * new Vector3(local.X, local.Y, 0));
    }

    private bool PicksDialTarget(string id, DialTargets targets, Vector2 p) => id switch
    {
        CounterSizes.ArmyId => TryPickArmyStack(p, out var stack) && stack.Any(a => a.Id == targets.Army.Id),
        CounterSizes.SupportId => TryPickSupport(p, out var found) && found.Id == targets.Support.Id,
        _ => TryPickFleet(p, out var ship) && ship.Id == targets.Fleet.Id
    };

    // Sample the rendered frame's transform without forcing a sync or moving the camera.
    internal DialReading VerificationDialReading(string id, DialTargets targets)
    {
        var plate = DialPlate(id, targets);
        if (!VisibleCounterPlate(plate) || plate.Texture is null) return default;
        var centre = DialPoint(plate, Vector2.Zero);
        int inside = PicksDialTarget(id, targets, centre) ? 1 : 0, outside = 0;
        foreach (var side in new[] { Vector2.Left, Vector2.Right, Vector2.Up, Vector2.Down })
        {
            if (PicksDialTarget(id, targets, DialPoint(plate, side * .94f))) inside++;
            if (!PicksDialTarget(id, targets, DialPoint(plate, side * 1.06f))) outside++;
        }
        var span = DialPoint(plate, Vector2.Left).DistanceTo(DialPoint(plate, Vector2.Right));
        return new DialReading(centre, span * Math.Abs(GetViewport().GetScreenTransform().Scale.Y), (inside, outside));
    }
}
