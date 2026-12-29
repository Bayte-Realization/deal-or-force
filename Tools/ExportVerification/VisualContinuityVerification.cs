using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyArmyCounterHorizon(DealOrForceGame game)
    {
        // Entering observation clears the seat and can replace the preview world.
        // Keep only the identity, then inspect the armies of the active session.
        var home = game.VerificationWorld.Player.Tag;
        game.Call("BeginObserving");
        var world = game.VerificationWorld;
        Check(world.ObserverMode && world.Player is null, "horizon check runs as a neutral observer");
        SettingsCatalog.Store("map_divisions", "all");
        SettingsCatalog.Store("ui_shell", "new");
        game.Call("ApplySetting", "ui_shell");
        world.IsPaused = true;
        game.VerificationContinuityView(false, -31.5f, 108f, 5.85f);
        await Wait(.65);

        // Capture the actual gap between an army reconciliation and the next visibility tick.
        game.VerificationMapProcessing = false;
        try
        {
            var before = game.VerificationArmyHorizon();
            Check(before.TotalBehind > 0 && before.VisibleBehind == 0,
                $"Indian Ocean has counters on the far side, initially hidden ({before.TotalBehind})");
            await Capture("army-horizon-before-refresh");
            game.VerificationReconcileArmyCounters();
            var after = game.VerificationArmyHorizon();
            Check(after.TotalBehind > 0 && after.VisibleBehind == 0,
                $"counter refresh keeps the far side hidden ({after.VisibleBehind}/{after.TotalBehind} visible)");
            await Capture("army-horizon-after-refresh");
        }
        finally { game.VerificationMapProcessing = true; }

        var nation = world.NationByTag(home);
        var army = world.Armies.First(a => a.NationId == nation.Id && a.ProvinceId > 0);
        var centre = world.ProvinceMap.CenterOf(army.ProvinceId);
        game.VerificationContinuityView(false, centre.Latitude, centre.Longitude, 5.8f);
        await Wait(.65);
        var front = game.VerificationArmyCounterScale(army);
        Check(front.Visible && front.Width > 0, "a home army counter on the near side remains visible");
        await Capture("army-horizon-near-side");
    }

    private async Task VerifyArmyCounterScale(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        world.IsPaused = true;
        await ConfigureVerificationWindow();
        if (System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") is "new" or "classic")
        {
            SettingsCatalog.Store("ui_shell", System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL"));
            game.Call("ApplySetting", "ui_shell");
        }
        var army = world.Armies.First(a => a.NationId == world.Player.Id && a.ProvinceId > 0);
        var centre = world.ProvinceMap.CenterOf(army.ProvinceId);
        var before = CampaignFingerprint.Of(world);
        foreach (var flat in new[] { false, true })
        foreach (var distance in new[] { 5.35f, 7.4f })
        {
            game.VerificationContinuityView(flat, centre.Latitude, centre.Longitude, distance);
            await Wait(.6);
            var orientation = game.VerificationCounterPlacement();
            Check(orientation.Initial, $"a new stack starts tangent to the ground, flat={flat}");
            Check(orientation.Snapped, $"a restored stack faces its destination after a snap, flat={flat}");
            Check(orientation.Stationary, $"stationary stack recovers its frame on a scale pass, flat={flat}");
            Check(game.VerificationArmySourceSwitch(army),
                $"an unhydrated snapshot survives projection, live reconciliation and the same snapshot again, flat={flat}");
            var result = game.VerificationArmyCounterScale(army);
            GD.Print($"ARMY_COUNTER_SCALE flat={flat} distance={distance} width={result.Width:F6} max_drift={result.MaxDrift:F7}");
            Check(result.Visible, "stationary army counter is visible at its province");
            Check(result.Width > 0f && result.MaxDrift < .00001f,
                "rebuilding army counters preserves the projected size at a fixed camera");
            await VerifyCounterSizeSetting(game, army, result.Width, flat, distance);
            await Capture($"army-counter-scale-{(flat ? "flat" : "globe")}-{(distance < 6 ? "near" : "far")}");
        }
        Check(before == CampaignFingerprint.Of(world), "army counter refreshes preserve the campaign fingerprint");
        if (Platform.PlatformProfile.Current?.IsTouchPrimary == true) await VerifyTouchArmyCounters(game);
    }

    private async Task VerifyCounterSizeSetting(DealOrForceGame game, Army army, float original, bool flat, float distance)
    {
        var saved = SettingsCatalog.Chosen("map_counter_size");
        void Change(string size)
        {
            SettingsCatalog.Store("map_counter_size", size);
            game.Call("ApplySetting", "map_counter_size");
        }
        try
        {
            Change("1.0");
            var regular = game.VerificationArmyCounterScale(army);
            Change("1.4");
            await Wait(.15);
            var large = game.VerificationArmyCounterScale(army);
            Check(large.Visible && regular.Width > 0f && Math.Abs(large.Width / regular.Width - 1.4f) < .001f &&
                large.MaxDrift < .00001f, "a 140% counter stays enlarged after refreshing the stack");
            var hits = game.VerificationCounterRim(army);
            Check(hits.Inside && !hits.Outside, "the enlarged rim accepts a tap and leaves the ground beyond it free");
            if (distance < 6f) await Capture($"army-large-{(flat ? "flat" : "globe")}");
        }
        finally { Change(saved); }
        Check(Math.Abs(original - game.VerificationArmyCounterScale(army).Width) < .00001f,
            "restoring the counter setting restores its size without reopening the campaign");
    }

    private async Task VerifyVisualContinuity(DealOrForceGame game)
    {
        var world=game.VerificationWorld;
        world.IsPaused=true;
        world.ConfigureSinglePlayer(world.NationByTag("POL").Id);
        game.VerificationAtlasQuality=new QualityProfile();
        game.VerificationSelectPlayerCountry();
        GetTree().Root.Size=new Vector2I(1920,1080);
        foreach(var flat in new[]{false,true})
        {
            game.VerificationContinuityView(flat,52.23f,21.01f,5.35f);
            await Wait(1);
            var stamp=CampaignFingerprint.Of(world);
            game.VerificationMapProcessing=false;
            game.VerificationRiverInset=.18f;
            await Wait(.2);await Capture("river-old-"+(flat?"flat":"globe"));
            game.VerificationRiverInset=TerrainCatalog.Water.RiverInset;
            await Wait(.2);await Capture("river-continuous-"+(flat?"flat":"globe"));
            Check(stamp==CampaignFingerprint.Of(world),"river presentation does not change crossings or campaign state");
            game.VerificationMapProcessing=true;
        }
        await VerifyDeskSelectionClearance(game, inspectLenses: true);
        await VerifySupportProvinceAnchors(game);
        Check(PoliticalPolicies.GoalMet(world,world.Player,new PoliticalAgenda{Goal="peace"})==
              !world.Wars.Any(w=>!w.Ended&&w.Involves(world.Player.Id)),"production F# policy goal runs inside Godot");
    }

    private async Task VerifyDeskLenses(DealOrForceGame game, string label)
    {
        var world = game.VerificationWorld;
        var panel = (Control)game.FindChild("SituationDesk", true, false);
        Check(panel.IsVisibleInTree(), "the classic situation desk is open " + label);
        var buttons = Enum.GetValues<DeskLens>()
            .Select(lens => (Button)panel.FindChild("DeskLens" + lens, true, false)).ToArray();
        foreach (var lens in Enum.GetValues<DeskLens>())
        {
            var button = buttons[(int)lens];
            button.GrabFocus();
            button.EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(.08);
            Check(world.IsPaused && world.Settings["desk.lens"] == lens.ToString(), "desk lens changes immediately while paused");
            Check(button.HasFocus(), "desk lens remains keyboard reachable");
            var purpose = (Label)panel.FindChild("DeskPurpose", true, false);
            var expected = Loc.Get(DeskPurpose(lens)).Trim();
            var sentence = char.ToUpper(expected[0]) + expected[1..].TrimEnd('.') + ".";
            Check(purpose.IsVisibleInTree() && purpose.Text == sentence, $"desk explains {lens} in {label}");
        }
        foreach (var button in buttons)
        {
            var rect = button.GetGlobalRect();
            var bounds = panel.GetGlobalRect();
            Check(button.IsVisibleInTree() && !button.ClipText && button.Size.X + 1 >= button.GetMinimumSize().X,
                "desk caption and count are not clipped " + label + button.Name);
            Check(bounds.HasPoint(rect.Position + Vector2.One) && bounds.HasPoint(rect.End - Vector2.One),
                "wrapped lens stays within the dock");
            Check(!buttons.Any(other => other != button && rect.Intersects(other.GetGlobalRect())), "desk lenses do not overlap");
        }
        await Capture("desk-readable-" + label);
    }

    private static string DeskPurpose(DeskLens lens)=>lens switch
    {
        DeskLens.Security=>"the front, the pockets, and whether anything stands in the way",
        DeskLens.Economy=>"the balance, the debt, and the price of money",
        DeskLens.Society=>"the street, the mood, and how the country carries the war",
        DeskLens.Diplomacy=>"the papers on the table and the friends who are counting",
        _=>"what is ready to be decided, and with what credit"
    };
}

public partial class DealOrForceGame
{
    internal (int TotalBehind, int VisibleBehind) VerificationArmyHorizon() => _globe.VerificationArmyHorizon();
    internal void VerificationReconcileArmyCounters() => _globe.VerificationReconcileArmyCounters();
    internal (bool Initial, bool Snapped, bool Stationary) VerificationCounterPlacement() =>
        _globe.VerificationCounterPlacement();

    internal bool VerificationArmySourceSwitch(Army army) => _globe.VerificationArmySourceSwitch(army);

    internal (bool Visible, float Width, float MaxDrift) VerificationArmyCounterScale(Army army) =>
        _globe.VerificationArmyCounterScale(army);

    internal (bool Inside, bool Outside) VerificationCounterRim(Army army) =>
        _globe.VerificationCounterRim(army);

    internal bool VerificationMapProcessing {set=>_globe.SetProcess(value);}
    internal float VerificationRiverInset {set=>_globe.VerificationRiverInset=value;}
    internal void VerificationContinuityView(bool flat,float latitude,float longitude,float distance)=>
        _globe.VerificationContinuityView(flat,latitude,longitude,distance);
}

public sealed partial class GlobePresentation
{
    internal (int TotalBehind, int VisibleBehind) VerificationArmyHorizon()
    {
        var viewNormal = _camera.GlobalPosition.Normalized();
        var behind = _armyMarkers.Where(marker => marker.Normal.Dot(viewNormal) < -.1f);
        return (behind.Count(), behind.Count(marker => marker.Node.IsVisibleInTree()));
    }

    internal (bool Initial, bool Snapped, bool Stationary) VerificationCounterPlacement()
    {
        // Simulate a hidden stack reused at Kovel. No army or save is changed.
        var key = (-1, -1, -1, -1);
        var marker = new ArmyStackMarker
        {
            Node = new Node3D(), IsLockFreeSynced = true, CachedGeoValid = true, CachedGeoLat = 51.216f, CachedGeoLon = 24.71f
        };
        _armyRoot.AddChild(marker.Node);
        _armyStacks.Add(key, marker);
        try
        {
            bool Correct()
            {
                var expected = PresentationPoint(marker.CachedGeoLat, marker.CachedGeoLon, SurfaceMarkerRadius);
                var normal = _flatMap ? Vector3.Back : expected.Normalized();
                var east = Vector3.Up.Cross(normal).Normalized();
                var north = normal.Cross(east);
                var basis = marker.Node.Basis;
                var width = _flatMap ? _counterWorldPixel * _flatArmyScale : SurfaceCounterWidth(marker.Node);
                return marker.Node.Position.IsEqualApprox(expected) && marker.DisplayPosition.IsEqualApprox(expected) &&
                    marker.TargetPosition.IsEqualApprox(expected) && width > 0f &&
                    basis.X.IsEqualApprox(east * width) && basis.Y.IsEqualApprox(north * width) &&
                    basis.Z.IsEqualApprox(normal * width);
            }
            marker.TargetPosition = ArmyMarkerPositionFromCachedGeo(marker);
            marker.Node.Quaternion = new Quaternion(Vector3.Up, 1.25f);
            StepArmyMarkerMotion(marker, 1f, false);
            var first = Correct();
            marker.CachedGeoLat = -22f;
            marker.CachedGeoLon = 179.99f;
            SnapAllArmyMarkersToTarget();
            var snap = Correct();
            marker.CachedGeoLon = -179.99f;
            SnapArmyMarkerPositions();
            snap &= Correct();
            // Deliberately leave the cached position unchanged.
            marker.Node.Quaternion = new Quaternion(Vector3.Up, 1.25f);
            if (_flatMap) ApplyArmyCounterScale(marker);
            else SizeSurfaceArmyCounter(marker);
            return (first, snap, Correct());
        }
        finally
        {
            _armyStacks.Remove(key);
            marker.Node.Free();
        }
    }

    internal bool VerificationArmySourceSwitch(Army army)
    {
        var visual = new WorldVisualState();
        visual.CaptureFrom(_campaign, CampaignRenderSnapshot.Capture(_campaign, CampaignRenderSnapshot.Empty,
            CountryRankings.Weights.Default, 1));
        void LoadSnapshot() =>
            SyncArmyMarkersLockFree(_campaign.ProvinceMap, visual, FogOfWarActive, CurrentSelectedArmyHash());
        ArmyStackMarker FindSnapshot() => _armyStacks.Values.FirstOrDefault(m =>
            m.IsLockFreeSynced && m.LockFreeArmyIds.Contains(army.Id));
        LoadSnapshot();
        var initial = FindSnapshot();
        if (initial == null || !initial.CachedGeoValid) return false;
        initial.Stack.Clear();
        var anchor = ArmyMarkerPositionFromCachedGeo(initial);
        SnapArmyMarkerPositions();
        if (!initial.Node.Position.IsEqualApprox(anchor) || anchor == Vector3.Zero) return false;

        ReconcileArmyMarkers(_campaign);
        if (!_previousArmyPositions.TryGetValue(army.Id, out var previous) || !previous.IsEqualApprox(anchor))
            return false;
        var live = _armyStacks.Values.FirstOrDefault(m => m.Stack.Contains(army));
        if (live == null || live.IsLockFreeSynced || live.LockFreeArmyIds.Count != 0 ||
            live.LockFreeDisplayArmyIds.Count != 0 || live.EffectiveLeadArmyId != live.Stack[0].Id ||
            live.EffectiveProvinceId != live.Stack[0].ProvinceId) return false;

        LoadSnapshot();
        HydrateLockFreeMarkerStacks(_campaign);
        var restored = FindSnapshot();
        if (restored == null || !restored.Stack.Contains(army)) return false;
        var normal = _flatMap ? Vector3.Back : restored.Node.Position.Normalized();
        return restored.Node.Basis.Z.Normalized().Dot(normal) > .9999f &&
            restored.TargetPosition.IsEqualApprox(anchor);
    }

    internal void VerificationReconcileArmyCounters()
    {
        ReconcileArmyMarkers(_campaign);
        UpdateMilitaryPresentation();
    }

    internal (bool Inside, bool Outside) VerificationCounterRim(Army army)
    {
        if (!_armyStacks.TryGetValue(ArmyPresentationBucket(_campaign, army), out var marker) ||
            marker.Plate.Texture is null) return default;
        var half = marker.Plate.Texture.GetSize().X * marker.Plate.PixelSize * .5f;
        Vector2 At(float x) => _touchArmyOverview && _touchCardForPlate.TryGetValue(marker.Plate, out var card)
            ? card.Room.GetCenter() + Vector2.Right * (x * card.Room.Size.X / 2)
            : _camera.UnprojectPosition(marker.Plate.GlobalTransform * (Vector3.Right * (x * half)));
        var picked = TryPickArmyStack(At(.90f), out var stack, selectableOnly: false) && stack.Any(a => a.Id == army.Id);
        return (picked, TryHitSurfaceArmyCard(marker, At(1.1f), out _));
    }

    internal (bool Visible, float Width, float MaxDrift) VerificationArmyCounterScale(Army army)
    {
        ReconcileArmyMarkers(_campaign);
        var key = ArmyPresentationBucket(_campaign, army);
        if (!_armyStacks.TryGetValue(key, out var marker)) return default;
        UpdateCounterScale(force: true);
        var width = _flatMap ? _counterWorldPixel * _flatArmyScale : SurfaceCounterWidth(marker.Node);
        var maxDrift = MathF.Abs(marker.Node.Scale.X - width);
        for (var attempt = 0; attempt < 6; attempt++)
        {
            ReconcileArmyMarkers(_campaign);
            maxDrift = MathF.Max(maxDrift, MathF.Abs(marker.Node.Scale.X - width));
        }
        return (marker.Node.IsVisibleInTree() && marker.Plate.IsVisibleInTree(), width, maxDrift);
    }

    internal float VerificationRiverInset {set=>_globeMaterial.SetShaderParameter("river_inset",value);}
    internal void VerificationContinuityView(bool flat,float latitude,float longitude,float distance)
    {
        SetShowcasePan(false);SetFreeAutoOrbit(0);SetFreeCamera(false);
        SetFlatMap(flat);SetMapMode(StrategicMapMode.Political);FocusOn(latitude,longitude,distance);
        _pitch=_targetPitch;_yaw=_targetYaw;_distance=_targetDistance;
        _flatX=_targetFlatX;_flatY=_targetFlatY;_flatZoom=_targetFlatZoom;
        ApplyCamera();
    }
}
