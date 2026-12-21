using System;
using System.Collections.Generic;
using Godot;
using DealOrForce.Simulation;

namespace DealOrForce;

/// <summary>
/// The player's sea lifts on the map (SeaLift): where the formations are walking to board, the
/// passage the fleet takes, and the march on from the beach - and an anchor beside every
/// formation that is part of one, saying what it is waiting for. Drawn whether or not anything is
/// selected: a lift runs for days on its own, and the map is where a player looks for it.
/// </summary>
public sealed partial class GlobePresentation
{
    private ArrayMesh _seaLiftMesh;
    private MeshInstance3D _seaLiftPreview;
    private ShaderMaterial _seaLiftMaterial;
    private int _seaLiftFingerprint;
    private readonly List<float> _seaLiftCourse = new();
    private static readonly Color SeaLiftInk = new(0.36f, 0.78f, 0.95f);

    private void CreateSeaLiftPreview(Node3D world)
    {
        _seaLiftMesh = new ArrayMesh();
        _seaLiftPreview = new MeshInstance3D
        {
            Name = "SeaLiftRoutes",
            Mesh = _seaLiftMesh,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        world.AddChild(_seaLiftPreview);
    }

    private ShaderMaterial SeaLiftMaterial()
    {
        if (_seaLiftMaterial is not null) return _seaLiftMaterial;
        if (_routeMaterials[0] is not ShaderMaterial move) return null;
        _seaLiftMaterial = (ShaderMaterial)move.Duplicate();
        _seaLiftMaterial.SetShaderParameter("order_color", SeaLiftInk);
        _seaLiftMaterial.SetShaderParameter("support_order", false);
        return _seaLiftMaterial;
    }

    // World data is copied with the route read held. A camera-only frame can then
    // follow a sliding or displaced counter without touching the live army lists.
    private readonly record struct SeaBadge(int FleetId, (int, int, int, int) ArmyKey, string Text);
    private readonly List<SeaBadge> _seaBadges = new();
    private readonly List<(Rect2 Plate, string Text)> _seaBadgeLayout = new();
    private Campaign _seaBadgeWorld;
    private int _seaBadgeRevision;
    private Vector2 _seaBadgeSize;

    private static Fleet FindFleetById(List<Fleet> fleets, int id)
    {
        for (var i = 0; i < fleets.Count; i++)
            if (fleets[i].Id == id) return fleets[i];
        return null;
    }

    private static Army FindArmyById(List<Army> armies, int id)
    {
        for (var i = 0; i < armies.Count; i++)
            if (armies[i].Id == id) return armies[i];
        return null;
    }

    /// <summary>Rebuilt only when a lift, its fleet or one of its formations has moved on.</summary>
    private void UpdateSeaLiftPreview()
    {
        if (_campaign?.ProvinceMap is null || !IsInstanceValid(_seaLiftPreview))
        {
            _seaBadgeWorld = null;
            _seaBadges.Clear();
            return;
        }
        var player = _campaign.Player;
        var fingerprint = HashCode.Combine(player?.Id ?? -1, _flatMap);
        var any = false;
        foreach (var lift in _campaign.SeaLifts)
        {
            if (player is null || lift.NationId != player.Id) continue;
            any = true;
            fingerprint = HashCode.Combine(fingerprint, lift.Id, lift.Stage, lift.ArmyIds.Count, lift.FleetId, lift.PortProvinceId, lift.LandingProvinceId);
            if (FindFleetById(_campaign.Fleets, lift.FleetId) is { } fleet)
                fingerprint = HashCode.Combine(fingerprint,
                    Mathf.RoundToInt(GlobeLineSanity.FiniteOr(fleet.Latitude, 0f) * 4f),
                    Mathf.RoundToInt(GlobeLineSanity.FiniteOr(fleet.Longitude, 0f) * 4f));
            foreach (var id in lift.ArmyIds)
                if (FindArmyById(_campaign.Armies, id) is { } army)
                    fingerprint = HashCode.Combine(fingerprint, army.ProvinceId, army.Route.Count, army.EmbarkedFleetId);
        }
        // Cargo can come from manual boarding, with no SeaLiftOrder at all.
        // Its count affects captions only, never the costlier route mesh.
        var revision = HashCode.Combine(fingerprint, Loc.Revision);
        if (player is not null)
            foreach (var ship in _campaign.Fleets)
                if (ship.NationId == player.Id && ship.Carried.Count > 0)
                    revision = HashCode.Combine(revision, ship.Id, ship.Carried.Count);
        var newWorld = !ReferenceEquals(_seaBadgeWorld, _campaign);
        if (newWorld || revision != _seaBadgeRevision)
        {
            _seaBadgeWorld = _campaign;
            _seaBadgeRevision = revision;
            CaptureSeaBadges();
        }
        if (!newWorld && fingerprint == _seaLiftFingerprint) return;
        _seaLiftFingerprint = fingerprint;
        _seaLiftBatch.Clear();
        var drew = false;
        if (any && SeaLiftMaterial() is { } sea)
        {
            foreach (var lift in _campaign.SeaLifts)
                if (lift.NationId == player.Id) drew |= DrawSeaLift(lift);
            drew &= _seaLiftBatch.Commit(_seaLiftMesh, _routeMaterials[0], sea);
        }
        else _seaLiftMesh.ClearSurfaces();
        _seaLiftPreview.Visible = drew;
    }

    private bool DrawSeaLift(SeaLiftOrder lift)
    {
        var map = _campaign?.ProvinceMap;
        if (map is null) return false;
        var fleet = FindFleetById(_campaign.Fleets, lift.FleetId);
        var drew = false;

        // On foot to the quay: each formation still marching, along the road it is taking.
        if (lift.Stage == 0)
            foreach (var id in lift.ArmyIds)
            {
                if (FindArmyById(_campaign.Armies, id) is not { } army ||
                    !GlobeLineSanity.TryValidateProvinceId(army.ProvinceId, map.ProvinceCount, map.ProvinceCenterCell) ||
                    army.ProvinceId == lift.PortProvinceId) continue;
                if (!TryResolveArmyGeoPoint(army, SurfaceLineRadius, out var startPt)) continue;
                _routePoints.Clear();
                _routePoints.Add(startPt);
                var road = army.PlannedRoute.Count > 0 ? army.PlannedRoute : army.Route;
                foreach (var province in road)
                    if (TryPlanPoint(province, out var pt)) AddRoutePoint(pt);
                if ((road.Count == 0 || road[^1] != lift.PortProvinceId) &&
                    TryPlanPoint(lift.PortProvinceId, out var portPt))
                    AddRoutePoint(portPt);
                if (_routePoints.Count >= 2) drew |= DrawRibbon(_seaLiftBatch, 0, 0f);
            }

        // The passage: from the quay while they gather, from the fleet itself once it sails.
        float fromLatitude, fromLongitude;
        if (lift.Stage >= 1 && fleet is not null && GlobeLineSanity.IsValidGeo(fleet.Latitude, fleet.Longitude))
        {
            fromLatitude = fleet.Latitude;
            fromLongitude = fleet.Longitude;
        }
        else if (!SeaLanes.TryHarbourPoint(map, lift.PortProvinceId, out fromLatitude, out fromLongitude) ||
                 !GlobeLineSanity.IsValidGeo(fromLatitude, fromLongitude))
        {
            return drew;
        }

        if (SeaLanes.TryHarbourPoint(map, lift.LandingProvinceId, out var toLatitude, out var toLongitude) &&
            GlobeLineSanity.IsValidGeo(toLatitude, toLongitude) &&
            SeaLanes.Plan(_campaign, lift.NationId, fromLatitude, fromLongitude, toLatitude, toLongitude, _seaLiftCourse, out _) &&
            TryPresentationPoint(fromLatitude, fromLongitude, SurfaceLineRadius, out var passageStart))
        {
            _routePoints.Clear();
            _routePoints.Add(passageStart);
            for (var i = 0; i + 1 < _seaLiftCourse.Count; i += 2)
            {
                if (TryPresentationPoint(_seaLiftCourse[i], _seaLiftCourse[i + 1], SurfaceLineRadius, out var coursePt))
                    AddRoutePoint(coursePt);
            }
            if (TryPlanPoint(lift.LandingProvinceId, out var beachPt)) AddRoutePoint(beachPt);
            if (_routePoints.Count >= 2) drew |= DrawRibbon(_seaLiftBatch, 1, 0f);
        }

        // And on from the beach to where they were sent.
        if (lift.TargetProvinceId != lift.LandingProvinceId &&
            TryPlanPoint(lift.LandingProvinceId, out var landingPt) &&
            TryPlanPoint(lift.TargetProvinceId, out var targetPt))
        {
            _routePoints.Clear();
            _routePoints.Add(landingPt);
            AddRoutePoint(targetPt);
            if (_routePoints.Count >= 2) drew |= DrawRibbon(_seaLiftBatch, 0, 0f);
        }
        return drew;
    }

    private void CaptureSeaBadges()
    {
        _seaBadges.Clear();
        var player = _campaign.Player;
        if (player is null) return;
        foreach (var lift in _campaign.SeaLifts)
        {
            if (lift.NationId != player.Id) continue;
            var port = RegionCaption(lift.PortProvinceId);
            var landing = RegionCaption(lift.LandingProvinceId);
            if (lift.Stage == 0)
            {
                foreach (var id in lift.ArmyIds)
                {
                    if (FindArmyById(_campaign.Armies, id) is not { } army || army.ProvinceId <= 0) continue;
                    var text = army.ProvinceId == lift.PortProvinceId
                        ? Loc.Format("⚓ waiting for ships at {0}", port)
                        : Loc.Format("⚓ to the ships at {0}", port);
                    var key = ArmyPresentationBucket(_campaign, army);
                    if (!_seaBadges.Exists(b => b.FleetId < 0 && b.ArmyKey == key))
                        _seaBadges.Add(new(-1, key, text));
                }
            }
            else if (FindFleetById(_campaign.Fleets, lift.FleetId) is { } fleet)
            {
                if (fleet.NationId == player.Id && fleet.Carried.Count > 0)
                    _seaBadges.Add(new(fleet.Id, default,
                        Loc.Format("⚓ {0:N0} aboard, landing at {1}", fleet.Carried.Count, landing)));
            }
        }
        // Any other fleet of the player's with formations aboard.
        foreach (var fleet in _campaign.Fleets)
        {
            if (fleet.NationId != player.Id || fleet.Carried.Count == 0 || SeaLift.Holds(_campaign, fleet)) continue;
            _seaBadges.Add(new(fleet.Id, default, Loc.Format("⚓ {0:N0} aboard", fleet.Carried.Count)));
        }
    }

    private void PositionSeaBadges()
    {
        if (_seaBadges.Count == 0 && _seaBadgeLayout.Count == 0) return;
        int count = 0;
        var bounds = new Rect2(Vector2.Zero, Size);
        bool changed = _seaBadgeSize != Size;
        _seaBadgeSize = Size;
        if (_mapApplied && MilitaryMarkersEnabled && ReferenceEquals(_campaign, _seaBadgeWorld) &&
            IsInstanceValid(_camera) && _camera.IsInsideTree())
        {
            foreach (var badge in _seaBadges)
            {
                // Use the displayed plate including density displacement, interpolation
                // and zoom. A geographic point can be far away from that plate.
                Sprite3D plate;
                if (badge.FleetId >= 0)
                {
                    if (!_fleetNodes.TryGetValue(badge.FleetId, out var fleet)) continue;
                    plate = fleet.Plate;
                }
                else
                {
                    if (!_armyStacks.TryGetValue(badge.ArmyKey, out var army)) continue;
                    plate = army.Plate;
                }
                if (!TryCounterScreenRoom(plate, out var r) || !bounds.HasPoint(r.GetCenter()) ||
                    !r.HasArea() || plate.Modulate.A <= .01f || plate.Transparency >= .99f) continue;
                var entry = (new Rect2(r.Position.Round(), r.Size.Ceil()), badge.Text);
                if (count == _seaBadgeLayout.Count) { _seaBadgeLayout.Add(entry); changed = true; }
                else if (_seaBadgeLayout[count] != entry) { _seaBadgeLayout[count] = entry; changed = true; }
                count++;
            }
        }
        if (count < _seaBadgeLayout.Count)
        {
            _seaBadgeLayout.RemoveRange(count, _seaBadgeLayout.Count - count);
            changed = true;
        }
        if (changed) QueueRedraw();
    }

    private void DrawSeaLiftBadges()
    {
        if (_seaBadgeLayout.Count == 0 || !MilitaryMarkersEnabled) return;
        var font = PresentationFonts.For("map.counters");
        if (font is null) return;
        var size = CounterFontSize(Mathf.Clamp((int)Ui.Metric("map.sea_lift_badge_font", 12), 9, 18));
        foreach (var (plate, text) in _seaBadgeLayout)
        {
            var width = Mathf.Ceil(font.GetStringSize(text, HorizontalAlignment.Left, -1, size).X) + 10;
            var height = Mathf.Ceil(font.GetHeight(size)) + 5;
            if (width > Size.X - 4) continue;
            var x = Mathf.Clamp(plate.GetCenter().X - width / 2, 2, Size.X - width - 2);
            var y = plate.End.Y + 3;
            if (y + height > Size.Y - 2) y = plate.Position.Y - 3 - height;
            if (y < 2) continue;
            var box = new Rect2(Mathf.Round(x), y, width, height);
            DrawRect(box, new Color(0.03f, 0.06f, 0.09f, 0.84f), true);
            DrawRect(box, new Color(SeaLiftInk, 0.85f), false, 1f);
            DrawString(font, box.Position + new Vector2(5, 2 + font.GetAscent(size)),
                text, HorizontalAlignment.Left, -1, size, new Color(0.86f, 0.95f, 1f));
        }
    }

    private string RegionCaption(int province)
    {
        var map = _campaign?.ProvinceMap;
        if (map is null || province <= 0 || province > map.ProvinceCount) return "?";
        var index = map.ProvinceToState[province];
        foreach (var state in _campaign.States)
            if (state.MapIndex == index) return state.DisplayName;
        return "?";
    }
}
