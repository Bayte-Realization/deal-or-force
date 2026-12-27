using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// What each region is and what is happening in it, written on the map in icons - the way
/// Victoria 3 marks its states with their industry and their troubles, and Age of History its
/// provinces with what is built there.
///
/// Close in, every region in sight wears a badge of what it is known for, with how many, and
/// beside it the signs of what needs the player's eye: building under way, unrest, people short
/// of what they need. On the resources layer the badge is the region's richest deposit.
///
/// Steadiness is the whole design. Which regions carry a badge is decided only when the camera
/// has come to rest (or the zoom has moved a good way); while the map is being dragged the same
/// badges ride along with it and nothing is re-decided, so nothing pops in and out under the
/// cursor. A badge already shown keeps its place at the next decision before a new one is
/// considered, and every badge fades in and out rather than blinking. Each sits at its region's
/// own middle - the province nearest the region's area-weighted centre - not at the centre of
/// whichever province happened to be largest.
/// </summary>
public sealed partial class GlobePresentation
{
    private sealed class RegionBadge
    {
        public int Region;
        public float Latitude, Longitude;
        public bool Wanted;
        public float Alpha;
        public BuildingKind? Main;
        public int Count;
        public string Ground;
        public string Amount = "";
        public readonly List<string> Signs = new(3);
        public float Width;
        /// <summary>Where the badge sits against its region's middle, chosen at layout and kept until the next.</summary>
        public Vector2 Offset;
    }

    private bool _regionIconsEnabled = true;
    private readonly Dictionary<string, Texture2D> _regionIconTextures = new(StringComparer.Ordinal);
    // Built in managed memory, published as a unit. The live campaign can
    // transfer provinces or change land while retaining the same map object.
    private sealed record RegionGeometry(ProvinceTopology Map, ushort[] Membership, bool[] Destroyed,
        int[] Cells, Dictionary<int, (float Latitude, float Longitude)> Anchors, Dictionary<int, float> Radii)
    {
        internal bool Matches(ProvinceTopology map) => ReferenceEquals(Map, map) &&
            map.ProvinceToState.AsSpan().SequenceEqual(Membership) &&
            map.DestroyedByProvince.AsSpan().SequenceEqual(Destroyed);
    }

    private RegionGeometry _regionGeometry;
    private readonly Dictionary<int, RegionBadge> _regionBadges = new();
    private int _regionAnchorsRevision = -1;
    private Simulation.Campaign _regionAnchorsCampaign;
    private readonly List<ScenarioState> _regionIconOrder = new();
    // A data refresh on a stationary map must still reflect new projects, warnings,
    // labels and unit positions. Only the projected anchors are independent of them.
    private readonly record struct BadgeView(Transform3D Root, Transform3D Camera, Projection Projection,
        Vector2 Size, float IconSize, bool Flat, float CentreX, float Lift, byte[] Heights, int Width, int Height);
    private BadgeView _badgeView;
    private readonly Dictionary<int, Vector2?> _projectedAnchors = new();
    /// <summary>The average count of each building kind in an inhabited region, for what a region is known for.</summary>
    private readonly Dictionary<BuildingKind, float> _buildingAverage = new();
    private readonly List<Rect2> _regionIconTaken = new();
    private readonly List<BuildingKind> _buildingAverageKeysScratch = new();
    private readonly Dictionary<int, int> _regionProjectsScratch = new();
    private readonly HashSet<int> _regionKeepScratch = new();
    private readonly Vector2[] _regionTryOffsetsScratch = new Vector2[6];

    // When the layout was last decided, and what the camera looked like then and last frame.
    private Transform3D _badgeLastCamera;
    private float _badgeLastSize = -1f;
    private float _badgeLayoutDistance = -1f;
    private double _badgeStill;
    private double _badgeDataAge;
    private double _badgeMovingClock;
    private bool _badgePendingRedraw;
    private bool _badgeLayoutDue = true;
    private StrategicMapMode _badgeMode;

    /// <summary>Whether region icons are drawn - the player's setting ("map_region_icons").</summary>
    public bool RegionIconsEnabled
    {
        get => _regionIconsEnabled;
        set { if (_regionIconsEnabled == value) return; _regionIconsEnabled = value; _badgeLayoutDue = true; QueueRedraw(); }
    }

    /// <summary>The farthest out region icons are drawn, as a view distance (skin: map.region_icon_distance).</summary>
    private static float RegionIconDistance => InterfaceSkin.Metric("map.region_icon_distance", 8.4f);

    private bool RegionIconsWanted => _regionIconsEnabled && !_regionIconsSuppressed && _mapApplied && _campaign is not null &&
                                      !CountrySelectionOnly && ViewDistance <= RegionIconDistance;

    /// <summary>
    /// Switched on by a screen that shows the map for its countries alone - the country picker.
    /// Not the player's setting: that one is remembered, this one ends when the screen closes.
    /// </summary>
    public bool RegionIconsSuppressed
    {
        get => _regionIconsSuppressed;
        set { if (_regionIconsSuppressed == value) return; _regionIconsSuppressed = value; _badgeLayoutDue = true; QueueRedraw(); }
    }

    private bool _regionIconsSuppressed;

    /// <summary>
    /// Lock-free per-frame camera tracking, badge alpha fade, and 2D _Draw() scheduling.
    /// </summary>
    private void KeepRegionIconsVisualSync(double delta)
    {
        _badgeVisualSyncFrame = Engine.GetProcessFrames();
        var wanted = RegionIconsWanted;
        var transform = _camera.GlobalTransform;
        var moved = _badgeLastSize < 0f || _badgeLastFlatMap != _flatMap ||
                    !transform.IsEqualApprox(_badgeLastCamera) ||
                    Mathf.Abs(_camera.Size - _badgeLastSize) > 0.0001f;
        _badgeLastCamera = transform;
        _badgeLastSize = _camera.Size;
        _badgeLastFlatMap = _flatMap;
        if (moved) _badgeMovedSinceLayoutTick = true;
        _badgeStill = moved ? 0 : _badgeStill + delta;
        _badgeDataAge += delta;

        var animating = false;
        foreach (var badge in _regionBadges.Values)
        {
            var target = wanted && badge.Wanted ? 1f : 0f;
            if (Mathf.IsEqualApprox(badge.Alpha, target)) { badge.Alpha = target; continue; }
            badge.Alpha = Mathf.MoveToward(badge.Alpha, target, (float)delta * (target > badge.Alpha ? 5f : 7f));
            animating = true;
        }
        // The support plates move with the 3D camera. Their callouts live on
        // the cached canvas, including on the globe and maps without fleets.
        // Reproject just the ink on a pan, without rerunning the slot search.
        var hasActive2DOverlays = AnyRegionBadgeActive() || _seaBadgeLayout.Count > 0 ||
                                  (_flatMap && _auxiliaryCounters.Count > 0) ||
                                  (_supportLeaders.Count > 0 && SupportCardsVisible());
        if (MapOverlaySyncRules.ShouldQueueOverlayRedraw(moved, animating || _badgePendingRedraw, hasActive2DOverlays))
        {
            _badgePendingRedraw = false;
            QueueRedraw();
        }
    }

    /// <summary>
    /// Fenced region badge layout pass (runs only when Simulation read lock is held).
    /// </summary>
    private void KeepRegionIcons(double delta)
    {
        if (_badgeVisualSyncFrame != Engine.GetProcessFrames())
            KeepRegionIconsVisualSync(delta);
        if (!RegionIconsWanted) return;

        var distance = ViewDistance;
        if (_badgeMode != _mapMode) { _badgeMode = _mapMode; _badgeLayoutDue = true; }
        if (_badgeLayoutDistance > 0f && MathF.Abs(distance - _badgeLayoutDistance) / _badgeLayoutDistance > 0.18f)
            _badgeLayoutDue = true;
        if (_badgeStill >= 0.18 && (_badgeLayoutDue || _badgeDataAge >= 3.0))
        {
            LayOutRegionBadges();
            _badgeLayoutDue = false;
            _badgeDataAge = 0;
            _badgeMovingClock = 0;
            _badgeLayoutDistance = distance;
            _badgeMovedSinceLayoutTick = false;
            QueueRedraw();
        }
        else if (_badgeMovedSinceLayoutTick)
        {
            _badgeMovedSinceLayoutTick = false;
            _badgeLayoutDue = true;
            if (Platform.PlatformProfile.Current?.IsTouchPrimary != true)
            {
                _badgeMovingClock += delta;
                if (_badgeMovingClock >= 0.25)
                {
                    _badgeMovingClock = 0;
                    LayOutRegionBadges(moving: true);
                    _badgeLayoutDistance = distance;
                    QueueRedraw();
                }
            }
        }
    }

    private Texture2D RegionIcon(string name)
    {
        if (_regionIconTextures.TryGetValue(name, out var texture)) return texture;
        texture = ResourceLoader.Exists(SpriteCatalog.TextureOf(name, $"res://game/gfx/interface/icons/{name}.png"))
            ? GD.Load<Texture2D>(SpriteCatalog.TextureOf(name, $"res://game/gfx/interface/icons/{name}.png"))
            : null;
        _regionIconTextures[name] = texture;
        return texture;
    }

    /// <summary>
    /// Each region's middle: the area-weighted centre of its provinces, moved to the region's own
    /// province nearest it, so a crescent-shaped region is not marked in its neighbour's sea.
    /// </summary>
    internal async System.Threading.Tasks.Task PrepareRegionGeometryAsync(ProvinceTopology map)
    {
        if (map is null || !_regionIconsEnabled || _regionGeometry?.Matches(map) == true) return;
        // The raster and the province centres belong to the immutable map.
        // Snapshot the two mutable inputs before handing them to the worker.
        var membership = (ushort[])map.ProvinceToState.Clone();
        var destroyed = (bool[])map.DestroyedByProvince.Clone();
        var (geometry, cost) = await System.Threading.Tasks.Task.Run(() =>
        {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            var built = CalculateRegionGeometry(map, membership, destroyed, null);
            return (built, System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        });
        if (IsInstanceValid(this) && IsInsideTree() && ReferenceEquals(_campaign?.ProvinceMap, map) && geometry.Matches(map))
        {
            _regionGeometry = geometry;
            _projectedAnchors.Clear();
            DiagnosticLogs.Write("performance", FormattableString.Invariant(
                $"REGION_ANCHORS count={geometry.Anchors.Count} worker_ms={cost:F2}"));
        }
    }

    private void RefreshRegionAnchors()
    {
        var map = _campaign.ProvinceMap;
        if (ReferenceEquals(_regionAnchorsCampaign, _campaign) && _regionAnchorsRevision == _campaign.MapRevision &&
            ReferenceEquals(_regionGeometry?.Map, map)) return;
        _regionAnchorsCampaign = _campaign;
        _regionAnchorsRevision = _campaign.MapRevision;
        _projectedAnchors.Clear();
        _regionIconOrder.Clear();
        _regionIconOrder.AddRange(_campaign.States);
        _regionIconOrder.Sort((left, right) => right.Population != left.Population
            ? right.Population.CompareTo(left.Population) : left.MapIndex.CompareTo(right.MapIndex));
        _buildingAverage.Clear();
        var inhabited = 0;
        foreach (var state in _campaign.States)
        {
            if (state.Population <= 0 || state.Unclaimed) continue;
            inhabited++;
            foreach (var (kind, count) in state.Buildings)
                if (count > 0) _buildingAverage[kind] = _buildingAverage.GetValueOrDefault(kind) + count;
        }
        _buildingAverageKeysScratch.Clear();
        foreach (var kind in _buildingAverage.Keys) _buildingAverageKeysScratch.Add(kind);
        var denom = Math.Max(1, inhabited);
        for (var i = 0; i < _buildingAverageKeysScratch.Count; i++)
        {
            var kind = _buildingAverageKeysScratch[i];
            _buildingAverage[kind] /= denom;
        }

        if (map is null) { _regionGeometry = null; return; }
        if (_regionGeometry?.Matches(map) == true) return;
        var cells = ReferenceEquals(_regionGeometry?.Map, map) ? _regionGeometry.Cells : null;
        _regionGeometry = CalculateRegionGeometry(map, (ushort[])map.ProvinceToState.Clone(),
            (bool[])map.DestroyedByProvince.Clone(), cells);
    }

    private static RegionGeometry CalculateRegionGeometry(ProvinceTopology map, ushort[] membership, bool[] destroyed, int[] cells)
    {
        if (cells is null || cells.Length != map.ProvinceCount + 1)
        {
            cells = new int[map.ProvinceCount + 1];
            foreach (var province in map.CellToProvince)
                if (province > 0 && province < cells.Length) cells[province]++;
        }
        var members = new Dictionary<int, List<int>>();
        for (var province = 1; province <= map.ProvinceCount; province++)
        {
            var region = membership[province];
            if (region == 0 || map.WaterByProvince[province] || destroyed[province]) continue;
            if (!members.TryGetValue(region, out var list)) members[region] = list = new List<int>();
            list.Add(province);
        }
        var anchors = new Dictionary<int, (float Latitude, float Longitude)>(members.Count);
        var radii = new Dictionary<int, float>(members.Count);
        foreach (var (region, list) in members)
        {
            // Longitudes unwrapped against the first province, so a region across the date line averages right.
            var first = map.CenterOf(list[0]);
            double lat = 0, lon = 0, weight = 0;
            foreach (var province in list)
            {
                var centre = map.CenterOf(province);
                var w = Math.Max(1, cells[province]);
                var dl = centre.Longitude - first.Longitude;
                if (dl > 180f) dl -= 360f; else if (dl < -180f) dl += 360f;
                lat += centre.Latitude * (double)w;
                lon += (first.Longitude + dl) * (double)w;
                weight += w;
            }
            var meanLat = (float)(lat / weight);
            var meanLon = (float)(lon / weight);
            var best = list[0];
            var bestDistance = float.MaxValue;
            var cos = MathF.Cos(meanLat * MathF.PI / 180f);
            foreach (var province in list)
            {
                var centre = map.CenterOf(province);
                var dl = centre.Longitude - meanLon;
                if (dl > 180f) dl -= 360f; else if (dl < -180f) dl += 360f;
                var d = (centre.Latitude - meanLat) * (centre.Latitude - meanLat) + dl * cos * dl * cos;
                if (d < bestDistance) { bestDistance = d; best = province; }
            }
            var anchor = map.CenterOf(best);
            anchors[region] = (anchor.Latitude, anchor.Longitude);
            // Ground in square degrees of arc: a raster cell is (360 / width) degrees a side at the
            // equator and narrower by the cosine of its latitude.
            var cellDegrees = 360.0 / Math.Max(1, map.Width);
            double ground = 0;
            foreach (var province in list)
                ground += Math.Max(1, cells[province]) * Math.Cos(map.CenterOf(province).Latitude * Math.PI / 180.0);
            radii[region] = (float)Math.Sqrt(ground * cellDegrees * cellDegrees / Math.PI);
        }
        return new RegionGeometry(map, membership, destroyed, cells, anchors, radii);
    }

    /// <summary>What a region's badge says now: what it is known for, or its richest deposit, and its signs.</summary>
    private void FillRegionBadge(RegionBadge badge, ScenarioState state, Dictionary<int, int> projects, float iconSize, Font font, int fontSize, float signSize)
    {
        badge.Main = null; badge.Count = 0; badge.Ground = null; badge.Amount = ""; badge.Signs.Clear();
        if (_mapMode == StrategicMapMode.Resources)
        {
            var best = 0f;
            foreach (var (good, amount) in state.ResourceDeposits)
                if (amount > 0.05f && amount > best) { best = amount; badge.Ground = "icon_" + CommodityCatalog.IconNameOf(good); }
            if (badge.Ground is not null) badge.Amount = best.ToString(best >= 10f ? "0" : "0.0");
        }
        else
        {
            // The kind it has most of against an ordinary region: the port of a port city, not the farms everybody has.
            var bestScore = 0f;
            foreach (var (kind, count) in state.Buildings)
            {
                if (count <= 0 || kind is BuildingKind.Infrastructure or BuildingKind.RailNetwork) continue;
                var score = count / MathF.Max(0.25f, _buildingAverage.GetValueOrDefault(kind));
                if (score > bestScore || score == bestScore && badge.Main is { } held && kind < held)
                { badge.Main = kind; bestScore = score; badge.Count = count; }
            }
        }
        if (projects.ContainsKey(state.MapIndex)) badge.Signs.Add("icon_alert_construction");
        if (state.Radicalism >= 0.45f) badge.Signs.Add("icon_unrest");
        if (state.BasicNeedsCoverage > 0f && state.BasicNeedsCoverage < 0.75f) badge.Signs.Add("icon_alert_supply");
        var label = badge.Main is not null ? (badge.Count > 1 ? badge.Count.ToString() : "") : badge.Amount;
        badge.Width = (badge.Main is not null || badge.Ground is not null ? iconSize + 6f + CityTextWidth(font, fontSize, label) : 0f) +
                      badge.Signs.Count * (signSize + 2f) + 4f;
    }

    private (float Icon, float Sign, int Font) BadgeMetrics()
    {
        var size = Math.Clamp(InterfaceSkin.Metric("map.region_icon_pixels", 22f), 12f, 48f);
        return (size, size * 0.72f, CounterFontSize(Math.Max(10, (int)(size * 0.62f))));
    }

    /// <summary>
    /// Which regions carry a badge from now until the next decision. Badges already shown are
    /// kept first, where they still fit; the rest by population. Forces, city names and capitals
    /// keep their room as they stand at this moment.
    /// </summary>
    private void LayOutRegionBadges(bool moving = false)
    {
        if (!IsInstanceValid(_capitalRoot) || !_camera.IsInsideTree()) return;
        RefreshRegionAnchors();
        if (_regionGeometry is not { } geometry) return;
        var counterFont = PresentationFonts.For("map.counters");
        var (iconSize, signSize, fontSize) = BadgeMetrics();
        var viewport = ViewportSize();
        var screenRect = new Rect2(Vector2.Zero, viewport);
        if (!moving)
        {
            var view = new BadgeView(_capitalRoot.GlobalTransform, _camera.GetCameraTransform(),
                _camera.GetCameraProjection(), viewport, iconSize, _flatMap, _flatMap ? _flatX : 0f,
                _reliefDisplacement, _reliefHeightGrid, _reliefHeightWidth, _reliefHeightHeight);
            if (view != _badgeView)
            {
                _badgeView = view;
                _projectedAnchors.Clear();
            }
        }
        _regionIconTaken.Clear();
        foreach (var marker in _armyStacks.Values) ReserveIconRoom(marker.Plate);
        foreach (var parts in _fleetNodes.Values) ReserveIconRoom(parts.Plate);
        if (SupportCardsVisible()) _regionIconTaken.AddRange(_supportScreenRooms);
        if (CityLabelsEnabled) _regionIconTaken.AddRange(_cityTaken);
        _regionIconTaken.AddRange(_capitalNameBoxes);
        ReserveCountryNames(screenRect, _regionIconTaken);
        // Room around each badge: a little close in, more from far out, where a crowd of icons
        // is all a player would see.
        var spacing = ViewDistance > 5f ? 12f : 4f;

        var projects = _regionProjectsScratch;
        projects.Clear();
        foreach (var project in _campaign.Construction) projects[project.StateMapIndex] = projects.GetValueOrDefault(project.StateMapIndex) + 1;
        var limit = Math.Clamp((int)InterfaceSkin.Metric("map.region_icon_limit", 160f), 0, 400);
        var placed = 0;
        var keep = _regionKeepScratch;
        keep.Clear();

        Vector2? Project(int region, float latitude, float longitude)
        {
            if (!moving && _projectedAnchors.TryGetValue(region, out var cached)) return cached;
            Vector2? visible = null;
            if (BadgeScreenPoint(latitude, longitude) is { } point && screenRect.HasPoint(point))
            {
                var radius = geometry.Radii.GetValueOrDefault(region);
                if (radius <= 0f || BadgeScreenPoint(Math.Clamp(latitude + radius, -89.5f, 89.5f), longitude) is not { } edge ||
                    edge.DistanceTo(point) * 2.2f >= iconSize * 1.6f)
                    visible = point;
            }
            if (!moving) _projectedAnchors[region] = visible;
            return visible;
        }

        void Consider(ScenarioState state)
        {
            if (placed >= limit || keep.Contains(state.MapIndex)) return;
            if (state.Unclaimed || state.Population <= 0 || !geometry.Anchors.TryGetValue(state.MapIndex, out var anchor)) return;
            if (Project(state.MapIndex, anchor.Latitude, anchor.Longitude) is not { } point) return;
            if (!_regionBadges.TryGetValue(state.MapIndex, out var badge))
                _regionBadges[state.MapIndex] = badge = new RegionBadge { Region = state.MapIndex };
            badge.Latitude = anchor.Latitude; badge.Longitude = anchor.Longitude;
            FillRegionBadge(badge, state, projects, iconSize, counterFont, fontSize, signSize);
            if (badge.Main is null && badge.Ground is null && badge.Signs.Count == 0) return;
            // The middle first; where a city's name or a force stands there, just below, above or
            // beside it - still on the region - rather than no badge at all. The place found is kept
            // (and tried first next time), so a badge does not hop between them as the view moves.
            if (moving && badge.Wanted && badge.Alpha > 0.5f)
            {
                var kept = new Rect2(point.X + badge.Offset.X - badge.Width / 2f, point.Y + badge.Offset.Y - iconSize / 2f,
                    badge.Width, iconSize).Grow(spacing);
                if (screenRect.Encloses(kept) && !CoversSupportCard(kept))
                { _regionIconTaken.Add(kept); keep.Add(state.MapIndex); placed++; return; }
            }
            var step = iconSize + 6f;
            var tries = _regionTryOffsetsScratch;
            tries[0] = badge.Offset;
            tries[1] = Vector2.Zero;
            tries[2] = new Vector2(0f, step);
            tries[3] = new Vector2(0f, -step);
            tries[4] = new Vector2(badge.Width * 0.6f + 4f, 0f);
            tries[5] = new Vector2(-badge.Width * 0.6f - 4f, 0f);
            Rect2? found = null;
            for (var ti = 0; ti < tries.Length; ti++)
            {
                var offset = tries[ti];
                var box = new Rect2(point.X + offset.X - badge.Width / 2f, point.Y + offset.Y - iconSize / 2f, badge.Width, iconSize).Grow(spacing);
                if (!screenRect.Encloses(box)) continue;
                var free = true;
                foreach (var other in _regionIconTaken) if (other.Intersects(box)) { free = false; break; }
                if (!free) continue;
                found = box;
                badge.Offset = offset;
                break;
            }
            if (found is not { } placedBox) return;
            _regionIconTaken.Add(placedBox);
            keep.Add(state.MapIndex);
            placed++;
        }

        // The ones on the screen already, first - most populous first among them too - then the rest.
        foreach (var state in _regionIconOrder)
            if (_regionBadges.TryGetValue(state.MapIndex, out var shown) && shown.Wanted && shown.Alpha > 0.5f) Consider(state);
        foreach (var state in _regionIconOrder) Consider(state);

        foreach (var badge in _regionBadges.Values) badge.Wanted = keep.Contains(badge.Region);
    }

    /// <summary>
    /// Reserve each visible letter at the spacing of its neighbours in both label renderers.
    /// </summary>
    private void ReserveCountryNames(Rect2 screenRect, List<Rect2> into)
    {
        ReserveWordBounds(screenRect, into);
        Vector2? previous = null;
        for (var index = 0; index < _countryGlyphs.Count; index++)
        {
            var glyph = _countryGlyphs[index].Node;
            if (!IsInstanceValid(glyph) || !glyph.IsVisibleInTree() || _camera.IsPositionBehind(glyph.GlobalPosition)) { previous = null; continue; }
            var point = _camera.UnprojectPosition(glyph.GlobalPosition);
            if (!screenRect.HasPoint(point)) { previous = point; continue; }
            var step = previous is { } before ? before.DistanceTo(point) : 0f;
            if (index + 1 < _countryGlyphs.Count && IsInstanceValid(_countryGlyphs[index + 1].Node))
            {
                var after = _camera.UnprojectPosition(_countryGlyphs[index + 1].Node.GlobalPosition);
                var next = after.DistanceTo(point);
                if (next > 0f && (step <= 0f || next < step)) step = next;
            }
            var size = step is > 4f and < 160f ? step : 24f;
            into.Add(new Rect2(point.X - size * 0.55f, point.Y - size * 0.75f, size * 1.1f, size * 1.5f));
            previous = point;
        }
    }

    /// <summary>Where a point of the map is on the screen, or null on the far side of the globe or behind the camera.</summary>
    private Vector2? BadgeScreenPoint(float latitude, float longitude)
    {
        if (!IsInstanceValid(_capitalRoot)) return null;
        var world = _capitalRoot.GlobalTransform * PresentationPoint(latitude, longitude, SurfaceMarkerRadius);
        if (!_flatMap && MapOverlaySyncRules.IsBeyondGlobeHorizon(
                ToNum(world), ToNum(_camera.GlobalPosition), MathF.Min(0.995f, CityHorizon() + 0.02f)))
            return null;
        if (_camera.IsPositionBehind(world)) return null;
        return _camera.UnprojectPosition(world);
    }

    private bool SupportCardsVisible() => _supportScreenRooms.Count > 0 && MilitaryMarkersEnabled &&
        IsInstanceValid(_supportMarkerRoot) && _supportMarkerRoot.IsVisibleInTree();

    // Badge positions are deliberately updated more slowly than troop positions.
    // Between layouts a fading building badge must yield its pixels and tooltip.
    private bool CoversSupportCard(Rect2 box)
    {
        if (!SupportCardsVisible()) return false;
        foreach (var room in _supportScreenRooms)
            if (room.Intersects(box)) return true;
        return false;
    }

    private void DrawRegionIcons()
    {
        if (_regionBadges.Count == 0) return;
        var (iconSize, signSize, fontSize) = BadgeMetrics();
        var font = PresentationFonts.For("map.counters");
        foreach (var badge in _regionBadges.Values)
        {
            if (badge.Alpha <= 0.01f) continue;
            if (BadgeScreenPoint(badge.Latitude, badge.Longitude) is not { } point) continue;
            var a = badge.Alpha;
            point += badge.Offset;
            var box = new Rect2(point.X - badge.Width / 2f, point.Y - iconSize / 2f, badge.Width, iconSize);
            if (CoversSupportCard(box.Grow(2f))) continue;
            DrawRect(box.Grow(2f), new Color(0.03f, 0.05f, 0.08f, 0.82f * a), true);
            DrawRect(box.Grow(2f), Ui.Colour("map.counter_rim", 0.55f * a), false, 1f);
            var x = box.Position.X + 2f;
            var main = badge.Main is { } kind ? RegionIcon(DealOrForceGame.BuildingIconName(kind)) : badge.Ground is not null ? RegionIcon(badge.Ground) : null;
            if (main is not null)
            {
                DrawTextureRect(main, new Rect2(x, box.Position.Y, iconSize, iconSize), false, new Color(1f, 1f, 1f, a));
                x += iconSize + 4f;
                var label = badge.Main is not null ? (badge.Count > 1 ? badge.Count.ToString() : "") : badge.Amount;
                if (label.Length > 0)
                {
                    DrawString(font, new Vector2(x, box.Position.Y + iconSize * 0.78f), label, HorizontalAlignment.Left, -1, fontSize,
                        new Color(0.97f, 0.93f, 0.82f, a));
                    x += CityTextWidth(font, fontSize, label);
                }
            }
            foreach (var sign in badge.Signs)
            {
                if (RegionIcon(sign) is { } mark)
                    DrawTextureRect(mark, new Rect2(x, box.Position.Y + (iconSize - signSize) / 2f, signSize, signSize), false,
                        sign == "icon_alert_construction" ? new Color(0.9f, 0.95f, 1f, a) : new Color(1f, 0.55f, 0.45f, a));
                x += signSize + 2f;
            }
        }
    }

    /// <summary>
    /// What a badge under the cursor says, in words: the legend where the player is looking, the
    /// way every icon in a Paradox game answers when hovered.
    /// </summary>
    private string RegionBadgeTooltip(Vector2 at)
    {
        if (_regionBadges.Count == 0 || _campaign is null) return "";
        var (iconSize, _, _) = BadgeMetrics();
        foreach (var badge in _regionBadges.Values)
        {
            if (badge.Alpha < 0.5f || BadgeScreenPoint(badge.Latitude, badge.Longitude) is not { } point) continue;
            point += badge.Offset;
            var box = new Rect2(point.X - badge.Width / 2f, point.Y - iconSize / 2f, badge.Width, iconSize).Grow(2f);
            if (!box.HasPoint(at) || CoversSupportCard(box)) continue;
            var state = _campaign.States.Find(candidate => candidate.MapIndex == badge.Region);
            if (state is null) return "";
            var lines = new List<string> { state.DisplayName };
            if (badge.Main is { } kind)
            {
                lines.Add(Loc.Format("Known for: {0} × {1} (an ordinary region has {2:0.#})",
                    Loc.Get(BuildingCatalog.Get(kind).Name), badge.Count, _buildingAverage.GetValueOrDefault(kind)));
                // A building here is a whole sector of a region, not one plant: say how big.
                var jobs = BuildingCatalog.Get(kind).Jobs;
                if (jobs > 0f) lines.Add(Loc.Format("Each is a whole sector: about {0} jobs; these {1}: {2}",
                    Fmt.People((long)(jobs * 1_000_000)), badge.Count, Fmt.People((long)(jobs * badge.Count * 1_000_000))));
            }
            if (badge.Ground is not null)
            {
                var best = 0f; Commodity? richest = null;
                foreach (var (good, amount) in state.ResourceDeposits) if (amount > best) { best = amount; richest = good; }
                if (richest is { } good2) lines.Add(Loc.Format("Richest deposit: {0} {1:0.0}", Loc.Get(CommodityCatalog.Get(good2).Name), best));
            }
            foreach (var sign in badge.Signs)
                lines.Add(sign switch
                {
                    "icon_alert_construction" => Loc.Format("Building under way: {0} project(s)",
                        _campaign.Construction.FindAll(project => project.StateMapIndex == state.MapIndex).Count),
                    "icon_unrest" => Loc.Format("Unrest: radicalism {0:P0}", state.Radicalism),
                    _ => Loc.Format("Shortages: basic needs covered {0:P0}", state.BasicNeedsCoverage)
                });
            return string.Join("\n", lines);
        }
        return "";
    }

    private void ReserveIconRoom(Sprite3D plate)
    {
        if (!IsInstanceValid(plate) || !plate.IsVisibleInTree() || _camera.IsPositionBehind(plate.GlobalPosition)) return;
        var centre = _camera.UnprojectPosition(plate.GlobalPosition);
        _regionIconTaken.Add(new Rect2(centre - new Vector2(34f, 22f), new Vector2(68f, 44f)));
    }
}
