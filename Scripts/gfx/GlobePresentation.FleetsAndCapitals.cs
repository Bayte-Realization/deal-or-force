using static DealOrForce.TerritoryLabelLayout;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using DealOrForce.Simulation;
using SourceEarthData = DealOrForce.Simulation.WorldMapSource;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    private readonly List<(Node3D Node, Vector3 Normal)> _capitalMarkers = new();
    private RBush.RBush<SpatialGeoItem<(Node3D Node, Vector3 Normal)>> _capitalRTree;
    private int _capitalRTreeVersion;
    private readonly List<SpatialGeoItem<(Node3D Node, Vector3 Normal)>> _capitalBuildScratch = new();
    private readonly List<(Node3D Node, Vector3 Normal)> _capitalQueryScratch = new();
    private readonly List<(Node3D Node, Vector3 Normal)> _capitalFrustumVisible = new();
    private readonly HashSet<Node3D> _capitalPrevVisible = new();
    private (bool Flat, int LatBucket, int LonBucket, int SpanBucket, int TreeVersion) _capitalBucketKey;
    private readonly List<(Node3D Node, Vector3 Normal)> _fleetMarkers = new();
    private readonly Dictionary<Node3D, Simulation.Fleet> _fleetByMarker = new();
    private readonly Dictionary<int, (Node3D Node, Label3D Count, Sprite3D Plate)> _fleetNodes = new();
    private int _fleetRosterFingerprint = int.MinValue;
    private int _selectedFleetId = -1;
    /// <summary>A fleet's counter as it was last drawn, so that nothing is asked of the engine to find out it is unchanged.</summary>
    private sealed class FleetShown
    {
        public Node3D Node;
        public Label3D Count;
        public Sprite3D Plate, Glow;
        public int NationId, Hulls = -1;
        public uint Colour;
        public bool Chosen;
        public Color Tint = new(0, 0, 0, 0);
        public Vector3 Sent = new(float.NaN, 0, 0);
    }

    private readonly Dictionary<int, FleetShown> _fleetShown = new();
    private readonly HashSet<int> _fleetsThere = new();
    private readonly List<int> _fleetsGone = new();
    private Simulation.Campaign _fleetsBuiltFor;

    /// <summary>
    /// The counters of the fleets there are now. One that joined or left is made or taken away; the rest are kept:
    /// made anew for every launch and every sinking in the world, two hundred counters were 60 ms of one frame on a phone.
    /// </summary>
    private void BuildFleetMarkers(Simulation.Campaign campaign)
    {
        if (!IsInstanceValid(_fleetRoot) || _fleetTexture is null) return;
        if (!ReferenceEquals(_fleetsBuiltFor, campaign))
        {
            foreach (var child in _fleetRoot.GetChildren()) { _fleetRoot.RemoveChild(child); child.QueueFree(); }
            _fleetShown.Clear();
            _fleetNodes.Clear();
            _flatFleetOffsets.Clear();
            _fleetsBuiltFor = campaign;
            _fleetPeriod = FleetPeriodOf(campaign);
        }
        _fleetMarkers.Clear();
        _fleetByMarker.Clear();
        _fleetsThere.Clear();
        InvalidateFlatCounterDensity();
        var navy = campaign.FeatureEnabled("navy");
        foreach (var fleet in campaign.Fleets)
        {
            if (!navy || !CanShowMilitary(fleet.NationId)) continue;
            var nation = campaign.NationById(fleet.NationId);
            if (nation is null) continue;
            if (_fleetShown.TryGetValue(fleet.Id, out var kept) && kept.NationId == fleet.NationId && IsInstanceValid(kept.Node))
            {
                _fleetsThere.Add(fleet.Id);
                var now = _colorByMapIndex.TryGetValue(nation.MapIndex, out var colourNow) ? colourNow : 0x6E7B8BFFu;
                if (now != kept.Colour) { kept.Colour = now; kept.Plate.Modulate = FleetPlateColour(now); }
                _fleetMarkers.Add((kept.Node, SurfacePoint(fleet.Latitude, fleet.Longitude, 1f)));
                _fleetByMarker[kept.Node] = fleet;
                continue;
            }
            if (kept is not null) TakeFleetAway(fleet.Id);
            _fleetsThere.Add(fleet.Id);
            var marker = new Node3D { Name = $"Fleet_{fleet.Id}_{nation.Tag}" };
            marker.Position = LocalSurfacePoint(fleet.Latitude, fleet.Longitude, SurfaceMarkerRadius);
            _fleetRoot.AddChild(marker);
            // A fleet flies its country's colours, the way its provinces are painted in
            // them. A sea full of identical blue counters tells a player nothing about
            // whose sea it is.
            var packed = _colorByMapIndex.TryGetValue(nation.MapIndex, out var owned) ? owned : 0x6E7B8BFFu;
            var plate = new Sprite3D
            {
                Texture = _fleetTexture,
                PixelSize = FleetPlatePixelSize * _counterScale,
                FixedSize = false,
                Billboard = BaseMaterial3D.BillboardModeEnum.Disabled,
                AlphaCut = SpriteBase3D.AlphaCutMode.Discard,
                TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Modulate = FleetPlateColour(packed)
            };
            marker.AddChild(plate);
            var fleetGlow = AttachSelectionGlow(plate, 160, 96, 3);
            fleetGlow.Visible = FleetChosen(fleet.Id);
            var strength = new Label3D
            {
                Name = "FleetHullCount",
                Text = fleet.Hulls.ToString(), Font = PresentationFonts.For("map.counters"),
                FontSize = CounterFontSize(24), PixelSize = FleetTextPixelSize * _counterScale,
                Billboard = BaseMaterial3D.BillboardModeEnum.Disabled, FixedSize = false,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                OutlineSize = 7, Modulate = Ui.Colour("globe.label_province"), OutlineModulate = Ui.Colour("globe.label_province_outline"),
                Position = Vector3.Zero, NoDepthTest = true,
                TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic, RenderPriority = 20
            };
            marker.AddChild(strength);
            _fleetMarkers.Add((marker, marker.Position.Normalized()));
            _fleetByMarker[marker] = fleet;
            _fleetNodes[fleet.Id] = (marker, strength, plate);
            _fleetShown[fleet.Id] = new FleetShown
            {
                Node = marker, Count = strength, Plate = plate, Glow = fleetGlow, NationId = fleet.NationId, Colour = packed,
                Hulls = fleet.Hulls, Chosen = FleetChosen(fleet.Id)
            };
            SizeFleetCounter((marker, strength, plate));
        }
        _fleetsGone.Clear();
        foreach (var id in _fleetShown.Keys)
            if (!_fleetsThere.Contains(id)) _fleetsGone.Add(id);
        foreach (var id in _fleetsGone) TakeFleetAway(id);
    }

    private void TakeFleetAway(int fleetId)
    {
        if (_fleetShown.Remove(fleetId, out var shown) && IsInstanceValid(shown.Node))
        {
            shown.Node.GetParent()?.RemoveChild(shown.Node);
            shown.Node.QueueFree();
        }
        _fleetNodes.Remove(fleetId);
        _flatFleetOffsets.Remove(fleetId);
    }

    private static Color FleetPlateColour(uint packed) =>
        new Color(((packed >> 24) & 0xFF) / 255f, ((packed >> 16) & 0xFF) / 255f, ((packed >> 8) & 0xFF) / 255f, 1f)
            .Lerp(Colors.White, 0.22f) with { A = 0.94f };

    /// <summary>
    /// Fleets move now, so their counters have to follow them. Rebuilding the markers every
    /// frame would be absurd for something that moves three degrees a day, so the nodes are
    /// kept and only their positions are written - and the roster is rebuilt only when the
    /// set of fleets actually changes.
    /// </summary>
    private int _fleetUpdateStateKey = int.MinValue;

    private void UpdateFleetMarkers()
    {
        if (_campaign is null || !IsInstanceValid(_fleetRoot)) return;

        RefreshFleetPeriod(_campaign);
        var fingerprint = HashCode.Combine(_campaign.Fleets.Count, FogOfWarActive, _campaign.Player?.Id, _campaign.Player?.IsHuman, _campaign.FeatureEnabled("navy"));
        foreach (var fleet in _campaign.Fleets) fingerprint = HashCode.Combine(fingerprint, fleet.Id, fleet.NationId);
        if (fingerprint != _fleetRosterFingerprint)
        {
            _fleetRosterFingerprint = fingerprint;
            _fleetUpdateStateKey = int.MinValue;
            BuildFleetMarkers(_campaign);
        }
        var stateKey = HashCode.Combine(fingerprint, _campaign.ElapsedHours, _selectedFleetId, _fleetSelectionStamp, _flatMap);
        if (stateKey == _fleetUpdateStateKey) return;
        _fleetUpdateStateKey = stateKey;
        NoteFleetReading();
        var inBattle = Ui.Colour("military.battle");
        var selected = Ui.Colour("globe.selection");
        var plain = Ui.Colour("globe.label_province");

        for (var index = 0; index < _fleetMarkers.Count; index++)
        {
            var (node, previousNormal) = _fleetMarkers[index];
            if (!IsInstanceValid(node) || !_fleetByMarker.TryGetValue(node, out var fleet)) continue;
            var normal = SurfacePoint(fleet.Latitude, fleet.Longitude, 1f);
            var point = _flatMap ? FlatFleetPosition(fleet.Id, fleet.Latitude, fleet.Longitude)
                : PresentationPoint(fleet.Latitude, fleet.Longitude, SurfaceMarkerRadius);
            if (!_fleetShown.TryGetValue(fleet.Id, out var shown)) continue;
            if (shown.Sent != point || _flatMap)
            {
                shown.Sent = point;
                if (node.Position != point)
                {
                    SendMarker(node, point, _fleetReadSeconds);
                    OrientSurfaceCounter(node, _flatMap ? normal : node.Position.Normalized());
                }
            }
            _fleetMarkers[index] = (node, normal);
            if (_flatMap && previousNormal.DistanceSquaredTo(normal) > 0.00000001f) InvalidateFlatCounterDensity();
            var chosen = FleetChosen(fleet.Id);
            if (chosen != shown.Chosen && IsInstanceValid(shown.Glow))
            {
                shown.Chosen = chosen;
                // Selection changes the frame, never the geometry or click footprint.
                shown.Glow.Visible = chosen;
            }
            if (!IsInstanceValid(shown.Count)) continue;
            if (shown.Hulls != fleet.Hulls)
            {
                shown.Hulls = fleet.Hulls;
                shown.Count.Text = fleet.Hulls.ToString();
            }
            var tint = fleet.InAction ? inBattle : chosen ? selected : plain;
            if (shown.Tint == tint) continue;
            shown.Tint = tint;
            shown.Count.Modulate = tint;
        }
    }

    private bool FleetAnchorVisible(Node3D node) =>
        IsInstanceValid(node) && node.Visible && !_camera.IsPositionBehind(node.GlobalPosition);

    private Sprite3D FleetPlate(Simulation.Fleet fleet) =>
        _fleetNodes.TryGetValue(fleet.Id, out var parts) ? parts.Plate : null;

    private bool TryPickFleet(Vector2 pixel, out Simulation.Fleet fleet)
    {
        fleet = null;
        if (!ArmyAndFleetPickingEnabled) return false;
        var bestDistance = float.MaxValue;
        foreach (var (node, candidate) in _fleetByMarker)
        {
            if (!FleetAnchorVisible(node)) continue;
            if (!TryHitSurfaceCounter(FleetPlate(candidate), pixel, out var distance)) continue;
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            fleet = candidate;
        }
        return fleet is not null;
    }

    public void SelectFleet(int fleetId)
    {
        _selectedFleetId = fleetId;
        _selectedFleetIds.Clear();
        _fleetSelectionStamp++;
    }

    /// <summary>Several fleets at once: the first is the one the panel describes.</summary>
    public void SelectFleets(IEnumerable<int> fleetIds)
    {
        _selectedFleetIds.Clear();
        foreach (var id in fleetIds) _selectedFleetIds.Add(id);
        _selectedFleetId = _selectedFleetIds.Count > 0 ? _selectedFleetIds.Min() : -1;
        _fleetSelectionStamp++;
    }

    private readonly HashSet<int> _selectedFleetIds = new();
    private int _fleetSelectionStamp;

    private bool FleetChosen(int fleetId) => fleetId == _selectedFleetId || _selectedFleetIds.Contains(fleetId);

    /// <summary>The player's own fleets whose counters lie inside a screen rectangle.</summary>
    private List<Simulation.Fleet> FleetsInScreenRect(Rect2 rect)
    {
        var found = new List<Simulation.Fleet>();
        if (!ArmyAndFleetPickingEnabled || _campaign?.Player is null) return found;
        foreach (var (node, candidate) in _fleetByMarker)
        {
            if (!FleetAnchorVisible(node)) continue;
            if (candidate.NationId != _campaign.Player.Id) continue;
            var plate = FleetPlate(candidate);
            if (VisibleCounterPlate(plate) && rect.HasPoint(_camera.UnprojectPosition(plate.GlobalPosition)))
                found.Add(candidate);
        }
        return found;
    }

    private static Texture2D CreateFleetMarkerTexture(Presentation.HarborPeriod period = Presentation.HarborPeriod.Container)
    {
        const int width = 160;
        const int height = 96;
        const int scale = 3;
        const int w = width * scale;
        const int h = height * scale;
        using var image = Image.CreateEmpty(w, h, false, Image.Format.Rgba8);
        var outerDark = new Color(0.03f, 0.06f, 0.09f, 0.98f);
        var frameTeal = new Color(0.24f, 0.46f, 0.56f, 0.98f);
        var brassRim = Ui.Colour("map.counter_rim", 0.96f);
        var bodyTop = new Color(0.09f, 0.17f, 0.24f, 0.96f);
        var bodyBot = new Color(0.05f, 0.10f, 0.15f, 0.96f);
        var bayFill = new Color(0.03f, 0.07f, 0.11f, 0.96f);
        ReadOnlySpan<float> medallions = [27f, 133f];
        var wakeCol = new Color(0.38f, 0.78f, 0.90f, 0.92f);

        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var ux = x / (float)scale;
            var uy = y / (float)scale;
            if (ux < 3f || ux >= width - 3f || uy < 3f || uy >= height - 3f) continue;

            // Rounded corner distance check
            var cx = ux < 11f ? 11f - ux : ux > width - 12f ? ux - (width - 12f) : 0f;
            var cy = uy < 11f ? 11f - uy : uy > height - 12f ? uy - (height - 12f) : 0f;
            var cDist = MathF.Sqrt(cx * cx + cy * cy);
            if (cDist > 8f) continue;

            var t = (uy - 3f) / (height - 6f);
            Color col;
            if (cDist > 6.2f || ux < 5f || ux >= width - 5f || uy < 5f || uy >= height - 5f)
                col = outerDark;
            else if (cDist > 4.2f || ux < 8f || ux >= width - 8f || uy < 8f || uy >= height - 8f)
                col = frameTeal.Lerp(Colors.White, (1f - t) * 0.22f);
            else if (ux < 10f || ux >= width - 10f || uy < 10f || uy >= height - 10f)
                col = brassRim.Darkened(t * 0.25f);
            else
            {
                col = bodyTop.Lerp(bodyBot, t);
                // Top naval header band
                if (uy < 22f)
                    col = col.Lightened(0.14f);
                else if (uy >= 22f && uy < 23.5f)
                    col = brassRim.Darkened(0.18f);

                // Center recessed hull-count bay (leaves middle clear for FleetHullCount text)
                if (ux >= 46f && ux <= 114f && uy >= 26f && uy <= 62f)
                {
                    var bBorder = ux < 47.5f || ux > 112.5f || uy < 27.5f || uy > 60.5f;
                    col = bBorder ? brassRim.Darkened(0.35f) : bayFill;
                }

                // Left & right maritime compass medallions
                foreach (var medX in medallions)
                {
                    var d = MathF.Sqrt((ux - medX) * (ux - medX) + (uy - 44f) * (uy - 44f));
                    if (d <= 11.5f)
                    {
                        if (d >= 9.8f) col = brassRim;
                        else if (d <= 3.2f) col = brassRim.Lightened(0.15f);
                        else col = bayFill.Lightened(0.06f);
                    }
                }
            }

            if (uy is >= 60f and <= 82f) col = FleetProfile(period, new Vector2(ux, uy)) ?? col;
            // Sea wake waves beneath the hull
            if (uy >= 83.5f && uy <= 85.5f && ux >= 22f && ux <= 138f)
            {
                var wave = MathF.Sin((ux - 22f) * 0.35f);
                if (wave > 0.1f) col = col.Lerp(wakeCol, wave * 0.85f);
            }

            image.SetPixel(x, y, col);
        }
        image.Resize(width, height, Image.Interpolation.Lanczos);
        image.GenerateMipmaps();
        return ImageTexture.CreateFromImage(image);
    }

    private static readonly Color FleetIvory = new(0.86f, 0.93f, 0.97f, 1f);
    private static readonly Color FleetSteel = new(0.58f, 0.74f, 0.82f, 1f);

    private static bool AcrossDeck(Vector2 p, float left, float right) => p.X >= left && p.X <= right;

    private static bool Deckhouse(Vector2 p, float roof, Vector2 sides) =>
        p.Y >= roof && AcrossDeck(p, sides.X, sides.Y);

    private static Color? HullStripe(Vector2 p, Vector2 edges, float waterline)
    {
        if (!AcrossDeck(p, edges.X, edges.Y)) return null;
        return p.Y < waterline ? FleetIvory : FleetSteel;
    }

    private static Color? FleetProfile(Presentation.HarborPeriod period, Vector2 p)
    {
        if (period == Presentation.HarborPeriod.Container) return DestroyerProfile(p);
        if (p.Y < 63f) return null;
        if (p.Y < 76f) return period == Presentation.HarborPeriod.Sail ? SailProfile(p) : SteamProfile(p);
        float keel = p.Y - 76f;
        return HullStripe(p, new Vector2(37f + keel * 1.4f, 123f - keel * 2.2f), 79f);
    }

    // Broad gaps between the three sails survive the small, nation-tinted counter.
    private static Color? SailProfile(Vector2 p)
    {
        if (p.Y >= 73f)
        {
            bool mast = AcrossDeck(p, 55, 59) || AcrossDeck(p, 74, 78) || AcrossDeck(p, 94, 98);
            return mast ? FleetSteel : null;
        }
        float rise = 73f - p.Y;
        if (AcrossDeck(p, 39f + rise * 2.2f, 59f)) return FleetIvory;
        if (AcrossDeck(p, 65f + .3f * rise, 87f - .3f * rise)) return FleetIvory;
        return AcrossDeck(p, 94f, 121f - rise * 2.6f) ? FleetIvory : null;
    }

    // Raked funnels above a low forecastle and a short plume blowing aft.
    private static Color? SteamProfile(Vector2 p)
    {
        if (Deckhouse(p, 73f, new Vector2(47, 110))) return FleetIvory;
        if (Deckhouse(p, 69f, new Vector2(98, 106))) return FleetSteel;
        float rake = (73f - p.Y) * .28f;
        if (AcrossDeck(p, 61f - rake, 71f - rake) || AcrossDeck(p, 80f - rake, 90f - rake)) return FleetIvory;
        return p.Y < 67f && AcrossDeck(p, 39f + (p.Y - 63f) * 2.8f, 55f) ? FleetSteel : null;
    }

    // Preserve the original destroyer and its two radar masts on modern cards.
    private static Color? DestroyerProfile(Vector2 p)
    {
        float depth = p.Y - 73f;
        if (depth >= 0f)
            return HullStripe(p, new Vector2(26f + depth * .7f, 136f - depth * 1.4f), 76f);
        if (p.Y < 66f) return AcrossDeck(p, 74, 82) || AcrossDeck(p, 58, 63) ? FleetSteel : null;
        if (AcrossDeck(p, 54f - depth * .8f, 102f + depth * .6f)) return FleetIvory;
        return Foregun(p) ? FleetIvory : null;
    }

    private static bool Foregun(Vector2 p) =>
        Deckhouse(p, 69f, new Vector2(108, 118)) || p.Y is >= 70f and < 71.5f && AcrossDeck(p, 118, 126);

    private int _capitalDestroyedCount = -1;
    private readonly Dictionary<int, (Sprite3D Node, float Latitude, float Longitude, Vector3 Normal)> _capitalsShown = new();
    private readonly HashSet<int> _capitalsThere = new();
    private readonly List<int> _capitalsGone = new();
    private Simulation.Campaign _capitalsBuiltFor;

    /// <summary>
    /// The capitals there are now. One that moved is moved and one that fell is taken away; the rest stay as they are:
    /// all two hundred and fifty were made anew whenever any one moved, 30-56 ms of one frame on a phone, and as much
    /// again for the engine to take in the new ones and bury the old.
    /// </summary>
    private void BuildCapitalMarkers(Simulation.Campaign campaign)
    {
        if (!IsInstanceValid(_capitalRoot) || _capitalTexture is null) return;
        _capitalRevision = campaign.CapitalRevision;
        _capitalDestroyedCount = campaign.DestroyedProvinces.Count;

        if (!ReferenceEquals(_capitalsBuiltFor, campaign))
        {
            foreach (var child in _capitalRoot.GetChildren())
            {
                // QueueFree alone retains the old name until frame end. Rebuilding in that
                // frame made every replacement a generic @Sprite3D, losing its country identity.
                _capitalRoot.RemoveChild(child);
                child.QueueFree();
            }
            _capitalsShown.Clear();
            _capitalsBuiltFor = campaign;
        }
        _capitalsThere.Clear();
        _capitalMarkers.Clear();
        _capitalBuildScratch.Clear();
        _capitalPrevVisible.Clear();
        _capitalFrustumVisible.Clear();

        foreach (var nation in campaign.Nations)
        {
            // Tiny authored countries may have no raster province at all. Retain their
            // authored point, but never use that fallback for a placed, captured capital.
            var unplaced = nation.CapitalProvinceId == 0 && nation.CapitalStateMapIndex == 0 &&
                campaign.StatesOf(nation).Length > 0 && !string.IsNullOrWhiteSpace(nation.CapitalName);
            if (!unplaced && !Simulation.CapitalCore.HasSeat(campaign, nation)) continue;
            var latitude = unplaced ? nation.CapitalLatitude : Simulation.CapitalCore.EffectiveLatitude(campaign, nation);
            var longitude = unplaced ? nation.CapitalLongitude : Simulation.CapitalCore.EffectiveLongitude(campaign, nation);
            if (TerrainGone(latitude, longitude)) continue;
            // A country that has been conquered has nowhere to be governed from, and its
            // marker used to go on standing in the middle of somebody else's country. One
            // the map never placed - too small for the raster - keeps the point it was given.

            _capitalsThere.Add(nation.Id);
            if (_capitalsShown.TryGetValue(nation.Id, out var kept) && IsInstanceValid(kept.Node))
            {
                if (kept.Latitude != latitude || kept.Longitude != longitude)
                {
                    kept = (kept.Node, latitude, longitude, SurfacePoint(latitude, longitude, 1f));
                    _capitalsShown[nation.Id] = kept;
                    PlaceCapitalMarker(kept.Node, kept.Normal);
                }
                var keptEntry = ((Node3D)kept.Node, kept.Normal);
                _capitalMarkers.Add(keptEntry);
                _capitalPrevVisible.Add(kept.Node);
                _capitalBuildScratch.Add(new SpatialGeoItem<(Node3D Node, Vector3 Normal)>(keptEntry, latitude, longitude));
                continue;
            }
            var marker = new Sprite3D
            {
                Name = $"Capital_{nation.Tag}",
                Texture = _capitalTexture,
                FixedSize = false,
                Billboard = BaseMaterial3D.BillboardModeEnum.Disabled,
                AlphaCut = SpriteBase3D.AlphaCutMode.Discard,
                TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Modulate = Ui.Colour("globe.selection")
            };

            marker.Position = LocalSurfacePoint(latitude, longitude, SurfaceMarkerRadius);
            OrientSurfaceCounter(marker, marker.Position.Normalized());
            _capitalRoot.AddChild(marker);
            var normal = marker.Position.Normalized();
            var entry = (marker, normal);
            _capitalMarkers.Add(entry);
            _capitalPrevVisible.Add(marker);
            _capitalBuildScratch.Add(new SpatialGeoItem<(Node3D Node, Vector3 Normal)>(entry, latitude, longitude));
            PlaceCapitalMarker(marker, normal);
            _capitalsShown[nation.Id] = (marker, latitude, longitude, normal);
        }
        _capitalsGone.Clear();
        foreach (var id in _capitalsShown.Keys)
            if (!_capitalsThere.Contains(id)) _capitalsGone.Add(id);
        foreach (var id in _capitalsGone)
        {
            if (!_capitalsShown.Remove(id, out var gone) || !IsInstanceValid(gone.Node)) continue;
            gone.Node.GetParent()?.RemoveChild(gone.Node);
            gone.Node.QueueFree();
        }
        _capitalRTree = new RBush.RBush<SpatialGeoItem<(Node3D Node, Vector3 Normal)>>();
        if (_capitalBuildScratch.Count > 0)
            _capitalRTree.BulkLoad(_capitalBuildScratch);
        _capitalBuildScratch.Clear();
        _capitalRTreeVersion++;
        RankCapitalMarks(campaign);
        _capitalBucketKey = default;
        // Which cities carry the capital's mark and colour is decided when the cities are placed,
        // and with the camera at rest they are not placed again: the star moved to Yekaterinburg
        // and Moscow kept a golden name with no dot under it.
        _cityDirty = true;
    }

    /// <summary>The campaign's capital revision the markers were last built for.</summary>
    private int _capitalRevision = -1;

    private void UpdateMarkerVisibility(
        Node3D root,
        List<(Node3D Node, Vector3 Normal)> markers,
        bool withinLod,
        float horizon = 0.18f)
    {
        if (!TryPrepareMarkerVisibilityRoot(root, withinLod, ref horizon, out var rootTransform, out var rootBasis)) return;

        if (ReferenceEquals(markers, _capitalMarkers) && _capitalRTree is { Count: > 0 })
        {
            var vpSize = ViewportSize();
            ComputeGeoFrustumBounds(vpSize, rootBasis, 5f,
                out var minLat, out var maxLat, out var minLon, out var maxLon, out var fullLon,
                out var latB, out var lonB, out var spanB);
            var capKey = (_flatMap, latB, lonB, spanB, _capitalRTreeVersion);
            if (capKey != _capitalBucketKey)
            {
                _capitalBucketKey = capKey;
                SearchGeoRTree(_capitalRTree, _capitalQueryScratch, minLat, maxLat, minLon, maxLon, fullLon);
                _capitalFrustumVisible.Clear();
                _capitalFrustumVisible.AddRange(_capitalQueryScratch);
            }
            for (var i = 0; i < _capitalMarkers.Count && _capitalPrevVisible.Count > 0; i++)
            {
                var node = _capitalMarkers[i].Node;
                if (IsInstanceValid(node) && node.Visible && _capitalPrevVisible.Contains(node))
                    node.Visible = false;
            }
            _capitalPrevVisible.Clear();
            var capHalfH = _camera.Size * .5f;
            var capVpSize = _camera.GetViewport().GetVisibleRect().Size;
            var capHalfW = capHalfH * capVpSize.X / MathF.Max(1f, capVpSize.Y);
            var capViewNormal = _camera.GlobalPosition.Normalized();
            for (var i = 0; i < _capitalFrustumVisible.Count; i++)
            {
                var marker = _capitalFrustumVisible[i];
                if (!IsInstanceValid(marker.Node)) continue;
                bool vis;
                if (_flatMap)
                {
                    var off = marker.Node.Position - _camera.Position;
                    vis = MathF.Abs(off.X) < capHalfW + .1f && MathF.Abs(off.Y) < capHalfH + .1f;
                }
                else
                {
                    vis = IsOverlaySurfaceMarkerVisible(rootBasis, rootTransform, marker.Normal, marker.Node, capViewNormal, horizon);
                }
                if (marker.Node.Visible != vis) marker.Node.Visible = vis;
                if (vis) _capitalPrevVisible.Add(marker.Node);
            }
            LayoutCapitalMarks(vpSize, rootTransform);
            return;
        }

        // A billboard can protrude around the limb even while its centre is on
        // the hidden hemisphere. Cull by the true surface normal so counters
        // never bleed through the globe or leave a noisy halo around it.
        if (_flatMap)
        {
            var halfHeight = _camera.Size * .5f;
            var viewportSize = _camera.GetViewport().GetVisibleRect().Size;
            var halfWidth = halfHeight * viewportSize.X / Mathf.Max(1f, viewportSize.Y);
            foreach (var marker in markers)
                if (IsInstanceValid(marker.Node))
                {
                    var offset = marker.Node.Position - _camera.Position;
                    var visible = Mathf.Abs(offset.X) < halfWidth + .1f && Mathf.Abs(offset.Y) < halfHeight + .1f;
                    if (marker.Node.Visible != visible) marker.Node.Visible = visible;
                }
            return;
        }
        var viewNormal = _camera.GlobalPosition.Normalized();
        foreach (var marker in markers)
            if (IsInstanceValid(marker.Node))
            {
                var visible = IsOverlaySurfaceMarkerVisible(rootBasis, rootTransform, marker.Normal, marker.Node, viewNormal, horizon);
                if (marker.Node.Visible != visible) marker.Node.Visible = visible;
            }
    }
}
