using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Player-controlled long-range formations on the operational map. The catalogue owns
/// the icons and reach; this layer turns where each formation actually is into a readable
/// counter - at the province it stands in, or, on the road, at sea or in the air, part-way
/// along the step it is making, with the rest of its route drawn dashed in its arm's colour and
/// the days left on the card. Cards are shown at the zoom divisions are, panel or no panel, and
/// picked, boxed and ordered the way divisions are (GlobePresentation._GuiInput).
/// </summary>
public sealed partial class GlobePresentation
{
    // Long-range cards sit just behind land counters, never in front of them, and well clear
    // of the map surface / borders on 16/24-bit mobile depth buffers.
    private const float SupportMarkerDepthBias = .0012f;
    private const float SupportSurfaceDepthFactor = .99975f;
    private static readonly Color CrowdedSupportTint = new(.72f, .75f, .78f, .45f);

    private sealed class SupportMapMarker
    {
        public Node3D Node = null!;
        public Sprite3D Plate = null!;
        public Label3D Readiness = null!;
        public SupportFormation Formation = null!;
        public float Latitude;
        public float Longitude;
        public Vector3 Normal;
        public Vector2 DisplayOffset;
        public Vector2 SlotPitch;
        public bool DisplayFaded;
    }

    private Node3D _supportMarkerRoot = null!;
    private MeshInstance3D _supportRangeNode = null!;
    private ArrayMesh _supportRangeMesh = null!;
    private const int SupportPlateCap = 256;
    private readonly record struct SupportFlag(Nation Owner, Texture2D Texture, ulong VisualId, string FallbackSprite);
    private readonly record struct SupportPlateKey(string Icon, SupportRoleMark Mark, bool Selected, bool Compact,
        Color Accent, string NationalColor, ulong FlagId, string FallbackSprite);
    private readonly Dictionary<SupportPlateKey, (Texture2D Texture, LinkedListNode<SupportPlateKey> Node)> _supportPlates = new();
    private readonly LinkedList<SupportPlateKey> _supportPlatesLru = new();
    private readonly Dictionary<int, SupportMapMarker> _supportMapMarkers = new();
    private readonly Dictionary<string, Image> _supportCutoutIcons = new();
    private readonly List<(Node3D Node, Vector3 Normal)> _supportVisibility = new();
    private Campaign _supportMarkedCampaign;
    private int _supportRosterFingerprint = int.MinValue;
    private int _supportRangeFingerprint = int.MinValue;
    private readonly HashSet<int> _selectedSupportIds = new();
    private bool _supportOverlay;
    private bool _showAllSupportRanges;
    private bool _supportRangePending;
    private bool _supportSelectionPaintPending;
    private double _supportPresentationDelay;
    private float _supportRangeFlatX = float.NaN;
    private float _supportRangeFlatZoom = float.NaN;
    private float _supportRangeViewDistance = float.NaN;
    private Vector3 _supportRangeCamNormal;
    private bool _supportRangeProjection;
    private Vector2 _supportRangeViewport;
    private ulong _nextSupportRangeRefreshMs;
    private readonly List<(SupportFormation Formation, SupportTypeDefinition Type, bool Selected)> _supportRingsScratch = new();
    private readonly List<(SupportFormation Formation, bool Selected)> _supportPathsScratch = new();
    private readonly HashSet<(int Base, string Type, string Mission, bool Selected)> _supportDedupScratch = new();
    private readonly List<Vector3> _supportRangeVerts = new();
    private readonly List<Color> _supportRangeColors = new();
    private readonly Godot.Collections.Array _supportRangeArrays = new();
    public bool SupportCommandMode { get; set; }
    /// <summary>A strike target is being named in the panel: the next left click on the map is its.</summary>
    public bool SupportRebaseArmed { get; set; }
    public event Action<List<SupportFormation>> SupportBoxPicked;
    /// <summary>A box over the map: the divisions and the formations in it, one selection.</summary>
    public event Action<IReadOnlyList<Simulation.Army>, List<SupportFormation>> SelectionBoxPicked;
    // Days left for the cards of moving formations, recomputed when the formation has moved on.
    private readonly Dictionary<int, ((long Day, int Route, float Progress) Key, int Days)> _supportEta = new();
    private (int Province, int Selection, long Hours, string Text) _supportMoveTip = (-1, 0, -1, "");

    /// <summary>The roster extends the marker distance. Coverage is a separate, explicit preview.</summary>
    public bool SupportOverlay
    {
        get => _supportOverlay;
        set
        {
            if (_supportOverlay == value) return;
            _supportOverlay = value;
            if (!value)
            {
                SupportCommandMode = false;
                SupportRebaseArmed = false;
                ShowAllSupportRanges = false;
            }
            RequestMapRedraw();
        }
    }

    public bool ShowAllSupportRanges
    {
        get => _showAllSupportRanges;
        set
        {
            var preview = value && _supportOverlay;
            if (_showAllSupportRanges == preview) return;
            _showAllSupportRanges = preview;
            InvalidateSupportReach();
        }
    }

    private bool HasSupportReach => _selectedSupportIds.Count != 0 || _showAllSupportRanges;

    /// <summary>Several formations selected at once - the panel's selection, mirrored on the map.</summary>
    public void SelectSupportFormations(IEnumerable<int> ids)
    {
        var next = ids as HashSet<int> ?? ids.ToHashSet();
        if (_selectedSupportIds.SetEquals(next)) return;
        _selectedSupportIds.Clear();
        _selectedSupportIds.UnionWith(next);
        _showAllSupportRanges = false;
        _supportSelectionPaintPending = true;
        InvalidateSupportReach();
        InvalidateFlatCounterDensity();
    }

    /// <summary>The colour of an arm: sky blue aircraft, teal drones, amber guns, red missile brigades.</summary>
    private static Color SupportArmColour(SupportKind kind) => kind switch
    {
        SupportKind.Air => Ui.Colour("support.air"),
        SupportKind.Drone => Ui.Colour("support.drone"),
        SupportKind.AirDefence => Ui.Colour("support.air_defence"),
        _ => Ui.Colour("support.artillery")
    };

    private void CreateSupportPresentation(Node3D world)
    {
        _supportMarkerRoot = new Node3D { Name = "LongRangeBases" };
        world.AddChild(_supportMarkerRoot);
        _supportRangeMesh = new ArrayMesh();
        _supportRangeArrays.Resize((int)Mesh.ArrayType.Max);
        _supportRangeNode = new MeshInstance3D
        {
            Name = "SelectedLongRangeReach",
            Mesh = _supportRangeMesh,
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                VertexColorUseAsAlbedo = true,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                CullMode = BaseMaterial3D.CullModeEnum.Disabled
            },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        world.AddChild(_supportRangeNode);
    }

    public void SelectSupportFormation(int formationId) =>
        SelectSupportFormations(formationId >= 0 ? new[] { formationId } : Array.Empty<int>());

    private void InvalidateSupportReach()
    {
        // A simulation writer can delay drawing the new selection. Erasing the old mesh
        // only touches the view and must succeed even while that writer holds the world.
        ClearSupportReach();
        BuildSupportRange();
        RequestMapRedraw();
    }

    private void ClearSupportReach()
    {
        _supportRangePending = false;
        if (!IsInstanceValid(_supportRangeNode)) return;
        _supportRangeNode.Visible = false;
        if (_supportRangeMesh.GetSurfaceCount() != 0) _supportRangeMesh.ClearSurfaces();
        _supportRingsScratch.Clear();
        _supportPathsScratch.Clear();
    }

    private void UpdateSupportPresentation(double delta)
    {
        if (!IsInstanceValid(_supportMarkerRoot)) return;
        // Out to the zoom divisions are drawn at, panel or no panel: a formation that cannot be seen
        // where the divisions are cannot be selected beside them.
        var show = MilitaryMarkersEnabled && _campaign?.Player is not null && _campaign.FeatureEnabled("long_range_forces") &&
                   (_flatMap || ViewDistance <= Ui.Metric(_supportOverlay ? "support.overlay_distance" : "support.marker_distance", _supportOverlay ? 17f : 10.8f));
        _supportMarkerRoot.Visible = show;
        _supportRangeNode.Visible = show && HasSupportReach &&
                                    _supportRangeMesh.GetSurfaceCount() > 0;
        if (!show || _campaign?.ProvinceMap is null || !IsInstanceValid(_camera)) return;
        if (_supportRangePending || _supportSelectionPaintPending) BuildSupportRange();
        _supportPresentationDelay += delta;
        if (_supportPresentationDelay >= .35 || !ReferenceEquals(_supportMarkedCampaign, _campaign))
        {
            _supportPresentationDelay = 0;
            SyncSupportMarkers();
        }
        ReprojectSupportMarkers();
        // Slots remain surface-local; use their actual normal for horizon culling.
        var camPos = _camera.GlobalPosition;
        var hasView = GlobeLineSanity.TrySafeNormalize(ToNum(camPos), out var viewNormalNum);
        var viewNormal = ToGd(viewNormalNum);
        var camLen = GlobeLineSanity.IsFinite(ToNum(camPos)) ? camPos.Length() : GlobeRadius;
        var horizon = GlobeRadius / Math.Max(GlobeRadius, camLen) + .002f;
        if (hasView)
            foreach (var marker in _supportMapMarkers.Values)
                if (!_flatMap && IsInstanceValid(marker.Node))
                {
                    var visible = GlobeLineSanity.TrySafeNormalize(ToNum(marker.Node.GlobalPosition), out var markerNorm) &&
                        ToGd(markerNorm).Dot(viewNormal) > horizon;
                    if (marker.Node.Visible != visible) marker.Node.Visible = visible;
                }
        if (_flatMap) UpdateMarkerVisibility(_supportMarkerRoot, _supportVisibility, true);
        // A standby outline or a moving trail can be entirely behind the horizon.
        // Its empty mesh must still be rebuilt when the camera turns back.
        if (!HasSupportReach || _supportRangePending) return;
        if (Time.GetTicksMsec() >= _nextSupportRangeRefreshMs && SupportViewChanged()) BuildSupportRange();
    }

    private bool SupportViewChanged()
    {
        if (_supportRangeProjection != _flatMap || _supportRangeViewport != Size) return true;
        if (MathF.Abs(_supportRangeFlatZoom - _flatZoom) > 0.025f) return true;
        if (MathF.Abs(_supportRangeViewDistance - ViewDistance) > 0.12f) return true;
        if (float.IsNaN(_supportRangeFlatX)) return true;
        return _flatMap ? MathF.Abs(_supportRangeFlatX - _flatX) >= 1.5f
            : _supportRangeCamNormal.Dot(_camera.GlobalPosition.Normalized()) < 0.9985f;
    }

    private readonly List<SupportFormation> _supportOwnedScratch = new();

    private static int CompareSupportOrder(SupportFormation a, SupportFormation b)
    {
        var cmp = a.StateMapIndex.CompareTo(b.StateMapIndex);
        return cmp != 0 ? cmp : a.Id.CompareTo(b.Id);
    }

    private void SyncSupportMarkers()
    {
        var player = _campaign?.Player;
        var map = _campaign?.ProvinceMap;
        if (player is null || map is null) return;
        // Every formation of ours that is anywhere on the map - deployed, on the road, deploying or
        // cut off. There is no "off the map" any more, so there is nothing to leave out.
        var owned = _supportOwnedScratch;
        owned.Clear();
        var formations = _campaign.SupportFormations;
        for (var i = 0; i < formations.Count; i++)
        {
            var f = formations[i];
            if (f.NationId != player.Id || !SupportCore.Enabled(_campaign, f.TypeId)) continue;
            var at = LongRangeMovement.At(f);
            if (at > 0 && at <= map.ProvinceCount) owned.Add(f);
        }
        owned.Sort(CompareSupportOrder);
        var hash = new HashCode();
        hash.Add(player.Id);
        foreach (var formation in owned)
        {
            hash.Add(formation.Id);
            hash.Add(formation.TypeId);
        }
        var fingerprint = hash.ToHashCode();
        var reachHash = new HashCode();
        foreach (var formation in owned)
        {
            reachHash.Add(formation.Id); reachHash.Add(formation.BaseProvinceId); reachHash.Add(formation.ProvinceId);
            reachHash.Add(MapOverlaySyncRules.SupportRouteKey(formation));
            reachHash.Add((int)(formation.MoveProgress * 16f));
            reachHash.Add(formation.Mission); reachHash.Add(SupportCore.Displaced(_campaign, formation));
        }
        var reachFingerprint = reachHash.ToHashCode();
        var reachChanged = _supportRangeFingerprint != reachFingerprint;
        _supportRangeFingerprint = reachFingerprint;
        if (ReferenceEquals(_supportMarkedCampaign, _campaign) && fingerprint == _supportRosterFingerprint)
        {
            var moved = false;
            var flag = default(SupportFlag);
            foreach (var formation in owned)
                if (_supportMapMarkers.TryGetValue(formation.Id, out var marker))
                {
                    moved |= MoveSupportMarker(marker, formation);
                    PaintSupportMarkerInPass(marker, formation, ref flag);
                }
            if (moved)
            {
                _supportVisibility.Clear();
                foreach (var marker in _supportMapMarkers.Values) _supportVisibility.Add((marker.Node, marker.Normal));
                InvalidateFlatCounterDensity();
                LayoutSupportCounters();
            }
            if (reachChanged) BuildSupportRange();
            return;
        }
        _supportMarkedCampaign = _campaign;
        _supportRosterFingerprint = fingerprint;
        foreach (var marker in _supportMapMarkers.Values)
        {
            _supportMarkerRoot.RemoveChild(marker.Node);
            marker.Node.QueueFree();
        }
        _supportMapMarkers.Clear();
        _supportVisibility.Clear();
        InvalidateFlatCounterDensity();
        foreach (var formation in owned)
        {
            if (!SupportTypeCatalog.TryGet(formation.TypeId, out _)) continue;
            var center = LongRangeMovement.Position(_campaign, formation);
            // Geography is not a collision-avoidance slot: keep the true formation anchor.
            var latitude = center.Latitude;
            var longitude = center.Longitude;
            var node = new Node3D { Name = $"LongRange_{formation.Id}" };
            _supportMarkerRoot.AddChild(node);
            // Paint once after reconciling the selection below, before laying out the cards.
            var plate = new Sprite3D
            {
                Name = "SupportCard", Billboard = BaseMaterial3D.BillboardModeEnum.Disabled,
                // Keep one material as the camera moves between clear and crowded bases.
                AlphaCut = SpriteBase3D.AlphaCutMode.OpaquePrepass,
                TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                RenderPriority = 6, NoDepthTest = false
            };
            node.AddChild(plate);
            var readiness = new Label3D
            {
                Font = PresentationFonts.For("map.counters"),
                FontSize = CounterFontSize(40), OutlineSize = 6, LineSpacing = -6f, Offset = new Vector2(48f, -17f),
                RenderPriority = 8, OutlineRenderPriority = 7,
                TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
                Name = "SupportReadiness", Billboard = BaseMaterial3D.BillboardModeEnum.Disabled,
                NoDepthTest = false,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Modulate = new Color(.91f, .95f, .96f)
            };
            node.AddChild(readiness);
            var normal = SurfacePoint(latitude, longitude, 1f).Normalized();
            var marker = new SupportMapMarker
            {
                Node = node, Plate = plate, Readiness = readiness,
                Formation = formation, Latitude = latitude, Longitude = longitude, Normal = normal
            };
            _supportMapMarkers[formation.Id] = marker;
            _supportVisibility.Add((node, normal));
            ReanchorSupportMarker(marker);
        }
        _selectedSupportIds.RemoveWhere(id => !_supportMapMarkers.ContainsKey(id));
        RefreshSupportMarkerSelection();
        LayoutSupportCounters();
        BuildSupportRange();
    }

    /// <summary>The card follows the formation along its road: true when it moved.</summary>
    private bool MoveSupportMarker(SupportMapMarker marker, SupportFormation formation)
    {
        var (latitude, longitude) = LongRangeMovement.Position(_campaign, formation);
        if (MathF.Abs(latitude - marker.Latitude) < .0001f && MathF.Abs(longitude - marker.Longitude) < .0001f) return false;
        marker.Latitude = latitude;
        marker.Longitude = longitude;
        marker.Normal = SurfacePoint(latitude, longitude, 1f).Normalized();
        ReanchorSupportMarker(marker);
        return true;
    }

    /// <summary>Days until a moving formation works again, kept until it has moved on.</summary>
    private int SupportEta(SupportFormation formation)
    {
        var key = ((long)_campaign.ElapsedDays, MapOverlaySyncRules.SupportRouteKey(formation), formation.MoveProgress);
        if (_supportEta.TryGetValue(formation.Id, out var known) && known.Key == key) return known.Days;
        var days = LongRangeMovement.DaysLeft(_campaign, formation);
        _supportEta[formation.Id] = (key, days);
        return days;
    }

    private float FlatSupportScale(SupportMapMarker marker) =>
        _flatIdleSupportScale != _flatSupportScale && (_flatStrategicCounters || !_selectedSupportIds.Contains(marker.Formation.Id))
            ? _flatIdleSupportScale : _flatSupportScale;

    private void ReanchorSupportMarker(SupportMapMarker marker)
    {
        SetSupportOffset(marker, Vector2.Zero, Vector3.Zero);
        PlaceSupportMarker(marker);
    }

    // A zoom can resize the card several frames before the next collision pass.
    // Keep its slot and leader until layout can validate them together.
    private void PlaceSupportMarker(SupportMapMarker marker)
    {
        marker.Node.Position = SupportPoint(marker.Latitude, marker.Longitude);
        var flatScale = MathF.Max(.00001f, _counterWorldPixel);
        marker.Node.Scale = Vector3.One * (_flatMap ? flatScale * FlatSupportScale(marker) : SurfaceCounterWidth(marker.Node, "support"));
        OrientSurfaceCounter(marker.Node, marker.Node.Position.Normalized());
        marker.Readiness.FontSize = CounterFontSize(_flatMap && _flatStrategicCounters ? 56 : 40);
        marker.Plate.FixedSize = marker.Readiness.FixedSize = false;
        // Laid out in card pixels (96x56) so both projections share exact glyph proportions.
        var platePixel = _flatMap
            ? Math.Clamp(Ui.Metric("support.flat_counter_width", 64f), 40f, 96f) / 96f
            : 1f / 96f;
        marker.Plate.PixelSize = platePixel;
        marker.Readiness.PixelSize = platePixel * .34f;
        marker.Readiness.Visible = SupportReadinessVisible(marker);
        marker.Readiness.Width = 0f;
        marker.Readiness.RenderPriority = 8;
        marker.Readiness.HorizontalAlignment = HorizontalAlignment.Center;
        marker.Readiness.VerticalAlignment = VerticalAlignment.Center;
    }

    // Resolve the exact flag shown in the country UI first. Enumerating all the
    // political flag variants is only necessary if that texture is unavailable.
    private SupportFlag ResolveSupportFlag(Nation owner)
    {
        if (owner is null) return default;
        var texture = DealOrForceGame.FlagTextureFor(owner.Tag);
        var fallback = "";
        if (texture is null || !IsInstanceValid(texture))
        {
            fallback = FlagSpriteFor(owner);
            texture = DealOrForceGame.FlagSpriteTexture(fallback);
            if (texture is not null && !IsInstanceValid(texture)) texture = null;
        }
        return new SupportFlag(owner, texture, texture?.GetInstanceId() ?? 0, fallback);
    }

    // Single-card refreshes (e.g. a change of map detail) get a fresh reading too.
    private void PaintSupportMarker(SupportMapMarker marker, SupportFormation formation)
    {
        var flag = default(SupportFlag);
        PaintSupportMarkerInPass(marker, formation, ref flag);
    }

    private void PaintSupportMarkerInPass(SupportMapMarker marker, SupportFormation formation, ref SupportFlag flag)
    {
        marker.Formation = formation;
        var moving = formation.Route.Count > 0 || formation.DeployDaysLeft > 0;
        var displaced = !moving && SupportCore.Displaced(_campaign, formation);
        ApplySupportPlate(marker, displaced, ref flag);
        var targetMod = marker.DisplayFaded ? CrowdedSupportTint : Colors.White;
        if (marker.Plate.Modulate != targetMod) marker.Plate.Modulate = targetMod;
        var mission = SupportStatus(formation, displaced);
        var readiness = Math.Clamp((int)MathF.Round(formation.Strength * 100f), 0, 100) + "%" +
            (_flatMap && _flatStrategicCounters ? "" : "\n" + mission);
        if (marker.Readiness.Text != readiness) marker.Readiness.Text = readiness;
        marker.Readiness.Modulate = formation.Strength >= .7f ? Ui.Colour("support.ready") :
            formation.Strength >= .35f ? Ui.Colour("support.depleted") : Ui.Colour("support.critical");
        marker.Readiness.Visible = SupportReadinessVisible(marker);
        marker.Readiness.PixelSize = marker.Plate.PixelSize * .34f;
        if (_flatMap)
        {
            marker.Node.SetMeta("flat_counter_width", marker.Plate.Texture.GetWidth() * marker.Plate.PixelSize);
        }
    }

    private void ApplySupportPlate(SupportMapMarker marker, bool displaced, ref SupportFlag flag)
    {
        var formation = marker.Formation;
        if (!SupportTypeCatalog.TryGet(formation.TypeId, out var type)) return;
        var icon = SpriteCatalog.TextureOf($"icon_{type.Icon}", $"res://game/gfx/interface/icons/icon_{type.Icon}.png");
        // Selection can be repainted before the next roster sync.
        var owner = _campaign.NationById(formation.NationId);
        if (!ReferenceEquals(flag.Owner, owner)) flag = ResolveSupportFlag(owner);
        var selected = _selectedSupportIds.Contains(formation.Id);
        var compact = _flatMap && (_flatStrategicCounters || !selected);
        var mark = SupportRoleMark.Resolve(formation.TypeId, type.Icon, icon);
        var tint = displaced ? Ui.Colour("support.displaced") : SupportArmColour(type.Kind);
        var plate = SupportPlate(icon, mark, selected, compact, tint, flag);
        if (!ReferenceEquals(marker.Plate.Texture, plate)) marker.Plate.Texture = plate;
        SizeSupportPlate(marker, compact ? FlatSymbol.IdleSupport : FlatSymbol.Support);
    }

    private void SizeSupportPlate(SupportMapMarker marker, FlatSymbol symbol)
    {
        // The compact plate can be below the touch minimum even at tactical zoom.
        if (_flatMap && _flatIdleSupportScale != _flatSupportScale)
            marker.Node.Scale = Vector3.One * MathF.Max(.00001f, _counterWorldPixel) *
                (symbol == FlatSymbol.IdleSupport ? _flatIdleSupportScale : _flatSupportScale);
        var width = _flatMap ? FlatCounterPixels(symbol) : 1f;
        marker.Plate.PixelSize = width / marker.Plate.Texture.GetWidth();
    }

    private string SupportStatus(SupportFormation formation, bool displaced)
    {
        if (formation.CutOff) return Loc.Get("ISOLATED");
        if (formation.Route.Count > 0) return Loc.Format("→ {0} d", SupportEta(formation));
        if (formation.DeployDaysLeft > 0) return Loc.Get("DEPLOY");
        return displaced ? "!" : SupportMissionLabel(formation);
    }

    private static string SupportMissionLabel(SupportFormation formation) => formation.Mission switch
    {
        SupportCore.MissionCloseAirSupport => Loc.Get("FIRE"),
        SupportCore.MissionAirSuperiority => Loc.Get("AIR"),
        SupportCore.MissionInterdiction => Loc.Get("RAID"),
        AirReconnaissance.Mission => Loc.Get("RECON"),
        _ => Loc.Get("REST")
    };

    private bool SupportReadinessVisible(SupportMapMarker marker) =>
        !marker.DisplayFaded && (!_flatMap || (!_flatStrategicCounters && _selectedSupportIds.Contains(marker.Formation.Id)));

    private void RefreshSupportMarkerSelection()
    {
        _supportSelectionPaintPending = false;
        var flag = default(SupportFlag);
        foreach (var marker in _supportMapMarkers.Values)
        {
            // Selection changes the frame, not the card's size or click footprint.
            marker.Plate.Scale = Vector3.One;
            marker.Readiness.Scale = marker.Plate.Scale;
            PaintSupportMarkerInPass(marker, marker.Formation, ref flag);
        }
    }

    private void ReprojectSupportMarkers(bool forceLayout = false)
    {
        foreach (var marker in _supportMapMarkers.Values)
            if (IsInstanceValid(marker.Node))
            {
                if (forceLayout) ReanchorSupportMarker(marker);
                else
                {
                    var position = SupportPoint(marker.Latitude, marker.Longitude);
                    if (_flatMap)
                    {
                        if (marker.Node.Position != position) marker.Node.Position = position;
                        continue;
                    }
                    SendMarker(marker.Node, position, _supportReadSeconds);
                    OrientSurfaceCounter(marker.Node, marker.Node.Position.Normalized());
                    SizeSurfaceSupport(marker.Node);
                }
            }
        if (forceLayout) RefreshSupportMarkerSelection();
        if (_supportRangeProjection != _flatMap) BuildSupportRange();
    }

    private void SizeSurfaceSupport(Node3D node)
    {
        var width = SurfaceCounterWidth(node, "support");
        if (MathF.Abs(node.Scale.X - width) > .00001f) node.Scale = Vector3.One * width;
    }

    private bool IsVisibleSupportMarker(SupportMapMarker marker) =>
        IsInstanceValid(marker.Node) && marker.Node.Visible && !_camera.IsPositionBehind(marker.Node.GlobalPosition);

    private bool SupportLayerPickable =>
        MilitaryPickingEnabled && IsInstanceValid(_supportMarkerRoot) && _supportMarkerRoot.IsVisibleInTree();

    private bool TryPickSupport(Vector2 pixel, out SupportFormation formation)
    {
        formation = null!;
        if (!SupportLayerPickable) return false;
        var best = float.MaxValue;
        foreach (var marker in _supportMapMarkers.Values)
        {
            if (!IsVisibleSupportMarker(marker)) continue;
            if (!TryHitSurfaceCounter(marker.Plate, pixel, out var distance)) continue;
            if (distance >= best) continue;
            best = distance;
            formation = marker.Formation;
        }
        if (formation is null) return false;
        return true;
    }

    private List<SupportFormation> SupportInScreenRect(Rect2 rect) =>
        !SupportLayerPickable ? new List<SupportFormation>() :
        _supportMapMarkers.Values.Where(m => IsInstanceValid(m.Node) && VisibleCounterPlate(m.Plate) &&
            !_camera.IsPositionBehind(m.Plate.GlobalPosition) && rect.HasPoint(_camera.UnprojectPosition(m.Plate.GlobalPosition)))
            .Select(m => m.Formation).ToList();

    private string SupportMapTooltip(Vector2 pixel)
    {
        if (TryPickSupport(pixel, out var formation) && SupportTypeCatalog.TryGet(formation.TypeId, out var type))
        {
            var state = _campaign.States.Find(s => s.MapIndex == formation.StateMapIndex);
            var where = formation.CutOff ? Loc.Get("Cut off: no road out and no flight long enough. It looks for a way out every day.")
                : formation.Route.Count > 0 ? Loc.Format("On the way: {0} d to go, then deploying.", SupportEta(formation))
                : formation.DeployDaysLeft > 0 ? Loc.Format("Deploying: works in {0} d.", formation.DeployDaysLeft)
                : SupportCore.Displaced(_campaign, formation) ? Loc.Get("Cannot work from this ground - move it.") : "";
            return Loc.Get(type.Name) + "\n" + state?.DisplayName + "\n" +
                Loc.Format("Readiness {0:P0} · reach {1:0} km", formation.Strength, SupportCore.ReachKm(_campaign, type)) + "\n" +
                Loc.Get(formation.Mission switch
                {
                    SupportCore.MissionCloseAirSupport => "Fire support",
                    SupportCore.MissionAirSuperiority => "Air superiority",
                    SupportCore.MissionInterdiction => "Interdiction",
                    AirReconnaissance.Mission => "Reconnaissance",
                    SupportCore.MissionStrike => "Deep strike",
                    _ => "Standby / recover"
                }) + (where.Length > 0 ? "\n" + where : "");
        }
        // Formations selected and the cursor over ground: what a right-click here would do, from
        // the same preview the order is checked against - the way, the days, the room on arrival,
        // or why not.
        if (_selectedSupportIds.Count == 0 || SupportRebaseArmed || _campaign?.Player is null ||
            !TryPick(pixel, out var destination, updateSelection: false) || destination.ProvinceId <= 0) return "";
        var append = Input.IsKeyPressed(Key.Shift);
        var selection = HashCode.Combine(_supportRangeFingerprint, append);
        foreach (var id in _selectedSupportIds.OrderBy(id => id)) selection = selection * 31 + id;
        if (_supportMoveTip.Province == destination.ProvinceId && _supportMoveTip.Selection == selection &&
            _supportMoveTip.Hours == _campaign.ElapsedHours) return _supportMoveTip.Text;
        var previews = LongRangeMovement.PreviewRelocate(_campaign, _campaign.Player.Id, _selectedSupportIds, destination.ProvinceId, append);
        var lines = new List<string> { destination.State?.DisplayName ?? "" };
        var going = previews.Where(p => p.Accepted).ToList();
        if (going.Count > 0)
        {
            var modes = new List<string>();
            if (going.Any(p => p.Uses(SupportMoveMode.Land))) modes.Add(Loc.Get("by road"));
            if (going.Any(p => p.Uses(SupportMoveMode.Rail))) modes.Add(Loc.Get("by rail"));
            if (going.Any(p => p.Uses(SupportMoveMode.Sea))) modes.Add(Loc.Get("by sea"));
            if (going.Any(p => p.Uses(SupportMoveMode.Air))) modes.Add(Loc.Get("by air"));
            var first = going[0];
            lines.Add(Loc.Format(append ? "Right-click: {0} formation(s) add this waypoint · {1}-{2} d" : "Right-click: {0} formation(s) go here · {1}-{2} d",
                going.Count, going.Min(p => p.Days), going.Max(p => p.Days)) +
                (modes.Count > 0 ? " · " + string.Join(", ", modes) : ""));
            lines.Add(Loc.Format("Basing on arrival: used {0:0.#} of {1}", first.BasingUsed + going.Skip(1).Sum(p =>
                SupportTypeCatalog.TryGet(_campaign.SupportFormations.Find(f => f.Id == p.FormationId)?.TypeId, out var t) ? t.Basing : 1f),
                first.BasingCapacity) +
                (first.BasingUsed > first.BasingCapacity ? " · " + Loc.Get("crowded: readiness recovers more slowly") : ""));
        }
        foreach (var refused in previews.Where(p => !p.Accepted).GroupBy(p => p.RefusalText).Take(3))
        {
            var sample = refused.First();
            var reason = sample.RefusalArgs.Length == 0 ? Loc.Get(sample.Refusal) : Loc.Format(sample.Refusal, sample.RefusalArgs);
            lines.Add(going.Count == 0 && refused.Count() == previews.Count ? reason : Loc.Format("{0} cannot: {1}", refused.Count(), reason));
        }
        var text = string.Join("\n", lines.Where(line => line.Length > 0));
        _supportMoveTip = (destination.ProvinceId, selection, _campaign.ElapsedHours, text);
        return text;
    }

    /// <summary>
    /// The base card: brass frame and command band over dark slate, 96x56, with the arm's
    /// symbol blended into its slot on the left. The symbol is part of the card so that it
    /// is inside the frame by construction - it used to be a sprite of its own parked over
    /// the card, and a wide drawing simply overran the frame it was meant to sit in.
    /// </summary>
    private Texture2D SupportPlate(string path, SupportRoleMark mark, bool selected, bool compact,
        Color accent, in SupportFlag flag)
    {
        var nation = flag.Owner;
        var key = new SupportPlateKey(path, mark, selected, compact, accent, nation?.Color, flag.VisualId, flag.FallbackSprite);
        if (_supportPlates.TryGetValue(key, out var cached))
        {
            if (cached.Node != _supportPlatesLru.First)
            {
                _supportPlatesLru.Remove(cached.Node);
                _supportPlatesLru.AddFirst(cached.Node);
            }
            return cached.Texture;
        }
        var plateTex = PaintSupportPlate(key, flag);
        var lruNode = _supportPlatesLru.AddFirst(key);
        _supportPlates[key] = (plateTex, lruNode);
        while (_supportPlatesLru.Count > SupportPlateCap && _supportPlatesLru.Last is { } oldest)
        {
            _supportPlatesLru.RemoveLast();
            // A live Sprite3D may still reference an evicted variant.
            _supportPlates.Remove(oldest.Value);
        }
        return plateTex;
    }

    private const int SupportSamples = 3;
    private const int SupportWidth = 96 * SupportSamples;
    private const int SupportHeight = 56 * SupportSamples;

    private Texture2D PaintSupportPlate(SupportPlateKey key, in SupportFlag flag)
    {
        const int s = SupportSamples, w = SupportWidth, h = SupportHeight;
        var nation = flag.Owner;
        var national = nation is not null ? new Color(nation.Color) : key.Accent;
        var line = key.Selected ? Ui.Colour("text.accent") : national.Lightened(.28f);
        var data = new byte[w * h * 4];
        PaintSupportFrame(data, key, national, line);
        PaintSupportBay(data, (8.5f, 36.5f, 3.2f, 1.1f, .94f), key.Accent.Lightened(.32f), key.Accent.Darkened(.55f));
        PaintSupportBay(data, (39f, 90f, 2.8f, .9f, .92f), new Color(.22f, .28f, .34f, .90f), new Color(.04f, .055f, .075f, .92f));

        // Prominent National Flag badge in the top-left canton (x = 6..34, y = 3.5..15.5).
        if (nation is not null)
        {
            var chip = flag.Texture is null ? null : FlagChipImage(flag.FallbackSprite, nation, flag.Texture);
            PaintFlagChip(data, w, chip, national, Ui.Colour("map.counter_rim", .96f),
                6f * s, 3.5f * s, 28f * s, 12.5f * s);
        }
        // Long-range support chevron insignia on the top-right header
        var supportGold = new Color(0.96f, 0.88f, 0.52f, 0.95f);
        StrokeLine(data, w, 76f * s, 5.5f * s, 82f * s, 10.5f * s, 1.8f * s, supportGold);
        StrokeLine(data, w, 82f * s, 10.5f * s, 88f * s, 5.5f * s, 1.8f * s, supportGold);
        StrokeLine(data, w, 76f * s, 9.5f * s, 82f * s, 14.5f * s, 1.8f * s, supportGold);
        StrokeLine(data, w, 82f * s, 14.5f * s, 88f * s, 9.5f * s, 1.8f * s, supportGold);

        // A shared stock icon is ambiguous for e.g. a fighter and a helicopter.
        // Draw the specific mark at 3x within the icon bay before the one downsample.
        if (key.Mark is not null)
        {
            var ink = Ui.Colour("military.ready");
            foreach (var part in key.Mark.Strokes)
                StrokeLine(data, w, (10.5f + part.X0) * s, (22f + part.Y0) * s,
                    (10.5f + part.X1) * s, (22f + part.Y1) * s, part.Width * s, part.Brass ? supportGold : ink);
        }
        using var card = Image.CreateFromData(w, h, false, Image.Format.Rgba8, data);
        card.Resize(w / s, h / s, Image.Interpolation.Lanczos);
        var icon = key.Mark is null ? SupportCutoutImage(key.Icon) : null;
        if (icon is not null)
        {
            int width = icon.GetWidth(), height = icon.GetHeight();
            card.BlendRect(icon, new Rect2I(0, 0, width, height), new Vector2I(22 - width / 2, 34 - height / 2));
        }
        return SupportTexture(card, key.Compact, line);
    }

    private static void PaintSupportFrame(byte[] data, SupportPlateKey key, Color national, Color line)
    {
        const int s = SupportSamples, w = SupportWidth, h = SupportHeight;
        const float band = 15.5f * s;
        var ink = new Color(.025f, .035f, .045f, .99f);
        var trim = key.Selected ? Colors.White : Ui.Colour("map.counter_rim").Lerp(national.Lightened(.42f), .4f);
        var light = national.Lightened(.10f);
        var dark = national.Darkened(.24f);
        var accent = key.Accent.Darkened(.15f);
        var edge = key.Accent.Lightened(.25f);
        var top = new Color(.13f, .165f, .20f, .96f);
        var bottom = new Color(.055f, .080f, .105f, .96f);
        for (int y = 0; y < h; y++)
        {
            var fill = y < band ? light.Lerp(dark, y / band) :
                y < band + 1.2f * s ? edge : top.Lerp(bottom, y / (float)h);
            var right = y < band ? fill.Lerp(accent, .55f) : fill;
            var stripe = y < band + 1.2f * s ? fill : key.Accent;
            for (int x = 0; x < w; x++)
            {
                float depth = -RoundedBox(x + .5f, y + .5f, w, h, 5.5f * s);
                var color = depth < 0 ? ink with { A = 0 } :
                    depth < .9f * s ? ink : depth < 3.6f * s ? line : depth < 4.5f * s ? trim :
                    x > 36 * s ? right : x >= 4.5f * s && x < 7.5f * s ? stripe : fill;
                WritePixel(data, w, x, y, color);
            }
        }
    }

    private static void PaintSupportBay(byte[] data, (float Left, float Right, float Radius, float Border, float Opacity) bay,
        Color rim, Color fill)
    {
        const int s = SupportSamples, top = 18 * s, bottom = 50 * s;
        float left = bay.Left * s, right = bay.Right * s;
        for (int y = top; y <= bottom; y++)
        for (int x = (int)left; x <= right; x++)
        {
            float depth = -RoundedBoxAt(x + .5f, y + .5f, left, top, right, bottom, bay.Radius * s);
            if (depth < 0) continue;
            BlendPixel(data, SupportWidth, x, y, depth < bay.Border * s ? rim : fill, bay.Opacity);
        }
    }

    // The full support plate is 96 x 56. The compact army template expects a
    // different source and leaves an empty count and silhouette on this one.
    private static Texture2D SupportTexture(Image card, bool compact, Color rim)
    {
        if (!compact)
        {
            card.GenerateMipmaps();
            return ImageTexture.CreateFromImage(card);
        }
        using var badge = Image.CreateEmpty(68, 40, false, Image.Format.Rgba8);
        badge.Fill(new Color(.025f, .035f, .045f));
        badge.FillRect(new Rect2I(1, 1, 66, 38), rim);
        badge.FillRect(new Rect2I(3, 3, 62, 34), new Color(.06f, .08f, .10f));
        badge.BlitRect(card, new Rect2I(8, 18, 29, 32), new Vector2I(4, 4));
        badge.BlitRect(card, new Rect2I(6, 3, 28, 13), new Vector2I(35, 5));
        badge.BlitRect(card, new Rect2I(71, 4, 22, 12), new Vector2I(38, 21));
        badge.GenerateMipmaps();
        return ImageTexture.CreateFromImage(badge);
    }

    private Image SupportCutoutImage(string path)
    {
        if (_supportCutoutIcons.TryGetValue(path, out var cached)) return cached;
        var source = GD.Load<Texture2D>(path);
        if (source is null) return null;
        using var sourceImage = StoredPicture.Of(source);
        if (sourceImage is null || sourceImage.IsEmpty()) return null;
        sourceImage.Convert(Image.Format.Rgba8);
        if (sourceImage.HasMipmaps()) sourceImage.ClearMipmaps();
        int width = sourceImage.GetWidth(), height = sourceImage.GetHeight();
        var pixels = sourceImage.GetData();
        var rect = SupportSymbolBounds(pixels, width, height);
        if (!rect.HasArea()) return null;
        using var cutout = Image.CreateFromData(width, height, false, Image.Format.Rgba8, pixels);
        var icon = cutout.GetRegion(rect);
        int span = Math.Max(rect.Size.X, rect.Size.Y);
        if (span > 24)
            icon.Resize(Math.Max(1, Mathf.RoundToInt(rect.Size.X * 24f / span)),
                Math.Max(1, Mathf.RoundToInt(rect.Size.Y * 24f / span)), Image.Interpolation.Lanczos);
        return _supportCutoutIcons[path] = icon;
    }

    // One CPU pass per icon. The stock tiles have opaque black corners. A mod
    // with an alpha channel keeps dark paint inside its silhouette.
    private static Rect2I SupportSymbolBounds(byte[] pixels, int width, int height)
    {
        bool tile = pixels[3] >= 243;
        int left = width, top = height, right = -1, bottom = -1;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (tile && Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2])) < 31) pixels[i + 3] = 0;
            if (pixels[i + 3] < 8) continue;
            int x = (i / 4) % width, y = (i / 4) / width;
            left = Math.Min(x, left);
            right = Math.Max(x, right);
            top = Math.Min(y, top);
            bottom = y;
        }
        return right < left ? default : new Rect2I(left, top, right - left + 1, bottom - top + 1);
    }
}
