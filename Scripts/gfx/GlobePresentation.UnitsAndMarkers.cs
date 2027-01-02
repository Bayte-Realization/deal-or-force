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
    private readonly List<(Node3D Node, Vector3 Normal)> _armyMarkers = new();
    private readonly Dictionary<Node3D, IReadOnlyList<Simulation.Army>> _armyByMarker = new();

    /// <summary>
    /// One counter on the map, and the handles into it.
    ///
    /// The node references are kept rather than looked up by name every frame: with a
    /// thousand counters on the map, three GetNodeOrNull calls each was three thousand
    /// string path resolutions a frame to write numbers that had usually not changed.
    /// </summary>
    private sealed class ArmyStackMarker
    {
        public Node3D Node;
        public Sprite3D Plate;
        public Texture2D FullPlateTexture;
        public ulong FlagVisualId;
        public Sprite3D Glow;
        public Sprite3D ConditionBars;
        public Label3D Count;
        public readonly List<Simulation.Army> Stack = new();
        // Display aggregation never changes simulation stacks, province positions or saves.
        public readonly List<Simulation.Army> DisplayStack = new();
        public int DisplayProvinces = 1;
        public int DisplayFingerprint;
        public int ActualFingerprint;
        public Vector3 Normal;
        public int NationId = -1;
        public string TemplateId = "";
        public string CountText = "";
        public int ShownDivisions = -1;
        public int ShownMenTenths = -1;
        public bool ShownCompact;
        public Sprite3D TouchPlate;
        public bool OnTouchCanvas;
        public (uint Plate, uint Count, uint Glow, uint Bars) OriginalLayers;
        public float DisplayDivisions;
        public (bool Known, byte Org, byte Strength, byte Flags, byte Stance) LiveCondition;
        public int ConditionKey = -1;
        public int LastMetaProvinceId = -1;
        public bool Seen;
        public bool Compact;
        public bool FlatLayout;
        public bool LayoutInitialized;
        /// <summary>Screen-pixel fan-out when more than one nation's army stands in one province.</summary>
        public Vector2 LayoutOffset;
        /// <summary>
        /// Where the counter belongs, and where it is drawn.
        ///
        /// These were one value, written straight into the node every time the army moved,
        /// which is why a division crossing a border teleported: a hundred kilometres in one
        /// frame. The target is geography and is written by the reconcile pass; the display
        /// position eases toward it every frame, so a counter glides along the ground it is
        /// actually on instead of jumping to the next province.
        /// </summary>
        public Vector3 TargetPosition;
        public Vector3 DisplayPosition;
        /// <summary>False until the display position has caught up, so a new counter does not fly in from the origin.</summary>
        public bool MotionSettled;
        /// <summary>What the engine was last told of this counter, so that it need not be asked; unknown after anyone else has told it.</summary>
        public bool TintsKnown, GlowShown;
        public Color PlateTintShown, CountTintShown;
        /// <summary>Where the counter lay when it was last laid along the ground, and in which projection.</summary>
        public Vector3 OrientedAt = new(float.NaN, 0f, 0f);
        public bool OrientedFlat;
        public Basis SurfaceFrame = Basis.Identity;
        /// <summary>Given to another army, or to the same one elsewhere, in this reading.</summary>
        public bool Rebound;
        public float CachedGeoLat;
        public float CachedGeoLon;
        public bool CachedGeoValid;
        public bool CachedIsMoving;
        public bool HasPendingArrivalGlide;
        public string CachedNodeName = "";
        // What the name above was made of, so it is not made again to find out it has not changed.
        public string NamedTag = "";
        public int NamedProvinceId = -1, NamedArmyId = -1;
        public bool IsLockFreeSynced;
        public int LockFreeProvinceId;
        public int LockFreeLeadArmyId;
        public int LockFreeArmyGroupId = -1;
        public int LockFreeNextProvinceId;
        public float LockFreeMarchProgress;
        public float LockFreeDivisions;
        public float LockFreePersonnel;
        public byte LockFreeOrgBin;
        public byte LockFreeStrBin;
        public byte LockFreeConditionFlags;
        public byte LockFreeCounterStance;
        public bool LockFreeConditionKnown;
        public bool LockFreeAnyInBattle;
        public bool LockFreeAnyCutOff;
        public float LockFreeAvgOrganisation;
        public float LockFreeAvgPlanning;
        public float LockFreeAvgSupply;
        public readonly List<int> LockFreeArmyIds = new();
        public readonly List<int> LockFreeDisplayArmyIds = new();

        public int EffectiveProvinceId => IsLockFreeSynced && LockFreeProvinceId > 0
            ? LockFreeProvinceId
            : (Stack.Count > 0 ? Stack[0].ProvinceId : 0);
        public int EffectiveLeadArmyId => IsLockFreeSynced && LockFreeLeadArmyId > 0
            ? LockFreeLeadArmyId
            : (Stack.Count > 0 ? Stack[0].Id : -1);
        public int EffectiveArmyGroupId => IsLockFreeSynced
            ? LockFreeArmyGroupId
            : (Stack.Count > 0 ? Stack[0].ArmyGroupId : -1);
    }

    private readonly Stack<ArmyStackMarker> _armyMarkerPool = new();
    private double _controllerUploadTimer;

    private void ClearArmyMarkerPool()
    {
        LeaveTouchArmyOverview();
        while (_armyMarkerPool.Count > 0)
        {
            var marker = _armyMarkerPool.Pop();
            if (marker.Node is not null && IsInstanceValid(marker.Node))
            {
                marker.Node.GetParent()?.RemoveChild(marker.Node);
                marker.Node.QueueFree();
            }
        }
    }

    // Army marker pool cleanup called during presentation reset

    private readonly Dictionary<(int, int, int, int), ArmyStackMarker> _armyStacks = new();
    private readonly List<(int, int, int, int)> _vanishedStacks = new();
    private readonly Dictionary<string, int> _templateVotes = new();
    private readonly HashSet<int> _selectedArmyIds = new();
    private readonly Dictionary<(int Nation, string Template), Texture2D> _armyCounterTextures = new();
    private int _armyStructureFingerprint = int.MinValue;
    private void ApplyNewShellArmyVisibility(IReadOnlySet<int> visibleArmies)
    {
        foreach (var marker in _armyStacks.Values)
        {
            if (marker.Node is null || !ActiveCounterNode(marker.Node)) continue;
            if (!HasVisibleArmy(marker, visibleArmies)) marker.Node.Visible = false;
        }
    }

    private bool HasVisibleArmy(ArmyStackMarker marker, IReadOnlySet<int> visibleArmies)
    {
        bool Include(int id) => visibleArmies.Contains(id) || _selectedArmyIds.Contains(id);
        var ids = marker.LockFreeDisplayArmyIds.Count > 0 ? marker.LockFreeDisplayArmyIds : marker.LockFreeArmyIds;
        if (ids.Count > 0)
        {
            foreach (var id in ids)
                if (Include(id)) return true;
            return false;
        }
        var stack = marker.DisplayStack.Count > 0 ? marker.DisplayStack : marker.Stack;
        foreach (var army in stack)
            if (Include(army.Id)) return true;
        return false;
    }

    private float _counterScale = 1f;
    private Simulation.CounterSizes _counterSizes = new(1f);
    private float _counterScreenScale = 1f;
    private (Transform3D Camera, float Height, float Fov, int OutputHeight,
        int Structure, int Armies, int Fleets, int Support) _lastSurfaceView;

    // Read the screen transform once for the view, never per counter. It is
    // independent of the map's internal rendering resolution during a drag.
    private void ReadCounterScreenScale()
    {
        if (_touchArmyProfile && _counterSizes.HasReduction)
            _counterScreenScale = MathF.Max(.25f, MathF.Abs(GetViewport().GetScreenTransform().Scale.Y));
    }

    internal void ApplyCounterSize()
    {
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        var sizes = Simulation.CounterSizes.Read(touch);
        if (_counterSizes == sizes && _touchArmyProfile == touch) return;
        _touchArmyProfile = touch;
        _touchArmyDirty = true;
        _counterSizes = sizes;
        InvalidateFlatCounterDensity();
        _nextSurfaceDensityMs = 0;
        if (!_mapApplied || !IsInstanceValid(_camera)) return;
        ApplyCounterLayoutChange();
    }
    // The plate has a fixed area. Keep labels within its rim at either zoom level.
    private float _counterTextScale = Math.Clamp(PresentationFonts.Scale("map.counters"), .75f, 1.2f);
    private int CounterFontSize(int size) => Mathf.RoundToInt(size * _counterTextScale);

    private void RefreshMapMarkerFonts()
    {
        _touchArmyDirty = true;
        _counterTextScale = Math.Clamp(PresentationFonts.Scale("map.counters"), .75f, 1.2f);
        _badgeLayoutDue = true;
        var strategic = _flatMap && _flatStrategicCounters;
        Font font = null;
        void Apply(Label3D label, int size)
        {
            if (!IsInstanceValid(label)) return;
            label.Font = font ??= PresentationFonts.For("map.counters");
            label.FontSize = CounterFontSize(size);
        }
        foreach (var marker in _armyStacks.Values) Apply(marker.Count, strategic ? 58 : 44);
        foreach (var marker in _armyMarkerPool) Apply(marker.Count, strategic ? 58 : 44);
        foreach (var fleet in _fleetNodes.Values) Apply(fleet.Count, strategic ? 30 : 24);
        foreach (var marker in _supportMapMarkers.Values) Apply(marker.Readiness, strategic ? 56 : 40);
        foreach (var sign in _crossoverWorkSigns) Apply(sign, 24);
        foreach (var sign in _crossoverConstructionSigns) Apply(sign, 28);
        if (IsInstanceValid(_movementLayer)) _movementLayer.RefreshFonts();
    }
    private float _counterWorldPixel;

    /// <summary>
    /// Camera and user size together. Layout, picking and drawing read the same footprint.
    /// </summary>
    private float _counterFlatFar = 1f; // battles retain the shared size
    private float _flatCounterRatio = 1f;
    private float _flatArmyScale = 1f, _flatFleetScale = 1f, _flatSupportScale = 1f, _flatIdleSupportScale = 1f;

    private enum FlatSymbol { Army, Fleet, Support, IdleSupport }

    private static float FlatCounterPixels(FlatSymbol symbol) => symbol switch
    {
        FlatSymbol.Army => Math.Clamp(Ui.Metric("map.flat_counter_width", 64f), 40f, 96f),
        FlatSymbol.Fleet => Math.Clamp(Ui.Metric("map.flat_fleet_counter_width", 64f), 40f, 96f),
        FlatSymbol.Support => Math.Clamp(Ui.Metric("support.flat_counter_width", 64f), 24f, 96f),
        _ => Math.Clamp(Ui.Metric("support.flat_idle_width", 34f), 24f, 96f)
    };

    private float FlatCounterScale(FlatSymbol symbol)
    {
        float factor = symbol switch
        {
            FlatSymbol.Army => _counterSizes.Army,
            FlatSymbol.Fleet => _counterSizes.Fleet,
            _ => _counterSizes.Support
        };
        if (_touchArmyProfile && factor < 1f)
        {
            var width = FlatCounterPixels(symbol) * _flatCounterRatio * _counterScreenScale;
            factor = Simulation.CounterSizes.TouchFactor(factor, width);
        }
        return _flatCounterRatio * factor;
    }

    private bool MilitaryPickingEnabled => MilitaryMarkersEnabled && IsInstanceValid(_camera);
    private bool ArmyAndFleetPickingEnabled => MilitaryPickingEnabled && (_flatMap || ViewDistance <= 13.5f);

    public bool MilitaryMarkersEnabled
    {
        // A game without counters (common/world_layers) has none to switch on.
        get => _militaryMarkersEnabled && Simulation.WorldLayers.On("military_counters");
        set
        {
            if (_militaryMarkersEnabled == value) return;
            _militaryMarkersEnabled = value;
            _touchArmyDirty = true;
            if (!value)
            {
                // A tap or box may arrive before the next visibility pass.
                if (IsInstanceValid(_armyRoot)) _armyRoot.Visible = false;
                if (IsInstanceValid(_fleetRoot)) _fleetRoot.Visible = false;
                if (IsInstanceValid(_supportMarkerRoot)) _supportMarkerRoot.Visible = false;
                if (IsInstanceValid(_supportRangeNode)) _supportRangeNode.Visible = false;
                if (_touchArmyProfile) LeaveTouchArmyOverview();
            }
            // Turning the layer back on must rebuild the counters even if no army moved
            // while it was hidden; the structure fingerprint alone would otherwise say
            // "nothing changed" and leave the map empty.
            _armyStructureFingerprint = int.MinValue;
            _lockFreeArmyStructureFingerprint = int.MinValue;
            _lastLockFreeArmyVersion = -1;
            _hydratedLockFreeArmyVersion = -1;
        }
    }
    private bool _militaryMarkersEnabled = true;
    private bool CanShowMilitary(int nationId) => !FogOfWarActive || Simulation.CampaignIntel.PlayerCanInspect(_campaign, nationId);

    private void SizeArmyCounter(ArmyStackMarker marker)
    {
        if (marker.Plate is null || marker.Count is null) return;
        TrackTouchArmyPlate(marker);
        _touchArmyDirty = true;
        marker.Plate.Texture = _flatMap && _flatStrategicCounters
            ? CompactCounterTexture(marker.FullPlateTexture, ArmySymbolBounds)
            : marker.FullPlateTexture;
        if (!marker.LayoutInitialized || marker.FlatLayout != _flatMap) ResetArmyPlate(marker);
        if (_flatMap) ApplyArmyCounterScale(marker);
        else
        {
            if (marker.Node.Position == Vector3.Zero && marker.Stack.Count > 0)
                marker.Node.Position = ArmyMarkerPosition(marker);
            SizeSurfaceArmyCounter(marker);
        }
        SizeArmyReadout(marker);
    }

    // Only a projection change can reset visibility. During zoom the density
    // pass owns visibility and compaction, including the text on hidden plates.
    private void ResetArmyPlate(ArmyStackMarker marker)
    {
        marker.LayoutInitialized = true;
        marker.FlatLayout = _flatMap;
        marker.Plate.FixedSize = marker.Count.FixedSize = false;
        marker.Count.HorizontalAlignment = HorizontalAlignment.Center;
        marker.Count.VerticalAlignment = VerticalAlignment.Center;
        marker.Count.Width = 0f; // Centre on the text, not Label3D's default 500-unit field.
        if (marker.Glow is not null) marker.Glow.FixedSize = false;
        marker.Compact = false;
        marker.Plate.Scale = Vector3.One;
        marker.Plate.Visible = marker.Count.Visible = true;
    }

    // Pixel and outline changes rebuild the Label3D mesh, so keep them out
    // of the per-frame camera update.
    private void SizeArmyReadout(ArmyStackMarker marker)
    {
        // Shared texture-space layout, with no separate 3D displacement or shader
        // billboard/fixed-size compensation. All four layers inherit the surface frame.
        var platePixel = _flatMap
            ? Math.Clamp(Simulation.InterfaceSkin.Metric("map.flat_counter_width", 64f), 40f, 96f) / marker.Plate.Texture.GetWidth()
            : 1f / 176f;
        marker.Plate.PixelSize = platePixel;
        if (marker.Glow is not null)
        {
            marker.Glow.PixelSize = platePixel;
            marker.Glow.Scale = _flatMap && _flatStrategicCounters
                ? new Vector3(marker.Plate.Texture.GetWidth() / 176f, marker.Plate.Texture.GetHeight() / 104f, 1f)
                : Vector3.One;
        }
        marker.Count.PixelSize = platePixel * 0.56f;
        marker.Count.FontSize = CounterFontSize(_flatMap && _flatStrategicCounters ? 58 : 44);
        marker.Count.OutlineSize = _flatMap ? 6 : Mathf.Max(4, Mathf.RoundToInt(8 * _counterScale));
        marker.Count.Position = Vector3.Zero;
        // Center strictly inside the dark readout bay (x=60..121, y=25.5..73.5), clear of top header pips.
        marker.Count.Offset = new Vector2(4.5f, 1.5f);
        if (marker.ConditionBars is not null)
        {
            marker.ConditionBars.FixedSize = marker.Plate.FixedSize;
            marker.ConditionBars.PixelSize = platePixel;
            marker.ConditionBars.Offset = Vector2.Zero;
            marker.ConditionBars.Position = Vector3.Zero;
        }
    }

    /// <summary>
    /// Compensate the orthographic camera each frame using transforms only. Quantizing
    /// this compensation made cards breathe/jump during smooth zoom. Expensive Label3D
    /// layout changes remain limited to projection switches and the globe's scale steps.
    /// </summary>
    private void UpdateCounterScale(bool force = false)
    {
        if (force) _surfaceCamFrame = ulong.MaxValue;
        UpdateCapitalMarkerScale(force);
        var pass = force ? CounterPass.Layout : CounterPass.Transform;
        if (_flatMap) UpdateFlatCounters(pass);
        else UpdateSurfaceCounters(pass);
    }

    private enum CounterPass { Transform, Layout }

    private void UpdateFlatCounters(CounterPass pass)
    {
        _counterWorldPixel = _camera.Size / Math.Max(1f, _camera.GetViewport().GetVisibleRect().Size.Y);
        var referenceZoom = Math.Clamp(Ui.Metric("map.flat_counter_reference_zoom", 1.7f), .6f, 3f);
        var minimumRatio = Math.Clamp(Ui.Metric("map.flat_counter_min_ratio", .25f), .15f, .5f);
        ReadCounterScreenScale();
        _flatCounterRatio = Math.Clamp(referenceZoom / _flatZoom, minimumRatio, 1f);
        _counterFlatFar = _flatCounterRatio * _counterSizes.Shared;
        _flatArmyScale = FlatCounterScale(FlatSymbol.Army);
        _flatFleetScale = FlatCounterScale(FlatSymbol.Fleet);
        _flatSupportScale = FlatCounterScale(FlatSymbol.Support);
        _flatIdleSupportScale = FlatCounterScale(FlatSymbol.IdleSupport);

        var strategic = _flatStrategicCounters ? _flatZoom > 2.8f : _flatZoom > 3.3f;
        if (strategic != _flatStrategicCounters) pass = CounterPass.Layout;
        _flatStrategicCounters = strategic;
        ScaleFlatArmies(pass);
        ScaleFlatFleets(pass);
        ScaleFlatSupport(pass);
        if (pass == CounterPass.Layout) InvalidateFlatCounterDensity();
    }

    private static void SetCounterFont(Label3D label, int size)
    {
        if (label.FontSize != size) label.FontSize = size;
    }

    private static bool NeedsFlatFrame(ArmyStackMarker marker, CounterPass pass) =>
        pass == CounterPass.Layout || !marker.LayoutInitialized || !marker.FlatLayout;

    private void ScaleFlatArmies(CounterPass pass)
    {
        var font = CounterFontSize(_flatStrategicCounters ? 58 : 44);
        foreach (var marker in _armyStacks.Values)
        {
            if (!IsInstanceValid(marker.Node)) continue;
            if (NeedsFlatFrame(marker, pass)) SizeArmyCounter(marker);
            else ApplyArmyCounterScale(marker);
            if (pass == CounterPass.Layout) SetCounterFont(marker.Count, font);
        }
    }

    private void ScaleFlatFleets(CounterPass pass)
    {
        var font = CounterFontSize(_flatStrategicCounters ? 30 : 24);
        var scale = Vector3.One * _counterWorldPixel * _flatFleetScale;
        foreach (var parts in _fleetNodes.Values)
        {
            if (pass == CounterPass.Layout || parts.Plate.FixedSize) SizeFleetCounter(parts);
            parts.Node.Scale = scale;
            parts.Count.Visible = !_flatStrategicCounters;
            if (pass == CounterPass.Layout) SetCounterFont(parts.Count, font);
        }
    }

    private void ScaleFlatSupport(CounterPass pass)
    {
        var font = CounterFontSize(_flatStrategicCounters ? 56 : 40);
        foreach (var marker in _supportMapMarkers.Values)
        {
            if (pass == CounterPass.Layout || marker.Plate.FixedSize) PlaceSupportMarker(marker);
            marker.Node.Scale = Vector3.One * _counterWorldPixel * FlatSupportScale(marker);
            marker.Readiness.Visible = SupportReadinessVisible(marker);
            if (pass == CounterPass.Transform) continue;
            SetCounterFont(marker.Readiness, font);
            PaintSupportMarker(marker, marker.Formation);
        }
    }

    private void UpdateSurfaceCounters(CounterPass pass)
    {
        UpdateSurfaceFrames(pass);
        var wanted = Mathf.Lerp(CounterCloseScale, 1f,
            Mathf.InverseLerp(MinimumDistance, CounterGrowthDistance, _distance));
        wanted = Mathf.Clamp(wanted, 1f, CounterCloseScale);
        if (pass == CounterPass.Transform && Mathf.Abs(wanted - _counterScale) < .03f) return;
        _counterScale = wanted;
        _counterWorldPixel = 0f;
        _counterFlatFar = _flatCounterRatio = _flatArmyScale = _flatFleetScale = _flatSupportScale = _flatIdleSupportScale = 1f;
        _flatStrategicCounters = false;
        InvalidateFlatCounterDensity();
        RestoreSurfaceLayout();
    }

    private void UpdateSurfaceFrames(CounterPass pass)
    {
        // A resize can change the lens or pixel scale with the camera still.
        var view = (_camera.GlobalTransform, Size.Y, _camera.Fov, _mapOutputSize.Y,
            _lockFreeArmyStructureFingerprint, _armyStacks.Count, _fleetNodes.Count, _supportMapMarkers.Count);
        if (pass == CounterPass.Transform && _lastSurfaceView == view) return;
        _lastSurfaceView = view;
        _surfaceCamFrame = ulong.MaxValue;
        foreach (var marker in _armyStacks.Values)
            if (ActiveCounterNode(marker.Node)) SizeSurfaceArmyCounter(marker);
        SizeSurfaceAuxiliaries();
    }

    private void SizeSurfaceAuxiliaries()
    {
        foreach (var parts in _fleetNodes.Values)
            if (ActiveCounterNode(parts.Node))
                parts.Node.Scale = Vector3.One * SurfaceCounterWidth(parts.Node, "fleet");
        // The simulation can own the next layout pass for several frames.
        // Use the same lens for the support plates and the stacks beneath them.
        foreach (var marker in _supportMapMarkers.Values)
            if (ActiveCounterNode(marker.Node)) SizeSurfaceSupport(marker.Node);
    }

    private void RestoreSurfaceLayout()
    {
        RestoreSurfaceArmies();
        var fleetFont = CounterFontSize(24);
        foreach (var parts in _fleetNodes.Values)
        {
            SizeFleetCounter(parts);
            SetCounterFont(parts.Count, fleetFont);
        }
        foreach (var marker in _supportMapMarkers.Values)
            if (IsInstanceValid(marker.Node)) PlaceSupportMarker(marker);
    }

    private static bool ActiveCounterNode(Node3D node) => IsInstanceValid(node) && node.Visible;

    private void RestoreSurfaceArmies()
    {
        var armyFont = CounterFontSize(44);
        foreach (var marker in _armyStacks.Values)
        {
            if (!IsInstanceValid(marker.Node)) continue;
            SizeArmyCounter(marker);
            SetCounterFont(marker.Count, armyFont);
            if (!string.Equals(marker.Count.Text, marker.CountText, StringComparison.Ordinal))
                marker.Count.Text = marker.CountText;
        }
    }

    private readonly List<Simulation.Army> _pickedArmyScratch = new();

    // The globe hides secondary national stacks in a shared province. Only a
    // selection may reach through the visible flag. Inspection still sees it.
    private bool TryCoveredPlayerStack(ArmyStackMarker visible, out ArmyStackMarker covered)
    {
        covered = null;
        if (_flatMap || _coveredCounters.Count == 0) return false;
        if (_campaign is not { ObserverMode: false, Player: { IsHuman: true } player }) return false;
        var province = visible.EffectiveProvinceId;
        if (visible.NationId == player.Id || !CounterStillAt(visible, province)) return false;
        return _armyStacks.TryGetValue((player.Id, province, 0, 0), out covered) &&
            _coveredCounters.Contains(covered.Node);
    }

    private bool CounterStillAt(ArmyStackMarker marker, int province) =>
        province > 0 && _armyStacks.TryGetValue((marker.NationId, province, 0, 0), out var here) && here == marker;

    private bool TryResolveLockFreeMarkerArmies(ArmyStackMarker marker, bool covered, out IReadOnlyList<Simulation.Army> armies)
    {
        armies = null;
        var ids = !covered && marker.LockFreeDisplayArmyIds.Count > 0 ? marker.LockFreeDisplayArmyIds : marker.LockFreeArmyIds;
        if (ids.Count == 0 || _campaign is null) return false;
        var heldAlready = _campaign.AccessGate.IsHeldByCurrentThread;
        var campaign = _campaign;
        if (!heldAlready && !TryBeginPriorityActionRead(out campaign, 45))
            return false;
        try
        {
            _pickedArmyScratch.Clear();
            foreach (var army in campaign.Armies)
                if (ids.Contains(army.Id)) _pickedArmyScratch.Add(army);
            armies = _pickedArmyScratch.Count > 0 ? _pickedArmyScratch.ToArray() : Array.Empty<Simulation.Army>();
            return _pickedArmyScratch.Count > 0;
        }
        finally
        {
            if (!heldAlready) campaign.ExitRead();
        }
    }

    private bool ArmyCounterInView(Node3D node) =>
        ActiveCounterNode(node) && node.IsVisibleInTree() && !_camera.IsPositionBehind(node.GlobalPosition);

    private ArmyStackMarker SurfaceArmyAt(Vector2 pixel)
    {
        // A bigger counter is a bigger target: the radius that finds it follows the size
        // it is actually drawn at, or clicking a close-up counter near its edge misses.
        var bestDistance = float.MaxValue;
        ArmyStackMarker bestMarker = null;
        foreach (var marker in _armyStacks.Values)
        {
            if (!ArmyCounterInView(marker.Node)) continue;
            if (!TryHitSurfaceArmyCard(marker, pixel, out var distance)) continue;
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            bestMarker = marker;
        }
        return bestMarker;
    }

    private bool TryPickArmyStack(Vector2 pixel, out IReadOnlyList<Simulation.Army> armies, bool selectableOnly = true)
    {
        armies = null;
        if (!ArmyAndFleetPickingEnabled) return false;
        if (_touchArmyOverview) return TryPickTouchArmyCard(pixel, out armies, selectableOnly);
        var bestMarker = SurfaceArmyAt(pixel);
        if (bestMarker is null) return false;
        var source = selectableOnly && TryCoveredPlayerStack(bestMarker, out var own) ? own : bestMarker;
        var covered = source != bestMarker;
        var candidates = CounterArmies(source, covered);
        armies = selectableOnly
            ? candidates.Where(army => Simulation.ArmyInteraction.CanSelect(_campaign, army) &&
                (!covered || StillInCounter(army, bestMarker.EffectiveProvinceId))).ToArray()
            : candidates;
        return true;
    }

    private IReadOnlyList<Simulation.Army> CounterArmies(ArmyStackMarker marker, bool covered)
    {
        if (marker.IsLockFreeSynced && TryResolveLockFreeMarkerArmies(marker, covered, out var resolved))
            return resolved;
        return !covered && marker.DisplayStack.Count > 0 ? marker.DisplayStack : marker.Stack;
    }

    private bool StillInCounter(Simulation.Army army, int province) =>
        army.ProvinceId == province && army.EmbarkedFleetId < 0 && _campaign.Armies.Contains(army);

    public void SelectArmy(int armyId)
    {
        SelectArmies(new[] { armyId });
    }

    public void SelectArmies(IEnumerable<int> armyIds)
    {
        var timing = ArmyPickSample.Current;
        if (timing is not null) timing.MapStart = Time.GetTicksUsec();
        var selected = armyIds.Where(id => id >= 0).ToHashSet();
        if (timing is not null) timing.Gather = Time.GetTicksUsec();
        if (selected.Count > 0)
        {
            var acquired = TryBeginActionRead(out var campaign);
            if (timing is not null) { timing.Read = Time.GetTicksUsec(); timing.ReadOk = acquired; }
            if (!acquired) selected.Clear();
            else
            {
                try
                {
                    selected.IntersectWith(campaign.Armies
                        .Where(army => Simulation.ArmyInteraction.CanSelect(campaign, army)).Select(army => army.Id));
                }
                finally { campaign.ExitRead(); }
            }
        }
        if (timing is not null) timing.Validate = Time.GetTicksUsec();
        _selectedArmyIds.Clear();
        _selectedArmyIds.UnionWith(selected);
        _touchArmyDirty = true;
        InvalidateFlatCounterDensity();
        _routeFingerprint = int.MinValue;
        if (timing is not null) timing.Commit = Time.GetTicksUsec();
        foreach (var marker in _armyStacks.Values)
        {
            var node = marker.Node;
            if (!IsInstanceValid(node) || marker.Plate is null) continue;
            var chosen = false;
            if (marker.LockFreeArmyIds.Count > 0)
            {
                for (var i = 0; i < marker.LockFreeArmyIds.Count; i++)
                    if (selected.Contains(marker.LockFreeArmyIds[i])) { chosen = true; break; }
                if (!chosen)
                    for (var i = 0; i < marker.LockFreeDisplayArmyIds.Count; i++)
                        if (selected.Contains(marker.LockFreeDisplayArmyIds[i])) { chosen = true; break; }
            }
            else
            {
                var stack = marker.DisplayStack.Count > 0 ? marker.DisplayStack : marker.Stack;
                for (var i = 0; i < stack.Count; i++)
                    if (selected.Contains(stack[i].Id)) { chosen = true; break; }
            }
            var targetMod = chosen ? new Color(1f, 0.96f, 0.86f, 1f) : Colors.White;
            marker.TintsKnown = false;
            if (marker.Plate.Modulate != targetMod) marker.Plate.Modulate = targetMod;
            if (marker.Glow is not null && IsInstanceValid(marker.Glow) && marker.Glow.Visible != chosen)
                marker.Glow.Visible = chosen;
        }
        if (timing is not null) timing.Markers = Time.GetTicksUsec();
    }

    private void RefreshArmyMarkerVisibility(bool paint = true)
    {
        if (!IsInstanceValid(_camera)) return;
        UpdateMarkerVisibility(_armyRoot, _armyMarkers, MilitaryMarkersEnabled && (_flatMap || ViewDistance <= 10.8f),
            _flatMap ? 0f : CityHorizon());
        if (NewShellVisibleArmyIds is { } visibleArmies)
            ApplyNewShellArmyVisibility(visibleArmies);
        if (paint && _lastLockFreeArmyVersion > 0) PaintArmyCountersOnScreen();
    }

    /// <summary>
    /// Bring the counters on the map in line with where the armies are.
    ///
    /// This used to be a full teardown: a fingerprint over every division in the world was
    /// compared against the last one, and if any single division had moved to another
    /// province - which, with fourteen hundred of them at speed five, is every time - every
    /// counter was freed and rebuilt. That is four thousand nodes destroyed and created
    /// eight times a second, and it is the whole of why starting time made the game stutter.
    ///
    /// Now the counters persist. A stack that is still there is updated in place, a new one
    /// is built, and one whose armies have all left is freed. In a normal second that is a
    /// handful of nodes rather than four thousand.
    /// </summary>
    private readonly HashSet<int> _shownNations = new();

    /// <summary>
    /// Whose divisions the map draws (setting "map_divisions"). By default the player's own,
    /// their allies' and dependencies', and everybody who is at war: the garrisons of two
    /// hundred countries at peace buried Europe in counters, and none of them was anything a
    /// player had to act on. A country the player has selected is drawn too, so looking at a
    /// neighbour's army is one click.
    /// </summary>
    private void RefreshShownNations(Simulation.Campaign campaign)
    {
        _shownNations.Clear();
        var mode = Simulation.SettingsCatalog.Chosen("map_divisions");
        var player = campaign.Player;
        foreach (var nation in campaign.Nations)
        {
            if (mode == "all") { _shownNations.Add(nation.Id); continue; }
            if (player is not null && nation.Id == player.Id) { _shownNations.Add(nation.Id); continue; }
            if (mode == "ours") continue;
            if (player is not null && (nation.AnswersTo(player.Id) || player.AnswersTo(nation.Id) ||
                    Simulation.CampaignDiplomacy.Peek(campaign, player.Id, nation.Id) is { Stance: Simulation.DiplomaticStance.Allied }))
                _shownNations.Add(nation.Id);
            if (nation.Id == ShownCountryId) _shownNations.Add(nation.Id);
        }
        if (mode == "all" || mode == "ours") return;
        foreach (var war in campaign.Wars)
        {
            if (war.Ended) continue;
            foreach (var id in war.Side(true)) _shownNations.Add(id);
            foreach (var id in war.Side(false)) _shownNations.Add(id);
        }
    }

    /// <summary>The country the interface is looking at, whose army is drawn whatever the setting says.</summary>
    public int ShownCountryId { get; set; } = -1;

    private readonly Dictionary<int, Vector3> _previousArmyPositions = new();

    private void ReconcileArmyMarkers(Simulation.Campaign campaign, int? computedFingerprint = null, int? flagState = null)
    {
        if (!MilitaryMarkersEnabled || !IsInstanceValid(_armyRoot)) return;
        var flags = flagState ?? CounterFlagState(FlagCatalog.VisualStateHash(campaign));
        RefreshFlagsOfThisSync(flags, campaign.IsPaused);

        ResetCounterMembership();
        CollectLiveArmies(campaign);
        ReleaseMissingMarkers(snapshot: false);
        _armyMarkers.Clear();
        _armyByMarker.Clear();
        foreach (var marker in _armyStacks.Values)
        {
            var lead = marker.Stack[0];
            var nation = campaign.NationById(lead.NationId);
            if (nation is null) continue;
            BindArmyCounter(marker, nation, lead);
            if (marker.Node is null) continue;
            PositionLiveCounter(marker, lead);
            RecordArmyMembership(marker, lead.ProvinceId);
            RefreshLiveCount(marker, marker.Stack, liveReadout: false);
            _armyMarkers.Add((marker.Node, marker.Normal));
            _armyByMarker[marker.Node] = marker.Stack;
        }

        PruneArmyCounterTextureCaches();
        FinishCounterPass();
        CoverSharedProvinces(campaign);
        // Reconciliation and the visibility tick run at different rates. Cull new and
        // reused counters before rendering, including the overlays that ignore depth.
        RefreshArmyMarkerVisibility();

        _armyStructureFingerprint = computedFingerprint ?? ArmyStructureFingerprint(campaign, flags);
    }

    private void ResetCounterMembership()
    {
        _previousArmyPositions.Clear();
        var leavingSnapshot = _lastLockFreeArmyVersion > 0;
        foreach (var marker in _armyStacks.Values)
        {
            RememberArmyPositions(marker);
            if (marker.IsLockFreeSynced)
            {
                leavingSnapshot = true;
                ForgetArmySnapshot(marker);
            }
            marker.Seen = false;
            marker.Stack.Clear();
        }
        if (!leavingSnapshot) return;
        // Even the same published version must rebuild membership on the way back.
        _lastLockFreeArmyVersion = -1;
        _hydratedLockFreeArmyVersion = -1;
        _lockFreeArmyStructureFingerprint = int.MinValue;
        InvalidateFlatCounterDensity();
    }

    // Before references are hydrated, only the published IDs can carry a
    // division's last position from one province to the next.
    private void RememberArmyPositions(ArmyStackMarker marker)
    {
        if (marker.Node is null || !IsInstanceValid(marker.Node)) return;
        if (marker.IsLockFreeSynced && marker.LockFreeArmyIds.Count > 0)
        {
            foreach (var id in marker.LockFreeArmyIds) _previousArmyPositions[id] = marker.DisplayPosition;
            return;
        }
        foreach (var army in marker.Stack) _previousArmyPositions[army.Id] = marker.DisplayPosition;
    }

    private static void ForgetArmySnapshot(ArmyStackMarker marker)
    {
        marker.IsLockFreeSynced = false;
        marker.LockFreeArmyIds.Clear();
        marker.LockFreeDisplayArmyIds.Clear();
        marker.DisplayStack.Clear();
        marker.ActualFingerprint = 0;
        marker.DisplayFingerprint = 0;
        marker.TintsKnown = false;
    }

    private void CollectLiveArmies(Simulation.Campaign campaign)
    {
        RefreshShownNations(campaign);
        foreach (var army in campaign.Armies)
        {
            // Aboard a ship it is the fleet's to show (an anchor on the fleet says how many).
            if (army.EmbarkedFleetId >= 0) continue;
            if (!CanShowArmy(army) || !_shownNations.Contains(army.NationId)) continue;
            var bucket = ArmyPresentationBucket(campaign, army);
            if (!_armyStacks.TryGetValue(bucket, out var marker))
            {
                marker = _armyMarkerPool.Count > 0 ? _armyMarkerPool.Pop() : new ArmyStackMarker();
                _armyStacks[bucket] = marker;
            }
            marker.Seen = true;
            marker.Stack.Add(army);
        }
    }

    private bool ReleaseMissingMarkers(bool snapshot)
    {
        _vanishedStacks.Clear();
        foreach (var (bucket, marker) in _armyStacks)
        {
            var count = snapshot ? marker.LockFreeArmyIds.Count : marker.Stack.Count;
            if (!marker.Seen || count == 0) _vanishedStacks.Add(bucket);
        }
        if (_vanishedStacks.Count == 0) return false;
        foreach (var bucket in _vanishedStacks)
        {
            ReleaseArmyMarker(_armyStacks[bucket]);
            _armyStacks.Remove(bucket);
        }
        InvalidateFlatCounterDensity();
        return true;
    }

    // Both live and snapshot updates draw from this pool. A reassigned node
    // must not inherit the previous owner's selection, motion or cached IDs.
    private void ReleaseArmyMarker(ArmyStackMarker marker)
    {
        if (marker.Node is null || !IsInstanceValid(marker.Node)) return;
        if (_armyMarkerPool.Count >= 512)
        {
            // Detach now so a replacement with the same lead ID does not
            // inherit an anonymous name while the old node awaits deletion.
            marker.Node.GetParent()?.RemoveChild(marker.Node);
            marker.Node.QueueFree();
            return;
        }
        marker.Node.Visible = false;
        if (marker.Glow is not null && IsInstanceValid(marker.Glow)) marker.Glow.Visible = false;
        marker.Stack.Clear();
        ForgetArmySnapshot(marker);
        marker.LockFreeProvinceId = 0;
        marker.LockFreeLeadArmyId = 0;
        marker.LockFreeArmyGroupId = -1;
        marker.LockFreeNextProvinceId = 0;
        marker.LockFreeMarchProgress = 0f;
        marker.LockFreeDivisions = 0f;
        marker.LockFreePersonnel = 0f;
        marker.Seen = false;
        marker.CountText = "";
        marker.ShownDivisions = -1;
        marker.ShownMenTenths = -1;
        marker.ConditionKey = -1;
        marker.LastMetaProvinceId = -1;
        marker.LayoutInitialized = false;
        marker.LayoutOffset = Vector2.Zero;
        marker.MotionSettled = false;
        marker.CachedGeoLat = 0f;
        marker.CachedGeoLon = 0f;
        marker.CachedGeoValid = false;
        marker.CachedIsMoving = false;
        marker.HasPendingArrivalGlide = false;
        marker.CachedNodeName = "";
        (marker.NamedTag, marker.NamedProvinceId, marker.NamedArmyId) = ("", -1, -1);
        _armyMarkerPool.Push(marker);
    }

    private string ChooseCounterTemplate(ArmyStackMarker marker)
    {
        // The counter shows the template most of the stack is made of.
        _templateVotes.Clear();
        foreach (var army in marker.Stack)
        {
            var id = army.TemplateId ?? "";
            _templateVotes[id] = _templateVotes.GetValueOrDefault(id) + 1;
        }
        var templateId = marker.Stack[0].TemplateId ?? "";
        var votes = -1;
        foreach (var (id, count) in _templateVotes)
            if (count > votes || (count == votes && string.CompareOrdinal(id, templateId) < 0))
            {
                votes = count;
                templateId = id;
            }
        return templateId;
    }

    private void BindArmyCounter(ArmyStackMarker marker, Nation nation, Simulation.Army lead)
    {
        var templateId = ChooseCounterTemplate(marker);
        var creating = marker.Node is null || !IsInstanceValid(marker.Node);
        var textureChanged = RefreshLiveCounterArt(marker, nation, templateId, creating);
        if (creating)
        {
            var initialLoc = ArmyPresentationLocation(marker.Stack);
            marker.Normal = SurfacePoint(initialLoc.Latitude, initialLoc.Longitude, 1f);
            CreateArmyStackMarker(marker, nation, lead, templateId);
            InvalidateFlatCounterDensity();
            return;
        }
        if (marker.Node.GetParent() != _armyRoot)
        {
            marker.Node.GetParent()?.RemoveChild(marker.Node);
            _armyRoot.AddChild(marker.Node);
        }
        var desiredName = CounterNotes ? $"DivisionStack_{nation.Tag}_{lead.ProvinceId}_{lead.Id}" : "";
        if (CounterNotes && !string.Equals(marker.CachedNodeName, desiredName, StringComparison.Ordinal))
        {
            marker.CachedNodeName = desiredName;
            marker.Node.Name = desiredName;
        }

        if (textureChanged || !marker.LayoutInitialized || marker.FlatLayout != _flatMap)
            SizeArmyCounter(marker);
    }

    private void PositionLiveCounter(ArmyStackMarker marker, Simulation.Army lead)
    {
        var location = ArmyPresentationLocation(marker.Stack);
        marker.CachedGeoLat = location.Latitude;
        marker.CachedGeoLon = location.Longitude;
        marker.CachedGeoValid = true;
        marker.CachedIsMoving = HasMovingArmy(marker);
        var position = ArmyMarkerPositionFromCachedGeo(marker);
        marker.TargetPosition = position;
        if (!marker.MotionSettled) StartArmyGlide(marker, lead.Id, position);
        marker.Normal = SurfacePoint(location.Latitude, location.Longitude, 1f);
        OrientSurfaceArmyCard(marker);
        // Diagnostic geography is independent of the rendered position.
        if (CounterNotes && marker.LastMetaProvinceId != lead.ProvinceId &&
            _campaign.ProvinceMap is { } topology && lead.ProvinceId > 0 &&
            lead.ProvinceId <= topology.ProvinceCount)
        {
            marker.LastMetaProvinceId = lead.ProvinceId;
            var center = topology.CenterOf(lead.ProvinceId);
            marker.Node.SetMeta("province_center_latlon", new Vector2(center.Latitude, center.Longitude));
        }
    }

    private void StartArmyGlide(ArmyStackMarker marker, int armyId, Vector3 position)
    {
        marker.HasPendingArrivalGlide = _previousArmyPositions.TryGetValue(armyId, out var previous) &&
            previous != Vector3.Zero && previous.DistanceSquaredTo(position) > 1e-8f;
        marker.DisplayPosition = marker.HasPendingArrivalGlide ? previous : position;
        marker.Node.Position = marker.DisplayPosition;
        marker.MotionSettled = true;
        InvalidateFlatCounterDensity();
    }

    private void RecordArmyMembership(ArmyStackMarker marker, int provinceId)
    {
        var membership = new HashCode();
        foreach (var army in marker.Stack) membership.Add(army.Id);
        var signature = membership.ToHashCode();
        if (signature == marker.ActualFingerprint) return;
        marker.ActualFingerprint = signature;
        if (CounterNotes)
        {
            var ids = new Godot.Collections.Array<int>();
            foreach (var army in marker.Stack) ids.Add(army.Id);
            marker.Node.SetMeta("actual_army_ids", ids);
            marker.Node.SetMeta("province_id", provinceId);
        }
        InvalidateFlatCounterDensity();
    }

    private readonly HashSet<Node3D> _coveredCounters = new();
    private readonly Dictionary<int, ArmyStackMarker> _provinceLeader = new();

    /// <summary>
    /// One counter per province on the globe, the way Hearts of Iron draws it.
    ///
    /// Counters are bucketed by country and province, so two countries in one province - allies
    /// side by side, a garrison and a rising - made two counters on the same point. Both are
    /// billboards drawn without a depth test, and which one came out on top changed from frame
    /// to frame: two flags flickering through each other. Now the country with the most
    /// divisions there is drawn and the others stand behind it, hidden; the province, the
    /// roster, a box selection and a click on the visible flag reach the player's divisions.
    /// The flat map fans its counters out instead and is left as it is.
    /// </summary>
    private void CoverSharedProvinces(Simulation.Campaign campaign)
    {
        _coveredCounters.Clear();
        _provinceLeader.Clear();
        var playerId = campaign.Player?.Id ?? -1;
        foreach (var (bucket, marker) in _armyStacks)
        {
            if (bucket.Item2 <= 0 || marker.Node is null || marker.Stack.Count == 0) continue;
            if (!_provinceLeader.TryGetValue(bucket.Item2, out var leader))
            {
                _provinceLeader[bucket.Item2] = marker;
                continue;
            }
            var mine = Strength(marker);
            var theirs = Strength(leader);
            var wins = mine > theirs + 0.01f ||
                       (MathF.Abs(mine - theirs) <= 0.01f &&
                        (marker.Stack[0].NationId == playerId ||
                         (leader.Stack[0].NationId != playerId && marker.Stack[0].NationId < leader.Stack[0].NationId)));
            if (wins)
            {
                _coveredCounters.Add(leader.Node);
                _provinceLeader[bucket.Item2] = marker;
            }
            else _coveredCounters.Add(marker.Node);
        }
        if (_flatMap) _coveredCounters.Clear();
        foreach (var node in _coveredCounters)
            if (IsInstanceValid(node) && node.Visible) node.Visible = false;

        static float Strength(ArmyStackMarker stack)
        {
            var divisions = 0f;
            foreach (var army in stack.Stack) divisions += army.Divisions;
            return divisions;
        }
    }

    private void CreateArmyStackMarker(ArmyStackMarker marker, Simulation.Nation nation,
        Simulation.Army lead, string templateId)
    {

        {
            var initialPos = ArmyMarkerPosition(marker);
            var stackName = $"DivisionStack_{nation.Tag}_{lead.ProvinceId}_{lead.Id}";
            var node = new Node3D
            {
                Name = stackName,
                Position = initialPos
            };
            _armyRoot.AddChild(node);
            marker.Node = node;
            marker.CachedNodeName = stackName;
            marker.TargetPosition = initialPos;
            marker.DisplayPosition = initialPos;
            marker.NationId = nation.Id;
            marker.TemplateId = templateId;

            var plate = new Sprite3D
            {
                Texture = marker.FullPlateTexture,
                PixelSize = CounterPlatePixelSize * _counterScale,
                FixedSize = false,
                Billboard = BaseMaterial3D.BillboardModeEnum.Disabled,
                AlphaCut = SpriteBase3D.AlphaCutMode.Discard,
                TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Modulate = Colors.White
            };
            node.AddChild(plate);
            marker.Plate = plate;
            marker.FullPlateTexture = plate.Texture;
            marker.Glow = AttachSelectionGlow(plate, 176, 104, 0);
            marker.ConditionBars = new Sprite3D
            {
                Name = "OrganisationEquipmentBars", Billboard = BaseMaterial3D.BillboardModeEnum.Disabled,
                RenderPriority = 10,
                NoDepthTest = true, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                TextureFilter = BaseMaterial3D.TextureFilterEnum.Linear
            };
            // A sibling of the plate: status colours must not inherit its red battle tint.
            node.AddChild(marker.ConditionBars);

            var divisions = new Label3D
            {
                Name = "DivisionCount",
                Text = "",
                Font = PresentationFonts.For("map.counters"), FontSize = CounterFontSize(44),
                PixelSize = CounterTextPixelSize * _counterScale,
                LineSpacing = -10f,
                Billboard = BaseMaterial3D.BillboardModeEnum.Disabled,
                FixedSize = false,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                OutlineSize = Mathf.RoundToInt(8 * _counterScale),
                Modulate = Ui.Colour("military.ready"),
                OutlineModulate = Ui.Colour("globe.label_outline"),
                Position = Vector3.Zero,
                TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
                RenderPriority = 20,
                NoDepthTest = true
            };
            node.AddChild(divisions);
            marker.Count = divisions;
            SizeArmyCounter(marker);

        }
    }

    /// <summary>
    /// Which counter a division belongs to: its country and the province it stands in.
    ///
    /// One rule for everybody. The player's own divisions were bucketed by province and
    /// everybody else's by army group or by whole state, so a foreign army spread across
    /// thirty provinces of front drew as a single counter reading x122 somewhere in the
    /// middle of the country. The map was telling the player something that was not true:
    /// those divisions were on the line, in a line, and the map said they were in a heap.
    ///
    /// A division with no province falls back to its own position rounded to a twentieth
    /// of a degree, which is fine ground - two divisions merge only if they are within a
    /// few kilometres of each other, and they have nowhere else to be drawn anyway.
    /// </summary>
    private (int NationId, int LocationId, int FallbackLatitude, int FallbackLongitude)
        ArmyPresentationBucket(Simulation.Campaign campaign, Simulation.Army division)
    {
        // Province membership never depends on zoom, projection, visibility or
        // selection. A close view must not fan one province out into dozens of
        // displaced cards. Individual divisions remain accessible in the roster.
        if (division.ProvinceId > 0) return (division.NationId, division.ProvinceId, 0, 0);
        return (division.NationId, 0, Mathf.RoundToInt(division.Latitude * 20f),
            Mathf.RoundToInt(division.Longitude * 20f));
    }

    private static (float Latitude, float Longitude) AverageArmyLocation(IReadOnlyList<Simulation.Army> stack)
    {
        if (stack.Count == 0) return (0f, 0f);
        var latitude = 0f;
        var sin = 0f;
        var cos = 0f;
        var valid = 0;
        for (var index = 0; index < stack.Count; index++)
        {
            var division = stack[index];
            if (!GlobeLineSanity.IsValidGeo(division.Latitude, division.Longitude) ||
                (division.Latitude == 0f && division.Longitude == 0f))
                continue;
            latitude += division.Latitude;
            var radians = Mathf.DegToRad(division.Longitude);
            sin += MathF.Sin(radians);
            cos += MathF.Cos(radians);
            valid++;
        }
        if (valid == 0) return (0f, 0f);
        return (latitude / valid, Mathf.RadToDeg(MathF.Atan2(sin, cos)));
    }

    private void SyncArmyMarkers()
    {
        // Dropping a selection whose division no longer exists. All() over the army list
        // per selected id was quadratic in the size of a box selection.
        if (_selectedArmyIds.Count > 0)
        {
            _liveArmyIds.Clear();
            foreach (var army in _campaign.Armies)
                if (Simulation.ArmyInteraction.CanSelect(_campaign, army)) _liveArmyIds.Add(army.Id);
            _selectedArmyIds.RemoveWhere(id => !_liveArmyIds.Contains(id));
        }
        // Rebuilding the counters is a full pass over every army: dictionaries, template
        // votes, strings, node transforms. At eight passes a second it was measurable even
        // with the world paused and nothing moving. The fingerprint answers the only
        // question that matters here - did any counter's identity, place or size change -
        // and the expensive pass is skipped when it did not.
        var flags = CounterFlagState(FlagCatalog.VisualStateHash(_campaign));
        var fp = ArmyStructureFingerprint(_campaign, flags);
        if (fp == _armyStructureFingerprint)
        {
            SyncArmyMarkerReadouts();
            return;
        }
        ReconcileArmyMarkers(_campaign, fp, flags);
    }

    // The live startup/fenced path uses the same deferred art as a published
    // snapshot. Repeating a country across hundreds of stacks asks only once.
    private bool RefreshLiveCounterArt(ArmyStackMarker marker, Nation nation, string templateId, bool creating = false)
    {
        var flag = FlagThisSync(nation.Tag).Id;
        if (!creating && marker.NationId == nation.Id && marker.FlagVisualId == flag &&
            string.Equals(marker.TemplateId, templateId, StringComparison.Ordinal)) return false;
        marker.FullPlateTexture = CounterTextureThisSync(nation.MapIndex, nation.Tag, templateId,
            nation.Color, flag, out var drawn);
        marker.NationId = nation.Id;
        marker.TemplateId = templateId;
        marker.FlagVisualId = drawn ? flag : ulong.MaxValue;
        return true;
    }

    private void FinishCounterPass()
    {
        _changedFlagTags.Clear();
        if (_pruneChangedCounterCards && !_countersPending) PruneArmyCounterTextureCaches();
    }

    private void SyncArmyMarkerReadouts()
    {
        var refreshCounters = _countersPending || _changedFlagTags.Count > 0;
        if (refreshCounters) RefreshFlagsOfThisSync(_flagsOfHash, _campaign.IsPaused);
        var budgetClock = System.Diagnostics.Stopwatch.GetTimestamp();
        var updatedLabels = 0;
        foreach (var marker in _armyStacks.Values)
        {
            if (marker.Node is null || !IsInstanceValid(marker.Node)) continue;
            if (refreshCounters && _campaign.NationById(marker.NationId) is { } nation &&
                (marker.FlagVisualId == ulong.MaxValue || _changedFlagTags.Contains(nation.Tag)) &&
                RefreshLiveCounterArt(marker, nation, marker.TemplateId))
                SizeArmyCounter(marker);
            // Refresh cached motion/geo under the read lock so off-lock motion interpolation
            // never races live Army.Route mutations on the background worker.
            UpdateLiveTarget(marker);
            if (!marker.Node.Visible || marker.Plate is { Visible: false }) continue;
            if (updatedLabels > 0 && System.Diagnostics.Stopwatch.GetElapsedTime(budgetClock).TotalMilliseconds >= ActiveLabel3dFrameBudgetMs())
                continue;
            var stack = marker.DisplayStack.Count > 0 ? marker.DisplayStack : marker.Stack;
            if (stack.Count != 0 && RefreshLiveCount(marker, stack, liveReadout: true)) updatedLabels++;
        }
        if (refreshCounters) FinishCounterPass();
    }

    private void UpdateLiveTarget(ArmyStackMarker marker)
    {
        if (marker.Stack.Count == 0) return;
        marker.CachedIsMoving = HasMovingArmy(marker);
        if (!marker.CachedIsMoving && marker.CachedGeoValid) return;
        var location = ArmyPresentationLocation(marker.Stack);
        marker.CachedGeoLat = location.Latitude;
        marker.CachedGeoLon = location.Longitude;
        marker.CachedGeoValid = true;
        marker.TargetPosition = ArmyMarkerPositionFromCachedGeo(marker);
    }

    // Only writes to a visible Label3D consume the per-frame readout budget.
    // The full membership pass also prepares hidden cards for a projection change.
    private bool RefreshLiveCount(ArmyStackMarker marker, List<Simulation.Army> stack, bool liveReadout)
    {
        var divisions = 0f;
        var personnel = 0f;
        for (var i = 0; i < stack.Count; i++)
        {
            divisions += stack[i].Divisions;
            personnel += DivisionPersonnel(stack[i]);
        }
        if (liveReadout && marker.DisplayDivisions != divisions) _touchArmyDirty = true;
        marker.DisplayDivisions = divisions;
        var count = Mathf.CeilToInt(divisions);
        var men = (int)MathF.Round(personnel / 100f);
        var divisionsChanged = marker.ShownDivisions != count;
        if (!divisionsChanged && marker.ShownMenTenths == men) return false;
        marker.ShownDivisions = count;
        marker.ShownMenTenths = men;
        var text = MarkerTextCache.ArmyCount(count, men, liveReadout && marker.ShownCompact);
        if (string.Equals(marker.CountText, text, StringComparison.Ordinal)) return false;
        marker.CountText = text;
        if (divisionsChanged) InvalidateFlatCounterDensity();
        return WriteArmyReadout(marker, text, liveReadout);
    }

    private bool WriteArmyReadout(ArmyStackMarker marker, string text, bool liveReadout)
    {
        if (liveReadout)
        {
            if (marker.Count is not { Visible: true } ||
                (_flatMap && marker.DisplayProvinces > 1 && marker.Plate?.Visible != true) ||
                string.Equals(marker.Count.Text, text, StringComparison.Ordinal)) return false;
        }
        else if (marker.ShownCompact || (_flatMap && marker.DisplayProvinces > 1)) return false;
        marker.Count.Text = text;
        return true;
    }

    private readonly HashSet<int> _liveArmyIds = new();

    private int ArmyStructureFingerprint(Simulation.Campaign campaign, int flagState)
    {
        var hash = new HashCode();
        hash.Add(flagState);
        hash.Add(SettingsCatalog.Chosen("map_divisions"));
        hash.Add(ShownCountryId); hash.Add(FogOfWarActive); hash.Add(campaign.Player?.Id ?? -1); hash.Add(campaign.ObserverMode);
        hash.Add(campaign.Armies.Count);
        foreach (var army in campaign.Armies)
        {
            hash.Add(army.Id);
            hash.Add(army.NationId);
            hash.Add(army.TemplateId);
            hash.Add(army.EmbarkedFleetId >= 0);
            var bucket = ArmyPresentationBucket(campaign, army);
            hash.Add(bucket.LocationId);
            hash.Add(bucket.FallbackLatitude);
            hash.Add(bucket.FallbackLongitude);
        }
        return hash.ToHashCode();
    }

    private static int DivisionPersonnel(Simulation.Army division) => division.Divisions > 1.01f
        ? (int)MathF.Round(division.Divisions * Simulation.MilitaryBootstrap.DivisionSize * division.Strength)
        : Math.Max(0, division.Personnel);

}
